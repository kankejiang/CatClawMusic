using System.Text.Json;

namespace CatClawMusic.Core.Backup;

/// <summary>
/// 备份内容勾选。位序与 Android 端 <c>BackupItems</c>、旧版 Windows 备份文件一致，不能调整：
/// 备份文件是跨端交换物，Android 读 PC 备份时按同名位判断勾选。
/// </summary>
[Flags]
public enum BackupItems
{
    None = 0,
    Playlists = 1 << 0,
    PlayHistory = 1 << 1,
    Favorites = 1 << 2,
    Artists = 1 << 3,
    LlmConfigs = 1 << 4,
    ArtistCovers = 1 << 5,
    ChatHistory = 1 << 6,
    AiMemory = 1 << 7,
    All = Playlists | PlayHistory | Favorites | Artists | LlmConfigs | ArtistCovers | ChatHistory | AiMemory,
}

/// <summary>备份目录里的一个文件。SizeText 供列表页直接显示，View 不再自己算大小。</summary>
public sealed record BackupFileInfo(string Path, string Name, long SizeBytes = 0)
{
    public string SizeText => FormatSize(SizeBytes);

    private static string FormatSize(long bytes) => bytes switch
    {
        < 0 => "0 B",
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.#} GB",
    };
}

/// <summary>创建/恢复进度：0-100 的百分比 + 给用户看的一句话。</summary>
public sealed record BackupProgress(int Percent, string Message);

/// <summary>
/// 备份主档。字段名逐条钉住 camelCase 落盘格式（<c>backup.json</c>），
/// 与 Android 端、旧版 Windows 端一致 —— 备份文件可以在两端之间互相恢复。
/// 本端不备份的 AI / 聊天 / 长期记忆字段保留为空值，只为让对端读得懂。
/// </summary>
public sealed class BackupData
{
    public string Version { get; set; } = "1.0";

    /// <summary>ISO-8601 本地时间串。用 string 存而不是 DateTime：对端写出来的旧格式（空格分隔）也要吃得下。</summary>
    public string CreatedAt { get; set; } = "";

    public List<PlaylistBackupEntry> Playlists { get; set; } = [];
    public List<PlaylistSongBackupEntry> PlaylistSongs { get; set; } = [];
    public List<PlayHistoryBackupEntry> PlayHistory { get; set; } = [];
    public List<FavoriteBackupEntry> Favorites { get; set; } = [];
    public List<ArtistBackupEntry> Artists { get; set; } = [];
    public List<ArtistCoverBackupEntry> ArtistCovers { get; set; } = [];

    /// <summary>对端的 LLM 配置原样保留；本端不写（保持空数组），读取时也只透传不消费。</summary>
    public List<JsonElement> LlmConfigs { get; set; } = [];
    public string? CurrentConfigName { get; set; }
    public string? CurrentAgentId { get; set; }
    public List<ChatMessageBackupEntry> ChatMessages { get; set; } = [];
    public string? AiMemoryContent { get; set; }
}

public sealed class PlaylistBackupEntry
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public long CreatedAt { get; set; }
    public long UpdatedAt { get; set; }
    public int SongCount { get; set; }
    public bool IsSystem { get; set; }
    public int SortOrder { get; set; }
}

public sealed class PlaylistSongBackupEntry
{
    public int PlaylistId { get; set; }
    public int SongId { get; set; }
    public string? SongTitle { get; set; }
    public string? SongArtist { get; set; }
    public int Position { get; set; }
}

public sealed class PlayHistoryBackupEntry
{
    public int SongId { get; set; }
    public string? SongTitle { get; set; }
    public string? SongArtist { get; set; }
    public int PlayCount { get; set; }
    public long PlayedAt { get; set; }
}

public sealed class FavoriteBackupEntry
{
    public int SongId { get; set; }
    public string? SongTitle { get; set; }
    public string? SongArtist { get; set; }
    public long AddedAt { get; set; }
}

public sealed class ArtistBackupEntry
{
    public string Name { get; set; } = "";
    public string? Gender { get; set; }
    public string? Birthday { get; set; }
    public string? Region { get; set; }
    public string? Description { get; set; }
}

public sealed class ArtistCoverBackupEntry
{
    public string ArtistName { get; set; } = "";
    public string FileName { get; set; } = "";
}

public sealed class ChatMessageBackupEntry
{
    public int Id { get; set; }
    public string Role { get; set; } = "";
    public string Content { get; set; } = "";
    public long Timestamp { get; set; }
}
