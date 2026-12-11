// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// Ported from ppy/osu OsuRatingCalculator.cs

using OsuRender.Core.Beatmaps;

namespace OsuRender.Core.Difficulty;

public sealed class OsuRatingCalculator
{
    private const double difficulty_multiplier = 0.0675;

    private readonly Mods _mods;
    private readonly int _totalHits;
    private readonly double _approachRate;
    private readonly double _overallDifficulty;
    private readonly double _mechanicalDifficultyRating;
    private readonly double _sliderFactor;

    public OsuRatingCalculator(
        Mods mods,
        int totalHits,
        double approachRate,
        double overallDifficulty,
        double mechanicalDifficultyRating,
        double sliderFactor)
    {
        _mods = mods;
        _totalHits = totalHits;
        _approachRate = approachRate;
        _overallDifficulty = overallDifficulty;
        _mechanicalDifficultyRating = mechanicalDifficultyRating;
        _sliderFactor = sliderFactor;
    }

    public double ComputeAimRating(double aimDifficultyValue)
    {
        if (_mods.HasFlag(Mods.Relax2)) return 0;

        double aimRating = CalculateDifficultyRating(aimDifficultyValue);

        if (_mods.HasFlag(Mods.TouchDevice))
            aimRating = Math.Pow(aimRating, 0.8);

        if (_mods.HasFlag(Mods.Relax))
            aimRating *= 0.9;

        double ratingMultiplier = 1.0;

        double approachRateLengthBonus = 0.95 + 0.4 * Math.Min(1.0, _totalHits / 2000.0) +
                                         (_totalHits > 2000 ? Math.Log10(_totalHits / 2000.0) * 0.5 : 0.0);

        double approachRateFactor = 0.0;
        if (_approachRate > 10.33)
            approachRateFactor = 0.3 * (_approachRate - 10.33);
        else if (_approachRate < 8.0)
            approachRateFactor = 0.05 * (8.0 - _approachRate);

        if (_mods.HasFlag(Mods.Relax))
            approachRateFactor = 0.0;

        ratingMultiplier += approachRateFactor * approachRateLengthBonus;

        if (_mods.HasFlag(Mods.Hidden))
        {
            double visibilityFactor = CalculateAimVisibilityFactor(_approachRate);
            ratingMultiplier += CalculateVisibilityBonus(_approachRate, visibilityFactor, _sliderFactor);
        }

        ratingMultiplier *= 0.98 + Math.Pow(Math.Max(0, _overallDifficulty), 2) / 2500.0;

        return aimRating * Math.Cbrt(ratingMultiplier);
    }

    public double ComputeSpeedRating(double speedDifficultyValue)
    {
        if (_mods.HasFlag(Mods.Relax)) return 0;

        double speedRating = CalculateDifficultyRating(speedDifficultyValue);

        if (_mods.HasFlag(Mods.Relax2))
            speedRating *= 0.5;

        double ratingMultiplier = 1.0;

        double approachRateLengthBonus = 0.95 + 0.4 * Math.Min(1.0, _totalHits / 2000.0) +
                                         (_totalHits > 2000 ? Math.Log10(_totalHits / 2000.0) * 0.5 : 0.0);

        double approachRateFactor = 0.0;
        if (_approachRate > 10.33)
            approachRateFactor = 0.3 * (_approachRate - 10.33);

        if (_mods.HasFlag(Mods.Relax2))
            approachRateFactor = 0.0;

        ratingMultiplier += approachRateFactor * approachRateLengthBonus;

        if (_mods.HasFlag(Mods.Hidden))
        {
            double visibilityFactor = CalculateSpeedVisibilityFactor(_approachRate);
            ratingMultiplier += CalculateVisibilityBonus(_approachRate, visibilityFactor);
        }

        ratingMultiplier *= 0.95 + Math.Pow(Math.Max(0, _overallDifficulty), 2) / 750.0;

        return speedRating * Math.Cbrt(ratingMultiplier);
    }

    public double ComputeFlashlightRating(double flashlightDifficultyValue)
    {
        if (!_mods.HasFlag(Mods.Flashlight)) return 0;

        double flashlightRating = CalculateDifficultyRating(flashlightDifficultyValue);

        if (_mods.HasFlag(Mods.TouchDevice))
            flashlightRating = Math.Pow(flashlightRating, 0.8);

        if (_mods.HasFlag(Mods.Relax))
            flashlightRating *= 0.7;
        else if (_mods.HasFlag(Mods.Relax2))
            flashlightRating *= 0.4;

        double ratingMultiplier = 1.0;
        ratingMultiplier *= 0.7 + 0.1 * Math.Min(1.0, _totalHits / 200.0) +
                            (_totalHits > 200 ? 0.2 * Math.Min(1.0, (_totalHits - 200) / 200.0) : 0.0);
        ratingMultiplier *= 0.98 + Math.Pow(Math.Max(0, _overallDifficulty), 2) / 2500.0;

        return flashlightRating * Math.Sqrt(ratingMultiplier);
    }

    private double CalculateAimVisibilityFactor(double approachRate)
    {
        const double ar_factor_end_point = 11.5;
        double mechanicalDifficultyFactor = DiffUtils.ReverseLerp(_mechanicalDifficultyRating, 5, 10);
        double arFactorStartingPoint = DiffUtils.Lerp(9, 10.33, mechanicalDifficultyFactor);
        return DiffUtils.ReverseLerp(approachRate, ar_factor_end_point, arFactorStartingPoint);
    }

    private double CalculateSpeedVisibilityFactor(double approachRate)
    {
        const double ar_factor_end_point = 11.5;
        double mechanicalDifficultyFactor = DiffUtils.ReverseLerp(_mechanicalDifficultyRating, 5, 10);
        double arFactorStartingPoint = DiffUtils.Lerp(10, 10.33, mechanicalDifficultyFactor);
        return DiffUtils.ReverseLerp(approachRate, ar_factor_end_point, arFactorStartingPoint);
    }

    public static double CalculateVisibilityBonus(double approachRate, double visibilityFactor = 1, double sliderFactor = 1)
    {
        double readingBonus = 0.04 * (12.0 - Math.Max(approachRate, 7));
        readingBonus *= visibilityFactor;

        double sliderVisibilityFactor = Math.Pow(sliderFactor, 3);
        if (approachRate < 7)
            readingBonus += 0.045 * (7.0 - Math.Max(approachRate, 0)) * sliderVisibilityFactor;
        if (approachRate < 0)
            readingBonus += 0.1 * (1 - Math.Pow(1.5, approachRate)) * sliderVisibilityFactor;

        return readingBonus;
    }

    public static double CalculateDifficultyRating(double difficultyValue) =>
        Math.Sqrt(difficultyValue) * difficulty_multiplier;
}
