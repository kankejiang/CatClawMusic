using System.Text.RegularExpressions;
using Xunit;

namespace CatClawMusic.Tests.Architecture;

/// <summary>
/// MVVM 闸门的第二道：直接扫源码文本，不加载 WinUI 程序集。
/// 第一道是 tools/mvvm-check.ps1（构建前执行）；两道规则保持一致。
/// </summary>
public class MvvmArchitectureTests
{
    private static readonly string WinUi = Path.Combine(TestPaths.RepoRoot, "CatClawMusic.WinUI");
    private static readonly string Core = Path.Combine(TestPaths.RepoRoot, "CatClawMusic.Core");
    private static readonly string Data = Path.Combine(TestPaths.RepoRoot, "CatClawMusic.Data");

    private static readonly string[] ViewForbidden =
    {
        "CatClawMusic\\.Data",
        "Microsoft\\.Data\\.Sqlite",
        "NAudio",
        "new\\s+[A-Za-z0-9_]*ViewModel\\s*\\(",
        "DataContext\\s*=\\s*new",
    };

    private static readonly string[] ViewModelForbidden =
    {
        "Microsoft\\.UI",
        "Microsoft\\.Graphics",
        "Windows\\.UI",
        "CatClawMusic\\.Data",
        "NAudio",
        "Microsoft\\.Data\\.Sqlite",
        "System\\.Net\\.Http",
        "System\\.IO",
        "\\.Result\\b",
        "\\.Wait\\s*\\(",
        "\\[ObservableProperty\\]",
    };

    [Fact]
    public void ViewsOnlyTouchTheirOwnViewModel()
    {
        AssertNoMatches(Path.Combine(WinUi, "Views"), ViewForbidden, "MVVM001 Views 不得引用 Data/播放器/自建 VM",
            new[] { ".cs", ".xaml" });

        foreach (string pageFile in Directory.GetFiles(Path.Combine(WinUi, "Views"), "*.xaml.cs"))
        {
            string name = Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(pageFile));
            string? ownVm = ResolvePageViewModel(name);
            Assert.True(ownVm != null, $"MVVM006 {name} 找不到对应 ViewModel");
            var allowed = new HashSet<string> { ownVm! };
            if (name == "ShellWindow") allowed.Add("INavigationService");
            string code = string.Join('\n', ReadCodeLines(pageFile).Select(l => l.Text));
            foreach (Match match in Regex.Matches(code, "GetService<([A-Za-z0-9_\\.]+)>"))
            {
                string requested = match.Groups[1].Value;
                Assert.True(allowed.Contains(requested),
                    $"MVVM002 {Path.GetFileName(pageFile)} 解析了非本页服务：{requested}");
            }
        }
    }

    [Fact]
    public void ViewModelsDoNotReferenceUiOrDataImplementations()
    {
        AssertNoMatches(Path.Combine(WinUi, "ViewModels"), ViewModelForbidden,
            "MVVM003 ViewModel 不得引用 WinUI/Graphics/Data/IO");
    }

    [Fact]
    public void CoreStaysIndependent()
    {
        AssertNoMatches(Core, new[] { "CatClawMusic\\.Data", "CatClawMusic\\.WinUI", "Microsoft\\.UI" },
            "MVVM004 Core 不得依赖 Data/WinUI");
    }

    [Fact]
    public void DataDoesNotDependOnUi()
    {
        AssertNoMatches(Data, new[] { "Microsoft\\.UI", "CatClawMusic\\.WinUI", "Microsoft\\.Graphics" },
            "MVVM005 Data 不得依赖 WinUI");
    }

    [Fact]
    public void EveryPageHasExactlyOneViewModelAndIsRegistered()
    {
        string views = Path.Combine(WinUi, "Views");
        string vms = Path.Combine(WinUi, "ViewModels");
        string composition = File.ReadAllText(Path.Combine(WinUi, "CompositionRoot.cs"));

        foreach (string xaml in Directory.GetFiles(views, "*.xaml"))
        {
            string baseName = Path.GetFileNameWithoutExtension(xaml);
            if (!baseName.EndsWith("Page", StringComparison.Ordinal) && baseName != "ShellWindow") continue;
            string? expected = ResolvePageViewModel(baseName);
            Assert.True(expected != null, $"MVVM006 {baseName} 缺少对应 ViewModel（{baseName}ViewModel 或去 Page 后缀的同名 VM）");
            Assert.Contains($"AddSingleton<{expected}>", composition);
        }

        // 反向：每个 VM 都必须有页面（避免孤儿 VM）
        foreach (string vmFile in Directory.GetFiles(vms, "*ViewModel.cs"))
        {
            string vmName = Path.GetFileNameWithoutExtension(vmFile);
            string page = vmName[..^"ViewModel".Length];
            bool hasPage = page == "Shell"
                ? File.Exists(Path.Combine(views, "ShellWindow.xaml"))
                : File.Exists(Path.Combine(views, page + ".xaml")) ||
                  File.Exists(Path.Combine(views, page + "Page.xaml"));
            Assert.True(hasPage, $"MVVM007 {vmName} 没有对应页面");
        }
    }

    /// <summary>页面 → VM 命名约定：优先去掉 Page 后缀（LibraryPage→LibraryViewModel），也接受保留后缀。</summary>
    private static string? ResolvePageViewModel(string pageName)
    {
        string stem = pageName == "ShellWindow"
            ? "Shell"
            : pageName.EndsWith("Page", StringComparison.Ordinal) ? pageName[..^"Page".Length] : pageName;
        foreach (string candidate in new[] { stem + "ViewModel", pageName + "ViewModel" }.Distinct())
        {
            string file = Path.Combine(WinUi, "ViewModels", candidate + ".cs");
            if (File.Exists(file) && File.ReadAllText(file).Contains("class " + candidate, StringComparison.Ordinal))
                return candidate;
        }
        return null;
    }

    [Fact]
    public void ViewModelsAreRegisteredWithOnlyAbstractions()
    {
        string vms = Path.Combine(WinUi, "ViewModels");
        string composition = File.ReadAllText(Path.Combine(WinUi, "CompositionRoot.cs"));

        foreach (string vmFile in Directory.GetFiles(vms, "*ViewModel.cs"))
        {
            string text = File.ReadAllText(vmFile);
            string className = Path.GetFileNameWithoutExtension(vmFile);
            Assert.Contains("class " + className, text);
            Assert.Contains($"AddSingleton<{className}>", composition);

            var ctor = Regex.Match(text,
                $@"public\s+{Regex.Escape(className)}\s*\((?<params>[\s\S]*?)\)\s*(?::|\{{)",
                RegexOptions.Multiline);
            if (!ctor.Success) continue;

            foreach (string raw in ctor.Groups["params"].Value.Split(','))
            {
                string parameter = raw.Trim();
                if (parameter.Length == 0) continue;
                int lastSpace = parameter.LastIndexOf(' ');
                Assert.True(lastSpace > 0, $"MVVM008 {className} 构造参数无法解析：{parameter}");
                string type = parameter[..lastSpace].Trim();
                // 共享展示状态 VM（组合而非服务）：页面型 VM 可以包住它们，但必须已注册。
                string[] sharedStateVms = { "LibraryViewModel", "SettingsViewModel" };
                if (sharedStateVms.Contains(type))
                {
                    Assert.Contains($"AddSingleton<{type}", composition);
                    continue;
                }
                Assert.StartsWith("I", type);
                Assert.Contains($"AddSingleton<{type}", composition);
            }
        }
    }

    private static void AssertNoMatches(string directory, string[] patterns, string rule, string[]? extensions = null)
    {
        var regexes = patterns.Select(p => new Regex(p, RegexOptions.Compiled)).ToList();
        foreach (var (path, line, number) in ReadAllCodeLines(directory, extensions ?? new[] { ".cs" }))
        {
            foreach (var regex in regexes)
            {
                if (!regex.IsMatch(line)) continue;
                Assert.Fail($"{rule}：{Path.GetRelativePath(TestPaths.RepoRoot, path)}:{number} → {line.Trim()}");
            }
        }
    }

    private static IEnumerable<(string Path, string Text, int Number)> ReadAllCodeLines(string dir, string[] ext)
    {
        if (!Directory.Exists(dir)) return Enumerable.Empty<(string, string, int)>();
        return ext.SelectMany(e => Directory.GetFiles(dir, "*" + e, SearchOption.AllDirectories))
            .SelectMany(ReadCodeLines);
    }

    private static IEnumerable<(string Path, string Text, int Number)> ReadCodeLines(string file)
    {
        string[] lines = File.ReadAllLines(file);
        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].TrimStart();
            if (trimmed.StartsWith("//") || trimmed.StartsWith("*") ||
                trimmed.StartsWith("<!--") || trimmed.StartsWith("-->")) continue;
            yield return (file, lines[i], i + 1);
        }
    }
}
