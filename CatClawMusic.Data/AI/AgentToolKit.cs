using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.AI;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Playback;

namespace CatClawMusic.Data.AI;

/// <summary>
/// 工具参数解析与结果序列化的公共小工具。
///
/// 两条纪律（对齐 Android <c>MusicAgentTools.kt</c> 的 <c>argString/argInt</c>）：
/// 1. **解析永不抛**：模型给的参数是概率产物，JSON 坏了、类型错了都只应该是"这个工具返回 error"，
///    而不是异常穿透到 AgentService 变成一轮失败；
/// 2. **结果键名与 Android 一致**（success / message / error / songs…），
///    提示词与本地指令都按这些键读，改名会让"说完话没动作"。
/// </summary>
internal sealed class AgentArgs
{
    private readonly JsonObject _args;

    private AgentArgs(JsonObject args) => _args = args;

    public static AgentArgs Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new AgentArgs(new JsonObject());
        try
        {
            return new AgentArgs(JsonNode.Parse(raw) as JsonObject ?? new JsonObject());
        }
        catch (JsonException)
        {
            // 坏 JSON 等同空参数：工具自己会给出"请提供…"的错误，模型据此改写重试。
            return new AgentArgs(new JsonObject());
        }
    }

    /// <summary>按候选键顺序取第一个非空字符串（兼容 song_id/songId、keyword/query 这类别名）。</summary>
    public string Text(params string[] keys)
    {
        foreach (string key in keys)
        {
            if (!_args.TryGetPropertyValue(key, out JsonNode? node)) continue;
            if (node is not JsonValue value) continue;
            if (!value.TryGetValue(out string? text) || string.IsNullOrWhiteSpace(text)) continue;
            return text.Trim();
        }
        return "";
    }

    /// <summary>整数取值：数字与数字字符串都认（模型常把 id 写成 "12"），缺失返回 null。</summary>
    public int? Integer(params string[] keys)
    {
        foreach (string key in keys)
        {
            if (!_args.TryGetPropertyValue(key, out JsonNode? node)) continue;
            if (node is not JsonValue value) continue;
            if (value.TryGetValue(out int number)) return number;
            if (value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) &&
                int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                return parsed;
        }
        return null;
    }
}

/// <summary>工具结果 JSON 的写出工具：中文不转义，键名与 Android/C# 侧保持同形。</summary>
internal static class AgentJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Write(JsonObject value) => value.ToJsonString(Options);

    public static string Error(string message) =>
        Write(new JsonObject { ["error"] = message });

    public static string Success(string message) =>
        Write(new JsonObject { ["success"] = true, ["message"] = message });

    /// <summary>字符串数组 → JSON 数组（songs 行/歌单行都用它）。</summary>
    public static JsonArray Rows(IEnumerable<string> rows) =>
        new(rows.Select(row => (JsonNode?)JsonValue.Create(row)).ToArray());

    /// <summary>歌曲行的稳定形状与 Android <c>asSongRow()</c> 相同：<c>id|标题|歌手|专辑</c>。</summary>
    public static string SongRow(Song song) =>
        $"{song.Id}|{song.Title}|{song.Artist}|{song.Album}";

    /// <summary>播放模式的文字说明（Android <c>describeMode</c> 同文案）。</summary>
    public static string PlayModeText(PlayMode mode) => mode switch
    {
        PlayMode.Sequential => "顺序播放",
        PlayMode.Shuffle => "随机播放",
        PlayMode.SingleRepeat => "单曲循环",
        _ => "列表循环",
    };
}

/// <summary>
/// 工具基类：把"参数解析 + 异常收敛"收在一处，子类只写业务分支。
/// <see cref="IAgentTool.IsReadOnly"/> 决定 AgentService 能否把同轮多个调用并行派发，
/// 写状态（播放/收藏/歌单）的一律 false。
/// </summary>
internal abstract class AgentToolBase : IAgentTool
{
    private readonly IReadOnlyList<string> _required;

    protected AgentToolBase(params string[] required) => _required = required;

    public abstract string Name { get; }

    public abstract string Description { get; }

    public abstract IReadOnlyDictionary<string, ToolParamSchema> Properties { get; }

    public IReadOnlyList<string> Required => _required;

    public abstract bool IsReadOnly { get; }

    public async Task<string> ExecuteAsync(string argumentsJson, CancellationToken ct = default)
    {
        try
        {
            return await ExecuteCoreAsync(AgentArgs.Parse(argumentsJson), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // 用户中断不算工具失败，原样上抛给 AgentService
        }
        catch (Exception error)
        {
            // 兜底：任何意外都收敛成模型能读懂的错误，而不是让整轮对话炸掉。
            return AgentJson.Error("工具执行失败: " + error.Message);
        }
    }

    protected abstract Task<string> ExecuteCoreAsync(AgentArgs args, CancellationToken ct);
}
