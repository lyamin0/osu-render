using System.Text.Json;
using System.Text.Json.Serialization;

namespace OsuRender.Core.Settings;

public enum VideoCodecType
{
    AutoNvenc,
    H264Nvenc,
    HevcNvenc,
    H264Amf,
    HevcAmf,
    H264Qsv,
    HevcQsv,
    LibX264,
    Av1Nvenc
}

public enum CursorTrailStyle
{
    OsuAuthentic,
    SmoothContinuous
}

internal sealed class ResilientEnumConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert.IsEnum;

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        var converterType = typeof(ResilientEnumConverter<>).MakeGenericType(typeToConvert);
        return (JsonConverter)Activator.CreateInstance(converterType)!;
    }

    private sealed class ResilientEnumConverter<TEnum> : JsonConverter<TEnum> where TEnum : struct, Enum
    {
        public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                string? raw = reader.GetString();
                if (!string.IsNullOrWhiteSpace(raw) && Enum.TryParse<TEnum>(raw, ignoreCase: true, out var val))
                    return val;
                return default;
            }
            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int num))
            {
                return (TEnum)Enum.ToObject(typeof(TEnum), num);
            }
            return default;
        }

        public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString());
    }
}

public sealed class AppSettings
{
    public const int CurrentVersion = 4;
    public const float DefaultBackgroundDim = 0.9f;
    public const float DefaultMusicVolume = 0.7f;
    public const float DefaultHitsoundVolume = 0.5f;
    public const float DefaultSliderBodyOpacity = 0.45f;

    public int SettingsVersion { get; set; } = CurrentVersion;

    public string OsuPath { get; set; } = string.Empty;
    public string OutputFolder { get; set; } = GetDefaultOutputFolder();
    public string SelectedSkin { get; set; } = string.Empty;
    public string UiLanguage { get; set; } = "en";
    public bool CheckUpdatesOnStartup { get; set; } = true;

    public int VideoWidth { get; set; } = 1920;
    public int VideoHeight { get; set; } = 1080;
    public int Fps { get; set; } = 60;
    public VideoCodecType Codec { get; set; } = VideoCodecType.AutoNvenc;
    public bool FadeEdges { get; set; }
    public int NvencPreset { get; set; } = 4;
    public HudLayout Hud { get; set; } = new();
    public AppSettings Snapshot() => JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, JsonOptions), JsonOptions)!;
    public int Quality { get; set; } = 20;

    public float MusicVolume { get; set; } = DefaultMusicVolume;
    public float HitsoundVolume { get; set; } = DefaultHitsoundVolume;

    public float BackgroundDim { get; set; } = DefaultBackgroundDim;
    public float CursorSize { get; set; } = 1.0f;
    public float CursorTrailLength { get; set; } = 1.0f;
    public CursorTrailStyle TrailStyle { get; set; } = CursorTrailStyle.OsuAuthentic;
    public float SliderBodyOpacity { get; set; } = DefaultSliderBodyOpacity;
    public bool UseBeatmapSkin { get; set; } = false;
    public bool UseBeatmapHitsounds { get; set; } = true;
    public bool SnakingSliders { get; set; } = true;
    public bool SnakingOutSliders { get; set; } = false;

    public bool ShowHud { get; set; } = true;
    public bool ShowScore { get; set; } = true;
    public bool ShowCombo { get; set; } = true;
    public bool ShowAccuracy { get; set; } = true;
    public bool ShowHpBar { get; set; } = true;
    public bool ShowHitError { get; set; } = true;
    public bool ShowKeyOverlay { get; set; } = true;
    public bool ShowLivePp { get; set; } = true;
    public bool ShowMods { get; set; } = true;
    public bool ShowPlayerName { get; set; } = true;
    public bool ShowProgressBar { get; set; } = true;
    public bool ShowStrainGraph { get; set; } = false;
    public bool ShowHitCounters { get; set; } = true;
    public int MotionBlurSamples { get; set; } = 1;
    public bool ScanAutosavedReplays { get; set; } = false;
    public List<string> RecentExports { get; set; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        AllowTrailingCommas = true,
        Converters = { new ResilientEnumConverterFactory() }
    };

    public static string GetDefaultOutputFolder()
    {
        string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        if (!string.IsNullOrEmpty(videos))
            return Path.Combine(videos, "OsuRender");
        return Path.Combine(AppContext.BaseDirectory, "Output");
    }

    public static string AppDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OsuRender");

    public static string SettingsFilePath => Path.Combine(AppDataDirectory, "settings.json");
    public static string UserDefaultsFilePath => Path.Combine(AppDataDirectory, "user-defaults.json");
    private static string LegacyLocalSettingsPath => Path.Combine(AppContext.BaseDirectory, "settings.json");

    public void ValidateAndNormalize()
    {
        NvencPreset = Math.Clamp(NvencPreset, 1, 7);
        Hud ??= new();
        Hud.Normalize();
        OsuPath ??= string.Empty;
        SelectedSkin ??= string.Empty;
        OutputFolder = string.IsNullOrWhiteSpace(OutputFolder) ? GetDefaultOutputFolder() : OutputFolder;
        UiLanguage = string.IsNullOrWhiteSpace(UiLanguage)
            ? "en"
            : UiLanguage.Trim().Equals("ru", StringComparison.OrdinalIgnoreCase) ? "ru" : "en";

        VideoWidth = Math.Clamp(VideoWidth, 16, 7680) & ~1;
        VideoHeight = Math.Clamp(VideoHeight, 16, 4320) & ~1;
        if (VideoWidth < 16) VideoWidth = 16;
        if (VideoHeight < 16) VideoHeight = 16;

        Fps = Math.Clamp(Fps, 1, 1000);
        Quality = Math.Clamp(Quality, 0, 51);

        MusicVolume = float.IsFinite(MusicVolume) ? Math.Clamp(MusicVolume, 0f, 1f) : DefaultMusicVolume;
        HitsoundVolume = float.IsFinite(HitsoundVolume) ? Math.Clamp(HitsoundVolume, 0f, 1f) : DefaultHitsoundVolume;
        BackgroundDim = float.IsFinite(BackgroundDim) ? Math.Clamp(BackgroundDim, 0f, 1f) : DefaultBackgroundDim;
        CursorSize = float.IsFinite(CursorSize) ? Math.Clamp(CursorSize, 0.1f, 4.0f) : 1.0f;
        CursorTrailLength = float.IsFinite(CursorTrailLength) ? Math.Clamp(CursorTrailLength, 0f, 5.0f) : 1.0f;
        SliderBodyOpacity = float.IsFinite(SliderBodyOpacity) ? Math.Clamp(SliderBodyOpacity, 0.05f, 1.0f) : DefaultSliderBodyOpacity;
        MotionBlurSamples = MotionBlurSamples is 1 or 2 or 4 or 8 ? MotionBlurSamples : 1;
        RecentExports ??= new List<string>();
        RecentExports = RecentExports
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(5)
            .ToList();
    }

    public void AddRecentExport(string path, int maxItems = 5)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        RecentExports ??= new List<string>();
        RecentExports.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentExports.Insert(0, path);
        if (RecentExports.Count > maxItems)
            RecentExports.RemoveRange(maxItems, RecentExports.Count - maxItems);
    }

    public void CopyFrom(AppSettings source)
    {
        if (source.SettingsVersion > SettingsVersion)
            SettingsVersion = source.SettingsVersion;
        if (!string.IsNullOrWhiteSpace(source.OsuPath))
            OsuPath = source.OsuPath;
        OutputFolder = string.IsNullOrWhiteSpace(source.OutputFolder) ? GetDefaultOutputFolder() : source.OutputFolder;
        SelectedSkin = source.SelectedSkin;
        UiLanguage = string.IsNullOrWhiteSpace(source.UiLanguage) ? "en" : source.UiLanguage.Trim();
        CheckUpdatesOnStartup = source.CheckUpdatesOnStartup;

        VideoWidth = source.VideoWidth;
        VideoHeight = source.VideoHeight;
        Fps = source.Fps;
        Codec = source.Codec;
        FadeEdges = source.FadeEdges;
        NvencPreset = source.NvencPreset;
        Hud = source.Hud.Clone();
        Quality = source.Quality;

        MusicVolume = source.MusicVolume;
        HitsoundVolume = source.HitsoundVolume;
        BackgroundDim = source.BackgroundDim;
        CursorSize = source.CursorSize;
        CursorTrailLength = source.CursorTrailLength;
        TrailStyle = source.TrailStyle;
        SliderBodyOpacity = source.SliderBodyOpacity;
        UseBeatmapSkin = source.UseBeatmapSkin;
        UseBeatmapHitsounds = source.UseBeatmapHitsounds;
        SnakingSliders = source.SnakingSliders;
        SnakingOutSliders = source.SnakingOutSliders;

        ShowHud = source.ShowHud;
        ShowScore = source.ShowScore;
        ShowCombo = source.ShowCombo;
        ShowAccuracy = source.ShowAccuracy;
        ShowHpBar = source.ShowHpBar;
        ShowHitError = source.ShowHitError;
        ShowKeyOverlay = source.ShowKeyOverlay;
        ShowLivePp = source.ShowLivePp;
        ShowMods = source.ShowMods;
        ShowPlayerName = source.ShowPlayerName;
        ShowProgressBar = source.ShowProgressBar;
        ShowStrainGraph = source.ShowStrainGraph;
        ShowHitCounters = source.ShowHitCounters;
        MotionBlurSamples = source.MotionBlurSamples;
        ScanAutosavedReplays = source.ScanAutosavedReplays;
        RecentExports = new List<string>(source.RecentExports ?? Enumerable.Empty<string>());
        ValidateAndNormalize();
    }

    public void ResetVisualAndAudioDefaults()
    {
        BackgroundDim = DefaultBackgroundDim;
        MusicVolume = DefaultMusicVolume;
        HitsoundVolume = DefaultHitsoundVolume;
        CursorSize = 1.0f;
        CursorTrailLength = 1.0f;
        TrailStyle = CursorTrailStyle.OsuAuthentic;
        SliderBodyOpacity = DefaultSliderBodyOpacity;
        SnakingSliders = true;
        SnakingOutSliders = false;
    }

    public void ResetToFactoryDefaults()
    {
        string keepOsuPath = OsuPath;
        var fresh = new AppSettings { OsuPath = keepOsuPath };
        CopyFrom(fresh);
    }

    public static bool HasUserDefaults(string? overridePath = null) =>
        File.Exists(overridePath ?? UserDefaultsFilePath);

    public void SaveAsUserDefaults(string? overridePath = null)
    {
        Save(overridePath ?? UserDefaultsFilePath);
    }

    public bool ApplyUserDefaults(string? overridePath = null)
    {
        string path = overridePath ?? UserDefaultsFilePath;
        var loaded = TryDeserialize(path, out int ver, out bool hasCheckUpdates);
        if (loaded == null) return false;
        MigrateVersion(loaded, ver, hasCheckUpdates);
        loaded.ValidateAndNormalize();
        CopyFrom(loaded);
        return true;
    }

    public static string? GetUserDefaultSkin(string? overridePath = null)
    {
        string path = overridePath ?? UserDefaultsFilePath;
        var loaded = TryDeserialize(path, out _, out _);
        return string.IsNullOrWhiteSpace(loaded?.SelectedSkin) ? null : loaded.SelectedSkin;
    }

    public void SetDefaultSkin(string skinName, string? userDefaultsOverridePath = null, string? settingsOverridePath = null)
    {
        SelectedSkin = skinName;
        Save(settingsOverridePath);

        string defPath = userDefaultsOverridePath ?? UserDefaultsFilePath;
        var existingDefaults = TryDeserialize(defPath, out int ver, out bool hasCheckUpdates);
        if (existingDefaults != null)
        {
            MigrateVersion(existingDefaults, ver, hasCheckUpdates);
            existingDefaults.SelectedSkin = skinName;
            existingDefaults.Save(defPath);
        }
        else
        {
            Save(defPath);
        }
    }

    public static AppSettings Load(string? overridePath = null)
    {
        string path = overridePath ?? SettingsFilePath;

        // Migrate legacy settings.json from exe directory to %LOCALAPPDATA%\OsuRender\settings.json on first run
        if (overridePath == null && !File.Exists(path) && File.Exists(LegacyLocalSettingsPath))
        {
            var legacy = TryDeserialize(LegacyLocalSettingsPath, out int legacyVer, out bool hasCu);
            if (legacy != null)
            {
                MigrateVersion(legacy, legacyVer, hasCu);
                legacy.ValidateAndNormalize();
                legacy.Save(path);
                return legacy;
            }
        }

        if (File.Exists(path))
        {
            var loaded = TryDeserialize(path, out int version, out bool hasCheckUpdates);
            if (loaded != null)
            {
                bool changed = MigrateVersion(loaded, version, hasCheckUpdates);
                loaded.ValidateAndNormalize();
                if (changed)
                    loaded.Save(path);
                return loaded;
            }
        }

        // First launch: if user defaults exist, seed from them
        if (overridePath == null && File.Exists(UserDefaultsFilePath))
        {
            var fromDefaults = TryDeserialize(UserDefaultsFilePath, out int defaultsVer, out bool hasCu);
            if (fromDefaults != null)
            {
                MigrateVersion(fromDefaults, defaultsVer, hasCu);
                fromDefaults.ValidateAndNormalize();
                fromDefaults.Save(path);
                return fromDefaults;
            }
        }

        var fresh = new AppSettings();
        fresh.ValidateAndNormalize();
        return fresh;
    }

    private static bool MigrateVersion(AppSettings loaded, int version, bool hasExplicitCheckUpdatesProp)
    {
        bool changed = false;
        if (version < 1)
        {
            loaded.BackgroundDim = DefaultBackgroundDim;
            loaded.MusicVolume = DefaultMusicVolume;
            loaded.HitsoundVolume = DefaultHitsoundVolume;
            changed = true;
        }
        if (version < 2)
        {
            // Move default OutputFolder out of install directory into Videos\OsuRender if still on old default
            string oldDefault = Path.Combine(AppContext.BaseDirectory, "Output");
            if (string.IsNullOrWhiteSpace(loaded.OutputFolder) ||
                loaded.OutputFolder.Equals(oldDefault, StringComparison.OrdinalIgnoreCase))
            {
                loaded.OutputFolder = GetDefaultOutputFolder();
            }
            changed = true;
        }
        if (version < 3)
        {
            if (string.IsNullOrWhiteSpace(loaded.UiLanguage))
                loaded.UiLanguage = "en";
            // Only default CheckUpdatesOnStartup = true when property was absent; preserve explicit false!
            if (!hasExplicitCheckUpdatesProp)
                loaded.CheckUpdatesOnStartup = true;
            changed = true;
        }
        if (version < 4)
        {
            loaded.ShowHitCounters = true;
            changed = true;
        }
        if (loaded.SettingsVersion < CurrentVersion)
        {
            loaded.SettingsVersion = CurrentVersion;
            changed = true;
        }
        return changed;
    }

    private static AppSettings? TryDeserialize(string path, out int version, out bool hasExplicitCheckUpdatesProp)
    {
        version = 0;
        hasExplicitCheckUpdatesProp = false;
        try
        {
            if (!File.Exists(path)) return null;
            var json = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
            if (doc.RootElement.TryGetProperty("SettingsVersion", out var vProp) && vProp.TryGetInt32(out int v))
                version = v;
            hasExplicitCheckUpdatesProp = doc.RootElement.TryGetProperty("CheckUpdatesOnStartup", out _);
            return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public void Save(string? overridePath = null)
    {
        ValidateAndNormalize();
        string path = overridePath ?? SettingsFilePath;
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(this, JsonOptions);
            string tmpPath = $"{path}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, path, overwrite: true);
        }
        catch
        {
            // Ignore write errors
        }
    }
}
