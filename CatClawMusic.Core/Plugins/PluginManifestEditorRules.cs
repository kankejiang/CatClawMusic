namespace CatClawMusic.Core.Plugins;

/// <summary>插件清单保存结果（<see cref="Error"/> 为 null 表示成功）。</summary>
public sealed record PluginManifestSaveResult(bool Ok, string? Error)
{
    public static PluginManifestSaveResult Success() => new(true, null);
    public static PluginManifestSaveResult Failed(string error) => new(false, error);
}

/// <summary>
/// 插件清单（plugin.json）文本编辑规则：保存前必须能解析、通过宿主校验、且 entrypoint 有效。
/// 与安装器共用同一套 <see cref="PluginManifest"/> 校验，避免「能装不能改」。
/// </summary>
public static class PluginManifestEditorRules
{
    /// <summary>清单文本上限（64 KB）：正常清单只有几百字节，超过基本是贴错了文件。</summary>
    public const int MaxLength = 64 * 1024;

    /// <summary>校验清单文本；返回 null 表示可保存，否则是给用户看的中文错误。</summary>
    public static string? Validate(string? json, string hostPlatform, string hostVersion)
    {
        if (string.IsNullOrWhiteSpace(json)) return "清单不能为空";
        if (json.Length > MaxLength) return "清单超过 64 KB 上限";

        PluginManifest? manifest = PluginManifest.FromJson(json);
        if (manifest is null) return "JSON 解析失败：请检查括号、引号与逗号";

        ManifestProblem? problem = manifest.ValidateForHost(hostPlatform, hostVersion);
        if (problem is not null) return problem.Message;

        return PluginEntrypointRules.Parse(manifest.Entrypoint) is null
            ? "缺少有效 entrypoint（进程命令或 tcp://host:port）"
            : null;
    }
}
