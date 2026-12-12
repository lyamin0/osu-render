// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// Ported from ppy/osu OsuDifficultyCalculator.cs and LegacyScoreUtils.cs

using OsuRender.Core.Beatmaps;

namespace OsuRender.Core.Difficulty;

public static class OsuDifficultyCalculator
{
    private const double star_rating_multiplier = 0.0265;

    public static double CalculateRateAdjustedApproachRate(double approachRate, double clockRate)
    {
        double preempt = DiffUtils.DifficultyRange(approachRate, 1800.0, 1200.0, 450.0) / clockRate;
        return DiffUtils.InverseDifficultyRange(preempt, 1800.0, 1200.0, 450.0);
    }

    public static double CalculateRateAdjustedOverallDifficulty(double overallDifficulty, double clockRate)
    {
        double hitWindowGreat = (Math.Floor(80.0 - 6.0 * overallDifficulty) - 0.5) / clockRate;
        return (79.5 - hitWindowGreat) / 6.0;
    }

    public static OsuDifficultyAttributes Calculate(Beatmap preparedMap, Mods mods, int? objectCount = null)
    {
        var diff = DifficultyMods.CalculateDifficulty(preparedMap, mods);
        int count = Math.Clamp(objectCount ?? preparedMap.HitObjects.Count, 0, preparedMap.HitObjects.Count);

        if (count == 0)
            return new OsuDifficultyAttributes { Mods = mods };

        double clockRate = diff.ClockRate;
        var aim = new AimSkill(mods, includeSliders: true);
        var aimWithoutSliders = new AimSkill(mods, includeSliders: false);
        var speed = new SpeedSkill(mods);
        FlashlightSkill? flashlight = mods.HasFlag(Mods.Flashlight) ? new FlashlightSkill(mods) : null;

        var diffObjects = BuildDifficultyHitObjects(preparedMap, diff, count);
        foreach (var obj in diffObjects)
        {
            aim.Process(obj);
            aimWithoutSliders.Process(obj);
            speed.Process(obj);
            flashlight?.Process(obj);
        }

        int hitCircleCount = 0, sliderCount = 0, spinnerCount = 0, maxCombo = 0;
        for (int i = 0; i < count; i++)
            AccumulateObjectCounts(preparedMap.HitObjects[i], ref hitCircleCount, ref sliderCount, ref spinnerCount, ref maxCombo);

        return BuildAttributes(
            preparedMap, diff, mods, count,
            hitCircleCount, sliderCount, spinnerCount, maxCombo,
            aim, aimWithoutSliders, speed, flashlight, includeLegacySim: objectCount == null);
    }

    /// <summary>
    /// Computes difficulty attributes at checkpoints (every stepObjects) in a single O(N) pass for fast live PP.
    /// </summary>
    public static List<(int ObjectCount, OsuDifficultyAttributes Attrs)> CalculatePrefixCheckpoints(
        Beatmap preparedMap,
        Mods mods,
        int stepObjects = 10) =>
        CalculatePrefixCheckpoints(preparedMap, mods, stepObjects, out _, 120);

    public static List<(int ObjectCount, OsuDifficultyAttributes Attrs)> CalculatePrefixCheckpoints(
        Beatmap preparedMap,
        Mods mods,
        int stepObjects,
        out float[] strainGraph,
        int graphBuckets = 120)
    {
        var diff = DifficultyMods.CalculateDifficulty(preparedMap, mods);
        int total = preparedMap.HitObjects.Count;
        var list = new List<(int, OsuDifficultyAttributes)>();
        if (total == 0)
        {
            strainGraph = Array.Empty<float>();
            return list;
        }

        var aim = new AimSkill(mods, includeSliders: true);
        var aimWithoutSliders = new AimSkill(mods, includeSliders: false);
        var speed = new SpeedSkill(mods);
        FlashlightSkill? flashlight = mods.HasFlag(Mods.Flashlight) ? new FlashlightSkill(mods) : null;

        var diffObjects = BuildDifficultyHitObjects(preparedMap, diff, total);

        int hitCircleCount = 0, sliderCount = 0, spinnerCount = 0, maxCombo = 0;
        AccumulateObjectCounts(preparedMap.HitObjects[0], ref hitCircleCount, ref sliderCount, ref spinnerCount, ref maxCombo);

        // Object 1 (diffObjects hasn't started yet)
        list.Add((1, BuildAttributes(
            preparedMap, diff, mods, 1,
            hitCircleCount, sliderCount, spinnerCount, maxCombo,
            aim, aimWithoutSliders, speed, flashlight, includeLegacySim: false)));

        for (int i = 0; i < diffObjects.Count; i++)
        {
            var obj = diffObjects[i];
            aim.Process(obj);
            aimWithoutSliders.Process(obj);
            speed.Process(obj);
            flashlight?.Process(obj);

            int objCount = i + 2;
            AccumulateObjectCounts(preparedMap.HitObjects[objCount - 1], ref hitCircleCount, ref sliderCount, ref spinnerCount, ref maxCombo);

            if (objCount <= 20 || objCount % stepObjects == 0 || objCount == total)
            {
                bool isFinal = objCount == total;
                list.Add((objCount, BuildAttributes(
                    preparedMap, diff, mods, objCount,
                    hitCircleCount, sliderCount, spinnerCount, maxCombo,
                    aim, aimWithoutSliders, speed, flashlight, includeLegacySim: isFinal)));
            }
        }

        strainGraph = BuildStrainGraph(aim, speed, graphBuckets);
        return list;
    }

    public static float[] ComputeStrainGraph(Beatmap preparedMap, Mods mods, int buckets = 120)
    {
        CalculatePrefixCheckpoints(preparedMap, mods, Math.Max(10, preparedMap.HitObjects.Count), out float[] graph, buckets);
        return graph;
    }

    private static float[] BuildStrainGraph(AimSkill aim, SpeedSkill speed, int buckets)
    {
        if (buckets <= 0) return Array.Empty<float>();
        var aimPeaks = aim.GetCurrentStrainPeaks().ToList();
        var speedPeaks = speed.GetCurrentStrainPeaks().ToList();
        int n = Math.Min(aimPeaks.Count, speedPeaks.Count);
        if (n == 0) return Array.Empty<float>();

        var combined = new double[n];
        double maxPeak = 1e-6;
        for (int i = 0; i < n; i++)
        {
            double v = aimPeaks[i] + speedPeaks[i];
            combined[i] = v;
            if (v > maxPeak) maxPeak = v;
        }

        var result = new float[buckets];
        for (int b = 0; b < buckets; b++)
        {
            int i0 = b * n / buckets;
            int i1 = Math.Max(i0 + 1, (b + 1) * n / buckets);
            double peak = 0;
            for (int i = i0; i < Math.Min(n, i1); i++)
            {
                if (combined[i] > peak) peak = combined[i];
            }
            result[b] = (float)(peak / maxPeak);
        }
        return result;
    }

    private static void AccumulateObjectCounts(
        HitObject obj,
        ref int hitCircleCount,
        ref int sliderCount,
        ref int spinnerCount,
        ref int maxCombo)
    {
        if (obj is HitCircle) { hitCircleCount++; maxCombo++; }
        else if (obj is Slider s) { sliderCount++; maxCombo += 1 + s.Ticks.Count + s.Repeats; }
        else if (obj is Spinner) { spinnerCount++; maxCombo++; }
    }

    private static List<OsuDifficultyHitObject> BuildDifficultyHitObjects(Beatmap map, BeatmapDifficulty diff, int count)
    {
        var objects = new List<OsuDifficultyHitObject>(Math.Max(0, count - 1));
        if (count < 2) return objects;

        // Precompute LazyEndPosition / LazyTravelTime for HitObjects[0] so HitObjects[1] (if slider) & HitObjects[2] (Angle) are accurate
        var firstHelper = new OsuDifficultyHitObject(
            map.HitObjects[0],
            map.HitObjects[0],
            diff.ClockRate,
            diff,
            objects,
            -1);

        for (int i = 1; i < count; i++)
        {
            objects.Add(new OsuDifficultyHitObject(
                map.HitObjects[i],
                map.HitObjects[i - 1],
                diff.ClockRate,
                diff,
                objects,
                objects.Count,
                firstHelper));
        }
        return objects;
    }

    private static OsuDifficultyAttributes BuildAttributes(
        Beatmap map,
        BeatmapDifficulty diff,
        Mods mods,
        int count,
        int hitCircleCount,
        int sliderCount,
        int spinnerCount,
        int maxCombo,
        AimSkill aim,
        AimSkill aimWithoutSliders,
        SpeedSkill speed,
        FlashlightSkill? flashlight,
        bool includeLegacySim)
    {
        double aimDifficultyValue = aim.DifficultyValue();
        double aimNoSlidersDifficultyValue = aimWithoutSliders.DifficultyValue();
        double speedDifficultyValue = speed.DifficultyValue();

        double speedNotes = speed.RelevantNoteCount();

        double aimDifficultStrainCount = aim.CountTopWeightedStrains(aimDifficultyValue);
        double speedDifficultStrainCount = speed.CountTopWeightedStrains(speedDifficultyValue);

        double aimNoSlidersTopWeightedSliderCount = aimWithoutSliders.CountTopWeightedSliders(aimNoSlidersDifficultyValue);
        double aimNoSlidersDifficultStrainCount = aimWithoutSliders.CountTopWeightedStrains(aimNoSlidersDifficultyValue);
        double aimTopWeightedSliderFactor = aimNoSlidersTopWeightedSliderCount / Math.Max(1, aimNoSlidersDifficultStrainCount - aimNoSlidersTopWeightedSliderCount);

        double speedTopWeightedSliderCount = speed.CountTopWeightedSliders(speedDifficultyValue);
        double speedTopWeightedSliderFactor = speedTopWeightedSliderCount / Math.Max(1, speedDifficultStrainCount - speedTopWeightedSliderCount);

        double difficultSliders = aim.GetDifficultSliders();

        double approachRate = CalculateRateAdjustedApproachRate(diff.AR, diff.ClockRate);
        double overallDifficulty = CalculateRateAdjustedOverallDifficulty(diff.OD, diff.ClockRate);

        double mechanicalDifficultyRating = CalculateMechanicalDifficultyRating(aimDifficultyValue, speedDifficultyValue);
        double sliderFactor = aimDifficultyValue > 0
            ? OsuRatingCalculator.CalculateDifficultyRating(aimNoSlidersDifficultyValue) / OsuRatingCalculator.CalculateDifficultyRating(aimDifficultyValue)
            : 1.0;

        var ratingCalc = new OsuRatingCalculator(mods, count, approachRate, overallDifficulty, mechanicalDifficultyRating, sliderFactor);
        double aimRating = ratingCalc.ComputeAimRating(aimDifficultyValue);
        double speedRating = ratingCalc.ComputeSpeedRating(speedDifficultyValue);
        double flashlightRating = flashlight != null ? ratingCalc.ComputeFlashlightRating(flashlight.DifficultyValue()) : 0.0;

        double baseAimPerformance = OsuStrainSkill.DifficultyToPerformance(aimRating);
        double baseSpeedPerformance = OsuStrainSkill.DifficultyToPerformance(speedRating);
        double baseFlashlightPerformance = FlashlightSkill.DifficultyToPerformance(flashlightRating);

        double basePerformance = Math.Pow(
            Math.Pow(baseAimPerformance, 1.1) +
            Math.Pow(baseSpeedPerformance, 1.1) +
            Math.Pow(baseFlashlightPerformance, 1.1), 1.0 / 1.1);

        double starRating = CalculateStarRating(basePerformance);

        double nestedScorePerObject = 0, legacyBaseMult = 1, maxLegacyComboScore = 0;
        if (includeLegacySim)
        {
            (nestedScorePerObject, legacyBaseMult, maxLegacyComboScore) = ComputeLegacyScoreMetadata(map, count, diff);
        }

        return new OsuDifficultyAttributes
        {
            StarRating = starRating,
            Mods = mods,
            AimDifficulty = aimRating,
            AimDifficultSliderCount = difficultSliders,
            SpeedDifficulty = speedRating,
            SpeedNoteCount = speedNotes,
            FlashlightDifficulty = flashlightRating,
            SliderFactor = sliderFactor,
            AimDifficultStrainCount = aimDifficultStrainCount,
            SpeedDifficultStrainCount = speedDifficultStrainCount,
            AimTopWeightedSliderFactor = aimTopWeightedSliderFactor,
            SpeedTopWeightedSliderFactor = speedTopWeightedSliderFactor,
            DrainRate = diff.HP,
            MaxCombo = maxCombo,
            HitCircleCount = hitCircleCount,
            SliderCount = sliderCount,
            SpinnerCount = spinnerCount,
            NestedScorePerObject = nestedScorePerObject,
            LegacyScoreBaseMultiplier = legacyBaseMult,
            MaximumLegacyComboScore = maxLegacyComboScore
        };
    }

    private static (double NestedPerObj, double BaseMult, double MaxComboScore) ComputeLegacyScoreMetadata(Beatmap map, int count, BeatmapDifficulty diff)
    {
        if (count == 0) return (0, 1, 0);

        int breakLength = map.BreakPeriods.Sum(b => (int)Math.Round(b.EndTime) - (int)Math.Round(b.StartTime));
        int drainLength = ((int)Math.Round(map.HitObjects[count - 1].Time) - (int)Math.Round(map.HitObjects[0].Time) - breakLength) / 1000;
        double objectToDrain = drainLength <= 0 ? 0 : Math.Clamp((double)count / drainLength * 8.0, 0.0, 16.0);
        int baseMult = (int)Math.Round((map.HPDrainRate + map.OverallDifficulty + map.CircleSize + objectToDrain) / 38.0 * 5.0);

        // Nested score per object
        double sliderScore = 0;
        double spinnerScore = 0;
        int combo = 0;
        double comboScore = 0;

        for (int i = 0; i < count; i++)
        {
            var obj = map.HitObjects[i];
            if (obj is HitCircle)
            {
                comboScore += (int)(Math.Max(0, combo - 1) * (300 / 25 * baseMult));
                combo++;
            }
            else if (obj is Slider s)
            {
                int bigTicks = 2 + Math.Max(0, s.Repeats - 1);
                int smallTicks = s.Ticks.Count;
                sliderScore += bigTicks * 30.0 + smallTicks * 10.0;

                // Simulate nested combo increments: head + ticks + repeats + tail
                int nestedCombo = 1 + smallTicks + s.Repeats;
                combo += nestedCombo;
                comboScore += (int)(Math.Max(0, combo - 1) * (300 / 25 * baseMult));
            }
            else if (obj is Spinner sp)
            {
                double secDur = (sp.EndTime - sp.Time) / 1000.0;
                int totalHalfSpins = (int)(secDur * (477.0 / 60.0) * 2.0);
                int halfSpinsReq = (int)(secDur * DifficultyMods.DifficultyRange(diff.OD, 3.0, 5.0, 7.5));
                int halfSpinsBeforeBonus = halfSpinsReq + 3;
                int fullSpins = totalHalfSpins / 2;
                int bonusSpins = Math.Max(0, (totalHalfSpins - halfSpinsBeforeBonus) / 2);
                spinnerScore += 100.0 * fullSpins + 1000.0 * bonusSpins;

                comboScore += (int)(Math.Max(0, combo - 1) * (300 / 25 * baseMult));
                combo++;
            }
        }

        return ((sliderScore + spinnerScore) / count, baseMult, comboScore);
    }

    private static double CalculateMechanicalDifficultyRating(double aimDifficultyValue, double speedDifficultyValue)
    {
        double aimValue = OsuStrainSkill.DifficultyToPerformance(OsuRatingCalculator.CalculateDifficultyRating(aimDifficultyValue));
        double speedValue = OsuStrainSkill.DifficultyToPerformance(OsuRatingCalculator.CalculateDifficultyRating(speedDifficultyValue));
        double totalValue = Math.Pow(Math.Pow(aimValue, 1.1) + Math.Pow(speedValue, 1.1), 1.0 / 1.1);
        return CalculateStarRating(totalValue);
    }

    private static double CalculateStarRating(double basePerformance)
    {
        if (basePerformance <= 0.00001) return 0;
        return Math.Cbrt(OsuPerformanceCalculator.PERFORMANCE_BASE_MULTIPLIER) * star_rating_multiplier *
               (Math.Cbrt(100000.0 / Math.Pow(2.0, 1.0 / 1.1) * basePerformance) + 4.0);
    }
}
