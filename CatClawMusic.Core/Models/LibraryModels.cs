using CatClawMusic.Core.Remote;

namespace CatClawMusic.Core.Models;

/// <summary>Albums 表一行。线上库同时存在 Title/Name、Year/ReleaseYear 两组历史列，照抄不合并。</summary>
public sealed record Album
{
    public int Id { get; init; }
    public string Title { get; init; } = "";
    public string Name { get; init; } = "";
    public string Artist { get; init; } = "";
    public string? CoverArtPath { get; init; }
    public int SongCount { get; init; }
    public int Year { get; init; }
    public int ArtistId { get; init; }
    public string? Cover { get; init; }
    public int ReleaseYear { get; init; }
}

/// <summary>Artists 表一行；SongCount 是查询时算出来的展示字段，不落库。</summary>
public sealed record Artist
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public string? Cover { get; init; }
    public string? Gender { get; init; }
    public string? Birthday { get; init; }
    public string? Region { get; init; }
    public string? Description { get; init; }
    public int SongCount { get; init; }
}

public sealed record Playlist
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public long CreatedAt { get; init; }
    public long UpdatedAt { get; init; }
    public int SongCount { get; init; }
    public bool IsSystem { get; init; }
    public int SortOrder { get; init; }
}

public sealed record PlaylistSong
{
    public int Id { get; init; }
    public int PlaylistId { get; init; }
    public int SongId { get; init; }
    public int Position { get; init; }
}

public sealed record PlayHistoryEntry
{
    public int Id { get; init; }
    public int SongId { get; init; }
    public long PlayedAt { get; init; }
    public int PlayCount { get; init; }
}

/// <summary>远程音乐服务连接配置（Subsonic / WebDAV / SMB / 猫爪服务器）。</summary>
public sealed record ConnectionProfile
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public ProtocolType Protocol { get; init; }
    public string Host { get; init; } = "";
    public int Port { get; init; }
    public string UserName { get; init; } = "";
    public string Password { get; init; } = "";
    public string BasePath { get; init; } = "";
    public bool IsEnabled { get; init; } = true;
    public string? ApiVersion { get; init; }
    public string? ClientName { get; init; }
    public bool UseHttps { get; init; }
    public string? DomainName { get; init; }
    public string? ShareName { get; init; }
    public int ServerType { get; init; }

    public int EffectivePort => Port > 0 ? Port : RemoteSourceRules.DefaultPort(Protocol, UseHttps);

    /// <summary>与 Android `ConnectionProfile.origin` 同规则。</summary>
    public string Origin => $"{(UseHttps ? "https" : "http")}://{Host}:{EffectivePort}";

    /// <summary>与 Android `ConnectionProfile.baseUrl()` 同规则：BasePath 去掉尾部斜杠。</summary>
    public string BaseUrl()
    {
        string path = BasePath.Trim().TrimEnd('/');
        if (path.Length == 0 || path == "/") return Origin;
        if (!path.StartsWith('/')) path = "/" + path;
        return Origin + path;
    }
}
