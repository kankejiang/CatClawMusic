using System.Text.RegularExpressions;
using CatClawMusic.Core.Abstractions;

namespace CatClawMusic.Core.AI;

/// <summary>一条词库条目（<c>wordlib.db</c> 的 WordEntry 表：Trigger → Reply）。</summary>
public sealed record WordPair(string Trigger, string Reply);

/// <summary>
/// Yuki 人格词库，逐条对齐 Android <c>core/ai/YukiWordLibrary.kt</c>（移植自 MAUI <c>YukiWordLibrary.cs</c>）。
///
/// 两个用途，都接上了才不算死代码：
/// ① **未配置模型时**给一条有人格的本地回复（聊天页那条链路）；
/// ② **已配置模型时**抽若干条作为语气样本注入系统提示词。
/// 匹配规则（最长触发词优先、同长随机）是纯逻辑，经 <see cref="IYukiWordSource"/> 注入数据源。
/// </summary>
public sealed class YukiWordLibrary
{
    public const int MatchLimit = 50;
    public const int DefaultSample = 30;
    public const string SelfName = "yuki";
    public const string UserName = "你";

    private static readonly Regex PlaceholderPattern = new(@"\{[^}]*\}", RegexOptions.Compiled);

    private readonly IYukiWordSource? _source;
    private readonly Random _random;

    public YukiWordLibrary(IYukiWordSource? source, Random? random = null)
    {
        _source = source;
        _random = random ?? Random.Shared;
    }

    /// <summary>无词库、查不到、或查询抛异常都返回 null，让上层回落到「未配置」提示。</summary>
    public string? Reply(string userMessage)
    {
        IYukiWordSource? source = _source;
        if (source is null) return null;

        string message = (userMessage ?? "").Trim();
        try
        {
            WordPair? chosen = null;
            if (message.Length > 0)
            {
                IReadOnlyList<WordPair> matches = source.Matches(message, MatchLimit);
                if (matches.Count > 0)
                {
                    // 最具体的触发词优先；同长度的多条里随机挑一条，避免每次回答一模一样。
                    int maxLength = matches.Max(pair => pair.Trigger.Length);
                    var best = matches.Where(pair => pair.Trigger.Length == maxLength).ToList();
                    chosen = best[_random.Next(best.Count)];
                }
            }
            chosen ??= source.Random(1).FirstOrDefault();
            return chosen is null ? null : ApplyPlaceholders(chosen.Reply);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>注入系统提示词的人格样本；词库不可用时返回空串。</summary>
    public string KnowledgePrompt(int sampleSize = DefaultSample)
    {
        IYukiWordSource? source = _source;
        if (source is null) return "";

        try
        {
            IReadOnlyList<WordPair> sample = source.Random(sampleSize);
            if (sample.Count == 0) return "";

            var builder = new System.Text.StringBuilder();
            builder.Append("【Yuki 人格对话风格参考——请模仿这种可爱、傲娇、二次元的语气与用户交流】\n");
            foreach (WordPair pair in sample)
            {
                builder.Append("用户：").Append(pair.Trigger).Append('\n');
                builder.Append("Yuki：").Append(ApplyPlaceholders(pair.Reply)).Append('\n');
            }
            return builder.ToString();
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary><c>{me}</c>→自称、<c>{name}</c>→对用户的称呼，其余 <c>{...}</c>（如 <c>{segment}</c>）直接删掉。</summary>
    public static string ApplyPlaceholders(string template) =>
        PlaceholderPattern
            .Replace((template ?? "").Replace("{me}", SelfName).Replace("{name}", UserName), "")
            .Trim();
}
