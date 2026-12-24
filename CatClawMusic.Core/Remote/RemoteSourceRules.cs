using CatClawMusic.Core.Models;

namespace CatClawMusic.Core.Remote;

/// <summary>
/// 远程音源纯规则：默认端口、媒体扩展名、侧车文件与文件名派生。
/// 不联网、不碰数据库，Data 的 WebDAV/Subsonic 客户端共用这一份。
/// </summary>
public static class RemoteSourceRules
{
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".m4a", ".aac", ".wav", ".ogg", ".opus", ".ape", ".wma", ".aif", ".aiff",
    };

    private static readonly HashSet<string> LyricsExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".lrc", ".ttml", ".xml", ".krc", ".qrc",
    };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".bmp",
    };

    public static int DefaultPort(ProtocolType protocol, bool useHttps) => protocol switch
    {
        ProtocolType.Navidrome => 4535,
        ProtocolType.SMB => 445,
        // Emby 与 Jellyfin 默认 8096（启用 HTTPS 时沿用 8920，与各自默认安装一致）
        ProtocolType.Emby or ProtocolType.Jellyfin => useHttps ? 8920 : 8096,
        ProtocolType.Plex => 32400,
        ProtocolType.Dlna => 1900,
        ProtocolType.Nfs => 2049,
        ProtocolType.Sftp => 22,
        ProtocolType.Ftp => 21,
        _ => useHttps ? 443 : 80,
    };

    public static bool IsAudioFile(string nameOrPath) =>
        AudioExtensions.Contains(ExtensionOf(nameOrPath));

    public static bool IsLyricsSidecar(string nameOrPath) =>
        LyricsExtensions.Contains(ExtensionOf(nameOrPath));

    public static bool IsImageSidecar(string nameOrPath) =>
        ImageExtensions.Contains(ExtensionOf(nameOrPath));

    /// <summary>远端文件名 → 歌曲标题：去路径、去 query、去扩展名。</summary>
    public static string TitleFromFileName(string nameOrPath)
    {
        string name = LastSegment(nameOrPath);
        string ext = ExtensionOf(name);
        return ext.Length > 0 && name.Length > ext.Length ? name[..^ext.Length] : name;
    }

    /// <summary>远端目录，统一用 `/`；根目录返回 `/`。</summary>
    public static string ParentDirectory(string path)
    {
        string clean = path.Replace('\\', '/').TrimEnd('/');
        int slash = clean.LastIndexOf('/');
        return slash < 0 ? "/" : slash == 0 ? "/" : clean[..slash];
    }

    /// <summary>同目录 + 同名（不含扩展名）的侧车键，用于歌词/封面配对。</summary>
    public static string SidecarKey(string path)
    {
        string parent = ParentDirectory(path);
        string title = TitleFromFileName(path);
        return parent == "/" ? "/" + title : parent + "/" + title;
    }

    public static string LastSegment(string nameOrPath)
    {
        string clean = nameOrPath.Replace('\\', '/').TrimEnd('/');
        int query = clean.IndexOfAny(new[] { '?', '#' });
        if (query >= 0) clean = clean[..query];
        int slash = clean.LastIndexOf('/');
        return slash >= 0 ? clean[(slash + 1)..] : clean;
    }

    public static string ExtensionOf(string nameOrPath)
    {
        string name = LastSegment(nameOrPath);
        int dot = name.LastIndexOf('.');
        return dot >= 0 ? name[dot..] : "";
    }
}
