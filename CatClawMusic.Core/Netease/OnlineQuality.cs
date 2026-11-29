namespace CatClawMusic.Core.Netease;

/// <summary>网易云音质档，顺序与 Android `NeteasePlaylistClient.Quality` 一致。</summary>
public enum OnlineQuality
{
    Standard = 0,
    Exhigh = 1,
    Lossless = 2,
    Hires = 3,
    Jyeffect = 4,
}

public static class OnlineQualityRules
{
    public static string DisplayName(this OnlineQuality quality) => quality switch
    {
        OnlineQuality.Standard => "标准 128k",
        OnlineQuality.Exhigh => "极高 320k",
        OnlineQuality.Lossless => "无损",
        OnlineQuality.Hires => "Hi-Res",
        OnlineQuality.Jyeffect => "高清臻音",
        _ => "极高 320k",
    };

    public static string EapiLevel(this OnlineQuality quality) => quality switch
    {
        OnlineQuality.Standard => "standard",
        OnlineQuality.Exhigh => "exhigh",
        OnlineQuality.Lossless => "lossless",
        OnlineQuality.Hires => "hires",
        OnlineQuality.Jyeffect => "jyeffect",
        _ => "exhigh",
    };

    public static int WebBitrate(this OnlineQuality quality) => quality switch
    {
        OnlineQuality.Standard => 128_000,
        OnlineQuality.Exhigh => 320_000,
        _ => 999_000,
    };

    public static OnlineQuality Next(this OnlineQuality quality) =>
        quality == OnlineQuality.Jyeffect ? OnlineQuality.Standard : (OnlineQuality)((int)quality + 1);

    /// <summary>降档顺序：偏好档 → 更低档 → 标准；不会向上越权。</summary>
    public static IReadOnlyList<OnlineQuality> Ladder(this OnlineQuality preferred)
    {
        var result = new List<OnlineQuality>();
        for (int i = (int)preferred; i >= 0; i--)
            result.Add((OnlineQuality)i);
        return result;
    }

    /// <summary>未登录时无损及以上会被风控，请求直接压到极高。</summary>
    public static OnlineQuality ForRequest(this OnlineQuality preferred, bool loggedIn) =>
        !loggedIn && (int)preferred >= (int)OnlineQuality.Lossless
            ? OnlineQuality.Exhigh
            : preferred;
}
