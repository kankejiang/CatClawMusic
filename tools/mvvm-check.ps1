#requires -Version 7.0
<#
.SYNOPSIS
    CatClawMusic Windows 端的 MVVM 第一道闸门。
.DESCRIPTION
    在 WinUI 工程构建前扫描源码，规则与 CatClawMusic.Tests/Architecture/MvvmArchitectureTests.cs 保持一致：
      MVVM001  Views 不得引用 Data / SQLite / NAudio / HttpClient / 自建 ViewModel
      MVVM002  页面只能从组合根解析自己的 ViewModel
      MVVM003  ViewModel 不得引用 WinUI / Graphics / Data / IO / HttpClient，也不得阻塞等待
      MVVM004  Core 不得依赖 Data / WinUI
      MVVM005  Data 不得依赖 WinUI
      MVVM006  每个 Page 必须有对应 ViewModel，且已在 CompositionRoot 注册
    命中任何一条都以非零退出，构建随之中止。应急可用 -p:SkipMvvmGate=true 跳过。
#>

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$winUi = Join-Path $repoRoot 'CatClawMusic.WinUI'
$core = Join-Path $repoRoot 'CatClawMusic.Core'
$data = Join-Path $repoRoot 'CatClawMusic.Data'

$violations = [System.Collections.Generic.List[string]]::new()

function Add-Violation {
    param([string]$Rule, [string]$Path, [int]$Line, [string]$Text)
    $relative = [System.IO.Path]::GetRelativePath($repoRoot, $Path)
    $violations.Add("$Rule $relative`:$Line → $($Text.Trim())")
}

function Test-CommentLine {
    param([string]$Text)
    $trimmed = $Text.TrimStart()
    return $trimmed.StartsWith('//') -or $trimmed.StartsWith('*') -or
        $trimmed.StartsWith('<!--') -or $trimmed.StartsWith('-->')
}

function Invoke-Scan {
    param(
        [string]$Directory,
        [string[]]$Extensions,
        [string[]]$Patterns,
        [string]$Rule
    )
    if (-not (Test-Path -LiteralPath $Directory)) { return }
    $regexes = foreach ($pattern in $Patterns) { [regex]::new($pattern, 'Compiled') }
    Get-ChildItem -LiteralPath $Directory -Recurse -File |
        Where-Object { $Extensions -contains $_.Extension } |
        ForEach-Object {
            $path = $_.FullName
            $lines = [System.IO.File]::ReadAllLines($path)
            for ($i = 0; $i -lt $lines.Length; $i++) {
                if (Test-CommentLine $lines[$i]) { continue }
                foreach ($regex in $regexes) {
                    if ($regex.IsMatch($lines[$i])) {
                        Add-Violation -Rule $Rule -Path $path -Line ($i + 1) -Text $lines[$i]
                    }
                }
            }
        }
}

# ---- MVVM001 / 002：View 只允许碰自己的 VM ----
Invoke-Scan -Directory (Join-Path $winUi 'Views') -Extensions @('.cs', '.xaml') -Rule 'MVVM001' -Patterns @(
    'CatClawMusic\.Data',
    'Microsoft\.Data\.Sqlite',
    'NAudio',
    'System\.Net\.Http',
    'new\s+[A-Za-z0-9_]*ViewModel\s*\(',
    'DataContext\s*=\s*new'
)

$viewsDir = Join-Path $winUi 'Views'
$vmsDir = Join-Path $winUi 'ViewModels'
$compositionPath = Join-Path $winUi 'CompositionRoot.cs'
$composition = if (Test-Path -LiteralPath $compositionPath) {
    [System.IO.File]::ReadAllText($compositionPath)
} else { '' }

function Get-OwnViewModelNames {
    param([string]$PageName)
    $stem = if ($PageName -eq 'ShellWindow') { 'Shell' }
        elseif ($PageName.EndsWith('Page')) { $PageName.Substring(0, $PageName.Length - 4) }
        else { $PageName }
    $candidates = @("${stem}ViewModel", "${PageName}ViewModel") | Select-Object -Unique
    $found = foreach ($candidate in $candidates) {
        $file = Join-Path $vmsDir ($candidate + '.cs')
        if ((Test-Path -LiteralPath $file) -and
            ([System.IO.File]::ReadAllText($file).Contains("class $candidate", [System.StringComparison]::Ordinal))) {
            $candidate
        }
    }
    return @($found)
}

Get-ChildItem -LiteralPath $viewsDir -Filter '*.xaml.cs' -File | ForEach-Object {
    $pageName = $_.Name -replace '\.xaml\.cs$', ''
    $ownVms = @(Get-OwnViewModelNames -PageName $pageName)
    if ($ownVms.Count -eq 0) {
        Add-Violation -Rule 'MVVM006' -Path $_.FullName -Line 1 -Text "$pageName 缺少对应 ViewModel"
        return
    }
    $lines = [System.IO.File]::ReadAllLines($_.FullName)
    for ($i = 0; $i -lt $lines.Length; $i++) {
        if (Test-CommentLine $lines[$i]) { continue }
        foreach ($match in [regex]::Matches($lines[$i], 'GetService<([A-Za-z0-9_\.]+)>')) {
            $requested = $match.Groups[1].Value
            $allowed = $ownVms.Contains($requested) -or ($pageName -eq 'ShellWindow' -and $requested -eq 'INavigationService')
            if (-not $allowed) {
                Add-Violation -Rule 'MVVM002' -Path $_.FullName -Line ($i + 1) -Text "解析了非本页服务：$requested"
            }
        }
    }
}

# ---- MVVM003：ViewModel 不依赖任何 UI / 实现层，也不阻塞 ----
Invoke-Scan -Directory $vmsDir -Extensions @('.cs') -Rule 'MVVM003' -Patterns @(
    'Microsoft\.UI',
    'Microsoft\.Graphics',
    'Windows\.UI',
    'CatClawMusic\.Data',
    'NAudio',
    'Microsoft\.Data\.Sqlite',
    'System\.Net\.Http',
    'System\.IO',
    '\.Result\b',
    '\.Wait\s*\(',
    '\[ObservableProperty\]'
)

# ---- MVVM004：Core 纯领域层 ----
Invoke-Scan -Directory $core -Extensions @('.cs') -Rule 'MVVM004' -Patterns @(
    'CatClawMusic\.Data',
    'CatClawMusic\.WinUI',
    'Microsoft\.UI'
)

# ---- MVVM005：Data 不反向依赖 UI ----
Invoke-Scan -Directory $data -Extensions @('.cs') -Rule 'MVVM005' -Patterns @(
    'Microsoft\.UI',
    'Microsoft\.Graphics',
    'CatClawMusic\.WinUI'
)

# ---- MVVM006：Page ↔ VM 一对一，且 VM 必须在组合根注册 ----
Get-ChildItem -LiteralPath $viewsDir -Filter '*.xaml' -File | ForEach-Object {
    $pageName = $_.BaseName
    if (-not $pageName.EndsWith('Page') -and $pageName -ne 'ShellWindow') { return }
    $ownVms = @(Get-OwnViewModelNames -PageName $pageName)
    if ($ownVms.Count -eq 0) { return } # 上面 MVVM006 已记录
    foreach ($vm in $ownVms) {
        if ($composition -notmatch [regex]::Escape("AddSingleton<$vm>")) {
            Add-Violation -Rule 'MVVM006' -Path $_.FullName -Line 1 -Text "$vm 未在 CompositionRoot 注册"
        }
    }
}

if ($violations.Count -gt 0) {
    Write-Output "MVVM gate FAILED ($($violations.Count) violation(s)):"
    $violations | ForEach-Object { Write-Output "  $_" }
    exit 1
}

Write-Output 'MVVM gate passed: Views → ViewModels → Core.Abstractions, Data implements Core.'
exit 0
