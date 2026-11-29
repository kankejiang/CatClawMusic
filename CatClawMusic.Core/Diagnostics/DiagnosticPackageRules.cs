using System.Text;

namespace CatClawMusic.Core.Diagnostics;

/// <summary>
/// 诊断包里的「系统摘要」数据。字段全部由调用方传入（Data 层读程序集/环境），
/// Core 只负责排版 —— 纯函数才能把格式钉进测试，也方便桌面/移动两端对齐。
/// </summary>
public sealed record DiagnosticSystemInfo(
    string AppVersion = "",
    string RuntimeVersion = "",
    string OsDescription = "",
    string Architecture = "",
    int ProcessorCount = 0,
    long MemoryBytes = 0,
    DateTimeOffset? StartedAt = null,
    DateTimeOffset? GeneratedAt = null,
    string? MachineName = null);

/// <summary>待收集的一个日志文件（<see cref="Text"/> 为 null 表示文件不存在/读不到）。</summary>
public sealed record DiagnosticFileCandidate(
    string Name,
    string? Text,
    long SizeBytes = 0,
    DateTimeOffset? ModifiedAt = null);

/// <summary>通过上限裁剪后实际要写进 zip 的条目。</summary>
public sealed record DiagnosticSelectedFile(
    string Name,
    string Text,
    long OriginalBytes,
    bool Truncated);

/// <summary>收集结果：要写进包的文件 + 被跳过的文件（附原因，供清单展示）。</summary>
public sealed record DiagnosticFileSelection(
    IReadOnlyList<DiagnosticSelectedFile> Files,
    IReadOnlyList<string> Skipped);

/// <summary>清单里的一行条目。</summary>
public sealed record DiagnosticPackageItem(
    string EntryName,
    long SizeBytes,
    bool Truncated = false);

/// <summary>
/// 诊断包导出的纯规则（对齐 Android <c>RollingLogFile</c> / <c>DiagnosticPackage</c> 的语义）：
/// 包文件名、轮转命名、大小/条数上限裁剪、系统摘要与清单排版。全部可单测，不碰文件系统与环境。
/// </summary>
public static class DiagnosticPackageRules
{
    /// <summary>包文件名前缀（<c>diagnostics-yyyyMMdd-HHmmss.zip</c>）。</summary>
    public const string PackagePrefix = "diagnostics";

    public const string SystemInfoFileName = "system-info.txt";

    public const string ManifestFileName = "diagnostics-manifest.txt";

    /// <summary>WinUI 崩溃处理写的最近一次崩溃日志（<c>%TEMP%\CatClawMusic\last-crash.log</c>）。</summary>
    public const string CrashFileName = "last-crash.log";

    /// <summary>WinUI 启动追踪日志（<c>%TEMP%\CatClawMusic\trace.log</c>）。</summary>
    public const string TraceFileName = "trace.log";

    /// <summary>单个文件上限：5 MB（超出截断并标注）。</summary>
    public const int MaxSingleFileBytes = 5 * 1024 * 1024;

    /// <summary>包内日志总大小上限：50 MB。</summary>
    public const long MaxTotalBytes = 50L * 1024 * 1024;

    /// <summary>最多收集的日志文件条数（防日志目录被塞满时导出巨量小文件）。</summary>
    public const int MaxCollectedFiles = 20;

    /// <summary>轮转最多保留的份数（<c>trace.1.log</c> ~ <c>trace.3.log</c>）。</summary>
    public const int MaxRotationFiles = 3;

    /// <summary>截断标记（追加在文本末尾）。</summary>
    public const string TruncatedMarker = "\n…[已截断]";

    /// <summary>清单里表示「没有这个文件」的标记。</summary>
    public const string MissingMarker = "（无）";

    /// <summary>清单里表示字段缺失的标记。</summary>
    public const string UnknownMarker = "（未知）";

    /// <summary>
    /// 包文件名：<c>diagnostics-yyyyMMdd-HHmmss.zip</c>。
    /// 时间由调用方传入（Core 不读系统时钟），便于测试与跨端一致。
    /// </summary>
    public static string PackageFileName(DateTimeOffset time) =>
        $"{PackagePrefix}-{time:yyyyMMdd-HHmmss}.zip";

    /// <summary>
    /// 轮转文件名：<c>trace.log</c> + 1 → <c>trace.1.log</c>；
    /// 无扩展名 <c>trace</c> + 2 → <c>trace.2</c>；<paramref name="index"/> ≤ 0 时返回原名。
    /// </summary>
    public static string RotatedFileName(string fileName, int index)
    {
        if (string.IsNullOrEmpty(fileName) || index <= 0) return fileName ?? "";
        string extension = Path.GetExtension(fileName);
        string stem = extension.Length > 0 ? fileName[..^extension.Length] : fileName;
        return $"{stem}.{index}{extension}";
    }

    /// <summary>
    /// 需要尝试收集的轮转文件名单（1..<paramref name="maxFiles"/>，不含当前文件本身）。
    /// </summary>
    public static IReadOnlyList<string> RotationCandidates(string fileName, int maxFiles = MaxRotationFiles)
    {
        var names = new List<string>();
        if (string.IsNullOrEmpty(fileName) || maxFiles <= 0) return names;
        for (int i = 1; i <= maxFiles; i++) names.Add(RotatedFileName(fileName, i));
        return names;
    }

    /// <summary>当前文件是否该轮转：达到（≥）上限即轮转；上限非正时不轮转。</summary>
    public static bool ShouldRotate(long currentBytes, long limitBytes = MaxSingleFileBytes) =>
        limitBytes > 0 && currentBytes >= limitBytes;

    /// <summary>UTF-8 字节数（日志按字节计上限，中文按 3 字节）。</summary>
    public static long ByteCount(string? text) =>
        string.IsNullOrEmpty(text) ? 0 : Encoding.UTF8.GetByteCount(text);

    /// <summary>
    /// 按 UTF-8 字节上限截断文本，追加 <see cref="TruncatedMarker"/>；不会把代理对切一半。
    /// 未超限时原样返回。
    /// </summary>
    public static string TruncateToBytes(string text, int maxBytes)
    {
        if (string.IsNullOrEmpty(text) || maxBytes <= 0) return "";
        if (Encoding.UTF8.GetByteCount(text) <= maxBytes) return text;

        int used = 0;
        int cut = 0;
        while (cut < text.Length)
        {
            int length = 1;
            if (char.IsHighSurrogate(text[cut]) &&
                cut + 1 < text.Length &&
                char.IsLowSurrogate(text[cut + 1]))
            {
                length = 2;
            }
            int bytes = Encoding.UTF8.GetByteCount(text.AsSpan(cut, length));
            if (used + bytes > maxBytes) break;
            used += bytes;
            cut += length;
        }
        return text[..cut] + TruncatedMarker;
    }

    /// <summary>
    /// 按上限裁剪待收集文件：先做单文件截断（5 MB），再按总大小（50 MB）与条数（20）过滤。
    /// - 顺序保持传入顺序（调用方决定优先级）；
    /// - 同名条目只保留第一个；
    /// - 总大小超限时跳过该文件但继续尝试后面的小文件（不能因为一个大日志就不给其它日志）；
    /// - 缺失文件（<see cref="DiagnosticFileCandidate.Text"/> 为 null）不进结果，交给清单标「无」。
    /// </summary>
    public static DiagnosticFileSelection SelectFiles(
        IEnumerable<DiagnosticFileCandidate>? candidates,
        int maxSingleBytes = MaxSingleFileBytes,
        long maxTotalBytes = MaxTotalBytes,
        int maxFiles = MaxCollectedFiles)
    {
        var files = new List<DiagnosticSelectedFile>();
        var skipped = new List<string>();
        if (candidates is null) return new DiagnosticFileSelection(files, skipped);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        int singleLimit = maxSingleBytes > 0 ? maxSingleBytes : MaxSingleFileBytes;
        long totalLimit = maxTotalBytes > 0 ? maxTotalBytes : MaxTotalBytes;
        int fileLimit = maxFiles > 0 ? maxFiles : MaxCollectedFiles;

        foreach (DiagnosticFileCandidate candidate in candidates)
        {
            if (candidate is null || string.IsNullOrEmpty(candidate.Name)) continue;
            if (!seen.Add(candidate.Name)) continue;

            if (string.IsNullOrEmpty(candidate.Text))
            {
                // 缺失/读不到：清单里另行标注，不作为条目
                continue;
            }

            if (files.Count >= fileLimit)
            {
                skipped.Add($"{candidate.Name}（超过条目数上限）");
                continue;
            }

            long originalBytes = ByteCount(candidate.Text);
            bool truncated = originalBytes > singleLimit;
            string text = truncated ? TruncateToBytes(candidate.Text, singleLimit) : candidate.Text;
            long bytes = ByteCount(text);

            if (total + bytes > totalLimit)
            {
                skipped.Add($"{candidate.Name}（超过总大小上限）");
                continue;
            }

            total += bytes;
            files.Add(new DiagnosticSelectedFile(candidate.Name, text, originalBytes, truncated));
        }

        return new DiagnosticFileSelection(files, skipped);
    }

    /// <summary>人类可读的字节数（<c>512 B</c>/<c>1.5 KB</c>/<c>12.0 MB</c>/<c>1.2 GB</c>）。</summary>
    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) bytes = 0;
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:0.0} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb:0.0} MB";
        return $"{mb / 1024.0:0.0} GB";
    }

    /// <summary>
    /// 系统摘要文本（固定格式，逐行 <c>键: 值</c>）。缺失字段写「（未知）」，不抛。
    /// </summary>
    public static string BuildSystemInfo(DiagnosticSystemInfo? info)
    {
        DiagnosticSystemInfo value = info ?? new DiagnosticSystemInfo();
        var builder = new StringBuilder(512);
        builder.AppendLine("CatClawMusic Windows 诊断信息");
        builder.Append("生成时间: ").AppendLine(FormatTime(value.GeneratedAt));
        builder.Append("应用版本: ").AppendLine(OrUnknown(value.AppVersion));
        builder.Append("运行时: ").AppendLine(OrUnknown(value.RuntimeVersion));
        builder.Append("操作系统: ").AppendLine(OrUnknown(value.OsDescription));
        builder.Append("架构: ").AppendLine(OrUnknown(value.Architecture));
        builder.Append("处理器数量: ").AppendLine(value.ProcessorCount > 0
            ? value.ProcessorCount.ToString()
            : UnknownMarker);
        builder.Append("可用内存: ").AppendLine(value.MemoryBytes > 0
            ? FormatBytes(value.MemoryBytes)
            : UnknownMarker);
        builder.Append("启动时间: ").AppendLine(FormatTime(value.StartedAt));
        builder.Append("计算机名: ").AppendLine(OrUnknown(value.MachineName));
        return builder.ToString();
    }

    /// <summary>
    /// 包清单文本：条目（含大小、是否截断）、缺失文件（标"（无）"）、跳过文件（附原因）。
    /// 固定格式，便于用户/开发者直接看，也便于测试断言。
    /// </summary>
    public static string BuildManifest(
        IReadOnlyList<DiagnosticPackageItem>? items,
        IReadOnlyList<string>? missingEntries = null,
        IReadOnlyList<string>? skippedEntries = null,
        string appVersion = "",
        DateTimeOffset? generatedAt = null)
    {
        var builder = new StringBuilder(512);
        builder.AppendLine("CatClawMusic 诊断包清单");
        builder.Append("生成时间: ").AppendLine(FormatTime(generatedAt));
        builder.Append("应用版本: ").AppendLine(OrUnknown(appVersion));
        builder.AppendLine("条目:");

        if (items is { Count: > 0 })
        {
            foreach (DiagnosticPackageItem item in items)
            {
                StringBuilder line = builder.Append("- ").Append(item.EntryName)
                    .Append(" (").Append(FormatBytes(item.SizeBytes)).Append(')');
                if (item.Truncated) line.Append(" [已截断]");
                builder.AppendLine(line.ToString());
            }
        }
        else
        {
            builder.AppendLine("- （无日志条目）");
        }

        if (missingEntries is { Count: > 0 })
        {
            foreach (string name in missingEntries)
            {
                builder.Append("- ").Append(name).Append(' ').AppendLine(MissingMarker);
            }
        }

        if (skippedEntries is { Count: > 0 })
        {
            builder.AppendLine("跳过:");
            foreach (string name in skippedEntries) builder.Append("- ").AppendLine(name);
        }
        return builder.ToString();
    }

    private static string FormatTime(DateTimeOffset? time) =>
        time is null ? UnknownMarker : time.Value.ToString("yyyy-MM-dd HH:mm:ss zzz");

    private static string OrUnknown(string? value) =>
        string.IsNullOrWhiteSpace(value) ? UnknownMarker : value.Trim();
}
