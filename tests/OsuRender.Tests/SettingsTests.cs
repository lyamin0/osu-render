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
            loaded.Save(tmp);
            var reloaded = AppSettings.Load(tmp);
            Assert.Equal(0.65f, reloaded.BackgroundDim, 3);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }
}
