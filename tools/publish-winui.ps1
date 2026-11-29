param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64',
    [switch]$SkipZip,
    [switch]$SkipInstaller
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'CatClawMusic.WinUI\CatClawMusic.WinUI.csproj'
$outDir = Join-Path $root "artifacts\$Runtime"
$zipPath = Join-Path $root "artifacts\CatClawMusic-$Runtime.zip"

Write-Host "Publishing CatClawMusic.WinUI ($Runtime, self-contained) ..."
if (Test-Path $outDir) { Remove-Item $outDir -Recurse -Force }
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

dotnet publish $project -c Release -r $Runtime --self-contained true `
    -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true `
    -p:PublishReadyToRun=false -o $outDir

if (-not $SkipZip) {
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    Compress-Archive -Path (Join-Path $outDir '*') -DestinationPath $zipPath -CompressionLevel Optimal
    Write-Host "Portable zip: $zipPath"
}

if (-not $SkipInstaller) {
    $iscc = Get-Command iscc.exe -ErrorAction SilentlyContinue
    if ($null -eq $iscc) {
        $candidates = @(
            "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
            "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
        ) | Where-Object { Test-Path $_ }
        if ($candidates.Count -gt 0) { $iscc = Get-Item $candidates[0] }
    }
    if ($null -ne $iscc) {
        $iss = Join-Path $root 'installer\CatClawMusic.iss'
        & $iscc.Source $iss
        Write-Host "Installer built under installer\Output"
    }
    else {
        Write-Host "Inno Setup 6 not found; skipped .exe installer. Portable zip is still available."
    }
}
