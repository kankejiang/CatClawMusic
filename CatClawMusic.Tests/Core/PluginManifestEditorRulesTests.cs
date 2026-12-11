using CatClawMusic.Core.Plugins;
using Xunit;

namespace CatClawMusic.Tests.Core;

public class PluginManifestEditorRulesTests
{
    private const string HostPlatform = "windows";
    private const string HostVersion = "1.0.0";

    private static string ManifestJson(string id = "demo-plugin", string entrypoint = "node main.js")
        => $$"""
        {
          "protocolVersion": 2,
          "id": "{{id}}",
          "name": "Demo",
          "version": "1.0.0",
          "entrypoint": "{{entrypoint}}"
        }
        """;

    [Fact]
    public void Validate_AcceptsValidManifest()
    {
        Assert.Null(PluginManifestEditorRules.Validate(ManifestJson(), HostPlatform, HostVersion));
    }

    [Fact]
    public void Validate_RejectsEmptyAndOversized()
    {
        Assert.Equal("清单不能为空", PluginManifestEditorRules.Validate("  ", HostPlatform, HostVersion));
        string oversized = new string('x', PluginManifestEditorRules.MaxLength + 1);
        Assert.Contains("64 KB", PluginManifestEditorRules.Validate(oversized, HostPlatform, HostVersion));
    }

    [Fact]
    public void Validate_RejectsBrokenJson()
    {
        string? error = PluginManifestEditorRules.Validate("{ not json", HostPlatform, HostVersion);
        Assert.Contains("JSON", error);
    }

    [Fact]
    public void Validate_RejectsWrongProtocolVersion()
    {
        string json = ManifestJson().Replace("\"protocolVersion\": 2", "\"protocolVersion\": 1");
        string? error = PluginManifestEditorRules.Validate(json, HostPlatform, HostVersion);
        Assert.Contains("协议版本", error);
    }

    [Fact]
    public void Validate_RejectsBadId()
    {
        string? error = PluginManifestEditorRules.Validate(
            ManifestJson(id: "Bad_Id"), HostPlatform, HostVersion);
        Assert.NotNull(error);
    }

    [Fact]
    public void Validate_RejectsMissingEntrypoint()
    {
        string json = ManifestJson(entrypoint: "");
        string? error = PluginManifestEditorRules.Validate(json, HostPlatform, HostVersion);
        Assert.Contains("entrypoint", error);
    }
}
