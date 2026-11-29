using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CatClawMusic.Core.Net;

/// <summary>
/// 网页 → 给模型读的可理解文本，逐条对齐 Android <c>core/net/HtmlText.kt</c>（其对齐 C# <c>AgentTools.WebFetch.cs</c>）：
/// 取 <c>&lt;title&gt;</c>、剥掉标签、正文按字符数截断。
///
/// 放在 Core 且写成纯函数，是因为**这段逻辑的坑全在细节里**（脚本内容混进正文、<c>&lt;br&gt;</c> 丢了换行、
/// <c>&amp;nbsp;</c> 变成 <c>#160;</c>），而这些用真网络反而测不出来。
/// </summary>
public static class HtmlText
{
    /// <summary>与 C# 同一上限：模型上下文里一条网页摘要不值更多，6000 字符够它判断要不要继续深入。</summary>
    public const int MaxContentChars = 6_000;

    private static readonly Regex ScriptStyle = new(
        @"(?is)<(script|style|noscript|template)[^>]*>.*?</\1>", RegexOptions.Compiled);

    private static readonly Regex Comments = new(@"(?s)<!--.*?-->", RegexOptions.Compiled);
    private static readonly Regex TitlePattern = new(@"(?is)<title[^>]*>(.*?)</title>", RegexOptions.Compiled);

    private static readonly Regex BlockEnd = new(
        @"(?i)</(p|div|li|tr|h[1-6]|section|article|blockquote|pre)>", RegexOptions.Compiled);

    private static readonly Regex LineBreak = new(@"(?i)<br\s*/?>", RegexOptions.Compiled);
    private static readonly Regex Tags = new(@"(?s)<[^>]*>", RegexOptions.Compiled);
    private static readonly Regex BlankLines = new("\n{3,}", RegexOptions.Compiled);
    private static readonly Regex ManySpaces = new(@"[ \t]{2,}", RegexOptions.Compiled);

    /// <summary>
    /// 实体解码走**单趟**正则：先解 <c>&amp;amp;</c> 再解 <c>&amp;lt;</c> 的多趟写法会把 <c>&amp;amp;lt;</c>
    /// 误解成 <c>&lt;</c>（它本来表示的是字面量 <c>&amp;lt;</c>）。
    /// 只收录高频项 —— 全量 HTML 实体表要拖两千条映射进来，而模型看得懂没解开的 <c>&amp;dagger;</c>。
    /// </summary>
    private static readonly Regex Entity = new(
        @"&(nbsp|#160|amp|lt|gt|quot|#39|apos|mdash|ndash|hellip|#x?[0-9a-fA-F]+);",
        RegexOptions.Compiled);

    private static readonly IReadOnlyDictionary<string, string> NamedEntities =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["nbsp"] = " ",
            ["#160"] = " ",
            ["amp"] = "&",
            ["lt"] = "<",
            ["gt"] = ">",
            ["quot"] = "\"",
            ["#39"] = "'",
            ["apos"] = "'",
            ["mdash"] = "—",
            ["ndash"] = "–",
            ["hellip"] = "…",
        };

    /// <summary>单趟实体解码。也供音乐源解析、搜索结果清洗复用。</summary>
    public static string DecodeEntities(string? input)
    {
        if (string.IsNullOrEmpty(input)) return input ?? "";
        return Entity.Replace(input, match =>
        {
            string body = match.Groups[1].Value;
            if (NamedEntities.TryGetValue(body, out string? named)) return named;
            return NumericEntity(body) ?? match.Value;
        });
    }

    /// <summary>
    /// 数字实体：<c>&amp;#65;</c>（十进制）与 <c>&amp;#x41;</c>（十六进制）。
    /// 捕获组里已经不含 <c>&amp;</c> 与 <c>;</c>，所以要剥的是 <c>#</c> / <c>#x</c>。
    /// 非法码点（0、&gt;0x10FFFF）返回 null → 原样保留，与 Android 一致。
    /// </summary>
    private static string? NumericEntity(string body)
    {
        bool hex = body.Length >= 2 && (body[1] == 'x' || body[1] == 'X');
        string digits = body[1..];
        if (hex) digits = digits[1..];
        if (digits.Length == 0) return null;

        if (!int.TryParse(
                digits,
                hex ? NumberStyles.HexNumber : NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int code))
        {
            return null;
        }

        if (code is < 1 or > 0x10FFFF) return null;
        // BMP（含代理区）直接转单 char，与 Java Character.toChars 行为对齐；增补平面走 ConvertFromUtf32。
        if (code <= 0xFFFF) return ((char)code).ToString();
        try
        {
            return char.ConvertFromUtf32(code);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>取网页标题（剥标签 + 解实体 + 压空白）。取不到返回空串。</summary>
    public static string Title(string? html)
    {
        if (string.IsNullOrEmpty(html)) return "";
        Match match = TitlePattern.Match(html);
        if (!match.Success) return "";
        string raw = DecodeEntities(Tags.Replace(match.Groups[1].Value, " ")).Trim();
        return ManySpaces.Replace(raw, " ");
    }

    /// <summary>
    /// 正文提取：注释/脚本/样式先删，<c>&lt;br&gt;</c> 与块级结束标签转换行，其余标签换空格，
    /// 再解实体（顺序很重要：先剥标签才会让 <c>&amp;lt;b&amp;gt;</c> 作为文本保留），逐行 trim、压空行、截断。
    /// </summary>
    public static string Text(string? html, int maxChars = MaxContentChars)
    {
        if (string.IsNullOrEmpty(html)) return "";

        string s = Comments.Replace(html, " ");
        s = ScriptStyle.Replace(s, " ");
        s = LineBreak.Replace(s, "\n");
        s = BlockEnd.Replace(s, "\n");
        s = Tags.Replace(s, " ");
        s = DecodeEntities(s);

        string[] lines = s.Split('\n');
        for (int i = 0; i < lines.Length; i++) lines[i] = lines[i].Trim();
        s = string.Join("\n", lines);
        s = BlankLines.Replace(s, "\n\n");
        s = s.Trim();
        return s.Length <= maxChars ? s : s[..maxChars];
    }

    /// <summary>HTML → 单行摘要文本（去标签、解实体、压空白）；搜索结果 snippet 用。</summary>
    public static string ToSingleLine(string? html) =>
        ManySpaces.Replace(
                Regex.Replace(DecodeEntities(Tags.Replace(html ?? "", " ")), @"\s+", " "),
                " ")
            .Trim();
}
