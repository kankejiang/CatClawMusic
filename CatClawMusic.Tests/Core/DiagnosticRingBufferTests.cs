using CatClawMusic.Core.Diagnostics;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>崩溃前日志环：容量、旧→新顺序、最近 N 行、空白忽略与清空。</summary>
public sealed class DiagnosticRingBufferTests
{
    [Fact]
    public void KeepsLastLinesInWriteOrder()
    {
        var buffer = new DiagnosticRingBuffer(3);
        for (int i = 1; i <= 5; i++) buffer.Append("line" + i);

        Assert.Equal(3, buffer.Count);
        Assert.Equal(new[] { "line3", "line4", "line5" }, buffer.Recent());
        Assert.Equal(new[] { "line4", "line5" }, buffer.Recent(2));
        Assert.Equal(new[] { "line5" }, buffer.Recent(1));
        Assert.Empty(buffer.Recent(0));
    }

    [Fact]
    public void IgnoresBlankLinesAndSupportsClear()
    {
        var buffer = new DiagnosticRingBuffer();
        buffer.Append(null);
        buffer.Append("");
        buffer.Append("   ");
        Assert.Equal(0, buffer.Count);

        buffer.Append("only");
        Assert.Equal(1, buffer.Count);
        buffer.Clear();
        Assert.Equal(0, buffer.Count);
        Assert.Empty(buffer.Recent());
    }

    [Fact]
    public void InvalidCapacityFallsBackToDefault()
    {
        Assert.Equal(DiagnosticRingBuffer.DefaultCapacity, new DiagnosticRingBuffer(0).Capacity);
        Assert.Equal(DiagnosticRingBuffer.DefaultCapacity, new DiagnosticRingBuffer(-5).Capacity);
        Assert.Equal(200, DiagnosticRingBuffer.DefaultCapacity);
        Assert.Equal(50, new DiagnosticRingBuffer(50).Capacity);
    }
}
