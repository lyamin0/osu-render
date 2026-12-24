using System.Numerics;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Replays;

namespace OsuRender.Core.Simulation;

public sealed class HitSimulator
{
    private sealed class ActiveSliderState
    {
        public required int ObjectIndex { get; init; }
        public required Slider Slider { get; init; }
        public bool HeadJudged { get; set; }
        public bool HeadHit { get; set; }
        public bool IsTracking { get; set; }
        public double? TrackingStartTime { get; set; }
        public int NextTickIndex { get; set; }
        public int NextRepeatIndex { get; set; } = 1; // 1..Repeats-1
        public bool EndWindowEntered { get; set; }
        public bool EndHit { get; set; }
        public bool EndEmitted { get; set; }
        public int HitParts { get; set; }
        public int TotalParts { get; set; }
        public List<(double Start, double End)> TrackingIntervals { get; } = new();
    }

    private sealed class ActiveSpinnerState
    {
        public required int ObjectIndex { get; init; }
        public required Spinner Spinner { get; init; }
        public double LastAngle { get; set; }
        public bool HasAngle { get; set; }
        public double TotalRotationRad { get; set; }
        public double RequiredSpins { get; set; }
        public int LastFullSpins { get; set; }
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
        bool spunOut = replay.Mods.HasFlag(Mods.SpunOut);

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

            // 1. Spawn sliders/spinners whose start time has arrived, then expire pending heads/circles
            SpawnStartedObjects(objects, nextPendingIndex, t, judgedMain, diff, activeSliders, activeSpinners);
            AdvancePendingExpirations(objects, judgedMain, judgedHead, ref nextPendingIndex, t, diff, activeSliders, result);

            // 2. Process clicks at time t
            for (int c = 0; c < newClicks; c++)
            {
                ProcessClick(
                    objects, judgedMain, judgedHead, ref nextPendingIndex,
                    t, pos, diff, activeSliders, result);
            }

            // 3. Advance active sliders and spinners up to time t (marks judgedMain on finalize)
            UpdateActiveSliders(activeSliders, judgedMain, prevTime, t, prevPos, pos, prevAnyHeld, anyHeld, diff, result);
            UpdateActiveSpinners(activeSpinners, judgedMain, prevTime, t, pos, anyHeld, spunOut, result);

            while (nextPendingIndex < objects.Count && judgedMain[nextPendingIndex])
                nextPendingIndex++;

            prevTime = t;
            prevPos = pos;
            prevAnyHeld = anyHeld;
        }

        // A failed replay has no input for the rest of the map. Do not invent judgements.
        int recorded = replay.Count300 + replay.Count100 + replay.Count50 + replay.CountMiss;
        result.EndedEarly = recorded < objects.Count && (prevTime < objects[^1].EndTime - 1500 ||
            (recorded > 0 && prevTime < objects[^1].EndTime));
        if (!result.EndedEarly)
        {
            // Flush remaining objects after last frame
            double finalTime = Math.Max(prevTime, objects[^1].EndTime + 1000.0);
            SpawnStartedObjects(objects, nextPendingIndex, finalTime, judgedMain, diff, activeSliders, activeSpinners);
            AdvancePendingExpirations(objects, judgedMain, judgedHead, ref nextPendingIndex, finalTime, diff, activeSliders, result);
            UpdateActiveSliders(activeSliders, judgedMain, prevTime, finalTime, prevPos, prevPos, prevAnyHeld, false, diff, result);
            UpdateActiveSpinners(activeSpinners, judgedMain, prevTime, finalTime, prevPos, false, spunOut, result);

            // Finalize any remaining sliders/spinners cleanly
            foreach (var sl in activeSliders)
            {
                EmitEndIfNeeded(sl, diff, result);
                FinalizeSlider(sl, judgedMain, diff, result);
            }
            activeSliders.Clear();

            foreach (var sp in activeSpinners)
                FinalizeSpinner(sp, judgedMain, result);
            activeSpinners.Clear();
        }

        // Stable sort by (Time, KindPriority, SeqIndex)
        var sortedEvents = result.Events
            .Select((ev, seq) => (ev, seq))
            .OrderBy(x => x.ev.Time)
            .ThenBy(x => GetKindPriority(x.ev.Kind))
            .ThenBy(x => x.seq)
            .Select(x => x.ev)
            .ToList();
        result.Events.Clear();
        result.Events.AddRange(sortedEvents);

        ScoreProcessor.ComputeScores(map, replay.Mods, diff, result);
        return result;
    }

    private static int GetKindPriority(JudgementKind kind) => kind switch
    {
        JudgementKind.SliderHead => 0,
        JudgementKind.SliderTick => 1,
        JudgementKind.SliderRepeat => 2,
        JudgementKind.SliderEnd => 3,
        JudgementKind.SpinnerTick => 4,
        JudgementKind.SpinnerBonus => 5,
        _ => 6 // HitObject
    };

    private static void SpawnStartedObjects(
        List<HitObject> objects,
        int startIndex,
        double t,
        bool[] judgedMain,
        BeatmapDifficulty diff,
        List<ActiveSliderState> activeSliders,
        List<ActiveSpinnerState> activeSpinners)
    {
        for (int i = startIndex; i < objects.Count; i++)
        {
            if (judgedMain[i]) continue;
            var obj = objects[i];
            if (obj.Time > t) break;

            if (obj is Slider s && !activeSliders.Exists(x => ReferenceEquals(x.Slider, s)))
            {
                activeSliders.Add(CreateSliderState(i, s));
            }
            else if (obj is Spinner sp && !activeSpinners.Exists(x => ReferenceEquals(x.Spinner, sp)))
            {
                activeSpinners.Add(CreateSpinnerState(i, sp, diff));
            }
        }
    }

    private static ActiveSliderState CreateSliderState(int index, Slider s) => new()
    {
        ObjectIndex = index,
        Slider = s,
        TotalParts = 1 + s.Ticks.Count + s.Repeats
    };

    private static ActiveSpinnerState CreateSpinnerState(int index, Spinner sp, BeatmapDifficulty diff)
    {
        double durationSec = Math.Max(0.0, (sp.EndTime - sp.Time) / 1000.0);
        double rotRatio = DifficultyMods.DifficultyRange(diff.OD, 3.0, 5.0, 7.5);
        int reqHalfSpins = (int)(durationSec * rotRatio);
        double reqSpins = reqHalfSpins * 0.5;
        return new ActiveSpinnerState
        {
            ObjectIndex = index,
            Spinner = sp,
            RequiredSpins = reqSpins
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

        // Shake on early click in [-PreemptMs, -400ms) over the first pending object
        var firstObj = objects[nextPendingIndex];
        if (firstObj is not Spinner && !judgedHead[nextPendingIndex])
        {
            double early = firstObj.Time - t;
            if (early > diff.HitWindowMiss && early <= diff.PreemptMs)
            {
                if (Vector2.Distance(pos, firstObj.StackedPosition(diff.StackOffset)) <= diff.CircleRadius)
                {
                    result.Shakes.Add(new ShakeEvent(t, firstObj));
                    return;
                }
            }
        }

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

            // Notelock: exclude Spinner, skip Sliders whose head was already judged
            bool blockedByEarlier = false;
            for (int j = nextPendingIndex; j < i; j++)
            {
                var earlier = objects[j];
                if (earlier is Spinner) continue;
                if (earlier is Slider && judgedHead[j]) continue;
                if (!judgedMain[j])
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
                    state = CreateSliderState(i, slider);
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
                if (t >= obj.Time + diff.HitWindow50)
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
                    if (obj.Time > t) break;
                }
            }
            else if (obj is Slider slider)
            {
                if (!judgedHead[i] && t >= slider.Time + diff.HitWindow50)
                {
                    judgedHead[i] = true;
                    var state = activeSliders.Find(x => ReferenceEquals(x.Slider, slider));
                    if (state == null)
                    {
                        state = CreateSliderState(i, slider);
                        activeSliders.Add(state);
                    }
                    state.HeadJudged = true;
                    state.HeadHit = false;
                    double missTime = slider.Time + diff.HitWindow50;
                    result.Events.Add(new JudgementEvent(missTime, slider, HitResult.Miss, JudgementKind.SliderHead, slider.StackedPosition(diff.StackOffset), diff.HitWindow50));
                }
                // judgedMain is marked only inside FinalizeSlider so buzz-sliders are never skipped!
            }
            // Spinners are marked judgedMain only inside FinalizeSpinner
        }
    }

    private static void UpdateActiveSliders(
        List<ActiveSliderState> activeSliders,
        bool[] judgedMain,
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

            // Even before slider.Time, reset IsTracking immediately if button was released after early head hit
            if (curTime < slider.Time)
            {
                if (state.IsTracking && !curAnyHeld)
                {
                    state.IsTracking = false;
                    state.TrackingStartTime = null;
                }
                continue;
            }

            double evalEnd = Math.Min(curTime, slider.EndTime);
            double evalStart = Math.Max(prevTime, slider.Time);
            double lastTickTime = slider.LegacyLastTickTime;

            // Evaluate ticks in [slider.Time, evalEnd]
            while (state.NextTickIndex < slider.Ticks.Count)
            {
                var tick = slider.Ticks[state.NextTickIndex];
                if (tick.Time > evalEnd) break;

                bool heldAtTick = Math.Abs(tick.Time - curTime) < 1e-6 ? curAnyHeld : prevAnyHeld;
                Vector2 cursorAtTick = InterpolatePos(prevTime, curTime, prevPos, curPos, tick.Time);
                bool tracking = UpdateTrackingAt(state, slider, tick.Time, cursorAtTick, heldAtTick, diff);
                if (tick.Time >= lastTickTime && tracking)
                    state.EndHit = true;

                if (tracking)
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
                bool tracking = UpdateTrackingAt(state, slider, repTime, cursorAtRep, heldAtRep, diff);
                if (repTime >= lastTickTime && tracking)
                    state.EndHit = true;

                var ballPos = slider.PositionAtTime(repTime, diff.StackOffset);
                if (tracking)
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

            // Enter [LegacyLastTickTime, EndTime] window: tracking active at ANY point here counts as SliderEnd hit
            if (!state.EndWindowEntered && lastTickTime <= evalEnd)
            {
                state.EndWindowEntered = true;
                bool heldAtLastTick = Math.Abs(lastTickTime - curTime) < 1e-6 ? curAnyHeld : prevAnyHeld;
                Vector2 cursorAtLastTick = InterpolatePos(prevTime, curTime, prevPos, curPos, lastTickTime);
                if (UpdateTrackingAt(state, slider, lastTickTime, cursorAtLastTick, heldAtLastTick, diff))
                    state.EndHit = true;
            }

            // Update tracking state at curTime (or slider.EndTime)
            double trackEvalTime = Math.Min(curTime, slider.EndTime);
            if (trackEvalTime >= evalStart)
            {
                bool heldAtTrack = trackEvalTime < curTime ? prevAnyHeld : curAnyHeld;
                Vector2 trackCursor = InterpolatePos(prevTime, curTime, prevPos, curPos, trackEvalTime);
                bool tracking = UpdateTrackingAt(state, slider, trackEvalTime, trackCursor, heldAtTrack, diff);
                if (state.EndWindowEntered && tracking)
                    state.EndHit = true;
            }

            if (curTime >= slider.EndTime)
            {
                if (state.IsTracking && state.TrackingStartTime.HasValue)
                {
                    state.TrackingIntervals.Add((state.TrackingStartTime.Value, slider.EndTime));
                    state.TrackingStartTime = null;
                    state.IsTracking = false;
                }
                EmitEndIfNeeded(state, diff, result);
                FinalizeSlider(state, judgedMain, diff, result);
                activeSliders.RemoveAt(i);
            }
        }
    }

    private static bool UpdateTrackingAt(
        ActiveSliderState state,
        Slider slider,
        double time,
        Vector2 cursorPos,
        bool anyHeld,
        BeatmapDifficulty diff)
    {
        bool nowTracking = CheckTrackingAt(state, slider, time, cursorPos, anyHeld, diff);
        if (nowTracking && !state.IsTracking)
        {
            state.IsTracking = true;
            state.TrackingStartTime = time;
        }
        else if (!nowTracking && state.IsTracking)
        {
            state.IsTracking = false;
            if (state.TrackingStartTime.HasValue && time > state.TrackingStartTime.Value)
                state.TrackingIntervals.Add((state.TrackingStartTime.Value, time));
            state.TrackingStartTime = null;
        }
        return nowTracking;
    }

    private static void EmitEndIfNeeded(ActiveSliderState state, BeatmapDifficulty diff, SimulationResult result)
    {
        if (state.EndEmitted) return;
        state.EndEmitted = true;

        var slider = state.Slider;
        double lastTickTime = slider.LegacyLastTickTime;
        var ballPos = slider.PositionAtTime(lastTickTime, diff.StackOffset);
        if (state.EndHit)
        {
            state.HitParts++;
            result.Events.Add(new JudgementEvent(lastTickTime, slider, HitResult.SliderEnd, JudgementKind.SliderEnd, ballPos));
        }
        else
        {
            result.Events.Add(new JudgementEvent(lastTickTime, slider, HitResult.Miss, JudgementKind.SliderEnd, ballPos));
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

    private static void FinalizeSlider(ActiveSliderState state, bool[] judgedMain, BeatmapDifficulty diff, SimulationResult result)
    {
        if (state.ObjectIndex >= 0 && state.ObjectIndex < judgedMain.Length)
            judgedMain[state.ObjectIndex] = true;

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
        bool[] judgedMain,
        double prevTime,
        double curTime,
        Vector2 curPos,
        bool anyHeld,
        bool spunOut,
        SimulationResult result)
    {
        var center = new Vector2(256, 192);
        for (int i = activeSpinners.Count - 1; i >= 0; i--)
        {
            var state = activeSpinners[i];
            var spinner = state.Spinner;

            if (curTime < spinner.Time) continue;

            double dt = Math.Max(0.0, Math.Min(curTime, spinner.EndTime) - Math.Max(prevTime, spinner.Time));
            double angle = spunOut
                ? state.LastAngle + dt * (477.0 / 60.0 * 2.0 * Math.PI)
                : Math.Atan2(curPos.Y - center.Y, curPos.X - center.X);

            if ((state.HasAngle || spunOut) && (anyHeld || spunOut) && dt > 0)
            {
                double delta;
                if (spunOut)
                {
                    delta = dt * (477.0 / 60.0 * 2.0 * Math.PI);
                }
                else
                {
                    delta = angle - state.LastAngle;
                    while (delta > Math.PI) delta -= 2 * Math.PI;
                    while (delta < -Math.PI) delta += 2 * Math.PI;

                    // osu!stable max angular velocity cap (~0.05 rad/ms)
                    double maxDelta = 0.05 * dt;
                    delta = Math.Clamp(delta, -maxDelta, maxDelta);
                }
                state.TotalRotationRad += Math.Abs(delta);

                int totalHalfSpins = (int)(state.TotalRotationRad / Math.PI);
                int reqHalfSpins = (int)(state.RequiredSpins * 2.0);

                // Emit +100 SpinnerTick for each completed full spin before bonus threshold
                int fullSpinsBeforeBonus = Math.Min(totalHalfSpins, reqHalfSpins + 2) / 2;
                while (state.LastFullSpins < fullSpinsBeforeBonus)
                {
                    state.LastFullSpins++;
                    result.Events.Add(new JudgementEvent(curTime, spinner, HitResult.None, JudgementKind.SpinnerTick, center));
                }

                // Emit +1100 SpinnerBonus starting at reqHalfSpins + 3, every +2 half-spins
                if (totalHalfSpins >= reqHalfSpins + 3)
                {
                    int bonusCount = (totalHalfSpins - (reqHalfSpins + 3)) / 2 + 1;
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
                FinalizeSpinner(state, judgedMain, result);
                activeSpinners.RemoveAt(i);
            }
        }
    }

    private static void FinalizeSpinner(ActiveSpinnerState state, bool[] judgedMain, SimulationResult result)
    {
        if (state.ObjectIndex >= 0 && state.ObjectIndex < judgedMain.Length)
            judgedMain[state.ObjectIndex] = true;

        var spinner = state.Spinner;
        double spins = state.TotalRotationRad / (2 * Math.PI);
        double req = state.RequiredSpins;

        HitResult res;
        if (req <= 0.0)
        {
            res = HitResult.Great;
        }
        else
        {
            double ratio = spins / req;
            if (ratio >= 1.0)
                res = HitResult.Great;
            else if (ratio > 0.90)
                res = HitResult.Ok;
            else if (ratio > 0.75)
                res = HitResult.Meh;
            else
                res = HitResult.Miss;
        }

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
