using System.Globalization;
using System.Text;

namespace CatClawMusic.Core.Net;

/// <summary>
/// URL 内嵌凭据（<c>http://user:pass@host/…</c>）的统一处理，逐条对齐 Android <c>core/net/UrlCredentials.kt</c>。
///
/// WebDAV 的播放/下载地址会带 userinfo，但无论 <c>HttpClient</c> 还是 Windows 的 XAML 图片加载器
/// 都**不会**把它变成 <c>Authorization</c> 头 —— 真机/桌面表现都是「地址明明对、每次 401」。
/// 抽到 Core 后取流、下载、歌词、封面、联网搜索的抓取可以共用同一份逻辑
/// （Data/Remote 现有的两处内联实现语义一致：<see cref="Split"/> 去 userinfo + Basic 头）。
/// </summary>
public static class UrlCredentials
{
    /// <summary>
    /// 拆出「去掉凭据的 URL」与「该带的 Basic 头」；无 userinfo 时头为 null。
    /// </summary>
    public static (string Url, string? Authorization) Split(string? url)
    {
        if (string.IsNullOrEmpty(url)) return (url ?? "", null);

        int schemeEnd = url.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0) return (url, null);

        int authorityStart = schemeEnd + 3;
        int authorityEnd = url.IndexOf('/', authorityStart);
        if (authorityEnd < 0) authorityEnd = url.Length;

        int at = url.LastIndexOf('@', Math.Max(0, authorityEnd - 1));
        if (at <= authorityStart) return (url, null);

        string userInfo = PercentDecode(url[authorityStart..at]);
        int colon = userInfo.IndexOf(':');
        string credential = colon < 0
            ? userInfo + ":"
            : userInfo[..colon] + ":" + userInfo[(colon + 1)..];

        string header = "Basic " +
                        Convert.ToBase64String(Encoding.UTF8.GetBytes(credential));
        return (url[..authorityStart] + url[(at + 1)..], header);
    }

    /// <summary>
    /// 只解 <c>%XX</c>：<c>Uri.UnescapeDataString</c> 与 <c>URLDecoder</c> 的差异在 <c>+</c>，
    /// 而密码里的加号不能被改坏（Android 注释里的坑）。
    /// </summary>
    public static string PercentDecode(string? value)
    {
        if (string.IsNullOrEmpty(value) || !value.Contains('%')) return value ?? "";

        var output = new StringBuilder(value.Length);
        int i = 0;
        while (i < value.Length)
        {
            char current = value[i];
            if (current == '%' &&
                i + 2 < value.Length &&
                TryHexByte(value[i + 1], value[i + 2], out byte first))
            {
                // 连续 %XX 先攒成字节串，才能还原多字节字符（如中文）。
                var bytes = new List<byte>(4) { first };
                int j = i + 3;
                while (j + 2 < value.Length &&
                       value[j] == '%' &&
                       TryHexByte(value[j + 1], value[j + 2], out byte next))
                {
                    bytes.Add(next);
                    j += 3;
                }
                output.Append(Encoding.UTF8.GetString(bytes.ToArray()));
                i = j;
                continue;
            }

            output.Append(current);
            i++;
        }
        return output.ToString();
    }

    private static bool TryHexByte(char high, char low, out byte value)
    {
        value = 0;
        if (!TryHexDigit(high, out int h) || !TryHexDigit(low, out int l)) return false;
        value = (byte)((h << 4) | l);
        return true;
    }

    private static bool TryHexDigit(char c, out int value)
    {
        value = c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'a' and <= 'f' => c - 'a' + 10,
            >= 'A' and <= 'F' => c - 'A' + 10,
            _ => -1,
        };
        return value >= 0;
    }

    /// <summary>构造 Basic 头（无凭据时返回 null），供只拿到分段用户名/密码的调用方使用。</summary>
    public static string? BasicHeader(string? user, string? password)
    {
        if (string.IsNullOrEmpty(user) && string.IsNullOrEmpty(password)) return null;
        string credential = (user ?? "") + ":" + (password ?? "");
        return "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(credential));
    }

    /// <summary>把用户/密码嵌入 URL 的 authority（对齐 Android WebDAV 侧车 URL 的构造形态）。</summary>
    public static string Embed(string url, string? user, string? password)
    {
        if (string.IsNullOrEmpty(user)) return url ?? "";
        int schemeEnd = (url ?? "").IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0) return url ?? "";
        int authorityStart = schemeEnd + 3;
        string authority = Uri.EscapeDataString(user) + ":" + Uri.EscapeDataString(password ?? "");
        return url![..authorityStart] + authority + "@" + url[authorityStart..];
    }

    /// <summary>是否含 userinfo（不解析、不建 Uri）。</summary>
    public static bool HasEmbeddedCredentials(string? url)
    {
        if (string.IsNullOrEmpty(url)) return false;
        int schemeEnd = url.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0) return false;
        int authorityStart = schemeEnd + 3;
        int authorityEnd = url.IndexOf('/', authorityStart);
        if (authorityEnd < 0) authorityEnd = url.Length;
        return url.LastIndexOf('@', Math.Max(0, authorityEnd - 1)) > authorityStart;
    }
}
