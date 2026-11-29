using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Batch;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>批量封面/元数据的纯规则：候选去重排序、图片头识别、merge 三规则。</summary>
public sealed class BatchCoverRulesTests
{
    [Fact]
    public void CoverCandidatesAreDedupedByUrlKeepingHighestScore()
    {
        var candidates = new[]
        {
            new CoverCandidate("plug-a", "插件 A", "https://img/1.jpg", Score: 0.6),
            new CoverCandidate("plug-b", "插件 B", "https://img/1.jpg", Score: 0.9),
            new CoverCandidate("plug-b", "插件 B", "https://img/2.jpg", Score: 0.7),
            new CoverCandidate("plug-c", "插件 C", "  ", Score: 1.0),
        };

        IReadOnlyList<CoverCandidate> ranked = CoverCandidateRules.Rank(candidates);

        Assert.Equal(new[] { "https://img/1.jpg", "https://img/2.jpg" }, ranked.Select(c => c.Url));
        Assert.Equal("plug-b", ranked[0].SourceId); // 同 URL 保留分数更高的那条
        Assert.Equal(0.9, ranked[0].Score, 6);
    }

    [Fact]
    public void CoverCandidatesAreCappedAtMax()
    {
        CoverCandidate[] many = Enumerable.Range(0, 25)
            .Select(index => new CoverCandidate("p", "P", $"https://img/{index}.jpg", Score: index))
            .ToArray();

        IReadOnlyList<CoverCandidate> ranked = CoverCandidateRules.Rank(many);

        Assert.Equal(CoverCandidateRules.MaxCandidates, ranked.Count);
        Assert.Equal("https://img/24.jpg", ranked[0].Url);
        Assert.Empty(CoverCandidateRules.Rank(null));
    }

    [Fact]
    public void ImageMimeSniffsCommonFormats()
    {
        Assert.Equal("image/jpeg", CoverCandidateRules.ImageMime(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0 }));
        Assert.Equal("image/png", CoverCandidateRules.ImageMime(
            new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }));
        Assert.Equal("image/gif", CoverCandidateRules.ImageMime(
            new byte[] { (byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a' }));
        Assert.Equal("image/webp", CoverCandidateRules.ImageMime(new byte[]
        {
            (byte)'R', (byte)'I', (byte)'F', (byte)'F', 4, 0, 0, 0, (byte)'W', (byte)'E', (byte)'B', (byte)'P',
        }));
        Assert.Null(CoverCandidateRules.ImageMime("<html>not image</html>"u8));
        Assert.Null(CoverCandidateRules.ImageMime(ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void ExtensionFollowsMime()
    {
        Assert.Equal("jpg", CoverCandidateRules.ExtensionForMime("image/jpeg"));
        Assert.Equal("png", CoverCandidateRules.ExtensionForMime("image/png"));
        Assert.Equal("gif", CoverCandidateRules.ExtensionForMime("image/gif"));
        Assert.Equal("webp", CoverCandidateRules.ExtensionForMime("image/webp"));
        Assert.Equal("jpg", CoverCandidateRules.ExtensionForMime(null));
    }

    [Theory]
    [InlineData("", "候选", false, "候选")] // 原值空 → 用候选
    [InlineData("原值", "候选", false, "候选")] // 未开只补空 → 覆盖
    [InlineData("原值", "候选", true, "原值")] // 只补空 + 原值非空 → 保持
    [InlineData("", "候选", true, "候选")]
    [InlineData("原值", "", false, "原值")] // 候选空 → 保持原值
    [InlineData("原值", "   ", true, "原值")]
    public void MergeValueFollowsThreeRules(
        string current, string candidate, bool onlyFillMissing, string expected)
    {
        Assert.Equal(expected, BatchMetadataMerge.MergeValue(current, candidate, onlyFillMissing));
    }

    [Fact]
    public void MergeOnlyTouchesTitleArtistAlbum()
    {
        var current = new EditableTags
        {
            Title = "旧标题",
            Artist = "旧艺人",
            Album = "旧专辑",
            Genre = "Rock",
            Date = "2020",
            Comment = "保留",
        };
        var candidate = new EditableTags
        {
            Title = "新标题",
            Artist = "新艺人",
            Album = "新专辑",
            Genre = "Pop",
            Date = "2024",
            Comment = "不要",
        };

        EditableTags merged = BatchMetadataMerge.Merge(current, candidate, onlyFillMissing: false);

        Assert.Equal("新标题", merged.Title);
        Assert.Equal("新艺人", merged.Artist);
        Assert.Equal("新专辑", merged.Album);
        Assert.Equal("Rock", merged.Genre); // 非三字段原样保留
        Assert.Equal("2020", merged.Date);
        Assert.Equal("保留", merged.Comment);
    }

    [Fact]
    public void ChangedFieldsOnlyReportsThreeFields()
    {
        var current = new EditableTags { Title = "A", Artist = "B", Album = "C", Genre = "Rock" };
        var merged = current with { Title = "A", Artist = "B2", Album = "C2", Genre = "Pop" };

        IReadOnlyList<string> changed = BatchMetadataMerge.ChangedFields(current, merged);

        Assert.Equal(new[] { BatchTagEdits.Artist, BatchTagEdits.Album }, changed);
        Assert.Equal("元数据已完整", BatchMetadataMerge.CompleteMessage);
        Assert.Empty(BatchMetadataMerge.ChangedFields(current, current));
    }
}
