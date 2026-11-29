using System.Globalization;

namespace CatClawMusic.Core.Stats;

/// <summary>
/// 听歌统计的日期/小时/歌曲键，与 Android 端 `PlayStatRules` 保持完全相同的字符串形状。
/// 键写错不会报错，只会让统计页悄悄变成另一份数据，因此单独放在 Core 并有测试钉住。
/// </summary>
public sealed record PlayStatKeys(string Date, string DateHour, string DateSong, int Hour, bool Night);

public static class PlayStatRules
{
    public const int NightStartHour = 21;
    public const int NightEndHour = 5;

    public static bool IsNight(int hour) => hour >= NightStartHour || hour < NightEndHour;

    public static PlayStatKeys KeysFor(long epochSeconds, int songId, TimeZoneInfo? zone = null)
    {
        TimeZoneInfo actual = zone ?? TimeZoneInfo.Local;
        DateTimeOffset time = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(epochSeconds), actual);
        string date = time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string hour = time.ToString("HH", CultureInfo.InvariantCulture);
        return new PlayStatKeys(
            Date: date,
            DateHour: $"{date} {hour}",
            DateSong: $"{date}|{songId}",
            Hour: time.Hour,
            Night: IsNight(time.Hour));
    }
}
