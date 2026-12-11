using CatClawMusic.Core.Settings;
using Xunit;

namespace CatClawMusic.Tests.Core;

public class TtsRulesTests
{
    [Fact]
    public void NormalizeRate_ClampsAndFallsBack()
    {
        Assert.Equal(TtsRules.MinRate, TtsRules.NormalizeRate(0.1));
        Assert.Equal(TtsRules.MaxRate, TtsRules.NormalizeRate(9));
        Assert.Equal(1.2, TtsRules.NormalizeRate(1.2));
        Assert.Equal(TtsRules.DefaultRate, TtsRules.NormalizeRate(double.NaN));
    }

    [Fact]
    public void NormalizeVolume_Clamps()
    {
        Assert.Equal(0.0, TtsRules.NormalizeVolume(-1));
        Assert.Equal(1.0, TtsRules.NormalizeVolume(2));
        Assert.Equal(0.4, TtsRules.NormalizeVolume(0.4));
    }

    [Fact]
    public void TtsSettings_Normalize_TrimsVoiceAndClamps()
    {
        TtsSettings settings = new TtsSettings
        {
            VoiceName = "  Microsoft Xiaoxiao  ",
            Rate = 99,
            Volume = -3,
        }.Normalize();

        Assert.Equal("Microsoft Xiaoxiao", settings.VoiceName);
        Assert.Equal(TtsRules.MaxRate, settings.Rate);
        Assert.Equal(0.0, settings.Volume);
    }

    [Fact]
    public void ToSpeakableText_StripsMarkdown()
    {
        const string markdown = "# 标题\n\n这是 **重点** 和 `代码`\n\n- 第一条\n- 第二条\n\n```csharp\nvar a = 1;\n```\n\n见 [文档](https://example.com)。";
        string text = TtsRules.ToSpeakableText(markdown);

        Assert.DoesNotContain("**", text);
        Assert.DoesNotContain("```", text);
        Assert.DoesNotContain("var a = 1", text);
        Assert.DoesNotContain("https://", text);
        Assert.Contains("重点", text);
        Assert.Contains("第一条", text);
        Assert.Contains("文档", text);
    }

    [Fact]
    public void ToSpeakableText_EmptyInputReturnsEmpty()
    {
        Assert.Equal("", TtsRules.ToSpeakableText(null));
        Assert.Equal("", TtsRules.ToSpeakableText("   "));
    }
}
