using CatClawMusic.Core.Models;

namespace CatClawMusic.Core.Remote;

/// <summary>
/// SMB 路径规则：把连接配置里的 Host + BasePath 归一成 UNC。
/// BasePath 的第一段默认就是共享名；显式填写 ShareName 时以 ShareName 为准。
/// 这里只做字符串处理，不联网，方便 Data 层和 UI 共用。
/// </summary>
public static class SmbPath
{
    public static string NormalizeHost(string host)
    {
        string value = host.Trim().Trim('\\', '/');
        if (value.StartsWith("smb://", StringComparison.OrdinalIgnoreCase))
            value = value[6..];
        int slash = value.IndexOf('/');
        if (slash >= 0) value = value[..slash];
        int colon = value.LastIndexOf(':');
        if (colon > 0 && int.TryParse(value[(colon + 1)..], out _)) value = value[..colon];
        return value.Trim();
    }

    /// <summary>拆分共享名与共享内相对目录；共享名为空表示配置无效。</summary>
    public static (string Share, string RelativePath) Split(ConnectionProfile profile)
    {
        string share = (profile.ShareName ?? "").Trim().Trim('\\', '/');
        string basePath = profile.BasePath.Trim().Trim('\\', '/');
        if (share.Length > 0)
            return (share, basePath);

        int slash = basePath.IndexOf('/');
        string first = slash < 0 ? basePath : basePath[..slash];
        string rest = slash < 0 ? "" : basePath[(slash + 1)..];
        return (first.Trim(), rest.Trim());
    }

    public static string UncRoot(ConnectionProfile profile)
    {
        string host = NormalizeHost(profile.Host);
        (string share, _) = Split(profile);
        return $"\\\\{host}\\{share}";
    }

    /// <summary>共享根目录下的 UNC；relativePath 为空时用 BasePath，均相对共享根。</summary>
    public static string UncPath(ConnectionProfile profile, string? relativePath = null)
    {
        string root = UncRoot(profile);
        (_, string basePath) = Split(profile);
        string clean = (relativePath ?? basePath).Replace('/', '\\').Trim('\\');
        return clean.Length == 0 ? root : root + "\\" + clean;
    }

    /// <summary>写到 SQLite/GUI 的稳定身份：share/folder/file.mp3（统一正斜杠）。</summary>
    public static string RemoteId(ConnectionProfile profile, string relativePath)
    {
        (string share, _) = Split(profile);
        string sub = relativePath.Replace('\\', '/').Trim('/');
        return sub.Length == 0 ? share : $"{share}/{sub}";
    }

    /// <summary>列表行显示的端点，不暴露密码。</summary>
    public static string Display(ConnectionProfile profile)
    {
        string host = NormalizeHost(profile.Host);
        (string share, string relativePath) = Split(profile);
        int port = profile.EffectivePort <= 0 ? 445 : profile.EffectivePort;
        string path = string.IsNullOrWhiteSpace(relativePath)
            ? $"/{share}"
            : $"/{share}/{relativePath.Replace('\\', '/').Trim('/')}";
        return $"smb://{host}:{port}{path}";
    }
}
