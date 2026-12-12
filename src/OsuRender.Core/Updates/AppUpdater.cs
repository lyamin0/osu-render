using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OsuRender.Core.Settings;

namespace OsuRender.Core.Updates;

public sealed record UpdateInfo(
    string VersionTag,
    Version Version,
    string HtmlUrl,
    string ReleaseNotes,
    string AssetDownloadUrl,
    long AssetSizeBytes,
    string ChecksumDownloadUrl = "");

public static class AppUpdater
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/lyamin0/osu-render/releases/latest";
    public const string InstallerAssetName = "OsuRender-Setup.exe";
    public const string ChecksumsAssetName = "checksums.txt";
    private const int ReadInactivityTimeoutMs = 30000;

    private static readonly HashSet<string> AllowedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com"
    };

    private static readonly HttpClient CheckHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    private static readonly HttpClient DownloadHttpClient = new()
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    public static bool IsAllowedGitHubUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
        if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        return AllowedHosts.Contains(uri.Host);
    }

    public static Version? ParseVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        string s = raw.Trim();
        if (s.StartsWith('v') || s.StartsWith('V'))
            s = s[1..];

        int suffixIdx = s.IndexOfAny(new[] { '-', '+' });
        if (suffixIdx >= 0)
            s = s[..suffixIdx];

        if (!Version.TryParse(s, out var parsed))
            return null;

        int build = parsed.Build < 0 ? 0 : parsed.Build;
        return new Version(parsed.Major, parsed.Minor, build);
    }

    private static bool TryParseSemVer(string? raw, out Version core, out string? preRelease)
    {
        core = new Version(0, 0, 0);
        preRelease = null;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string s = raw.Trim();
        if (s.StartsWith('v') || s.StartsWith('V'))
            s = s[1..];

        int plusIdx = s.IndexOf('+');
        if (plusIdx >= 0)
            s = s[..plusIdx];

        int dashIdx = s.IndexOf('-');
        if (dashIdx >= 0)
        {
            preRelease = s[(dashIdx + 1)..];
            if (string.IsNullOrEmpty(preRelease)) preRelease = null;
            s = s[..dashIdx];
        }

        if (!Version.TryParse(s, out var parsed))
            return false;

        core = new Version(parsed.Major, parsed.Minor, parsed.Build < 0 ? 0 : parsed.Build);
        return true;
    }

    private static int CompareSemVer(Version aCore, string? aPre, Version bCore, string? bPre)
    {
        int coreCmp = aCore.CompareTo(bCore);
        if (coreCmp != 0) return coreCmp;

        if (aPre == null && bPre == null) return 0;
        if (aPre == null) return 1;  // Release > prerelease
        if (bPre == null) return -1; // Prerelease < release

        var pa = aPre.Split('.');
        var pb = bPre.Split('.');
        int len = Math.Max(pa.Length, pb.Length);
        for (int i = 0; i < len; i++)
        {
            if (i >= pa.Length) return -1;
            if (i >= pb.Length) return 1;

            bool na = int.TryParse(pa[i], out int va);
            bool nb = int.TryParse(pb[i], out int vb);
            if (na && nb)
            {
                int cmp = va.CompareTo(vb);
                if (cmp != 0) return cmp;
            }
            else if (na != nb)
            {
                return na ? -1 : 1; // Numeric < non-numeric per SemVer 2.0.0
            }
            else
            {
                int cmp = string.CompareOrdinal(pa[i], pb[i]);
                if (cmp != 0) return cmp;
            }
        }
        return 0;
    }

    public static bool IsNewerVersion(string currentVersion, string latestTag)
    {
        if (!TryParseSemVer(currentVersion, out var curCore, out var curPre))
            return false;
        if (!TryParseSemVer(latestTag, out var latCore, out var latPre))
            return false;

        return CompareSemVer(latCore, latPre, curCore, curPre) > 0;
    }

    public static string? ParseSha256FromChecksums(string checksumsText, string targetAssetName = InstallerAssetName)
    {
        if (string.IsNullOrWhiteSpace(checksumsText)) return null;
        foreach (var rawLine in checksumsText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;

            // Format: "<64-hex>  OsuRender-Setup.exe" or "<64-hex> *OsuRender-Setup.exe" or "SHA256 (OsuRender-Setup.exe) = <64-hex>"
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && IsHexSha256(parts[0]))
            {
                string fname = parts[^1].TrimStart('*');
                if (fname.Equals(targetAssetName, StringComparison.OrdinalIgnoreCase) ||
                    Path.GetFileName(fname).Equals(targetAssetName, StringComparison.OrdinalIgnoreCase))
                {
                    return parts[0].ToLowerInvariant();
                }
            }
            else if (parts.Length >= 3 && IsHexSha256(parts[^1]) && line.Contains(targetAssetName, StringComparison.OrdinalIgnoreCase))
            {
                return parts[^1].ToLowerInvariant();
            }
        }
        return null;
    }

    private static bool IsHexSha256(string s)
    {
        if (s.Length != 64) return false;
        foreach (char c in s)
        {
            if (!Uri.IsHexDigit(c)) return false;
        }
        return true;
    }

    public static UpdateInfo? ParseLatestReleaseJson(string json, string currentVersion)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            if (root.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == JsonValueKind.True)
                return null;
            if (root.TryGetProperty("prerelease", out var preProp) && preProp.ValueKind == JsonValueKind.True)
                return null;

            if (!root.TryGetProperty("tag_name", out var tagProp) || tagProp.ValueKind != JsonValueKind.String)
                return null;

            string? tagName = tagProp.GetString();
            if (string.IsNullOrWhiteSpace(tagName))
                return null;

            Version? latestVersion = ParseVersion(tagName);
            if (latestVersion == null || !IsNewerVersion(currentVersion, tagName))
                return null;

            string htmlUrl = root.TryGetProperty("html_url", out var urlProp) && urlProp.ValueKind == JsonValueKind.String
                ? urlProp.GetString() ?? string.Empty
                : string.Empty;
            if (!string.IsNullOrEmpty(htmlUrl) && !IsAllowedGitHubUrl(htmlUrl))
                htmlUrl = string.Empty;

            string releaseNotes = root.TryGetProperty("body", out var bodyProp) && bodyProp.ValueKind == JsonValueKind.String
                ? bodyProp.GetString() ?? string.Empty
                : string.Empty;

            if (!root.TryGetProperty("assets", out var assetsProp) || assetsProp.ValueKind != JsonValueKind.Array)
                return null;

            string? installerUrl = null;
            long installerSize = 0;
            string? checksumUrl = null;

            foreach (var asset in assetsProp.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object)
                    continue;

                if (!asset.TryGetProperty("name", out var nameProp) || nameProp.ValueKind != JsonValueKind.String)
                    continue;
                if (!asset.TryGetProperty("browser_download_url", out var dlProp) || dlProp.ValueKind != JsonValueKind.String)
                    continue;

                string? assetName = nameProp.GetString();
                string? dlUrl = dlProp.GetString();
                if (string.IsNullOrWhiteSpace(assetName) || !IsAllowedGitHubUrl(dlUrl))
                    continue;

                if (InstallerAssetName.Equals(assetName, StringComparison.OrdinalIgnoreCase))
                {
                    installerUrl = dlUrl;
                    if (asset.TryGetProperty("size", out var sizeProp) && sizeProp.TryGetInt64(out long parsedSize))
                        installerSize = parsedSize;
                }
                else if (ChecksumsAssetName.Equals(assetName, StringComparison.OrdinalIgnoreCase))
                {
                    checksumUrl = dlUrl;
                }
            }

            if (string.IsNullOrWhiteSpace(installerUrl))
                return null;

            // checksums.txt is optional: older releases (and releases published before the
            // checksum step was added) only ship the installer. Such updates are still offered;
            // DownloadInstallerAsync falls back to size + PE-header validation in that case.
            return new UpdateInfo(tagName, latestVersion, htmlUrl, releaseNotes, installerUrl, installerSize, checksumUrl ?? string.Empty);
        }
        catch
        {
            return null;
        }
    }

    public static async Task<UpdateInfo?> CheckForUpdateAsync(string currentVersion, CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
            string uaVer = string.IsNullOrWhiteSpace(currentVersion) ? "0.0.0" : currentVersion.Trim();
            req.Headers.TryAddWithoutValidation("User-Agent", $"OsuRender/{uaVer}");
            req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");

            using var resp = await CheckHttpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return null;

            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseLatestReleaseJson(json, currentVersion);
        }
        catch
        {
            return null;
        }
    }

    public static async Task<string> DownloadInstallerAsync(
        UpdateInfo info,
        IProgress<(long Downloaded, long Total)>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (!IsAllowedGitHubUrl(info.AssetDownloadUrl))
            throw new ArgumentException("AssetDownloadUrl must be a valid HTTPS GitHub URL.", nameof(info));
        bool hasChecksum = !string.IsNullOrWhiteSpace(info.ChecksumDownloadUrl);
        if (hasChecksum && !IsAllowedGitHubUrl(info.ChecksumDownloadUrl))
            throw new ArgumentException("ChecksumDownloadUrl must be a valid HTTPS GitHub URL.", nameof(info));

        // 1. Fetch and parse expected SHA-256 from checksums.txt first (when the release ships one)
        string? expectedSha256 = null;
        if (hasChecksum)
        {
            using var csReq = new HttpRequestMessage(HttpMethod.Get, info.ChecksumDownloadUrl);
            csReq.Headers.TryAddWithoutValidation("User-Agent", "OsuRender");
            using var csResp = await CheckHttpClient.SendAsync(csReq, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            csResp.EnsureSuccessStatusCode();
            string checksumsText = await csResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            expectedSha256 = ParseSha256FromChecksums(checksumsText, InstallerAssetName);
            if (string.IsNullOrEmpty(expectedSha256))
                throw new InvalidDataException($"Release {ChecksumsAssetName} does not contain a valid SHA-256 for {InstallerAssetName}.");
        }

        // 2. Store downloaded installer inside a private per-attempt directory under %LOCALAPPDATA%\OsuRender\Updates\<guid>
        string sanitizedTag = SanitizeTagForFileName(info.VersionTag);
        string updateDir = Path.Combine(AppSettings.AppDataDirectory, "Updates", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(updateDir);
        string finalPath = Path.Combine(updateDir, $"OsuRender-Setup-{sanitizedTag}.exe");
        string partPath = finalPath + ".part";

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, info.AssetDownloadUrl);
            req.Headers.TryAddWithoutValidation("User-Agent", "OsuRender");

            using var resp = await DownloadHttpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            long total = resp.Content.Headers.ContentLength ?? info.AssetSizeBytes;
            long downloaded = 0;
            progress?.Report((0, total));

            await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (var dst = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buffer = new byte[81920];
                while (true)
                {
                    using var chunkTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    chunkTimeoutCts.CancelAfter(ReadInactivityTimeoutMs);
                    int read = await src.ReadAsync(buffer, chunkTimeoutCts.Token).ConfigureAwait(false);
                    if (read <= 0) break;

                    await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    downloaded += read;
                    progress?.Report((downloaded, total));
                }
                await dst.FlushAsync(ct).ConfigureAwait(false);
            }

            if (downloaded <= 0 || (total > 0 && downloaded != total))
                throw new InvalidDataException($"Incomplete installer download ({downloaded}/{total} bytes).");

            // 3. Verify the installer before moving it to the final executable path.
            //    When the release ships checksums.txt the SHA-256 must match exactly;
            //    otherwise fall back to a PE-header sanity check (the size was already validated above).
            if (expectedSha256 != null)
            {
                string actualSha256;
                await using (var verifyFs = File.OpenRead(partPath))
                {
                    byte[] hashBytes = await SHA256.HashDataAsync(verifyFs, ct).ConfigureAwait(false);
                    actualSha256 = Convert.ToHexString(hashBytes).ToLowerInvariant();
                }

                if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Installer SHA-256 verification failed (expected {expectedSha256}, got {actualSha256}).");
            }
            else if (!await HasPortableExecutableHeaderAsync(partPath, ct).ConfigureAwait(false))
            {
                throw new InvalidDataException("Downloaded update is not a valid Windows executable.");
            }

            File.Move(partPath, finalPath, overwrite: true);
            return finalPath;
        }
        catch
        {
            try
            {
                if (File.Exists(partPath)) File.Delete(partPath);
                if (File.Exists(finalPath)) File.Delete(finalPath);
                if (Directory.Exists(updateDir)) Directory.Delete(updateDir, recursive: true);
            }
            catch { }
            throw;
        }
    }

    private static async Task<bool> HasPortableExecutableHeaderAsync(string path, CancellationToken ct)
    {
        try
        {
            await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
            var header = new byte[2];
            int read = await fs.ReadAsync(header.AsMemory(0, 2), ct).ConfigureAwait(false);
            return read == 2 && header[0] == (byte)'M' && header[1] == (byte)'Z';
        }
        catch
        {
            return false;
        }
    }

    public static void LaunchSilentInstaller(string installerPath)
    {
        if (string.IsNullOrWhiteSpace(installerPath))
            throw new ArgumentException("Installer path must not be empty.", nameof(installerPath));
        if (!File.Exists(installerPath))
            throw new FileNotFoundException("Downloaded installer was not found.", installerPath);

        try
        {
            using var proc = Process.Start(new ProcessStartInfo(installerPath, "/SILENT /CLOSEAPPLICATIONS /AUTOSTART")
            {
                UseShellExecute = true
            });
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException("Installation was cancelled at UAC prompt.", ex);
        }
    }

    private static string SanitizeTagForFileName(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return "latest";

        var sb = new StringBuilder(tag.Length);
        foreach (char c in tag.Trim())
        {
            if (char.IsLetterOrDigit(c) || c is '.' or '-' or '_')
                sb.Append(c);
            else
                sb.Append('_');
        }

        string result = sb.ToString().Trim('_');
        return string.IsNullOrEmpty(result) ? "latest" : result;
    }
}
