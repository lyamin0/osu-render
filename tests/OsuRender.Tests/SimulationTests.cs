using OsuRender.Core.Beatmaps;
using OsuRender.Core.Library;
using OsuRender.Core.Replays;
using OsuRender.Core.Simulation;
using Xunit;
using Xunit.Abstractions;

namespace OsuRender.Tests;

public class SimulationTests
{
    private readonly ITestOutputHelper _output;

    public SimulationTests(ITestOutputHelper output) => _output = output;

    private static string GetOsuPath() =>
        Environment.GetEnvironmentVariable("OSU_PATH") ?? @"A:\osu!";

    [Fact]
    public void AutoplayReplays_Achieve100Percent300AndMaxCombo()
    {
        string osuPath = GetOsuPath();
        if (!Directory.Exists(osuPath)) return;

        var index = OsuDbReader.ReadBeatmapIndex(Path.Combine(osuPath, "osu!.db"));
        var replayFiles = Directory.GetFiles(Path.Combine(osuPath, "Replays"), "*.osr").Take(8).ToList();

        int tested = 0;
        foreach (var rf in replayFiles)
        {
            var r = ReplayParser.ParseFile(rf, parseFrames: false);
            if (!index.TryGetValue(r.BeatmapMd5, out var entry)) continue;
            string mapFile = Path.Combine(osuPath, "Songs", entry.FolderName, entry.OsuFilename);
            if (!File.Exists(mapFile)) continue;

            var map = BeatmapParser.ParseFile(mapFile);
            if (map.Mode != 0) continue;

            var mods = r.Mods & (Mods.HardRock | Mods.Easy | Mods.DoubleTime | Mods.HalfTime | Mods.Hidden);
            var diff = DifficultyMods.PrepareBeatmapForMods(map, mods);
            var auto = ReplayWriter.GenerateAutoplay(map, mods);
            var sim = HitSimulator.Simulate(map, auto, diff);

            _output.WriteLine($"Autoplay {map.DisplayTitle} ({mods.ToShortString()}): 300={sim.Count300}/{map.HitObjects.Count}, 100={sim.Count100}, 50={sim.Count50}, Miss={sim.CountMiss}, Combo={sim.MaxCombo}/{map.MaxCombo}");
            Assert.Equal(map.HitObjects.Count, sim.Count300);
            Assert.Equal(0, sim.Count100);
            Assert.Equal(0, sim.Count50);
            Assert.Equal(0, sim.CountMiss);
            Assert.Equal(map.MaxCombo, sim.MaxCombo);
            tested++;
        }

        Assert.True(tested >= 5);
    }

    [Fact]
    public void RealReplays_MatchReplayHeaderCounts()
    {
        string osuPath = GetOsuPath();
        if (!Directory.Exists(osuPath)) return;

        var index = OsuDbReader.ReadBeatmapIndex(Path.Combine(osuPath, "osu!.db"));
        var replayFiles = Directory.GetFiles(Path.Combine(osuPath, "Replays"), "*.osr");

        int total = 0;
        int exactMatches = 0;
        int within2Matches = 0;

        foreach (var rf in replayFiles)
        {
            var r = ReplayParser.ParseFile(rf);
            if (r.GameMode != 0) continue;
            if (!index.TryGetValue(r.BeatmapMd5, out var entry)) continue;
            string mapFile = Path.Combine(osuPath, "Songs", entry.FolderName, entry.OsuFilename);
            if (!File.Exists(mapFile)) continue;

            var map = BeatmapParser.ParseFile(mapFile);
            if (map.Mode != 0) continue;

            var diff = DifficultyMods.PrepareBeatmapForMods(map, r.Mods);
            var sim = HitSimulator.Simulate(map, r, diff);

            // Detect failed/quit replays (last frame ends well before map end)
            double lastFrameTime = r.Frames[^1].Time;
            bool isPartialReplay = lastFrameTime < map.HitObjects[^1].Time - 500;
            int c300 = sim.Count300, c100 = sim.Count100, c50 = sim.Count50, cMiss = sim.CountMiss;
            if (isPartialReplay)
            {
                // In partial (failed/quit) replays, .osr header only counts objects judged before replay ended
                var judgedBeforeEnd = sim.Events
                    .Where(e => e.Kind == JudgementKind.HitObject && e.Time <= lastFrameTime + 100)
                    .ToList();
                c300 = judgedBeforeEnd.Count(e => e.Result == HitResult.Great);
                c100 = judgedBeforeEnd.Count(e => e.Result == HitResult.Ok);
                c50 = judgedBeforeEnd.Count(e => e.Result == HitResult.Meh);
                cMiss = judgedBeforeEnd.Count(e => e.Result == HitResult.Miss);
            }

            int d300 = Math.Abs(c300 - r.Count300);
            int d100 = Math.Abs(c100 - r.Count100);
            int d50 = Math.Abs(c50 - r.Count50);
            int dMiss = Math.Abs(cMiss - r.CountMiss);
            int maxDiff = Math.Max(Math.Max(d300, d100), Math.Max(d50, dMiss));
            int totalDiff = d300 + d100 + d50 + dMiss;

            total++;
            if (totalDiff == 0 && sim.MaxCombo == r.MaxCombo) exactMatches++;
            if (maxDiff <= 2) within2Matches++;

            string tag = totalDiff == 0 && sim.MaxCombo == r.MaxCombo ? "EXACT"
                : $"DIFF(d300={d300},d100={d100},d50={d50},dM={dMiss},dC={sim.MaxCombo - r.MaxCombo})";
            if (isPartialReplay) tag += " [PARTIAL/FAIL]";
            _output.WriteLine($"{Path.GetFileName(rf)} [{r.Mods.ToShortString()}]: Sim({c300}/{c100}/{c50}/{cMiss} {sim.MaxCombo}x) vs OSR({r.Count300}/{r.Count100}/{r.Count50}/{r.CountMiss} {r.MaxCombo}x) -> {tag}");
        }

        _output.WriteLine($"Summary: Exact={exactMatches}/{total}, Within2={within2Matches}/{total}");
        Assert.True(total > 0);
        Assert.True(within2Matches >= (int)(total * 0.85), $"Too many divergences: {within2Matches}/{total}");
    }
}
