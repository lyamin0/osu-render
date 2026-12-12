using OsuRender.Core.Library;
using OsuRender.Core.Updates;
using Xunit;

namespace OsuRender.Tests;

public class UpdaterAndLibraryTests
{
    [Theory]
    [InlineData("v1.1.0", 1, 1, 0)]
    [InlineData("V2.3.4", 2, 3, 4)]
    [InlineData("1.2.3", 1, 2, 3)]
    [InlineData("1.5", 1, 5, 0)]
    [InlineData("1.1.0.0", 1, 1, 0)]
    [InlineData("v1.2.3-beta.1+build42", 1, 2, 3)]
    [InlineData("  v3.0.1-rc1  ", 3, 0, 1)]
    public void ParseVersion_ParsesValidVersions(string raw, int major, int minor, int build)
    {
        var v = AppUpdater.ParseVersion(raw);
        Assert.NotNull(v);
        Assert.Equal(new Version(major, minor, build), v);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-version")]
    [InlineData("v1")]
    public void ParseVersion_ReturnsNullForInvalid(string? raw)
    {
        Assert.Null(AppUpdater.ParseVersion(raw));
    }

    [Theory]
    [InlineData("1.0.0", "v1.1.0", true)]
    [InlineData("1.0.0.0", "v1.1.0", true)]
    [InlineData("1.1.0", "v1.1.1", true)]
    [InlineData("1.1.0", "v2.0.0-beta1", true)]
    [InlineData("1.2.0-beta.1", "v1.2.0", true)]
    [InlineData("1.2.0", "v1.2.0-beta.1", false)]
    [InlineData("1.1.0", "v1.1.0", false)]
    [InlineData("1.1.0.0", "v1.1.0", false)]
    [InlineData("1.2.0", "v1.1.0", false)]
    [InlineData("invalid", "v1.1.0", false)]
    [InlineData("1.0.0", "invalid", false)]
    public void IsNewerVersion_ComparesCorrectly(string current, string latest, bool expected)
    {
        Assert.Equal(expected, AppUpdater.IsNewerVersion(current, latest));
    }

    [Fact]
    public void ParseLatestReleaseJson_ReturnsUpdateInfo_WhenNewerAndAssetPresent()
    {
        const string json = """
            {
              "tag_name": "v1.2.0",
              "html_url": "https://github.com/lyamin0/osu-render/releases/tag/v1.2.0",
              "body": "Bug fixes and improvements",
              "assets": [
                {
                  "name": "checksums.txt",
                  "browser_download_url": "https://github.com/lyamin0/osu-render/releases/download/v1.2.0/checksums.txt",
                  "size": 128
                },
                {
                  "name": "osurender-setup.exe",
                  "browser_download_url": "https://github.com/lyamin0/osu-render/releases/download/v1.2.0/OsuRender-Setup.exe",
                  "size": 52428800
                }
              ]
            }
            """;

        var info = AppUpdater.ParseLatestReleaseJson(json, "1.1.0");
        Assert.NotNull(info);
        Assert.Equal("v1.2.0", info!.VersionTag);
        Assert.Equal(new Version(1, 2, 0), info.Version);
        Assert.Equal("https://github.com/lyamin0/osu-render/releases/tag/v1.2.0", info.HtmlUrl);
        Assert.Equal("Bug fixes and improvements", info.ReleaseNotes);
        Assert.Equal("https://github.com/lyamin0/osu-render/releases/download/v1.2.0/OsuRender-Setup.exe", info.AssetDownloadUrl);
        Assert.Equal("https://github.com/lyamin0/osu-render/releases/download/v1.2.0/checksums.txt", info.ChecksumDownloadUrl);
        Assert.Equal(52428800L, info.AssetSizeBytes);
    }

    [Fact]
    public void ParseLatestReleaseJson_AllowsMissingChecksums_ButRejectsUntrustedHostAndPrerelease()
    {
        const string missingChecksum = """
            {
              "tag_name": "v1.2.0",
              "html_url": "https://github.com/lyamin0/osu-render/releases/tag/v1.2.0",
              "assets": [
                {
                  "name": "OsuRender-Setup.exe",
                  "browser_download_url": "https://github.com/lyamin0/osu-render/releases/download/v1.2.0/OsuRender-Setup.exe",
                  "size": 52428800
                }
              ]
            }
            """;
        var noChecksumInfo = AppUpdater.ParseLatestReleaseJson(missingChecksum, "1.1.0");
        Assert.NotNull(noChecksumInfo);
        Assert.Equal("v1.2.0", noChecksumInfo!.VersionTag);
        Assert.Equal(string.Empty, noChecksumInfo.ChecksumDownloadUrl);
        Assert.Equal(52428800L, noChecksumInfo.AssetSizeBytes);

        const string untrustedHost = """
            {
              "tag_name": "v1.2.0",
              "html_url": "https://github.com/lyamin0/osu-render/releases/tag/v1.2.0",
              "assets": [
                {
                  "name": "checksums.txt",
                  "browser_download_url": "https://github.com/lyamin0/osu-render/releases/download/v1.2.0/checksums.txt",
                  "size": 128
                },
                {
                  "name": "OsuRender-Setup.exe",
                  "browser_download_url": "https://evil.example.com/OsuRender-Setup.exe",
                  "size": 52428800
                }
              ]
            }
            """;
        Assert.Null(AppUpdater.ParseLatestReleaseJson(untrustedHost, "1.1.0"));

        const string prerelease = """
            {
              "tag_name": "v1.2.0-rc1",
              "prerelease": true,
              "html_url": "https://github.com/lyamin0/osu-render/releases/tag/v1.2.0-rc1",
              "assets": [
                {
                  "name": "checksums.txt",
                  "browser_download_url": "https://github.com/lyamin0/osu-render/releases/download/v1.2.0/checksums.txt",
                  "size": 128
                },
                {
                  "name": "OsuRender-Setup.exe",
                  "browser_download_url": "https://github.com/lyamin0/osu-render/releases/download/v1.2.0/OsuRender-Setup.exe",
                  "size": 52428800
                }
              ]
            }
            """;
        Assert.Null(AppUpdater.ParseLatestReleaseJson(prerelease, "1.1.0"));

        const string checksumContent = "a3f5c0123456789abcdef0123456789abcdef0123456789abcdef0123456789b  OsuRender-Setup.exe\n";
        Assert.Equal(
            "a3f5c0123456789abcdef0123456789abcdef0123456789abcdef0123456789b",
            AppUpdater.ParseSha256FromChecksums(checksumContent, "OsuRender-Setup.exe"));
    }

    [Fact]
    public void ParseLatestReleaseJson_ReturnsNull_WhenEqualOrOlder()
    {
        const string json = """
            {
              "tag_name": "v1.1.0",
              "html_url": "https://github.com/lyamin0/osu-render/releases/tag/v1.1.0",
              "body": "Same release",
              "assets": [
                {
                  "name": "OsuRender-Setup.exe",
                  "browser_download_url": "https://example.com/OsuRender-Setup.exe",
                  "size": 1000
                }
              ]
            }
            """;

        Assert.Null(AppUpdater.ParseLatestReleaseJson(json, "1.1.0"));
        Assert.Null(AppUpdater.ParseLatestReleaseJson(json, "1.2.0"));
    }

    [Fact]
    public void ParseLatestReleaseJson_ReturnsNull_WhenInstallerAssetMissing()
    {
        const string json = """
            {
              "tag_name": "v2.0.0",
              "html_url": "https://github.com/lyamin0/osu-render/releases/tag/v2.0.0",
              "body": "Source only",
              "assets": [
                {
                  "name": "OsuRender-Portable.zip",
                  "browser_download_url": "https://example.com/OsuRender-Portable.zip",
                  "size": 1000
                }
              ]
            }
            """;

        Assert.Null(AppUpdater.ParseLatestReleaseJson(json, "1.0.0"));
    }

    [Fact]
    public void IsValidOsuDir_ChecksMarkers()
    {
        Assert.False(OsuLibrary.IsValidOsuDir(null));
        Assert.False(OsuLibrary.IsValidOsuDir(""));
        Assert.False(OsuLibrary.IsValidOsuDir(Path.Combine(Path.GetTempPath(), $"missing_{Guid.NewGuid():N}")));

        string root = Path.Combine(Path.GetTempPath(), $"osudir_test_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(root);
            Assert.False(OsuLibrary.IsValidOsuDir(root));

            // With osu!.db
            string dbDir = Path.Combine(root, "with_db");
            Directory.CreateDirectory(dbDir);
            File.WriteAllBytes(Path.Combine(dbDir, "osu!.db"), Array.Empty<byte>());
            Assert.True(OsuLibrary.IsValidOsuDir(dbDir));

            // With osu!.exe
            string exeDir = Path.Combine(root, "with_exe");
            Directory.CreateDirectory(exeDir);
            File.WriteAllBytes(Path.Combine(exeDir, "osu!.exe"), Array.Empty<byte>());
            Assert.True(OsuLibrary.IsValidOsuDir(exeDir));

            // With Songs folder
            string songsDir = Path.Combine(root, "with_songs");
            Directory.CreateDirectory(Path.Combine(songsDir, "Songs"));
            Assert.True(OsuLibrary.IsValidOsuDir(songsDir));

            // osu!lazer folder (osu!.exe + osu.Game.dll, no Songs/osu!.db) must be rejected
            string lazerDir = Path.Combine(root, "osulazer");
            Directory.CreateDirectory(lazerDir);
            File.WriteAllBytes(Path.Combine(lazerDir, "osu!.exe"), Array.Empty<byte>());
            File.WriteAllBytes(Path.Combine(lazerDir, "osu.Game.dll"), Array.Empty<byte>());
            Assert.False(OsuLibrary.IsValidOsuDir(lazerDir));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void DetectOsuPath_SkipsEmptyTempFolder_AndAcceptsValidConfiguredDir()
    {
        string root = Path.Combine(Path.GetTempPath(), $"detect_test_{Guid.NewGuid():N}");
        try
        {
            string emptyDir = Path.Combine(root, "empty");
            Directory.CreateDirectory(emptyDir);

            // Empty folder must NOT be returned as detected path
            string detectedFromEmpty = OsuLibrary.DetectOsuPath(emptyDir);
            Assert.NotEqual(emptyDir, detectedFromEmpty, StringComparer.OrdinalIgnoreCase);

            // Valid configured folder MUST be returned immediately
            string validDir = Path.Combine(root, "valid");
            Directory.CreateDirectory(Path.Combine(validDir, "Songs"));
            string detectedFromValid = OsuLibrary.DetectOsuPath(validDir);
            Assert.Equal(validDir, detectedFromValid);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ResolveSongsDirectory_ReadsCustomBeatmapDirectoryFromCfg_AndFallsBackToSongs()
    {
        string root = Path.Combine(Path.GetTempPath(), $"songs_cfg_test_{Guid.NewGuid():N}");
        try
        {
            string osuDir = Path.Combine(root, "osu!");
            string customAbsSongs = Path.Combine(root, "CustomBeatmaps");
            string customRelSongs = Path.Combine(osuDir, "MyMaps");
            Directory.CreateDirectory(osuDir);
            Directory.CreateDirectory(customAbsSongs);
            Directory.CreateDirectory(customRelSongs);

            // No cfg -> fallback to osu!\Songs
            Assert.Equal(Path.Combine(osuDir, "Songs"), OsuLibrary.ResolveSongsDirectory(osuDir));

            // Absolute BeatmapDirectory in osu!.TestUser.cfg
            string cfgPath = Path.Combine(osuDir, "osu!.TestUser.cfg");
            File.WriteAllText(cfgPath, $"""
                # osu! configuration
                Username = TestUser
                BeatmapDirectory = {customAbsSongs}
                """);
            Assert.Equal(customAbsSongs, OsuLibrary.ResolveSongsDirectory(osuDir));

            // Relative BeatmapDirectory in osu!.TestUser.cfg
            File.WriteAllText(cfgPath, """
                Username = TestUser
                BeatmapDirectory = MyMaps
                """);
            Assert.Equal(customRelSongs, OsuLibrary.ResolveSongsDirectory(osuDir));

            // Non-existent BeatmapDirectory -> fallback to osu!\Songs
            File.WriteAllText(cfgPath, """
                Username = TestUser
                BeatmapDirectory = DoesNotExistFolder
                """);
            Assert.Equal(Path.Combine(osuDir, "Songs"), OsuLibrary.ResolveSongsDirectory(osuDir));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
