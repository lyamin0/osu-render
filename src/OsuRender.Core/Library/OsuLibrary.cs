using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Replays;
using OsuRender.Core.Settings;

namespace OsuRender.Core.Library;

public sealed record ReplayEntry(
    string FilePath,
    string FileName,
    string PlayerName,
    string BeatmapMd5,
    Mods Mods,
    ushort Count300,
    ushort Count100,
    ushort Count50,
    ushort CountMiss,
    ushort MaxCombo,
    double Accuracy,
    DateTime Timestamp,
    string BeatmapTitle,
    string? BeatmapPath,
    double StarRating = 0.0);

public sealed class OsuLibrary
{
    public string OsuPath { get; private set; } = string.Empty;
    public string SongsDirectory { get; private set; } = string.Empty;
    public Dictionary<string, OsuDbBeatmapEntry> BeatmapIndex { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<ReplayEntry> Replays { get; private set; } = new();
    public List<string> Skins { get; private set; } = new();

    public static bool IsValidOsuDir(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return false;

        // Exclude osu!lazer installations (they contain osu!.exe + osu.Game.dll without stable data)
        if (File.Exists(Path.Combine(dir, "osu.Game.dll")) &&
            !File.Exists(Path.Combine(dir, "osu!.db")) &&
            !Directory.Exists(Path.Combine(dir, "Songs")))
            return false;

        return File.Exists(Path.Combine(dir, "osu!.db")) ||
               File.Exists(Path.Combine(dir, "osu!.exe")) ||
               Directory.Exists(Path.Combine(dir, "Songs"));
    }

    public static string DetectOsuPath(string? configuredPath = null)
    {
        // 1. Configured path (only if valid osu! directory)
        if (IsValidOsuDir(configuredPath))
            return configuredPath!;

        // 2. Windows Registry (protocol handlers and uninstall entries)
        string? regDir = TryDetectFromCommandRegistry(Registry.ClassesRoot, @"osu\shell\open\command")
                      ?? TryDetectFromCommandRegistry(Registry.CurrentUser, @"Software\Classes\osu\shell\open\command")
                      ?? TryDetectFromUninstallRegistry();
        if (IsValidOsuDir(regDir))
            return regDir!;

        // 3. Default %LOCALAPPDATA%\osu! (only if actually populated/valid)
        string localApp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "osu!");
        if (IsValidOsuDir(localApp))
            return localApp;

        // 4. Probe fixed/removable drives
        string[] probeSubpaths = { "osu!", @"Games\osu!", @"Program Files\osu!", @"Program Files (x86)\osu!" };
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable))
                continue;
            try
            {
                if (!drive.IsReady) continue;
                foreach (var sub in probeSubpaths)
                {
                    string candidate = Path.Combine(drive.RootDirectory.FullName, sub);
                    if (IsValidOsuDir(candidate))
                        return candidate;
                }
            }
            catch { }
        }

        return string.Empty;
    }

    private static string? TryDetectFromCommandRegistry(RegistryKey root, string subKeyPath)
    {
        try
        {
            using var key = root.OpenSubKey(subKeyPath);
            if (key?.GetValue(null) is string cmd && !string.IsNullOrWhiteSpace(cmd))
            {
                string? dir = ExtractDirFromCommand(cmd);
                if (IsValidOsuDir(dir))
                    return dir;
            }
        }
        catch { }
        return null;
    }

    private static string? TryDetectFromUninstallRegistry()
    {
        var roots = new (RegistryKey Root, string Path)[]
        {
            (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.CurrentUser, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall")
        };

        foreach (var (root, path) in roots)
        {
            try
            {
                using var uninstallKey = root.OpenSubKey(path);
                if (uninstallKey == null) continue;

                foreach (string subName in uninstallKey.GetSubKeyNames())
                {
                    try
                    {
                        using var sub = uninstallKey.OpenSubKey(subName);
                        if (sub?.GetValue("DisplayName") is not string displayName ||
                            !displayName.StartsWith("osu!", StringComparison.OrdinalIgnoreCase) ||
                            displayName.Contains("lazer", StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (sub.GetValue("InstallLocation") is string installLoc)
                        {
                            string cleaned = installLoc.Trim().Trim('"');
                            if (IsValidOsuDir(cleaned))
                                return cleaned;
                        }

                        if (sub.GetValue("DisplayIcon") is string displayIcon)
                        {
                            string? iconDir = ExtractDirFromIconValue(displayIcon);
                            if (IsValidOsuDir(iconDir))
                                return iconDir;
                        }

                        if (sub.GetValue("UninstallString") is string uninstallStr)
                        {
                            string? uninstDir = ExtractDirFromCommand(uninstallStr);
                            if (IsValidOsuDir(uninstDir))
                                return uninstDir;
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        return null;
    }

    private static string? ExtractDirFromCommand(string? cmd)
    {
        if (string.IsNullOrWhiteSpace(cmd))
            return null;

        string exePath = cmd.Trim();
        if (exePath.StartsWith('"'))
        {
            int endQ = exePath.IndexOf('"', 1);
            if (endQ > 1)
                exePath = exePath[1..endQ];
        }
        else
        {
            int exeIdx = exePath.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeIdx > 0)
            {
                exePath = exePath[..(exeIdx + 4)];
            }
            else
            {
                int sp = exePath.IndexOf(' ');
                if (sp > 0)
                    exePath = exePath[..sp];
            }
        }

        try
        {
            return Path.GetDirectoryName(exePath);
        }
        catch
        {
            return null;
        }
    }

    private static string? ExtractDirFromIconValue(string? iconValue)
    {
        if (string.IsNullOrWhiteSpace(iconValue))
            return null;

        string s = iconValue.Trim();
        if (s.StartsWith('"'))
        {
            int endQ = s.IndexOf('"', 1);
            if (endQ > 1)
                s = s[1..endQ];
        }
        else
        {
            int comma = s.LastIndexOf(',');
            if (comma > 0)
                s = s[..comma].Trim();
        }

        if (Directory.Exists(s))
            return s;

        try
        {
            return Path.GetDirectoryName(s);
        }
        catch
        {
            return null;
        }
    }

    public static string ResolveSongsDirectory(string osuPath)
    {
        if (string.IsNullOrWhiteSpace(osuPath))
            return string.Empty;

        string fallback = Path.Combine(osuPath, "Songs");
        if (!Directory.Exists(osuPath))
            return fallback;

        try
        {
            var cfgFiles = Directory.EnumerateFiles(osuPath, "osu!.*.cfg")
                .OrderByDescending(f =>
                {
                    try { return File.GetLastWriteTimeUtc(f); }
                    catch { return DateTime.MinValue; }
                });

            foreach (var cfgFile in cfgFiles)
            {
                try
                {
                    foreach (var rawLine in File.ReadLines(cfgFile))
                    {
                        string trimmed = rawLine.Trim();
                        if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                            continue;

                        int eq = trimmed.IndexOf('=');
                        if (eq <= 0)
                            continue;

                        string key = trimmed[..eq].Trim();
                        if (!key.Equals("BeatmapDirectory", StringComparison.OrdinalIgnoreCase))
                            continue;

                        string val = trimmed[(eq + 1)..].Trim().Trim('"');
                        if (string.IsNullOrEmpty(val))
                            continue;

                        string resolved = Path.IsPathRooted(val)
                            ? val
                            : Path.GetFullPath(Path.Combine(osuPath, val));
                        if (Directory.Exists(resolved))
                            return resolved;
                    }
                }
                catch { }
            }
        }
        catch { }

        return fallback;
    }

    public void Load(string osuPath)
    {
        OsuPath = osuPath;
        SongsDirectory = ResolveSongsDirectory(osuPath);
        BeatmapIndex = LoadBeatmapIndex(osuPath);
        Skins = ListSkins(osuPath);
        Replays = ListReplays(osuPath, BeatmapIndex);
    }

    public static List<string> ListSkins(string osuPath)
    {
        var list = new List<string>();
        if (string.IsNullOrEmpty(osuPath)) return list;
        string skinsDir = Path.Combine(osuPath, "Skins");
        if (!Directory.Exists(skinsDir)) return list;

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(skinsDir))
            {
                list.Add(Path.GetFileName(dir));
            }
            list.Sort(StringComparer.OrdinalIgnoreCase);
        }
        catch { }
        return list;
    }

    public static Dictionary<string, OsuDbBeatmapEntry> LoadBeatmapIndex(string osuPath)
    {
        if (string.IsNullOrEmpty(osuPath))
            return new Dictionary<string, OsuDbBeatmapEntry>(StringComparer.OrdinalIgnoreCase);

        string dbPath = Path.Combine(osuPath, "osu!.db");
        if (File.Exists(dbPath))
        {
            try
            {
                return OsuDbReader.ReadBeatmapIndex(dbPath);
            }
            catch
            {
                // Fallback to Songs scan below
            }
        }

        return ScanSongsWithCache(osuPath);
    }

    private sealed record CachedMap(string Path, long MtimeTicks, string Md5, string Artist, string Title, string Version);

    private static Dictionary<string, OsuDbBeatmapEntry> ScanSongsWithCache(string osuPath)
    {
        var result = new Dictionary<string, OsuDbBeatmapEntry>(StringComparer.OrdinalIgnoreCase);
        string songsDir = ResolveSongsDirectory(osuPath);
        if (!Directory.Exists(songsDir)) return result;

        string cachePath = Path.Combine(AppSettings.AppDataDirectory, "cache.json");
        var prevCache = new Dictionary<string, CachedMap>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(cachePath))
            {
                var items = JsonSerializer.Deserialize<List<CachedMap>>(File.ReadAllText(cachePath));
                if (items != null)
                {
                    foreach (var it in items) prevCache[it.Path] = it;
                }
            }
        }
        catch { }

        var newCache = new List<CachedMap>();
        foreach (var osuFile in Directory.EnumerateFiles(songsDir, "*.osu", SearchOption.AllDirectories))
        {
            try
            {
                long mtime = File.GetLastWriteTimeUtc(osuFile).Ticks;
                CachedMap item;
                if (prevCache.TryGetValue(osuFile, out var cached) && cached.MtimeTicks == mtime)
                {
                    item = cached;
                }
                else
                {
                    var map = BeatmapParser.ParseFile(osuFile);
                    item = new CachedMap(osuFile, mtime, map.Md5Hash, map.Artist, map.Title, map.Version);
                }
                newCache.Add(item);

                string rel = Path.GetRelativePath(songsDir, osuFile);
                string folder = Path.GetDirectoryName(rel) ?? string.Empty;
                string file = Path.GetFileName(rel);
                result[item.Md5] = new OsuDbBeatmapEntry(
                    item.Artist, item.Title, "", item.Version, "", item.Md5, file, folder, 0, 0, 0);
            }
            catch { }
        }

        try
        {
            string? cacheDir = Path.GetDirectoryName(cachePath);
            if (!string.IsNullOrEmpty(cacheDir))
                Directory.CreateDirectory(cacheDir);
            File.WriteAllText(cachePath, JsonSerializer.Serialize(newCache));
        }
        catch { }

        return result;
    }

    public static List<ReplayEntry> ListReplays(string osuPath, IReadOnlyDictionary<string, OsuDbBeatmapEntry> index)
    {
        var list = new List<ReplayEntry>();
        if (string.IsNullOrEmpty(osuPath)) return list;
        string replaysDir = Path.Combine(osuPath, "Replays");
        if (!Directory.Exists(replaysDir)) return list;

        string songsDir = ResolveSongsDirectory(osuPath);

        foreach (var file in Directory.EnumerateFiles(replaysDir, "*.osr"))
        {
            try
            {
                var r = ReplayParser.ParseFile(file, parseFrames: false);
                if (r.GameMode != 0) continue;

                string title = Path.GetFileNameWithoutExtension(file);
                string? mapPath = null;
                double starRating = 0.0;
                if (index.TryGetValue(r.BeatmapMd5, out var entry))
                {
                    title = $"{entry.Artist} - {entry.Title} [{entry.Difficulty}]";
                    starRating = entry.GetStarRating(r.Mods);
                    string candidate = Path.Combine(songsDir, entry.FolderName, entry.OsuFilename);
                    if (File.Exists(candidate))
                        mapPath = candidate;
                }

                list.Add(new ReplayEntry(
                    file,
                    Path.GetFileName(file),
                    r.PlayerName,
                    r.BeatmapMd5,
                    r.Mods,
                    r.Count300,
                    r.Count100,
                    r.Count50,
                    r.CountMiss,
                    r.MaxCombo,
                    r.Accuracy,
                    r.Timestamp,
                    title,
                    mapPath,
                    starRating));
            }
            catch { }
        }

        list.Sort((a, b) => b.Timestamp.CompareTo(a.Timestamp));
        return list;
    }

    public string? FindBeatmapFileByMd5(string md5)
    {
        if (string.IsNullOrEmpty(md5) || string.IsNullOrEmpty(OsuPath)) return null;
        if (BeatmapIndex.TryGetValue(md5, out var entry))
        {
            string songsDir = string.IsNullOrEmpty(SongsDirectory) ? ResolveSongsDirectory(OsuPath) : SongsDirectory;
            string p = Path.Combine(songsDir, entry.FolderName, entry.OsuFilename);
            if (File.Exists(p)) return p;
        }
        return null;
    }
}
