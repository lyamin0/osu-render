// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// Ported from ppy/osu AimEvaluator.cs, SpeedEvaluator.cs, RhythmEvaluator.cs, FlashlightEvaluator.cs

using OsuRender.Core.Beatmaps;

namespace OsuRender.Core.Difficulty;

public static class AimEvaluator
{
    private const double wide_angle_multiplier = 1.5;
    private const double acute_angle_multiplier = 2.55;
    private const double slider_multiplier = 1.35;
    private const double velocity_change_multiplier = 0.75;
    private const double wiggle_multiplier = 1.02;

    public static double EvaluateDifficultyOf(OsuDifficultyHitObject current, bool withSliderTravelDistance)
    {
        if (current.BaseObject is Spinner || current.Index <= 1 || current.Previous(0)?.BaseObject is Spinner)
            return 0;

        var osuCurrObj = current;
        var osuLastObj = current.Previous(0)!;
        var osuLastLastObj = current.Previous(1)!;
        var osuLast2Obj = current.Previous(2);

        const int radius = OsuDifficultyHitObject.NORMALISED_RADIUS;
        const int diameter = OsuDifficultyHitObject.NORMALISED_DIAMETER;

        double currVelocity = osuCurrObj.LazyJumpDistance / osuCurrObj.AdjustedDeltaTime;

        if (osuLastObj.BaseObject is Slider && withSliderTravelDistance)
        {
            double travelVelocity = osuLastObj.TravelDistance / osuLastObj.TravelTime;
            double movementVelocity = osuCurrObj.MinimumJumpDistance / osuCurrObj.MinimumJumpTime;
            currVelocity = Math.Max(currVelocity, movementVelocity + travelVelocity);
        }

        double prevVelocity = osuLastObj.LazyJumpDistance / osuLastObj.AdjustedDeltaTime;

        if (osuLastLastObj.BaseObject is Slider && withSliderTravelDistance)
        {
            double travelVelocity = osuLastLastObj.TravelDistance / osuLastLastObj.TravelTime;
            double movementVelocity = osuLastObj.MinimumJumpDistance / osuLastObj.MinimumJumpTime;
            prevVelocity = Math.Max(prevVelocity, movementVelocity + travelVelocity);
        }

        double wideAngleBonus = 0;
        double acuteAngleBonus = 0;
        double sliderBonus = 0;
        double velocityChangeBonus = 0;
        double wiggleBonus = 0;

        double aimStrain = currVelocity;

        if (osuCurrObj.Angle != null && osuLastObj.Angle != null)
        {
            double currAngle = osuCurrObj.Angle.Value;
            double lastAngle = osuLastObj.Angle.Value;

            double angleBonus = Math.Min(currVelocity, prevVelocity);

            if (Math.Max(osuCurrObj.AdjustedDeltaTime, osuLastObj.AdjustedDeltaTime) < 1.25 * Math.Min(osuCurrObj.AdjustedDeltaTime, osuLastObj.AdjustedDeltaTime))
            {
                acuteAngleBonus = CalcAcuteAngleBonus(currAngle);
                acuteAngleBonus *= 0.08 + 0.92 * (1 - Math.Min(acuteAngleBonus, Math.Pow(CalcAcuteAngleBonus(lastAngle), 3)));
                acuteAngleBonus *= angleBonus *
                                   DiffUtils.Smootherstep(DiffUtils.MillisecondsToBPM(osuCurrObj.AdjustedDeltaTime, 2), 300, 400) *
                                   DiffUtils.Smootherstep(osuCurrObj.LazyJumpDistance, diameter, diameter * 2);
            }

            wideAngleBonus = CalcWideAngleBonus(currAngle);
            wideAngleBonus *= 1 - Math.Min(wideAngleBonus, Math.Pow(CalcWideAngleBonus(lastAngle), 3));
            wideAngleBonus *= angleBonus * DiffUtils.Smootherstep(osuCurrObj.LazyJumpDistance, 0, diameter);

            wiggleBonus = angleBonus
                          * DiffUtils.Smootherstep(osuCurrObj.LazyJumpDistance, radius, diameter)
                          * Math.Pow(DiffUtils.ReverseLerp(osuCurrObj.LazyJumpDistance, diameter * 3, diameter), 1.8)
                          * DiffUtils.Smootherstep(currAngle, DiffUtils.DegreesToRadians(110), DiffUtils.DegreesToRadians(60))
                          * DiffUtils.Smootherstep(osuLastObj.LazyJumpDistance, radius, diameter)
                          * Math.Pow(DiffUtils.ReverseLerp(osuLastObj.LazyJumpDistance, diameter * 3, diameter), 1.8)
                          * DiffUtils.Smootherstep(lastAngle, DiffUtils.DegreesToRadians(110), DiffUtils.DegreesToRadians(60));

            if (osuLast2Obj != null)
            {
                float distance = (osuLast2Obj.StackedStartPos - osuLastObj.StackedStartPos).Length();
                if (distance < 1)
                    wideAngleBonus *= 1 - 0.35 * (1 - distance);
            }
        }

        if (Math.Max(prevVelocity, currVelocity) != 0)
        {
            prevVelocity = (osuLastObj.LazyJumpDistance + osuLastLastObj.TravelDistance) / osuLastObj.AdjustedDeltaTime;
            currVelocity = (osuCurrObj.LazyJumpDistance + osuLastObj.TravelDistance) / osuCurrObj.AdjustedDeltaTime;

            double distRatio = DiffUtils.Smoothstep(Math.Abs(prevVelocity - currVelocity) / Math.Max(prevVelocity, currVelocity), 0, 1);
            double overlapVelocityBuff = Math.Min(diameter * 1.25 / Math.Min(osuCurrObj.AdjustedDeltaTime, osuLastObj.AdjustedDeltaTime), Math.Abs(prevVelocity - currVelocity));

            velocityChangeBonus = overlapVelocityBuff * distRatio;
            velocityChangeBonus *= Math.Pow(Math.Min(osuCurrObj.AdjustedDeltaTime, osuLastObj.AdjustedDeltaTime) / Math.Max(osuCurrObj.AdjustedDeltaTime, osuLastObj.AdjustedDeltaTime), 2);
        }

        if (osuLastObj.BaseObject is Slider)
            sliderBonus = osuLastObj.TravelDistance / osuLastObj.TravelTime;

        aimStrain += wiggleBonus * wiggle_multiplier;
        aimStrain += velocityChangeBonus * velocity_change_multiplier;
        aimStrain += Math.Max(acuteAngleBonus * acute_angle_multiplier, wideAngleBonus * wide_angle_multiplier);
        aimStrain *= osuCurrObj.SmallCircleBonus;

        if (withSliderTravelDistance)
            aimStrain += sliderBonus * slider_multiplier;

        return aimStrain;
    }

    private static double CalcWideAngleBonus(double angle) =>
        DiffUtils.Smoothstep(angle, DiffUtils.DegreesToRadians(40), DiffUtils.DegreesToRadians(140));

    private static double CalcAcuteAngleBonus(double angle) =>
        DiffUtils.Smoothstep(angle, DiffUtils.DegreesToRadians(140), DiffUtils.DegreesToRadians(40));
}

public static class SpeedEvaluator
{
    private const double single_spacing_threshold = OsuDifficultyHitObject.NORMALISED_DIAMETER * 1.25;
    private const double min_speed_bonus = 200;
    private const double speed_balancing_factor = 40;
    private const double distance_multiplier = 0.8;

    public static double EvaluateDifficultyOf(OsuDifficultyHitObject current, Mods mods)
    {
        if (current.BaseObject is Spinner) return 0;

        var osuPrevObj = current.Index > 0 ? current.Previous(0) : null;
        double strainTime = current.AdjustedDeltaTime;
        double doubletapness = 1.0 - current.GetDoubletapness(current.Next(0));

        strainTime /= Math.Clamp((strainTime / current.HitWindowGreat) / 0.93, 0.92, 1);

        double speedBonus = 0.0;
        if (DiffUtils.MillisecondsToBPM(strainTime) > min_speed_bonus)
            speedBonus = 0.75 * Math.Pow((DiffUtils.BPMToMilliseconds(min_speed_bonus) - strainTime) / speed_balancing_factor, 2);

        double travelDistance = osuPrevObj?.TravelDistance ?? 0;
        double distance = Math.Min(travelDistance + current.MinimumJumpDistance, single_spacing_threshold);

        double distanceBonus = Math.Pow(distance / single_spacing_threshold, 3.95) * distance_multiplier;
        distanceBonus *= Math.Sqrt(current.SmallCircleBonus);

        if (mods.HasFlag(Mods.Relax2))
            distanceBonus = 0;

        double difficulty = (1 + speedBonus + distanceBonus) * 1000 / strainTime;
        return difficulty * doubletapness;
    }
}

public static class RhythmEvaluator
{
    private const int history_time_max = 5 * 1000;
    private const int history_objects_max = 32;
    private const double rhythm_overall_multiplier = 1.0;
    private const double rhythm_ratio_multiplier = 15.0;

    [ThreadStatic]
    private static List<(Island Island, int Count)>? t_islandCounts;

    public static double EvaluateDifficultyOf(OsuDifficultyHitObject current)
    {
        if (current.BaseObject is Spinner) return 0;

        double rhythmComplexitySum = 0;
        double deltaDifferenceEpsilon = current.HitWindowGreat * 0.3;

        var island = new Island(deltaDifferenceEpsilon);
        var previousIsland = new Island(deltaDifferenceEpsilon);
        var islandCounts = t_islandCounts ??= new List<(Island Island, int Count)>(16);
        islandCounts.Clear();

        double startRatio = 0;
        bool firstDeltaSwitch = false;
        int historicalNoteCount = Math.Min(current.Index, history_objects_max);
        int rhythmStart = 0;

        while (rhythmStart < historicalNoteCount - 2 && current.StartTime - current.Previous(rhythmStart)!.StartTime < history_time_max)
            rhythmStart++;

        var prevObj = current.Previous(rhythmStart);
        var lastObj = current.Previous(rhythmStart + 1);
        if (prevObj == null || lastObj == null)
            return 1.0;

        for (int i = rhythmStart; i > 0; i--)
        {
            var currObj = current.Previous(i - 1)!;
            double timeDecay = (history_time_max - (current.StartTime - currObj.StartTime)) / history_time_max;
            double noteDecay = (double)(historicalNoteCount - i) / historicalNoteCount;
            double currHistoricalDecay = Math.Min(noteDecay, timeDecay);

            double currDelta = Math.Max(currObj.DeltaTime, 1e-7);
            double prevDelta = Math.Max(prevObj.DeltaTime, 1e-7);
            double lastDelta = Math.Max(lastObj.DeltaTime, 1e-7);

            double deltaDifference = Math.Max(prevDelta, currDelta) / Math.Min(prevDelta, currDelta);
            double deltaDifferenceFraction = deltaDifference - Math.Truncate(deltaDifference);
            double currRatio = 1.0 + rhythm_ratio_multiplier * Math.Min(0.5, DiffUtils.SmoothstepBellCurve(deltaDifferenceFraction));
            double differenceMultiplier = Math.Clamp(2.0 - deltaDifference / 8.0, 0.0, 1.0);
            double windowPenalty = Math.Min(1, Math.Max(0, Math.Abs(prevDelta - currDelta) - deltaDifferenceEpsilon) / deltaDifferenceEpsilon);
            double effectiveRatio = windowPenalty * currRatio * differenceMultiplier;

            if (firstDeltaSwitch)
            {
                if (Math.Abs(prevDelta - currDelta) < deltaDifferenceEpsilon)
                {
                    island.AddDelta((int)currDelta);
                }
                else
                {
                    if (currObj.BaseObject is Slider) effectiveRatio *= 0.125;
                    if (prevObj.BaseObject is Slider) effectiveRatio *= 0.3;
                    if (island.IsSimilarPolarity(previousIsland)) effectiveRatio *= 0.5;
                    if (lastDelta > prevDelta + deltaDifferenceEpsilon && prevDelta > currDelta + deltaDifferenceEpsilon) effectiveRatio *= 0.125;
                    if (previousIsland.DeltaCount == island.DeltaCount) effectiveRatio *= 0.5;

                    int existingIdx = islandCounts.FindIndex(x => x.Island.Equals(island));
                    if (existingIdx >= 0)
                    {
                        var ic = islandCounts[existingIdx];
                        if (previousIsland.Equals(island)) ic.Count++;
                        double power = DiffUtils.Logistic(island.Delta, maxValue: 2.75, multiplier: 0.24, midpointOffset: 58.33);
                        effectiveRatio *= Math.Min(3.0 / ic.Count, Math.Pow(1.0 / ic.Count, power));
                        islandCounts[existingIdx] = (ic.Island, ic.Count);
                    }
                    else
                    {
                        islandCounts.Add((island, 1));
                    }

                    double doubletapness = prevObj.GetDoubletapness(currObj);
                    effectiveRatio *= 1 - doubletapness * 0.75;
                    rhythmComplexitySum += Math.Sqrt(effectiveRatio * startRatio) * currHistoricalDecay;
                    startRatio = effectiveRatio;
                    previousIsland = island;

                    if (prevDelta + deltaDifferenceEpsilon < currDelta)
                        firstDeltaSwitch = false;

                    island = new Island((int)currDelta, deltaDifferenceEpsilon);
                }
            }
            else if (prevDelta > currDelta + deltaDifferenceEpsilon)
            {
                firstDeltaSwitch = true;
                if (currObj.BaseObject is Slider) effectiveRatio *= 0.6;
                if (prevObj.BaseObject is Slider) effectiveRatio *= 0.6;
                startRatio = effectiveRatio;
                island = new Island((int)currDelta, deltaDifferenceEpsilon);
            }

            lastObj = prevObj;
            prevObj = currObj;
        }

        double rhythmDifficulty = Math.Sqrt(4 + rhythmComplexitySum * rhythm_overall_multiplier) / 2.0;
        rhythmDifficulty *= 1 - current.GetDoubletapness(current.Next(0));
        return rhythmDifficulty;
    }

    private struct Island : IEquatable<Island>
    {
        private readonly double _eps;
        public int Delta { get; private set; }
        public int DeltaCount { get; private set; }

        public Island(double epsilon)
        {
            _eps = epsilon;
            Delta = int.MaxValue;
            DeltaCount = 0;
        }

        public Island(int delta, double epsilon)
        {
            _eps = epsilon;
            Delta = Math.Max(delta, OsuDifficultyHitObject.MIN_DELTA_TIME);
            DeltaCount = 1;
        }

        public void AddDelta(int delta)
        {
            if (Delta == int.MaxValue) Delta = Math.Max(delta, OsuDifficultyHitObject.MIN_DELTA_TIME);
            DeltaCount++;
        }

        public readonly bool IsSimilarPolarity(Island other) => DeltaCount % 2 == other.DeltaCount % 2;

        public readonly bool Equals(Island other) =>
            Math.Abs(Delta - other.Delta) < _eps && DeltaCount == other.DeltaCount;
    }
}

public static class FlashlightEvaluator
{
    private const double max_opacity_bonus = 0.4;
    private const double hidden_bonus = 0.2;
    private const double min_velocity = 0.5;
    private const double slider_multiplier = 1.3;
    private const double min_angle_multiplier = 0.2;

    public static double EvaluateDifficultyOf(OsuDifficultyHitObject current, bool hidden)
    {
        if (current.BaseObject is Spinner) return 0;

        double scalingFactor = 52.0 / current.Radius;
        double smallDistNerf = 1.0;
        double cumulativeStrainTime = 0.0;
        double result = 0.0;
        var lastObj = current;
        double angleRepeatCount = 0.0;

        for (int i = 0; i < Math.Min(current.Index, 10); i++)
        {
            var currentObj = current.Previous(i)!;
            cumulativeStrainTime += lastObj.AdjustedDeltaTime;

            if (currentObj.BaseObject is not Spinner)
            {
                double jumpDistance = (current.StackedStartPos - currentObj.StackedEndPos).Length();
                if (i == 0) smallDistNerf = Math.Min(1.0, jumpDistance / 75.0);

                double stackNerf = Math.Min(1.0, (currentObj.LazyJumpDistance / scalingFactor) / 25.0);
                double opacityBonus = 1.0 + max_opacity_bonus * (1.0 - current.OpacityAt(currentObj.BaseObject.Time, hidden));
                result += stackNerf * opacityBonus * scalingFactor * jumpDistance / cumulativeStrainTime;

                if (currentObj.Angle != null && current.Angle != null)
                {
                    if (Math.Abs(currentObj.Angle.Value - current.Angle.Value) < 0.02)
                        angleRepeatCount += Math.Max(1.0 - 0.1 * i, 0.0);
                }
            }
            lastObj = currentObj;
        }

        result = Math.Pow(smallDistNerf * result, 2.0);
        if (hidden) result *= 1.0 + hidden_bonus;
        result *= min_angle_multiplier + (1.0 - min_angle_multiplier) / (angleRepeatCount + 1.0);

        double sliderBonus = 0.0;
        if (current.BaseObject is Slider osuSlider)
        {
            double pixelTravelDistance = current.LazyTravelDistance / scalingFactor;
            sliderBonus = Math.Pow(Math.Max(0.0, pixelTravelDistance / current.TravelTime - min_velocity), 0.5);
            sliderBonus *= pixelTravelDistance;
            int repeatCount = Math.Max(0, osuSlider.Repeats - 1);
            if (repeatCount > 0) sliderBonus /= repeatCount + 1;
        }

        result += sliderBonus * slider_multiplier;
        return result;
    }
}
