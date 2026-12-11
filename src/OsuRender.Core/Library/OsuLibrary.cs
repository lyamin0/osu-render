using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Replays;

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
    string? BeatmapPath);

public sealed class OsuLibrary
{
    public string OsuPath { get; private set; } = string.Empty;
    public Dictionary<string, OsuDbBeatmapEntry> BeatmapIndex { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<ReplayEntry> Replays { get; private set; } = new();
    public List<string> Skins { get; private set; } = new();

    public static string DetectOsuPath(string? configuredPath = null)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath) && Directory.Exists(configuredPath))
            return configuredPath;

        string localApp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "osu!");
        if (Directory.Exists(localApp))
            return localApp;

        // Registry HKCR\osu\shell\open\command
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey(@"osu\shell\open\command");
            if (key?.GetValue(null) is string cmd && !string.IsNullOrWhiteSpace(cmd))
            {
                string exePath = cmd.Trim();
                if (exePath.StartsWith('"'))
                {
                    int endQ = exePath.IndexOf('"', 1);
                    if (endQ > 1) exePath = exePath[1..endQ];
                }
                else
                {
                    int sp = exePath.IndexOf(' ');
                    if (sp > 0) exePath = exePath[..sp];
                }
                string? dir = Path.GetDirectoryName(exePath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    return dir;
            }
        }
        catch { }

        // Probe drive roots (e.g. A:\osu!, C:\osu!, D:\osu!)
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType is DriveType.CDRom or DriveType.Unknown) continue;
            try
            {
                foreach (var sub in new[] { "osu!", @"Games\osu!" })
                {
                    string candidate = Path.Combine(drive.RootDirectory.FullName, sub);
                    if (Directory.Exists(candidate) &&
                        (Directory.Exists(Path.Combine(candidate, "Songs")) || File.Exists(Path.Combine(candidate, "osu!.db"))))
                        return candidate;
                }
            }
            catch { }
        }

        return string.Empty;
    }

    public void Load(string osuPath)
    {
        OsuPath = osuPath;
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
        string songsDir = Path.Combine(osuPath, "Songs");
        if (!Directory.Exists(songsDir)) return result;

        string cachePath = Path.Combine(AppContext.BaseDirectory, "cache.json");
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

        foreach (var file in Directory.EnumerateFiles(replaysDir, "*.osr"))
        {
            try
            {
                var r = ReplayParser.ParseFile(file, parseFrames: false);
                if (r.GameMode != 0) continue;

                string title = Path.GetFileNameWithoutExtension(file);
                string? mapPath = null;
                if (index.TryGetValue(r.BeatmapMd5, out var entry))
                {
                    title = $"{entry.Artist} - {entry.Title} [{entry.Difficulty}]";
                    string candidate = Path.Combine(osuPath, "Songs", entry.FolderName, entry.OsuFilename);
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
                    mapPath));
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
            string p = Path.Combine(OsuPath, "Songs", entry.FolderName, entry.OsuFilename);
            if (File.Exists(p)) return p;
        }
        return null;
    }
}
