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

Write-Host "Publishing OsuRender ($Configuration, win-x64 self-contained)..."
& $dotnet publish (Join-Path $repoRoot "src\OsuRender.App\OsuRender.App.csproj") `
    -c $Configuration `
    -r win-x64 `
    --self-contained true `
    -o $outDir

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

$ffmpegSrc = Join-Path $repoRoot "tools\ffmpeg\ffmpeg.exe"
$ffprobeSrc = Join-Path $repoRoot "tools\ffmpeg\ffprobe.exe"
if (Test-Path $ffmpegSrc) { Copy-Item $ffmpegSrc (Join-Path $outDir "ffmpeg.exe") -Force }
if (Test-Path $ffprobeSrc) { Copy-Item $ffprobeSrc (Join-Path $outDir "ffprobe.exe") -Force }

Write-Host "Publish complete: $outDir"
Get-ChildItem $outDir | Select-Object Name, Length
