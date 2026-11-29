using System.Globalization;
using System.Text.Json;

namespace CatClawMusic.Core.AI;

/// <summary>一条长期记忆，字段与 <c>ai_memory.json</c>（Android/MAUI 共用）一一对应。</summary>
public sealed record ChatMemoryItem(
    string Id,
    string Category = ChatMemoryRules.CategoryPreference,
    string Content = "",
    int Importance = ChatMemoryRules.DefaultImportance,
    long CreatedAt = 0,
    long? UpdatedAt = null);

/// <summary>
/// AI 长期记忆规则：提炼时机、合并、渲染、解析，逐条对齐 Android <c>core/ai/ChatMemoryRules.kt</c>
/// （其自身移植自 C# <c>ChatMemoryService</c>）。
///
/// 抽出来的理由：判据必须能在没有模型、没有磁盘的情况下单测 ——
/// 「什么会被记住、以什么顺序进 prompt」是纯算术，不该依赖一次真实模型调用。
///
/// 类别标签（偏好、用户画像…）**留在代码里**而不是界面资源：
/// 它们是喂给模型的 prompt 的一部分，与提炼指令是同一套中文，翻译会让提示词与指令语言不一致。
/// </summary>
public static class ChatMemoryRules
{
    /// <summary>记忆总条数上限，超出时按重要性从低往高丢。</summary>
    public const int MaxItems = 50;

    /// <summary>攒够 <see cref="ChunkSize"/> * 2 条对话就触发一次提炼。</summary>
    public const int ChunkSize = 10;

    /// <summary>少于这么多条对话不值得问一次模型。</summary>
    public const int MinMessagesToAnalyze = 4;

    /// <summary>一次 prompt 里最多带多少条已有记忆。</summary>
    public const int PromptItems = 20;

    public const int DefaultImportance = 5;
    public const int MinImportance = 1;
    public const int MaxImportance = 10;

    /// <summary>送进提炼窗口的对话条数上限。</summary>
    public const int ConversationWindow = ChunkSize * 2;

    public const string CategoryUserProfile = "user_profile";
    public const string CategoryPreference = "preference";
    public const string CategoryPersonal = "personal";
    public const string CategoryHabit = "habit";

    /// <summary>该到「问一次模型、看有没有值得记的东西」的时机了吗。</summary>
    public static bool ShouldAnalyze(int bufferedMessages) => bufferedMessages >= ChunkSize * 2;

    /// <summary>提炼至少要凑够几句话，否则模型只会回一堆空数组。</summary>
    public static bool WorthAnalyzing(int bufferedMessages) => bufferedMessages >= MinMessagesToAnalyze;

    public static int ClampImportance(int value) => Math.Min(MaxImportance, Math.Max(MinImportance, value));

    /// <summary>
    /// 合并提炼结果：同 id 视为「更新已有记忆」，新 id 追加，空内容一律不收；
    /// 结果按重要性降序 + 创建时间降序裁到 <see cref="MaxItems"/> 条。
    /// </summary>
    public static IReadOnlyList<ChatMemoryItem> Merge(
        IReadOnlyList<ChatMemoryItem> existing,
        IReadOnlyList<ChatMemoryItem> extracted,
        long now)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(extracted);

        // 用显式 order 列表保住插入顺序（对应 Kotlin LinkedHashMap），并列分数时的顺序才是确定的。
        var order = new List<string>(existing.Count + extracted.Count);
        var byId = new Dictionary<string, ChatMemoryItem>(StringComparer.Ordinal);

        foreach (ChatMemoryItem item in existing)
        {
            if (!byId.ContainsKey(item.Id)) order.Add(item.Id);
            byId[item.Id] = item;
        }

        foreach (ChatMemoryItem incoming in extracted)
        {
            string content = (incoming.Content ?? "").Trim();
            if (content.Length == 0) continue;

            if (byId.TryGetValue(incoming.Id, out ChatMemoryItem? current))
            {
                byId[incoming.Id] = current with
                {
                    Content = content,
                    Category = string.IsNullOrWhiteSpace(incoming.Category) ? current.Category : incoming.Category,
                    Importance = ClampImportance(incoming.Importance),
                    UpdatedAt = now,
                };
            }
            else
            {
                if (!byId.ContainsKey(incoming.Id)) order.Add(incoming.Id);
                byId[incoming.Id] = incoming with
                {
                    Content = content,
                    Importance = ClampImportance(incoming.Importance),
                    CreatedAt = now,
                };
            }
        }

        return order
            .Select(id => byId[id])
            .OrderByDescending(item => item.Importance)
            .ThenByDescending(item => item.CreatedAt)
            .Take(MaxItems)
            .ToList();
    }

    /// <summary>
    /// 喂给模型的「已有记忆」清单。空表时给明确的「（暂无记忆）」而不是空串 ——
    /// 空 prompt 段会让模型以为格式坏了，从而自由发挥。
    /// </summary>
    public static string RenderMemoryForPrompt(IReadOnlyList<ChatMemoryItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0) return "（暂无记忆）";

        var builder = new System.Text.StringBuilder();
        foreach (ChatMemoryItem item in items
                     .OrderByDescending(item => item.Importance)
                     .Take(PromptItems))
        {
            builder.Append("- [").Append(CategoryLabel(item.Category)).Append("] ")
                   .Append(item.Content).Append(" (重要性:").Append(item.Importance).Append(")\n");
        }
        return builder.ToString();
    }

    /// <summary>注入给 Agent 记忆段的那段文本（与 <see cref="RenderMemoryForPrompt"/> 同一份措辞）。</summary>
    public static string RenderAgentMemory(IReadOnlyList<ChatMemoryItem> items) => RenderMemoryForPrompt(items);

    /// <summary>对话转提炼输入；assistant 显示成 Yuki，其余都算用户说的。</summary>
    public static string RenderConversation(IReadOnlyList<(string Role, string Content)> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);

        var builder = new System.Text.StringBuilder();
        int start = Math.Max(0, messages.Count - ConversationWindow);
        for (int i = start; i < messages.Count; i++)
        {
            (string role, string content) = messages[i];
            string who = string.Equals(role, "assistant", StringComparison.Ordinal) ? "Yuki" : "用户";
            builder.Append(who).Append(": ").Append(content).Append('\n');
        }
        return builder.ToString();
    }

    /// <summary>给 UI 看的类别名（与提炼 prompt 里的类别是同一套）。</summary>
    public static string CategoryLabel(string? category) => category switch
    {
        CategoryUserProfile => "用户画像",
        CategoryPreference => "偏好",
        CategoryPersonal => "个人情况",
        CategoryHabit => "习惯",
        _ => "其他",
    };

    /// <summary>空内容、纯空白都不配占一个名额。</summary>
    public static bool IsRecordable(string? content) => !string.IsNullOrWhiteSpace(content);

    /// <summary>
    /// 造一个 8 位十六进制 id（与 C# <c>Guid.NewGuid().ToString("N")[..8]</c> 同形），撞了就再抽一次。
    /// </summary>
    public static string NewId(IReadOnlySet<string> existing, Func<int> nextRandom)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(nextRandom);

        string candidate = FormatId(nextRandom());
        while (existing.Contains(candidate)) candidate = FormatId(nextRandom());
        return candidate;
    }

    /// <summary>
    /// 解析模型返回的提炼结果 —— 「外来输入」的边界，按最脏的情况写：
    /// 取第一个 <c>[</c> 到最后一个 <c>]</c>，逐条宽松取值，**任何一条解析失败就丢掉那一条**。
    /// </summary>
    /// <param name="nextRandom">造 id 的随机源（测试里给确定值）。</param>
    public static IReadOnlyList<ChatMemoryItem> ParseExtracted(
        string? text,
        long now,
        Func<int> nextRandom)
    {
        ArgumentNullException.ThrowIfNull(nextRandom);
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<ChatMemoryItem>();

        int start = text.IndexOf('[');
        int end = text.LastIndexOf(']');
        if (start < 0 || end <= start) return Array.Empty<ChatMemoryItem>();

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text[start..(end + 1)], AiJson.DocumentOptions);
        }
        catch (JsonException)
        {
            return Array.Empty<ChatMemoryItem>();
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array) return Array.Empty<ChatMemoryItem>();

            var taken = new List<ChatMemoryItem>();
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonElement element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object) continue;

                string content = (AiJson.PrimitiveText(element, "content") ?? "").Trim();
                if (content.Length == 0) continue;

                string givenId = (AiJson.PrimitiveText(element, "id") ?? "").Trim();
                string id = givenId.Length > 0 ? givenId : NewId(used, nextRandom);
                used.Add(id);

                string category = (AiJson.PrimitiveText(element, "category") ?? "").Trim();
                if (category.Length == 0) category = CategoryPreference;

                taken.Add(new ChatMemoryItem(
                    Id: id,
                    Category: category,
                    Content: content,
                    Importance: ClampImportance(AiJson.IntOrNull(element, "importance") ?? DefaultImportance),
                    CreatedAt: now));
            }
            return taken;
        }
    }

    /// <summary>
    /// 提炼用的系统提示词，逐字照 C# <c>AnalyzeAndExtractMemoryAsync</c>。
    /// 中文是刻意的：这段是发给模型的指令，不是界面文案。
    /// 指令里说的类别与 <see cref="CategoryLabel"/> 是同一套，改一处必须同时改另一处。
    /// </summary>
    public const string ExtractionSystemPrompt = """
        你是一个用户画像分析助手。请从用户与AI助手的对话中提取值得长期记住的重要信息。

        需要提取的信息类别：
        1. user_profile - 用户基本信息（年龄、性别、职业、所在地等）
        2. preference - 用户偏好（喜欢的音乐风格、歌手、歌曲类型等）
        3. personal - 个人情况（心情、状态、生活事件等）
        4. habit - 使用习惯（常用功能、操作偏好等）

        规则：
        - 只提取明确提到或强烈暗示的信息，不要猜测
        - 如果没有值得记住的重要信息，返回空JSON数组
        - 信息要简洁具体，每条10-30字
        - importance: 1-10分，非常重要的给8-10分，一般偏好给5-7分，次要信息给1-4分
        - 如果新信息与已有记忆重复或更新已有记忆，返回的条目id使用已有的id

        返回严格的JSON数组格式，不要任何其他文字：
        [{"id":"新生成8位id或已有id","category":"类别","content":"记忆内容","importance":数字}]
        """;

    /// <summary>提炼的用户消息：带「已有记忆」让模型能复用 id 做更新而不是重复新增。</summary>
    public static string ExtractionUserPrompt(string memoryText, string conversationText) =>
        "【已有记忆】\n" + memoryText + "\n\n【最近对话】\n" + conversationText + "\n\n请从以上对话中提取重要信息：";

    private static string FormatId(int value) =>
        unchecked((uint)value).ToString("x8", CultureInfo.InvariantCulture);
}
