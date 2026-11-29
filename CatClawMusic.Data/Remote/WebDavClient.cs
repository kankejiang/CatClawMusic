using System.Net;
using System.Net.Http;
using System.Text;
using System.Xml.Linq;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Remote;

namespace CatClawMusic.Data.Remote;

/// <summary>
/// 标准 WebDAV 客户端：PROPFIND 列目录、手动重放重定向、UTF-8 Basic Auth。
/// 这一版先覆盖标准 WebDAV；OpenList/Alist 的 REST 模式留到后续。
/// </summary>
public sealed class WebDavClient : IDisposable
{
    private const string PropFindBody = """
        <?xml version='1.0' encoding='utf-8'?>
        <D:propfind xmlns:D='DAV:'>
          <D:prop>
            <D:resourcetype/>
            <D:getcontentlength/>
            <D:getlastmodified/>
            <D:displayname/>
          </D:prop>
        </D:propfind>
        """;

    private static readonly HashSet<int> Redirects = new() { 301, 302, 307, 308 };
    private static readonly HashSet<int> DepthRejected = new() { 400, 403, 405, 501 };

    private readonly ConnectionProfile _profile;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string? _authHeader;
    private string _davPrefix = "";

    public WebDavClient(ConnectionProfile profile, HttpClient? http = null)
    {
        _profile = profile;
        _ownsHttp = http is null;
        _http = http ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        _authHeader = profile.UserName.Length == 0
            ? null
            : "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{profile.UserName}:{profile.Password}"));
    }

    public string DavPrefix => _davPrefix;

    /// <summary>依次尝试用户 BasePath、根、/dav、/webdav，命中后记住前缀。</summary>
    public async Task<RemoteTestResult> TestAsync(CancellationToken ct = default)
    {
        var candidates = new[]
        {
            _profile.BasePath.Trim().TrimEnd('/'),
            "",
            "/dav",
            "/webdav",
        }.Distinct(StringComparer.OrdinalIgnoreCase);

        string lastError = "PROPFIND 不通";
        foreach (string candidate in candidates)
        {
            _davPrefix = candidate;
            try
            {
                int status = await PropFindStatusAsync(BuildUrl(candidate.Length == 0 ? "/" : candidate, true), "0", ct)
                    .ConfigureAwait(false);
                if (status is >= 200 and < 300)
                    return new RemoteTestResult(true, $"webdav {candidate}");
                lastError = $"HTTP {status}";
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException)
            {
                lastError = ex.Message;
            }
        }
        _davPrefix = "";
        return new RemoteTestResult(false, lastError);
    }

    /// <summary>先 Depth: infinity；服务器拒绝递归时改为逐层广度优先。</summary>
    public async Task<IReadOnlyList<RemoteFile>> ListAllAsync(string path, CancellationToken ct = default)
    {
        string start = string.IsNullOrWhiteSpace(path) ? "/" : path;
        try
        {
            return await PropFindEntriesAsync(BuildUrl(start, true), "infinity", ct).ConfigureAwait(false);
        }
        catch (RemoteHttpException ex) when (DepthRejected.Contains(ex.StatusCode))
        {
            return await ListRecursiveAsync(start, ct).ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<RemoteFile>> ListAsync(string path, CancellationToken ct = default) =>
        await PropFindEntriesAsync(BuildUrl(path, true), "1", ct).ConfigureAwait(false);

    public string BuildStreamUrl(string path)
    {
        string url = BuildUrl(path, false);
        if (_profile.UserName.Length == 0) return url;
        int schemeEnd = url.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0) return url;
        string user = Uri.EscapeDataString(_profile.UserName);
        string pass = Uri.EscapeDataString(_profile.Password);
        return url[..(schemeEnd + 3)] + user + ":" + pass + "@" + url[(schemeEnd + 3)..];
    }

    private string BuildUrl(string path, bool isDirectory)
    {
        string clean = path.Trim();
        string withPrefix;
        if (clean.Length == 0 || clean == "/") withPrefix = _davPrefix;
        else if (_davPrefix.Length == 0) withPrefix = clean;
        else if (clean == _davPrefix || clean.StartsWith(_davPrefix + "/", StringComparison.OrdinalIgnoreCase))
            withPrefix = clean;
        else withPrefix = _davPrefix + "/" + clean.TrimStart('/');
        string suffix = isDirectory && !withPrefix.EndsWith('/') ? "/" : "";
        return _profile.Origin + withPrefix + suffix;
    }

    private async Task<IReadOnlyList<RemoteFile>> ListRecursiveAsync(string root, CancellationToken ct)
    {
        var files = new List<RemoteFile>();
        var queue = new Queue<string>();
        queue.Enqueue(root.Length == 0 ? "/" : root);
        int dirs = 0;
        while (queue.Count > 0 && dirs < 800 && files.Count < 30_000)
        {
            string dir = queue.Dequeue();
            dirs++;
            foreach (var entry in await ListAsync(dir, ct).ConfigureAwait(false))
            {
                if (entry.IsDirectory)
                {
                    if (dirs + queue.Count < 800) queue.Enqueue(entry.Path);
                }
                else files.Add(entry);
            }
        }
        return files;
    }

    private async Task<int> PropFindStatusAsync(string url, string depth, CancellationToken ct)
    {
        string? next = url;
        for (int redirect = 0; redirect <= 5 && next is not null; redirect++)
        {
            using var request = BuildPropFind(next, depth);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            if (Redirects.Contains((int)response.StatusCode))
            {
                Uri? location = response.Headers.Location;
                if (location is null) throw new IOException($"HTTP {response.StatusCode} 缺少 Location");
                next = new Uri(new Uri(next), location).ToString();
                continue;
            }
            return (int)response.StatusCode;
        }
        throw new IOException("WebDAV 重定向过多");
    }

    private async Task<IReadOnlyList<RemoteFile>> PropFindEntriesAsync(string url, string depth, CancellationToken ct)
    {
        string? next = url;
        for (int redirect = 0; redirect <= 5 && next is not null; redirect++)
        {
            using var request = BuildPropFind(next, depth);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct)
                .ConfigureAwait(false);
            if (Redirects.Contains((int)response.StatusCode))
            {
                Uri? location = response.Headers.Location;
                if (location is null) throw new IOException($"HTTP {response.StatusCode} 缺少 Location");
                next = new Uri(new Uri(next), location).ToString();
                continue;
            }
            if ((int)response.StatusCode is not (>= 200 and < 300))
                throw new RemoteHttpException((int)response.StatusCode, url);
            string xml = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseMultiStatus(xml);
        }
        throw new IOException("WebDAV 重定向过多");
    }

    private HttpRequestMessage BuildPropFind(string url, string depth)
    {
        var request = new HttpRequestMessage(new HttpMethod("PROPFIND"), url)
        {
            Content = new StringContent(PropFindBody, Encoding.UTF8, "application/xml"),
        };
        request.Headers.TryAddWithoutValidation("Depth", depth);
        request.Headers.TryAddWithoutValidation("Accept", "text/xml");
        if (_authHeader is not null)
            request.Headers.TryAddWithoutValidation("Authorization", _authHeader);
        return request;
    }

    /// <summary>元素按 local name 匹配，兼容 D:、d: 与无前缀三种写法。</summary>
    internal static IReadOnlyList<RemoteFile> ParseMultiStatus(string xml)
    {
        if (xml.Contains("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) ||
            xml.Contains("<!ENTITY", StringComparison.OrdinalIgnoreCase))
            return Array.Empty<RemoteFile>();

        XDocument document;
        try
        {
            document = XDocument.Parse(xml, LoadOptions.None);
        }
        catch (Exception)
        {
            return Array.Empty<RemoteFile>();
        }

        var files = new List<RemoteFile>();
        foreach (var response in document.Descendants().Where(e => e.Name.LocalName == "response"))
        {
            var prop = response.Descendants().FirstOrDefault(e => e.Name.LocalName == "prop");
            var href = response.Descendants().FirstOrDefault(e => e.Name.LocalName == "href")?.Value.Trim();
            if (prop is null || string.IsNullOrEmpty(href)) continue;

            var resourceType = prop.Descendants().FirstOrDefault(e => e.Name.LocalName == "resourcetype");
            bool isDirectory = resourceType?.Descendants().Any(e => e.Name.LocalName == "collection") == true;
            string? displayName = prop.Descendants().FirstOrDefault(e => e.Name.LocalName == "displayname")?.Value.Trim();
            long size = long.TryParse(
                prop.Descendants().FirstOrDefault(e => e.Name.LocalName == "getcontentlength")?.Value.Trim(),
                out long parsed) ? parsed : 0;
            string path = NormalizeHrefToPath(href);
            string name = string.IsNullOrWhiteSpace(displayName)
                ? Uri.UnescapeDataString(RemoteSourceRules.LastSegment(path))
                : displayName;
            files.Add(new RemoteFile(name, path, isDirectory, size));
        }
        return files;
    }

    internal static string NormalizeHrefToPath(string href)
    {
        if (href.Length == 0) return "/";
        if (href.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            href.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return new Uri(href).AbsolutePath;
        return href;
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }

    private sealed class RemoteHttpException(int statusCode, string url)
        : IOException($"HTTP {statusCode} for {url}")
    {
        public int StatusCode { get; } = statusCode;
    }
}
