namespace CatClawMusic.Data.Batch;

/// <summary>内嵌封面写入结论（对齐 Android <c>CoverWriteOutcome</c> 的三态）。</summary>
public enum CoverEmbedOutcome
{
    /// <summary>写进音频标签并回读校验通过。</summary>
    Success,

    /// <summary>该容器不支持内嵌封面（WAV/AIFF 等），应由调用方回落应用内封面。</summary>
    Unsupported,

    /// <summary>写入失败（文件只读/损坏/回读校验不通过），同样可回落。</summary>
    Failed,
}

public sealed record CoverEmbedResult(CoverEmbedOutcome Outcome, string Message)
{
    public static CoverEmbedResult Success(string message) => new(CoverEmbedOutcome.Success, message);
    public static CoverEmbedResult Unsupported(string reason) => new(CoverEmbedOutcome.Unsupported, reason);
    public static CoverEmbedResult Failed(string message) => new(CoverEmbedOutcome.Failed, message);
}

/// <summary>内嵌封面写入抽象：测试注入假实现，生产用 TagLibSharp。</summary>
public interface IEmbeddedCoverWriter
{
    Task<CoverEmbedResult> WriteAsync(
        string filePath,
        byte[] pictureBytes,
        string mimeType,
        CancellationToken ct = default);
}

/// <summary>
/// TagLibSharp 写内嵌 Front Cover，套路与 <see cref="CatClawMusic.Data.SongTools.TagEditorService"/> 一致：
/// 复制临时副本 → 改副本并保存 → **在副本上回读校验** → 原子替换原文件。
///
/// 为什么先校验再替换：TagLib 的 <c>file.Save()</c> 返回成功不代表 PICTURE 真的写进去了
/// （WAV/AIFF 的 TagUnion 对复杂属性没有实现），替换后才发现读回为空等于把原文件白改一遍。
///
/// WAV/AIFF 直接判 <see cref="CoverEmbedOutcome.Unsupported"/>（对齐 Android <c>isRiffId3Format</c> 的
/// 提前分流）：这些容器没有 ID3v2 PICTURE 块，整份复制大文件去尝试注定失败。
/// </summary>
public sealed class TagLibEmbeddedCoverWriter : IEmbeddedCoverWriter
{
    private static readonly string[] UnsupportedExtensions = { ".wav", ".aiff", ".aif" };

    public Task<CoverEmbedResult> WriteAsync(
        string filePath,
        byte[] pictureBytes,
        string mimeType,
        CancellationToken ct = default) =>
        Task.Run(() => WriteCore(filePath, pictureBytes, mimeType), ct);

    private static CoverEmbedResult WriteCore(string filePath, byte[] pictureBytes, string mimeType)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return CoverEmbedResult.Failed("歌曲没有文件路径");
        if (IsRemotePath(filePath)) return CoverEmbedResult.Unsupported("远程曲目不支持写入封面");
        if (!File.Exists(filePath)) return CoverEmbedResult.Failed("文件不存在");
        if (pictureBytes.Length == 0) return CoverEmbedResult.Failed("封面内容为空");

        string extension = Path.GetExtension(filePath);
        if (UnsupportedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            return CoverEmbedResult.Unsupported("该格式不支持内嵌封面");

        string directory = Path.GetDirectoryName(filePath) ?? ".";
        string stem = Path.GetFileNameWithoutExtension(filePath);
        string temp = Path.Combine(directory, $".{stem}.catclaw-cover-{Guid.NewGuid():N}{extension}");
        try
        {
            File.Copy(filePath, temp, true);
            using (TagLib.File file = TagLib.File.Create(temp))
            {
                var picture = new TagLib.Picture(new TagLib.ByteVector(pictureBytes))
                {
                    Type = TagLib.PictureType.FrontCover,
                    MimeType = string.IsNullOrWhiteSpace(mimeType) ? "image/jpeg" : mimeType,
                    Description = "CatClaw cover",
                };
                file.Tag.Pictures = new TagLib.IPicture[] { picture };
                file.Save();
            }

            if (!ReadBackHasPicture(temp)) return CoverEmbedResult.Failed("写入后读回封面失败");

            Replace(temp, filePath);
            return CoverEmbedResult.Success("内嵌封面已写入");
        }
        catch (Exception error)
        {
            return CoverEmbedResult.Failed($"封面写入失败：{error.GetType().Name}: {error.Message}");
        }
        finally
        {
            if (File.Exists(temp))
            {
                try
                {
                    File.Delete(temp);
                }
                catch (Exception)
                {
                    // 清理失败不影响结果
                }
            }
        }
    }

    private static bool ReadBackHasPicture(string filePath)
    {
        try
        {
            using TagLib.File file = TagLib.File.Create(filePath);
            return file.Tag.Pictures is { Length: > 0 };
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void Replace(string temp, string target)
    {
        try
        {
            File.Replace(temp, target, null);
        }
        catch (Exception)
        {
            // 某些网络卷/文件系统不支持 Replace，退化为覆盖移动。
            File.Move(temp, target, true);
        }
    }

    private static bool IsRemotePath(string path) =>
        path.StartsWith("http", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("smb", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(@"\\", StringComparison.Ordinal);
}
