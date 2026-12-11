using OsuRender.Core.Beatmaps;

namespace OsuRender.Core.Simulation;

public static class ScoreProcessor
{
    public static void ComputeScores(Beatmap map, Mods mods, BeatmapDifficulty diff, SimulationResult sim)
    {
        // Difficulty multiplier in osu!stable ScoreV1:
        // round((HP + OD + CS + clamp(objects / drainTime * 8, 0, 16)) / 38 * 5)
        double drainSeconds = 1.0;
        if (map.HitObjects.Count >= 2)
        {
            double breakTime = map.BreakPeriods.Sum(b => Math.Max(0.0, b.EndTime - b.StartTime));
            drainSeconds = Math.Max(1.0, (map.HitObjects[^1].EndTime - map.HitObjects[0].Time - breakTime) / 1000.0);
        }
        double objectDensity = Math.Clamp(map.HitObjects.Count / drainSeconds * 8.0, 0.0, 16.0);
        int diffMultiplier = (int)Math.Round((map.HPDrainRate + map.OverallDifficulty + map.CircleSize + objectDensity) / 38.0 * 5.0);
        double modMultiplier = mods.ScoreMultiplier();

        int score = 0;
        int combo = 0;
        int maxCombo = 0;
        int c300 = 0, c100 = 0, c50 = 0, cMiss = 0, cGeki = 0, cKatu = 0;

        // Track combo-end flawless/good for geki/katu
        bool currentComboAll300 = true;
        bool currentComboHasMiss = false;

        // HP model
        double hp = 1.0;
        double hpDrainPerSec = DifficultyMods.DifficultyRange(diff.HP, 0.02, 0.05, 0.08);
        double lastTime = map.HitObjects.Count > 0 ? map.HitObjects[0].Time : 0.0;

        for (int i = 0; i < sim.Events.Count; i++)
        {
            var ev = sim.Events[i];

            // Passive HP drain between events (not during breaks)
            if (ev.Time > lastTime && !IsInBreak(map, ev.Time))
            {
                double dtSec = (ev.Time - lastTime) / 1000.0;
                hp = Math.Max(0.0, hp - hpDrainPerSec * dtSec);
            }
            lastTime = ev.Time;

            bool isNewComboTrigger = false;
            if (ev.Kind == JudgementKind.HitObject)
            {
                // Check if next object in map starts a new combo
                int idx = map.HitObjects.IndexOf(ev.HitObject);
                isNewComboTrigger = idx == map.HitObjects.Count - 1 ||
                                    (idx >= 0 && idx + 1 < map.HitObjects.Count && map.HitObjects[idx + 1].NewCombo);
            }

            switch (ev.Kind)
            {
                case JudgementKind.HitObject:
                    if (ev.HitObject is Slider)
                    {
                        // Slider final hit value is awarded, combo already incremented by head/ticks/repeats/end
                        int baseVal = ev.Result switch
                        {
                            HitResult.Great => 300,
                            HitResult.Ok => 100,
                            HitResult.Meh => 50,
                            _ => 0
                        };
                        if (baseVal > 0)
                        {
                            int comboFactor = Math.Max(0, combo - 1);
                            score += baseVal + (int)(baseVal * (comboFactor * diffMultiplier * modMultiplier / 25.0));
                        }
                    }
                    else
                    {
                        // HitCircle or Spinner
                        if (ev.Result == HitResult.Miss)
                        {
                            combo = 0;
                            cMiss++;
                            currentComboHasMiss = true;
                            currentComboAll300 = false;
                            hp = Math.Max(0.0, hp - DifficultyMods.DifficultyRange(diff.HP, 0.04, 0.08, 0.12));
                        }
                        else
                        {
                            int baseVal = ev.Result switch
                            {
                                HitResult.Great => 300,
                                HitResult.Ok => 100,
                                HitResult.Meh => 50,
                                _ => 0
                            };
                            int comboFactor = Math.Max(0, combo - 1);
                            score += baseVal + (int)(baseVal * (comboFactor * diffMultiplier * modMultiplier / 25.0));
                            combo++;
                            maxCombo = Math.Max(maxCombo, combo);
                            hp = Math.Min(1.0, hp + (ev.Result == HitResult.Great ? 0.06 : ev.Result == HitResult.Ok ? 0.025 : 0.005));
                        }
                    }

                    switch (ev.Result)
                    {
                        case HitResult.Great: c300++; break;
                        case HitResult.Ok: c100++; currentComboAll300 = false; break;
                        case HitResult.Meh: c50++; currentComboAll300 = false; break;
                        case HitResult.Miss:
                            if (ev.HitObject is Slider) { cMiss++; currentComboHasMiss = true; currentComboAll300 = false; }
                            break;
                    }

                    if (isNewComboTrigger)
                    {
                        if (!currentComboHasMiss)
                        {
                            if (currentComboAll300) cGeki++;
                            else cKatu++;
                        }
                        currentComboAll300 = true;
                        currentComboHasMiss = false;
                    }
                    break;

                case JudgementKind.SliderHead:
                    if (ev.Result == HitResult.Miss)
                    {
                        combo = 0;
                        hp = Math.Max(0.0, hp - 0.03);
                    }
                    else
                    {
                        score += 30;
                        combo++;
                        maxCombo = Math.Max(maxCombo, combo);
                        hp = Math.Min(1.0, hp + 0.02);
                    }
                    break;

                case JudgementKind.SliderTick:
                    if (ev.Result == HitResult.Miss)
                    {
                        combo = 0;
                        hp = Math.Max(0.0, hp - 0.02);
                    }
                    else
                    {
                        score += 10;
                        combo++;
                        maxCombo = Math.Max(maxCombo, combo);
                        hp = Math.Min(1.0, hp + 0.015);
                    }
                    break;

                case JudgementKind.SliderRepeat:
                case JudgementKind.SliderEnd:
                    if (ev.Result == HitResult.Miss)
                    {
                        if (ev.Kind == JudgementKind.SliderRepeat)
                            combo = 0; // Slider end miss doesn't break combo in stable, repeat miss does!
                    }
                    else
                    {
                        score += 30;
                        combo++;
                        maxCombo = Math.Max(maxCombo, combo);
                        hp = Math.Min(1.0, hp + 0.02);
                    }
                    break;

                case JudgementKind.SpinnerBonus:
                    score += 1100;
                    hp = Math.Min(1.0, hp + 0.02);
                    break;
            }

            if (ev.Kind == JudgementKind.HitObject)
            {
                double acc = ComputeAccuracy(c300, c100, c50, cMiss);
                sim.Timeline.Add(new TimelineSample(
                    ev.Time, score, combo, maxCombo, acc, hp, c300, c100, c50, cMiss, 0.0));
            }
        }

        sim.Count300 = c300;
        sim.Count100 = c100;
        sim.Count50 = c50;
        sim.CountMiss = cMiss;
        sim.CountGeki = cGeki;
        sim.CountKatu = cKatu;
        sim.MaxCombo = maxCombo;
        sim.TotalScore = score;
        sim.Accuracy = ComputeAccuracy(c300, c100, c50, cMiss);
        sim.Grade = ComputeGrade(c300, c100, c50, cMiss, mods);
    }

    public static double ComputeAccuracy(int c300, int c100, int c50, int cMiss)
    {
        int total = c300 + c100 + c50 + cMiss;
        if (total == 0) return 100.0;
        return 100.0 * (300 * c300 + 100 * c100 + 50 * c50) / (300.0 * total);
    }

    public static RankGrade ComputeGrade(int c300, int c100, int c50, int cMiss, Mods mods)
    {
        int total = c300 + c100 + c50 + cMiss;
        if (total == 0) return RankGrade.SS;
        bool silver = mods.HasFlag(Mods.Hidden) || mods.HasFlag(Mods.Flashlight);

        double ratio300 = (double)c300 / total;
        double ratio50 = (double)c50 / total;

        if (c100 == 0 && c50 == 0 && cMiss == 0)
            return silver ? RankGrade.SSPlus : RankGrade.SS;

        if (ratio300 > 0.9 && ratio50 <= 0.01 && cMiss == 0)
            return silver ? RankGrade.SPlus : RankGrade.S;

        if ((ratio300 > 0.8 && cMiss == 0) || ratio300 > 0.9)
            return RankGrade.A;

        if ((ratio300 > 0.7 && cMiss == 0) || ratio300 > 0.8)
            return RankGrade.B;

        if (ratio300 > 0.6)
            return RankGrade.C;

        return RankGrade.D;
    }

    private static bool IsInBreak(Beatmap map, double time)
    {
        foreach (var bp in map.BreakPeriods)
            if (time >= bp.StartTime && time <= bp.EndTime)
                return true;
        return false;
    }
}
