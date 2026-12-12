param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot

$dotnet = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) {
    $dotnet = "dotnet"
}

$outDir = Join-Path $repoRoot "publish\OsuRender"
if (Test-Path $outDir) {
    Remove-Item $outDir -Recurse -Force
}

$ffmpegSrc = Join-Path $repoRoot "tools\ffmpeg\ffmpeg.exe"
if (-not (Test-Path $ffmpegSrc)) {
    throw "Required FFmpeg binary not found at $ffmpegSrc. Run scripts\download-ffmpeg.ps1 first."
}

Write-Host "Publishing OsuRender ($Configuration, win-x64 self-contained, ReadyToRun)..."
& $dotnet publish (Join-Path $repoRoot "src\OsuRender.App\OsuRender.App.csproj") `
    -c $Configuration `
    -r win-x64 `
    --self-contained true `
    -p:PublishReadyToRun=true `
    -p:DebugType=none `
    -o $outDir

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

Copy-Item $ffmpegSrc (Join-Path $outDir "ffmpeg.exe") -Force

Write-Host "Publish complete: $outDir"
Get-ChildItem $outDir | Select-Object Name, Length
