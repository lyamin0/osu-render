using System.Numerics;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Replays;

namespace OsuRender.Core.Simulation;

public sealed class HitSimulator
{
    private sealed class ActiveSliderState
    {
        public required Slider Slider { get; init; }
        public bool HeadJudged { get; set; }
        public bool HeadHit { get; set; }
        public bool IsTracking { get; set; }
        public double? TrackingStartTime { get; set; }
        public int NextTickIndex { get; set; }
        public int NextRepeatIndex { get; set; } = 1; // 1..Repeats-1
        public bool EndEvaluated { get; set; }
        public int HitParts { get; set; }
        public int TotalParts { get; set; }
        public List<(double Start, double End)> TrackingIntervals { get; } = new();
    }

    private sealed class ActiveSpinnerState
    {
        public required Spinner Spinner { get; init; }
        public double LastAngle { get; set; }
        public bool HasAngle { get; set; }
        public double TotalRotationRad { get; set; }
        public double RequiredSpins { get; set; }
        public int LastBonusCount { get; set; }
        public List<(double Time, double TotalAngle, double RequiredSpins)> Samples { get; } = new();
    }

    public static SimulationResult Simulate(Beatmap map, Replay replay, BeatmapDifficulty diff)
    {
        var result = new SimulationResult();
        var objects = map.HitObjects;
        if (objects.Count == 0 || replay.Frames.Count == 0)
            return result;

        var frames = replay.Frames;
        var judgedMain = new bool[objects.Count];
        var judgedHead = new bool[objects.Count];
        int nextPendingIndex = 0;

        var activeSliders = new List<ActiveSliderState>();
        var activeSpinners = new List<ActiveSpinnerState>();

        bool prevLeft = false;
        bool prevRight = false;
        bool prevAnyHeld = false;

        double prevTime = frames[0].Time;
        Vector2 prevPos = new(frames[0].X, frames[0].Y);

        for (int fIdx = 0; fIdx < frames.Count; fIdx++)
        {
            var frame = frames[fIdx];
            double t = frame.Time;
            Vector2 pos = new(frame.X, frame.Y);

            bool curLeft = (frame.Keys & (ReplayKeys.M1 | ReplayKeys.K1)) != 0;
            bool curRight = (frame.Keys & (ReplayKeys.M2 | ReplayKeys.K2)) != 0;
            bool anyHeld = curLeft || curRight;

            int newClicks = 0;
            if (curLeft && !prevLeft) newClicks++;
            if (curRight && !prevRight) newClicks++;

            prevLeft = curLeft;
            prevRight = curRight;

            // 1. Advance time up to t: miss expired objects & advance active sliders/spinners
            AdvancePendingExpirations(objects, judgedMain, judgedHead, ref nextPendingIndex, t, diff, activeSliders, result);
            UpdateActiveSliders(activeSliders, prevTime, t, prevPos, pos, prevAnyHeld, anyHeld, diff, result);
            UpdateActiveSpinners(activeSpinners, prevTime, t, pos, prevAnyHeld, diff, result);

            // Spawn sliders/spinners whose start time has arrived (even if head wasn't clicked)
            SpawnStartedObjects(objects, nextPendingIndex, t, diff, activeSliders, activeSpinners);

            // 2. Process clicks at time t
            for (int c = 0; c < newClicks; c++)
            {
                ProcessClick(
                    objects, judgedMain, judgedHead, ref nextPendingIndex,
                    t, pos, diff, activeSliders, result);
            }

            // Re-advance expirations in case click updated nextPendingIndex
            while (nextPendingIndex < objects.Count && judgedMain[nextPendingIndex])
                nextPendingIndex++;

            prevTime = t;
            prevPos = pos;
            prevAnyHeld = anyHeld;
        }

        // Flush remaining objects after last frame
        double finalTime = Math.Max(prevTime, objects[^1].EndTime + 1000.0);
        AdvancePendingExpirations(objects, judgedMain, judgedHead, ref nextPendingIndex, finalTime, diff, activeSliders, result);
        UpdateActiveSliders(activeSliders, prevTime, finalTime, prevPos, prevPos, prevAnyHeld, false, diff, result);
        UpdateActiveSpinners(activeSpinners, prevTime, finalTime, prevPos, prevAnyHeld, diff, result);

        // Finalize any leftover active sliders/spinners
        foreach (var sl in activeSliders)
            FinalizeSlider(sl, diff, result);
        activeSliders.Clear();

        foreach (var sp in activeSpinners)
            FinalizeSpinner(sp, result);
        activeSpinners.Clear();

        result.Events.Sort((a, b) => a.Time.CompareTo(b.Time));
        ScoreProcessor.ComputeScores(map, replay.Mods, diff, result);
        return result;
    }

    private static void SpawnStartedObjects(
        List<HitObject> objects,
        int startIndex,
        double t,
        BeatmapDifficulty diff,
        List<ActiveSliderState> activeSliders,
        List<ActiveSpinnerState> activeSpinners)
    {
        for (int i = startIndex; i < objects.Count; i++)
        {
            var obj = objects[i];
            if (obj.Time > t) break;

            if (obj is Slider s && !activeSliders.Exists(x => ReferenceEquals(x.Slider, s)))
            {
                activeSliders.Add(CreateSliderState(s));
            }
            else if (obj is Spinner sp && !activeSpinners.Exists(x => ReferenceEquals(x.Spinner, sp)))
            {
                activeSpinners.Add(CreateSpinnerState(sp, diff));
            }
        }
    }

    private static ActiveSliderState CreateSliderState(Slider s) => new()
    {
        Slider = s,
        TotalParts = 1 + s.Ticks.Count + s.Repeats
    };

    private static ActiveSpinnerState CreateSpinnerState(Spinner sp, BeatmapDifficulty diff)
    {
        double durationSec = Math.Max(0.0, (sp.EndTime - sp.Time) / 1000.0);
        double rotRatio = DifficultyMods.DifficultyRange(diff.OD, 3.0, 5.0, 7.5);
        double req = Math.Max(1.0, Math.Floor(durationSec * rotRatio * 0.5));
        return new ActiveSpinnerState
        {
            Spinner = sp,
            RequiredSpins = req
        };
    }

    private static void ProcessClick(
        List<HitObject> objects,
        bool[] judgedMain,
        bool[] judgedHead,
        ref int nextPendingIndex,
        double t,
        Vector2 pos,
        BeatmapDifficulty diff,
        List<ActiveSliderState> activeSliders,
        SimulationResult result)
    {
        while (nextPendingIndex < objects.Count && judgedMain[nextPendingIndex])
            nextPendingIndex++;

        if (nextPendingIndex >= objects.Count) return;

        // osu!stable: check earliest pending object within HitWindowMiss (400 ms)
        for (int i = nextPendingIndex; i < objects.Count; i++)
        {
            if (judgedMain[i]) continue;
            var obj = objects[i];
            if (obj is Spinner) continue;

            // Cannot hit an object more than 400 ms early
            if (obj.Time - t > diff.HitWindowMiss)
                break;

            var objPos = obj.StackedPosition(diff.StackOffset);
            float dist = Vector2.Distance(pos, objPos);

            if (dist > diff.CircleRadius)
                continue;

            // Notelock: in osu!stable, if an earlier object exists before i and hasn't had its main/head judged yet
            bool blockedByEarlier = false;
            for (int j = nextPendingIndex; j < i; j++)
            {
                if (!judgedMain[j] && !(objects[j] is Slider && judgedHead[j]))
                {
                    blockedByEarlier = true;
                    break;
                }
                // Even if earlier slider head was judged, if earlier object's Time > obj.Time? Never happens (sorted).
                // In stable, an unjudged hitcircle blocks later objects completely until it is hit or passes +HitWindow50.
                if (!judgedMain[j] && objects[j] is HitCircle)
                {
                    blockedByEarlier = true;
                    break;
                }
            }

            if (blockedByEarlier)
            {
                result.Shakes.Add(new ShakeEvent(t, obj));
                return;
            }

            double delta = t - obj.Time;
            double absDelta = Math.Abs(delta);

            if (obj is HitCircle)
            {
                HitResult res;
                if (absDelta < diff.HitWindow300)
                    res = HitResult.Great;
                else if (absDelta < diff.HitWindow100)
                    res = HitResult.Ok;
                else if (absDelta < diff.HitWindow50)
                    res = HitResult.Meh;
                else
                    res = HitResult.Miss; // Early miss inside [HitWindow50, 400ms]

                judgedMain[i] = true;
                judgedHead[i] = true;
                result.ObjectJudgements[obj] = (t, res);
                result.Events.Add(new JudgementEvent(t, obj, res, JudgementKind.HitObject, objPos, delta));
                return;
            }
            else if (obj is Slider slider)
            {
                if (judgedHead[i])
                    continue; // Head already handled; click doesn't re-judge slider head

                judgedHead[i] = true;
                var state = activeSliders.Find(x => ReferenceEquals(x.Slider, slider));
                if (state == null)
                {
                    state = CreateSliderState(slider);
                    activeSliders.Add(state);
                }
                state.HeadJudged = true;

                if (absDelta < diff.HitWindow50)
                {
                    state.HeadHit = true;
                    state.HitParts++;
                    state.IsTracking = true;
                    state.TrackingStartTime = Math.Max(t, slider.Time);
                    result.Events.Add(new JudgementEvent(t, slider, HitResult.Great, JudgementKind.SliderHead, objPos, delta));
                }
                else
                {
                    // Early miss on slider head
                    state.HeadHit = false;
                    result.Events.Add(new JudgementEvent(t, slider, HitResult.Miss, JudgementKind.SliderHead, objPos, delta));
                }
                return;
            }
        }
    }

    private static void AdvancePendingExpirations(
        List<HitObject> objects,
        bool[] judgedMain,
        bool[] judgedHead,
        ref int nextPendingIndex,
        double t,
        BeatmapDifficulty diff,
        List<ActiveSliderState> activeSliders,
        SimulationResult result)
    {
        for (int i = nextPendingIndex; i < objects.Count; i++)
        {
            if (judgedMain[i])
            {
                if (i == nextPendingIndex) nextPendingIndex++;
                continue;
            }

            var obj = objects[i];
            if (obj is HitCircle)
            {
                if (t > obj.Time + diff.HitWindow50)
                {
                    judgedMain[i] = true;
                    judgedHead[i] = true;
                    double missTime = obj.Time + diff.HitWindow50;
                    var objPos = obj.StackedPosition(diff.StackOffset);
                    result.ObjectJudgements[obj] = (missTime, HitResult.Miss);
                    result.Events.Add(new JudgementEvent(missTime, obj, HitResult.Miss, JudgementKind.HitObject, objPos, diff.HitWindow50));
                    if (i == nextPendingIndex) nextPendingIndex++;
                }
                else
                {
                    // Since objects are sorted by Time, no later HitCircle can be expired yet (unless slider/spinner)
                    if (obj.Time > t) break;
                }
            }
            else if (obj is Slider slider)
            {
                if (!judgedHead[i] && t > slider.Time + diff.HitWindow50)
                {
                    judgedHead[i] = true;
                    var state = activeSliders.Find(x => ReferenceEquals(x.Slider, slider));
                    if (state == null)
                    {
                        state = CreateSliderState(slider);
                        activeSliders.Add(state);
                    }
                    state.HeadJudged = true;
                    state.HeadHit = false;
                    double missTime = slider.Time + diff.HitWindow50;
                    result.Events.Add(new JudgementEvent(missTime, slider, HitResult.Miss, JudgementKind.SliderHead, slider.StackedPosition(diff.StackOffset), diff.HitWindow50));
                }

                if (t >= slider.EndTime)
                {
                    judgedMain[i] = true;
                    if (i == nextPendingIndex) nextPendingIndex++;
                }
            }
            else if (obj is Spinner spinner)
            {
                if (t >= spinner.EndTime)
                {
                    judgedMain[i] = true;
                    judgedHead[i] = true;
                    if (i == nextPendingIndex) nextPendingIndex++;
                }
            }
        }
    }

    private static void UpdateActiveSliders(
        List<ActiveSliderState> activeSliders,
        double prevTime,
        double curTime,
        Vector2 prevPos,
        Vector2 curPos,
        bool prevAnyHeld,
        bool curAnyHeld,
        BeatmapDifficulty diff,
        SimulationResult result)
    {
        for (int i = activeSliders.Count - 1; i >= 0; i--)
        {
            var state = activeSliders[i];
            var slider = state.Slider;

            if (curTime < slider.Time)
                continue;

            double evalEnd = Math.Min(curTime, slider.EndTime);
            double evalStart = Math.Max(prevTime, slider.Time);

            // Evaluate ticks in (evalStart, evalEnd]
            while (state.NextTickIndex < slider.Ticks.Count)
            {
                var tick = slider.Ticks[state.NextTickIndex];
                if (tick.Time > evalEnd) break;

                bool heldAtTick = Math.Abs(tick.Time - curTime) < 1e-6 ? curAnyHeld : prevAnyHeld;
                Vector2 cursorAtTick = InterpolatePos(prevTime, curTime, prevPos, curPos, tick.Time);
                bool hit = CheckTrackingAt(state, slider, tick.Time, cursorAtTick, heldAtTick, diff);
                if (hit)
                {
                    state.HitParts++;
                    result.Events.Add(new JudgementEvent(tick.Time, slider, HitResult.SliderTick, JudgementKind.SliderTick, tick.Position + new Vector2(slider.StackHeight * diff.StackOffset)));
                }
                else
                {
                    result.Events.Add(new JudgementEvent(tick.Time, slider, HitResult.Miss, JudgementKind.SliderTick, tick.Position + new Vector2(slider.StackHeight * diff.StackOffset)));
                }
                state.NextTickIndex++;
            }

            // Evaluate repeats (1 .. Repeats - 1)
            while (state.NextRepeatIndex < slider.Repeats)
            {
                double repTime = slider.Time + state.NextRepeatIndex * slider.SpanDuration;
                if (repTime > evalEnd) break;

                bool heldAtRep = Math.Abs(repTime - curTime) < 1e-6 ? curAnyHeld : prevAnyHeld;
                Vector2 cursorAtRep = InterpolatePos(prevTime, curTime, prevPos, curPos, repTime);
                bool hit = CheckTrackingAt(state, slider, repTime, cursorAtRep, heldAtRep, diff);
                var ballPos = slider.PositionAtTime(repTime, diff.StackOffset);
                if (hit)
                {
                    state.HitParts++;
                    result.Events.Add(new JudgementEvent(repTime, slider, HitResult.SliderRepeat, JudgementKind.SliderRepeat, ballPos));
                }
                else
                {
                    result.Events.Add(new JudgementEvent(repTime, slider, HitResult.Miss, JudgementKind.SliderRepeat, ballPos));
                }
                state.NextRepeatIndex++;
            }

            // Evaluate legacy last tick
            double lastTickTime = slider.LegacyLastTickTime;
            if (!state.EndEvaluated && lastTickTime <= evalEnd)
            {
                state.EndEvaluated = true;
                bool heldAtEnd = Math.Abs(lastTickTime - curTime) < 1e-6 ? curAnyHeld : prevAnyHeld;
                Vector2 cursorAtEnd = InterpolatePos(prevTime, curTime, prevPos, curPos, lastTickTime);
                bool hit = CheckTrackingAt(state, slider, lastTickTime, cursorAtEnd, heldAtEnd, diff);
                var ballPos = slider.PositionAtTime(lastTickTime, diff.StackOffset);
                if (hit)
                {
                    state.HitParts++;
                    result.Events.Add(new JudgementEvent(lastTickTime, slider, HitResult.SliderEnd, JudgementKind.SliderEnd, ballPos));
                }
                else
                {
                    result.Events.Add(new JudgementEvent(lastTickTime, slider, HitResult.Miss, JudgementKind.SliderEnd, ballPos));
                }
            }

            // Update tracking state at curTime (or slider.EndTime)
            double trackEvalTime = Math.Min(curTime, slider.EndTime);
            if (trackEvalTime >= evalStart)
            {
                bool heldAtTrack = trackEvalTime < curTime ? prevAnyHeld : curAnyHeld;
                Vector2 trackCursor = InterpolatePos(prevTime, curTime, prevPos, curPos, trackEvalTime);
                bool nowTracking = CheckTrackingAt(state, slider, trackEvalTime, trackCursor, heldAtTrack, diff);
                if (nowTracking && !state.IsTracking)
                {
                    state.IsTracking = true;
                    state.TrackingStartTime = trackEvalTime;
                }
                else if (!nowTracking && state.IsTracking)
                {
                    state.IsTracking = false;
                    if (state.TrackingStartTime.HasValue)
                        state.TrackingIntervals.Add((state.TrackingStartTime.Value, trackEvalTime));
                    state.TrackingStartTime = null;
                }
            }

            if (curTime >= slider.EndTime)
            {
                if (state.IsTracking && state.TrackingStartTime.HasValue)
                {
                    state.TrackingIntervals.Add((state.TrackingStartTime.Value, slider.EndTime));
                    state.TrackingStartTime = null;
                    state.IsTracking = false;
                }
                FinalizeSlider(state, diff, result);
                activeSliders.RemoveAt(i);
            }
        }
    }

    private static bool CheckTrackingAt(
        ActiveSliderState state,
        Slider slider,
        double time,
        Vector2 cursorPos,
        bool anyHeld,
        BeatmapDifficulty diff)
    {
        if (!anyHeld) return false;
        var ballPos = slider.PositionAtTime(time, diff.StackOffset);
        float radius = state.IsTracking ? diff.CircleRadius * 2.4f : diff.CircleRadius;
        return Vector2.Distance(cursorPos, ballPos) <= radius;
    }

    private static void FinalizeSlider(ActiveSliderState state, BeatmapDifficulty diff, SimulationResult result)
    {
        var slider = state.Slider;
        double fraction = state.TotalParts > 0 ? (double)state.HitParts / state.TotalParts : 1.0;

        HitResult finalRes;
        if (state.HitParts >= state.TotalParts)
            finalRes = HitResult.Great;
        else if (fraction >= 0.5)
            finalRes = HitResult.Ok;
        else if (state.HitParts > 0)
            finalRes = HitResult.Meh;
        else
            finalRes = HitResult.Miss;

        var endPos = slider.PositionAtTime(slider.EndTime, diff.StackOffset);
        result.ObjectJudgements[slider] = (slider.EndTime, finalRes);
        result.Events.Add(new JudgementEvent(slider.EndTime, slider, finalRes, JudgementKind.HitObject, endPos));
        result.SliderTrackingWindows[slider] = state.TrackingIntervals;
    }

    private static void UpdateActiveSpinners(
        List<ActiveSpinnerState> activeSpinners,
        double prevTime,
        double curTime,
        Vector2 curPos,
        bool anyHeld,
        BeatmapDifficulty diff,
        SimulationResult result)
    {
        var center = new Vector2(256, 192);
        for (int i = activeSpinners.Count - 1; i >= 0; i--)
        {
            var state = activeSpinners[i];
            var spinner = state.Spinner;

            if (curTime < spinner.Time) continue;

            double dt = Math.Max(0.0, Math.Min(curTime, spinner.EndTime) - Math.Max(prevTime, spinner.Time));
            double angle = Math.Atan2(curPos.Y - center.Y, curPos.X - center.X);

            if (state.HasAngle && anyHeld && dt > 0)
            {
                double delta = angle - state.LastAngle;
                while (delta > Math.PI) delta -= 2 * Math.PI;
                while (delta < -Math.PI) delta += 2 * Math.PI;

                // osu!stable max angular velocity cap (~0.05 rad/ms)
                double maxDelta = 0.05 * dt;
                delta = Math.Clamp(delta, -maxDelta, maxDelta);
                state.TotalRotationRad += Math.Abs(delta);

                int totalHalfSpins = (int)(state.TotalRotationRad / Math.PI);
                int reqHalfSpins = (int)(state.RequiredSpins * 2);
                if (totalHalfSpins > reqHalfSpins)
                {
                    int bonusCount = (totalHalfSpins - reqHalfSpins) / 2;
                    while (state.LastBonusCount < bonusCount)
                    {
                        state.LastBonusCount++;
                        result.Events.Add(new JudgementEvent(curTime, spinner, HitResult.SpinnerBonus, JudgementKind.SpinnerBonus, center));
                    }
                }
            }

            state.LastAngle = angle;
            state.HasAngle = true;
            state.Samples.Add((Math.Min(curTime, spinner.EndTime), state.TotalRotationRad, state.RequiredSpins));

            if (curTime >= spinner.EndTime)
            {
                FinalizeSpinner(state, result);
                activeSpinners.RemoveAt(i);
            }
        }
    }

    private static void FinalizeSpinner(ActiveSpinnerState state, SimulationResult result)
    {
        var spinner = state.Spinner;
        double spins = state.TotalRotationRad / (2 * Math.PI);
        double req = state.RequiredSpins;

        HitResult res;
        if (spins >= req)
            res = HitResult.Great;
        else if (spins >= req * 0.75)
            res = HitResult.Ok;
        else if (spins >= req * 0.5)
            res = HitResult.Meh;
        else
            res = HitResult.Miss;

        var center = new Vector2(256, 192);
        result.ObjectJudgements[spinner] = (spinner.EndTime, res);
        result.Events.Add(new JudgementEvent(spinner.EndTime, spinner, res, JudgementKind.HitObject, center));
        result.SpinnerStates[spinner] = state.Samples;
    }

    private static Vector2 InterpolatePos(double t0, double t1, Vector2 p0, Vector2 p1, double t)
    {
        double dt = t1 - t0;
        if (dt <= 1e-6) return p1;
        float alpha = (float)Math.Clamp((t - t0) / dt, 0.0, 1.0);
        return Vector2.Lerp(p0, p1, alpha);
    }
}
