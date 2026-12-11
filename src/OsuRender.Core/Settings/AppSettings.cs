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
    public const int CurrentVersion = 1;
    public const float DefaultBackgroundDim = 0.9f;
    public const float DefaultMusicVolume = 0.7f;
    public const float DefaultHitsoundVolume = 0.5f;

    public int SettingsVersion { get; set; } = CurrentVersion;

    public string OsuPath { get; set; } = string.Empty;
    public string OutputFolder { get; set; } = Path.Combine(AppContext.BaseDirectory, "Output");
    public string SelectedSkin { get; set; } = string.Empty;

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

    public static string SettingsFilePath => Path.Combine(AppContext.BaseDirectory, "settings.json");

    public void ResetVisualAndAudioDefaults()
    {
        BackgroundDim = DefaultBackgroundDim;
        MusicVolume = DefaultMusicVolume;
        HitsoundVolume = DefaultHitsoundVolume;
        CursorSize = 1.0f;
        CursorTrailLength = 1.0f;
        SnakingSliders = true;
    }

    public static AppSettings Load(string? overridePath = null)
    {
        string path = overridePath ?? SettingsFilePath;
        try
        {
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                // Detect legacy settings files without SettingsVersion
                using var doc = JsonDocument.Parse(json);
                int version = doc.RootElement.TryGetProperty("SettingsVersion", out var vProp) && vProp.TryGetInt32(out int v) ? v : 0;

                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded != null)
                {
                    if (version < CurrentVersion)
                    {
                        loaded.BackgroundDim = DefaultBackgroundDim;
                        loaded.MusicVolume = DefaultMusicVolume;
                        loaded.HitsoundVolume = DefaultHitsoundVolume;
                        loaded.SettingsVersion = CurrentVersion;
                        loaded.Save(path);
                    }
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to default settings if settings.json is corrupt
        }
        return new AppSettings();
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
