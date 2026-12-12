param(
    [string]$Configuration = "Release",
    [switch]$SkipAppBuild
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot

if (-not $SkipAppBuild) {
    & (Join-Path $PSScriptRoot "build.ps1") -Configuration $Configuration
}

$isccCandidates = @(
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
    (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
    (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe")
)

$iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    $cmd = Get-Command iscc.exe -ErrorAction SilentlyContinue
    if ($cmd) { $iscc = $cmd.Source }
}

if (-not $iscc) {
    throw "Inno Setup 6 (ISCC.exe) not found. Install via: winget install JRSoftware.InnoSetup --scope user"
}

$propsPath = Join-Path $repoRoot "Directory.Build.props"
[xml]$propsXml = Get-Content $propsPath
$appVersion = $propsXml.Project.PropertyGroup.Version.Trim()
if (-not $appVersion) {
    throw "Could not read <Version> from $propsPath"
}

$issPath = Join-Path $repoRoot "installer\OsuRender.iss"
Write-Host "Building installer v$appVersion with $iscc..."
& $iscc "/DMyAppVersion=$appVersion" $issPath
if ($LASTEXITCODE -ne 0) {
    throw "ISCC failed with exit code $LASTEXITCODE"
}

$setupExe = Join-Path $repoRoot "publish\OsuRender-Setup.exe"
if (-not (Test-Path $setupExe)) {
    throw "Expected installer not found at $setupExe"
}

$sizeMb = [Math]::Round((Get-Item $setupExe).Length / 1MB, 1)
Write-Host "Installer ready: $setupExe ($sizeMb MB)"

# Publish a SHA-256 checksum next to the installer so the in-app updater can verify downloads.
$checksumsPath = Join-Path (Split-Path -Parent $setupExe) "checksums.txt"
$hash = (Get-FileHash -Path $setupExe -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Path $checksumsPath -Value "$hash  OsuRender-Setup.exe" -Encoding ASCII
Write-Host "Checksums written: $checksumsPath"
