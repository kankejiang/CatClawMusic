using System.Globalization;

namespace CatClawMusic.Core.Download;

/// <summary>
/// <c>Range</c> / <c>Content-Range</c> 的纯解析与区间计算。
///
/// 断点续传只有两类算术：向服务器要「从第 N 字节起」的一段，以及从响应里读出
/// 「这一段是多长、整个文件多长」。把它们放在 Core 是为了能脱离网络单测 ——
/// 真机上写错一个偏移，表现是文件悄悄坏掉而不报错。
/// </summary>
public static class DownloadRanges
{
    /// <summary>总长未知（HTTP 200 且没有 Content-Length，或 206 的 <c>/*</c>）。</summary>
    public const long UnknownTotal = -1;

    /// <summary><c>Range</c> 头的值；从 0 开始不发头（服务器按整段回 200）。</summary>
    public static string? HeaderValue(long from) =>
        from > 0 ? "bytes=" + from.ToString(CultureInfo.InvariantCulture) + "-" : null;

    /// <summary>
    /// 解析 <c>bytes 100-299/300</c>。total 为 <c>*</c> 时未知（返回 null）。
    /// 无法解析返回 false，调用方按「总长未知」处理而不是抛错。
    /// </summary>
    public static bool TryParseContentRange(string? header, out long start, out long? total)
    {
        start = 0;
        total = null;
        if (string.IsNullOrWhiteSpace(header)) return false;

        string text = header.Trim();
        int space = text.IndexOf(' ');
        if (space > 0) text = text[(space + 1)..].Trim(); // 去掉 "bytes" 前缀（大小写不敏感地忽略）

        int slash = text.IndexOf('/');
        if (slash < 0) return false;
        string rangePart = text[..slash].Trim();
        string totalPart = text[(slash + 1)..].Trim();

        int dash = rangePart.IndexOf('-');
        if (dash <= 0) return false;
        if (!long.TryParse(rangePart[..dash].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedStart))
            return false;
        if (parsedStart < 0) return false;

        if (totalPart == "*")
        {
            total = null;
        }
        else
        {
            if (!long.TryParse(totalPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedTotal) ||
                parsedTotal < 0)
                return false;
            total = parsedTotal;
        }

        start = parsedStart;
        return true;
    }

    /// <summary>按 206 的 Content-Range 与 Content-Length 推出总长；未知返回 <see cref="UnknownTotal"/>。</summary>
    public static long TotalAfterResume(long? rangeTotal, long? contentLength, long resumeFrom)
    {
        if (rangeTotal is > 0) return rangeTotal.Value;
        if (contentLength is > 0) return resumeFrom + contentLength.Value;
        return UnknownTotal;
    }

    /// <summary>一次会话是否已下完整：总长未知时以 EOF 为准（与 Android 同语义）。</summary>
    public static bool IsComplete(long written, long total) => total <= 0 || written == total;

    /// <summary>
    /// 把 <c>[from, total)</c> 切成不超过 <paramref name="maxBytes"/> 的分片，返回**含两端**的区间。
    /// 总长未知时只给起点（To = <see cref="UnknownTotal"/>），供后续分段下载使用。
    /// </summary>
    public static (long From, long To) Segment(long from, long total, long maxBytes)
    {
        long start = Math.Max(0, from);
        if (total <= 0 || maxBytes <= 0) return (start, UnknownTotal);
        long end = Math.Min(total, start + maxBytes) - 1;
        return end < start ? (start, UnknownTotal) : (start, end);
    }
}
