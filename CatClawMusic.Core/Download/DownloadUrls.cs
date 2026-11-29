using System.Text;

namespace CatClawMusic.Core.Download;

/// <summary>
/// 下载 URL 的凭据拆分 —— 对齐 Android <c>core/net/UrlCredentials</c>。
///
/// WebDAV/远程曲的直链里常带 <c>http://user:pass@host/x</c>：userinfo 不能原样交给
/// HttpClient（会被当成主机名的一部分，直接解析失败或 401），必须先剥出来转成
/// <c>Authorization: Basic</c> 头。Windows 侧旧实现（<c>RemoteTrackCache.CreateRequest</c>）
/// 是同一套逻辑，这里抽到 Core 便于下载器与单测共用。
/// </summary>
public static class DownloadUrls
{
    /// <summary>
    /// 拆出干净 URL 与认证头。没有内嵌凭据时认证头为 null。
    /// 非绝对 URL（或解析失败）原样返回，不做任何猜测。
    /// </summary>
    public static (string Url, string? Authorization) SplitCredentials(string rawUrl)
    {
        string url = rawUrl.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.UserInfo.Length == 0)
            return (url, null);

        string userInfo = Uri.UnescapeDataString(uri.UserInfo);
        string header = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(userInfo));
        var builder = new UriBuilder(uri)
        {
            UserName = "",
            Password = "",
        };
        return (builder.Uri.ToString(), header);
    }
}
