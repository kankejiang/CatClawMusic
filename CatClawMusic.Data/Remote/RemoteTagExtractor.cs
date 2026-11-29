using System.Text;
using CatClawMusic.Core.Library;
using CatClawMusic.Core.Remote;

namespace CatClawMusic.Data.Remote;

/// <summary>
/// 从「头部/尾部字节窗口」里解出标签快照（回填只认标题/艺术家/专辑/时长/年/轨/流派）。
///
/// 优先 TagLib：<see cref="TagLib.File.IFileAbstraction"/> 包住内存字节，<c>PictureLazy</c> 避免读内嵌封面；
/// 截断窗口或最小样本（ID3v2 头、FLAC metadata 链）TagLib 可能解析失败，再对 ID3v2 / FLAC
/// VorbisComment / MP4 moov 做最小直接解析兜底——这些格式的标签都在头/尾窗口里，够回填用。
/// </summary>
internal static class RemoteTagExtractor
{
    /// <summary>解析头部窗口（MP3 ID3v2 / FLAC / Ogg / WAV 等）：TagLib 优先，直接解析兜底。</summary>
    public static AudioTagSnapshot? TryParse(byte[] bytes, string? fileNameHint)
    {
        if (bytes.Length < 4) return null;
        string extension = RemoteSourceRules.ExtensionOf(fileNameHint ?? "");
        AudioTagSnapshot? fromTagLib = TryParseWithTagLib(bytes, extension);
        if (MetadataBackfillRules.HasUseful(fromTagLib)) return fromTagLib;

        AudioTagSnapshot? direct = extension switch
        {
            "flac" => TryParseFlac(bytes) ?? TryParseId3v2(bytes),
            "m4a" or "mp4" or "m4b" => TryParseMp4(bytes),
            _ => TryParseId3v2(bytes) ?? TryParseFlac(bytes),
        };
        if (direct is null) return fromTagLib;
        return MergeSnapshots(fromTagLib, direct);
    }

    /// <summary>在尾部窗口里找 MP4 的 moov（mvhd 时长 + ilst 标签）；其它格式返回 null。</summary>
    public static AudioTagSnapshot? TryParseMp4(byte[] bytes) => TryParseMp4Core(bytes);

    /// <summary>TagLib 文件对象 → Core 快照（生产整首缓存路径也复用这份映射）。</summary>
    public static AudioTagSnapshot ToSnapshot(TagLib.File audio)
    {
        string? artist = audio.Tag.FirstPerformer;
        if (string.IsNullOrWhiteSpace(artist)) artist = audio.Tag.AlbumArtists.FirstOrDefault();
        return new AudioTagSnapshot(
            Title: audio.Tag.Title,
            Artist: artist,
            Album: audio.Tag.Album ?? "",
            DurationMs: (long)Math.Round(audio.Properties.Duration.TotalMilliseconds),
            BitrateKbps: audio.Properties.AudioBitrate,
            Year: (int)audio.Tag.Year,
            TrackNumber: (int)audio.Tag.Track,
            Genre: audio.Tag.FirstGenre ?? "");
    }

    // ───────────────────────────── TagLib ─────────────────────────────

    private static AudioTagSnapshot? TryParseWithTagLib(byte[] bytes, string extension)
    {
        try
        {
            string name = "remote" + (extension.Length == 0 ? "" : "." + extension);
            using TagLib.File audio = TagLib.File.Create(
                new MemoryFileAbstraction(name, bytes),
                TagLib.ReadStyle.PictureLazy);
            return ToSnapshot(audio);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private sealed class MemoryFileAbstraction(string name, byte[] bytes) : TagLib.File.IFileAbstraction
    {
        public string Name => name;

        public Stream ReadStream => new MemoryStream(bytes, writable: false);

        public Stream WriteStream => throw new NotSupportedException("回填只读");

        public void CloseStream(Stream stream) => stream.Dispose();
    }

    // ───────────────────────────── ID3v2 ─────────────────────────────

    private static AudioTagSnapshot? TryParseId3v2(byte[] bytes)
    {
        if (bytes.Length < 10 || bytes[0] != (byte)'I' || bytes[1] != (byte)'D' || bytes[2] != (byte)'3')
            return null;
        int major = bytes[3];
        if (major is not (2 or 3 or 4)) return null;
        int flags = bytes[5];
        int tagSize = SynchSafe(bytes, 6, 4);
        int end = Math.Min(bytes.Length, 10 + tagSize);
        int offset = 10;

        if ((flags & 0x40) != 0 && major >= 3)
        {
            // 扩展头（v2.3 4 字节 / v2.4 同步安全 4 字节）
            if (offset + 4 <= end)
            {
                int extended = major == 4 ? SynchSafe(bytes, offset, 4) : BigEndian(bytes, offset, 4);
                offset += major == 4 ? extended : 4 + extended;
            }
        }

        string title = "", artist = "", album = "", genre = "", date = "", track = "", lengthMs = "";
        while (offset + 10 <= end)
        {
            if (bytes[offset] == 0) break;
            string frameId = Encoding.ASCII.GetString(bytes, offset, 4);
            int frameSize = major == 4 ? SynchSafe(bytes, offset + 4, 4) : BigEndian(bytes, offset + 4, 4);
            if (frameSize <= 0 || offset + 10 + frameSize > end) break;
            int data = offset + 10;
            switch (frameId)
            {
                case "TIT2": title = ReadId3Text(bytes, data, frameSize); break;
                case "TPE1": artist = ReadId3Text(bytes, data, frameSize); break;
                case "TALB": album = ReadId3Text(bytes, data, frameSize); break;
                case "TCON": genre = ReadId3Text(bytes, data, frameSize); break;
                case "TDRC" or "TYER": date = ReadId3Text(bytes, data, frameSize); break;
                case "TRCK": track = ReadId3Text(bytes, data, frameSize); break;
                case "TLEN": lengthMs = ReadId3Text(bytes, data, frameSize); break;
            }
            offset += 10 + frameSize;
        }

        if (title.Length + artist.Length + album.Length == 0) return null;
        return new AudioTagSnapshot(
            Title: title,
            Artist: artist,
            Album: album,
            DurationMs: ParseLong(lengthMs),
            Year: ParseLeadingYear(date),
            TrackNumber: ParseInteger(track),
            Genre: genre);
    }

    private static string ReadId3Text(byte[] bytes, int offset, int length)
    {
        if (length <= 1) return "";
        byte encoding = bytes[offset];
        int start = offset + 1;
        int count = length - 1;
        string text = encoding switch
        {
            0 => Encoding.Latin1.GetString(bytes, start, count),
            1 => ContainsUtf16BeBom(bytes, start, count)
                ? Encoding.BigEndianUnicode.GetString(bytes, start + 2, count - 2)
                : Encoding.Unicode.GetString(bytes, start, count),
            2 => Encoding.BigEndianUnicode.GetString(bytes, start, count),
            3 => Encoding.UTF8.GetString(bytes, start, count),
            _ => Encoding.Latin1.GetString(bytes, start, count),
        };
        return text.Trim('\0', '\uFEFF', ' ', '\t', '\r', '\n');
    }

    private static bool ContainsUtf16BeBom(byte[] bytes, int start, int count) =>
        count >= 2 && bytes[start] == 0xFE && bytes[start + 1] == 0xFF;

    // ───────────────────────────── FLAC ─────────────────────────────

    private static AudioTagSnapshot? TryParseFlac(byte[] bytes)
    {
        if (bytes.Length < 8 ||
            bytes[0] != (byte)'f' || bytes[1] != (byte)'L' || bytes[2] != (byte)'a' || bytes[3] != (byte)'C')
            return null;

        long totalSamples = 0;
        int sampleRate = 0;
        string title = "", artist = "", album = "", genre = "", date = "", track = "";
        int offset = 4;
        while (offset + 4 <= bytes.Length)
        {
            int header = bytes[offset];
            bool last = (header & 0x80) != 0;
            int type = header & 0x7F;
            int length = (bytes[offset + 1] << 16) | (bytes[offset + 2] << 8) | bytes[offset + 3];
            int payload = offset + 4;
            if (payload + length > bytes.Length) break; // 窗口截断：该块不完整就停

            if (type == 0 && length >= 34)
            {
                sampleRate = (bytes[payload + 10] << 12) | (bytes[payload + 11] << 4) | (bytes[payload + 12] >> 4);
                totalSamples = ((long)(bytes[payload + 13] & 0x0F) << 32)
                               | ((long)bytes[payload + 14] << 24)
                               | ((long)bytes[payload + 15] << 16)
                               | ((long)bytes[payload + 16] << 8)
                               | bytes[payload + 17];
            }
            else if (type == 4)
            {
                ParseVorbisComment(bytes, payload, length, ref title, ref artist, ref album, ref genre, ref date, ref track);
            }

            if (last) break;
            offset = payload + length;
        }

        long durationMs = sampleRate > 0 && totalSamples > 0
            ? totalSamples * 1000 / sampleRate
            : 0;
        if (title.Length + artist.Length + album.Length == 0 && durationMs <= 0) return null;
        return new AudioTagSnapshot(
            Title: title,
            Artist: artist,
            Album: album,
            DurationMs: durationMs,
            Year: ParseLeadingYear(date),
            TrackNumber: ParseInteger(track),
            Genre: genre);
    }

    private static void ParseVorbisComment(
        byte[] bytes,
        int payload,
        int length,
        ref string title,
        ref string artist,
        ref string album,
        ref string genre,
        ref string date,
        ref string track)
    {
        int end = payload + length;
        int offset = payload;
        int vendorLength = LittleEndian(bytes, offset, 4);
        offset += 4 + vendorLength;
        if (offset + 4 > end) return;
        int count = LittleEndian(bytes, offset, 4);
        offset += 4;
        for (int index = 0; index < count && offset + 4 <= end; index++)
        {
            int commentLength = LittleEndian(bytes, offset, 4);
            offset += 4;
            if (commentLength <= 0 || offset + commentLength > end) return;
            string comment = Encoding.UTF8.GetString(bytes, offset, commentLength);
            offset += commentLength;
            int equals = comment.IndexOf('=');
            if (equals <= 0) continue;
            string key = comment[..equals].Trim().ToUpperInvariant();
            string value = comment[(equals + 1)..].Trim();
            switch (key)
            {
                case "TITLE": title = value; break;
                case "ARTIST": artist = value; break;
                case "ALBUM": album = value; break;
                case "GENRE": genre = value; break;
                case "DATE": date = value; break;
                case "TRACKNUMBER": track = value; break;
            }
        }
    }

    // ───────────────────────────── MP4 ─────────────────────────────

    private static AudioTagSnapshot? TryParseMp4Core(byte[] bytes)
    {
        if (bytes.Length < 12) return null;
        var state = new Mp4State();
        ParseAtomRange(bytes, 0, bytes.Length, depth: 0, state);
        if (!MetadataBackfillRules.HasUseful(state.ToSnapshot())) return null;
        return state.ToSnapshot();
    }

    private static void ParseAtomRange(byte[] bytes, int start, int end, int depth, Mp4State state)
    {
        if (depth > 6) return;
        int offset = start;
        while (offset + 8 <= end)
        {
            long size = BigEndianUnsigned(bytes, offset, 4);
            string type = Encoding.Latin1.GetString(bytes, offset + 4, 4);
            int headerSize = 8;
            if (size == 1)
            {
                if (offset + 16 > end) return;
                size = (long)BigEndianUnsigned(bytes, offset + 8, 8);
                headerSize = 16;
            }
            if (size < headerSize) return;
            long atomEnd = offset + size;
            int payload = offset + headerSize;
            int payloadEnd = (int)Math.Min(atomEnd, end);
            if (payloadEnd <= payload)
            {
                offset = (int)Math.Min(atomEnd, end);
                continue;
            }

            switch (type)
            {
                case "moov":
                case "udta":
                    ParseAtomRange(bytes, payload, payloadEnd, depth + 1, state);
                    break;
                case "meta":
                    // meta 是 full atom：4 字节 version/flags 后才是子 atom
                    ParseAtomRange(bytes, Math.Min(payload + 4, payloadEnd), payloadEnd, depth + 1, state);
                    break;
                case "ilst":
                    ParseIlst(bytes, payload, payloadEnd, state);
                    break;
                case "mvhd":
                    ParseMvhd(bytes, payload, payloadEnd, state);
                    break;
            }

            offset = (int)Math.Min(atomEnd, end);
        }
    }

    private static void ParseMvhd(byte[] bytes, int payload, int end, Mp4State state)
    {
        if (payload + 4 > end) return;
        int version = bytes[payload];
        if (version == 0 && payload + 20 <= end)
        {
            uint timescale = BigEndianUnsigned(bytes, payload + 12, 4);
            uint duration = BigEndianUnsigned(bytes, payload + 16, 4);
            state.SetDuration(timescale, duration);
        }
        else if (version == 1 && payload + 32 <= end)
        {
            uint timescale = BigEndianUnsigned(bytes, payload + 20, 4);
            ulong duration = BigEndianUnsigned(bytes, payload + 24, 8);
            state.SetDuration(timescale, duration);
        }
    }

    private static void ParseIlst(byte[] bytes, int start, int end, Mp4State state)
    {
        int offset = start;
        while (offset + 8 <= end)
        {
            int size = (int)Math.Min(BigEndianUnsigned(bytes, offset, 4), int.MaxValue);
            if (size < 8) return;
            string key = Encoding.Latin1.GetString(bytes, offset + 4, 4);
            int payload = offset + 8;
            int payloadEnd = (int)Math.Min(offset + size, end);
            string tag = key switch
            {
                "\u00A9nam" => "title",
                "\u00A9ART" => "artist",
                "\u00A9alb" => "album",
                "\u00A9gen" => "genre",
                "\u00A9day" => "date",
                "trkn" => "track",
                "gnre" => "gnre",
                _ => "",
            };
            if (tag.Length > 0) ParseIlstData(bytes, payload, payloadEnd, tag, state);
            offset = (int)Math.Min(offset + size, end);
        }
    }

    private static void ParseIlstData(byte[] bytes, int start, int end, string tag, Mp4State state)
    {
        int offset = start;
        while (offset + 8 <= end)
        {
            int size = (int)Math.Min(BigEndianUnsigned(bytes, offset, 4), int.MaxValue);
            if (size < 8) return;
            string type = Encoding.Latin1.GetString(bytes, offset + 4, 4);
            int payload = offset + 8;
            int payloadEnd = (int)Math.Min(offset + size, end);
            if (type == "data" && payload + 8 <= payloadEnd)
            {
                int value = payload + 8;
                if (tag == "track")
                {
                    if (value + 4 <= payloadEnd)
                    {
                        int track = (bytes[value + 2] << 8) | bytes[value + 3];
                        state.SetTrack(track);
                    }
                }
                else
                {
                    string text = Encoding.UTF8.GetString(bytes, value, payloadEnd - value).Trim('\0', ' ');
                    state.SetText(tag, text);
                }
                return;
            }
            offset = (int)Math.Min(offset + size, end);
        }
    }

    private sealed class Mp4State
    {
        private string _title = "", _artist = "", _album = "", _genre = "", _date = "";
        private long _durationMs;
        private int _track;

        public void SetText(string tag, string text)
        {
            switch (tag)
            {
                case "title": _title = text; break;
                case "artist": _artist = text; break;
                case "album": _album = text; break;
                case "genre": _genre = text; break;
                case "date": _date = text; break;
            }
        }

        public void SetDuration(uint timescale, ulong duration)
        {
            if (timescale > 0) _durationMs = (long)(duration * 1000 / timescale);
        }

        public void SetDuration(uint timescale, uint duration) => SetDuration(timescale, (ulong)duration);

        public void SetTrack(int track) => _track = track;

        public AudioTagSnapshot ToSnapshot() => new(
            Title: _title,
            Artist: _artist,
            Album: _album,
            DurationMs: _durationMs,
            Year: ParseLeadingYear(_date),
            TrackNumber: _track,
            Genre: _genre);
    }

    // ───────────────────────────── 工具 ─────────────────────────────

    private static AudioTagSnapshot MergeSnapshots(AudioTagSnapshot? left, AudioTagSnapshot? right)
    {
        if (left is null) return right ?? AudioTagSnapshot.Empty;
        if (right is null) return left;
        return new AudioTagSnapshot(
            Title: FirstNonEmpty(left.Title, right.Title),
            Artist: FirstNonEmpty(left.Artist, right.Artist),
            Album: FirstNonEmpty(left.Album, right.Album) ?? "",
            DurationMs: left.DurationMs > 0 ? left.DurationMs : right.DurationMs,
            BitrateKbps: left.BitrateKbps > 0 ? left.BitrateKbps : right.BitrateKbps,
            Year: left.Year > 0 ? left.Year : right.Year,
            TrackNumber: left.TrackNumber > 0 ? left.TrackNumber : right.TrackNumber,
            Genre: FirstNonEmpty(left.Genre, right.Genre) ?? "");
    }

    private static string? FirstNonEmpty(string? first, string? second) =>
        !string.IsNullOrWhiteSpace(first) ? first : (!string.IsNullOrWhiteSpace(second) ? second : null);

    private static int SynchSafe(byte[] bytes, int offset, int count)
    {
        int value = 0;
        for (int index = 0; index < count && offset + index < bytes.Length; index++)
            value = (value << 7) | (bytes[offset + index] & 0x7F);
        return value;
    }

    private static int BigEndian(byte[] bytes, int offset, int count)
        => (int)BigEndianUnsigned(bytes, offset, count);

    private static uint BigEndianUnsigned(byte[] bytes, int offset, int count)
    {
        uint value = 0;
        for (int index = 0; index < count && offset + index < bytes.Length; index++)
            value = (value << 8) | bytes[offset + index];
        return value;
    }

    private static int LittleEndian(byte[] bytes, int offset, int count)
    {
        int value = 0;
        for (int index = count - 1; index >= 0; index--)
            value = (value << 8) | bytes[offset + index];
        return value;
    }

    private static int ParseLeadingYear(string value)
    {
        string trimmed = (value ?? "").Trim();
        if (trimmed.Length < 4) return 0;
        return int.TryParse(trimmed[..4], out int year) ? year : 0;
    }

    private static long ParseLong(string value)
    {
        string trimmed = (value ?? "").Trim();
        return long.TryParse(trimmed, out long parsed) ? parsed : 0;
    }

    private static int ParseInteger(string value)
    {
        string trimmed = (value ?? "").Trim();
        int slash = trimmed.IndexOf('/');
        if (slash >= 0) trimmed = trimmed[..slash];
        return int.TryParse(trimmed, out int parsed) ? parsed : 0;
    }
}
