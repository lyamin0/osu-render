using System.Diagnostics;
using System.Text.Json;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Difficulty;
using OsuRender.Core.Library;
using OsuRender.Core.Replays;
using OsuRender.Core.Simulation;
using Xunit;
using Xunit.Abstractions;

namespace OsuRender.Tests;

public class PpTests
{
    private readonly ITestOutputHelper _output;

    public PpTests(ITestOutputHelper output) => _output = output;

    private static string GetOsuPath() =>
        Environment.GetEnvironmentVariable("OSU_PATH") ?? @"A:\osu!";

    [Fact]
    public async Task DifficultyAndPp_MatchesRosuOracle_AcrossMapsAndMods()
    {
        string osuPath = GetOsuPath();
        if (!Directory.Exists(osuPath)) return;

        var lib = new OsuLibrary();
        lib.Load(osuPath);

        string oracleScript = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "oracle", "rosu_oracle.py"));
        Assert.True(File.Exists(oracleScript));

        // Test ~10 unique maps across NM, HR, DT, HD, EZ
        var candidates = lib.Replays
            .Where(r => r.BeatmapPath != null)
            .GroupBy(r => r.BeatmapMd5)
            .Select(g => g.First())
            .Take(10)
            .ToList();

        var modVariants = new[] { Mods.None, Mods.HardRock, Mods.DoubleTime, Mods.Hidden, Mods.Easy };

        int totalChecks = 0;
        double maxStarErrPct = 0;
        double maxPpErrPct = 0;

        for (int mi = 0; mi < candidates.Count; mi++)
        {
            var rEntry = candidates[mi];
            string mapFile = rEntry.BeatmapPath!;
            var rawMap = BeatmapParser.ParseFile(mapFile);
            if (rawMap.Mode != 0 || rawMap.HitObjects.Count < 20) continue;

            // Test replay's own mods + one extra mod variant to cover all 5 (NM/HR/DT/HD/EZ)
            var modsToTest = new List<Mods> { rEntry.Mods & (Mods.HardRock | Mods.DoubleTime | Mods.Nightcore | Mods.HalfTime | Mods.Hidden | Mods.Easy) };
            modsToTest.Add(modVariants[mi % modVariants.Length]);

            foreach (var mods in modsToTest.Distinct())
            {
                var map = BeatmapParser.ParseFile(mapFile);
                DifficultyMods.PrepareBeatmapForMods(map, mods);
                var attrs = OsuDifficultyCalculator.Calculate(map, mods);

                bool useReplayCounts = mods == rEntry.Mods &&
                    (rEntry.Count300 + rEntry.Count100 + rEntry.Count50 + rEntry.CountMiss) == map.HitObjects.Count;
                int c300 = useReplayCounts ? rEntry.Count300 : map.HitObjects.Count;
                int c100 = useReplayCounts ? rEntry.Count100 : 0;
                int c50 = useReplayCounts ? rEntry.Count50 : 0;
                int cMiss = useReplayCounts ? rEntry.CountMiss : 0;
                int combo = useReplayCounts ? rEntry.MaxCombo : map.MaxCombo;

                var perf = OsuPerformanceCalculator.Calculate(attrs, map, mods, c300, c100, c50, cMiss, combo, legacyTotalScore: null);

                // Run rosu_oracle.py
                var psi = new ProcessStartInfo("python")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false
                };
                psi.ArgumentList.Add(oracleScript);
                psi.ArgumentList.Add(mapFile);
                psi.ArgumentList.Add(((uint)mods).ToString());
                psi.ArgumentList.Add(c300.ToString());
                psi.ArgumentList.Add(c100.ToString());
                psi.ArgumentList.Add(c50.ToString());
                psi.ArgumentList.Add(cMiss.ToString());
                psi.ArgumentList.Add(combo.ToString());
                using var proc = Process.Start(psi)!;
                var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                var stderrTask = proc.StandardError.ReadToEndAsync();
                await proc.WaitForExitAsync();
                string stdout = await stdoutTask;
                string stderr = await stderrTask;
                Assert.True(proc.ExitCode == 0, stderr);

                using var doc = JsonDocument.Parse(stdout);
                double rosuStars = doc.RootElement.GetProperty("stars").GetDouble();
                double rosuPp = doc.RootElement.GetProperty("pp").GetDouble();

                double starErrPct = rosuStars > 0 ? Math.Abs(attrs.StarRating - rosuStars) / rosuStars * 100.0 : 0;
                double ppErrPct = rosuPp > 0 ? Math.Abs(perf.Total - rosuPp) / rosuPp * 100.0 : 0;

                maxStarErrPct = Math.Max(maxStarErrPct, starErrPct);
                maxPpErrPct = Math.Max(maxPpErrPct, ppErrPct);
                totalChecks++;

                _output.WriteLine($"{map.DisplayTitle} [{mods.ToShortString()}]: SR={attrs.StarRating:0.000} vs rosu={rosuStars:0.000} ({starErrPct:0.00}%) | PP={perf.Total:0.00} vs rosu={rosuPp:0.00} ({ppErrPct:0.00}%) | Aim={perf.Aim:0.0}/{doc.RootElement.GetProperty("pp_aim").GetDouble():0.0} Spd={perf.Speed:0.0}/{doc.RootElement.GetProperty("pp_speed").GetDouble():0.0} Acc={perf.Accuracy:0.0}/{doc.RootElement.GetProperty("pp_acc").GetDouble():0.0}");
            }
        }

        _output.WriteLine($"Checked {totalChecks} map/mod pairs: max SR err={maxStarErrPct:0.00}%, max PP err={maxPpErrPct:0.00}%");
        Assert.True(totalChecks >= 10);
        Assert.True(maxStarErrPct <= 0.1, $"Star rating error {maxStarErrPct:0.00}% > 0.1%");
        Assert.True(maxPpErrPct <= 0.1, $"PP error {maxPpErrPct:0.00}% > 0.1%");
    }

    [Fact]
    public void PpTimeline_ComputesLivePpQuickly()
    {
        string osuPath = GetOsuPath();
        if (!Directory.Exists(osuPath)) return;

        var lib = new OsuLibrary();
        lib.Load(osuPath);
        var entry = lib.Replays.First(r => r.BeatmapPath != null);

        var map = BeatmapParser.ParseFile(entry.BeatmapPath!);
        var replay = ReplayParser.ParseFile(entry.FilePath);
        var diff = DifficultyMods.PrepareBeatmapForMods(map, replay.Mods);
        var sim = HitSimulator.Simulate(map, replay, diff);

        var sw = Stopwatch.StartNew();
        PpTimeline.PopulatePp(map, replay.Mods, sim);
        sw.Stop();

        _output.WriteLine($"PpTimeline for {map.HitObjects.Count} objects took {sw.ElapsedMilliseconds} ms: SR={sim.StarRating:0.00}*, PP={sim.TotalPp:0.0}");
        Assert.True(sim.StarRating > 0);
        Assert.True(sim.TotalPp > 0);
        Assert.True(sim.Timeline.Last().LivePp > 0);
        Assert.True(sw.ElapsedMilliseconds < 1000);
    }
}
