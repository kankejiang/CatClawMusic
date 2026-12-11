namespace CatClawMusic.Core.Settings;

/// <summary>
/// 搜索历史规则（对齐 Android SearchViewModel.history）：
/// 最多保留 10 条、最新在前、去重（忽略大小写）、单条最长 80 字符。
/// </summary>
public static class SearchHistoryRules
{
    public const int MaxEntries = 10;
    public const int MaxQueryLength = 80;

    /// <summary>把一次搜索加入历史；空白查询不记录，重复查询会提到最前面。</summary>
    public static IReadOnlyList<string> Add(IReadOnlyList<string>? history, string? query)
    {
        string normalized = Normalize(query);
        var result = new List<string>(MaxEntries);
        if (normalized.Length > 0)
        {
            result.Add(normalized);
        }

        if (history is not null)
        {
            foreach (string entry in history)
            {
                string item = Normalize(entry);
                if (item.Length == 0) continue;
                if (result.Exists(existing => string.Equals(existing, item, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                result.Add(item);
                if (result.Count == MaxEntries) break;
            }
        }

        return result;
    }

    /// <summary>读设置时做一次清洗：去空白、去重、截断条数，避免旧数据把 UI 撑坏。</summary>
    public static IReadOnlyList<string> Sanitize(IReadOnlyList<string>? history) => Add(history: history, query: null);

    public static string Normalize(string? query)
    {
        string value = (query ?? "").Trim();
        return value.Length <= MaxQueryLength ? value : value[..MaxQueryLength];
    }
}
