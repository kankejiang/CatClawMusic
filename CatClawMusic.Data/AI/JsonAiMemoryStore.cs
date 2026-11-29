using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.AI;

namespace CatClawMusic.Data.AI;

/// <summary>
/// AI 长期记忆落盘（<c>ai_memory.json</c>），对应 Android <c>ChatMemoryStore</c> / C# <c>ChatMemoryService</c>。
/// 规则（合并/裁剪/渲染/解析）全在 Core <see cref="ChatMemoryRules"/>，这里只负责 IO 与缓冲。
///
/// 文件键名用 PascalCase（<c>Id/Category/Content/Importance/CreatedAt/UpdatedAt</c>），
/// 与 Android/MAUI 的 <c>ai_memory.json</c> 完全一致 —— 这样用户从桌面端备份过来的记忆能被这边读到。
/// </summary>
public sealed class JsonAiMemoryStore : IAiMemoryStore
{
    private const string FileName = "ai_memory.json";

    private readonly string _filePath;
    private readonly SemaphoreSlim _fileGate = new(1, 1);
    private readonly object _bufferGate = new();
    private readonly List<(string Role, string Content)> _buffer = new();

    private IReadOnlyList<ChatMemoryItem> _items = Array.Empty<ChatMemoryItem>();
    private bool _loaded;

    public JsonAiMemoryStore(IAppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _filePath = Path.Combine(paths.DataDirectory, FileName);
    }

    public string FilePath => _filePath;

    public IReadOnlyList<ChatMemoryItem> Items => _items;

    public string PromptText => ChatMemoryRules.RenderAgentMemory(_items);

    public async Task LoadAsync(CancellationToken ct = default)
    {
        if (_loaded) return;
        await _fileGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_loaded) return;
            _loaded = true;

            string text = "";
            try
            {
                if (File.Exists(_filePath)) text = await File.ReadAllTextAsync(_filePath, ct).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // 读失败就当没有记忆
            }
            _items = ChatMemoryJson.Decode(text);
        }
        finally
        {
            _fileGate.Release();
        }
    }

    public async Task<bool> AddAsync(
        string content,
        string category = ChatMemoryRules.CategoryPreference,
        int importance = ChatMemoryRules.DefaultImportance,
        CancellationToken ct = default)
    {
        if (!ChatMemoryRules.IsRecordable(content)) return false;
        await LoadAsync(ct).ConfigureAwait(false);

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var existingIds = new HashSet<string>(_items.Select(item => item.Id), StringComparer.Ordinal);
        var incoming = new ChatMemoryItem(
            Id: ChatMemoryRules.NewId(existingIds, () => Random.Shared.Next()),
            Category: category,
            Content: content.Trim(),
            Importance: ChatMemoryRules.ClampImportance(importance),
            CreatedAt: now);

        await PersistAsync(ChatMemoryRules.Merge(_items, new[] { incoming }, now)).ConfigureAwait(false);
        return true;
    }

    public async Task RemoveAsync(string id, CancellationToken ct = default)
    {
        await LoadAsync(ct).ConfigureAwait(false);
        await PersistAsync(_items.Where(item => item.Id != id).ToList()).ConfigureAwait(false);
    }

    public async Task ClearAsync(CancellationToken ct = default)
    {
        await LoadAsync(ct).ConfigureAwait(false);
        await PersistAsync(Array.Empty<ChatMemoryItem>()).ConfigureAwait(false);
    }

    public async Task<int> ImportTextAsync(string text, CancellationToken ct = default)
    {
        await LoadAsync(ct).ConfigureAwait(false);
        string trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0) return 0;

        IReadOnlyList<ChatMemoryItem> next;
        if (trimmed.StartsWith("[", StringComparison.Ordinal))
        {
            // 本端/桌面端备份是 JSON 条目数组
            next = ChatMemoryJson.Decode(trimmed);
        }
        else
        {
            // MAUI 备份的 aiMemoryContent 是 ai_memory.md 的全文：一行一条，可能带 "- " 前缀
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var items = new List<ChatMemoryItem>();
            int index = 0;
            foreach (string raw in trimmed.Split('\n'))
            {
                string line = raw.Trim().TrimStart('-').Trim();
                if (line.Length == 0) continue;
                items.Add(new ChatMemoryItem(
                    Id: index.ToString("x8", CultureInfo.InvariantCulture),
                    Content: line,
                    CreatedAt: now - index * 1000L));
                index++;
            }
            next = items;
        }

        await PersistAsync(next).ConfigureAwait(false);
        return next.Count;
    }

    public async Task<int> AbsorbExtractionAsync(string raw, CancellationToken ct = default)
    {
        await LoadAsync(ct).ConfigureAwait(false);
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        IReadOnlyList<ChatMemoryItem> extracted;
        try
        {
            extracted = ChatMemoryRules.ParseExtracted(raw, now, () => Random.Shared.Next());
        }
        catch (Exception)
        {
            return 0;
        }
        if (extracted.Count == 0) return 0;

        await PersistAsync(ChatMemoryRules.Merge(_items, extracted, now)).ConfigureAwait(false);
        return extracted.Count;
    }

    public bool Record(string role, string content)
    {
        if (string.Equals(role, "tool", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(content)) return false;
        lock (_bufferGate)
        {
            _buffer.Add((role, content.Trim()));
            return ChatMemoryRules.ShouldAnalyze(_buffer.Count);
        }
    }

    public void DropPending()
    {
        lock (_bufferGate) _buffer.Clear();
    }

    public async Task<int> ExtractWithAsync(
        Func<string, string, CancellationToken, Task<string>> ask,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ask);
        await LoadAsync(ct).ConfigureAwait(false);

        string conversation;
        lock (_bufferGate)
        {
            if (!ChatMemoryRules.WorthAnalyzing(_buffer.Count))
            {
                _buffer.Clear();
                return 0;
            }
            // 先清缓冲再问模型：提炼要几秒，这期间用户还在继续说话；
            // 等模型回来再清会把那几句算进这一批然后又被清掉 —— 等于静默丢失。
            conversation = ChatMemoryRules.RenderConversation(_buffer);
            _buffer.Clear();
        }

        string raw;
        try
        {
            raw = await ask(
                ChatMemoryRules.ExtractionSystemPrompt,
                ChatMemoryRules.ExtractionUserPrompt(PromptText, conversation),
                ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return 0;
        }

        return await AbsorbExtractionAsync(raw, ct).ConfigureAwait(false);
    }

    public string ExportText() => ChatMemoryJson.Encode(_items);

    private async Task PersistAsync(IReadOnlyList<ChatMemoryItem> next)
    {
        await _fileGate.WaitAsync().ConfigureAwait(false);
        try
        {
            _loaded = true;
            _items = next;

            string text = ChatMemoryJson.Encode(next);
            try
            {
                string? directory = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                // 先写 .tmp 再原子替换：半截文件会被下次启动当成「记忆全没了」。
                string temporary = _filePath + ".tmp";
                await File.WriteAllTextAsync(temporary, text).ConfigureAwait(false);
                File.Move(temporary, _filePath, overwrite: true);
            }
            catch (IOException)
            {
                // 写盘失败不影响内存副本，下一次操作会重试
            }
        }
        finally
        {
            _fileGate.Release();
        }
    }
}

/// <summary>
/// <c>ai_memory.json</c> 的读写格式。单独拎出来便于测试：
/// 这是跨端交换格式（备份里的记忆要靠它对上键名），键名写错一个字母的表现是「读回来是空的」，
/// 不报错、不崩，只在用户身上显形。
/// </summary>
internal static class ChatMemoryJson
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonDocumentOptions ReadOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public static string Encode(IReadOnlyList<ChatMemoryItem> items)
    {
        var array = new JsonArray();
        foreach (ChatMemoryItem item in items)
        {
            var node = new JsonObject
            {
                ["Id"] = item.Id,
                ["Category"] = item.Category,
                ["Content"] = item.Content,
                ["Importance"] = item.Importance,
                ["CreatedAt"] = item.CreatedAt,
            };
            // C# 端可空字段会整个省略；读侧两种都认，但生成的文件要和桌面端对得上眼。
            if (item.UpdatedAt is { } updatedAt) node["UpdatedAt"] = updatedAt;
            array.Add(node);
        }
        return array.ToJsonString(WriteOptions);
    }

    /// <summary>多余键忽略、缺失键取默认、坏行丢掉而不是整份作废（对面以后加字段时旧包不该崩）。</summary>
    public static IReadOnlyList<ChatMemoryItem> Decode(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<ChatMemoryItem>();

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text, ReadOptions);
        }
        catch (JsonException)
        {
            return Array.Empty<ChatMemoryItem>();
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array) return Array.Empty<ChatMemoryItem>();

            var items = new List<ChatMemoryItem>();
            foreach (JsonElement element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object) continue;

                string id = (PrimitiveText(element, "Id") ?? "").Trim();
                string content = (PrimitiveText(element, "Content") ?? "").Trim();
                if (id.Length == 0 || content.Length == 0) continue;

                string category = (PrimitiveText(element, "Category") ?? "").Trim();
                items.Add(new ChatMemoryItem(
                    Id: id,
                    Category: category.Length > 0 ? category : ChatMemoryRules.CategoryPreference,
                    Content: content,
                    Importance: ChatMemoryRules.ClampImportance(
                        ToInt(PrimitiveText(element, "Importance")) ?? ChatMemoryRules.DefaultImportance),
                    CreatedAt: ToLong(PrimitiveText(element, "CreatedAt")) ?? 0L,
                    UpdatedAt: ToLong(PrimitiveText(element, "UpdatedAt"))));
            }
            return items;
        }
    }

    private static string? PrimitiveText(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out JsonElement value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        };
    }

    private static int? ToInt(string? raw) =>
        int.TryParse(raw?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : null;

    private static long? ToLong(string? raw) =>
        long.TryParse(raw?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long value)
            ? value
            : null;
}
