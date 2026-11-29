using System.Text.Json;
using System.Text.Json.Nodes;

namespace CatClawMusic.Core.AI;

/// <summary>
/// 工具调用的必填参数与类型校验，对齐 Android <c>core/ai/ToolValidation.kt</c>
/// （其自身对齐 C# <c>AgentToolDispatch.ValidateArguments</c>）。
///
/// 通过返回 null，否则返回**给模型看**的错误 JSON。错误体里一定带 <c>expected</c>：
/// 模型收到「参数无效」但没有可照抄的 schema 时，通常只是换个写法再错一次，白烧一轮。
///
/// 比 Android 的注释更明确一点：Android 那条「C# 只判 number」的历史差异已经不存在 ——
/// 这里把 integer 一并按 number 校验，字符串 "12" 会在分派前被拒（而不是走到 GetInt32 才炸）。
/// </summary>
public static class ToolValidation
{
    public static string? ValidateArguments(ToolDefinition tool, string? arguments)
    {
        ArgumentNullException.ThrowIfNull(tool);

        if (string.IsNullOrWhiteSpace(arguments))
        {
            return ErrorJson(tool, $"工具 {tool.Name} 缺少参数。请提供符合 {tool.Name} 参数定义的完整 JSON 参数后重新调用");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(arguments, AiJson.DocumentOptions);
        }
        catch (JsonException)
        {
            return ErrorJson(tool, $"工具 {tool.Name} 的参数不是合法 JSON，请重写参数使其为 JSON 对象");
        }

        using (document)
        {
            JsonElement args = document.RootElement;
            if (args.ValueKind != JsonValueKind.Object)
            {
                return ErrorJson(tool, $"工具 {tool.Name} 的参数不是合法 JSON，请重写参数使其为 JSON 对象");
            }

            var missing = new List<string>();
            var wrongType = new List<string>();

            foreach (string name in tool.RequiredOrEmpty)
            {
                if (!args.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
                {
                    missing.Add(name);
                    continue;
                }

                if (!tool.PropertiesOrEmpty.TryGetValue(name, out ToolParamSchema? schema)) continue;
                switch (schema.Type)
                {
                    case "string":
                        if (value.ValueKind != JsonValueKind.String) wrongType.Add($"{name}(应为 string)");
                        break;
                    case "number":
                    case "integer":
                        if (value.ValueKind != JsonValueKind.Number) wrongType.Add($"{name}(应为 number)");
                        break;
                    case "boolean":
                        bool isBool = value.ValueKind is JsonValueKind.True or JsonValueKind.False ||
                                      (value.ValueKind == JsonValueKind.String &&
                                       value.GetString() is "true" or "false");
                        if (!isBool) wrongType.Add($"{name}(应为 boolean)");
                        break;
                }
            }

            if (missing.Count == 0 && wrongType.Count == 0) return null;

            string detail = "缺少必填参数 [" + string.Join(", ", missing) + "]" +
                            (wrongType.Count == 0
                                ? ""
                                : "，类型不符 [" + string.Join(", ", wrongType) + "]");
            return ErrorJson(tool, $"工具 {tool.Name} 参数无效：{detail}。请按工具定义重写参数后重新调用");
        }
    }

    /// <summary>错误 JSON：<c>error</c> 给人看的原因 + <c>expected</c> 给模型抄的参数清单。</summary>
    private static string ErrorJson(ToolDefinition tool, string error)
    {
        IReadOnlyList<string> required = tool.RequiredOrEmpty;
        string expected = required.Count == 0
            ? $"{tool.Name} 不需要参数（空对象 {{}}）"
            : $"{tool.Name} 必填参数: " + string.Join(", ", required);

        return AiJson.Write(new JsonObject
        {
            ["error"] = error,
            ["expected"] = expected,
        });
    }
}
