namespace CatClawMusic.Core.IO;

/// <summary>路径文本切分，避免 ViewModel 直接引用 System.IO。</summary>
public static class PathText
{
    public static string FileName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        int slash = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
        return slash >= 0 ? path[(slash + 1)..] : path;
    }

    public static string Directory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        int slash = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
        return slash > 0 ? path[..slash] : "";
    }
}
