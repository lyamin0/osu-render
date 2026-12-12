using System.Globalization;
using OsuRender.Core.Beatmaps;
using StbImageSharp;

namespace OsuRender.Core.Skinning;

public static class SkinLoader
{
    private static readonly string[] SingleElements =
    {
        "hitcircle", "hitcircleoverlay", "approachcircle",
        "sliderstartcircle", "sliderstartcircleoverlay",
        "sliderendcircle", "sliderendcircleoverlay",
        "sliderscorepoint", "reversearrow",
        "lighting",
        "cursor", "cursormiddle", "cursortrail", "cursor-ripple", "cursor-smoke",
        "spinner-circle", "spinner-approachcircle", "spinner-background",
        "spinner-top", "spinner-middle", "spinner-middle2", "spinner-bottom",
        "spinner-glow", "spinner-metre", "spinner-clear", "spinner-spin",
        "scorebar-bg", "scorebar-ki", "scorebar-kidanger", "scorebar-kidanger2",
        "ranking-S", "ranking-SH", "ranking-X", "ranking-XH", "ranking-A", "ranking-B", "ranking-C", "ranking-D",
        "ranking-S-small", "ranking-SH-small", "ranking-X-small", "ranking-XH-small",
        "ranking-A-small", "ranking-B-small", "ranking-C-small", "ranking-D-small",
        "inputoverlay-key", "inputoverlay-background",
        "selection-mod-easy", "selection-mod-nofail", "selection-mod-halftime",
        "selection-mod-hardrock", "selection-mod-suddendeath", "selection-mod-perfect",
        "selection-mod-doubletime", "selection-mod-nightcore", "selection-mod-hidden",
        "selection-mod-flashlight", "selection-mod-spunout",
        "selection-mod-relax", "selection-mod-relax2", "selection-mod-autoplay",
        "selection-mod-cinema", "selection-mod-target", "selection-mod-scorev2",
        "selection-mod-touchdevice"
    };

    private static readonly string[] AnimatedElements =
    {
        "sliderb", "sliderfollowcircle", "followpoint",
        "hit0", "hit50", "hit100", "hit100k", "hit300", "hit300k", "hit300g",
        "scorebar-colour"
    };

    public static SkinData LoadSkin(string? skinDirectory, string? beatmapDirectory = null, bool useBeatmapSkin = false)
    {
        var config = new SkinConfig();
        Dictionary<string, string>? skinFiles = null;
        Dictionary<string, string>? mapFiles = null;

        if (!string.IsNullOrEmpty(skinDirectory) && Directory.Exists(skinDirectory))
        {
            skinFiles = IndexImageFiles(skinDirectory);
            string? iniPath = FindFileIgnoreCase(skinDirectory, "skin.ini");
            if (iniPath != null)
                ParseSkinIni(iniPath, config);
            if (string.IsNullOrWhiteSpace(config.Name) || config.Name == "Default")
                config.Name = Path.GetFileName(skinDirectory);
        }

        if (useBeatmapSkin && !string.IsNullOrEmpty(beatmapDirectory) && Directory.Exists(beatmapDirectory))
        {
            mapFiles = IndexImageFiles(beatmapDirectory);
        }

        var skin = new SkinData
        {
            SkinDirectory = skinDirectory ?? string.Empty,
            Config = config
        };

        // Load single elements
        foreach (var name in SingleElements)
        {
            if (TryLoadImage(name, mapFiles, skinFiles, out var img))
                skin.Textures[name] = new[] { img! };
        }

        // Load animated sequences (prefix-0, prefix-1, ... or prefix0, prefix1... for sliderb)
        foreach (var name in AnimatedElements)
        {
            var frames = LoadAnimationFrames(name, mapFiles, skinFiles);
            if (frames.Length > 0)
                skin.Textures[name] = frames;
        }

        // Sliderb also accepts sliderb0..N without dash
        if (!skin.Textures.ContainsKey("sliderb") && !skin.Textures.ContainsKey("sliderb0"))
        {
            var sbFrames = LoadAnimationFrames("sliderb", mapFiles, skinFiles, tryWithoutDash: true);
            if (sbFrames.Length > 0)
                skin.Textures["sliderb"] = sbFrames;
        }

        // Load number/font sets (hitcircle, score, combo)
        LoadFontSet(skin, config.HitCirclePrefix, mapFiles, skinFiles, includeExtra: false);
        LoadFontSet(skin, config.ScorePrefix, mapFiles, skinFiles, includeExtra: true);
        if (!config.ComboPrefix.Equals(config.ScorePrefix, StringComparison.OrdinalIgnoreCase))
        {
            LoadFontSet(skin, config.ComboPrefix, mapFiles, skinFiles, includeExtra: true);
            // If custom ComboPrefix wasn't found in skin, fall back to ScorePrefix (osu!stable behavior)
            if (!skin.Textures.ContainsKey($"{config.ComboPrefix}-0") && skin.Textures.ContainsKey($"{config.ScorePrefix}-0"))
            {
                config.ComboPrefix = config.ScorePrefix;
                config.ComboOverlap = config.ScoreOverlap;
            }
        }

        // Fill in anything missing with clean procedural defaults
        ProceduralSkin.PopulateMissingDefaults(skin);
        return skin;
    }

    private static void LoadFontSet(
        SkinData skin,
        string prefix,
        Dictionary<string, string>? mapFiles,
        Dictionary<string, string>? skinFiles,
        bool includeExtra)
    {
        if (string.IsNullOrWhiteSpace(prefix)) return;
        for (int d = 0; d <= 9; d++)
        {
            string key = $"{prefix}-{d}";
            if (TryLoadImage(key, mapFiles, skinFiles, out var img))
                skin.Textures[key] = new[] { img! };
        }

        if (includeExtra)
        {
            foreach (var suffix in new[] { "dot", "percent", "x", "comma" })
            {
                string key = $"{prefix}-{suffix}";
                if (TryLoadImage(key, mapFiles, skinFiles, out var img))
                    skin.Textures[key] = new[] { img! };
            }
        }
    }

    private static SkinImage[] LoadAnimationFrames(
        string baseName,
        Dictionary<string, string>? mapFiles,
        Dictionary<string, string>? skinFiles,
        bool tryWithoutDash = false)
    {
        if (mapFiles != null)
        {
            var fromMap = LoadAnimationFramesFromIndex(baseName, mapFiles, tryWithoutDash);
            if (fromMap.Length > 0)
                return fromMap;
        }
        return skinFiles != null
            ? LoadAnimationFramesFromIndex(baseName, skinFiles, tryWithoutDash)
            : Array.Empty<SkinImage>();
    }

    private static SkinImage[] LoadAnimationFramesFromIndex(
        string baseName,
        Dictionary<string, string> index,
        bool tryWithoutDash)
    {
        const int maxSafetyFrames = 4096;
        var list = new List<SkinImage>();
        for (int i = 0; i < maxSafetyFrames; i++)
        {
            string name = tryWithoutDash ? $"{baseName}{i}" : $"{baseName}-{i}";
            if (!TryLoadFromIndex(name, index, out var img))
            {
                if (i == 0 && !tryWithoutDash)
                {
                    // Check without dash as fallback (e.g. sliderb0)
                    if (TryLoadFromIndex($"{baseName}0", index, out var img0))
                    {
                        list.Add(img0!);
                        for (int j = 1; j < maxSafetyFrames; j++)
                        {
                            if (TryLoadFromIndex($"{baseName}{j}", index, out var imgJ))
                                list.Add(imgJ!);
                            else
                                break;
                        }
                        return list.ToArray();
                    }
                }
                break;
            }
            list.Add(img!);
        }

        if (list.Count == 0 && TryLoadFromIndex(baseName, index, out var single))
            list.Add(single!);

        return list.ToArray();
    }

    private static bool TryLoadImage(
        string key,
        Dictionary<string, string>? mapFiles,
        Dictionary<string, string>? skinFiles,
        out SkinImage? image)
    {
        // Beatmap override first (if enabled), then skin
        if (TryLoadFromIndex(key, mapFiles, out image)) return true;
        if (TryLoadFromIndex(key, skinFiles, out image)) return true;
        image = null;
        return false;
    }

    private static bool TryLoadFromIndex(string key, Dictionary<string, string>? index, out SkinImage? image)
    {
        image = null;
        if (index == null) return false;

        string key2x = key + "@2x";
        if (index.TryGetValue(key2x, out string? path2x))
        {
            image = DecodePng(path2x, is2x: true);
            if (image != null) return true;
        }
        if (index.TryGetValue(key, out string? path1x))
        {
            image = DecodePng(path1x, is2x: false);
            if (image != null) return true;
        }
        return false;
    }

    private static SkinImage? DecodePng(string path, bool is2x)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var res = ImageResult.FromStream(fs, ColorComponents.RedGreenBlueAlpha);
            if (res.Width <= 0 || res.Height <= 0) return null;
            return new SkinImage(res.Width, res.Height, res.Data, is2x);
        }
        catch
        {
            return null;
        }
    }

    private static Dictionary<string, string> IndexImageFiles(string dir)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            // .png has precedence over .jpg/.jpeg; root-level sprites take precedence over subfolders
            string[] patterns = { "*.png", "*.jpg", "*.jpeg" };
            foreach (string pattern in patterns)
            {
                foreach (var file in Directory.EnumerateFiles(dir, pattern, SearchOption.TopDirectoryOnly))
                {
                    string nameWithoutExt = Path.GetFileNameWithoutExtension(file);
                    dict.TryAdd(nameWithoutExt, file);
                }
            }
            foreach (string pattern in patterns)
            {
                foreach (var file in Directory.EnumerateFiles(dir, pattern, SearchOption.AllDirectories))
                {
                    string rel = Path.GetRelativePath(dir, file);
                    string relNoExt = Path.ChangeExtension(rel, null).Replace('\\', '/');
                    dict.TryAdd(relNoExt, file);
                }
            }
        }
        catch
        {
            // Ignore unreadable folders
        }
        return dict;
    }

    private static string? FindFileIgnoreCase(string dir, string target)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                if (Path.GetFileName(f).Equals(target, StringComparison.OrdinalIgnoreCase))
                    return f;
            }
        }
        catch { }
        return null;
    }

    private static bool ParseIniBool(string val) =>
        val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase);

    private static void ParseSkinIni(string path, SkinConfig cfg)
    {
        string section = string.Empty;
        bool hasExplicitComboPrefix = false;
        bool hasExplicitComboOverlap = false;
        var numberedComboColours = new List<(int Number, int Order, RgbColor Color)>();
        int comboOrder = 0;

        foreach (var raw in File.ReadLines(path))
        {
            string trimmedStart = raw.TrimStart();
            if (trimmedStart.Length == 0 || trimmedStart.StartsWith("//", StringComparison.Ordinal))
                continue;

            string trimmed = trimmedStart.TrimEnd();
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                section = trimmed[1..^1].Trim();
                continue;
            }

            int colon = trimmed.IndexOf(':');
            if (colon <= 0)
                continue;

            string key = trimmed[..colon].Trim();
            string rawVal = trimmed[(colon + 1)..];
            bool preserveSlashes = section.Equals("general", StringComparison.OrdinalIgnoreCase) &&
                (key.Equals("name", StringComparison.OrdinalIgnoreCase) || key.Equals("author", StringComparison.OrdinalIgnoreCase));
            if (!preserveSlashes)
            {
                int comment = rawVal.IndexOf("//", StringComparison.Ordinal);
                if (comment >= 0) rawVal = rawVal[..comment];
            }
            string val = rawVal.Trim();

            switch (section.ToLowerInvariant())
            {
                case "general":
                    switch (key.ToLowerInvariant())
                    {
                        case "name": cfg.Name = val; break;
                        case "author": cfg.Author = val; break;
                        case "version":
                            if (val.Equals("latest", StringComparison.OrdinalIgnoreCase)) cfg.Version = 2.7;
                            else if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out double ver)) cfg.Version = ver;
                            break;
                        case "cursorrotate": cfg.CursorRotate = ParseIniBool(val); break;
                        case "cursorexpand": cfg.CursorExpand = ParseIniBool(val); break;
                        case "cursorcentre": cfg.CursorCentre = ParseIniBool(val); break;
                        case "cursortrailrotate": cfg.CursorTrailRotate = ParseIniBool(val); break;
                        case "allowsliderballtint": cfg.AllowSliderBallTint = ParseIniBool(val); break;
                        case "sliderballflip": cfg.SliderBallFlip = ParseIniBool(val); break;
                        case "hitcircleoverlayabovenumber":
                        case "hitcircleoverlayabovenumer": // notorious osu! skin.ini typo supported by stable
                            cfg.HitCircleOverlayAboveNumber = ParseIniBool(val);
                            break;
                        case "layeredhitsounds":
                            cfg.LayeredHitSounds = ParseIniBool(val);
                            break;
                        case "animationframerate":
                            if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out double fps))
                                cfg.AnimationFramerate = fps;
                            break;
                    }
                    break;

                case "colours":
                case "colors":
                    if (key.StartsWith("Combo", StringComparison.OrdinalIgnoreCase) &&
                        int.TryParse(key.AsSpan(5), out int comboNum) &&
                        comboNum is >= 1 and <= 8 &&
                        TryParseRgb(val, out var c))
                    {
                        numberedComboColours.Add((comboNum, comboOrder++, c));
                    }
                    else if (key.Equals("SliderBorder", StringComparison.OrdinalIgnoreCase) && TryParseRgb(val, out var sb))
                        cfg.SliderBorder = sb;
                    else if (key.Equals("SliderTrackOverride", StringComparison.OrdinalIgnoreCase) && TryParseRgb(val, out var st))
                        cfg.SliderTrackOverride = st;
                    else if (key.Equals("InputOverlayText", StringComparison.OrdinalIgnoreCase) && TryParseRgb(val, out var iot))
                        cfg.InputOverlayText = iot;
                    break;

                case "fonts":
                    switch (key.ToLowerInvariant())
                    {
                        case "hitcircleprefix": cfg.HitCirclePrefix = val.Replace('\\', '/'); break;
                        case "hitcircleoverlap":
                            if (int.TryParse(val, out int hco)) cfg.HitCircleOverlap = hco;
                            break;
                        case "scoreprefix": cfg.ScorePrefix = val.Replace('\\', '/'); break;
                        case "scoreoverlap":
                            if (int.TryParse(val, out int sco)) cfg.ScoreOverlap = sco;
                            break;
                        case "comboprefix":
                            cfg.ComboPrefix = val.Replace('\\', '/');
                            hasExplicitComboPrefix = true;
                            break;
                        case "combooverlap":
                            if (int.TryParse(val, out int cbo))
                            {
                                cfg.ComboOverlap = cbo;
                                hasExplicitComboOverlap = true;
                            }
                            break;
                    }
                    break;
            }
        }

        if (numberedComboColours.Count > 0)
        {
            numberedComboColours.Sort((a, b) =>
            {
                int cmp = a.Number.CompareTo(b.Number);
                return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
            });
            foreach (var item in numberedComboColours)
                cfg.ComboColours.Add(item.Color);
        }

        if (!hasExplicitComboPrefix)
            cfg.ComboPrefix = cfg.ScorePrefix;
        if (!hasExplicitComboOverlap && !hasExplicitComboPrefix)
            cfg.ComboOverlap = cfg.ScoreOverlap;
    }

    private static bool TryParseRgb(string val, out RgbColor color)
    {
        color = default;
        var parts = val.Split(',');
        if (parts.Length < 3) return false;
        if (!int.TryParse(parts[0].Trim(), out int r)) return false;
        if (!int.TryParse(parts[1].Trim(), out int g)) return false;
        if (!int.TryParse(parts[2].Trim(), out int b)) return false;
        color = new RgbColor(
            (byte)Math.Clamp(r, 0, 255),
            (byte)Math.Clamp(g, 0, 255),
            (byte)Math.Clamp(b, 0, 255));
        return true;
    }
}
