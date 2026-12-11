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
        Assert.Equal(AppSettings.CurrentVersion, s.SettingsVersion);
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
}
