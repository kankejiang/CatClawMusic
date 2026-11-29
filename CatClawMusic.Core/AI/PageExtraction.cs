using System.Text.RegularExpressions;
using CatClawMusic.Core.Net;

namespace CatClawMusic.Core.AI;

/// <summary>网页正文抽取的结果（纯数据，不含 IO）。<see cref="Error"/> 非空表示没抽到可用正文。</summary>
public sealed record ExtractedPage(string Title, string Text, bool Truncated, string? Error)
{
    public bool IsSuccess => string.IsNullOrEmpty(Error);

    public static ExtractedPage Fail(string error) => new("", "", false, error);
}

/// <summary>
/// HTML → 给模型读的正文，对齐 Android <c>BrowserExtraction.EXTRACT_JS</c>
/// （去 script/style/nav/header/footer/aside/iframe/form，压空白、截 8000 字）并补齐桌面端需要的信息：
/// 保留 <c>&lt;title&gt;</c>、读取 <c>&lt;meta name="description"&gt;</c>，且全程纯函数。
///
/// 原则是**宁少勿脏**：抽不到就给空文本 + 原因，绝不把脚本/样式/导航的碎片当正文喂给模型。
/// 实体解码复用 <see cref="HtmlText"/>（单趟解码，`&amp;lt;` 不会被解成 `&lt;` 再吃掉）。
///
/// 与 Android 的差异：Android 在 WebView 里跑 JS 取 <c>innerText</c>（能拿到动态渲染后的 DOM），
/// 这里只做**静态 HTML** 抽取 —— 动态页面由平台层的浏览器通路负责（Windows 暂无对应工具）。
/// </summary>
public static class PageExtraction
{
    /// <summary>正文上限（对齐 Android EXTRACT_JS 的 <c>slice(0, 8000)</c>）。</summary>
    public const int MaxTextChars = 8_000;

    /// <summary>截断标记（追加在截断文本末尾）。</summary>
    public const string TruncatedMarker = "\n…（正文已截断）";

    /// <summary>简介前缀（meta description 放在正文最前面，模型一眼能看到）。</summary>
    public const string DescriptionPrefix = "简介：";

    private static readonly Regex Comments = new(@"(?s)<!--.*?-->", RegexOptions.Compiled);

    /// <summary>
    /// 整块删掉的容器（含未闭合到文件末尾的容错）：
    /// script/style/noscript/template/svg/iframe/form 是「不是正文」；nav/header/footer/aside 是「导航噪音」。
    /// 未闭合时按「删到末尾」处理 —— 页面残缺时宁少勿脏。
    /// </summary>
    private static readonly Regex NoiseBlocks = new(
        @"(?is)<(script|style|noscript|template|svg|iframe|form|nav|header|footer|aside)\b[^>]*>.*?(?:</\1\s*>|$)",
        RegexOptions.Compiled);

    /// <summary>head 整块删掉（title/description 已提前取出），只保留 body 内容。</summary>
    private static readonly Regex HeadBlock = new(@"(?is)<head\b[^>]*>.*?</head\s*>", RegexOptions.Compiled);

    private static readonly Regex LineBreak = new(@"(?i)<br\s*/?>", RegexOptions.Compiled);

    private static readonly Regex BlockEnd = new(
        @"(?i)</(p|div|li|tr|h[1-6]|section|article|blockquote|pre|dd|dt|ul|ol|table|main)\s*>",
        RegexOptions.Compiled);

    private static readonly Regex Tags = new(@"(?s)<[^>]*>", RegexOptions.Compiled);
    private static readonly Regex ManySpaces = new(@"[ \t]{2,}", RegexOptions.Compiled);
    private static readonly Regex BlankLines = new("\n{3,}", RegexOptions.Compiled);

    private static readonly Regex MetaTag = new(@"(?is)<meta\b[^>]*>", RegexOptions.Compiled);

    private static readonly Regex Attribute = new(
        @"(?<name>[A-Za-z_:][-A-Za-z0-9_:.]*)\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)'|(?<value>[^\s""'>]+))",
        RegexOptions.Compiled);

    /// <summary>粗略判断是不是 HTML：没有标签痕迹的纯文本不当 HTML 解析（返回原因，而不是硬抽）。</summary>
    private static readonly Regex HtmlHint = new(
        @"<\s*(!doctype|html|head|body|div|p|span|a|b|i|em|strong|img|code|h[1-6]|meta|title|br|li|ul|table|section|article|main|script|pre|td)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// 抽取正文。
    /// 成功时 <see cref="ExtractedPage.Text"/> 为「简介 + 正文」（简介存在时），按
    /// <see cref="MaxTextChars"/> 截断并置 <see cref="ExtractedPage.Truncated"/>。
    /// 空输入/非 HTML/抽不出正文返回带 <see cref="ExtractedPage.Error"/> 的空结果，不抛异常。
    /// </summary>
    public static ExtractedPage Extract(string? html, int maxChars = MaxTextChars)
    {
        if (string.IsNullOrWhiteSpace(html)) return ExtractedPage.Fail("网页内容为空");
        if (!HtmlHint.IsMatch(html)) return ExtractedPage.Fail("内容不是 HTML");

        try
        {
            string title = HtmlText.Title(html);
            string description = ExtractDescription(html);
            string body = ExtractBody(html);

            var paragraphs = new List<string>(2);
            if (description.Length > 0) paragraphs.Add(DescriptionPrefix + description);
            if (body.Length > 0) paragraphs.Add(body);

            string text = string.Join("\n\n", paragraphs);
            if (text.Length == 0) return ExtractedPage.Fail("未提取到正文");

            int limit = maxChars > 0 ? maxChars : MaxTextChars;
            bool truncated = text.Length > limit;
            if (truncated) text = text[..limit] + TruncatedMarker;

            return new ExtractedPage(title, text, truncated, null);
        }
        catch (Exception ex)
        {
            // 正则/解析理论上不抛，但坏输入不能把整轮 Agent 打挂
            return ExtractedPage.Fail("正文解析失败：" + ex.Message);
        }
    }

    /// <summary>按字符数截断，且不把代理对切成半个（截断位落在高位代理上时少取一个）。</summary>
    private static string SafeCut(string text, int limit)
    {
        int length = limit;
        if (length > 0 && char.IsHighSurrogate(text[length - 1])) length--;
        return text[..length];
    }

    /// <summary>取 <c>&lt;title&gt;</c>（剥标签、解实体、压空白）；取不到返回空串。</summary>
    public static string ExtractTitle(string? html) => HtmlText.Title(html);

    /// <summary>
    /// 取 <c>&lt;meta name="description"&gt;</c>（也接受 <c>property="og:description"</c> 兜底）；
    /// 属性顺序无关、引号单双皆可。取不到返回空串。
    /// </summary>
    public static string ExtractDescription(string? html)
    {
        if (string.IsNullOrEmpty(html)) return "";

        foreach (Match meta in MetaTag.Matches(html))
        {
            string name = "";
            string content = "";
            foreach (Match attribute in Attribute.Matches(meta.Value))
            {
                string key = attribute.Groups["name"].Value;
                string value = attribute.Groups["value"].Value;
                if (key.Equals("name", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("property", StringComparison.OrdinalIgnoreCase))
                {
                    if (name.Length == 0) name = value.Trim();
                }
                else if (key.Equals("content", StringComparison.OrdinalIgnoreCase) && content.Length == 0)
                {
                    content = value;
                }
            }

            bool isDescription =
                name.Equals("description", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("og:description", StringComparison.OrdinalIgnoreCase);
            if (!isDescription || content.Length == 0) continue;

            // ToSingleLine 内部已解一次实体，这里不能再解第二次（会把 &amp;lt; 解成 <）
            string cleaned = HtmlText.ToSingleLine(content);
            if (cleaned.Length > 0) return cleaned;
        }
        return "";
    }

    /// <summary>
    /// 正文提取（不含 title/description）：删注释与噪音块 → br/块级标签转换行 → 其余标签换空格 →
    /// 解实体 → 逐行压空白、去空行、压空行。顺序不能换：先剥标签再解实体，
    /// 否则 <c>&amp;lt;b&amp;gt;</c> 会被当成标签再剥一次。
    /// </summary>
    public static string ExtractBody(string? html)
    {
        if (string.IsNullOrEmpty(html)) return "";

        string s = Comments.Replace(html, " ");
        s = NoiseBlocks.Replace(s, " ");
        s = HeadBlock.Replace(s, " ");
        s = LineBreak.Replace(s, "\n");
        s = BlockEnd.Replace(s, "\n");
        s = Tags.Replace(s, " ");
        s = HtmlText.DecodeEntities(s);

        string[] lines = s.Split('\n');
        var kept = new List<string>(lines.Length);
        bool lastWasBlank = false;
        foreach (string raw in lines)
        {
            string line = ManySpaces.Replace(raw, " ").Trim();
            if (line.Length == 0)
            {
                if (kept.Count == 0 || lastWasBlank) continue;
                kept.Add("");
                lastWasBlank = true;
                continue;
            }
            kept.Add(line);
            lastWasBlank = false;
        }

        string joined = string.Join("\n", kept);
        return BlankLines.Replace(joined, "\n\n").Trim();
    }
}
