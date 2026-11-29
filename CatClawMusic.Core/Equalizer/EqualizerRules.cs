using System.Globalization;

namespace CatClawMusic.Core.Equalizer;

/// <summary>
/// 均衡器的纯规则。只做 Windows 端实际使用的 5 段频段；预设仍以 Android/C# 同源的
/// 10 段 VLC 曲线定义，落到 5 段时按对数频率插值，避免低频三段被线性挤压。
/// </summary>
public static class EqualizerRules
{
    public static readonly int[] NativeFrequencies = { 60, 250, 1000, 4000, 12000 };
    public static readonly int[] PresetFrequencies = { 31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 };

    public const double MinGainDb = -12.0;
    public const double MaxGainDb = 12.0;

    public static readonly IReadOnlyDictionary<string, double[]> Presets =
        new Dictionary<string, double[]>(StringComparer.Ordinal)
        {
            ["flat"] = Db(0, 0, 0, 0, 0, 0, 0, 0, 0, 0),
            ["pop"] = Db(-2, 5, 7, 7, 3, 0, -2, -2, -2, -2),
            ["rock"] = Db(8, 5, -6, -3, 0, 4, 9, 11, 11, 11),
            ["jazz"] = Db(0, 0, 2, 4, 3, 0, -2, -3, -2, 0),
            ["classical"] = Db(0, 0, 0, 0, 0, 0, -7, -7, -7, -10),
            ["vocal"] = Db(-2, -1, 2, 5, 5, 3, 1, 0, -1, -2),
            ["hiphop"] = Db(6, 5, 2, 0, -2, -1, 2, 4, 5, 3),
            ["blues"] = Db(2, 3, 4, 2, 1, 0, -1, -2, -1, 0),
            ["dance"] = Db(10, 7, 2, 0, 0, -6, -7, -7, -2, -2),
            ["bass"] = Db(8, 10, 7, 4, 1, -2, -5, -7, -8, -9),
            ["electronic"] = Db(8, 6, 0, -6, -5, 0, 8, 10, 10, 9),
            ["metal"] = Db(9, 7, 0, -5, -3, 0, 7, 10, 11, 10),
            ["piano"] = Db(-1, 0, 2, 5, 4, 2, 1, -1, -1, -2),
            ["cinema"] = Db(6, 5, 3, 2, 2, 3, 4, 4, 3, 2),
            ["car"] = Db(7, 6, 4, 2, 1, 1, 2, 3, 3, 3),
        };

    public static readonly IReadOnlyList<string> PresetKeys = new[]
    {
        "custom", "rock", "jazz", "pop", "classical", "hiphop", "blues", "electronic", "metal",
    };

    private static double[] Db(params int[] values) => values.Select(v => (double)v).ToArray();

    public static string Label(int hz) => hz >= 1000
        ? (hz % 1000 == 0 ? $"{hz / 1000}kHz" : string.Create(CultureInfo.InvariantCulture, $"{hz / 1000.0:0.0}kHz"))
        : $"{hz}Hz";

    public static IReadOnlyList<string> Labels(IReadOnlyList<int> frequencies)
        => frequencies.Select(Label).ToList();

    public static double[] GainsForPreset(string key, IReadOnlyList<int> targetFrequencies)
        => Resample(Presets.GetValueOrDefault(key, Presets["flat"]), PresetFrequencies, targetFrequencies);

    public static double[] Resample(double[] srcGains, IReadOnlyList<int> srcFreqs, IReadOnlyList<int> dstFreqs)
    {
        if (srcGains.Length != srcFreqs.Count)
            throw new ArgumentException("增益与频段长度必须一致");
        var result = new double[dstFreqs.Count];
        if (srcFreqs.Count == 0) return result;
        for (int i = 0; i < dstFreqs.Count; i++)
        {
            int f = dstFreqs[i];
            if (srcFreqs.Count == 1) { result[i] = srcGains[0]; continue; }
            if (f <= srcFreqs[0]) { result[i] = srcGains[0]; continue; }
            if (f >= srcFreqs[^1]) { result[i] = srcGains[^1]; continue; }

            int j = 0;
            while (j + 1 < srcFreqs.Count && srcFreqs[j + 1] < f) j++;
            int lo = srcFreqs[j];
            int hi = j + 1 < srcFreqs.Count ? srcFreqs[j + 1] : lo;
            if (hi <= lo)
            {
                result[i] = srcGains[j];
            }
            else
            {
                double t = Math.Log(f / (double)lo) / Math.Log(hi / (double)lo);
                result[i] = srcGains[j] + t * (srcGains[j + 1] - srcGains[j]);
            }
        }
        return result;
    }

    public static double ClampGain(double db, double minDb = MinGainDb, double maxDb = MaxGainDb)
    {
        double lo = Math.Min(minDb, maxDb);
        double hi = Math.Max(minDb, maxDb);
        return Math.Clamp(db, lo, hi);
    }

    public static short ToMillibels(double db, short deviceMinMb, short deviceMaxMb)
    {
        int mb = (int)(db * 100.0);
        int lo = Math.Min(deviceMinMb, deviceMaxMb);
        int hi = Math.Max(deviceMinMb, deviceMaxMb);
        return (short)Math.Clamp(mb, lo, hi);
    }

    public static string EncodeGains(IReadOnlyList<double> gains)
        => string.Join(",", gains.Select(g =>
            g == (long)g ? ((long)g).ToString(CultureInfo.InvariantCulture)
                         : g.ToString("0.#", CultureInfo.InvariantCulture)));

    public static double[] DecodeGains(string? raw, int size)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new double[size];
        var parsed = raw.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : (double?)null)
            .Where(d => d.HasValue)
            .Select(d => d!.Value)
            .ToList();
        var result = new double[size];
        for (int i = 0; i < size; i++) result[i] = i < parsed.Count ? parsed[i] : 0.0;
        return result;
    }
}
