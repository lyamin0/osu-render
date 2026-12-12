using OsuRender.Core.Settings;
using Xunit;

namespace OsuRender.Tests;

public class SettingsTests
{
    [Fact]
    public void DefaultSettings_HaveExpectedDimAndVolumes()
    {
        var s = new AppSettings();
        Assert.Equal(0.9f, s.BackgroundDim, 3);
        Assert.Equal(0.7f, s.MusicVolume, 3);
        Assert.Equal(0.5f, s.HitsoundVolume, 3);
        Assert.Equal("en", s.UiLanguage);
        Assert.True(s.CheckUpdatesOnStartup);
        Assert.Equal(AppSettings.CurrentVersion, s.SettingsVersion);
        Assert.Equal(4, AppSettings.CurrentVersion);
        Assert.Contains("OsuRender", AppSettings.SettingsFilePath);
    }

    [Fact]
    public void Load_MigratesLegacyV0Settings_ToNewDefaults()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"osurender_settings_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tmp, """
                {
                  "OsuPath": "A:\\osu!",
                  "BackgroundDim": 0.8,
                  "MusicVolume": 0.7,
                  "HitsoundVolume": 0.7
                }
                """);

            var loaded = AppSettings.Load(tmp);
            Assert.Equal(@"A:\osu!", loaded.OsuPath);
            Assert.Equal(AppSettings.CurrentVersion, loaded.SettingsVersion);
            Assert.Equal(0.9f, loaded.BackgroundDim, 3);
            Assert.Equal(0.7f, loaded.MusicVolume, 3);
            Assert.Equal(0.5f, loaded.HitsoundVolume, 3);

            // Subsequent user changes should persist without being overwritten
            loaded.BackgroundDim = 0.65f;
            loaded.SelectedSkin = "WhiteCat";
            loaded.Save(tmp);
            var reloaded = AppSettings.Load(tmp);
            Assert.Equal(0.65f, reloaded.BackgroundDim, 3);
            Assert.Equal("WhiteCat", reloaded.SelectedSkin);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void UserDefaults_SaveApplyAndSetDefaultSkin_WorkEndToEnd()
    {
        string tmpSettings = Path.Combine(Path.GetTempPath(), $"osurender_s_{Guid.NewGuid():N}.json");
        string tmpDefaults = Path.Combine(Path.GetTempPath(), $"osurender_d_{Guid.NewGuid():N}.json");
        try
        {
            var s = new AppSettings
            {
                OsuPath = @"A:\osu!",
                SelectedSkin = "MyFavSkin",
                VideoWidth = 2560,
                VideoHeight = 1440,
                Fps = 120,
                BackgroundDim = 0.95f,
                MusicVolume = 0.65f,
                HitsoundVolume = 0.45f,
                ShowKeyOverlay = false
            };

            s.SaveAsUserDefaults(tmpDefaults);
            Assert.True(AppSettings.HasUserDefaults(tmpDefaults));
            Assert.Equal("MyFavSkin", AppSettings.GetUserDefaultSkin(tmpDefaults));

            // Change skin default specifically
            s.SetDefaultSkin("WhiteCat", tmpDefaults, tmpSettings);
            Assert.Equal("WhiteCat", AppSettings.GetUserDefaultSkin(tmpDefaults));

            // Modify settings temporarily, then restore user defaults
            s.SelectedSkin = "TempSkin";
            s.Fps = 30;
            s.BackgroundDim = 0.2f;
            s.ShowKeyOverlay = true;

            Assert.True(s.ApplyUserDefaults(tmpDefaults));
            Assert.Equal("WhiteCat", s.SelectedSkin);
            Assert.Equal(2560, s.VideoWidth);
            Assert.Equal(120, s.Fps);
            Assert.Equal(0.95f, s.BackgroundDim, 3);
            Assert.False(s.ShowKeyOverlay);

            // Factory reset preserves OsuPath
            s.ResetToFactoryDefaults();
            Assert.Equal(@"A:\osu!", s.OsuPath);
            Assert.Equal(0.9f, s.BackgroundDim, 3);
            Assert.Equal(0.7f, s.MusicVolume, 3);
            Assert.Equal(0.5f, s.HitsoundVolume, 3);
            Assert.Equal(60, s.Fps);
        }
        finally
        {
            if (File.Exists(tmpSettings)) File.Delete(tmpSettings);
            if (File.Exists(tmpDefaults)) File.Delete(tmpDefaults);
        }
    }

    [Fact]
    public void Load_MigratesV2ToV3_PreservesSettingsAndSetsNewDefaults()
    {
        string tmpDefault = Path.Combine(Path.GetTempPath(), $"osurender_v2_def_{Guid.NewGuid():N}.json");
        string tmpExplicit = Path.Combine(Path.GetTempPath(), $"osurender_v2_exp_{Guid.NewGuid():N}.json");
        string tmpFuture = Path.Combine(Path.GetTempPath(), $"osurender_v99_{Guid.NewGuid():N}.json");
        try
        {
            // v2 omitting CheckUpdatesOnStartup enables it during migration
            File.WriteAllText(tmpDefault, """
                {
                  "SettingsVersion": 2,
                  "OsuPath": "D:\\Games\\osu!",
                  "SelectedSkin": "CustomSkin",
                  "BackgroundDim": 0.75,
                  "MusicVolume": 0.6,
                  "HitsoundVolume": 0.4,
                  "UiLanguage": "   ",
                }
                """);

            var loadedDefault = AppSettings.Load(tmpDefault);
            Assert.Equal(4, loadedDefault.SettingsVersion);
            Assert.Equal(@"D:\Games\osu!", loadedDefault.OsuPath);
            Assert.Equal("CustomSkin", loadedDefault.SelectedSkin);
            Assert.Equal(0.75f, loadedDefault.BackgroundDim, 3);
            Assert.Equal(0.6f, loadedDefault.MusicVolume, 3);
            Assert.Equal(0.4f, loadedDefault.HitsoundVolume, 3);
            Assert.Equal("en", loadedDefault.UiLanguage);
            Assert.True(loadedDefault.CheckUpdatesOnStartup);

            // v2 explicitly disabling CheckUpdatesOnStartup preserves false
            File.WriteAllText(tmpExplicit, """
                {
                  "SettingsVersion": 2,
                  "UiLanguage": "ru",
                  "CheckUpdatesOnStartup": false,
                  "TrailStyle": "UnknownEnumValueFromFuture",
                  "SliderBodyOpacity": 5.0
                }
                """);

            var loadedExplicit = AppSettings.Load(tmpExplicit);
            Assert.Equal(4, loadedExplicit.SettingsVersion);
            Assert.Equal("ru", loadedExplicit.UiLanguage);
            Assert.False(loadedExplicit.CheckUpdatesOnStartup);
            Assert.Equal(CursorTrailStyle.OsuAuthentic, loadedExplicit.TrailStyle);
            Assert.Equal(1f, loadedExplicit.SliderBodyOpacity, 3);

            // v99 should not be downgraded and v3 changes should persist
            File.WriteAllText(tmpFuture, """
                {
                  "SettingsVersion": 99,
                  "UiLanguage": "ru"
                }
                """);
            var loadedFuture = AppSettings.Load(tmpFuture);
            Assert.Equal(99, loadedFuture.SettingsVersion);

            loadedExplicit.Save(tmpExplicit);
            var reloaded = AppSettings.Load(tmpExplicit);
            Assert.Equal(4, reloaded.SettingsVersion);
            Assert.Equal("ru", reloaded.UiLanguage);
            Assert.False(reloaded.CheckUpdatesOnStartup);
        }
        finally
        {
            if (File.Exists(tmpDefault)) File.Delete(tmpDefault);
            if (File.Exists(tmpExplicit)) File.Delete(tmpExplicit);
            if (File.Exists(tmpFuture)) File.Delete(tmpFuture);
        }
    }

    [Fact]
    public void CopyFrom_CopiesLanguageAndUpdateToggle_WithFallback()
    {
        var source = new AppSettings
        {
            UiLanguage = "ru",
            CheckUpdatesOnStartup = false
        };
        var target = new AppSettings();
        target.CopyFrom(source);

        Assert.Equal("ru", target.UiLanguage);
        Assert.False(target.CheckUpdatesOnStartup);

        source.UiLanguage = "   ";
        source.CheckUpdatesOnStartup = true;
        target.CopyFrom(source);

        Assert.Equal("en", target.UiLanguage);
        Assert.True(target.CheckUpdatesOnStartup);
    }
}
