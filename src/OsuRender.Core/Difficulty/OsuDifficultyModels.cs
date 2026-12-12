// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// Ported from ppy/osu OsuDifficultyAttributes.cs, OsuPerformanceAttributes.cs, OsuDifficultyHitObject.cs

using System.Numerics;
using OsuRender.Core.Beatmaps;

namespace OsuRender.Core.Difficulty;

public sealed class OsuDifficultyAttributes
{
    public double StarRating { get; set; }
    public Mods Mods { get; set; }
    public double AimDifficulty { get; set; }
    public double AimDifficultSliderCount { get; set; }
    public double SpeedDifficulty { get; set; }
    public double SpeedNoteCount { get; set; }
    public double FlashlightDifficulty { get; set; }
    public double SliderFactor { get; set; }
    public double AimDifficultStrainCount { get; set; }
    public double SpeedDifficultStrainCount { get; set; }
    public double AimTopWeightedSliderFactor { get; set; }
    public double SpeedTopWeightedSliderFactor { get; set; }
    public double DrainRate { get; set; }
    public int MaxCombo { get; set; }
    public int HitCircleCount { get; set; }
    public int SliderCount { get; set; }
    public int SpinnerCount { get; set; }
    public double NestedScorePerObject { get; set; }
    public double LegacyScoreBaseMultiplier { get; set; }
    public double MaximumLegacyComboScore { get; set; }
}

public sealed class OsuPerformanceAttributes
{
    public double Aim { get; set; }
    public double Speed { get; set; }
    public double Accuracy { get; set; }
    public double Flashlight { get; set; }
    public double EffectiveMissCount { get; set; }
    public double Total { get; set; }
}

public sealed class OsuDifficultyHitObject
{
    public const int NORMALISED_RADIUS = 50;
    public const int NORMALISED_DIAMETER = NORMALISED_RADIUS * 2;
    public const int MIN_DELTA_TIME = 25;

    private const float maximum_slider_radius = NORMALISED_RADIUS * 2.4f;
    private const float assumed_slider_radius = NORMALISED_RADIUS * 1.8f;

    private readonly IReadOnlyList<OsuDifficultyHitObject> _objects;

    public int Index { get; }
    public HitObject BaseObject { get; }
    public HitObject LastObject { get; }
    public double DeltaTime { get; }
    public double StartTime { get; }
    public double EndTime { get; }
    public double AdjustedDeltaTime { get; }

    public double LazyJumpDistance { get; private set; }
    public double MinimumJumpDistance { get; private set; }
    public double MinimumJumpTime { get; private set; }
    public double TravelDistance { get; private set; }
    public double TravelTime { get; private set; }
    public Vector2? LazyEndPosition { get; private set; }
    public double LazyTravelDistance { get; private set; }
    public double LazyTravelTime { get; private set; }
    public double? Angle { get; private set; }
    public double HitWindowGreat { get; private set; }
    public double SmallCircleBonus { get; private set; }

    public float Radius { get; }
    public float StackOffset { get; }
    public double TimePreempt { get; }
    public double TimeFadeIn { get; }

    public Vector2 StackedStartPos => BaseObject.StackedPosition(StackOffset);
    public Vector2 LastStackedStartPos => LastObject.StackedPosition(StackOffset);
    public Vector2 StackedEndPos => BaseObject is Slider s
        ? s.Path.PositionAt((s.Repeats & 1) == 1 ? 1.0 : 0.0) + new Vector2(s.StackHeight * StackOffset)
        : StackedStartPos;

    private readonly OsuDifficultyHitObject? _lastLastObj;
    private readonly OsuDifficultyHitObject? _lastObj;

    public OsuDifficultyHitObject(
        HitObject hitObject,
        HitObject lastObject,
        double clockRate,
        BeatmapDifficulty diff,
        List<OsuDifficultyHitObject> objects,
        int index,
        OsuDifficultyHitObject? firstObjectHelper = null)
    {
        _objects = objects;
        Index = index;
        BaseObject = hitObject;
        LastObject = lastObject;

        DeltaTime = (hitObject.Time - lastObject.Time) / clockRate;
        StartTime = hitObject.Time / clockRate;
        EndTime = hitObject.EndTime / clockRate;
        AdjustedDeltaTime = Math.Max(DeltaTime, MIN_DELTA_TIME);

        Radius = diff.CircleRadius;
        StackOffset = diff.StackOffset;
        TimePreempt = diff.PreemptMs;
        TimeFadeIn = diff.FadeInMs;

        SmallCircleBonus = Math.Max(1.0, 1.0 + (30.0 - Radius) / 40.0);
        HitWindowGreat = 2.0 * (79.5 - 6.0 * diff.OD) / clockRate;

        _lastLastObj = index > 1 ? objects[index - 2] : (index == 1 ? firstObjectHelper : null);
        _lastObj = index > 0 ? objects[index - 1] : firstObjectHelper;

        ComputeSliderCursorPosition();
        SetDistances(clockRate);
    }

    public OsuDifficultyHitObject? Previous(int backwardsIndex)
    {
        int idx = Index - (backwardsIndex + 1);
        return idx >= 0 && idx < _objects.Count ? _objects[idx] : null;
    }

    public OsuDifficultyHitObject? Next(int forwardsIndex)
    {
        int idx = Index + (forwardsIndex + 1);
        return idx >= 0 && idx < _objects.Count ? _objects[idx] : null;
    }

    public double OpacityAt(double time, bool hidden)
    {
        if (time > BaseObject.Time) return 0.0;
        double fadeInStart = BaseObject.Time - TimePreempt;
        if (hidden)
        {
            double fadeInDur = TimePreempt * 0.4;
            double fadeOutStart = fadeInStart + fadeInDur;
            double fadeOutDur = TimePreempt * 0.3;
            return Math.Min(
                Math.Clamp((time - fadeInStart) / Math.Max(1.0, fadeInDur), 0.0, 1.0),
                1.0 - Math.Clamp((time - fadeOutStart) / Math.Max(1.0, fadeOutDur), 0.0, 1.0));
        }
        return Math.Clamp((time - fadeInStart) / Math.Max(1.0, TimeFadeIn), 0.0, 1.0);
    }

    public double GetDoubletapness(OsuDifficultyHitObject? next)
    {
        if (next == null) return 0.0;
        double currDelta = Math.Max(1.0, DeltaTime);
        double nextDelta = Math.Max(1.0, next.DeltaTime);
        double deltaDiff = Math.Abs(nextDelta - currDelta);
        double speedRatio = currDelta / Math.Max(currDelta, deltaDiff);
        double windowRatio = Math.Pow(Math.Min(1.0, currDelta / HitWindowGreat), 2);
        return 1.0 - Math.Pow(speedRatio, 1.0 - windowRatio);
    }

    private void SetDistances(double clockRate)
    {
        if (BaseObject is Slider currentSlider)
        {
            int repeatCount = Math.Max(0, currentSlider.Repeats - 1);
            TravelDistance = LazyTravelDistance * Math.Pow(1.0 + repeatCount / 2.5, 1.0 / 2.5);
            TravelTime = Math.Max(LazyTravelTime / clockRate, MIN_DELTA_TIME);
        }

        if (BaseObject is Spinner || LastObject is Spinner)
            return;

        float scalingFactor = NORMALISED_RADIUS / Radius;
        Vector2 lastCursorPos = _lastObj != null ? GetEndCursorPosition(_lastObj) : LastStackedStartPos;

        LazyJumpDistance = (StackedStartPos * scalingFactor - lastCursorPos * scalingFactor).Length();
        MinimumJumpTime = AdjustedDeltaTime;
        MinimumJumpDistance = LazyJumpDistance;

        if (LastObject is Slider lastSlider && _lastObj != null)
        {
            double lastTravelTime = Math.Max(_lastObj.LazyTravelTime / clockRate, MIN_DELTA_TIME);
            MinimumJumpTime = Math.Max(AdjustedDeltaTime - lastTravelTime, MIN_DELTA_TIME);

            Vector2 tailPos = lastSlider.Path.PositionAt((lastSlider.Repeats & 1) == 1 ? 1.0 : 0.0)
                              + new Vector2(lastSlider.StackHeight * StackOffset);
            float tailJumpDistance = (tailPos - StackedStartPos).Length() * scalingFactor;
            MinimumJumpDistance = Math.Max(0, Math.Min(
                LazyJumpDistance - (maximum_slider_radius - assumed_slider_radius),
                tailJumpDistance - maximum_slider_radius));
        }

        if (_lastLastObj != null && _lastLastObj.BaseObject is not Spinner)
        {
            Vector2 lastLastCursorPos = GetEndCursorPosition(_lastLastObj);
            Vector2 v1 = lastLastCursorPos - LastStackedStartPos;
            Vector2 v2 = StackedStartPos - lastCursorPos;
            float dot = Vector2.Dot(v1, v2);
            float det = v1.X * v2.Y - v1.Y * v2.X;
            Angle = Math.Abs(Math.Atan2(det, dot));
        }
    }

    private void ComputeSliderCursorPosition()
    {
        if (BaseObject is not Slider slider) return;
        if (LazyEndPosition != null) return;

        double duration = slider.TotalDuration;
        double trackingEndTime = Math.Max(
            slider.Time + duration - 36.0,
            slider.Time + duration / 2.0);

        Vector2 stackOff = new(slider.StackHeight * StackOffset);

        // Build nested objects list: (Time, Pos, IsRepeat)
        // Order: head (skip i=0), ticks, repeats, tail
        var nested = new List<(double Time, Vector2 Pos, bool IsRepeat)>();
        foreach (var t in slider.Ticks)
            nested.Add((t.Time, t.Position + stackOff, false));
        for (int r = 1; r < slider.Repeats; r++)
        {
            double rt = slider.Time + r * slider.SpanDuration;
            double p = (r & 1) == 1 ? 1.0 : 0.0;
            nested.Add((rt, slider.Path.PositionAt(p) + stackOff, true));
        }
        nested.Sort((a, b) => a.Time.CompareTo(b.Time));

        double tailP = (slider.Repeats & 1) == 1 ? 1.0 : 0.0;
        nested.Add((slider.EndTime, slider.Path.PositionAt(tailP) + stackOff, false));

        // Match lazer's lastRealTick reordering if lastRealTick.StartTime > trackingEndTime
        int lastTickIdx = -1;
        for (int i = nested.Count - 1; i >= 0; i--)
        {
            if (!nested[i].IsRepeat && i != nested.Count - 1)
            {
                lastTickIdx = i;
                break;
            }
        }
        if (lastTickIdx >= 0 && nested[lastTickIdx].Time > trackingEndTime)
        {
            trackingEndTime = nested[lastTickIdx].Time;
            var item = nested[lastTickIdx];
            nested.RemoveAt(lastTickIdx);
            nested.Add(item);
        }

        LazyTravelTime = trackingEndTime - slider.Time;
        double endTimeMin = slider.SpanDuration > 1e-6 ? LazyTravelTime / slider.SpanDuration : 1.0;
        if (endTimeMin % 2 >= 1)
            endTimeMin = 1 - endTimeMin % 1;
        else
            endTimeMin %= 1;

        LazyEndPosition = slider.Path.PositionAt(endTimeMin) + stackOff;

        Vector2 currCursorPos = StackedStartPos;
        double scalingFactor = NORMALISED_RADIUS / Radius;

        for (int i = 0; i < nested.Count; i++)
        {
            var obj = nested[i];
            Vector2 currMovement = obj.Pos - currCursorPos;
            double currMovementLen = scalingFactor * currMovement.Length();
            double requiredMovement = assumed_slider_radius;

            if (i == nested.Count - 1)
            {
                Vector2 lazyMovement = LazyEndPosition.Value - currCursorPos;
                if (lazyMovement.Length() < currMovement.Length())
                    currMovement = lazyMovement;
                currMovementLen = scalingFactor * currMovement.Length();
            }
            else if (obj.IsRepeat)
            {
                requiredMovement = NORMALISED_RADIUS;
            }

            if (currMovementLen > requiredMovement)
            {
                currCursorPos += currMovement * (float)((currMovementLen - requiredMovement) / currMovementLen);
                currMovementLen *= (currMovementLen - requiredMovement) / currMovementLen;
                LazyTravelDistance += currMovementLen;
            }

            if (i == nested.Count - 1)
                LazyEndPosition = currCursorPos;
        }
    }

    private static Vector2 GetEndCursorPosition(OsuDifficultyHitObject obj) =>
        obj.LazyEndPosition ?? obj.StackedStartPos;
}
