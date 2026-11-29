using System.Text;

namespace CatClawMusic.Data.Plugins;

/// <summary>
/// Node.js 脚本插件的**协议搬运器**：把 v2 换行分隔 JSON 协议翻译成 JS 插件的导出函数调用。
///
/// 为什么需要它：Android 端的脚本插件跑在 QuickJS（原生库）里，Windows 没有对应物；
/// 但「JS 插件」在插件生态里很常见。Node 本身就是成熟的 JS 运行时，宿主只需要：
/// <list type="number">
/// <item>把统一的 v2 请求行交给一个固定的 <c>runner.js</c>；</item>
/// <item>runner 负责 <c>require</c> 插件入口脚本、把 7 个 v2 方法映射到插件的约定导出
///   （<c>module.exports.searchSongs / getLyrics / getPlayUrl / getPlaylists / getPlaylistSongs</c>）；</item>
/// <item>插件可同步或返回 Promise，runner 统一 <c>await</c> 后再回一行 JSON。</item>
/// </list>
///
/// 嵌入式脚本文本而不是独立文件的原因：宿主发布物越少越好，且版本必须与宿主一致 ——
/// 这份 <see cref="Script"/> 就是 runner 的唯一事实，启动时按内容落盘到临时目录。
/// 升级本类时请同时递增 <see cref="RunnerVersion"/>（旧 runner 文件不会被误用）。
/// </summary>
public static class JsPluginRunner
{
    /// <summary>runner 协议版本；改 <see cref="Script"/> 时递增，避免复用到旧临时文件。</summary>
    public const string RunnerVersion = "1";

    /// <summary>runner 的落盘目录（临时目录，可被清理；Missing/损坏时会按内容重写）。</summary>
    public static string DefaultDirectory =>
        Path.Combine(Path.GetTempPath(), "CatClawMusic", "plugin-runner");

    /// <summary>把 runner 写到目标目录（默认临时目录），返回 runner 的绝对路径。</summary>
    /// <exception cref="IOException">目录不可写/落盘失败（由调用方收敛成「脚本运行时准备失败」）。</exception>
    public static string EnsureRunnerScript(string? directory = null)
    {
        string root = string.IsNullOrWhiteSpace(directory) ? DefaultDirectory : directory;
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, $"runner-v{RunnerVersion}.js");
        if (File.Exists(path) && string.Equals(File.ReadAllText(path), Script, StringComparison.Ordinal))
            return path;

        File.WriteAllText(path, Script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    /// <summary>
    /// runner 的完整源码。要点：
    /// <list type="bullet">
    /// <item>stdin 一行一个 v2 请求、stdout 一行一个 v2 响应（与进程型插件协议完全一致）；</item>
    /// <item>7 方法映射到插件导出，缺导出回 <c>-32601</c>，脚本抛错/加载失败回 <c>-32000</c>；</item>
    /// <item><c>console.log/info/debug</c> 改道 stderr —— 插件日志写 stdout 会直接破坏协议行；</item>
    /// <item>入口脚本必须位于插件目录内（拒绝 <c>../</c> 越界）；</item>
    /// <item>歌曲字段做 Lyrico → v2 的宽松适配（<c>duration</c> 秒/毫秒、<c>picUrl</c>、<c>internal</c> 往返）。</item>
    /// </list>
    /// </summary>
    public const string Script = """
#!/usr/bin/env node
'use strict';
/*
 * CatClawMusic v2 script-plugin runner（宿主生成，请勿手改）。
 * 用法: node runner.js <pluginDir> <entryRelative> <pluginId>
 * 插件约定（module.exports，可 async）:
 *   initialize?(ctx) -> any
 *   searchSongs?({keyword,page,pageSize,separator,config}) -> 歌曲数组
 *   getLyrics?({song,page,pageSize,separator,config}) -> 歌词对象/字符串
 *   getPlayUrl?({id,platform,quality,...}) -> URL 字符串或 {url}
 *   getPlaylists?({category,config}) -> 歌单数组
 *   getPlaylistSongs?({playlist_id,page,pageSize,config}) -> 歌曲数组
 *   shutdown?()
 */
const path = require('path');
const readline = require('readline');

const PROTOCOL = 2;
const ERR_PARSE = -32700;
const ERR_METHOD_NOT_FOUND = -32601;
const ERR_PLUGIN = -32000;

const pluginDir = path.resolve(process.argv[2] || '.');
const entryArg = process.argv[3] || 'source.js';
const pluginId = process.argv[4] || 'plugin';

// 插件的 console 输出若写进 stdout 会破坏「一行一个响应」的协议：统一改道 stderr。
const writeStderr = (...args) => process.stderr.write(args.map(String).join(' ') + '\n');
console.log = writeStderr;
console.info = writeStderr;
console.debug = writeStderr;

function respond(id, result) {
  process.stdout.write(JSON.stringify({ protocol: PROTOCOL, id: id, result: result }) + '\n');
}

function respondError(id, code, message, retryable) {
  process.stdout.write(JSON.stringify({
    protocol: PROTOCOL,
    id: id,
    error: { code: code, message: String(message === undefined || message === null ? '' : message), retryable: Boolean(retryable) },
  }) + '\n');
}

let mod = null;
let loadError = null;

function loadPlugin() {
  if (mod) return mod;
  if (loadError) throw loadError;
  const entry = path.resolve(pluginDir, entryArg);
  const prefix = pluginDir.endsWith(path.sep) ? pluginDir : pluginDir + path.sep;
  if (entry !== pluginDir && entry.indexOf(prefix) !== 0) {
    loadError = new Error('入口脚本越界: ' + entryArg);
    throw loadError;
  }
  try {
    mod = require(entry);
    // 兼容 ESM 转 CJS 的 default 包装
    if (mod && typeof mod === 'object' && typeof mod.searchSongs !== 'function' &&
        mod.default && typeof mod.default.searchSongs === 'function') {
      mod = mod.default;
    }
  } catch (error) {
    loadError = new Error('插件脚本加载失败: ' + (error && error.message ? error.message : String(error)));
    throw loadError;
  }
  return mod;
}

function findFn(...names) {
  const loaded = loadPlugin();
  for (const name of names) {
    if (loaded && typeof loaded[name] === 'function') return loaded[name];
  }
  return null;
}

async function invoke(name, payload) {
  const fn = findFn(name);
  if (!fn) throw new Error('插件未导出 ' + name);
  return await fn(payload);
}

function toNumber(value) {
  const number = Number(value);
  return Number.isFinite(number) ? number : 0;
}

// 与 C# LyricoSongParser 同阈值：<10000 视为秒，转毫秒；否则当毫秒。
function normalizeDuration(value) {
  const number = toNumber(value);
  if (number <= 0) return 0;
  return number < 10000 ? Math.round(number * 1000) : Math.round(number);
}

function flattenExtra(hit) {
  const extra = {};
  if (!hit || typeof hit !== 'object') return extra;
  const source = hit.internal && typeof hit.internal === 'object' ? hit.internal : hit;
  for (const key of Object.keys(source)) {
    const value = source[key];
    if (value === null || value === undefined) continue;
    extra[key] = typeof value === 'string' ? value : JSON.stringify(value);
  }
  if (hit.internal && typeof hit.internal === 'object') extra._internal = JSON.stringify(hit.internal);
  return extra;
}

function decodeExtra(extra) {
  if (!extra || typeof extra !== 'object') return {};
  if (typeof extra._internal === 'string') {
    try { return JSON.parse(extra._internal); } catch (error) { /* 坏数据忽略 */ }
  }
  const out = {};
  for (const key of Object.keys(extra)) {
    if (key !== '_internal') out[key] = extra[key];
  }
  return out;
}

function toV2Song(hit) {
  const rawDuration = hit.duration_ms !== undefined ? hit.duration_ms
    : (hit.durationMs !== undefined ? hit.durationMs : hit.duration);
  return {
    id: String(hit.id !== undefined ? hit.id : (hit.songId !== undefined ? hit.songId : '')),
    platform: String(hit.platform || pluginId),
    title: String(hit.title || hit.name || ''),
    artist: String(hit.artist || hit.singer || ''),
    album: String(hit.album || ''),
    duration_ms: normalizeDuration(rawDuration),
    cover_url: String(hit.cover_url || hit.coverUrl || hit.picUrl || hit.pic || ''),
    extra: flattenExtra(hit),
  };
}

function toSongList(value) {
  if (!value) return [];
  let list = value;
  if (!Array.isArray(list)) {
    if (Array.isArray(value.songs)) list = value.songs;
    else if (Array.isArray(value.data)) list = value.data;
    else if (Array.isArray(value.result)) list = value.result;
    else if (typeof value === 'object') list = [value];
    else list = [];
  }
  return list.filter(item => item && typeof item === 'object').map(toV2Song);
}

function formatLrcTime(ms) {
  const safe = Math.max(0, toNumber(ms));
  const minutes = Math.floor(safe / 60000);
  const seconds = Math.floor((safe % 60000) / 1000);
  const centis = Math.floor((safe % 1000) / 10);
  return '[' + String(minutes).padStart(2, '0') + ':' + String(seconds).padStart(2, '0') +
    '.' + String(centis).padStart(2, '0') + ']';
}

function textFromWords(words) {
  if (!Array.isArray(words)) return '';
  return words.map(word => {
    if (Array.isArray(word)) return String(word[2] === undefined ? '' : word[2]);
    if (word && typeof word === 'object') return String(word.text === undefined ? '' : word.text);
    return String(word === undefined || word === null ? '' : word);
  }).join('');
}

// Lyrico 结构化歌词（[[start,end,[[ws,we,text],...]], ...]）→ 普通 LRC 文本。
function toLrcText(lines) {
  if (!Array.isArray(lines)) return '';
  const out = [];
  for (const line of lines) {
    if (!Array.isArray(line) || line.length < 3) continue;
    out.push(formatLrcTime(line[0]) + textFromWords(line[2]));
  }
  return out.join('\n');
}

function lyricsFromResult(value) {
  if (typeof value === 'string') return value.trim() ? { lrc: value } : null;
  if (!value || typeof value !== 'object') return null;
  if (Array.isArray(value)) {
    for (const item of value) {
      const mapped = lyricsFromResult(item);
      if (mapped) return mapped;
    }
    return null;
  }
  const lrc = value.lrc || value.rawPlainLrc || value.rawVerbatimLrc || value.rawEnhancedLrc ||
    value.rawTtml || toLrcText(value.original || value.lines);
  const translation = value.tlrc || value.translation || value.rawTranslatedLrc || toLrcText(value.translated);
  const roma = value.rlrc || value.roma || value.rawRomanizationLrc || toLrcText(value.romanization);
  const out = {};
  if (lrc) out.lrc = String(lrc);
  if (translation) out.tlrc = String(translation);
  if (roma) out.rlrc = String(roma);
  return Object.keys(out).length > 0 ? out : null;
}

function lyricsRequest(params) {
  const song = {
    id: String(params.id || ''),
    title: String(params.title || ''),
    artist: String(params.artist || ''),
    album: String(params.album || ''),
    date: '',
    duration: toNumber(params.duration_ms),
    sourceId: '',
    pluginId: pluginId,
    internal: decodeExtra(params.extra),
  };
  return { song: song, page: 1, pageSize: 20, separator: '/', config: {} };
}

async function handle(method, params) {
  const p = params && typeof params === 'object' ? params : {};
  switch (method) {
    case 'initialize': {
      const fn = findFn('initialize', 'onLoad');
      if (fn) await fn({ protocol: PROTOCOL, platform: 'windows', host_version: '1.0.0', plugin_id: pluginId });
      return { protocol: PROTOCOL };
    }
    case 'shutdown': {
      const fn = findFn('shutdown', 'dispose', 'onUnload');
      if (fn) await fn({});
      return {};
    }
    case 'search': {
      const raw = await invoke('searchSongs', {
        keyword: String(p.keyword || ''),
        page: toNumber(p.page) || 1,
        pageSize: toNumber(p.page_size) || 8,
        separator: '/',
        config: {},
      });
      return toSongList(raw);
    }
    case 'get_play_url': {
      const fn = findFn('getPlayUrl', 'get_play_url', 'playUrl');
      if (!fn) throw new Error('插件未导出 getPlayUrl');
      const raw = await fn(Object.assign({}, p, { config: {} }));
      if (raw && typeof raw === 'object' && typeof raw.url === 'string') return raw.url;
      return typeof raw === 'string' ? raw : '';
    }
    case 'get_lyrics': {
      const raw = await invoke('getLyrics', lyricsRequest(p));
      return lyricsFromResult(raw);
    }
    case 'get_playlists': {
      const fn = findFn('getPlaylists', 'listPlaylists');
      if (!fn) throw new Error('插件未导出 getPlaylists');
      const raw = await fn({ category: String(p.category || ''), config: {} });
      const list = Array.isArray(raw) ? raw
        : (raw && Array.isArray(raw.playlists) ? raw.playlists : []);
      return list.filter(item => item && typeof item === 'object').map(item => ({
        id: String(item.id || ''),
        name: String(item.name || ''),
        cover_url: String(item.cover_url || item.coverUrl || ''),
        count: toNumber(item.count),
      }));
    }
    case 'get_playlist_songs': {
      const fn = findFn('getPlaylistSongs', 'playlistSongs');
      if (!fn) throw new Error('插件未导出 getPlaylistSongs');
      const raw = await fn({
        playlist_id: String(p.playlist_id || ''),
        page: toNumber(p.page) || 1,
        pageSize: toNumber(p.page_size) || 50,
        config: {},
      });
      return toSongList(raw);
    }
    default:
      throw { code: ERR_METHOD_NOT_FOUND, message: '不支持的方法: ' + method };
  }
}

const rl = readline.createInterface({ input: process.stdin, crlfDelay: Infinity });
let chain = Promise.resolve();

rl.on('line', (line) => {
  const trimmed = line.trim();
  if (!trimmed) return;
  chain = chain.then(async () => {
    let request;
    try {
      request = JSON.parse(trimmed);
    } catch (error) {
      respondError(0, ERR_PARSE, '请求不是合法 JSON');
      return;
    }
    const id = request && Number.isInteger(request.id) ? request.id : 0;
    const method = request && typeof request.method === 'string' ? request.method : '';
    if (!method) {
      respondError(id, ERR_PARSE, '请求缺少 method');
      return;
    }
    try {
      respond(id, await handle(method, request.params));
    } catch (error) {
      if (error && typeof error === 'object' && typeof error.code === 'number') {
        respondError(id, error.code, error.message || '插件调用失败', false);
      } else {
        respondError(id, ERR_PLUGIN, error && error.message ? error.message : String(error), false);
      }
    }
  }).catch((error) => {
    process.stderr.write('runner unexpected: ' + (error && error.stack ? error.stack : String(error)) + '\n');
  });
});

rl.on('close', () => {
  chain.finally(() => process.exit(0));
});
""";
}

/// <summary>
/// Node.js 运行时的定位/诊断。找不到时给出给用户看的明确原因，
/// 而不是让 <c>Process.Start</c> 抛 Win32Exception 一路穿到 UI。
/// </summary>
public static class NodeRuntime
{
    /// <summary>查找 node 可执行文件。显式路径优先，其后按 PATH 搜索 <c>node.exe</c>/<c>node</c>。</summary>
    public static bool TryLocate(string? explicitPath, out string nodePath, out string reason)
    {
        nodePath = "";
        reason = "";

        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            string candidate = explicitPath.Trim().Trim('"');
            if (File.Exists(candidate))
            {
                nodePath = candidate;
                return true;
            }
            bool looksLikePath = candidate.Contains(Path.DirectorySeparatorChar) ||
                                 candidate.Contains(Path.AltDirectorySeparatorChar) ||
                                 candidate.Contains(':');
            if (looksLikePath)
            {
                reason = "指定的 node 路径不存在：" + candidate;
                return false;
            }
            // 裸名字（"node"/"node.exe"）继续走 PATH
        }

        string[] names = OperatingSystem.IsWindows()
            ? new[] { "node.exe", "node" }
            : new[] { "node" };
        foreach (string directory in EnumeratePathDirectories())
        {
            foreach (string name in names)
            {
                string candidate = Path.Combine(directory, name);
                if (File.Exists(candidate))
                {
                    nodePath = candidate;
                    return true;
                }
            }
        }

        reason = "PATH 中找不到 node（请安装 Node.js 18+ 并确保 node 在 PATH 中）";
        return false;
    }

    /// <summary>本机是否有可用的 node（测试/设置页探测用）。</summary>
    public static bool IsAvailable => TryLocate(null, out _, out _);

    private static IEnumerable<string> EnumeratePathDirectories()
    {
        string? pathVariable = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathVariable)) yield break;

        char separator = OperatingSystem.IsWindows() ? ';' : ':';
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string part in pathVariable.Split(separator))
        {
            string directory = part.Trim().Trim('"');
            if (directory.Length == 0) continue;
            if (!seen.Add(directory)) continue;
            yield return directory;
        }
    }
}
