using System.Security.Cryptography;
using System.Text;
using OsuRender.App.Preview;
using OsuRender.Core.Audio;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Difficulty;
using OsuRender.Core.Library;
using OsuRender.Core.Settings;
using Xunit;

namespace OsuRender.Tests;

public class Stage2P1Tests
{
    [Theory]
    [InlineData(20140609, (byte)0x0D)]
    [InlineData(20191106, (byte)0x0D)]
    [InlineData(20250107, (byte)0x0C)]
    public void OsuDbReader_ReadsAllVersionsAndMarkersCorrectly(int version, byte srMarker)
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"osurender_db_{version}_{Guid.NewGuid():N}.db");
        try
        {
            WriteSyntheticOsuDb(tmp, version, srMarker, starRating: 5.75);
            var index = OsuDbReader.ReadBeatmapIndex(tmp);
            Assert.Single(index);
            Assert.True(index.TryGetValue("deadbeef12345678", out var entry));
            Assert.Equal("TestArtist", entry!.Artist);
            Assert.Equal("TestTitle", entry.Title);
            Assert.Equal("TestCreator", entry.Creator);
            Assert.Equal("Insane", entry.Difficulty);
            Assert.Equal("audio.mp3", entry.AudioFilename);
            Assert.Equal(5.75, entry.GetStarRating(Mods.None), 3);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void OsuDbReader_ThrowsOnCorruptCountsAndMarkers()
    {
        string tmpMarker = Path.Combine(Path.GetTempPath(), $"osurender_db_badm_{Guid.NewGuid():N}.db");
        string tmpTp = Path.Combine(Path.GetTempPath(), $"osurender_db_badtp_{Guid.NewGuid():N}.db");
        try
        {
            WriteSyntheticOsuDb(tmpMarker, 20250107, srMarker: 0x99, starRating: 4.0);
            Assert.Throws<InvalidDataException>(() => OsuDbReader.ReadBeatmapIndex(tmpMarker));

            WriteSyntheticOsuDb(tmpTp, 20191106, srMarker: 0x0D, starRating: 4.0, overrideTpCount: -5);
            Assert.Throws<InvalidDataException>(() => OsuDbReader.ReadBeatmapIndex(tmpTp));
        }
        finally
        {
            if (File.Exists(tmpMarker)) File.Delete(tmpMarker);
            if (File.Exists(tmpTp)) File.Delete(tmpTp);
        }
    }

    [Fact]
    public void OsuLibrary_ScanSongsWithCache_ParsesHeadersAndPersistsPerPathCache()
    {
        string tempOsu = Path.Combine(Path.GetTempPath(), $"osurender_lib_{Guid.NewGuid():N}");
        string songFolder = Path.Combine(tempOsu, "Songs", "12345 Song");
        Directory.CreateDirectory(songFolder);
        string osuFile = Path.Combine(songFolder, "map.osu");

        const string content = """
            osu file format v14

            [General]
            AudioFilename: track.ogg
            Mode: 0

            [Metadata]
            Title: Cache Song
            Artist: Cache Artist
            Creator: Cache Mapper
            Version: Hard

            [TimingPoints]
            0,500,4,1,0,100,1,0

            [HitObjects]
            256,192,1000,1,0,0:0:0:0:
            """;
        File.WriteAllText(osuFile, content, Encoding.UTF8);
        string expectedMd5 = Convert.ToHexString(MD5.HashData(File.ReadAllBytes(osuFile))).ToLowerInvariant();

        string normalized = Path.GetFullPath(tempOsu).ToUpperInvariant();
        string cacheHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..12].ToLowerInvariant();
        string cachePath = Path.Combine(AppSettings.AppDataDirectory, $"cache_{cacheHash}.json");

        try
        {
            var idx1 = OsuLibrary.LoadBeatmapIndex(tempOsu);
            Assert.Single(idx1);
            var e1 = idx1[expectedMd5];
            Assert.Equal("Cache Artist", e1.Artist);
            Assert.Equal("Cache Song", e1.Title);
            Assert.Equal("Cache Mapper", e1.Creator);
            Assert.Equal("Hard", e1.Difficulty);
            Assert.Equal("track.ogg", e1.AudioFilename);
            Assert.Equal(0, e1.Mode);
            Assert.True(File.Exists(cachePath));

            // Second load uses cached header metadata
            var idx2 = OsuLibrary.LoadBeatmapIndex(tempOsu);
            Assert.Single(idx2);
            Assert.Equal("Cache Mapper", idx2[expectedMd5].Creator);
        }
        finally
        {
            if (Directory.Exists(tempOsu)) Directory.Delete(tempOsu, recursive: true);
            if (File.Exists(cachePath)) File.Delete(cachePath);
        }
    }

    [Fact]
    public void PreviewPlayer_PlayPauseSeekAndDispose_WorkReliably()
    {
        var samples = new float[MixedAudio.SampleRate * MixedAudio.Channels * 2]; // 2 seconds
        var audio = new MixedAudio(samples, 0.0, 1.0);

        using var player = new PreviewPlayer(audio);
        player.Play();
        Thread.Sleep(65);
        double t1 = player.CurrentBeatmapMs;
        Assert.True(t1 > 10.0, $"Expected CurrentBeatmapMs to advance while playing, got {t1}");

        player.Pause();
        double paused1 = player.CurrentBeatmapMs;
        Thread.Sleep(45);
        double paused2 = player.CurrentBeatmapMs;
        Assert.Equal(paused1, paused2, 3);

        player.SeekBeatmapMs(1250.0);
        Assert.InRange(player.CurrentBeatmapMs, 1245.0, 1255.0);

        player.Dispose(); // verify idempotent Dispose
        player.Dispose();
    }

    [Fact]
    public void OsuDifficultyCalculator_CheckpointsMatchFullCalculation()
    {
        var sb = new StringBuilder();
        sb.AppendLine("osu file format v14\n[Difficulty]\nHPDrainRate:5\nCircleSize:4\nOverallDifficulty:8\nApproachRate:9\nSliderMultiplier:1.4\n[TimingPoints]\n0,350,4,1,0,100,1,0\n[HitObjects]");
        for (int i = 0; i < 40; i++)
        {
            int x = 100 + ((i * 37) % 300);
            int y = 100 + ((i * 53) % 180);
            sb.AppendLine($"{x},{y},{1000 + i * 180},1,0,0:0:0:0:");
        }

        var map = BeatmapParser.ParseString(sb.ToString());
        DifficultyMods.PrepareBeatmapForMods(map, Mods.DoubleTime);

        var full = OsuDifficultyCalculator.Calculate(map, Mods.DoubleTime);
        var cps = OsuDifficultyCalculator.CalculatePrefixCheckpoints(map, Mods.DoubleTime, stepObjects: 5);

        Assert.NotEmpty(cps);
        Assert.Equal(full.StarRating, cps[^1].Attrs.StarRating, 6);
        Assert.Equal(full.AimDifficulty, cps[^1].Attrs.AimDifficulty, 6);
        Assert.Equal(full.SpeedDifficulty, cps[^1].Attrs.SpeedDifficulty, 6);
        Assert.Equal(full.MaximumLegacyComboScore, cps[^1].Attrs.MaximumLegacyComboScore, 3);
    }

    private static void WriteSyntheticOsuDb(string path, int version, byte srMarker, double starRating, int overrideTpCount = 1)
    {
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs, Encoding.UTF8);

        bw.Write(version);
        bw.Write(1); // folderCount
        bw.Write(true);
        bw.Write(0L);
        WriteOsuString(bw, "PlayerName");
        bw.Write(1); // beatmapCount

        if (version < 20191106)
            bw.Write(128); // dummy entry size

        WriteOsuString(bw, "TestArtist");
        WriteOsuString(bw, "TestArtistUni");
        WriteOsuString(bw, "TestTitle");
        WriteOsuString(bw, "TestTitleUni");
        WriteOsuString(bw, "TestCreator");
        WriteOsuString(bw, "Insane");
        WriteOsuString(bw, "audio.mp3");
        WriteOsuString(bw, "deadbeef12345678");
        WriteOsuString(bw, "test.osu");
        bw.Write((byte)4); // ranked
        bw.Write((ushort)100);
        bw.Write((ushort)20);
        bw.Write((ushort)1);
        bw.Write(0L);

        bw.Write(9.0f);
        bw.Write(4.0f);
        bw.Write(5.0f);
        bw.Write(8.0f);
        bw.Write(1.4);

        // 4 star rating dicts (std + 3 empty modes)
        bw.Write(1); // std count
        bw.Write((byte)0x08);
        bw.Write(0); // NM key
        bw.Write(srMarker);
        if (srMarker == 0x0C) bw.Write((float)starRating);
        else bw.Write(starRating);

        for (int m = 1; m < 4; m++)
            bw.Write(0);

        bw.Write(60);
        bw.Write(65000);
        bw.Write(1000);

        bw.Write(overrideTpCount);
        if (overrideTpCount > 0)
        {
            for (int t = 0; t < overrideTpCount; t++)
            {
                bw.Write(500.0);
                bw.Write(0.0);
                bw.Write(true);
            }
        }

        bw.Write(101);
        bw.Write(10);
        bw.Write(0);
        bw.Write((byte)0);
        bw.Write((byte)0);
        bw.Write((byte)0);
        bw.Write((byte)0);
        bw.Write((short)0);
        bw.Write(0.7f);
        bw.Write((byte)0); // std
        WriteOsuString(bw, "");
        WriteOsuString(bw, "");
        bw.Write((short)0);
        WriteOsuString(bw, "");
        bw.Write(false);
        bw.Write(0L);
        bw.Write(false);
        WriteOsuString(bw, "10 Test");
        bw.Write(0L);
        bw.Write(false);
        bw.Write(false);
        bw.Write(false);
        bw.Write(false);
        bw.Write(false);
        bw.Write(0);
        bw.Write((byte)0);
    }

    private static void WriteOsuString(BinaryWriter bw, string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            bw.Write((byte)0x00);
            return;
        }
        bw.Write((byte)0x0B);
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        uint len = (uint)bytes.Length;
        do
        {
            byte b = (byte)(len & 0x7F);
            len >>= 7;
            if (len != 0) b |= 0x80;
            bw.Write(b);
        } while (len != 0);
        bw.Write(bytes);
    }
}
