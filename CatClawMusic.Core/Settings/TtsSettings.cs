namespace CatClawMusic.Core.Settings;

/// <summary>
/// 助手朗读（TTS）设置，对齐 Android <c>TtsSettings</c> 的最小字段：
/// 开关、系统音色名、语速、音量。音色名为空时由平台选默认中文音色。
/// </summary>
public sealed record TtsSettings
{
    public bool Enabled { get; init; }
    public string VoiceName { get; init; } = "";
    public double Rate { get; init; } = TtsRules.DefaultRate;
    public double Volume { get; init; } = TtsRules.DefaultVolume;

    /// <summary>读盘后清洗：钳位语速/音量、去空白音色名。</summary>
    public TtsSettings Normalize() => this with
    {
        VoiceName = (VoiceName ?? "").Trim(),
        Rate = TtsRules.NormalizeRate(Rate),
        Volume = TtsRules.NormalizeVolume(Volume),
    };
}

public static class TtsRules
{
    public const double MinRate = 0.5;
    public const double MaxRate = 2.0;
    public const double DefaultRate = 1.0;
    public const double DefaultVolume = 1.0;

    public static double NormalizeRate(double rate) =>
        double.IsFinite(rate) ? Math.Clamp(rate, MinRate, MaxRate) : DefaultRate;

    public static double NormalizeVolume(double volume) =>
        double.IsFinite(volume) ? Math.Clamp(volume, 0.0, 1.0) : DefaultVolume;

    /// <summary>朗读前把 Markdown 噪声去掉：行内标记、代码块、链接只保留文字。</summary>
    public static string ToSpeakableText(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return "";
        string text = markdown;

        // 围栏代码块整体跳过（念代码没意义）
        text = System.Text.RegularExpressions.Regex.Replace(
            text, "```[\\s\\S]*?```", "。", System.Text.RegularExpressions.RegexOptions.Multiline);

        // 行内代码/粗体/斜体标记
        text = text.Replace("`", "").Replace("**", "").Replace("__", "").Replace("*", "");

        // 标题符号与列表符号
        text = System.Text.RegularExpressions.Regex.Replace(text, "^#{1,6} *", "",
            System.Text.RegularExpressions.RegexOptions.Multiline);
        text = System.Text.RegularExpressions.Regex.Replace(text, "^ *[-*] +", "",
            System.Text.RegularExpressions.RegexOptions.Multiline);
        text = System.Text.RegularExpressions.Regex.Replace(text, "^ *> +", "",
            System.Text.RegularExpressions.RegexOptions.Multiline);

        // [文字](链接) → 文字
        text = System.Text.RegularExpressions.Regex.Replace(text, "\\[([^\\]]*)\\]\\([^)]*\\)", "$1");

        // 压缩空行
        text = System.Text.RegularExpressions.Regex.Replace(text, "\\n{2,}", "\n");
        return text.Trim();
    }
}
