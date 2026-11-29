namespace CatClawMusic.Core.Download;

/// <summary>遇到不认识的 <c>.part</c> 时该怎么办。</summary>
public enum ResumeAction
{
    /// <summary>清掉 <c>.part</c> 与元数据，从 0 重下（服务器不认 Range 或远端换了文件）。</summary>
    StartOver,

    /// <summary>带 <c>Range</c> 从 <c>.part</c> 长度处接着下。</summary>
    Resume,
}

/// <summary>
/// <c>&lt;目标&gt;.part.json</c> 的内容（camelCase 落盘）。
///
/// Android 只靠 <c>.part</c> 的长度判断断点；Windows 侧多存一份元数据，为的是三件事：
/// 1. 校验续传的 URL 没变（同一目录里同名文件可能来自另一个远程连接）；
/// 2. 用 ETag/Last-Modified 识别「远端文件换了版本」，避免把两个版本拼成一个坏文件；
/// 3. 失败/取消后给界面与排障留下「上次下到哪、总长多少」。
/// 元数据缺失或损坏时按 Android 语义处理（有 <c>.part</c> 就直接续）。
/// </summary>
public sealed record ResumeMetadata
{
    /// <summary>格式版本，将来加字段时用来判旧。</summary>
    public int Version { get; init; } = 1;

    /// <summary>去掉内嵌凭据后的下载地址。</summary>
    public string Url { get; init; } = "";

    /// <summary>远端总字节数；未知为 0。</summary>
    public long TotalBytes { get; init; }

    /// <summary>上次响应里的 ETag（含引号），可为空。</summary>
    public string? ETag { get; init; }

    /// <summary>上次响应里的 Last-Modified（"R" 往返格式），可为空。</summary>
    public string? LastModified { get; init; }

    /// <summary>上次写元数据时 <c>.part</c> 的字节数。</summary>
    public long PartBytes { get; init; }

    /// <summary>最后一次更新时间（Unix 毫秒），供清理过期断点用。</summary>
    public long UpdatedAtUnixMs { get; init; }
}

/// <summary>断点续传的纯决策：能不能续、远端是不是同一个文件。</summary>
public static class DownloadResume
{
    /// <summary>
    /// 依据 <c>.part</c> 长度与元数据决定续传还是重来。
    /// 元数据缺失时与 Android 一致：有 <c>.part</c> 就续。
    /// </summary>
    public static ResumeAction Decide(ResumeMetadata? metadata, string url, long partBytes)
    {
        if (partBytes <= 0) return ResumeAction.StartOver;
        if (metadata is null) return ResumeAction.Resume;
        if (!string.Equals(metadata.Url, url, StringComparison.Ordinal)) return ResumeAction.StartOver;
        // 已经和远端一样长（上次改名失败/被杀在最后一步）：没有可续的字节，重来更省事。
        if (metadata.TotalBytes > 0 && partBytes >= metadata.TotalBytes) return ResumeAction.StartOver;
        return ResumeAction.Resume;
    }

    /// <summary>
    /// 远端版本是否没变。两边都没有可比标识时返回 true（只能按 URL 信任断点）。
    /// ETag 优先，其次 Last-Modified。
    /// </summary>
    public static bool IsSameRemoteVersion(ResumeMetadata? metadata, string? etag, string? lastModified)
    {
        if (metadata is null) return true;
        if (!string.IsNullOrEmpty(metadata.ETag) && !string.IsNullOrEmpty(etag))
            return string.Equals(metadata.ETag, etag, StringComparison.Ordinal);
        if (!string.IsNullOrEmpty(metadata.LastModified) && !string.IsNullOrEmpty(lastModified))
            return string.Equals(metadata.LastModified, lastModified, StringComparison.Ordinal);
        return true;
    }
}
