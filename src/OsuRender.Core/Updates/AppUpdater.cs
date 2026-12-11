using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace OsuRender.Core.Updates;

public sealed record UpdateInfo(
    string VersionTag,
    Version Version,
    string HtmlUrl,
    string ReleaseNotes,
    string AssetDownloadUrl,
    long AssetSizeBytes);

public static class AppUpdater
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/lyamin0/osu-render/releases/latest";
    public const string InstallerAssetName = "OsuRender-Setup.exe";

    private static readonly HttpClient CheckHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    private static readonly HttpClient DownloadHttpClient = new()
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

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

    public static bool IsNewerVersion(string currentVersion, string latestTag)
    {
        Version? current = ParseVersion(currentVersion);
        Version? latest = ParseVersion(latestTag);
        if (current == null || latest == null)
            return false;

        return latest > current;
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

            string releaseNotes = root.TryGetProperty("body", out var bodyProp) && bodyProp.ValueKind == JsonValueKind.String
                ? bodyProp.GetString() ?? string.Empty
                : string.Empty;

            if (!root.TryGetProperty("assets", out var assetsProp) || assetsProp.ValueKind != JsonValueKind.Array)
                return null;

            foreach (var asset in assetsProp.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object)
                    continue;

                if (!asset.TryGetProperty("name", out var nameProp) || nameProp.ValueKind != JsonValueKind.String)
                    continue;

                string? assetName = nameProp.GetString();
                if (!InstallerAssetName.Equals(assetName, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!asset.TryGetProperty("browser_download_url", out var dlProp) || dlProp.ValueKind != JsonValueKind.String)
                    continue;

                string? downloadUrl = dlProp.GetString();
                if (string.IsNullOrWhiteSpace(downloadUrl))
                    continue;

                long size = 0;
                if (asset.TryGetProperty("size", out var sizeProp) && sizeProp.TryGetInt64(out long parsedSize))
                    size = parsedSize;

                return new UpdateInfo(tagName, latestVersion, htmlUrl, releaseNotes, downloadUrl, size);
            }

            return null;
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
        if (string.IsNullOrWhiteSpace(info.AssetDownloadUrl))
            throw new ArgumentException("AssetDownloadUrl must not be empty.", nameof(info));

        string sanitizedTag = SanitizeTagForFileName(info.VersionTag);
        string tempDir = Path.GetTempPath();
        string finalPath = Path.Combine(tempDir, $"OsuRender-Setup-{sanitizedTag}.exe");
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
                int read;
                while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    downloaded += read;
                    progress?.Report((downloaded, total));
                }
                await dst.FlushAsync(ct).ConfigureAwait(false);
            }

            File.Move(partPath, finalPath, overwrite: true);
            return finalPath;
        }
        catch
        {
            try
            {
                if (File.Exists(partPath))
                    File.Delete(partPath);
            }
            catch { }
            throw;
        }
    }

    public static void LaunchSilentInstaller(string installerPath)
    {
        if (string.IsNullOrWhiteSpace(installerPath))
            throw new ArgumentException("Installer path must not be empty.", nameof(installerPath));

        Process.Start(new ProcessStartInfo(installerPath, "/SILENT /CLOSEAPPLICATIONS /AUTOSTART")
        {
            UseShellExecute = true
        });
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
