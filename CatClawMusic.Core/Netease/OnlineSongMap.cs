using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;

namespace CatClawMusic.Core.Netease;

/// <summary>
/// 在线（网易云）曲目 → 本地 Song 的映射规则，给在线音乐页与全局搜索共用：
/// 负数 id 与 <c>netease:&lt;trackId&gt;</c> 的 RemoteId 是播放侧识别在线曲的唯一依据。
/// </summary>
public static class OnlineSongMap
{
    public const string RemoteIdPrefix = "netease:";

    /// <summary>在线曲的本地 Song.Id：网易 id 取负（本地正数，互不冲突）；解析不了返回 -1。</summary>
    public static int SongIdFor(string? trackId)
    {
        if (!long.TryParse(trackId, out long value) || value <= 0 || value > int.MaxValue) return -1;
        return -(int)value;
    }

    public static string RemoteId(string trackId) => RemoteIdPrefix + trackId;

    public static bool IsNeteaseRemoteId(string? remoteId) =>
        remoteId is not null && remoteId.StartsWith(RemoteIdPrefix, StringComparison.Ordinal);

    /// <summary>从 <c>netease:&lt;id&gt;</c> 取回网易 id；不是在线曲返回空串。</summary>
    public static string TrackId(string? remoteId) =>
        IsNeteaseRemoteId(remoteId) ? remoteId![RemoteIdPrefix.Length..] : "";

    /// <summary>把在线曲映射成可交给播放器的 Song（File 指向解析出的流地址）。</summary>
    public static Song ToSong(
        OnlineTrack track,
        string streamUrl,
        string? lyricsPath = null) => new()
    {
        Id = SongIdFor(track.Id),
        Title = track.Title,
        Artist = track.Artist,
        Album = track.Album,
        DurationSeconds = track.DurationSeconds,
        FilePath = streamUrl,
        CoverArtPath = track.CoverUrl,
        LyricsPath = lyricsPath,
        Source = SongSource.Cache,
        Protocol = ProtocolType.WebDAV,
        RemoteId = RemoteId(track.Id),
    };
}
