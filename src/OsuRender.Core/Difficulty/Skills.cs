// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// Ported from ppy/osu StrainSkill.cs, OsuStrainSkill.cs, Aim.cs, Speed.cs, Flashlight.cs, OsuStrainUtils.cs

using OsuRender.Core.Beatmaps;

namespace OsuRender.Core.Difficulty;

public abstract class StrainSkill
{
    protected virtual double DecayWeight => 0.9;
    protected virtual int SectionLength => 400;

    private double _currentSectionPeak;
    private double _currentSectionEnd;
    private readonly List<double> _strainPeaks = new();
    protected readonly List<double> ObjectStrains = new();

    protected Mods Mods { get; }

    protected StrainSkill(Mods mods) => Mods = mods;

    protected abstract double StrainValueAt(OsuDifficultyHitObject current);
    protected abstract double CalculateInitialStrain(double time, OsuDifficultyHitObject current);

    public void Process(OsuDifficultyHitObject current)
    {
        if (current.Index == 0)
            _currentSectionEnd = Math.Ceiling(current.StartTime / SectionLength) * SectionLength;

        while (current.StartTime > _currentSectionEnd)
        {
            _strainPeaks.Add(_currentSectionPeak);
            _currentSectionPeak = CalculateInitialStrain(_currentSectionEnd, current);
            _currentSectionEnd += SectionLength;
        }

        double strain = StrainValueAt(current);
        _currentSectionPeak = Math.Max(strain, _currentSectionPeak);
        ObjectStrains.Add(strain);
    }

    public IEnumerable<double> GetCurrentStrainPeaks() => _strainPeaks.Append(_currentSectionPeak);

    public virtual double DifficultyValue()
    {
        double difficulty = 0;
        double weight = 1;
        foreach (double strain in GetCurrentStrainPeaks().Where(p => p > 0).OrderDescending())
        {
            difficulty += strain * weight;
            weight *= DecayWeight;
        }
        return difficulty;
    }

    public double CountTopWeightedStrains() => CountTopWeightedStrains(DifficultyValue());

    public double CountTopWeightedStrains(double difficultyValue)
    {
        if (ObjectStrains.Count == 0) return 0.0;
        double consistentTopStrain = difficultyValue / 10;
        if (consistentTopStrain == 0) return ObjectStrains.Count;
        double sum = 0.0;
        for (int i = 0; i < ObjectStrains.Count; i++)
            sum += 1.1 / (1 + Math.Exp(-10 * (ObjectStrains[i] / consistentTopStrain - 0.88)));
        return sum;
    }
}

public abstract class OsuStrainSkill : StrainSkill
{
    private readonly List<double> _workStrains = new();

    protected virtual int ReducedSectionCount => 10;
    protected virtual double ReducedStrainBaseline => 0.75;

    protected OsuStrainSkill(Mods mods) : base(mods) { }

    public override double DifficultyValue()
    {
        _workStrains.Clear();
        foreach (double p in GetCurrentStrainPeaks())
        {
            if (p > 0) _workStrains.Add(p);
        }

        int count = _workStrains.Count;
        if (count == 0) return 0;

        _workStrains.Sort((a, b) => b.CompareTo(a));

        int reducedCount = Math.Min(count, ReducedSectionCount);
        for (int i = 0; i < reducedCount; i++)
        {
            double scale = Math.Log10(DiffUtils.Lerp(1, 10, Math.Clamp((float)i / ReducedSectionCount, 0, 1)));
            _workStrains[i] *= DiffUtils.Lerp(ReducedStrainBaseline, 1.0, scale);
        }

        // Re-insert only the modified prefix into the already descending-sorted array (avoids second full sort)
        for (int i = reducedCount - 1; i >= 0; i--)
        {
            double val = _workStrains[i];
            int j = i + 1;
            while (j < count && _workStrains[j] > val)
            {
                _workStrains[j - 1] = _workStrains[j];
                j++;
            }
            _workStrains[j - 1] = val;
        }

        double difficulty = 0;
        double weight = 1;
        for (int i = 0; i < count; i++)
        {
            difficulty += _workStrains[i] * weight;
            weight *= DecayWeight;
        }
        return difficulty;
    }

    public static double DifficultyToPerformance(double difficulty) =>
        Math.Pow(5.0 * Math.Max(1.0, difficulty / 0.0675) - 4.0, 3.0) / 100000.0;

    public static double CountTopWeightedSliders(IReadOnlyList<double> sliderStrains, double difficultyValue)
    {
        if (sliderStrains.Count == 0) return 0;
        double consistentTopStrain = difficultyValue / 10;
        if (consistentTopStrain == 0) return 0;
        double sum = 0;
        for (int i = 0; i < sliderStrains.Count; i++)
            sum += DiffUtils.Logistic(sliderStrains[i] / consistentTopStrain, 0.88, 10, 1.1);
        return sum;
    }
}

public sealed class AimSkill : OsuStrainSkill
{
    public bool IncludeSliders { get; }
    private double _currentStrain;
    private readonly List<double> _sliderStrains = new();

    private const double skillMultiplier = 26.0;
    private const double strainDecayBase = 0.15;

    public AimSkill(Mods mods, bool includeSliders) : base(mods) => IncludeSliders = includeSliders;

    private static double StrainDecay(double ms) => Math.Pow(strainDecayBase, ms / 1000.0);

    protected override double CalculateInitialStrain(double time, OsuDifficultyHitObject current) =>
        _currentStrain * StrainDecay(time - current.Previous(0)!.StartTime);

    protected override double StrainValueAt(OsuDifficultyHitObject current)
    {
        _currentStrain *= StrainDecay(current.DeltaTime);
        _currentStrain += AimEvaluator.EvaluateDifficultyOf(current, IncludeSliders) * skillMultiplier;
        if (current.BaseObject is Slider)
            _sliderStrains.Add(_currentStrain);
        return _currentStrain;
    }

    public double GetDifficultSliders()
    {
        if (_sliderStrains.Count == 0) return 0;
        double maxSliderStrain = _sliderStrains.Max();
        if (maxSliderStrain == 0) return 0;
        return _sliderStrains.Sum(strain => 1.0 / (1.0 + Math.Exp(-(strain / maxSliderStrain * 12.0 - 6.0))));
    }

    public double CountTopWeightedSliders() => CountTopWeightedSliders(_sliderStrains, DifficultyValue());
    public double CountTopWeightedSliders(double difficultyValue) => CountTopWeightedSliders(_sliderStrains, difficultyValue);
}

public sealed class SpeedSkill : OsuStrainSkill
{
    private const double skillMultiplier = 1.47;
    private const double strainDecayBase = 0.3;

    private double _currentStrain;
    private double _currentRhythm;
    private readonly List<double> _sliderStrains = new();

    protected override int ReducedSectionCount => 5;

    public SpeedSkill(Mods mods) : base(mods) { }

    private static double StrainDecay(double ms) => Math.Pow(strainDecayBase, ms / 1000.0);

    protected override double CalculateInitialStrain(double time, OsuDifficultyHitObject current) =>
        (_currentStrain * _currentRhythm) * StrainDecay(time - current.Previous(0)!.StartTime);

    protected override double StrainValueAt(OsuDifficultyHitObject current)
    {
        _currentStrain *= StrainDecay(current.AdjustedDeltaTime);
        _currentStrain += SpeedEvaluator.EvaluateDifficultyOf(current, Mods) * skillMultiplier;
        _currentRhythm = RhythmEvaluator.EvaluateDifficultyOf(current);

        double totalStrain = _currentStrain * _currentRhythm;
        if (current.BaseObject is Slider)
            _sliderStrains.Add(totalStrain);
        return totalStrain;
    }

    public double RelevantNoteCount()
    {
        if (ObjectStrains.Count == 0) return 0;
        double maxStrain = ObjectStrains.Max();
        if (maxStrain == 0) return 0;
        return ObjectStrains.Sum(strain => 1.0 / (1.0 + Math.Exp(-(strain / maxStrain * 12.0 - 6.0))));
    }

    public double CountTopWeightedSliders() => CountTopWeightedSliders(_sliderStrains, DifficultyValue());
    public double CountTopWeightedSliders(double difficultyValue) => CountTopWeightedSliders(_sliderStrains, difficultyValue);
}

public sealed class FlashlightSkill : StrainSkill
{
    private readonly bool _hasHiddenMod;
    private const double skillMultiplier = 0.05512;
    private const double strainDecayBase = 0.15;
    private double _currentStrain;

    public FlashlightSkill(Mods mods) : base(mods) => _hasHiddenMod = mods.HasFlag(Mods.Hidden);

    private static double StrainDecay(double ms) => Math.Pow(strainDecayBase, ms / 1000.0);

    protected override double CalculateInitialStrain(double time, OsuDifficultyHitObject current) =>
        _currentStrain * StrainDecay(time - current.Previous(0)!.StartTime);

    protected override double StrainValueAt(OsuDifficultyHitObject current)
    {
        _currentStrain *= StrainDecay(current.DeltaTime);
        _currentStrain += FlashlightEvaluator.EvaluateDifficultyOf(current, _hasHiddenMod) * skillMultiplier;
        return _currentStrain;
    }

    public override double DifficultyValue() => GetCurrentStrainPeaks().Sum();
    public static double DifficultyToPerformance(double difficulty) => 25.0 * Math.Pow(difficulty, 2);
}
