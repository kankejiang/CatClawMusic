using System.Text.RegularExpressions;

namespace CatClawMusic.Core.Netease;

/// <summary>
/// 从用户粘贴的内容里取出网易云歌单 ID，逐行对齐 Android <c>NeteasePlaylistLink.kt</c>。
///
/// 用户实际会粘的东西至少有四种，都得认：
/// - 纯 ID：<c>3778678</c>
/// - 网页链接：<c>https://music.163.com/playlist?id=3778678&amp;userid=1</c>
/// - 分享短链：<c>https://y.music.163.com/m/playlist?id=3778678&amp;userid=1</c>
/// - 分享文案：<c>分享歌单《热歌榜》: https://music.163.com/playlist?id=3778678 (来自@网易云音乐)</c>
///
/// 只认 <c>playlist</c> 这一种路径：同一串分享文案里常同时出现 <c>userid=</c>、<c>song?id=</c>、
/// <c>album?id=</c>，放宽成「任意 id=数字」会把用户 id 当成歌单 id，导入出来是个空歌单。
/// </summary>
public static class NeteasePlaylistLink
{
    /// <summary>
    /// 歌单 ID 至少 4 位。真实 ID 早就过了 6 位，但 4 位这个下界只用来挡
    /// <c>id=1</c> 这类明显是别的对象的数字，不做更强校验（防止平台改号段后误伤）。
    /// </summary>
    private static readonly Regex PlaylistUrl = new(
        @"playlist(?:\?|/)(?:[^#\s]*?[?&])?id=(\d{4,})",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary><c>.../playlist/3778678</c> 这种路径式链接（国际版、部分分享格式）。</summary>
    private static readonly Regex PlaylistPath = new(
        @"playlist/(\d{4,})(?:[/?#]|$)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex PlainId = new(@"^\d{4,}$", RegexOptions.Compiled);

    /// <returns>歌单 ID 字符串；找不到返回 null，调用方据此提示「链接里没有歌单」。</returns>
    public static string? Parse(string? raw)
    {
        string text = (raw ?? "").Trim();
        if (text.Length == 0) return null;

        if (PlainId.IsMatch(text)) return text;

        Match urlMatch = PlaylistUrl.Match(text);
        if (urlMatch.Success) return urlMatch.Groups[1].Value;

        Match pathMatch = PlaylistPath.Match(text);
        if (pathMatch.Success) return pathMatch.Groups[1].Value;

        return null;
    }
}
