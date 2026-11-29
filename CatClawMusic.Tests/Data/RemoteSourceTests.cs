using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using CatClawMusic.Core.Models;
using CatClawMusic.Data.Remote;
using CatClawMusic.Data.Repositories;
using Xunit;

namespace CatClawMusic.Tests.Data;

public sealed class RemoteSourceTests
{
    [Fact]
    public async Task ConnectionRepositoryRoundTripsAndDeletes()
    {
        using var test = new TestDatabase();
        var repo = new ConnectionRepository(test.Db);
        var profile = new ConnectionProfile
        {
            Name = "家里 NAS",
            Protocol = ProtocolType.WebDAV,
            Host = "nas.local",
            Port = 80,
            UserName = "music",
            Password = "secret",
            BasePath = "/music",
            IsEnabled = true,
        };

        int id = await repo.SaveAsync(profile);
        Assert.True(id > 0);
        var saved = await repo.GetAsync(id);
        Assert.NotNull(saved);
        Assert.Equal("家里 NAS", saved!.Name);
        Assert.Equal(ProtocolType.WebDAV, saved.Protocol);
        Assert.Equal("secret", saved.Password);
        Assert.Equal("/music", saved.BasePath);

        await repo.SetEnabledAsync(id, false);
        Assert.False((await repo.GetAsync(id))!.IsEnabled);

        var updated = saved with { Name = "改名", Port = 5005, UseHttps = true };
        Assert.Equal(id, await repo.SaveAsync(updated));
        var again = await repo.GetAsync(id);
        Assert.Equal("改名", again!.Name);
        Assert.Equal(5005, again.Port);
        Assert.True(again.UseHttps);

        Assert.True(await repo.DeleteAsync(id));
        Assert.Null(await repo.GetAsync(id));
    }

    [Fact]
    public void ParsesWebDavMultiStatusWithNamespacePrefix()
    {
        const string xml = """
            <?xml version="1.0"?>
            <D:multistatus xmlns:D="DAV:">
              <D:response>
                <D:href>/dav/music/</D:href>
                <D:propstat><D:prop><D:resourcetype><D:collection/></D:resourcetype></D:prop></D:propstat>
              </D:response>
              <D:response>
                <D:href>/dav/music/Dried%20Out.flac</D:href>
                <D:propstat><D:prop>
                  <D:displayname>Dried Out.flac</D:displayname>
                  <D:getcontentlength>123456</D:getcontentlength>
                  <D:resourcetype/>
                </D:prop></D:propstat>
              </D:response>
            </D:multistatus>
            """;
        var files = WebDavClient.ParseMultiStatus(xml);
        Assert.Equal(2, files.Count);
        Assert.True(files[0].IsDirectory);
        Assert.Equal("/dav/music/Dried%20Out.flac", files[1].Path);
        Assert.False(files[1].IsDirectory);
        Assert.Equal(123456, files[1].Size);
        Assert.Equal("Dried Out.flac", files[1].Name);
    }

    [Fact]
    public void RejectsDoctypeAndAbsoluteHrefIsReducedToPath()
    {
        const string xml = """
            <?xml version="1.0"?>
            <!DOCTYPE foo [<!ENTITY xxe SYSTEM "file:///etc/passwd">]>
            <multistatus xmlns="DAV:">
              <response><href>https://host/dav/a.mp3</href><propstat><prop><resourcetype/></prop></propstat></response>
            </multistatus>
            """;
        Assert.Empty(WebDavClient.ParseMultiStatus(xml));

        const string absolute = """
            <multistatus xmlns="DAV:"><response>
              <href>https://host/dav/a.mp3</href>
              <propstat><prop><resourcetype/></prop></propstat>
            </response></multistatus>
            """;
        Assert.Equal("/dav/a.mp3", WebDavClient.NormalizeHrefToPath(
            System.Xml.Linq.XDocument.Parse(absolute).Descendants()
                .First(e => e.Name.LocalName == "href").Value));
    }

    [Fact]
    public void CacheRequestMovesBasicAuthOutOfUri()
    {
        using var request = RemoteTrackCache.CreateRequest(
            "http://demo:secret@127.0.0.1:18099/music/CatClaw%20Test%20-%20Tone.wav");
        Assert.Equal("http://127.0.0.1:18099/music/CatClaw%20Test%20-%20Tone.wav",
            request.RequestUri!.GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped));
        Assert.Equal("Basic ZGVtbzpzZWNyZXQ=", request.Headers.Authorization!.ToString());
    }

    [Fact]
    public async Task ArtworkCacheDownloadsBasicAuthImageToLocalCover()
    {
        using var test = new TestDatabase();
        using var handler = new StubArtworkHandler();
        using var client = new HttpClient(handler);
        using var cache = new RemoteArtworkCache(test.Paths, client);

        string? path = await cache.GetLocalPathAsync(
            "1|WebDAV|127.0.0.1|/music",
            "http://demo:secret@127.0.0.1:18099/music/CatClaw%20Test%20-%20Tone.png");
        Assert.NotNull(path);
        Assert.EndsWith(".png", path, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(path));
        Assert.Equal("Basic ZGVtbzpzZWNyZXQ=", handler.LastRequest!.Headers.Authorization!.ToString());
        Assert.DoesNotContain("demo:secret", handler.LastRequest.RequestUri!.ToString());

        string? again = await cache.GetLocalPathAsync(
            "1|WebDAV|127.0.0.1|/music",
            "http://demo:secret@127.0.0.1:18099/music/CatClaw%20Test%20-%20Tone.png");
        Assert.Equal(path, again);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task LyricsCacheKeepsLrcExtensionAndText()
    {
        using var test = new TestDatabase();
        using var handler = new StubTextHandler();
        using var client = new HttpClient(handler);
        using var cache = new RemoteLyricsCache(test.Paths, client);

        string? path = await cache.GetLocalPathAsync(
            "1|WebDAV|127.0.0.1|/music",
            "http://demo:secret@127.0.0.1:18099/music/CatClaw%20Test%20-%20Tone.lrc",
            "/music/CatClaw%20Test%20-%20Tone.lrc");
        Assert.NotNull(path);
        Assert.EndsWith(".lrc", path, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[00:00.00]", await File.ReadAllTextAsync(path));
        Assert.Equal("Basic ZGVtbzpzZWNyZXQ=", handler.LastRequest!.Headers.Authorization!.ToString());
    }

    [Fact]
    public void SubsonicUrlContainsHashedTokenAndJson()
    {
        var profile = new ConnectionProfile
        {
            Protocol = ProtocolType.Navidrome,
            Host = "nav.local",
            Port = 4535,
            UserName = "u",
            Password = "p",
            ApiVersion = "1.16.1",
            ClientName = "CatClawMusic",
        };
        var client = new SubsonicClient(profile, salt: "abcdef123456");
        string url = client.ApiUrl("ping.view");
        string expected = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes("pabcdef123456")))
            .ToLowerInvariant();

        Assert.Contains("http://nav.local:4535/rest/ping.view?", url);
        Assert.Contains("u=u", url);
        Assert.Contains("s=abcdef123456", url);
        Assert.Contains($"t={expected}", url);
        Assert.Contains("v=1.16.1", url);
        Assert.Contains("c=CatClawMusic", url);
        Assert.Contains("f=json", url);
    }

    private sealed class StubTextHandler : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastRequest = request;
            var content = new StringContent("[00:00.00]Hello\n[00:01.00]World\n", Encoding.UTF8, "text/plain");
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class StubArtworkHandler : HttpMessageHandler
    {
        private static readonly byte[] Png =
        {
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        };

        public int Calls { get; private set; }
        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            LastRequest = request;
            var content = new ByteArrayContent(Png);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = content });
        }
    }
}
