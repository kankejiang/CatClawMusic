using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Lyrics;
using CatClawMusic.Core.Models;
using CatClawMusic.Data.Db;
using LyricsDocument = CatClawMusic.Core.Lyrics.Lyrics;

namespace CatClawMusic.Data.Lyrics;

/// <summary>
/// 歌词读取：侧车文件优先，其次 DB 的 Lyrics.Content。
/// 侧车支持 LRC/TTML/XML/纯文本，以及酷狗 KRC、QQ QRC 二进制格式。
/// </summary>
public sealed class LyricsService(CatClawDatabase db) : ILyricsService
{
    public async Task<LyricsDocument?> GetLyricsAsync(Song song, CancellationToken ct = default)
    {
        if (!string.IsNullOrEmpty(song.LyricsPath) && File.Exists(song.LyricsPath))
        {
            try
            {
                byte[] bytes = await File.ReadAllBytesAsync(song.LyricsPath, ct).ConfigureAwait(false);
                if (LyricsFileLocator.IsBinaryLyrics(song.LyricsPath))
                {
                    string extension = Path.GetExtension(song.LyricsPath).ToLowerInvariant();
                    return extension == ".krc" ? KrcParser.Parse(bytes) : KrcParser.ParseQrc(bytes);
                }

                string? text = LyricsEncoding.Decode(bytes);
                if (text is not null) return LyricsEncoding.ParseContent(text);
            }
            catch (IOException)
            {
                // 文件读失败就继续试 DB
            }
        }

        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Content FROM Lyrics WHERE SongId = $id";
        cmd.Parameters.AddWithValue("$id", song.Id);
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false)) return null;
        string? content = reader.IsDBNull(0) ? null : reader.GetString(0);
        return LyricsEncoding.ParseContent(content);
    }
}
