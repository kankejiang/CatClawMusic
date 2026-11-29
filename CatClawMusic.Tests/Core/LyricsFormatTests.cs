using System.IO.Compression;
using System.Text;
using CatClawMusic.Core.Lyrics;
using Xunit;

namespace CatClawMusic.Tests.Core;

public class TtmlParserTests
{
    [Fact]
    public void ParsesAllTimestampForms()
    {
        Assert.Equal(7_240, TtmlParser.ParseTimestamp("00:07.240"));
        Assert.Equal(7_240, TtmlParser.ParseTimestamp("00:00:07.24"));
        Assert.Equal(245, TtmlParser.ParseTimestamp("00:00:00.2456"));
        Assert.Equal(3_500, TtmlParser.ParseTimestamp("00:00:03:15"));
        Assert.Equal(2_000, TtmlParser.ParseTimestamp("2s"));
        Assert.Equal(3_725_000, TtmlParser.ParseTimestamp("PT1H2M5S"));
        Assert.Null(TtmlParser.ParseTimestamp("nonsense"));
        Assert.Null(TtmlParser.ParseTimestamp(null));
    }

    [Fact]
    public void ParsesAgentsAndMergesDuetLines()
    {
        string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <tt xmlns:ttm="http://www.w3.org/ns/ttml#metadata" xmlns:itunes="http://music.apple.com/itms">
              <metadata>
                <ttm:agent xml:id="v1" type="person"><ttm:name>女声</ttm:name></ttm:agent>
                <ttm:agent xml:id="v2" type="person"><ttm:name>男声</ttm:name></ttm:agent>
                <ttm:agent xml:id="bgv1" type="person"><ttm:name>和声</ttm:name></ttm:agent>
              </metadata>
              <body><div>
                <p begin="00:01.000" end="00:04.000" ttm:agent="v1">第一句</p>
                <p begin="00:01.000" end="00:04.000" ttm:agent="v2">第二句</p>
                <p begin="00:05.000" ttm:agent="bgv1">和声句</p>
              </div></body>
            </tt>
            """;

        var lyrics = TtmlParser.Parse(xml);
        Assert.NotNull(lyrics);
        Assert.Equal(2, lyrics!.Lines.Count);
        Assert.Equal("第一句", lyrics.Lines[0].Text);
        Assert.Equal("第二句", lyrics.Lines[0].SecondaryText);
        Assert.Equal("女声", lyrics.Lines[0].SingerName);
        Assert.True(lyrics.HasPerLineAlignment);
        Assert.Equal("和声句", lyrics.Lines[1].Text);
        Assert.True(lyrics.Lines[1].IsBackingVocal);
    }

    [Fact]
    public void ConvertsRelativeSpanOffsetsToAbsolute()
    {
        string xml = """
            <?xml version="1.0"?>
            <tt><body><div>
              <p begin="00:20.000" end="00:23.000"><span begin="00:00.000" end="00:01.000">你</span><span begin="00:01.000" end="00:02.500">好</span></p>
            </div></body></tt>
            """;

        var lyrics = TtmlParser.Parse(xml);
        Assert.NotNull(lyrics);
        var words = lyrics!.Lines[0].WordTimestamps;
        Assert.NotNull(words);
        Assert.Equal(20_000, words![0].StartMs);
        Assert.Equal(1_000, words[0].DurationMs);
        Assert.Equal(21_000, words[1].StartMs);
        Assert.Equal("你好", lyrics.Lines[0].Text);
    }

    [Fact]
    public void ConvertsBrToNewlineAndOmitsWordsWithoutSpans()
    {
        string xml = """<?xml version="1.0"?><tt><body><div><p begin="00:01.000">A<br/>B</p></div></body></tt>""";
        var lyrics = TtmlParser.Parse(xml);
        Assert.NotNull(lyrics);
        Assert.Equal("A\nB", lyrics!.Lines[0].Text);
        Assert.Null(lyrics.Lines[0].WordTimestamps);
    }

    [Fact]
    public void RejectsGarbageAndMissingBody()
    {
        Assert.Null(TtmlParser.Parse("<tt><div><p begin=\"1s\">x</p></div></tt>"));
        Assert.Null(TtmlParser.Parse("not xml at all"));
        Assert.Null(TtmlParser.Parse(null));
    }

    [Fact]
    public void SanitizeKeepsEmoji()
    {
        string xml = """<?xml version="1.0"?><tt><body><div><p begin="00:01.000">你好😀世界</p></div></body></tt>""";
        Assert.Equal("你好😀世界", TtmlParser.Parse(xml)!.Lines[0].Text);
    }
}

public class AmllParserTests
{
    [Fact]
    public void WordOffsetsBecomeAbsolute()
    {
        string json = """
            {"lyrics":{"lines":[
              {"startTime":15000,"content":"起风了","words":[
                 {"word":"起","startTime":0,"endTime":211},
                 {"word":"风","startTime":211,"endTime":422},
                 {"word":"了","startTime":422,"endTime":700}
              ]},
              {"startTime":20000,"content":"","role":"v1000"}
            ]}}
            """;

        Assert.True(AmllParser.LooksLike(json));
        var lyrics = AmllParser.Parse(json);
        Assert.NotNull(lyrics);
        Assert.Equal(2, lyrics!.Lines.Count);
        var words = lyrics.Lines[0].WordTimestamps;
        Assert.NotNull(words);
        Assert.Equal(15_000, words![0].StartMs);
        Assert.Equal(15_211, words[1].StartMs);
        Assert.Equal(15_422, words[2].StartMs);
        Assert.Equal(211, words[0].DurationMs);
        Assert.True(lyrics.Lines[1].IsBackingVocal);
    }

    [Fact]
    public void DefaultsWordDurationTo200Ms()
    {
        string json = """{"lyrics":{"lines":[{"startTime":1000,"content":"啦","words":[{"word":"啦","startTime":0}]}]}}""";
        var lyrics = AmllParser.Parse(json);
        Assert.NotNull(lyrics);
        Assert.Equal(200, lyrics!.Lines[0].WordTimestamps![0].DurationMs);
        Assert.Equal(1_000, lyrics.Lines[0].WordTimestamps![0].StartMs);
    }

    [Fact]
    public void RejectsApiErrorPayload()
    {
        Assert.True(AmllParser.LooksLike("""{"code":404,"message":"not found"}"""));
        Assert.Null(AmllParser.Parse("""{"code":404,"message":"not found"}"""));
        Assert.Null(AmllParser.Parse("{not json"));
        Assert.Null(AmllParser.Parse("""{"lyrics":{"lines":[]}}"""));
    }
}

public class KrcParserTests
{
    [Fact]
    public void ParsesKrcTextBlocks()
    {
        string text = "[id:qrc_id]\n[0,500]第一句<20,120>第<140,180>一句\n[500,600]<0,300>只<300,300>有逐字\n";
        var lyrics = KrcParser.ParseKrcText(text);
        Assert.NotNull(lyrics);
        Assert.Equal(2, lyrics!.Lines.Count);
        Assert.Equal(0, lyrics.Lines[0].StartMs);
        Assert.Equal("第一句", lyrics.Lines[0].Text);
        Assert.Equal(20, lyrics.Lines[0].WordTimestamps![0].StartMs);
        Assert.Equal(500, lyrics.Lines[1].StartMs);
        Assert.Equal(500, lyrics.Lines[1].WordTimestamps![0].StartMs);
        Assert.Equal(800, lyrics.Lines[1].WordTimestamps![1].StartMs);
    }

    [Fact]
    public void KrcDoesNotSortOrMerge()
    {
        var lyrics = KrcParser.ParseKrcText("[9000,500]后\n[1000,500]前\n미안해\n");
        Assert.NotNull(lyrics);
        Assert.Equal(new[] { 9_000L, 1_000L }, lyrics!.Lines.Select(line => line.StartMs));
        Assert.Null(lyrics.Lines[0].Translation);
    }

    [Fact]
    public void RejectsWrongMagic()
    {
        Assert.Null(KrcParser.Parse(null));
        Assert.Null(KrcParser.Parse(Array.Empty<byte>()));
        Assert.Null(KrcParser.Parse(Encoding.ASCII.GetBytes("YXnotakrcfile")));
    }

    [Fact]
    public void ParsesCompressedKrcFile()
    {
        string text = "[id:test]\n[1000,500]<0,250>你<250,250>好\n";
        byte[] file = BuildEncryptedContainer("krc1", text, KrcKey, 16);
        var lyrics = KrcParser.Parse(file);
        Assert.NotNull(lyrics);
        Assert.Equal("你好", lyrics!.Lines[0].Text);
        Assert.Equal(1_000, lyrics.Lines[0].WordTimestamps![0].StartMs);
        Assert.Equal(1_250, lyrics.Lines[0].WordTimestamps![1].StartMs);
    }

    [Fact]
    public void ParsesQrcXmlWithAbsoluteWordTimes()
    {
        string xml = """
            <Qrc><body><line t="1000"><s w="你" p="1000" t="200"/><s w="好" p="1200" t="300"/></line></body></Qrc>
            """;
        byte[] file = BuildEncryptedContainer("QRC1", xml, QrcKey, 64);
        var lyrics = KrcParser.ParseQrc(file);
        Assert.NotNull(lyrics);
        Assert.Equal("你好", lyrics!.Lines[0].Text);
        Assert.Equal(1_000, lyrics.Lines[0].WordTimestamps![0].StartMs);
        Assert.Equal(1_200, lyrics.Lines[0].WordTimestamps![1].StartMs);
    }

    private static readonly byte[] KrcKey =
    {
        0x40, 0x47, 0x61, 0x77, 0x5e, 0x32, 0x74, 0x47, 0x51, 0x36, 0x31, 0x2d,
        0xce, 0xd2, 0x6e, 0x69,
    };

    private static readonly byte[] QrcKey =
    {
        0x3b, 0x44, 0x51, 0x62, 0x3e, 0x58, 0x31, 0x52, 0x34, 0x55, 0x3f, 0x73, 0x42, 0x67, 0x35, 0x6d,
        0x30, 0x6d, 0x36, 0x70, 0x3e, 0x59, 0x31, 0x4c, 0x33, 0x4e, 0x31, 0x52, 0x35, 0x6e, 0x30, 0x6a,
        0x30, 0x71, 0x36, 0x73, 0x3f, 0x5b, 0x31, 0x45, 0x3c, 0x6c, 0x33, 0x55, 0x33, 0x64, 0x30, 0x70,
        0x31, 0x71, 0x36, 0x73, 0x3f, 0x5b, 0x31, 0x45, 0x3c, 0x6c, 0x33, 0x55, 0x33, 0x64, 0x30, 0x70,
    };

    private static byte[] BuildEncryptedContainer(string magic, string text, byte[] key, int keySize)
    {
        byte[] compressed;
        using (var output = new MemoryStream())
        {
            using (var zlib = new ZLibStream(output, CompressionMode.Compress, leaveOpen: true))
            {
                byte[] plain = Encoding.UTF8.GetBytes(text);
                zlib.Write(plain, 0, plain.Length);
            }
            compressed = output.ToArray();
        }

        byte[] result = new byte[4 + compressed.Length];
        Encoding.Latin1.GetBytes(magic).CopyTo(result, 0);
        for (int i = 0; i < compressed.Length; i++)
            result[4 + i] = (byte)(compressed[i] ^ key[i % keySize]);
        return result;
    }
}

public class LyricsEncodingAndLocatorTests
{
    [Fact]
    public void ContentSniffingRoutesToTheRightParser()
    {
        var lrc = LyricsEncoding.ParseContent("[00:01.00]一句");
        Assert.NotNull(lrc);
        Assert.Equal("一句", lrc!.Lines[0].Text);

        var amll = LyricsEncoding.ParseContent("""{"lyrics":{"lines":[{"startTime":1000,"content":"aml行"}]}}""");
        Assert.NotNull(amll);
        Assert.Equal("aml行", amll!.Lines[0].Text);

        var ttml = LyricsEncoding.ParseContent(
            """<?xml version="1.0"?><tt><body><div><p begin="00:02.000">ttml行</p></div></body></tt>""");
        Assert.NotNull(ttml);
        Assert.Equal("ttml行", ttml!.Lines[0].Text);
        Assert.Equal(2_000, ttml.Lines[0].StartMs);

        Assert.Null(LyricsEncoding.ParseContent(null));
        Assert.Null(LyricsEncoding.ParseContent("[ti:只有元数据]"));
    }

    [Fact]
    public void CandidateOrderPutsTextBeforeBinary()
    {
        var candidates = LyricsFileLocator.Candidates("/sdcard/Music/Train - Hey/song.mp3");
        Assert.Equal(
            new[]
            {
                "/sdcard/Music/Train - Hey/song.lrc",
                "/sdcard/Music/Train - Hey/song.ttml",
                "/sdcard/Music/Train - Hey/song.xml",
                "/sdcard/Music/Train - Hey/song.krc",
                "/sdcard/Music/Train - Hey/song.qrc",
            },
            candidates);
        Assert.Equal("/sdcard/Music/Train - Hey", LyricsFileLocator.DirectoryOf("/sdcard/Music/Train - Hey/song.mp3"));
        Assert.Equal("song", LyricsFileLocator.BaseName("/sdcard/Music/song.mp3"));
    }

    [Fact]
    public void FuzzyPickPrefersLrcThenTtmlThenXml()
    {
        var files = new[] { "其他.lrc", "晴天.ttml", "晴天.xml", "晴天.lrc" };
        Assert.Equal("晴天.lrc", LyricsFileLocator.FuzzyPick(files, "晴天"));
        Assert.Equal("晴天.ttml", LyricsFileLocator.FuzzyPick(files.Where(f => f != "晴天.lrc"), "晴天"));
        Assert.Null(LyricsFileLocator.FuzzyPick(files, "不存在的歌"));
        Assert.Null(LyricsFileLocator.FuzzyPick(files, "  "));
    }
}
