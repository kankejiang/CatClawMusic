using CatClawMusic.Core.AI;
using CatClawMusic.Core.Models;

namespace CatClawMusic.Core.Abstractions;

/// <summary>
/// 一个可被模型调用的 Agent 工具。<see cref="IsReadOnly"/> 决定它能否与同轮的其他只读工具并行执行。
/// 实现放 Data（读写曲库/播放器/网络），Core 只认这个契约。
/// </summary>
public interface IAgentTool
{
    string Name { get; }

    string Description { get; }

    IReadOnlyDictionary<string, ToolParamSchema> Properties { get; }

    IReadOnlyList<string> Required { get; }

    bool IsReadOnly { get; }

    /// <summary>执行工具；返回给模型看的结果文本（通常是 JSON）。</summary>
    Task<string> ExecuteAsync(string argumentsJson, CancellationToken ct = default);
}

public static class AgentToolExtensions
{
    /// <summary>转成请求体里的工具定义（对齐 Android <c>AgentTool.definition()</c>）。</summary>
    public static ToolDefinition Definition(this IAgentTool tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        return new ToolDefinition(tool.Name, tool.Description, tool.Properties, tool.Required);
    }
}

/// <summary>
/// Agent 级 LLM 客户端：支持工具定义、流式增量、推理力度与备用模型链。
/// 失败以 <see cref="AiApiException"/> 抛出（由 AgentService 收敛成对话里的错误气泡），
/// 单次简单问答请用 <see cref="AI.IAiChatService"/>（不抛异常、返回结果对象）。
/// </summary>
public interface IAiChatClient
{
    /// <summary>
    /// 发一次 chat/completions。<paramref name="onDelta"/> 非空时走 SSE 流式；
    /// <paramref name="fallbacks"/> 里 <see cref="LlmConfig.FallbackEnabled"/> 的模型会在主模型失败后依次尝试。
    /// </summary>
    Task<LlmResponse> ChatAsync(
        LlmConfig config,
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ToolDefinition>? tools = null,
        Action<LlmStreamDelta>? onDelta = null,
        IReadOnlyList<LlmConfig>? fallbacks = null,
        CancellationToken ct = default);

    /// <summary>连通性探测（发一条 ping，max_tokens=1）。失败返回 false，不抛。</summary>
    Task<bool> TestConnectionAsync(LlmConfig config, CancellationToken ct = default);

    /// <summary>拉取配置对应账号的模型列表；失败返回空列表。</summary>
    Task<IReadOnlyList<string>> ListModelsAsync(LlmConfig config, CancellationToken ct = default);
}

/// <summary>
/// 一条已落库的聊天消息（对齐 Android <c>StoredMessage</c> / Room <c>ChatMessageRecord</c>）。
/// <see cref="Timestamp"/> 是 Unix 毫秒。
/// </summary>
public sealed record ConversationMessage(long Id, string Role, string Content, long Timestamp);

/// <summary>
/// 聊天附件选择/读取（实现放 WinUI：文件选择器 + 文本读盘；VM 只依赖抽象）。
/// 取消或选到不支持的文件返回 null。
/// </summary>
public interface IChatAttachmentReader
{
    Task<ChatAttachment?> PickTextAttachmentAsync(CancellationToken ct = default);
}

/// <summary>
/// 聊天历史持久化。语义对齐 Android <c>ChatDao</c>：
/// 排序一律用自增 Id（同一毫秒内连写两条时 Timestamp 并列，只有 Id 能定序）；
/// <see cref="GetRecentAsync"/> 返回**旧→新**，供 UI 反转成全屏聊天页的倒序列表。
/// </summary>
public interface IConversationStore
{
    Task<long> AppendAsync(string role, string content, CancellationToken ct = default);

    /// <summary>最近 <paramref name="limit"/> 条，按 Id 升序返回（最旧在前）。</summary>
    Task<IReadOnlyList<ConversationMessage>> GetRecentAsync(int limit, CancellationToken ct = default);

    /// <summary>翻更早的一页：只取比 <paramref name="beforeId"/> 更旧的 <paramref name="limit"/> 条，按 Id 升序。</summary>
    Task<IReadOnlyList<ConversationMessage>> GetOlderThanAsync(long beforeId, int limit, CancellationToken ct = default);

    Task<int> CountAsync(CancellationToken ct = default);

    /// <summary>只保留最近 <paramref name="keep"/> 条。</summary>
    Task TrimKeepingNewestAsync(int keep, CancellationToken ct = default);

    Task ClearAsync(CancellationToken ct = default);

    /// <summary>删掉最新 count 条消息（重新生成前清理旧的一问一答）。返回实际删除条数。</summary>
    Task<int> DeleteNewestAsync(int count, CancellationToken ct = default);
}

/// <summary>
/// AI 长期记忆存储。规则（合并/裁剪/渲染/解析）全在 <see cref="ChatMemoryRules"/>，
/// 实现只负责落盘与缓冲。落盘格式与 Android/MAUI 的 <c>ai_memory.json</c> 互通。
/// </summary>
public interface IAiMemoryStore
{
    /// <summary>当前记忆（内存副本就是最新事实；<see cref="LoadAsync"/> 之前为空）。</summary>
    IReadOnlyList<ChatMemoryItem> Items { get; }

    /// <summary>注入 Agent 系统提示的那段文本（空表时返回「（暂无记忆）」）。</summary>
    string PromptText { get; }

    Task LoadAsync(CancellationToken ct = default);

    /// <summary>手动加一条（设置页）。空白内容不算加，返回 false。</summary>
    Task<bool> AddAsync(
        string content,
        string category = ChatMemoryRules.CategoryPreference,
        int importance = ChatMemoryRules.DefaultImportance,
        CancellationToken ct = default);

    Task RemoveAsync(string id, CancellationToken ct = default);

    Task ClearAsync(CancellationToken ct = default);

    /// <summary>从备份整份恢复；返回恢复出的条数。</summary>
    Task<int> ImportTextAsync(string text, CancellationToken ct = default);

    /// <summary>吃模型提炼回来的原文；返回被收下的条数（0 是常态）。</summary>
    Task<int> AbsorbExtractionAsync(string raw, CancellationToken ct = default);

    /// <summary>记一条对话；返回 true 表示攒够一批，调用方该去 <see cref="ExtractWithAsync"/>。</summary>
    bool Record(string role, string content);

    /// <summary>不打算提炼了（比如模型没配置）就把缓冲丢掉。</summary>
    void DropPending();

    /// <summary>用模型提炼一次记忆，返回本次吸收条数。先清缓冲再问模型，避免这期间的新消息被静默丢掉。</summary>
    Task<int> ExtractWithAsync(
        Func<string, string, CancellationToken, Task<string>> ask,
        CancellationToken ct = default);

    /// <summary>备份导出用的整份 JSON 文本。</summary>
    string ExportText();
}

/// <summary>
/// Yuki 人格词库查询缝（真实实现是 SQLite wordlib.db；测试给内存列表）。
/// </summary>
public interface IYukiWordSource
{
    /// <summary>用户消息**包含**触发词的候选，按触发词长度降序，最多 <paramref name="limit"/> 条。</summary>
    IReadOnlyList<WordPair> Matches(string message, int limit);

    /// <summary>全库随机 <paramref name="limit"/> 条。</summary>
    IReadOnlyList<WordPair> Random(int limit);
}
