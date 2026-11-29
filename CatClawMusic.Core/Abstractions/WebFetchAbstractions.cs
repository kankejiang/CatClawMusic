namespace CatClawMusic.Core.Abstractions;

/// <summary>
/// 抓取一页网页的结果。<see cref="Error"/> 非空表示没抓到可用正文（网络/状态码/类型/解析失败），
/// <see cref="Text"/> 为空；成功时 <see cref="Text"/> 已截断到上限并置 <see cref="Truncated"/>。
/// </summary>
public sealed record WebPageContent(
    string Url = "",
    string Title = "",
    string Text = "",
    string ContentType = "",
    bool Truncated = false,
    string? Error = null)
{
    public bool IsSuccess => string.IsNullOrEmpty(Error);

    public static WebPageContent Ok(
        string url,
        string title,
        string text,
        string contentType,
        bool truncated) => new(url, title, text, contentType, truncated);

    public static WebPageContent Fail(string url, string error, string contentType = "") =>
        new(url, "", "", contentType, false, error);
}

/// <summary>
/// 抓网页正文入口。契约：网络失败/非 2xx/类型不符/解析失败一律以 <see cref="WebPageContent.Error"/>
/// 返回，**不抛异常**；只有调用方自己的 <c>ct</c> 被取消才抛 <see cref="OperationCanceledException"/>。
/// </summary>
public interface IWebPageFetcher
{
    Task<WebPageContent> FetchAsync(string url, CancellationToken ct = default);
}
