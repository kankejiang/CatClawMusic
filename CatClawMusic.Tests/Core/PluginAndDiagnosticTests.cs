using CatClawMusic.Core.Diagnostics;
using CatClawMusic.Core.Plugins;
using Xunit;

namespace CatClawMusic.Tests.Core;

public sealed class PluginAndDiagnosticTests
{
    [Fact]
    public void ManifestParsesAndValidatesProtocol()
    {
        var manifest = PluginManifest.FromJson("""
        {
          "protocolVersion": 2,
          "id": "demo-source",
          "name": "Demo Source",
          "version": "1.4.0",
          "platforms": ["windows", "android"],
          "capabilities": ["search", "play", "future-capability"],
          "timeoutMs": 500
        }
        """);
        Assert.NotNull(manifest);
        Assert.Equal(1_000, manifest!.TimeoutMs);
        Assert.Null(manifest.Validate("windows"));
        Assert.NotNull(manifest.Validate("linux"));
        Assert.Equal(new[] { "play", "search" }, manifest.EffectiveCapabilities.OrderBy(x => x));
    }

    [Fact]
    public void BadManifestProducesActionableProblem()
    {
        var manifest = PluginManifest.FromJson("""{"protocolVersion":3,"id":"Bad ID","name":"x","version":"1.0"}""");
        Assert.NotNull(manifest);
        var problem = manifest!.Validate("windows");
        Assert.NotNull(problem);
        Assert.Equal("bad-id", problem!.Code);
        Assert.Null(PluginManifest.FromJson("not json"));
    }

    [Fact]
    public void VersionsAreComparedNumerically()
    {
        Assert.True(PluginManifestRules.CompareVersions("1.10.0", "1.8.0") > 0);
        Assert.True(PluginManifestRules.CompareVersions("1.8", "1.8.0") == 0);
        Assert.True(PluginManifestRules.CompareVersions("1.8.0-rc1", "1.8.0") == 0);
    }

    [Fact]
    public void RpcEnvelopeRoundTrips()
    {
        string request = PluginProtocol.EncodeRequest(7, PluginProtocol.MethodSearch, new System.Text.Json.Nodes.JsonObject
        {
            ["keyword"] = "周杰伦",
        });
        var decoded = PluginProtocol.DecodeRequest(request);
        Assert.NotNull(decoded);
        Assert.Equal(7, decoded!.Id);
        Assert.Equal("周杰伦", decoded.Params["keyword"]!.GetValue<string>());
        Assert.True(PluginProtocol.Negotiate(2));
        Assert.False(PluginProtocol.Negotiate(1));

        string error = PluginProtocol.EncodeError(7, PluginProtocol.ErrPlugin, "boom", true);
        var resp = PluginProtocol.DecodeResponse(error);
        Assert.NotNull(resp);
        Assert.True(resp!.IsError);
        Assert.True(resp.Retryable);
    }

    [Fact]
    public void DiagnosticsRedactSecretsBeforeWriting()
    {
        string text = DiagnosticLogRules.Sanitize(
            "Authorization: Bearer abc.def Cookie=MUSIC_U=topsecret sk-abcdefgh12345678");
        Assert.DoesNotContain("topsecret", text);
        Assert.DoesNotContain("abcdefgh12345678", text);
        Assert.Contains("***", text);
    }
}
