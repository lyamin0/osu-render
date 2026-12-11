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

    [Fact]
    public void Diagnose_SpecificReplays()
    {
        string osuPath = GetOsuPath();
        if (!Directory.Exists(osuPath)) return;
        var index = OsuDbReader.ReadBeatmapIndex(Path.Combine(osuPath, "osu!.db"));

        foreach (var pattern in new[] { "*HIBANA*", "*bbydoll*[choose me]*(2026-01-31) Osu-1*" })
        {
            var rf = Directory.GetFiles(Path.Combine(osuPath, "Replays"), pattern).FirstOrDefault();
            if (rf == null) continue;
            var r = ReplayParser.ParseFile(rf);
            var entry = index[r.BeatmapMd5];
            var map = BeatmapParser.ParseFile(Path.Combine(osuPath, "Songs", entry.FolderName, entry.OsuFilename));
            var diff = DifficultyMods.PrepareBeatmapForMods(map, r.Mods);
            var sim = HitSimulator.Simulate(map, r, diff);

            _output.WriteLine($"=== {Path.GetFileName(rf)} | CS={diff.CS} AR={diff.AR} OD={diff.OD} R={diff.CircleRadius:F2} HW300={diff.HitWindow300:F1} HW100={diff.HitWindow100:F1} HW50={diff.HitWindow50:F1} ===");
            _output.WriteLine($"First 5 frames: " + string.Join("; ", r.Frames.Take(5).Select(f => $"t={f.Time:F0} ({f.X:F1},{f.Y:F1}) k={f.Keys}")));
            _output.WriteLine($"First 3 objs: " + string.Join("; ", map.HitObjects.Take(3).Select(o => $"{o.GetType().Name} t={o.Time:F0} ({o.X},{o.Y})")));
            int shown = 0;
            foreach (var ev in sim.Events)
            {
                if (ev.Result == HitResult.Miss || (shown < 10 && ev.Result != HitResult.Great && ev.Result != HitResult.SliderTick && ev.Result != HitResult.SliderRepeat && ev.Result != HitResult.SliderEnd))
                {
                    _output.WriteLine($"  @{ev.Time:F0} {ev.HitObject.GetType().Name}(t={ev.HitObject.Time:F0}..{ev.HitObject.EndTime:F0}) {ev.Kind} -> {ev.Result} err={ev.HitErrorMs:F1}ms");
                    if (++shown >= 35) break;
                }
            }
            if (pattern.Contains("bbydoll"))
            {
                for (int si = 0; si < 2; si++)
                {
                    var s = (Slider)map.HitObjects[si];
                    _output.WriteLine($"  Slider[{si}] t={s.Time:F1}..{s.EndTime:F1} rep={s.Repeats} len={s.PixelLength:F1} pathLen={s.Path.TotalLength:F1} pts={s.Path.Points.Count} stack={s.StackHeight} pos=({s.X},{s.Y})");
                    _output.WriteLine($"    cp: " + string.Join(" -> ", s.ControlPoints.Select(p => $"({p.X},{p.Y})")));
                    _output.WriteLine($"    ball@mid={s.PositionAtTime((s.Time + s.EndTime)/2, diff.StackOffset)} ball@lastTick={s.PositionAtTime(s.LegacyLastTickTime, diff.StackOffset)}");
                }
            }
            if (pattern.Contains("HIBANA"))
            {
                var misses = sim.Events.Where(e => e.Result == HitResult.Miss && e.Kind == JudgementKind.HitObject).Take(15);
                _output.WriteLine("  HIBANA first 15 HitObject misses:");
                foreach (var m in misses)
                    _output.WriteLine($"    @{m.Time:F0} obj@{m.HitObject.Time:F0} ({m.Position.X:F0},{m.Position.Y:F0}) err={m.HitErrorMs:F0}");
                _output.WriteLine("  HIBANA last frame time: " + r.Frames[^1].Time + ", last obj time: " + map.HitObjects[^1].Time);
            }
        }
    }
}
