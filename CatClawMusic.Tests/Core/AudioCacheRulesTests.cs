using System.Security.Cryptography;
using System.Text;
using CatClawMusic.Core.Audio;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>远程音频缓存纯规则：缓存键/扩展名、上限钳位、LRU 淘汰计划。</summary>
public sealed class AudioCacheRulesTests
{
    [Fact]
    public void CacheKeyIsSha256PrefixPlusNormalisedExtension()
    {
        const string url = "https://cdn.example.com/music/Song.FLAC?sign=abc#frag";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(url));
        string expectedPrefix = string.Concat(hash.Take(8).Select(b => b.ToString("x2")));

        string key = AudioCacheRules.CacheKey(url);

        Assert.Equal(expectedPrefix + ".flac", key);
        Assert.Equal(expectedPrefix.Length + 5, key.Length);
        // 同 URL 稳定、不同 URL 不同
        Assert.Equal(key, AudioCacheRules.CacheKey(url));
        Assert.NotEqual(key, AudioCacheRules.CacheKey(url + "x"));
    }

    [Theory]
    [InlineData("https://x/a/1.mp3", ".mp3")]
    [InlineData("https://x/a/1.MP3?x=1", ".mp3")]
    [InlineData("https://x/a/1", ".bin")]
    [InlineData("https://x/a/1.", ".bin")]
    [InlineData("https://x/a/1.tar.gz", ".gz")]
    [InlineData("https://x/a/longextensionhere", ".bin")]
    [InlineData(null, ".bin")]
    public void ExtensionOfUrlFallsBackToBin(string? url, string expected) =>
        Assert.Equal(expected, AudioCacheRules.ExtensionOfUrl(url));

    [Fact]
    public void ClampAndDefaultsMatchAndroid()
    {
        Assert.Equal(500, AudioCacheRules.DefaultCacheSizeMb);
        Assert.Equal(100, AudioCacheRules.MinCacheSizeMb);
        Assert.Equal(15_000, AudioCacheRules.MaxCacheSizeMb);
        Assert.Equal(10, AudioCacheRules.PreBufferSeconds);

        Assert.Equal(100, AudioCacheRules.ClampSizeMb(0));
        Assert.Equal(15_000, AudioCacheRules.ClampSizeMb(99_999));
        Assert.Equal(800, AudioCacheRules.ClampSizeMb(800));
        Assert.Equal(500L * 1024 * 1024, AudioCacheRules.SizeBytes(500));
        Assert.Equal(".bin.part", AudioCacheRules.PartFileName(".bin"));
    }

    [Fact]
    public void PlanEvictionDropsOldestUntilWithinLimit()
    {
        var now = new DateTimeOffset(2026, 11, 30, 2, 0, 0, TimeSpan.Zero);
        var entries = new[]
        {
            new AudioCacheEntry("a.flac", 100, now.AddMinutes(-3)),
            new AudioCacheEntry("b.flac", 100, now.AddMinutes(-1)),
            new AudioCacheEntry("c.flac", 100, now), // 最新
            new AudioCacheEntry("d.flac.part", 1000, now.AddMinutes(-10)), // 未完成：不计不删
        };

        Assert.Equal(new[] { "a.flac" }, AudioCacheRules.PlanEviction(entries, 250));
        Assert.Equal(new[] { "a.flac", "b.flac" }, AudioCacheRules.PlanEviction(entries, 150));
        Assert.Empty(AudioCacheRules.PlanEviction(entries, 300));
        Assert.Empty(AudioCacheRules.PlanEviction(null, 0));
    }
}
