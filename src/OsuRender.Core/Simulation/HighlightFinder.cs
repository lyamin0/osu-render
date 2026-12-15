using OsuRender.Core.Beatmaps;
using OsuRender.Core.Difficulty;
using OsuRender.Core.Replays;

namespace OsuRender.Core.Simulation;

public readonly record struct HighlightWindow(int StartSec, int EndSec, bool IsFullReplay);

/// <summary>
/// Locates the highest-intensity ~52s highlight window in a beatmap/replay for short clips.
/// </summary>
public static class HighlightFinder
{
    public static HighlightWindow FindBestWindow(
        Beatmap preparedMap,
        Replay replay,
        BeatmapDifficulty diff,
        SimulationResult? sim = null,
        int targetRealSec = 52,
        int maxFullRealSec = 58)
    {
        if (preparedMap.HitObjects.Count == 0)
            return new HighlightWindow(0, 0, IsFullReplay: true);

        double clockRate = Math.Max(0.25, diff.ClockRate);
        double firstObjStart = preparedMap.HitObjects[0].Time - diff.PreemptMs - 500.0;
        double startBeatmapMs = Math.Min(0.0, Math.Min(-preparedMap.AudioLeadIn, firstObjStart));
        double mapEndMs = preparedMap.HitObjects[^1].EndTime;

        double effectiveEndMs = replay.Frames.Count > 0 && replay.Frames[^1].Time < mapEndMs - 1500.0
            ? Math.Max(startBeatmapMs + 1000.0 * clockRate, replay.Frames[^1].Time)
            : mapEndMs;

        double totalRealSec = Math.Max(0.0, (effectiveEndMs - startBeatmapMs) / clockRate / 1000.0);
        if (totalRealSec <= maxFullRealSec)
            return new HighlightWindow(0, 0, IsFullReplay: true);

        int totalSecs = Math.Max(1, (int)Math.Ceiling(totalRealSec));
        int win = Math.Clamp(targetRealSec, 1, totalSecs);

        int stepObjects = Math.Max(5, preparedMap.HitObjects.Count / 150);
        int graphBuckets = Math.Clamp(totalSecs * 2, 40, 800);
        OsuDifficultyCalculator.CalculatePrefixCheckpoints(
            preparedMap, replay.Mods, stepObjects, out float[] strainGraph, graphBuckets);

        double[] secStrain = new double[totalSecs];
        if (strainGraph.Length > 0)
        {
            double objStartMs = preparedMap.HitObjects[0].Time;
            double objSpanMs = Math.Max(1.0, mapEndMs - objStartMs);
            for (int i = 0; i < strainGraph.Length; i++)
            {
                double bucketMs = objStartMs + ((i + 0.5) / strainGraph.Length) * objSpanMs;
                if (bucketMs > effectiveEndMs) continue;
                int sec = Math.Clamp((int)Math.Floor((bucketMs - startBeatmapMs) / clockRate / 1000.0), 0, totalSecs - 1);
                if (strainGraph[i] > secStrain[sec])
                    secStrain[sec] = strainGraph[i];
            }
        }

        int[] secMisses = new int[totalSecs];
        if (sim != null)
        {
            foreach (var ev in sim.Events)
            {
                if (ev.Result != HitResult.Miss) continue;
                if (ev.Kind != JudgementKind.HitObject && ev.Kind != JudgementKind.SliderHead) continue;
                if (ev.Time > effectiveEndMs) continue;
                int sec = Math.Clamp((int)Math.Floor((ev.Time - startBeatmapMs) / clockRate / 1000.0), 0, totalSecs - 1);
                secMisses[sec]++;
            }
        }

        int bestStart = 0;
        double bestScore = double.NegativeInfinity;
        int maxStart = Math.Max(0, totalSecs - win);

        for (int s = 0; s <= maxStart; s++)
        {
            double sumStrain = 0.0;
            double peakStrain = 0.0;
            int misses = 0;

            for (int k = 0; k < win; k++)
            {
                double v = secStrain[s + k];
                sumStrain += v;
                if (v > peakStrain) peakStrain = v;
                misses += secMisses[s + k];
            }

            // Discourage windows starting with 3s of near-zero activity (intros/breaks).
            double leadSum = 0.0;
            int leadSpan = Math.Min(3, win);
            for (int k = 0; k < leadSpan; k++)
                leadSum += secStrain[s + k];
            double edgePenalty = leadSum < 0.05 ? -0.25 : 0.0;

            double score = sumStrain + peakStrain * 2.5 - misses * 0.6 + edgePenalty;
            if (score > bestScore)
            {
                bestScore = score;
                bestStart = s;
            }
        }

        int bestEnd = Math.Min(totalSecs, bestStart + win);
        return new HighlightWindow(bestStart, bestEnd, IsFullReplay: false);
    }
}
