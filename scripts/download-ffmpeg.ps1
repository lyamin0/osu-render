param(
    [switch]$Force
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$targetDir = Join-Path $repoRoot "tools\ffmpeg"
$ffmpegDst = Join-Path $targetDir "ffmpeg.exe"
$ffprobeDst = Join-Path $targetDir "ffprobe.exe"

if (-not $Force -and (Test-Path $ffmpegDst) -and (Test-Path $ffprobeDst)) {
    Write-Host "FFmpeg binaries already exist in $targetDir. Use -Force to re-download."
    return
}

$url = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip"
$tempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("osurender-ffmpeg-" + [System.Guid]::NewGuid().ToString("N"))
$zipPath = Join-Path $tempDir "ffmpeg-release-essentials.zip"
$extractDir = Join-Path $tempDir "extracted"

try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    New-Item -ItemType Directory -Path $tempDir -Force | Out-Null

    Write-Host "Downloading FFmpeg essentials from $url..."
    $prevProgress = $ProgressPreference
    $ProgressPreference = "SilentlyContinue"
    try {
        Invoke-WebRequest -Uri $url -OutFile $zipPath -UseBasicParsing
    }
    finally {
        $ProgressPreference = $prevProgress
    }

    Write-Host "Extracting archive..."
    Expand-Archive -Path $zipPath -DestinationPath $extractDir -Force

    $ffmpegSrc = Get-ChildItem -Path $extractDir -Filter "ffmpeg.exe" -Recurse -File | Select-Object -First 1
    $ffprobeSrc = Get-ChildItem -Path $extractDir -Filter "ffprobe.exe" -Recurse -File | Select-Object -First 1

    if (-not $ffmpegSrc -or -not $ffprobeSrc) {
        throw "Could not locate ffmpeg.exe and ffprobe.exe inside the downloaded archive."
    }

    New-Item -ItemType Directory -Path $targetDir -Force | Out-Null
    Copy-Item $ffmpegSrc.FullName $ffmpegDst -Force
    Copy-Item $ffprobeSrc.FullName $ffprobeDst -Force

    Write-Host "Installed FFmpeg binaries to $targetDir"
    Get-ChildItem $targetDir -Filter "*.exe" | Select-Object Name, Length
}
finally {
    if (Test-Path $tempDir) {
        Remove-Item $tempDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
