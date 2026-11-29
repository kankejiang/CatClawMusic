using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CatClawMusic.Core.AI;

/// <summary>
/// Core/AI 内部共用的 JSON 小工具：中文不转义（与 Kotlin/JavaScript 序列化一致）、
/// 宽容取基本类型文本（数字/布尔按原文取，对齐 kotlinx <c>JsonPrimitive.content</c>）。
/// </summary>
internal static class AiJson
{
    internal static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    internal static string Write(JsonNode node) => node.ToJsonString(Options);

    /// <summary>仅当值是字符串时返回内容（对齐 Kotlin <c>isString</c> 判定）。</summary>
    internal static string? StringOrNull(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>任意基本类型的文本（字符串取内容、数字/布尔取原文），null/对象/数组返回 null。</summary>
    internal static string? PrimitiveText(JsonElement element, string property)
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

    /// <summary>整数取值：数字或数字字符串都认，其余返回 null。</summary>
    internal static int? IntOrNull(JsonElement element, string property)
    {
        string? raw = PrimitiveText(element, property)?.Trim();
        if (string.IsNullOrEmpty(raw)) return null;
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : null;
    }

    internal static long? LongOrNull(JsonElement element, string property)
    {
        string? raw = PrimitiveText(element, property)?.Trim();
        if (string.IsNullOrEmpty(raw)) return null;
        return long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) ? value : null;
    }
}
