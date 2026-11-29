using System.Net;
using System.Net.Http;
using System.Text;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Library;
using CatClawMusic.Core.Models;
using CatClawMusic.Data;
using CatClawMusic.Data.Remote;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// 远程回填 Range 取头/尾：IRemoteRangeReader + 三级策略（256KB → 2MB（flac 族）→ 8MB 尾（moov））、
/// LooksLikeAudio 预检、200 整份只请求一次、Range 不可用回落整首缓存、HTTP/本地/取消路径。全部不联网。
/// </summary>
public sealed class RemoteRangeBackfillTests
{
    // ── 假件 ────────────────────────────────────────────────────────────────

    private sealed class FakeRangeReader : IRemoteRangeReader
    {
        public Func<Song, long, int, byte[]?> Responder { get; set; } = (_, _, _) => null;
        public List<(long Offset, int Length)> Requests { get; } = new();

        public Task<byte[]?> ReadRangeAsync(
            Song song, long offset, int length, CancellationToken ct = default)
        {
            Requests.Add((offset, length));
            return Task.FromResult(Responder(song, offset, length));
        }
    }

    private sealed class FakeTrackCache : IRemoteTrackCache
    {
        public int Calls;
        public Task<string> GetLocalPathAsync(Song song, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult("/fake/" + song.Id + ".mp3");
        }
    }

    private sealed class FakeArtworkCache : IRemoteArtworkCache
    {
        public Task<string?> GetLocalPathAsync(string cacheKey, string url, CancellationToken ct = default)
            => Task.FromResult<string?>(null);
    }

    private sealed class FakeLyricsCache : IRemoteLyricsCache
    {
        public Task<string?> GetLocalPathAsync(
            string cacheKey, string url, string remotePath, CancellationToken ct = default)
            => Task.FromResult<string?>(null);

        public Task<string?> SaveTextAsync(
            string cacheKey, string remoteId, string text, CancellationToken ct = default)
            => Task.FromResult<string?>(null);
    }

    private static RemoteSourceService Service(
        TestDatabase test,
        IRemoteRangeReader reader,
        Func<string, CancellationToken, Task<AudioTagSnapshot?>>? wholeFileReader = null,
        FakeTrackCache? cache = null)
        => new(
            test.Db,
            new FakeArtworkCache(),
            new FakeLyricsCache(),
            cache ?? new FakeTrackCache(),
            wholeFileReader ?? ((_, _) => Task.FromResult<AudioTagSnapshot?>(null)),
            reader);

    private static ConnectionProfile Profile() => new() { Protocol = ProtocolType.WebDAV };

    // ── 音频样本构造 ────────────────────────────────────────────────────────

    /// <summary>最小 MP3：ID3v2.3 标签帧 + 一个 MPEG 帧（ID3 头让 LooksLikeAudio 通过）。</summary>
    private static byte[] BuildId3Mp3(
        string title = "夜航西飞",
        string artist = "陈粒",
        string album = "洄游",
        string year = "2023",
        string track = "3",
        string genre = "Indie")
    {
        var frames = new List<byte[]>();
        void Frame(string id, string value)
        {
            byte[] text = Encoding.UTF8.GetBytes(value);
            byte[] payload = new byte[1 + text.Length];
            payload[0] = 3; // UTF-8
            Buffer.BlockCopy(text, 0, payload, 1, text.Length);
            byte[] frame = new byte[10 + payload.Length];
            Encoding.ASCII.GetBytes(id).CopyTo(frame, 0);
            WriteBigEndian(frame, 4, payload.Length);
            Buffer.BlockCopy(payload, 0, frame, 10, payload.Length);
            frames.Add(frame);
        }
        Frame("TIT2", title);
        Frame("TPE1", artist);
        Frame("TALB", album);
        Frame("TDRC", year);
        Frame("TRCK", track);
        Frame("TCON", genre);
        Frame("TLEN", "180000");

        int bodyLength = frames.Sum(frame => frame.Length);
        using var stream = new MemoryStream();
        stream.Write(Encoding.ASCII.GetBytes("ID3"));
        stream.WriteByte(3);
        stream.WriteByte(0);
        stream.WriteByte(0);
        WriteSynchSafe(stream, bodyLength);
        foreach (byte[] frame in frames) stream.Write(frame);
        // 100 个 MPEG1 Layer3 帧（TagLib/预检都认这是真音频，且能算出一段时长）
        for (int index = 0; index < 100; index++)
        {
            stream.Write(new byte[] { 0xFF, 0xFB, 0x90, 0x64 });
            stream.Write(new byte[413]);
        }
        return stream.ToArray();
    }

    /// <summary>FLAC：STREAMINFO + 大 padding + VORBIS_COMMENT（标签在大头窗口里）。</summary>
    private static byte[] BuildFlac(string title = "夜航西飞", string artist = "陈粒", string album = "洄游")
    {
        // VorbisComment：vendor + count + 3 条评论
        using var commentStream = new MemoryStream();
        WriteLittleEndian(commentStream, 4);
        commentStream.Write(Encoding.ASCII.GetBytes("test"));
        WriteLittleEndian(commentStream, 3);
        foreach (string comment in new[] { $"TITLE={title}", $"ARTIST={artist}", $"ALBUM={album}" })
        {
            byte[] raw = Encoding.UTF8.GetBytes(comment);
            WriteLittleEndian(commentStream, raw.Length);
            commentStream.Write(raw);
        }
        byte[] commentBlock = commentStream.ToArray();

        using var stream = new MemoryStream();
        stream.Write(Encoding.ASCII.GetBytes("fLaC"));

        // STREAMINFO（34 字节）：44.1kHz / 2ch / 16bit / 180s
        byte[] streamInfo = new byte[34];
        streamInfo[0] = 0x10;
        streamInfo[1] = 0x00;
        streamInfo[2] = 0x10;
        streamInfo[3] = 0x00;
        ulong packed = ((ulong)44_100 << 44) | ((ulong)1 << 41) | ((ulong)15 << 36) | (ulong)(44_100 * 180);
        for (int index = 0; index < 8; index++)
            streamInfo[10 + index] = (byte)(packed >> (8 * (7 - index)));
        stream.WriteByte(0x00); // last=0, type=0 STREAMINFO
        stream.WriteByte(0);
        stream.WriteByte(0);
        stream.WriteByte(34);
        stream.Write(streamInfo);

        // PADDING（300KB）：把 VORBIS_COMMENT 推到 256KB 头窗口之外
        const int padding = 300 * 1024;
        stream.WriteByte(0x01); // last=0, type=1 PADDING
        stream.WriteByte(unchecked((byte)(padding >> 16)));
        stream.WriteByte(unchecked((byte)(padding >> 8)));
        stream.WriteByte(unchecked((byte)padding));
        stream.Write(new byte[padding]);

        // VORBIS_COMMENT（最后一个块）
        stream.WriteByte(0x84); // last=1, type=4
        stream.WriteByte((byte)(commentBlock.Length >> 16));
        stream.WriteByte((byte)(commentBlock.Length >> 8));
        stream.WriteByte((byte)commentBlock.Length);
        stream.Write(commentBlock);
        return stream.ToArray();
    }

    /// <summary>MP4：头部只有 ftyp（moov 在尾部），尾部 moov 含 mvhd + ilst。</summary>
    private static (byte[] Head, byte[] Tail) BuildM4a()
    {
        byte[] ftyp = Atom("ftyp", Encoding.ASCII.GetBytes("M4A isomM4A "));
        byte[] head = ftyp.Concat(new byte[512]).ToArray();

        byte[] mvhdPayload = new byte[100];
        mvhdPayload[0] = 0;
        WriteBigEndian(mvhdPayload, 12, 1000); // timescale
        WriteBigEndian(mvhdPayload, 16, 180_000); // duration（timescale=1000 → 180s）
        byte[] mvhd = Atom("mvhd", mvhdPayload);

        byte[] ilst = Atom("ilst", new[]
        {
            TextEntry("©nam", "夜航西飞"),
            TextEntry("©ART", "陈粒"),
            TextEntry("©alb", "洄游"),
        }.SelectMany(bytes => bytes).ToArray());
        byte[] meta = Atom("meta", new byte[4].Concat(ilst).ToArray());
        byte[] udta = Atom("udta", meta);
        byte[] moov = Atom("moov", mvhd.Concat(udta).ToArray());
        return (head, moov);
    }

    private static byte[] TextEntry(string type, string value)
    {
        byte[] text = Encoding.UTF8.GetBytes(value);
        byte[] data = Atom("data", new byte[8].Concat(text).ToArray());
        return Atom(type, data);
    }

    private static byte[] Atom(string type, byte[] payload)
    {
        byte[] atom = new byte[8 + payload.Length];
        WriteBigEndian(atom, 0, 8 + payload.Length);
        Encoding.Latin1.GetBytes(type).CopyTo(atom, 4);
        Buffer.BlockCopy(payload, 0, atom, 8, payload.Length);
        return atom;
    }

    private static void WriteBigEndian(byte[] target, int offset, int value)
    {
        target[offset] = (byte)(value >> 24);
        target[offset + 1] = (byte)(value >> 16);
        target[offset + 2] = (byte)(value >> 8);
        target[offset + 3] = (byte)value;
    }

    private static void WriteSynchSafe(MemoryStream stream, int value)
    {
        stream.WriteByte((byte)((value >> 21) & 0x7F));
        stream.WriteByte((byte)((value >> 14) & 0x7F));
        stream.WriteByte((byte)((value >> 7) & 0x7F));
        stream.WriteByte((byte)(value & 0x7F));
    }

    private static void WriteLittleEndian(MemoryStream stream, int value)
    {
        stream.WriteByte((byte)value);
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)(value >> 16));
        stream.WriteByte((byte)(value >> 24));
    }

    // ── DB 播种/读取 ────────────────────────────────────────────────────────

    private static int SeedSong(
        TestDatabase test,
        string remoteId,
        long fileSize,
        int durationSeconds = 0,
        int artistId = 0,
        SongSource source = SongSource.WebDAV)
    {
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO Songs (Title, ArtistId, Duration, FilePath, FileSize, RemoteId,
                               DateAdded, DateModified, Source, Protocol, MediaStoreId)
            VALUES ($title, $artistId, $duration, $path, $size, $remoteId, 1000, 1000, $source, 0, 0);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$title", "骨架");
        cmd.Parameters.AddWithValue("$artistId", artistId > 0 ? artistId : DBNull.Value);
        cmd.Parameters.AddWithValue("$duration", durationSeconds);
        cmd.Parameters.AddWithValue("$path", "http://server" + remoteId);
        cmd.Parameters.AddWithValue("$size", fileSize);
        cmd.Parameters.AddWithValue("$remoteId", remoteId);
        cmd.Parameters.AddWithValue("$source", (int)source);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private sealed record SongRow(
        string Title,
        int Duration,
        int ArtistId,
        int AlbumId,
        int Year,
        int TrackNumber,
        string? Genre);

    private static SongRow ReadSong(TestDatabase test, int songId)
    {
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT Title, COALESCE(Duration,0), COALESCE(ArtistId,0), COALESCE(AlbumId,0),
                   COALESCE(Year,0), COALESCE(TrackNumber,0), Genre
            FROM Songs WHERE Id = $id
            """;
        cmd.Parameters.AddWithValue("$id", songId);
        using var reader = cmd.ExecuteReader();
        Assert.True(reader.Read());
        return new SongRow(
            reader.GetString(0),
            reader.GetInt32(1),
            reader.GetInt32(2),
            reader.GetInt32(3),
            reader.GetInt32(4),
            reader.GetInt32(5),
            reader.IsDBNull(6) ? null : reader.GetString(6));
    }

    // ── 一、三级 Range 策略 ────────────────────────────────────────────────

    [Fact]
    public async Task Head256KbHitUsesRangeOnlyWithoutDownloadingWholeFile()
    {
        using var test = new TestDatabase();
        byte[] mp3 = BuildId3Mp3();
        int songId = SeedSong(test, "/music/song.mp3", mp3.Length);
        var reader = new FakeRangeReader
        {
            Responder = (_, offset, length) => offset == 0 ? mp3[..Math.Min(length, mp3.Length)] : null,
        };
        var cache = new FakeTrackCache();
        int fallbackCalls = 0;
        RemoteSourceService service = Service(
            test, reader,
            (_, _) =>
            {
                Interlocked.Increment(ref fallbackCalls);
                return Task.FromResult<AudioTagSnapshot?>(null);
            },
            cache);

        RemoteBackfillResult result = await service.BackfillMetadataAsync(Profile());

        Assert.Equal(1, result.Updated);
        Assert.Equal(0, fallbackCalls); // 头窗口已解出标签，不下载整首
        Assert.Equal(0, cache.Calls);
        Assert.Single(reader.Requests);
        Assert.Equal(0, reader.Requests[0].Offset);
        Assert.Equal(MetadataBackfillRules.TagHeadBytes, reader.Requests[0].Length);
        SongRow row = ReadSong(test, songId);
        Assert.Equal("夜航西飞", row.Title);
        Assert.Equal(180, row.Duration); // ID3 TLEN
        Assert.Equal(2023, row.Year);
        Assert.Equal(3, row.TrackNumber);
        Assert.True(row.ArtistId > 0);
        Assert.True(row.AlbumId > 0);
    }

    [Fact]
    public async Task LargeFlacTagRequiresSecondTwoMegabyteHeadRead()
    {
        using var test = new TestDatabase();
        byte[] flac = BuildFlac();
        int songId = SeedSong(test, "/music/song.flac", flac.Length);
        var reader = new FakeRangeReader
        {
            Responder = (_, _, length) => length switch
            {
                MetadataBackfillRules.TagHeadBytes => flac[..16], // 头部窗口截断：解析不出标签/时长
                MetadataBackfillRules.TagHeadLargeBytes => flac,
                _ => null,
            },
        };
        int fallbackCalls = 0;
        RemoteSourceService service = Service(
            test, reader,
            (_, _) =>
            {
                Interlocked.Increment(ref fallbackCalls);
                return Task.FromResult<AudioTagSnapshot?>(null);
            });

        RemoteBackfillResult result = await service.BackfillMetadataAsync(Profile());

        Assert.Equal(1, result.Updated);
        Assert.Equal(0, fallbackCalls);
        Assert.Equal(2, reader.Requests.Count);
        Assert.Equal(MetadataBackfillRules.TagHeadBytes, reader.Requests[0].Length);
        Assert.Equal(MetadataBackfillRules.TagHeadLargeBytes, reader.Requests[1].Length);
        SongRow row = ReadSong(test, songId);
        Assert.Equal("夜航西飞", row.Title);
        Assert.Equal(180, row.Duration); // STREAMINFO 总样本数 → 秒
    }

    [Fact]
    public void Mp4TailParserReadsTagsAndDuration()
    {
        (_, byte[] tail) = BuildM4a();
        AudioTagSnapshot? snapshot = RemoteTagExtractor.TryParseMp4(tail);
        Assert.NotNull(snapshot);
        Assert.Equal(180_000, snapshot!.DurationMs);
        Assert.Equal("夜航西飞", snapshot.Title);
        Assert.Equal("陈粒", snapshot.Artist);
    }

    [Fact]
    public async Task Mp4WithMoovAtTailUsesEightMegabyteTailWindow()
    {
        using var test = new TestDatabase();
        (byte[] head, byte[] tail) = BuildM4a();
        const long fileSize = 20L * 1024 * 1024; // 尾部 offset = 12MB
        int songId = SeedSong(test, "/music/song.m4a", fileSize);
        var reader = new FakeRangeReader
        {
            Responder = (_, offset, length) => offset switch
            {
                0 => head,
                _ when offset == fileSize - MetadataBackfillRules.TagTailBytes => tail,
                _ => null,
            },
        };
        RemoteSourceService service = Service(
            test, reader, (_, _) => Task.FromResult<AudioTagSnapshot?>(null));

        RemoteBackfillResult result = await service.BackfillMetadataAsync(Profile());

        Assert.Equal(1, result.Updated);
        Assert.Equal(2, reader.Requests.Count);
        Assert.Equal(0, reader.Requests[0].Offset);
        Assert.Equal(fileSize - MetadataBackfillRules.TagTailBytes, reader.Requests[1].Offset);
        Assert.Equal(MetadataBackfillRules.TagTailBytes, reader.Requests[1].Length);
        SongRow row = ReadSong(test, songId);
        Assert.Equal("夜航西飞", row.Title);
        Assert.Equal("陈粒", ReadArtistName(test, songId));
        Assert.Equal(180, row.Duration); // DB 存秒（tags 是 180_000ms）
    }

    [Fact]
    public async Task LooksLikeAudioRejectsGarbageWithoutWholeFileFallback()
    {
        using var test = new TestDatabase();
        int songId = SeedSong(test, "/music/song.mp3", 1000);
        var reader = new FakeRangeReader { Responder = (_, _, _) => Encoding.ASCII.GetBytes("not audio") };
        var cache = new FakeTrackCache();
        int fallbackCalls = 0;
        RemoteSourceService service = Service(
            test, reader,
            (_, _) =>
            {
                Interlocked.Increment(ref fallbackCalls);
                return Task.FromResult<AudioTagSnapshot?>(null);
            },
            cache);

        RemoteBackfillResult result = await service.BackfillMetadataAsync(Profile());

        Assert.Equal(0, result.Updated);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(0, fallbackCalls);
        Assert.Equal(0, cache.Calls);
        Assert.Single(reader.Requests);
        Assert.Equal(0, ReadSong(test, songId).ArtistId);
    }

    [Fact]
    public async Task RangeUnavailableFallsBackToWholeFileCache()
    {
        using var test = new TestDatabase();
        int songId = SeedSong(test, "/music/song.flac", 12_345);
        var reader = new FakeRangeReader { Responder = (_, _, _) => null };
        var cache = new FakeTrackCache();
        int fallbackCalls = 0;
        RemoteSourceService service = Service(
            test, reader,
            (_, _) =>
            {
                Interlocked.Increment(ref fallbackCalls);
                return Task.FromResult<AudioTagSnapshot?>(new AudioTagSnapshot(
                    Title: "夜航西飞", Artist: "陈粒", Album: "洄游", DurationMs: 180_000));
            },
            cache);

        RemoteBackfillResult result = await service.BackfillMetadataAsync(Profile());

        Assert.Equal(1, result.Updated);
        Assert.Single(reader.Requests); // 头窗口失败即回落，不继续要 2MB/尾
        Assert.Equal(1, fallbackCalls);
        Assert.Equal(1, cache.Calls);
        Assert.Equal("夜航西飞", ReadSong(test, songId).Title);
    }

    [Fact]
    public async Task RangeHasNoUsefulTagsFallsBackToWholeFileCache()
    {
        using var test = new TestDatabase();
        int songId = SeedSong(test, "/music/song.mp3", 4096);
        // 头字节像音频（ID3 头）但没有任何标签帧 → Range 阶段空手，回落整首
        byte[] headerOnly = new byte[] { (byte)'I', (byte)'D', (byte)'3', 3, 0, 0, 0, 0, 0, 0, 0xFF, 0xFB, 0x90, 0x64 };
        var reader = new FakeRangeReader { Responder = (_, _, _) => headerOnly };
        var cache = new FakeTrackCache();
        int fallbackCalls = 0;
        RemoteSourceService service = Service(
            test, reader,
            (_, _) =>
            {
                Interlocked.Increment(ref fallbackCalls);
                return Task.FromResult<AudioTagSnapshot?>(new AudioTagSnapshot(
                    Title: "整首解出", Artist: "陈粒", DurationMs: 200_000));
            },
            cache);

        RemoteBackfillResult result = await service.BackfillMetadataAsync(Profile());

        Assert.Equal(1, result.Updated);
        Assert.True(fallbackCalls >= 1);
        Assert.Equal(1, cache.Calls);
        Assert.Equal("整首解出", ReadSong(test, songId).Title);
    }

    [Fact]
    public async Task CancellationDuringRangeReadPropagates()
    {
        using var test = new TestDatabase();
        SeedSong(test, "/music/song.mp3", 4096);
        var reader = new FakeRangeReader
        {
            Responder = (_, _, _) => throw new OperationCanceledException(),
        };
        RemoteSourceService service = Service(
            test, reader, (_, _) => Task.FromResult<AudioTagSnapshot?>(null));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.BackfillMetadataAsync(Profile(), progress: null, cts.Token));
    }

    private static string ReadArtistName(TestDatabase test, int songId)
    {
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT COALESCE(a.Name, '') FROM Songs s LEFT JOIN Artists a ON a.Id = s.ArtistId
            WHERE s.Id = $id
            """;
        cmd.Parameters.AddWithValue("$id", songId);
        return Convert.ToString(cmd.ExecuteScalar()) ?? "";
    }

    // ── 二、RemoteRangeReader 本身（HTTP / 本地文件） ──────────────────────

    private sealed class StubHandler : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = new();
        public Func<HttpRequestMessage, HttpResponseMessage> Responder { get; set; } =
            _ => new HttpResponseMessage(HttpStatusCode.NotFound);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(Responder(request));
        }
    }

    private static HttpResponseMessage Bytes(byte[] body, HttpStatusCode status)
        => new(status) { Content = new ByteArrayContent(body) };

    private static Song RemoteSong(string url) => new()
    {
        Id = 1,
        FilePath = url,
        FileSizeBytes = 1000,
        Source = SongSource.WebDAV,
        Protocol = ProtocolType.WebDAV,
        RemoteId = "/music/song.mp3",
    };

    [Fact]
    public async Task Http206ReturnsRequestedWindow()
    {
        byte[] body = Enumerable.Range(0, 100).Select(index => (byte)index).ToArray();
        var handler = new StubHandler
        {
            Responder = request =>
            {
                Assert.Equal("bytes=100-199", request.Headers.GetValues("Range").Single());
                return Bytes(body, HttpStatusCode.PartialContent);
            },
        };
        var reader = new RemoteRangeReader(new HttpClient(handler));

        byte[]? window = await reader.ReadRangeAsync(RemoteSong("http://server/music/song.mp3"), 100, 100);

        Assert.NotNull(window);
        Assert.Equal(body, window);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Http200WholeResponseIsRequestedOnceThenSliced()
    {
        byte[] whole = Enumerable.Range(0, 1000).Select(index => (byte)(index % 251)).ToArray();
        var handler = new StubHandler { Responder = _ => Bytes(whole, HttpStatusCode.OK) };
        var reader = new RemoteRangeReader(new HttpClient(handler));
        Song song = RemoteSong("http://server/music/song.mp3");

        byte[]? first = await reader.ReadRangeAsync(song, 0, 10);
        byte[]? second = await reader.ReadRangeAsync(song, 500, 5);

        Assert.Equal(whole[..10], first);
        Assert.Equal(whole.Skip(500).Take(5), second);
        Assert.Single(handler.Requests); // 200 整份只请求一次（按 URL 缓存）
    }

    [Fact]
    public async Task HttpErrorStatusesReturnNull()
    {
        var handler = new StubHandler
        {
            Responder = _ => new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable),
        };
        var reader = new RemoteRangeReader(new HttpClient(handler));
        Song song = RemoteSong("http://server/music/song.mp3");
        Assert.Null(await reader.ReadRangeAsync(song, 0, 10));

        handler.Responder = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);
        var second = new RemoteRangeReader(new HttpClient(handler));
        Assert.Null(await second.ReadRangeAsync(song, 0, 10));

        handler.Responder = _ => throw new HttpRequestException("boom");
        var third = new RemoteRangeReader(new HttpClient(handler));
        Assert.Null(await third.ReadRangeAsync(song, 0, 10));
    }

    [Fact]
    public async Task HttpUrlUserInfoBecomesAuthorizationHeader()
    {
        var handler = new StubHandler { Responder = _ => Bytes(new byte[] { 1, 2, 3 }, HttpStatusCode.PartialContent) };
        var reader = new RemoteRangeReader(new HttpClient(handler));

        await reader.ReadRangeAsync(RemoteSong("http://user:pass@server/music/song.mp3"), 0, 3);

        HttpRequestMessage request = Assert.Single(handler.Requests);
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("user:pass")),
            request.Headers.Authorization!.ToString());
        Assert.DoesNotContain("@server", request.RequestUri!.ToString());
    }

    [Fact]
    public async Task LocalFileRangeUsesSeekAndRead()
    {
        string dir = TestPaths.TempDirectory("range-local");
        try
        {
            string path = Path.Combine(dir, "song.flac");
            byte[] content = Enumerable.Range(0, 500).Select(index => (byte)(index % 256)).ToArray();
            await File.WriteAllBytesAsync(path, content);
            var reader = new RemoteRangeReader();
            Song song = new()
            {
                Id = 2,
                FilePath = path,
                FileSizeBytes = content.Length,
                Source = SongSource.SMB,
                Protocol = ProtocolType.SMB,
            };

            byte[]? window = await reader.ReadRangeAsync(song, 100, 50);
            byte[]? beyond = await reader.ReadRangeAsync(song, content.Length + 1, 10);

            Assert.Equal(content.Skip(100).Take(50), window);
            Assert.Null(beyond);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响结果 */ }
        }
    }
}
