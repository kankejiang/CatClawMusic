using NAudio.Wave;

namespace CatClawMusic.WinUI.Audio;

/// <summary>
/// 运行时合成一段 24 秒 / 48kHz / 立体声的演示音频（Am–F–G–C 循环，带底鼓、踩镲、贝斯、Pad、琶音）。
/// 仓库里的测试样本都不到 1 秒，撑不起进度条和频谱，所以验证骨架自带一段。
/// </summary>
internal static class DemoSignal
{
    public const int SampleRate = 48000;
    public const int Seconds = 24;
    public const int BandCount = 32;

    private static readonly double[][] Chords =
    {
        new[] { 220.00, 261.63, 329.63 }, // Am
        new[] { 174.61, 220.00, 261.63 }, // F
        new[] { 196.00, 246.94, 293.66 }, // G
        new[] { 261.63, 329.63, 392.00 }, // C
    };

    public static string EnsureWav()
    {
        var dir = Path.Combine(Path.GetTempPath(), "CatClawMusic");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "demo-48k-float.wav");

        // 文件完整就不重算（24s * 48000 * 2ch * 4B ≈ 9.2MB）
        if (File.Exists(path) && new FileInfo(path).Length > 9_000_000) return path;

        Generate(path);
        return path;
    }

    private static void Generate(string path)
    {
        var format = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 2);
        using var writer = new WaveFileWriter(path, format);

        int frames = SampleRate * Seconds;
        var buffer = new float[SampleRate * 2]; // 每次 1 秒
        var chunk = new float[frames * 2];

        double t = 0;
        double twoPi = 2 * Math.PI;
        for (int i = 0; i < frames; i++)
        {
            int chordIdx = (int)(t / 4.0) % Chords.Length;
            var chord = Chords[chordIdx];
            double root = chord[0] / 2;

            // 120 BPM：一拍 0.5s
            double beat = t / 0.5;
            double beatFrac = beat - Math.Floor(beat);
            double halfFrac = (t / 0.25) - Math.Floor(t / 0.25);

            // 底鼓：低频正弦 + 快速衰减
            double kick = Math.Sin(twoPi * 52 * t) * Math.Exp(-beatFrac * 11) * 0.95;

            // 踩镲：噪声 + 极快衰减
            double hat = (Noise() * 2 - 1) * Math.Exp(-halfFrac * 42) * 0.11;

            // 贝斯：根音 + 二次谐波
            double bassEnv = 0.65 + 0.35 * Math.Sin(twoPi * 1.0 * t);
            double bass = (Math.Sin(twoPi * root * t) + 0.3 * Math.Sin(twoPi * root * 2 * t)) * 0.26 * bassEnv;

            // Pad：三和弦正弦，慢 LFO 呼吸
            double padEnv = 0.55 + 0.45 * Math.Sin(twoPi * 0.20 * t);
            double pad = 0;
            for (int k = 0; k < chord.Length; k++)
                pad += Math.Sin(twoPi * chord[k] * t + 0.4 * k) * 0.11 * padEnv;

            // 琶音：每 1/8 拍换音，快衰减
            double step = Math.Floor(t / 0.125);
            double stepFrac = (t / 0.125) - step;
            double arpFreq = chord[(int)(step % chord.Length)] * 2;
            double arp = Math.Sin(twoPi * arpFreq * t) * Math.Exp(-stepFrac * 7) * 0.20;

            // Pan：琶音偏右、Pad 偏左，让立体声有内容
            double left = kick * 0.9 + hat * 0.8 + bass + pad * 1.1 + arp * 0.55;
            double right = kick * 0.9 + hat * 1.0 + bass + pad * 0.9 + arp * 1.0;

            chunk[2 * i] = (float)Math.Clamp(left, -1, 1);
            chunk[2 * i + 1] = (float)Math.Clamp(right, -1, 1);
            t += 1.0 / SampleRate;
        }

        for (int offset = 0; offset < chunk.Length; offset += buffer.Length)
        {
            int count = Math.Min(buffer.Length, chunk.Length - offset);
            Array.Copy(chunk, offset, buffer, 0, count);
            writer.WriteSamples(buffer, 0, count);
        }
    }

    // 确定性噪声（线性同余），每次生成结果一致
    private static uint _seed = 0x9E3779B9;
    private static double Noise()
    {
        _seed = unchecked(_seed * 1664525 + 1013904223);
        return _seed / (double)uint.MaxValue;
    }
}
