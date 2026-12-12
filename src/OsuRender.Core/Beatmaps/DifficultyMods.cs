using System.Numerics;

namespace OsuRender.Core.Beatmaps;

public sealed class BeatmapDifficulty
{
    public float CS { get; init; }
    public float AR { get; init; }
    public float OD { get; init; }
    public float HP { get; init; }
    public double ClockRate { get; init; }

    public float CircleRadius { get; init; }
    public float StackOffset { get; init; }
    public double PreemptMs { get; init; }
    public double FadeInMs { get; init; }

    public double HitWindow300 { get; init; }
    public double HitWindow100 { get; init; }
    public double HitWindow50 { get; init; }
    public double HitWindowMiss { get; init; } = 400.0;
}

public static class DifficultyMods
{
    public static BeatmapDifficulty CalculateDifficulty(Beatmap map, Mods mods)
    {
        float cs = map.CircleSize;
        float ar = map.ApproachRate;
        float od = map.OverallDifficulty;
        float hp = map.HPDrainRate;

        if (mods.HasFlag(Mods.Easy))
        {
            cs *= 0.5f;
            ar *= 0.5f;
            od *= 0.5f;
            hp *= 0.5f;
        }
        else if (mods.HasFlag(Mods.HardRock))
        {
            cs = MathF.Min(10f, cs * 1.3f);
            ar = MathF.Min(10f, ar * 1.4f);
            od = MathF.Min(10f, od * 1.4f);
            hp = MathF.Min(10f, hp * 1.4f);
        }

        double preempt = Math.Max(1.0, DifficultyRange(ar, 1800.0, 1200.0, 450.0));
        double fadeIn = Math.Max(1.0, DifficultyRange(ar, 1200.0, 800.0, 300.0));

        // Windows in beatmap time (osu!stable floors the window values)
        double hw300 = Math.Floor(80.0 - 6.0 * od);
        double hw100 = Math.Floor(140.0 - 8.0 * od);
        double hw50 = Math.Floor(200.0 - 10.0 * od);

        float clampedCs = Math.Clamp(cs, -10f, 12f);
        float radius = MathF.Max(1f, (float)(54.4 - 4.48 * clampedCs));
        float stackOffset = -radius / 10f;

        return new BeatmapDifficulty
        {
            CS = cs,
            AR = ar,
            OD = od,
            HP = hp,
            ClockRate = mods.ClockRate(),
            CircleRadius = radius,
            StackOffset = stackOffset,
            PreemptMs = preempt,
            FadeInMs = fadeIn,
            HitWindow300 = hw300,
            HitWindow100 = hw100,
            HitWindow50 = hw50,
            HitWindowMiss = 400.0
        };
    }

    public static double DifficultyRange(double difficulty, double min, double mid, double max)
    {
        if (difficulty > 5.0)
            return mid + (max - mid) * (difficulty - 5.0) / 5.0;
        if (difficulty < 5.0)
            return mid - (mid - min) * (5.0 - difficulty) / 5.0;
        return mid;
    }

    /// <summary>
    /// Applies HR vertical flip (384 - y) and stacking idempotently and reversibly based on original coordinates.
    /// </summary>
    public static BeatmapDifficulty PrepareBeatmapForMods(Beatmap map, Mods mods)
    {
        bool targetHr = mods.HasFlag(Mods.HardRock);
        bool currentHr = map.HasAppliedMods && map.AppliedMods.HasFlag(Mods.HardRock);

        if (!map.HasAppliedMods || targetHr != currentHr)
        {
            foreach (var obj in map.HitObjects)
            {
                obj.OriginalY ??= obj.Y;
                obj.Y = targetHr ? 384f - obj.OriginalY.Value : obj.OriginalY.Value;

                if (obj is Slider slider)
                {
                    if (slider.OriginalControlPoints == null)
                    {
                        slider.OriginalControlPoints = new List<Vector2>(slider.ControlPoints);
                    }
                    for (int i = 0; i < slider.OriginalControlPoints.Count; i++)
                    {
                        var p = slider.OriginalControlPoints[i];
                        slider.ControlPoints[i] = targetHr ? new Vector2(p.X, 384f - p.Y) : p;
                    }
                    slider.Path.Calculate(slider.CurveType, slider.ControlPoints, slider.PixelLength);
                    // Recompute tick positions after orientation change
                    for (int i = 0; i < slider.Ticks.Count; i++)
                    {
                        var t = slider.Ticks[i];
                        slider.Ticks[i] = t with { Position = slider.Path.PositionAt(t.SpanProgress) };
                    }
                }
            }
        }

        map.AppliedMods = mods;
        map.HasAppliedMods = true;

        var diff = CalculateDifficulty(map, mods);
        Stacking.ApplyStacking(map, diff.PreemptMs);
        return diff;
    }
}
