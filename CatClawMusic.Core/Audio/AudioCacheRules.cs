using System.Security.Cryptography;
using System.Text;

namespace CatClawMusic.Core.Audio;

/// <summary>缓存条目的纯数据投影（文件名/大小/最后访问时间；Data 层从文件系统读出）。</summary>
public sealed record AudioCacheEntry(string Key, long SizeBytes, DateTimeOffset LastAccess);

/// <summary>
/// 远程音频流式缓存的纯规则，对齐 Android <c>core/audio/AudioCache.kt</c> + <c>data/settings/CacheSettings.kt</c>：
/// 缓存键（URL 的 SHA256 前 16 位十六进制 + 扩展名）、上限钳位（100..15000 MB，默认 500）、
/// 预缓冲秒数、<c>.part</c> 临时文件命名、超限时按 LRU 生成淘汰清单。
///
/// **Windows 现状：这批规则缺失**（Data/Audio 只有播放与效果链，没有流式缓存服务；
/// WebDAV/SMB 走整文件下载缓存 <c>RemoteTrackCache</c>）。本轮只补纯规则，
/// 真正的磁盘读写在 Data 层，接线时照 Android 语义即可。
/// </summary>
public static class AudioCacheRules
{
    /// <summary>默认缓存上限（MB），与 Android <c>AudioCache.DEFAULT_CACHE_SIZE_MB</c> 同值。</summary>
    public const int DefaultCacheSizeMb = 500;

    /// <summary>下限（MB），与 Android <c>CacheSettings.MIN_MB</c> 同值。</summary>
    public const int MinCacheSizeMb = 100;

    /// <summary>上限（MB），与 Android <c>CacheSettings.MAX_MB</c> 同值。</summary>
    public const int MaxCacheSizeMb = 15_000;

    /// <summary>播放前预缓冲秒数（Android <c>PRE_BUFFER_SECONDS</c>）。</summary>
    public const int PreBufferSeconds = 10;

    /// <summary>缓存键里十六进制摘要的字符数（SHA256 前 16 个十六进制字符）。</summary>
    public const int KeyHexLength = 16;

    /// <summary>拿不到可用扩展名时的兜底扩展名（Android <c>BIN</c>）。</summary>
    public const string DefaultExtension = ".bin";

    /// <summary>未完成文件的临时后缀（Android 用同目录 <c>&lt;key&gt;.part</c>）。</summary>
    public const string PartExtension = ".part";

    /// <summary>把 MB 值钳到 100..15000。</summary>
    public static int ClampSizeMb(int megabytes) => Math.Clamp(megabytes, MinCacheSizeMb, MaxCacheSizeMb);

    /// <summary>MB → 字节（钳位后换算，避免负数/超大溢出）。</summary>
    public static long SizeBytes(int megabytes) => ClampSizeMb(megabytes) * 1024L * 1024L;

    /// <summary>
    /// 缓存键：URL 的 SHA256 十六进制**前 16 位** + 小写扩展名（拿不到则 <c>.bin</c>）。
    /// 与 Android <c>AudioCache.cacheKey</c> 一致（同 URL 在不同查询串下是同一个缓存）。
    /// </summary>
    public static string CacheKey(string? url)
    {
        string value = url ?? "";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        var builder = new StringBuilder(KeyHexLength + 8);
        for (int i = 0; i < KeyHexLength / 2; i++)
        {
            builder.Append(hash[i].ToString("x2"));
        }
        builder.Append(ExtensionOfUrl(value));
        return builder.ToString();

    }

    /// <summary>
    /// URL → 缓存文件扩展名（含点、小写）。只认最后一段路径里 1..10 位的字母/数字扩展名；
    /// 查询串与片段先剥掉（Android 的 <c>substringBefore('?')</c> 同义）。
    /// </summary>
    public static string ExtensionOfUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return DefaultExtension;

        string path = url;
        int query = path.IndexOfAny(new[] { '?', '#' });
        if (query >= 0) path = path[..query];
        int slash = path.LastIndexOf('/');
        int dot = path.LastIndexOf('.');
        if (dot < 0 || dot < slash) return DefaultExtension;

        string extension = path[(dot + 1)..].ToLowerInvariant();
        if (extension.Length is < 1 or > 10) return DefaultExtension;
        foreach (char c in extension)
        {
            if (!char.IsLetterOrDigit(c)) return DefaultExtension;
        }
        return "." + extension;
    }

    /// <summary>未完成文件的临时名：<c>&lt;key&gt;.part</c>（与缓存文件同目录，成功后原子改名）。</summary>
    public static string PartFileName(string key) => (key ?? "") + PartExtension;

    /// <summary>
    /// 超限淘汰计划：按最后访问时间从旧到新给出要删除的缓存键，直到总量 ≤ <paramref name="maxBytes"/>。
    /// <c>.part</c> 未完成文件不计入（也不删，避免踩正在写的流）；同时间戳用 key 排序保证确定性。
    /// 未超限时返回空列表。
    /// </summary>
    public static IReadOnlyList<string> PlanEviction(
        IEnumerable<AudioCacheEntry>? entries,
        long maxBytes)
    {
        var result = new List<string>();
        if (entries is null) return result;

        List<AudioCacheEntry> files = entries
            .Where(entry => entry is not null &&
                            !entry.Key.EndsWith(PartExtension, StringComparison.OrdinalIgnoreCase))
            .ToList();
        long total = files.Sum(entry => Math.Max(0, entry.SizeBytes));
        if (maxBytes <= 0 || total <= maxBytes) return result;

        foreach (AudioCacheEntry entry in files
                     .OrderBy(entry => entry.LastAccess)
                     .ThenBy(entry => entry.Key, StringComparer.Ordinal))
        {
            if (total <= maxBytes) break;
            if (result.Contains(entry.Key, StringComparer.Ordinal)) continue;
            result.Add(entry.Key);
            total -= Math.Max(0, entry.SizeBytes);
        }
        return result;
    }
}
