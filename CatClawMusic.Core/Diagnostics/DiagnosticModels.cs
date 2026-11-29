using System.Text.RegularExpressions;

namespace CatClawMusic.Core.Diagnostics;

public enum DiagnosticLevel
{
    Debug = 0,
    Info = 1,
    Warn = 2,
    Error = 3,
}

public sealed record DiagnosticEntry(DateTimeOffset Time, DiagnosticLevel Level, string Tag, string Message);

public interface IDiagnosticService
{
    string LogDirectory { get; }
    void Log(DiagnosticLevel level, string tag, string message);
    Task<string?> ExportAsync(CancellationToken ct = default);
}

public static class DiagnosticLogRules
{
    private static readonly Regex SecretPattern = new(
        @"(sk-[A-Za-z0-9_-]{8,}|Bearer\s+[A-Za-z0-9._-]+|(?:Cookie|Authorization)\s*[:=]\s*[^\r\n]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string Sanitize(string text) => SecretPattern.Replace(text, m =>
    {
        string token = m.Value;
        if (token.StartsWith("sk-", StringComparison.OrdinalIgnoreCase)) return "sk-***";
        if (token.StartsWith("Bearer", StringComparison.OrdinalIgnoreCase)) return "Bearer ***";
        int sep = token.IndexOfAny(new[] { ':', '=' });
        return sep >= 0 ? token[..sep] + ": ***" : "***";
    });

    public static string Format(DiagnosticEntry entry) =>
        $"{entry.Time:yyyy-MM-dd HH:mm:ss.fff} [{entry.Level.ToString().ToUpperInvariant()}] [{entry.Tag}] {Sanitize(entry.Message)}";

    public static string FileName(DateTimeOffset time) => $"catclaw-{time:yyyyMMdd}.log";
}

public static class CrashReportRules
{
    public static string Build(Exception exception, string? context = null)
    {
        string head = $"{exception.GetType().Name}: {exception.Message}";
        string stack = exception.StackTrace ?? "(no stack)";
        return DiagnosticLogRules.Sanitize(
            (context is null ? "" : context + "\n") + head + "\n" + stack);
    }
}
