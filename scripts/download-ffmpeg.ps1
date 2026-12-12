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

$url = "https://www.gyan.dev/ffmpeg/builds/packages/ffmpeg-9.1-essentials_build.zip"
$expectedSha256 = "b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd"
$tempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("osurender-ffmpeg-" + [System.Guid]::NewGuid().ToString("N"))
$zipPath = Join-Path $tempDir "ffmpeg-9.1-essentials_build.zip"
$extractDir = Join-Path $tempDir "extracted"

try {
    New-Item -ItemType Directory -Path $tempDir -Force | Out-Null

    Write-Host "Downloading FFmpeg 9.1 essentials from $url..."
    $prevProgress = $ProgressPreference
    $ProgressPreference = "SilentlyContinue"
    try {
        Invoke-WebRequest -Uri $url -OutFile $zipPath -UseBasicParsing
    }
    finally {
        $ProgressPreference = $prevProgress
    }

    $actualSha256 = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualSha256 -ne $expectedSha256) {
        throw "SHA-256 verification failed for $zipPath. Expected $expectedSha256, got $actualSha256."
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
