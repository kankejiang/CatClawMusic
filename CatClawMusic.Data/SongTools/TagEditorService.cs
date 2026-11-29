using CatClawMusic.Core.Abstractions;

namespace CatClawMusic.Data.SongTools;

/// <summary>
/// TagLibSharp 实现的标签读写，对齐 Android <c>lyrico/write/TagEditor.kt</c> + <c>SafeTagWriter.kt</c>：
/// 只写有变化的字段、写完回读校验；写入走「临时副本 + 原子替换」，
/// 因为正在播放的文件可能被 MediaFoundation 持有句柄，原地改会读到半写数据。
/// </summary>
public sealed class TagEditorService : ITagEditor
{
    private const string LyricistKey = "LYRICIST";

    public Task<TagReadResult> ReadAsync(string filePath, CancellationToken ct = default)
        => Task.Run(() => ReadCore(filePath), ct);

    public Task<TagEditResult> WriteAsync(
        string filePath, EditableTags edited, bool onlyFillMissing = false, CancellationToken ct = default)
        => Task.Run(() => WriteCore(filePath, edited, onlyFillMissing), ct);

    public Task<string?> ReadEmbeddedLyricsAsync(string filePath, CancellationToken ct = default)
        => Task.Run(() => ReadLyricsCore(filePath), ct);

    public Task<TagEditResult> WriteEmbeddedLyricsAsync(
        string filePath, string lyricsText, CancellationToken ct = default)
        => Task.Run(() => WriteLyricsCore(filePath, lyricsText), ct);

    public Task<bool> HasEmbeddedPictureAsync(string filePath, CancellationToken ct = default)
        => Task.Run(() => HasPictureCore(filePath), ct);

    // ─────────────────────────────── 读 ───────────────────────────────

    private static TagReadResult ReadCore(string filePath)
    {
        if (!TryOpen(filePath, out TagLib.File? file, out string reason))
            return TagReadResult.Failed(reason);
        try
        {
            TagLib.Tag tag = file!.Tag;
            var tags = new EditableTags
            {
                Title = tag.Title ?? "",
                Artist = tag.FirstPerformer ?? "",
                Album = tag.Album ?? "",
                AlbumArtist = tag.FirstAlbumArtist ?? "",
                Genre = tag.FirstGenre ?? "",
                Date = tag.Year > 0 ? tag.Year.ToString() : "",
                TrackNumber = tag.Track > 0 ? tag.Track.ToString() : "",
                DiscNumber = tag.Disc > 0 ? tag.Disc.ToString() : "",
                Composer = tag.FirstComposer ?? "",
                Lyricist = ReadLyricist(file),
                Comment = tag.Comment ?? "",
            };
            return TagReadResult.Success(tags);
        }
        catch (Exception ex)
        {
            return TagReadResult.Failed($"标签解析失败：{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            file?.Dispose();
        }
    }

    private static string ReadLyricist(TagLib.File file)
    {
        // TagLibSharp 的通用 Tag 没有 LYRICIST；只有 ID3v2 能通过 TEXT 帧读到。
        if (file.GetTag(TagLib.TagTypes.Id3v2, false) is not TagLib.Id3v2.Tag id3) return "";
        try
        {
            return id3.GetTextAsString(FrameId(LyricistKey)) ?? "";
        }
        catch
        {
            return "";
        }
    }

    // ─────────────────────────────── 写 ───────────────────────────────

    private static TagEditResult WriteCore(string filePath, EditableTags edited, bool onlyFillMissing)
    {
        TagReadResult read = ReadCore(filePath);
        if (!read.Ok) return TagEditResult.Failed(read.Message);

        EditableTags merged = onlyFillMissing ? FillOnlyMissing(read.Tags, edited) : edited;
        IReadOnlyList<string> changed = BatchTagFieldsDiff(read.Tags, merged);
        if (changed.Count == 0) return TagEditResult.Skipped("无需改动");

        try
        {
            SafeWrite(filePath, file =>
            {
                TagLib.Tag tag = file.Tag;
                if (changed.Contains("TITLE")) tag.Title = merged.Title;
                if (changed.Contains("ARTIST"))
                    tag.Performers = string.IsNullOrWhiteSpace(merged.Artist)
                        ? Array.Empty<string>()
                        : new[] { merged.Artist };
                if (changed.Contains("ALBUM")) tag.Album = merged.Album;
                if (changed.Contains("ALBUMARTIST"))
                    tag.AlbumArtists = string.IsNullOrWhiteSpace(merged.AlbumArtist)
                        ? Array.Empty<string>()
                        : new[] { merged.AlbumArtist };
                if (changed.Contains("GENRE"))
                    tag.Genres = string.IsNullOrWhiteSpace(merged.Genre)
                        ? Array.Empty<string>()
                        : new[] { merged.Genre };
                if (changed.Contains("DATE") && uint.TryParse(LeadingYear(merged.Date), out uint year))
                    tag.Year = year;
                if (changed.Contains("TRACKNUMBER") && uint.TryParse(merged.TrackNumber, out uint track))
                    tag.Track = track;
                if (changed.Contains("DISCNUMBER") && uint.TryParse(merged.DiscNumber, out uint disc))
                    tag.Disc = disc;
                if (changed.Contains("COMPOSER"))
                    tag.Composers = string.IsNullOrWhiteSpace(merged.Composer)
                        ? Array.Empty<string>()
                        : new[] { merged.Composer };
                if (changed.Contains("COMMENT")) tag.Comment = merged.Comment;
                if (changed.Contains(LyricistKey) &&
                    file.GetTag(TagLib.TagTypes.Id3v2, false) is TagLib.Id3v2.Tag id3)
                {
                    id3.SetTextFrame(FrameId(LyricistKey), merged.Lyricist);
                }
            });
        }
        catch (Exception ex)
        {
            return TagEditResult.Failed($"标签写入失败：{ex.GetType().Name}: {ex.Message}");
        }

        IReadOnlyList<string> mismatched = VerifyWrite(filePath, merged, changed);
        if (mismatched.Count > 0)
            return TagEditResult.Failed($"写入后校验不一致：{string.Join(", ", mismatched)}");
        return TagEditResult.Success($"改了 {string.Join(", ", changed)}", changed);
    }

    private static EditableTags FillOnlyMissing(EditableTags current, EditableTags edited) => new()
    {
        Title = Keep(current.Title, edited.Title),
        Artist = Keep(current.Artist, edited.Artist),
        Album = Keep(current.Album, edited.Album),
        AlbumArtist = Keep(current.AlbumArtist, edited.AlbumArtist),
        Genre = Keep(current.Genre, edited.Genre),
        Date = Keep(current.Date, edited.Date),
        TrackNumber = Keep(current.TrackNumber, edited.TrackNumber),
        DiscNumber = Keep(current.DiscNumber, edited.DiscNumber),
        Composer = Keep(current.Composer, edited.Composer),
        Lyricist = Keep(current.Lyricist, edited.Lyricist),
        Comment = Keep(current.Comment, edited.Comment),
    };

    private static string Keep(string current, string candidate)
        => !string.IsNullOrWhiteSpace(current) ? current : candidate;

    private static IReadOnlyList<string> BatchTagFieldsDiff(EditableTags original, EditableTags edited)
    {
        var changed = new List<string>();
        void Diff(string key, string a, string b)
        {
            if (a != b) changed.Add(key);
        }
        Diff("TITLE", original.Title, edited.Title);
        Diff("ARTIST", original.Artist, edited.Artist);
        Diff("ALBUM", original.Album, edited.Album);
        Diff("ALBUMARTIST", original.AlbumArtist, edited.AlbumArtist);
        Diff("GENRE", original.Genre, edited.Genre);
        Diff("DATE", LeadingYear(original.Date), LeadingYear(edited.Date));
        Diff("TRACKNUMBER", original.TrackNumber.Trim(), edited.TrackNumber.Trim());
        Diff("DISCNUMBER", original.DiscNumber.Trim(), edited.DiscNumber.Trim());
        Diff("COMPOSER", original.Composer, edited.Composer);
        Diff(LyricistKey, original.Lyricist, edited.Lyricist);
        Diff("COMMENT", original.Comment, edited.Comment);
        return changed;
    }

    /// <summary>回读校验：数字字段按数值比（taglib 会把 "07" 规范化成 "7"）。</summary>
    private static IReadOnlyList<string> VerifyWrite(string filePath, EditableTags expected, IReadOnlyList<string> changed)
    {
        TagReadResult read = ReadCore(filePath);
        if (!read.Ok) return changed.ToList();
        EditableTags actual = read.Tags;
        var mismatched = new List<string>();
        foreach (string key in changed)
        {
            bool ok = key switch
            {
                "TITLE" => actual.Title == expected.Title,
                "ARTIST" => actual.Artist == expected.Artist,
                "ALBUM" => actual.Album == expected.Album,
                "ALBUMARTIST" => actual.AlbumArtist == expected.AlbumArtist,
                "GENRE" => actual.Genre == expected.Genre,
                "DATE" => LeadingYear(actual.Date) == LeadingYear(expected.Date),
                "TRACKNUMBER" => NumericEqual(actual.TrackNumber, expected.TrackNumber),
                "DISCNUMBER" => NumericEqual(actual.DiscNumber, expected.DiscNumber),
                "COMPOSER" => actual.Composer == expected.Composer,
                LyricistKey => actual.Lyricist == expected.Lyricist,
                "COMMENT" => actual.Comment == expected.Comment,
                _ => true,
            };
            if (!ok) mismatched.Add(key);
        }
        return mismatched;
    }

    private static bool NumericEqual(string a, string b)
    {
        string x = a.Trim();
        string y = b.Trim();
        if (x.Length == 0 && y.Length == 0) return true;
        if (int.TryParse(x, out int na) && int.TryParse(y, out int nb)) return na == nb;
        return x == y;
    }

    // ─────────────────────────── 内嵌歌词 ───────────────────────────

    private static string? ReadLyricsCore(string filePath)
    {
        if (!TryOpen(filePath, out TagLib.File? file, out _)) return null;
        try
        {
            string? lyrics = file!.Tag.Lyrics;
            return string.IsNullOrWhiteSpace(lyrics) ? null : lyrics;
        }
        catch
        {
            return null;
        }
        finally
        {
            file?.Dispose();
        }
    }

    private static TagEditResult WriteLyricsCore(string filePath, string lyricsText)
    {
        if (string.IsNullOrWhiteSpace(lyricsText)) return TagEditResult.Failed("没有可写入的歌词");
        try
        {
            SafeWrite(filePath, file => file.Tag.Lyrics = lyricsText);
        }
        catch (Exception ex)
        {
            return TagEditResult.Failed($"内嵌歌词写入失败：{ex.GetType().Name}: {ex.Message}");
        }

        string? readBack = ReadLyricsCore(filePath);
        string probe = FirstNonEmptyLine(lyricsText);
        if (readBack is null || (probe.Length > 0 && !readBack.Contains(probe, StringComparison.Ordinal)))
            return TagEditResult.Failed("写入后读回校验失败");
        return TagEditResult.Success("内嵌歌词已写入");
    }

    private static string FirstNonEmptyLine(string text)
    {
        foreach (string line in text.Replace("\r\n", "\n").Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0) continue;
            return trimmed.Length <= 16 ? trimmed : trimmed[..16];
        }
        return "";
    }

    private static bool HasPictureCore(string filePath)
    {
        if (!TryOpen(filePath, out TagLib.File? file, out _)) return false;
        try
        {
            return file!.Tag.Pictures is { Length: > 0 };
        }
        catch
        {
            return false;
        }
        finally
        {
            file?.Dispose();
        }
    }

    // ─────────────────────────────── 安全写入 ───────────────────────────────

    /// <summary>临时副本写完再原子替换；失败时保留原文件不动。</summary>
    private static void SafeWrite(string filePath, Action<TagLib.File> mutate)
    {
        string directory = System.IO.Path.GetDirectoryName(filePath) ?? ".";
        string stem = System.IO.Path.GetFileNameWithoutExtension(filePath);
        string extension = System.IO.Path.GetExtension(filePath);
        string temp = System.IO.Path.Combine(directory, $".{stem}.catclaw-{Guid.NewGuid():N}{extension}");
        File.Copy(filePath, temp, true);
        try
        {
            using (TagLib.File file = TagLib.File.Create(temp))
            {
                mutate(file);
                file.Save();
            }
            Replace(temp, filePath);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); } catch { /* 清理失败不影响结果 */ }
            }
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

    private static bool TryOpen(string filePath, out TagLib.File? file, out string reason)
    {
        file = null;
        reason = "";
        if (string.IsNullOrWhiteSpace(filePath))
        {
            reason = "歌曲没有文件路径";
            return false;
        }
        if (filePath.StartsWith("http", StringComparison.OrdinalIgnoreCase) ||
            filePath.StartsWith("smb", StringComparison.OrdinalIgnoreCase) ||
            filePath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            reason = "远程曲目不支持读写标签";
            return false;
        }
        if (!File.Exists(filePath))
        {
            reason = "文件不存在";
            return false;
        }
        try
        {
            file = TagLib.File.Create(filePath);
            return true;
        }
        catch (Exception ex)
        {
            reason = $"无法读取该文件（{ex.GetType().Name}）";
            return false;
        }
    }

    private static TagLib.ByteVector FrameId(string frame)
        => TagLib.ByteVector.FromString(frame, TagLib.StringType.Latin1);

    private static string LeadingYear(string value)
    {
        string trimmed = value.Trim();
        if (trimmed.Length == 0) return "";
        int cut = 0;
        while (cut < trimmed.Length && char.IsDigit(trimmed[cut])) cut++;
        return cut >= 4 ? trimmed[..4] : "";
    }
}
