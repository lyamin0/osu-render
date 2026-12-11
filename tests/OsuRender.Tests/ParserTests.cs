using System.Diagnostics;
using System.Text.Json;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Library;
using OsuRender.Core.Replays;
using Xunit;
using Xunit.Abstractions;

namespace OsuRender.Tests;

public class ParserTests
{
    private readonly ITestOutputHelper _output;

    public ParserTests(ITestOutputHelper output) => _output = output;

    private static string GetOsuPath() =>
        Environment.GetEnvironmentVariable("OSU_PATH") ?? @"A:\osu!";

    [Fact]
    public void ReplayWriter_RoundTrip_PreservesHeaderAndFrames()
    {
        var original = new Replay
        {
            GameMode = 0,
            GameVersion = 20250101,
            BeatmapMd5 = "0123456789abcdef0123456789abcdef",
            PlayerName = "TestPlayer",
            ReplayMd5 = "fedcba9876543210fedcba9876543210",
            Count300 = 150,
            Count100 = 5,
            Count50 = 1,
            CountGeki = 30,
            CountKatu = 2,
            CountMiss = 0,
            TotalScore = 1234567,
            MaxCombo = 321,
            PerfectCombo = false,
            Mods = Mods.Hidden | Mods.HardRock,
            Seed = 4242,
            Timestamp = new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc)
        };
        original.Frames.Add(new ReplayFrame(1000, 100.5f, 200.25f, ReplayKeys.K1));
        original.Frames.Add(new ReplayFrame(1016, 150f, 210f, ReplayKeys.None));

        using var ms = new MemoryStream();
        ReplayWriter.WriteStream(ms, original);
        ms.Position = 0;
        var parsed = ReplayParser.ParseStream(ms);

        Assert.Equal(original.PlayerName, parsed.PlayerName);
        Assert.Equal(original.BeatmapMd5, parsed.BeatmapMd5);
        Assert.Equal(original.Count300, parsed.Count300);
        Assert.Equal(original.Count100, parsed.Count100);
        Assert.Equal(original.Mods, parsed.Mods);
        Assert.Equal(original.Seed, parsed.Seed);
        Assert.Equal(original.Frames.Count, parsed.Frames.Count);
        Assert.Equal(100.5f, parsed.Frames[0].X, 2);
        Assert.Equal(ReplayKeys.K1, parsed.Frames[0].Keys);
    }

    [Fact]
    public void OsuDbAndRealReplays_ParseAndMatchBeatmaps()
    {
        string osuPath = GetOsuPath();
        if (!Directory.Exists(osuPath))
        {
            _output.WriteLine($"Skipped: {osuPath} not found");
            return;
        }

        string dbPath = Path.Combine(osuPath, "osu!.db");
        Assert.True(File.Exists(dbPath), "osu!.db missing");

        var index = OsuDbReader.ReadBeatmapIndex(dbPath);
        _output.WriteLine($"osu!.db entries: {index.Count}");
        Assert.True(index.Count > 100);

        var replayFiles = Directory.GetFiles(Path.Combine(osuPath, "Replays"), "*.osr");
        Assert.NotEmpty(replayFiles);

        int matched = 0;
        foreach (var rf in replayFiles)
        {
            var r = ReplayParser.ParseFile(rf);
            Assert.True(r.Frames.Count > 10, $"Replay {Path.GetFileName(rf)} has too few frames");
            for (int fi = 1; fi < r.Frames.Count; fi++)
            {
                Assert.True(r.Frames[fi].Time >= r.Frames[fi - 1].Time,
                    $"Replay {Path.GetFileName(rf)} non-monotonic frame {fi}: {r.Frames[fi - 1].Time} -> {r.Frames[fi].Time}");
            }
            if (index.TryGetValue(r.BeatmapMd5, out var entry))
            {
                string mapFile = Path.Combine(osuPath, "Songs", entry.FolderName, entry.OsuFilename);
                if (File.Exists(mapFile))
                {
                    var map = BeatmapParser.ParseFile(mapFile);
                    Assert.Equal(r.BeatmapMd5, map.Md5Hash, ignoreCase: true);
                    matched++;
                }
            }
        }

        _output.WriteLine($"Parsed {replayFiles.Length} replays, matched {matched} beatmaps by MD5.");
        Assert.True(matched >= replayFiles.Length - 2, $"Only {matched}/{replayFiles.Length} replays matched");
    }

    [Fact]
    public void BeatmapParser_MatchesRosuOracle_ObjectCountsAndMaxCombo()
    {
        string osuPath = GetOsuPath();
        if (!Directory.Exists(osuPath)) return;

        string dbPath = Path.Combine(osuPath, "osu!.db");
        var index = OsuDbReader.ReadBeatmapIndex(dbPath);
        var replayFiles = Directory.GetFiles(Path.Combine(osuPath, "Replays"), "*.osr").Take(12).ToList();

        string oracleScript = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "oracle", "rosu_oracle.py"));
        if (!File.Exists(oracleScript))
        {
            _output.WriteLine($"Oracle script missing at {oracleScript}");
            return;
        }

        int checkedMaps = 0;
        foreach (var rf in replayFiles)
        {
            var r = ReplayParser.ParseFile(rf, parseFrames: false);
            if (!index.TryGetValue(r.BeatmapMd5, out var entry)) continue;
            string mapFile = Path.Combine(osuPath, "Songs", entry.FolderName, entry.OsuFilename);
            if (!File.Exists(mapFile)) continue;

            var map = BeatmapParser.ParseFile(mapFile);
            if (map.Mode != 0) continue;

            var psi = new ProcessStartInfo("python")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            psi.ArgumentList.Add(oracleScript);
            psi.ArgumentList.Add(mapFile);
            using var proc = Process.Start(psi)!;
            string stdout = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit();
            if (proc.ExitCode != 0) continue;

            using var doc = JsonDocument.Parse(stdout);
            int oracleMaxCombo = doc.RootElement.GetProperty("max_combo").GetInt32();
            int oracleCircles = doc.RootElement.GetProperty("n_circles").GetInt32();
            int oracleSliders = doc.RootElement.GetProperty("n_sliders").GetInt32();
            int oracleSpinners = doc.RootElement.GetProperty("n_spinners").GetInt32();

            int circles = map.HitObjects.Count(o => o is HitCircle);
            int sliders = map.HitObjects.Count(o => o is Slider);
            int spinners = map.HitObjects.Count(o => o is Spinner);

            _output.WriteLine($"{map.DisplayTitle}: ours={map.MaxCombo} (C={circles},S={sliders},Sp={spinners}) vs rosu={oracleMaxCombo} (C={oracleCircles},S={oracleSliders},Sp={oracleSpinners})");
            Assert.Equal(oracleCircles, circles);
            Assert.Equal(oracleSliders, sliders);
            Assert.Equal(oracleSpinners, spinners);
            Assert.InRange(Math.Abs(map.MaxCombo - oracleMaxCombo), 0, 2);
            checkedMaps++;
        }

        Assert.True(checkedMaps >= 5);
    }
}
