using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace CatClawMusic.Core.Lyrics;

/// <summary>
/// TTML 歌词解析，行为对齐 Android <c>TtmlParser.kt</c>：
/// 四种时间写法（帧率固定 30fps），毫秒截断不四舍五入；
/// 中文 TTML 的 span begin/end 常是相对行首偏移，必须识别并转绝对；
/// 角色/对齐推断与对唱合并复用 <see cref="LyricMerging"/>。
/// </summary>
public static class TtmlParser
{
    private const long FrameRate = 30;

    private static readonly Regex ColonMs = new(@"^(?:(\d+):)?(\d+):(\d+)(?:\.(\d+))?$", RegexOptions.Compiled);
    private static readonly Regex ColonFrames = new(@"^(?:(\d+):)?(\d+):(\d+):(\d+)$", RegexOptions.Compiled);
    private static readonly Regex Seconds = new(@"^(\d+(?:\.\d+)?)s$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex IsoDuration = new(@"^PT(?:(\d+(?:\.\d+)?)H)?(?:(\d+(?:\.\d+)?)M)?(?:(\d+(?:\.\d+)?)S)?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static bool LooksLike(string? content) =>
        content is not null &&
        (content.Contains("<tt", StringComparison.Ordinal) ||
         content.Contains("xmlns=\"http://www.w3.org/ns/ttml", StringComparison.Ordinal));

    public static Lyrics? Parse(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return null;
        var document = XmlSupport.Parse(xml);
        if (document is null) return null;

        var body = document.Descendants().FirstOrDefault(e => e.Name.LocalName == "body");
        if (body is null) return null;

        var agentNames = CollectAgents(document);
        var lines = new List<LyricLine>();

        foreach (var paragraph in body.Descendants().Where(e => e.Name.LocalName == "p"))
        {
            long? startMs = ParseTimestamp(Attribute(paragraph, "begin"));
            if (startMs is null) continue;
            long? endMs = ParseTimestamp(Attribute(paragraph, "end"));
            var (text, words) = ParseParagraph(paragraph, startMs.Value, endMs);

            var role = ResolveRole(paragraph, agentNames);
            lines.Add(new LyricLine
            {
                StartMs = startMs.Value,
                Text = text,
                WordTimestamps = words,
                Alignment = role.Alignment,
                IsBackingVocal = role.IsBackingVocal,
                Role = role.Role,
                SingerName = role.SingerName,
            });
        }

        if (lines.Count == 0) return null;
        var lyrics = new Lyrics { Lines = lines };
        LyricMerging.Finalize(lyrics);
        return lyrics;
    }

    private sealed record RoleInfo(int Alignment, bool IsBackingVocal, string? Role, string? SingerName);

    /// <summary>ttm:agent → itunes:role/role → tts:textAlign → 父 div 同名属性 → 居中。</summary>
    private static RoleInfo ResolveRole(XElement paragraph, IReadOnlyDictionary<string, string> agentNames)
    {
        string? agent = Attribute(paragraph, "agent", "ttm:agent");
        if (agent is not null)
        {
            string name = agentNames.TryGetValue(agent.ToLowerInvariant(), out string? mapped) ? mapped : agent;
            var inferred = LyricMerging.InferRoleAlignment(agent);
            return new RoleInfo(inferred.Alignment, inferred.IsBackingVocal, agent, name);
        }

        string? role = Attribute(paragraph, "role", "itunes:role");
        if (role is not null)
        {
            var inferred = LyricMerging.InferRoleAlignment(role);
            return new RoleInfo(inferred.Alignment, inferred.IsBackingVocal, null, role);
        }

        string? align = Attribute(paragraph, "textAlign", "tts:textAlign");
        if (align is not null) return new RoleInfo(TextAlignOf(align), false, null, null);

        var parent = paragraph.Parent;
        if (parent is not null)
        {
            agent = Attribute(parent, "agent", "ttm:agent");
            if (agent is not null)
            {
                var inferred = LyricMerging.InferRoleAlignment(agent);
                return new RoleInfo(inferred.Alignment, inferred.IsBackingVocal, null,
                    agentNames.TryGetValue(agent.ToLowerInvariant(), out string? parentName) ? parentName : null);
            }

            role = Attribute(parent, "role", "itunes:role");
            if (role is not null)
            {
                var inferred = LyricMerging.InferRoleAlignment(role);
                return new RoleInfo(inferred.Alignment, inferred.IsBackingVocal, null, role);
            }

            align = Attribute(parent, "textAlign", "tts:textAlign");
            if (align is not null) return new RoleInfo(TextAlignOf(align), false, null, null);
        }

        return new RoleInfo((int)LineAlignment.Center, false, null, null);
    }

    private static int TextAlignOf(string value) => value.Trim().ToLowerInvariant() switch
    {
        "left" or "start" => (int)LineAlignment.Left,
        "right" or "end" => (int)LineAlignment.Right,
        _ => (int)LineAlignment.Center,
    };

    private static Dictionary<string, string> CollectAgents(XDocument document)
    {
        var result = new Dictionary<string, string>();
        foreach (var agent in document.Descendants().Where(e => e.Name.LocalName == "agent"))
        {
            string? id = Attribute(agent, "id", "xml:id");
            if (id is null) continue;
            var names = agent.Descendants()
                .Where(e => e.Name.LocalName == "name")
                .Select(e => e.Value.Trim())
                .Where(name => name.Length > 0)
                .Distinct()
                .ToList();
            result[id.ToLowerInvariant()] = names.Count > 0 ? string.Join(" / ", names) : id;
        }
        return result;
    }

    /// <summary>段落文本 + 逐字：直接子节点按顺序拼，br 转换行，span 出字词时间戳。</summary>
    private static (string Text, IReadOnlyList<WordTimestamp>? Words) ParseParagraph(
        XElement paragraph, long lineStartMs, long? lineEndMs)
    {
        var text = new System.Text.StringBuilder();
        var words = new List<WordTimestamp>();
        bool hasSpan = false;
        long lineEnd = lineEndMs ?? lineStartMs + 5_000;

        foreach (var node in paragraph.Nodes())
        {
            if (node is XText textNode)
            {
                text.Append(textNode.Value);
                continue;
            }
            if (node is not XElement element) continue;

            switch (element.Name.LocalName)
            {
                case "br":
                    text.Append('\n');
                    break;
                case "span":
                    hasSpan = true;
                    long spanBegin = ParseTimestamp(Attribute(element, "begin")) ?? lineStartMs;
                    long spanEnd = ParseTimestamp(Attribute(element, "end")) ?? lineEnd;
                    long absStart;
                    long absEnd;
                    if (spanBegin < lineStartMs && spanEnd <= lineEnd)
                    {
                        absStart = spanBegin + lineStartMs;
                        absEnd = spanEnd + lineStartMs;
                    }
                    else
                    {
                        absStart = spanBegin;
                        absEnd = spanEnd;
                    }

                    string word = ElementText(element);
                    if (word.Length > 0)
                    {
                        text.Append(word);
                        words.Add(new WordTimestamp(word, absStart, Math.Max(0, absEnd - absStart)));
                    }
                    break;
                default:
                    text.Append(element.Value);
                    break;
            }
        }

        return (text.ToString(), hasSpan && words.Count > 0 ? words : null);
    }

    private static string ElementText(XElement element)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var node in element.Nodes())
        {
            if (node is XText text)
            {
                builder.Append(text.Value);
            }
            else if (node is XElement child)
            {
                if (child.Name.LocalName == "br") builder.Append('\n');
                else builder.Append(child.Value);
            }
        }
        return builder.ToString();
    }

    public static long? ParseTimestamp(string? value)
    {
        string? trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;

        var colon = ColonMs.Match(trimmed);
        if (colon.Success)
        {
            long hours = ParseLong(colon.Groups[1].Value);
            long minutes = ParseLong(colon.Groups[2].Value);
            long seconds = ParseLong(colon.Groups[3].Value);
            return hours * 3_600_000 + minutes * 60_000 + seconds * 1_000 + PadMillis(colon.Groups[4].Value);
        }

        var frames = ColonFrames.Match(trimmed);
        if (frames.Success)
        {
            long hours = ParseLong(frames.Groups[1].Value);
            long minutes = ParseLong(frames.Groups[2].Value);
            long seconds = ParseLong(frames.Groups[3].Value);
            long frame = ParseLong(frames.Groups[4].Value);
            return hours * 3_600_000 + minutes * 60_000 + seconds * 1_000 + frame * 1_000 / FrameRate;
        }

        var secondsMatch = Seconds.Match(trimmed);
        if (secondsMatch.Success)
        {
            if (double.TryParse(secondsMatch.Groups[1].Value, out double secondsValue))
                return (long)(secondsValue * 1000);
        }

        if (double.TryParse(trimmed, out double plainSeconds)) return (long)(plainSeconds * 1000);

        var iso = IsoDuration.Match(trimmed);
        if (iso.Success)
        {
            double h = ParseDouble(iso.Groups[1].Value);
            double m = ParseDouble(iso.Groups[2].Value);
            double s = ParseDouble(iso.Groups[3].Value);
            return (long)((h * 3600 + m * 60 + s) * 1000);
        }

        return null;
    }

    private static long PadMillis(string field)
    {
        if (field.Length == 0) return 0;
        string padded = field.Length >= 3 ? field[..3] : field.PadRight(3, '0');
        return long.TryParse(padded, out long value) ? value : 0;
    }

    private static long ParseLong(string value) => long.TryParse(value, out long result) ? result : 0;

    private static double ParseDouble(string value) => double.TryParse(value, out double result) ? result : 0;

    /// <summary>按 local name 匹配属性，兼容带命名空间前缀的 ttm:agent / itunes:role / tts:textAlign。</summary>
    private static string? Attribute(XElement element, params string[] names)
    {
        foreach (string name in names)
        {
            string local = name.Contains(':') ? name[(name.IndexOf(':') + 1)..] : name;
            var attribute = element.Attributes().FirstOrDefault(a => a.Name.LocalName == local);
            if (attribute is null) continue;
            string value = attribute.Value.Trim();
            if (value.Length > 0) return value;
        }
        return null;
    }
}
