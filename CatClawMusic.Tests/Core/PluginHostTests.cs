using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using CatClawMusic.Core.Plugins;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>
/// 插件宿主协议/规则层（Core/Plugins）的纯规则单测：分帧、payload、清单 v2、目录扫描、
/// 市场/目录清单、版本比较、入口解析。全部不碰 IO/进程/网络（IO 部分在 Data 的 PluginHostTests）。
/// </summary>
public sealed class PluginHostTests
{
    // ── 分帧 ────────────────────────────────────────────────────────────────

    [Fact]
    public void FrameDecoderReassemblesSplitAndStickyFrames()
    {
        var decoder = new FrameDecoder();

        Assert.Empty(decoder.Feed("""{"id":1"""));
        Assert.Empty(decoder.Feed("""}"""));
        Assert.Equal(new[] { """{"id":1}""" }, decoder.Feed("\n"));

        // 一块里粘了多条 + 一行空行（握手/心跳留下的）都要正确处理
        IReadOnlyList<string> frames = decoder.Feed("{\"id\":2}\n\n{\"id\":3}\r\n");
        Assert.Equal(new[] { """{"id":2}""", """{"id":3}""" }, frames);
        Assert.Empty(decoder.Feed(""));
    }

    [Fact]
    public void FrameDecoderDropsOversizedLineAndRecovers()
    {
        var decoder = new FrameDecoder(maxLineChars: 8);

        Assert.Empty(decoder.Feed("123456789")); // 超过 8 字符 → 开始丢弃
        Assert.Empty(decoder.Feed("0123456789\n")); // 超长行结束 → 丢弃整行
        Assert.Equal(new[] { "ok" }, decoder.Feed("ok\n"));
    }

    [Fact]
    public void FrameDecoderResetDropsHalfLine()
    {
        var decoder = new FrameDecoder();
        Assert.Empty(decoder.Feed("half-a"));

        decoder.Reset();
        Assert.Equal(new[] { "second" }, decoder.Feed("second\n"));
    }

    [Fact]
    public void EncodeLineKeepsExactlyOneTrailingNewline()
    {
        Assert.Equal("abc\n", FrameDecoder.EncodeLine("abc"));
        Assert.Equal("abc\n", FrameDecoder.EncodeLine("abc\r\n"));
        Assert.Equal("abc\n", FrameDecoder.EncodeLine("abc\n\n"));
    }

    // ── payload ────────────────────────────────────────────────────────────

    [Fact]
    public void SearchParamsClampPageAndPageSize()
    {
        JsonObject clamped = PluginPayloads.SearchParams("周杰伦", page: 0, pageSize: 0);
        Assert.Equal("周杰伦", clamped["keyword"]!.GetValue<string>());
        Assert.Equal(PluginPayloads.FirstPage, clamped["page"]!.GetValue<int>());
        Assert.Equal(1, clamped["page_size"]!.GetValue<int>());

        JsonObject normal = PluginPayloads.SearchParams("x", 3, 20);
        Assert.Equal(3, normal["page"]!.GetValue<int>());
        Assert.Equal(20, normal["page_size"]!.GetValue<int>());
    }

    [Fact]
    public void PlayUrlAcceptsBareStringAndWrappedObject()
    {
        Assert.Equal("https://a/1.mp3", PluginPayloads.PlayUrlFrom(JsonValue.Create("https://a/1.mp3")));
        Assert.Equal(
            "https://a/2.mp3",
            PluginPayloads.PlayUrlFrom(new JsonObject { ["url"] = "  https://a/2.mp3  " }));
        Assert.Null(PluginPayloads.PlayUrlFrom(JsonValue.Create("   ")));
        Assert.Null(PluginPayloads.PlayUrlFrom(new JsonObject { ["url"] = 42 }));
        Assert.Null(PluginPayloads.PlayUrlFrom(null));
    }

    [Fact]
    public void LyricsAcceptsThreeStreamsAndAliases()
    {
        var full = PluginPayloads.LyricsFrom(new JsonObject
        {
            ["lrc"] = "[00:01.00] 你好",
            ["tlrc"] = "[00:01.00] hello",
            ["rlrc"] = "[00:01.00] nihao",
        });
        Assert.NotNull(full);
        Assert.Equal("[00:01.00] 你好", full!.Lrc);
        Assert.Equal("[00:01.00] hello", full.Translation);
        Assert.Equal("[00:01.00] nihao", full.Roma);

        var aliases = PluginPayloads.LyricsFrom(new JsonObject
        {
            ["translation"] = "译文",
            ["roma"] = "romaji",
        });
        Assert.NotNull(aliases);
        Assert.Null(aliases!.Lrc);
        Assert.Equal("译文", aliases.Translation);
        Assert.Equal("romaji", aliases.Roma);

        Assert.Equal("裸文本歌词", PluginPayloads.LyricsFrom(JsonValue.Create("裸文本歌词"))!.Lrc);
        Assert.Null(PluginPayloads.LyricsFrom(new JsonObject()));
        Assert.Null(PluginPayloads.LyricsFrom(JsonValue.Create("   ")));
        Assert.Null(PluginPayloads.LyricsFrom(null));
    }

    [Fact]
    public void PlaylistsSkipEntriesWithoutId()
    {
        var result = PluginPayloads.PluginRpcPlaylist.ListFrom(new JsonArray
        {
            new JsonObject { ["id"] = "p1", ["name"] = "歌单", ["cover_url"] = "c", ["count"] = "3" },
            new JsonObject { ["name"] = "没有 id" },
            new JsonObject { ["id"] = "p2" },
        });

        Assert.Equal(2, result.Count);
        Assert.Equal("p1", result[0].Id);
        Assert.Equal("歌单", result[0].Name);
        Assert.Equal(3, result[0].Count);
        Assert.Equal("p2", result[1].Id);

        JsonObject json = result[0].ToJson();
        Assert.Equal("p1", json["id"]!.GetValue<string>());
        Assert.Empty(PluginPayloads.PluginRpcPlaylist.ListFrom(null));
        Assert.Empty(PluginPayloads.PluginRpcPlaylist.ListFrom("not array"));
    }

    [Fact]
    public void IntOrNullAcceptsNumericStrings()
    {
        Assert.Equal(5, PluginPayloads.IntOrNull(JsonValue.Create(5)));
        Assert.Equal(7, PluginPayloads.IntOrNull(JsonValue.Create("7")));
        Assert.Null(PluginPayloads.IntOrNull(JsonValue.Create("七")));
        Assert.Null(PluginPayloads.IntOrNull(null));
    }

    // ── 清单 v2 ────────────────────────────────────────────────────────────

    private static PluginManifest Manifest(
        int protocol = PluginProtocol.Version,
        string id = "demo-source",
        IReadOnlyList<string>? platforms = null,
        IReadOnlyList<string>? capabilities = null,
        string minHostVersion = "",
        int timeoutMs = PluginManifest.DefaultTimeoutMs) => new(
        ProtocolVersion: protocol,
        Id: id,
        Name: "Demo",
        Version: "1.0.0",
        Platforms: platforms ?? Array.Empty<string>(),
        Capabilities: capabilities ?? Array.Empty<string>(),
        MinHostVersion: minHostVersion,
        TimeoutMs: timeoutMs);

    [Fact]
    public void ManifestValidateForHostCoversProtocolPlatformAndHostVersion()
    {
        Assert.Null(Manifest().ValidateForHost("windows", "1.0.0"));
        Assert.Equal("bad-id", Manifest(id: "Bad ID").ValidateForHost("windows", "1.0.0")!.Code);
        Assert.Equal("protocol", Manifest(protocol: 1).ValidateForHost("windows", "1.0.0")!.Code);
        Assert.Equal("platform",
            Manifest(platforms: new[] { "android" }).ValidateForHost("windows", "1.0.0")!.Code);
        Assert.Null(Manifest(platforms: new[] { "Windows" }).ValidateForHost("windows", "1.0.0"));

        PluginManifest tooNew = Manifest(minHostVersion: "2.0.0");
        Assert.Equal("host", tooNew.ValidateForHost("windows", "1.9.9")!.Code);
        Assert.Null(tooNew.ValidateForHost("windows", "2.0.0"));
    }

    [Fact]
    public void ManifestEffectiveCapabilitiesFiltersUnknown()
    {
        PluginManifest manifest = Manifest(capabilities: new[] { "play", "search", "future-capability" });
        Assert.Equal(new[] { "play", "search" }, manifest.EffectiveCapabilities.OrderBy(x => x));
        Assert.Empty(Manifest().EffectiveCapabilities);
    }

    [Fact]
    public void VersionsCompareNumericallyAcrossFormats()
    {
        Assert.True(PluginManifestRules.CompareVersions("1.10.0", "1.8.0") > 0);
        Assert.Equal(0, PluginManifestRules.CompareVersions("1.8", "1.8.0"));
        Assert.Equal(0, PluginManifestRules.CompareVersions("1.8.0-rc1", "1.8.0"));
        Assert.True(PluginMarketRules.IsNewerVersion("v1.10", "1.9"));
        Assert.False(PluginMarketRules.IsNewerVersion("1.0.3-beta", "1.0.3"));
        Assert.False(PluginMarketRules.IsNewerVersion("", "1.0"));
    }

    // ── catalog / 市场 ─────────────────────────────────────────────────────

    [Fact]
    public void CatalogParserReadsLegacyFormatAndCountsIncompatible()
    {
        const string raw = """
        {
          "schemaVersion": 1,
          "plugins": [
            { "id": "a", "name": "A", "versionCode": 2, "versionName": "1.1", "apiVersion": 5,
              "minHostApiVersion": 1, "downloadUrl": "https://x/a.zip", "sha256": "AB", "size": "12" },
            { "id": "b", "downloadUrl": "https://x/b.zip", "minHostApiVersion": 99 }
          ]
        }
        """;

        CatalogResult result = PluginCatalogParser.Parse(raw, hostApiVersion: 5);

        Assert.True(result.IsSuccess);
        CatalogPlugin plugin = Assert.Single(result.Plugins);
        Assert.Equal("a", plugin.Id);
        Assert.Equal(2, plugin.VersionCode);
        Assert.Equal("https://x/a.zip", plugin.DownloadUrl);
        Assert.Equal("ab", plugin.Sha256); // 统一小写，方便与下载摘要比较
        Assert.Equal(12, plugin.Size);
        Assert.True(plugin.HasChecksum);
        Assert.Equal(1, result.Incompatible);
    }

    [Fact]
    public void CatalogParserReadsReleaseManifestWithRelativeAssets()
    {
        const string raw = """
        { "generatedAt": "2025-01-01",
          "plugins": [ { "id": "p", "name": "P", "versionCode": 3, "versionName": "1.2", "root": "p", "asset": "p.zip" } ],
          "assets": [ "p.zip" ] }
        """;

        CatalogResult result = PluginCatalogParser.Parse(raw, hostApiVersion: 5, baseUrl: "https://rel/v1/");

        CatalogPlugin plugin = Assert.Single(result.Plugins);
        Assert.Equal("https://rel/v1/p.zip", plugin.DownloadUrl);
        Assert.False(plugin.HasChecksum);
        Assert.Equal(1, plugin.MinHostApiVersion);
    }

    [Fact]
    public void CatalogParserRejectsBrokenJsonAndMissingPlugins()
    {
        Assert.False(PluginCatalogParser.Parse("not json", 5).IsSuccess);
        Assert.False(PluginCatalogParser.Parse("""{"x":1}""", 5).IsSuccess);
        Assert.Contains("plugins", PluginCatalogParser.Parse("""{"x":1}""", 5).Error!);

        CatalogResult empty = PluginCatalogParser.Parse("""{"plugins":[]}""", 5);
        Assert.True(empty.IsSuccess);
        Assert.Empty(empty.Plugins);
    }

    [Fact]
    public void UpdateStatusAndChecksumVerification()
    {
        var plugin = new CatalogPlugin("a", "A", 2, "1.1", 5, 1, "https://x/a.zip", "", 0, "");
        Assert.Equal(PluginUpdateStatus.NotInstalled, PluginUpdateChecker.StatusOf(plugin, null));
        Assert.Equal(PluginUpdateStatus.UpdateAvailable, PluginUpdateChecker.StatusOf(plugin, 1));
        Assert.Equal(PluginUpdateStatus.UpToDate, PluginUpdateChecker.StatusOf(plugin, 2));

        byte[] bytes = Encoding.UTF8.GetBytes("hello");
        string sha = Convert.ToHexString(SHA256.HashData(bytes));
        Assert.True(PluginUpdateChecker.VerifySha256(bytes, sha));
        Assert.True(PluginUpdateChecker.VerifySha256(bytes, sha.ToLowerInvariant()));
        Assert.False(PluginUpdateChecker.VerifySha256(bytes, new string('0', 64)));
        Assert.True(PluginUpdateChecker.VerifySha256(bytes, ""));
    }

    [Fact]
    public void MarketIndexParsesMetaAndPlugins()
    {
        const string raw = """
        {
          "$meta": { "name": "测试市场" },
          "作者/demo": {
            "name": "demo", "author": "作者", "display_name": "演示插件", "desc": "完整描述",
            "short_desc": "短描述", "repo": "r", "download_url": "https://x/d.zip", "sha256": "h",
            "version": "1.2", "stars": "9", "updated_at": "2025", "platforms": ["windows"], "tags": ["源"]
          },
          "作者/plain": { "name": "plain", "author": "作者" }
        }
        """;

        MarketIndex? index = PluginMarketRules.ParseIndex(raw);

        Assert.NotNull(index);
        Assert.Equal("测试市场", index!.Name);
        Assert.Equal(2, index.Plugins.Count);
        MarketPlugin demo = index.Plugins[0];
        Assert.Equal("作者/demo", demo.PluginId);
        Assert.Equal("演示插件", demo.DisplayName);
        Assert.Equal("https://x/d.zip", demo.DownloadUrl);
        Assert.Equal(9, demo.Stars);
        Assert.Equal(new[] { "windows" }, demo.PlatformsOrEmpty);
        Assert.Equal(new[] { "源" }, demo.TagsOrEmpty);
        // 没有 display_name 时回退到 name
        Assert.Equal("plain", index.Plugins[1].DisplayName);

        Assert.Null(PluginMarketRules.ParseIndex("not json"));
        Assert.Null(PluginMarketRules.ParseIndex("[]"));
        Assert.Null(PluginMarketRules.ParseIndex(null));
    }

    [Fact]
    public void MarketInstalledMatchAndHeadSha()
    {
        var item = new MarketPlugin("作者/demo", "demo", "作者", "演示", "", "", "", "", "", "1.0");
        Assert.True(PluginMarketRules.IsInstalled(item, "作者", "demo"));
        Assert.True(PluginMarketRules.IsInstalled(item, "作者", "DEMO"));
        Assert.False(PluginMarketRules.IsInstalled(item, "别人", "demo"));

        Assert.Equal("abc123", PluginMarketRules.HeadShaFrom("""{"sha":"abc123"}"""));
        Assert.Equal("", PluginMarketRules.HeadShaFrom("not json"));
        Assert.Equal("", PluginMarketRules.HeadShaFrom("{}"));

        Assert.Contains(PluginMarketRules.IndexUrls("deadbeef"), url => url.Contains("@deadbeef"));
        Assert.DoesNotContain(PluginMarketRules.IndexUrls(), url => url.Contains("@deadbeef"));
        Assert.True(PluginMarketRules.IndexUrls().Count >= 2);
        Assert.Contains("CatClawMusic.PluginMarket", PluginMarketRules.HeadShaUrl);
    }

    // ── 入口解析 ───────────────────────────────────────────────────────────

    [Fact]
    public void EntrypointDistinguishesProcessAndSocket()
    {
        PluginEndpoint? process = PluginEntrypointRules.Parse("node index.js");
        Assert.NotNull(process);
        Assert.Equal(PluginEndpointKind.Process, process!.Kind);
        Assert.Equal("node index.js", process.Command);

        PluginEndpoint? tcp = PluginEntrypointRules.Parse("tcp://127.0.0.1:9000");
        Assert.Equal(PluginEndpointKind.Socket, tcp!.Kind);
        Assert.Equal("127.0.0.1", tcp.Host);
        Assert.Equal(9000, tcp.Port);

        PluginEndpoint? noHost = PluginEntrypointRules.Parse("socket://:9001");
        Assert.Equal("127.0.0.1", noHost!.Host);
        Assert.Equal(9001, noHost.Port);

        Assert.True(PluginEntrypointRules.IsSocket("tcp://localhost:1"));
        Assert.False(PluginEntrypointRules.IsSocket("node index.js"));
    }

    [Fact]
    public void InvalidEntrypointsReturnNull()
    {
        Assert.Null(PluginEntrypointRules.Parse(null));
        Assert.Null(PluginEntrypointRules.Parse("   "));
        Assert.Null(PluginEntrypointRules.Parse("tcp://host:0"));
        Assert.Null(PluginEntrypointRules.Parse("tcp://host:70000"));
        Assert.Null(PluginEntrypointRules.Parse("tcp://host"));
    }

    // ── 目录扫描规则 ───────────────────────────────────────────────────────

    [Fact]
    public void ScanRulesOrdersUsableFirstAndExplainsProblems()
    {
        string validZ = """
        {"protocolVersion":2,"id":"zzz","name":"Z","version":"1.0","capabilities":["search"]}
        """;
        string validA = """
        {"protocolVersion":2,"id":"aaa","name":"A","version":"1.0"}
        """;
        string tooNew = """
        {"protocolVersion":2,"id":"old","name":"Old","version":"1.0","minHostVersion":"9.0.0"}
        """;
        var sources = new[]
        {
            new PluginManifestSource("b-dir", "not json"),
            new PluginManifestSource("a-dir", validZ),
            new PluginManifestSource("c-dir", validA),
            new PluginManifestSource("d-dir", tooNew),
        };

        IReadOnlyList<PluginDescriptor> descriptors =
            PluginScanRules.Evaluate(sources, hostPlatform: "windows", hostVersion: "1.0.0");

        Assert.Equal(4, descriptors.Count);
        Assert.Null(descriptors[0].Problem);
        Assert.Equal("aaa", descriptors[0].Manifest!.Id);
        Assert.Null(descriptors[1].Problem);
        Assert.Equal("zzz", descriptors[1].Manifest!.Id);
        Assert.Equal("malformed", descriptors[2].Problem!.Code);
        Assert.Equal("host", descriptors[3].Problem!.Code);
        Assert.Equal("old", descriptors[3].Manifest!.Id);
    }

    [Fact]
    public void SanitizeDirectoryNameRemovesDangerousCharacters()
    {
        Assert.Equal("plugin", PluginDirectoryRules.SanitizeId(null));
        Assert.Equal("plugin", PluginDirectoryRules.SanitizeId("   "));
        Assert.Equal("plugin", PluginDirectoryRules.SanitizeId("."));
        Assert.Equal("plugin", PluginDirectoryRules.SanitizeId(".."));
        Assert.Equal("a_b_c_d_e_f_g_h_i_j_k",
            PluginDirectoryRules.SanitizeId("a/b\\c:d*e?f\"g<h>i|j k"));
    }
}
