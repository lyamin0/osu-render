using OsuRender.Core.Beatmaps;
using OsuRender.Core.Difficulty;

namespace OsuRender.Core.Simulation;

public static class PpTimeline
{
    public static void PopulatePp(Beatmap preparedMap, Mods mods, SimulationResult sim)
    {
        if (preparedMap.HitObjects.Count == 0) return;

        int totalObjects = preparedMap.HitObjects.Count;
        int step = Math.Max(5, totalObjects / 150); // ~150 difficulty checkpoints max (<5ms)
        var checkpoints = OsuDifficultyCalculator.CalculatePrefixCheckpoints(preparedMap, mods, step);
        if (checkpoints.Count == 0) return;

        var fullAttrs = checkpoints[^1].Attrs;
        sim.StarRating = fullAttrs.StarRating;

        var finalPerf = OsuPerformanceCalculator.Calculate(
            fullAttrs, preparedMap, mods,
            sim.Count300, sim.Count100, sim.Count50, sim.CountMiss, sim.MaxCombo,
            legacyTotalScore: sim.TotalScore);

        sim.TotalPp = finalPerf.Total;
        sim.AimPp = finalPerf.Aim;
        sim.SpeedPp = finalPerf.Speed;
        sim.AccPp = finalPerf.Accuracy;

        int cpIdx = 0;
        for (int i = 0; i < sim.Timeline.Count; i++)
        {
            var sample = sim.Timeline[i];
            int judgedCount = sample.Count300 + sample.Count100 + sample.Count50 + sample.CountMiss;
            while (cpIdx + 1 < checkpoints.Count && checkpoints[cpIdx + 1].ObjectCount <= judgedCount)
                cpIdx++;

            var attrs = checkpoints[cpIdx].Attrs;
            double livePp = 0;
            if (judgedCount > 0 && attrs.StarRating > 0)
            {
                var perf = OsuPerformanceCalculator.Calculate(
                    attrs, preparedMap, mods,
                    sample.Count300, sample.Count100, sample.Count50, sample.CountMiss, sample.MaxCombo,
                    legacyTotalScore: null);
                livePp = perf.Total;
            }
            sim.Timeline[i] = sample with { LivePp = livePp };
        }
    }
}
