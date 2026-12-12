// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// Ported from ppy/osu OsuPerformanceCalculator.cs and OsuLegacyScoreMissCalculator.cs

using OsuRender.Core.Beatmaps;

namespace OsuRender.Core.Difficulty;

public static class OsuPerformanceCalculator
{
    public const double PERFORMANCE_BASE_MULTIPLIER = 1.14;

    public static OsuPerformanceAttributes Calculate(
        OsuDifficultyAttributes attrs,
        Beatmap map,
        Mods mods,
        int countGreat,
        int countOk,
        int countMeh,
        int countMiss,
        int scoreMaxCombo,
        long? legacyTotalScore = null,
        BeatmapDifficulty? precomputedDiff = null)
    {
        int totalHits = countGreat + countOk + countMeh + countMiss;
        int totalSuccessfulHits = countGreat + countOk + countMeh;
        int totalImperfectHits = countOk + countMeh + countMiss;

        double accuracy = totalHits > 0
            ? Math.Clamp((300.0 * countGreat + 100.0 * countOk + 50.0 * countMeh) / (300.0 * totalHits), 0.0, 1.0)
            : 1.0;

        scoreMaxCombo = Math.Clamp(scoreMaxCombo, 0, attrs.MaxCombo);

        var diff = precomputedDiff ?? DifficultyMods.CalculateDifficulty(map, mods);
        double clockRate = diff.ClockRate;

        double greatHitWindow = (Math.Floor(80.0 - 6.0 * diff.OD) - 0.5) / clockRate;
        double okHitWindow = (Math.Floor(140.0 - 8.0 * diff.OD) - 0.5) / clockRate;
        double mehHitWindow = (Math.Floor(200.0 - 10.0 * diff.OD) - 0.5) / clockRate;

        double approachRate = OsuDifficultyCalculator.CalculateRateAdjustedApproachRate(diff.AR, clockRate);
        double overallDifficulty = OsuDifficultyCalculator.CalculateRateAdjustedOverallDifficulty(diff.OD, clockRate);

        bool usingClassicSliderAccuracy = !mods.HasFlag(Mods.ScoreV2);
        double effectiveMissCount = countMiss;

        if (usingClassicSliderAccuracy && legacyTotalScore is > 0 && attrs.MaximumLegacyComboScore > 0)
        {
            effectiveMissCount = CalculateLegacyScoreMissCount(
                attrs, mods, accuracy, scoreMaxCombo, countGreat, countOk, countMeh, countMiss, legacyTotalScore.Value);
        }
        else
        {
            effectiveMissCount = CalculateComboBasedEstimatedMissCount(
                attrs, scoreMaxCombo, countMiss, totalImperfectHits);
        }

        effectiveMissCount = Math.Max(countMiss, effectiveMissCount);
        effectiveMissCount = Math.Min(totalHits, effectiveMissCount);

        double multiplier = PERFORMANCE_BASE_MULTIPLIER;

        if (mods.HasFlag(Mods.NoFail))
            multiplier *= Math.Max(0.90, 1.0 - 0.02 * effectiveMissCount);

        if (mods.HasFlag(Mods.SpunOut) && totalHits > 0)
            multiplier *= 1.0 - Math.Pow((double)attrs.SpinnerCount / totalHits, 0.85);

        if (mods.HasFlag(Mods.Relax))
        {
            double okMultiplier = 0.75 * Math.Max(0.0, overallDifficulty > 0.0 ? 1 - overallDifficulty / 13.33 : 1.0);
            double mehMultiplier = Math.Max(0.0, overallDifficulty > 0.0 ? 1 - Math.Pow(overallDifficulty / 13.33, 5) : 1.0);
            effectiveMissCount = Math.Min(effectiveMissCount + countOk * okMultiplier + countMeh * mehMultiplier, totalHits);
        }

        double? speedDeviation = CalculateSpeedDeviation(
            attrs, totalHits, totalSuccessfulHits, countGreat, countOk, countMeh, countMiss,
            greatHitWindow, okHitWindow, mehHitWindow);

        double aimValue = ComputeAimValue(
            attrs, mods, accuracy, scoreMaxCombo, totalHits, totalImperfectHits, countOk, countMeh, usingClassicSliderAccuracy, effectiveMissCount);

        double speedValue = ComputeSpeedValue(
            attrs, mods, accuracy, scoreMaxCombo, totalHits, totalImperfectHits,
            countGreat, countOk, countMeh, usingClassicSliderAccuracy, effectiveMissCount, speedDeviation, overallDifficulty);

        double accuracyValue = ComputeAccuracyValue(
            attrs, mods, totalHits, countGreat, countOk, countMeh, overallDifficulty, approachRate, usingClassicSliderAccuracy);

        double flashlightValue = ComputeFlashlightValue(
            attrs, mods, accuracy, scoreMaxCombo, totalHits, effectiveMissCount);

        double totalValue = Math.Pow(
            Math.Pow(aimValue, 1.1) +
            Math.Pow(speedValue, 1.1) +
            Math.Pow(accuracyValue, 1.1) +
            Math.Pow(flashlightValue, 1.1), 1.0 / 1.1) * multiplier;

        return new OsuPerformanceAttributes
        {
            Aim = aimValue,
            Speed = speedValue,
            Accuracy = accuracyValue,
            Flashlight = flashlightValue,
            EffectiveMissCount = effectiveMissCount,
            Total = totalValue
        };
    }

    private static double ComputeAimValue(
        OsuDifficultyAttributes attrs,
        Mods mods,
        double accuracy,
        int scoreMaxCombo,
        int totalHits,
        int totalImperfectHits,
        int countOk,
        int countMeh,
        bool usingClassicSliderAccuracy,
        double effectiveMissCount)
    {
        if (mods.HasFlag(Mods.Relax2)) return 0.0;

        double aimDifficulty = attrs.AimDifficulty;
        if (attrs.SliderCount > 0 && attrs.AimDifficultSliderCount > 0)
        {
            double estDropped = Math.Clamp(Math.Min(totalImperfectHits, attrs.MaxCombo - scoreMaxCombo), 0, attrs.AimDifficultSliderCount);
            double sliderNerfFactor = (1 - attrs.SliderFactor) * Math.Pow(1 - estDropped / attrs.AimDifficultSliderCount, 3) + attrs.SliderFactor;
            aimDifficulty *= sliderNerfFactor;
        }

        double aimValue = OsuStrainSkill.DifficultyToPerformance(aimDifficulty);
        double lengthBonus = 0.95 + 0.4 * Math.Min(1.0, totalHits / 2000.0) +
                             (totalHits > 2000 ? Math.Log10(totalHits / 2000.0) * 0.5 : 0.0);
        aimValue *= lengthBonus;

        if (effectiveMissCount > 0)
        {
            double estSliderBreaks = CalculateEstimatedSliderBreaks(attrs.AimTopWeightedSliderFactor, attrs, scoreMaxCombo, countOk, countMeh, usingClassicSliderAccuracy, effectiveMissCount);
            double relevantMiss = Math.Min(effectiveMissCount + estSliderBreaks, totalImperfectHits);
            aimValue *= CalculateMissPenalty(relevantMiss, attrs.AimDifficultStrainCount);
        }

        aimValue *= accuracy;
        return aimValue;
    }

    private static double ComputeSpeedValue(
        OsuDifficultyAttributes attrs,
        Mods mods,
        double accuracy,
        int scoreMaxCombo,
        int totalHits,
        int totalImperfectHits,
        int countGreat,
        int countOk,
        int countMeh,
        bool usingClassicSliderAccuracy,
        double effectiveMissCount,
        double? speedDeviation,
        double overallDifficulty)
    {
        if (mods.HasFlag(Mods.Relax) || speedDeviation == null) return 0.0;

        double speedValue = OsuStrainSkill.DifficultyToPerformance(attrs.SpeedDifficulty);
        double lengthBonus = 0.95 + 0.4 * Math.Min(1.0, totalHits / 2000.0) +
                             (totalHits > 2000 ? Math.Log10(totalHits / 2000.0) * 0.5 : 0.0);
        speedValue *= lengthBonus;

        if (effectiveMissCount > 0)
        {
            double estSliderBreaks = CalculateEstimatedSliderBreaks(attrs.SpeedTopWeightedSliderFactor, attrs, scoreMaxCombo, countOk, countMeh, usingClassicSliderAccuracy, effectiveMissCount);
            double relevantMiss = Math.Min(effectiveMissCount + estSliderBreaks, totalImperfectHits);
            speedValue *= CalculateMissPenalty(relevantMiss, attrs.SpeedDifficultStrainCount);
        }

        double speedHighDev = CalculateSpeedHighDeviationNerf(attrs, speedDeviation);
        speedValue *= speedHighDev;

        double relevantTotalDiff = Math.Max(0, totalHits - attrs.SpeedNoteCount);
        double relevantCountGreat = Math.Max(0, countGreat - relevantTotalDiff);
        double relevantCountOk = Math.Max(0, countOk - Math.Max(0, relevantTotalDiff - countGreat));
        double relevantCountMeh = Math.Max(0, countMeh - Math.Max(0, relevantTotalDiff - countGreat - countOk));
        double relevantAccuracy = attrs.SpeedNoteCount == 0
            ? 0
            : (relevantCountGreat * 6.0 + relevantCountOk * 2.0 + relevantCountMeh) / (attrs.SpeedNoteCount * 6.0);

        speedValue *= Math.Pow((accuracy + relevantAccuracy) / 2.0, (14.5 - Math.Max(overallDifficulty, 8.0)) / 2.0);
        return speedValue;
    }

    private static double ComputeAccuracyValue(
        OsuDifficultyAttributes attrs,
        Mods mods,
        int totalHits,
        int countGreat,
        int countOk,
        int countMeh,
        double overallDifficulty,
        double approachRate,
        bool usingClassicSliderAccuracy)
    {
        if (mods.HasFlag(Mods.Relax)) return 0.0;

        int amountWithAcc = usingClassicSliderAccuracy
            ? attrs.HitCircleCount
            : totalHits;

        double betterAcc = amountWithAcc > 0
            ? ((countGreat - Math.Max(totalHits - amountWithAcc, 0)) * 6 + countOk * 2 + countMeh) / (double)(amountWithAcc * 6)
            : 0;
        if (betterAcc < 0) betterAcc = 0;

        double accValue = Math.Pow(1.52163, overallDifficulty) * Math.Pow(betterAcc, 24) * 2.83;
        accValue *= Math.Min(1.15, Math.Pow(amountWithAcc / 1000.0, 0.3));

        if (mods.HasFlag(Mods.Hidden))
            accValue *= 1.0 + 0.08 * DiffUtils.ReverseLerp(approachRate, 11.5, 10);

        if (mods.HasFlag(Mods.Flashlight))
            accValue *= 1.02;

        return accValue;
    }

    private static double ComputeFlashlightValue(
        OsuDifficultyAttributes attrs,
        Mods mods,
        double accuracy,
        int scoreMaxCombo,
        int totalHits,
        double effectiveMissCount)
    {
        if (!mods.HasFlag(Mods.Flashlight)) return 0.0;

        double flValue = FlashlightSkill.DifficultyToPerformance(attrs.FlashlightDifficulty);
        if (effectiveMissCount > 0)
            flValue *= 0.97 * Math.Pow(1 - Math.Pow(effectiveMissCount / totalHits, 0.775), Math.Pow(effectiveMissCount, 0.875));

        double comboScaling = attrs.MaxCombo <= 0 ? 1.0 : Math.Min(Math.Pow(scoreMaxCombo, 0.8) / Math.Pow(attrs.MaxCombo, 0.8), 1.0);
        flValue *= comboScaling;
        flValue *= 0.5 + accuracy / 2.0;
        return flValue;
    }

    private static double CalculateComboBasedEstimatedMissCount(
        OsuDifficultyAttributes attrs, int scoreMaxCombo, int countMiss, int totalImperfectHits)
    {
        if (attrs.SliderCount <= 0) return countMiss;

        double missCount = countMiss;
        double fullComboThreshold = attrs.MaxCombo - 0.1 * attrs.SliderCount;
        if (scoreMaxCombo < fullComboThreshold)
            missCount = fullComboThreshold / Math.Max(1.0, scoreMaxCombo);

        missCount = Math.Min(missCount, totalImperfectHits);
        int maxPossibleSliderBreaks = Math.Min(attrs.SliderCount, (attrs.MaxCombo - scoreMaxCombo) / 2);
        double sliderBreaks = missCount - countMiss;
        if (sliderBreaks > maxPossibleSliderBreaks)
            missCount = countMiss + maxPossibleSliderBreaks;
        return missCount;
    }

    private static double CalculateLegacyScoreMissCount(
        OsuDifficultyAttributes attrs, Mods mods, double accuracy, int scoreMaxCombo,
        int countGreat, int countOk, int countMeh, int countMiss, long legacyScore)
    {
        if (attrs.MaxCombo <= 2 || attrs.LegacyScoreBaseMultiplier <= 0) return countMiss;

        double scoreV1Mult = attrs.LegacyScoreBaseMultiplier * mods.ScoreMultiplier();
        double rawComboScore = attrs.MaximumLegacyComboScore / (300.0 / 25.0 * attrs.LegacyScoreBaseMultiplier);
        double relComboPerObj = (attrs.MaxCombo - 2) * (double)attrs.MaxCombo / Math.Max(attrs.MaxCombo + 2 * (rawComboScore - 1), 1);

        int totalHits = countGreat + countOk + countMeh + countMiss;
        double maxMissCount = CalculateMaxComboBasedMissCount(attrs, scoreMaxCombo, countOk, countMeh, countMiss);

        double scoreDuringMax = CalcScoreAtCombo(scoreMaxCombo, relComboPerObj, scoreV1Mult, accuracy, totalHits, countMiss, attrs);
        double remainingScore = legacyScore - scoreDuringMax;
        if (remainingScore <= 0) return maxMissCount;

        double remainingCombo = attrs.MaxCombo - scoreMaxCombo;
        double expectedRemaining = CalcScoreAtCombo(remainingCombo, relComboPerObj, scoreV1Mult, accuracy, totalHits, countMiss, attrs);
        double scoreBasedMiss = Math.Max(expectedRemaining / remainingScore, 1.0);
        return Math.Min(scoreBasedMiss, maxMissCount);
    }

    private static double CalcScoreAtCombo(
        double combo, double relComboPerObj, double scoreV1Mult, double accuracy, int totalHits, int countMiss, OsuDifficultyAttributes attrs)
    {
        if (attrs.MaxCombo <= 0 || relComboPerObj <= 0 || combo <= 0) return 0;

        double estObjects = Math.Max(0.0, combo / relComboPerObj - 1);
        double comboScore = (2 * (relComboPerObj - 1) + (estObjects - 1) * relComboPerObj) * estObjects / 2.0;
        comboScore = Math.Max(0.0, comboScore) * accuracy * 300.0 / 25.0 * scoreV1Mult;
        double objectsHit = Math.Max(0.0, (totalHits - countMiss) * combo / attrs.MaxCombo);
        double nonComboScore = (300.0 + attrs.NestedScorePerObject) * accuracy * objectsHit;
        return comboScore + nonComboScore;
    }

    private static double CalculateMaxComboBasedMissCount(
        OsuDifficultyAttributes attrs, int scoreMaxCombo, int countOk, int countMeh, int countMiss)
    {
        if (attrs.SliderCount <= 0) return countMiss;
        int totalImperfect = countOk + countMeh + countMiss;
        double missCount = 0;
        double fullComboThreshold = attrs.MaxCombo - 0.1 * attrs.SliderCount;
        if (scoreMaxCombo < fullComboThreshold)
            missCount = Math.Pow(fullComboThreshold / Math.Max(1.0, scoreMaxCombo), 2.5);
        missCount = Math.Min(missCount, totalImperfect);
        int maxPossibleSliderBreaks = Math.Min(attrs.SliderCount, (attrs.MaxCombo - scoreMaxCombo) / 2);
        if (missCount - countMiss > maxPossibleSliderBreaks)
            missCount = countMiss + maxPossibleSliderBreaks;
        return missCount;
    }

    private static double CalculateEstimatedSliderBreaks(
        double topWeightedSliderFactor, OsuDifficultyAttributes attrs, int scoreMaxCombo, int countOk, int countMeh, bool usingClassicSliderAccuracy, double effectiveMissCount)
    {
        int nonMissMistakes = usingClassicSliderAccuracy ? countOk : countOk + countMeh;
        if (nonMissMistakes <= 0) return 0;
        double missedComboPct = 1.0 - (double)scoreMaxCombo / Math.Max(1, attrs.MaxCombo);
        double estBreaks = Math.Min(nonMissMistakes, effectiveMissCount * topWeightedSliderFactor);
        double okAdj = (nonMissMistakes - estBreaks + 0.5) / nonMissMistakes;
        estBreaks *= DiffUtils.Smoothstep(effectiveMissCount, 1, 2);
        return estBreaks * okAdj * DiffUtils.Logistic(missedComboPct, 0.33, 15);
    }

    private static double? CalculateSpeedDeviation(
        OsuDifficultyAttributes attrs, int totalHits, int totalSuccessfulHits,
        int countGreat, int countOk, int countMeh, int countMiss,
        double greatHw, double okHw, double mehHw)
    {
        if (totalSuccessfulHits == 0) return null;

        double speedNoteCount = attrs.SpeedNoteCount + (totalHits - attrs.SpeedNoteCount) * 0.1;
        double relMiss = Math.Min(countMiss, speedNoteCount);
        double relMeh = Math.Min(countMeh, speedNoteCount - relMiss);
        double relOk = Math.Min(countOk, speedNoteCount - relMiss - relMeh);
        double relGreat = Math.Max(0, speedNoteCount - relMiss - relMeh - relOk);

        if (relGreat + relOk + relMeh <= 0) return null;

        double n = Math.Max(1, relGreat + relOk);
        double p = relGreat / n;
        const double z = 2.32634787404;
        double pLower = Math.Min(p, (n * p + z * z / 2) / (n + z * z) - z / (n + z * z) * Math.Sqrt(n * p * (1 - p) + z * z / 4));

        double deviation;
        if (pLower > 0.01)
        {
            deviation = greatHw / (Math.Sqrt(2) * DiffUtils.ErfInv(pLower));
            double tail = Math.Sqrt(2 / Math.PI) * okHw * Math.Exp(-0.5 * Math.Pow(okHw / deviation, 2))
                          / (deviation * DiffUtils.Erf(okHw / (Math.Sqrt(2) * deviation)));
            deviation *= Math.Sqrt(Math.Max(0.0, 1.0 - tail));
        }
        else
        {
            deviation = okHw / Math.Sqrt(3);
        }

        double mehVar = (mehHw * mehHw + okHw * mehHw + okHw * okHw) / 3.0;
        return Math.Sqrt(((relGreat + relOk) * deviation * deviation + relMeh * mehVar) / (relGreat + relOk + relMeh));
    }

    private static double CalculateSpeedHighDeviationNerf(OsuDifficultyAttributes attrs, double? speedDeviation)
    {
        if (speedDeviation == null) return 0;
        double speedValue = OsuStrainSkill.DifficultyToPerformance(attrs.SpeedDifficulty);
        double cutoff = 100 + 220 * Math.Pow(22 / speedDeviation.Value, 6.5);
        if (speedValue <= cutoff) return 1.0;

        const double scale = 50;
        double adjusted = scale * (Math.Log((speedValue - cutoff) / scale + 1) + cutoff / scale);
        double lerp = 1 - DiffUtils.ReverseLerp(speedDeviation.Value, 22.0, 27.0);
        adjusted = DiffUtils.Lerp(adjusted, speedValue, lerp);
        return adjusted / speedValue;
    }

    private static double CalculateMissPenalty(double missCount, double difficultStrainCount)
    {
        if (difficultStrainCount <= 1.0001) return 1.0 / (missCount + 1.0);
        return 0.96 / ((missCount / (4 * Math.Pow(Math.Log(difficultStrainCount), 0.94))) + 1);
    }
}
