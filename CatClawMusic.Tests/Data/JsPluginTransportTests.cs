using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Plugins;
using CatClawMusic.Data;
using CatClawMusic.Data.Plugins;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// Node.js 脚本插件运行时测试：
/// <list type="bullet">
/// <item>runner 脚本生成/协议映射（不依赖本机 node）；</item>
/// <item>入口识别与传输工厂选择（.js / <c>runtime:"node"</c> 标记）；</item>
/// <item>node 缺失、入口越界/缺失的明确原因收敛（不抛穿到上层）；</item>
/// <item>stub <see cref="IPluginProcess"/> 验证传输包装语义（不需要 node）；</item>
/// <item>本机有 node 时跑真实端到端：临时目录生成脚本 → runner → v2 协议全链路（不联网）。</item>
/// </list>
/// </summary>
public sealed class JsPluginTransportTests
{
    // ── 公共辅助 ────────────────────────────────────────────────────────────

    private static PluginManifest Manifest(
        string id = "demo",
        string entrypoint = "source.js",
        IReadOnlyList<string>? capabilities = null) => new(
        ProtocolVersion: PluginProtocol.Version,
        Id: id,
        Name: "Demo",
        Version: "1.0.0",
        Platforms: Array.Empty<string>(),
        Capabilities: capabilities ?? Array.Empty<string>(),
        Entrypoint: entrypoint,
        TimeoutMs: 8_000);

    private static string TempRoot(string prefix) => TestPaths.TempDirectory(prefix);

    private static void Cleanup(string root)
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (Exception)
        {
            // 测试清理失败不影响结果
        }
    }

    private static string WritePluginScript(string pluginDirectory, string fileName, string content)
    {
        Directory.CreateDirectory(pluginDirectory);
        string path = Path.Combine(pluginDirectory, fileName);
        File.WriteAllText(path, content);
        return path;
    }

    private sealed class FakePluginProcess : IPluginProcess
    {
        private readonly Queue<string?> _lines;

        public FakePluginProcess(params string?[] lines) => _lines = new Queue<string?>(lines);

        public int Writes { get; private set; }
        public bool Killed { get; private set; }
        public bool AliveFlag { get; set; } = true;

        public bool Alive => AliveFlag && !Killed;
        public string? LastErrorLine => null;

        public Task WriteLineAsync(string line, CancellationToken ct = default)
        {
            Writes++;
            return Task.CompletedTask;
        }

        public async Task<string?> ReadLineAsync(int budgetMs, CancellationToken ct = default)
        {
            if (_lines.Count > 0) return _lines.Dequeue();
            try
            {
                await Task.Delay(Math.Min(Math.Max(1, budgetMs), 40), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 取消按读不到处理
            }
            return null;
        }

        public void Kill() => Killed = true;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SingleRegistry(PluginDescriptor descriptor) : IPluginRegistry
    {
        public IReadOnlyList<PluginDescriptor> Plugins { get; } = new[] { descriptor };

        public Task<IReadOnlyList<PluginDescriptor>> ScanAsync(CancellationToken ct = default) =>
            Task.FromResult(Plugins);
    }

    // ── runner 脚本生成与映射 ───────────────────────────────────────────────

    [Fact]
    public void RunnerScriptMapsSevenMethodsAndErrorCodes()
    {
        string script = JsPluginRunner.Script;

        foreach (string method in new[]
                 {
                     "initialize", "shutdown", "search", "get_play_url",
                     "get_lyrics", "get_playlists", "get_playlist_songs",
                 })
        {
            Assert.Contains("case '" + method + "'", script);
        }
        Assert.Contains("searchSongs", script);
        Assert.Contains("getLyrics", script);
        Assert.Contains("getPlayUrl", script);
        Assert.Contains("getPlaylists", script);
        Assert.Contains("getPlaylistSongs", script);
        Assert.Contains("-32700", script);
        Assert.Contains("-32601", script);
        Assert.Contains("-32000", script);
        Assert.Contains("readline.createInterface", script);
        Assert.Contains("JSON.stringify", script);
        // 插件日志必须改道 stderr，否则会污染 stdout 的协议行
        Assert.Contains("console.log = writeStderr", script);
        // 入口越界保护
        Assert.Contains("入口脚本越界", script);
    }

    [Fact]
    public void RunnerScriptWritesIdempotentlyToTargetDirectory()
    {
        string root = TempRoot("js-runner");
        try
        {
            string first = JsPluginRunner.EnsureRunnerScript(root);
            string second = JsPluginRunner.EnsureRunnerScript(root);

            Assert.Equal(first, second);
            Assert.True(File.Exists(first));
            Assert.Matches(@"runner-v\d+\.js$", first);
            Assert.Equal(JsPluginRunner.Script, File.ReadAllText(first));
            Assert.StartsWith("#!/usr/bin/env node", JsPluginRunner.Script);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void RunnerScriptDefaultPathLivesUnderTemp()
    {
        string path = JsPluginRunner.EnsureRunnerScript();
        Assert.True(File.Exists(path));
        Assert.StartsWith(Path.GetTempPath(), path, StringComparison.OrdinalIgnoreCase);
    }

    // ── 入口识别与工厂选择 ─────────────────────────────────────────────────

    [Fact]
    public void EntryRulesRecognizeJsAndNodePrefixedEntrypoints()
    {
        Assert.Equal("source.js", NodePluginEntryRules.ExtractEntry("source.js"));
        Assert.Equal("./src/main.mjs", NodePluginEntryRules.ExtractEntry("./src/main.mjs"));
        Assert.Equal("source.js", NodePluginEntryRules.ExtractEntry("node source.js"));
        Assert.Equal("source.js", NodePluginEntryRules.ExtractEntry("node.exe source.js"));
        Assert.Equal("source.js", NodePluginEntryRules.ExtractEntry("\"source.js\""));

        Assert.Null(NodePluginEntryRules.ExtractEntry("demo.exe"));
        Assert.Null(NodePluginEntryRules.ExtractEntry("tcp://127.0.0.1:9000"));
        Assert.Null(NodePluginEntryRules.ExtractEntry("source.ts"));
        Assert.Null(NodePluginEntryRules.ExtractEntry(""));
        Assert.Null(NodePluginEntryRules.ExtractEntry(null));

        Assert.True(NodePluginEntryRules.IsNodeScript("node source.js"));
        Assert.False(NodePluginEntryRules.IsNodeScript("demo.exe"));
    }

    [Fact]
    public void EntryRulesRejectTraversalOutsidePluginDirectory()
    {
        string root = TempRoot("js-entry");
        try
        {
            string pluginDir = Path.Combine(root, "plugins", "demo");
            Directory.CreateDirectory(pluginDir);
            Assert.True(NodePluginEntryRules.IsInsideDirectory(pluginDir, Path.Combine(pluginDir, "source.js")));
            Assert.False(NodePluginEntryRules.IsInsideDirectory(pluginDir, Path.Combine(root, "evil.js")));
            Assert.False(NodePluginEntryRules.IsInsideDirectory(pluginDir, "../evil.js"));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void FactorySelectsJsTransportForJsEntrypoint()
    {
        string root = TempRoot("js-factory");
        try
        {
            var paths = new AppPaths(root);
            string pluginDir = Path.Combine(paths.DataDirectory, "plugins", "demo");
            WritePluginScript(pluginDir, "source.js", "module.exports = {};");
            var factory = new NodePluginTransportFactory(paths);

            IPluginTransport js = factory.Create(Manifest(entrypoint: "source.js"));
            Assert.IsType<JsPluginTransport>(js);

            IPluginTransport process = factory.Create(Manifest(id: "exe", entrypoint: "demo.exe"));
            Assert.IsType<ProcessPluginTransport>(process);

            IPluginTransport socket = factory.Create(Manifest(id: "sock", entrypoint: "tcp://127.0.0.1:9000"));
            Assert.IsType<SocketPluginTransport>(socket);

            Assert.True(NodePluginTransportFactory.IsNodePlugin(Manifest(entrypoint: "source.mjs")));
            Assert.False(NodePluginTransportFactory.IsNodePlugin(Manifest(entrypoint: "demo.exe")));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void FactoryReadsRuntimeMarkerFromRawManifest()
    {
        string root = TempRoot("js-marker");
        try
        {
            var paths = new AppPaths(root);
            string pluginDir = Path.Combine(paths.DataDirectory, "plugins", "marked");
            Directory.CreateDirectory(pluginDir);
            File.WriteAllText(
                Path.Combine(pluginDir, PluginDirectoryRules.ManifestFileName),
                """{"protocolVersion":2,"id":"marked","name":"M","version":"1.0.0","runtime":"node","entrypoint":"source"}""");
            File.WriteAllText(Path.Combine(pluginDir, "source"), "module.exports = {};");

            Assert.True(NodePluginEntryRules.TryReadRuntimeMarker(pluginDir, out string? entry));
            Assert.Equal("source", entry);

            var factory = new NodePluginTransportFactory(paths);
            IPluginTransport transport = factory.Create(Manifest(id: "marked", entrypoint: "source"));
            Assert.IsType<JsPluginTransport>(transport);
        }
        finally
        {
            Cleanup(root);
        }
    }

    // ── 失败收敛（不需要 node） ─────────────────────────────────────────────

    [Fact]
    public async Task MissingNodeConvergesToClearError()
    {
        string root = TempRoot("js-missing-node");
        try
        {
            string pluginDir = Path.Combine(root, "plugin");
            WritePluginScript(pluginDir, "source.js", "module.exports = {};");
            string missingNode = Path.Combine(root, "no-such-node", "node.exe");

            var transport = new JsPluginTransport(pluginDir, "source.js", missingNode);
            Assert.Contains("未安装 Node.js", transport.StartupError);

            // 直接调传输层抛 IOException（供上层诊断），RPC 层则收敛成错误响应，不抛穿到调用方。
            await Assert.ThrowsAsync<IOException>(() => transport.ExchangeAsync("{}"));
            await using var client = new PluginRpcClient(transport, 2_000);
            PluginRpcResponse response = await client.RequestAsync(PluginProtocol.MethodInitialize);
            Assert.True(response.IsError);
            Assert.Contains("未安装 Node.js", response.ErrorMessage);
            await transport.DisposeAsync();
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task RuntimeSurfacesMissingNodeWithoutThrowing()
    {
        string root = TempRoot("js-runtime-node");
        try
        {
            var paths = new AppPaths(root);
            string pluginDir = Path.Combine(paths.DataDirectory, "plugins", "demo");
            WritePluginScript(pluginDir, "source.js", "module.exports = {};");
            string missingNode = Path.Combine(root, "missing", "node.exe");
            var factory = new NodePluginTransportFactory(paths, missingNode);
            var registry = new SingleRegistry(new PluginDescriptor("demo", Manifest(entrypoint: "source.js"), null));
            await using var runtime = new PluginRuntime(registry, factory.Create);

            await runtime.ScanAsync();
            IPluginHost? host = await runtime.StartAsync("demo");

            Assert.Null(host);
            Assert.NotNull(runtime.LastError);
            Assert.Contains("未安装 Node.js", runtime.LastError);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task TransportRejectsEntryOutsidePluginDirectory()
    {
        string root = TempRoot("js-traversal");
        try
        {
            string pluginDir = Path.Combine(root, "plugin");
            Directory.CreateDirectory(pluginDir);
            var transport = new JsPluginTransport(pluginDir, "../escape.js");

            Assert.Contains("必须位于插件目录内", transport.StartupError);
            await Assert.ThrowsAsync<IOException>(() => transport.ExchangeAsync("{}"));
            await transport.DisposeAsync();
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task TransportRejectsMissingEntryFile()
    {
        string root = TempRoot("js-no-entry");
        try
        {
            string pluginDir = Path.Combine(root, "plugin");
            Directory.CreateDirectory(pluginDir);
            var transport = new JsPluginTransport(pluginDir, "source.js");

            Assert.Contains("不存在", transport.StartupError);
            await Assert.ThrowsAsync<IOException>(() => transport.ExchangeAsync("{}"));
            await transport.DisposeAsync();
        }
        finally
        {
            Cleanup(root);
        }
    }

    // ── stub 进程（不需要 node） ────────────────────────────────────────────

    [Fact]
    public async Task StubProcessLinesFlowThroughTransport()
    {
        string root = TempRoot("js-stub");
        try
        {
            string pluginDir = Path.Combine(root, "plugin");
            Directory.CreateDirectory(pluginDir);
            const string response = """{"protocol":2,"id":1,"result":{"protocol":2}}""";
            int spawns = 0;
            var transport = new JsPluginTransport(
                pluginDir,
                "source.js",
                timeoutMs: 200,
                spawn: () => new FakePluginProcess(++spawns == 1 ? null : response));

            // 第一次进程没有应答 → ProcessPluginTransport 重开一次；第二次拿到响应。
            Assert.Equal(
                response,
                await transport.ExchangeAsync("""{"protocol":2,"id":1,"method":"initialize"}"""));
            Assert.Equal(2, spawns);
            await transport.DisposeAsync();
        }
        finally
        {
            Cleanup(root);
        }
    }

    // ── 真实 node 端到端（无 node 条件返回） ────────────────────────────────

    [Fact]
    public async Task NodeEndToEndRunsScriptPlugin()
    {
        if (!NodeRuntime.TryLocate(null, out string nodePath, out _)) return;

        string root = TempRoot("js-e2e");
        try
        {
            string pluginDir = Path.Combine(root, "plugins", "demo");
            WritePluginScript(pluginDir, "source.js", """
            // 插件自己的日志不能污染协议：runner 会把 console 改道 stderr。
            console.log('plugin loaded in node runner');

            module.exports = {
              initialize: () => ({ protocol: 2 }),
              searchSongs: (request) => {
                if (request.keyword !== '夜航') return [];
                return [{
                  id: 'song-1', title: '夜航西飞', artist: '陈粒', album: '洄游',
                  duration: 240, picUrl: 'https://img.example/1.png', internal: { realId: 42 },
                }];
              },
              getLyrics: (request) => ({
                lrc: '[00:01.00]' + request.song.title,
                tlrc: '[00:01.00]translation',
                rlrc: '[00:01.00]roma',
              }),
              getPlayUrl: (args) => ({ url: 'https://cdn.example/1.mp3' }),
              getPlaylists: () => [{ id: 'p1', name: '歌单', count: 2 }],
              getPlaylistSongs: () => [{ id: 'song-2', title: '列表歌', artist: 'A', duration: 90000 }],
            };
            """);
            File.WriteAllText(
                Path.Combine(pluginDir, PluginDirectoryRules.ManifestFileName),
                """{"protocolVersion":2,"id":"demo","name":"Demo","version":"1.0.0","entrypoint":"source.js"}""");

            var transport = new JsPluginTransport(pluginDir, "source.js", nodePath, timeoutMs: 20_000);
            Assert.Equal("", transport.StartupError);
            Assert.NotNull(transport.RunnerScriptPath);
            Assert.NotNull(transport.NodePath);

            await using (transport)
            await using (var client = new PluginRpcClient(transport, 20_000))
            await using (var host = new PluginMusicHost(Manifest(entrypoint: "source.js"), client))
            {
                Assert.True(await host.InitializeAsync());

                PluginRpcSong song = Assert.Single(await host.SearchAsync("夜航"));
                Assert.Equal("song-1", song.Id);
                Assert.Equal("夜航西飞", song.Title);
                Assert.Equal("陈粒", song.Artist);
                Assert.Equal("洄游", song.Album);
                Assert.Equal(240_000, song.DurationMs); // 秒 → 毫秒（与 LyricoSongParser 同阈值）
                Assert.Equal("https://img.example/1.png", song.CoverUrl);
                Assert.NotNull(song.Extra);
                Assert.Equal("42", song.Extra!["realId"]);
                Assert.Contains("realId", song.Extra["_internal"]!);

                PluginPayloads.LyricsStreams? lyrics = await host.GetLyricsAsync(song);
                Assert.NotNull(lyrics);
                Assert.Equal("[00:01.00]夜航西飞", lyrics!.Lrc);
                Assert.Equal("[00:01.00]translation", lyrics.Translation);
                Assert.Equal("[00:01.00]roma", lyrics.Roma);

                Assert.Equal("https://cdn.example/1.mp3", await host.GetPlayUrlAsync(song));

                PluginPayloads.PluginRpcPlaylist playlist = Assert.Single(await host.GetPlaylistsAsync());
                Assert.Equal("p1", playlist.Id);
                Assert.Equal("歌单", playlist.Name);
                Assert.Equal(2, playlist.Count);

                PluginRpcSong playlistSong = Assert.Single(await host.GetPlaylistSongsAsync("p1"));
                Assert.Equal("song-2", playlistSong.Id);
                Assert.Equal(90_000, playlistSong.DurationMs); // 毫秒值原样保留
            }
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task NodeEndToEndReportsPluginErrorsAsProtocolErrors()
    {
        if (!NodeRuntime.TryLocate(null, out string nodePath, out _)) return;

        string root = TempRoot("js-e2e-errors");
        try
        {
            string pluginDir = Path.Combine(root, "plugins", "boom");
            WritePluginScript(pluginDir, "source.js", """
            module.exports = {
              searchSongs: () => { throw new Error('插件内部炸了'); },
            };
            """);

            var transport = new JsPluginTransport(pluginDir, "source.js", nodePath, timeoutMs: 20_000);
            await using (transport)
            await using (var client = new PluginRpcClient(transport, 20_000))
            await using (var host = new PluginMusicHost(Manifest(id: "boom", entrypoint: "source.js"), client))
            {
                Assert.True(await host.InitializeAsync());

                // 脚本抛错 → runner 回 -32000；宿主侧收敛为空列表 + LastError，不抛异常。
                Assert.Empty(await host.SearchAsync("x"));
                Assert.Contains("插件内部炸了", host.LastError);

                // 未导出 getLyrics → -32601，同样收敛。
                Assert.Null(await host.GetLyricsAsync(new PluginRpcSong("1", "boom", "歌")));
                Assert.Contains("未导出", host.LastError);

                // 未知方法：直接看协议错误码。
                PluginRpcResponse response = await client.RequestAsync("fly");
                Assert.True(response.IsError);
                Assert.Equal(PluginProtocol.ErrMethodNotFound, response.ErrorCode);
                Assert.Contains("不支持的方法", response.ErrorMessage);
            }
        }
        finally
        {
            Cleanup(root);
        }
    }
}
