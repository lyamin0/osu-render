using System.Text.Json;
using System.Text.Json.Serialization;

namespace OsuRender.Core.Settings;

public enum VideoCodecType
{
    AutoNvenc,
    H264Nvenc,
    HevcNvenc,
    LibX264
}

public sealed class AppSettings
{
    public const int CurrentVersion = 3;
    public const float DefaultBackgroundDim = 0.9f;
    public const float DefaultMusicVolume = 0.7f;
    public const float DefaultHitsoundVolume = 0.5f;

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
    public int Quality { get; set; } = 20;

    public float MusicVolume { get; set; } = DefaultMusicVolume;
    public float HitsoundVolume { get; set; } = DefaultHitsoundVolume;

    public float BackgroundDim { get; set; } = DefaultBackgroundDim;
    public float CursorSize { get; set; } = 1.0f;
    public float CursorTrailLength { get; set; } = 1.0f;
    public bool UseBeatmapSkin { get; set; } = false;
    public bool UseBeatmapHitsounds { get; set; } = true;
    public bool SnakingSliders { get; set; } = true;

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

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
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

    public void CopyFrom(AppSettings source)
    {
        SettingsVersion = CurrentVersion;
        if (!string.IsNullOrWhiteSpace(source.OsuPath))
            OsuPath = source.OsuPath;
        OutputFolder = string.IsNullOrWhiteSpace(source.OutputFolder) ? GetDefaultOutputFolder() : source.OutputFolder;
        SelectedSkin = source.SelectedSkin;
        UiLanguage = string.IsNullOrWhiteSpace(source.UiLanguage) ? "en" : source.UiLanguage;
        CheckUpdatesOnStartup = source.CheckUpdatesOnStartup;

        VideoWidth = source.VideoWidth;
        VideoHeight = source.VideoHeight;
        Fps = source.Fps;
        Codec = source.Codec;
        Quality = source.Quality;

        MusicVolume = source.MusicVolume;
        HitsoundVolume = source.HitsoundVolume;
        BackgroundDim = source.BackgroundDim;
        CursorSize = source.CursorSize;
        CursorTrailLength = source.CursorTrailLength;
        UseBeatmapSkin = source.UseBeatmapSkin;
        UseBeatmapHitsounds = source.UseBeatmapHitsounds;
        SnakingSliders = source.SnakingSliders;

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
    }

    public void ResetVisualAndAudioDefaults()
    {
        BackgroundDim = DefaultBackgroundDim;
        MusicVolume = DefaultMusicVolume;
        HitsoundVolume = DefaultHitsoundVolume;
        CursorSize = 1.0f;
        CursorTrailLength = 1.0f;
        SnakingSliders = true;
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
        var loaded = TryDeserialize(path, out _);
        if (loaded == null) return false;
        CopyFrom(loaded);
        return true;
    }

    public static string? GetUserDefaultSkin(string? overridePath = null)
    {
        string path = overridePath ?? UserDefaultsFilePath;
        var loaded = TryDeserialize(path, out _);
        return string.IsNullOrWhiteSpace(loaded?.SelectedSkin) ? null : loaded.SelectedSkin;
    }

    public void SetDefaultSkin(string skinName, string? userDefaultsOverridePath = null, string? settingsOverridePath = null)
    {
        SelectedSkin = skinName;
        Save(settingsOverridePath);

        string defPath = userDefaultsOverridePath ?? UserDefaultsFilePath;
        var existingDefaults = TryDeserialize(defPath, out _);
        if (existingDefaults != null)
        {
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
            var legacy = TryDeserialize(LegacyLocalSettingsPath, out int legacyVer);
            if (legacy != null)
            {
                MigrateVersion(legacy, legacyVer);
                legacy.Save(path);
                return legacy;
            }
        }

        if (File.Exists(path))
        {
            var loaded = TryDeserialize(path, out int version);
            if (loaded != null)
            {
                if (MigrateVersion(loaded, version))
                    loaded.Save(path);
                return loaded;
            }
        }

        // First launch: if user defaults exist, seed from them
        if (overridePath == null && File.Exists(UserDefaultsFilePath))
        {
            var fromDefaults = TryDeserialize(UserDefaultsFilePath, out int defaultsVer);
            if (fromDefaults != null)
            {
                MigrateVersion(fromDefaults, defaultsVer);
                fromDefaults.Save(path);
                return fromDefaults;
            }
        }

        return new AppSettings();
    }

    private static bool MigrateVersion(AppSettings loaded, int version)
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
            loaded.CheckUpdatesOnStartup = true;
            changed = true;
        }
        if (loaded.SettingsVersion != CurrentVersion)
        {
            loaded.SettingsVersion = CurrentVersion;
            changed = true;
        }
        return changed;
    }

    private static AppSettings? TryDeserialize(string path, out int version)
    {
        version = 0;
        try
        {
            if (!File.Exists(path)) return null;
            var json = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("SettingsVersion", out var vProp) && vProp.TryGetInt32(out int v))
                version = v;
            return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public void Save(string? overridePath = null)
    {
        string path = overridePath ?? SettingsFilePath;
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(this, JsonOptions);
            File.WriteAllText(path, json);
        }
        catch
        {
            // Ignore write errors
        }
    }
}
