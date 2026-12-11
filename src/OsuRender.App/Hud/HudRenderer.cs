using System.Numerics;
using OsuRender.App.Graphics;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Replays;
using OsuRender.Core.Settings;
using OsuRender.Core.Simulation;

namespace OsuRender.App.Hud;

public sealed class HudRenderer
{
    public void DrawHud(
        SpriteBatch batch,
        SkinResources skin,
        GlTextRenderer text,
        Beatmap map,
        Replay replay,
        SimulationResult sim,
        AppSettings settings,
        double beatmapTimeMs,
        double clockRate,
        double startTimeMs,
        double endTimeMs,
        int width,
        int height)
    {
        if (!settings.ShowHud) return;

        float uiScale = height / 1080f;
        float osuScale = height / 768f; // Standard osu!stable skin HUD logical height = 768

        // Find current timeline state via binary search on sim.Timeline
        TimelineSample state = GetStateAtTime(sim, beatmapTimeMs);

        // 1. Top-right: Score, Accuracy, Mods
        if (settings.ShowScore)
        {
            string scoreStr = state.Score.ToString("D8");
            float scoreScale = 0.96f * osuScale;
            skin.DrawScoreString(batch, skin.Data.Config.ScorePrefix, skin.Data.Config.ScoreOverlap,
                scoreStr, new Vector2(width - 14f * osuScale, 24f * osuScale), scoreScale, Vector4.One, alignRight: true);
        }

        if (settings.ShowAccuracy)
        {
            string accStr = $"{state.Accuracy:0.00}%";
            float accScale = 0.60f * osuScale;
            skin.DrawScoreString(batch, skin.Data.Config.ScorePrefix, skin.Data.Config.ScoreOverlap,
                accStr, new Vector2(width - 14f * osuScale, 58f * osuScale), accScale, Vector4.One, alignRight: true);
        }

        if (settings.ShowMods)
        {
            var modIcons = replay.Mods.ToModIcons();
            float mx = width - 26f * osuScale;
            float my = 96f * osuScale;
            foreach (var m in modIcons.AsEnumerable().Reverse())
            {
                var modTex = ResolveModTexture(skin, m);
                if (modTex != null && (modTex.Width > 4 || modTex.Height > 4))
                {
                    float mw = modTex.LogicalWidth * 0.65f * osuScale;
                    float mh = modTex.LogicalHeight * 0.65f * osuScale;
                    batch.Draw(modTex, new Vector2(mx - mw * 0.5f, my), new Vector2(mw, mh), Vector4.One);
                    mx -= mw + 4f * osuScale;
                }
                else
                {
                    float bw = 46f * uiScale, bh = 26f * uiScale;
                    batch.DrawRect(new Vector2(mx - bw, my - bh * 0.5f), new Vector2(bw, bh), new Vector4(0.12f, 0.14f, 0.2f, 0.8f));
                    text.DrawText(batch, m, new Vector2(mx - bw * 0.5f, my), 15f * uiScale, new Vector4(0.92f, 0.95f, 1f, 1f), centerX: true, bold: true);
                    mx -= bw + 6f * uiScale;
                }
            }
        }

        // 2. Top-left: HP Bar (real skin scorebar-bg + scorebar-colour if present) + Player / Beatmap info
        float scorebarBottomY = 24f * uiScale;
        if (settings.ShowHpBar)
        {
            var sbBg = skin.Get("scorebar-bg");
            var sbCol = skin.GetAnimated("scorebar-colour", beatmapTimeMs, loop: true) ?? skin.Get("scorebar-colour");
            if (sbBg != null && sbCol != null && (sbBg.Width > 4 || sbBg.Height > 4) && (sbCol.Width > 4 || sbCol.Height > 4))
            {
                float bgW = sbBg.LogicalWidth * osuScale;
                float bgH = sbBg.LogicalHeight * osuScale;
                scorebarBottomY = MathF.Max(bgH + 10f * uiScale, 86f * uiScale);
                batch.DrawSubRect(sbBg, Vector2.Zero, new Vector2(bgW, bgH), Vector2.Zero, Vector2.One, Vector4.One);

                float hp = (float)Math.Clamp(state.Hp, 0.0, 1.0);
                if (hp > 0.002f)
                {
                    // osu!stable scorebar-colour anchor offset: (3, 10) for skin v2+
                    Vector2 colPos = new(3f * osuScale, 10f * osuScale);
                    float fullW = sbCol.LogicalWidth * osuScale;
                    float colH = sbCol.LogicalHeight * osuScale;
                    batch.DrawSubRect(sbCol, colPos, new Vector2(fullW * hp, colH), Vector2.Zero, new Vector2(hp, 1f), Vector4.One);

                    var ki = state.Hp < 0.2 ? skin.Get("scorebar-kidanger2") ?? skin.Get("scorebar-ki")
                           : state.Hp < 0.5 ? skin.Get("scorebar-kidanger") ?? skin.Get("scorebar-ki")
                           : skin.Get("scorebar-ki");
                    if (ki != null && (ki.Width > 4 || ki.Height > 4))
                    {
                        batch.Draw(
                            ki,
                            new Vector2(colPos.X + fullW * hp, colPos.Y + colH * 0.5f),
                            new Vector2(ki.LogicalWidth * osuScale, ki.LogicalHeight * osuScale),
                            Vector4.One);
                    }
                }
            }
            else
            {
                float barW = 340f * uiScale;
                float barH = 14f * uiScale;
                float bx = 22f * uiScale;
                float by = 22f * uiScale;
                scorebarBottomY = 50f * uiScale;

                batch.DrawRect(new Vector2(bx, by), new Vector2(barW, barH), new Vector4(0.1f, 0.1f, 0.13f, 0.8f));
                float fillW = barW * (float)Math.Clamp(state.Hp, 0.0, 1.0);
                Vector4 hpCol = state.Hp > 0.5
                    ? new Vector4(0.35f, 0.9f, 0.6f, 0.95f)
                    : state.Hp > 0.25
                        ? new Vector4(0.98f, 0.78f, 0.25f, 0.95f)
                        : new Vector4(0.98f, 0.3f, 0.3f, 0.95f);
                batch.DrawRect(new Vector2(bx + 2f * uiScale, by + 2f * uiScale),
                    new Vector2(Math.Max(0f, fillW - 4f * uiScale), Math.Max(1f, barH - 4f * uiScale)), hpCol);
            }
        }

        if (settings.ShowPlayerName)
        {
            float py = scorebarBottomY;
            text.DrawText(batch, $"{replay.PlayerName}", new Vector2(22f * uiScale, py), 22f * uiScale, Vector4.One, bold: true);
            text.DrawText(batch, map.DisplayTitle, new Vector2(22f * uiScale, py + 24f * uiScale), 15f * uiScale, new Vector4(0.8f, 0.85f, 0.92f, 0.88f));
        }

        // 3. Bottom-left: Combo
        if (settings.ShowCombo && state.Combo > 0)
        {
            string comboStr = $"{state.Combo}x";
            float comboScale = 1.20f * osuScale;
            skin.DrawScoreString(batch, skin.Data.Config.ComboPrefix, skin.Data.Config.ComboOverlap,
                comboStr, new Vector2(18f * osuScale, height - 38f * osuScale), comboScale, Vector4.One);
        }

        // 4. Bottom-center: Hit Error Meter
        if (settings.ShowHitError)
        {
            DrawHitErrorMeter(batch, sim, beatmapTimeMs, width, height, uiScale);
        }

        // 5. Right side: Key Overlay (K1, K2, M1, M2 + counts using skin sprites if available)
        if (settings.ShowKeyOverlay)
        {
            DrawKeyOverlay(batch, skin, text, replay, beatmapTimeMs, width, height, uiScale, osuScale);
        }

        // 6. Live PP
        if (settings.ShowLivePp)
        {
            string ppStr = $"{state.LivePp:0} pp";
            float px = width - 24f * uiScale;
            float py = height - 48f * uiScale;
            batch.DrawRect(new Vector2(px - 135f * uiScale, py - 22f * uiScale), new Vector2(135f * uiScale, 40f * uiScale), new Vector4(0.08f, 0.1f, 0.14f, 0.72f));
            text.DrawNumericString(batch, ppStr, new Vector2(px - 12f * uiScale, py - 2f * uiScale), 26f * uiScale, new Vector4(0.55f, 0.88f, 1f, 1f), rightAlign: true, bold: true);
        }

        // 7. Bottom thin progress bar + time
        if (settings.ShowProgressBar)
        {
            double span = Math.Max(1.0, endTimeMs - startTimeMs);
            float progress = (float)Math.Clamp((beatmapTimeMs - startTimeMs) / span, 0.0, 1.0);
            batch.DrawRect(new Vector2(0, height - 5f * uiScale), new Vector2(width, 5f * uiScale), new Vector4(0f, 0f, 0f, 0.5f));
            batch.DrawRect(new Vector2(0, height - 5f * uiScale), new Vector2(width * progress, 5f * uiScale), new Vector4(0.42f, 0.82f, 1f, 0.92f));

            double elapsedReal = Math.Max(0.0, (beatmapTimeMs - startTimeMs) / clockRate / 1000.0);
            double totalReal = Math.Max(0.0, span / clockRate / 1000.0);
            string timeText = $"{FormatTime(elapsedReal)} / {FormatTime(totalReal)}";
            text.DrawNumericString(batch, timeText, new Vector2(width * 0.5f, height - 20f * uiScale), 14f * uiScale, new Vector4(0.85f, 0.9f, 0.95f, 0.8f), centerX: true);
        }

        // 8. Results Screen at the end of the map
        double mapEnd = map.HitObjects.Count > 0 ? map.HitObjects[^1].EndTime : 0;
        if (beatmapTimeMs > mapEnd + 1600.0)
        {
            float alpha = (float)Math.Clamp((beatmapTimeMs - (mapEnd + 1600.0)) / 500.0, 0.0, 1.0);
            DrawResultsScreen(batch, text, map, replay, sim, width, height, uiScale, alpha);
        }
    }

    private static void DrawHitErrorMeter(SpriteBatch batch, SimulationResult sim, double timeMs, int width, int height, float uiScale)
    {
        float cx = width * 0.5f;
        float cy = height - 46f * uiScale;
        float halfW = 160f * uiScale;
        float barH = 6f * uiScale;

        // Background zones: 50 (orange), 100 (green), 300 (cyan)
        batch.DrawRect(new Vector2(cx - halfW, cy - barH * 0.5f), new Vector2(halfW * 2, barH), new Vector4(0.85f, 0.55f, 0.2f, 0.45f));
        batch.DrawRect(new Vector2(cx - halfW * 0.6f, cy - barH * 0.5f), new Vector2(halfW * 1.2f, barH), new Vector4(0.3f, 0.85f, 0.4f, 0.55f));
        batch.DrawRect(new Vector2(cx - halfW * 0.25f, cy - barH * 0.5f), new Vector2(halfW * 0.5f, barH), new Vector4(0.3f, 0.85f, 1f, 0.65f));
        batch.DrawRect(new Vector2(cx - 1f, cy - 10f * uiScale), new Vector2(2f, 20f * uiScale), new Vector4(1f, 1f, 1f, 0.85f));

        const double maxDisplayWindow = 160.0;
        const double fadeMs = 4500.0;

        for (int i = sim.Events.Count - 1; i >= 0; i--)
        {
            var ev = sim.Events[i];
            if (ev.Time > timeMs) continue;
            double age = timeMs - ev.Time;
            if (age > fadeMs) break;

            if (ev.Kind != JudgementKind.HitObject && ev.Kind != JudgementKind.SliderHead) continue;
            if (ev.HitObject is Slider && ev.Kind == JudgementKind.HitObject) continue;
            if (ev.Result == HitResult.Miss) continue;

            float xOff = (float)Math.Clamp(ev.HitErrorMs / maxDisplayWindow, -1.0, 1.0) * halfW;
            float a = (float)(1.0 - age / fadeMs) * 0.85f;
            Vector4 col = Math.Abs(ev.HitErrorMs) <= 35 ? new Vector4(0.35f, 0.9f, 1f, a) :
                          Math.Abs(ev.HitErrorMs) <= 85 ? new Vector4(0.4f, 0.95f, 0.45f, a) :
                          new Vector4(1f, 0.7f, 0.25f, a);
            batch.DrawRect(new Vector2(cx + xOff - 1.5f * uiScale, cy - 9f * uiScale), new Vector2(3f * uiScale, 18f * uiScale), col);
        }
    }

    private static GlTexture? ResolveModTexture(SkinResources skin, string modShort) => modShort switch
    {
        "HD" => skin.Get("selection-mod-hidden"),
        "HR" => skin.Get("selection-mod-hardrock"),
        "DT" => skin.Get("selection-mod-doubletime"),
        "NC" => skin.Get("selection-mod-nightcore") ?? skin.Get("selection-mod-doubletime"),
        "EZ" => skin.Get("selection-mod-easy"),
        "HT" => skin.Get("selection-mod-halftime"),
        "NF" => skin.Get("selection-mod-nofail"),
        "FL" => skin.Get("selection-mod-flashlight"),
        "SD" => skin.Get("selection-mod-suddendeath"),
        "PF" => skin.Get("selection-mod-perfect"),
        "SO" => skin.Get("selection-mod-spunout"),
        _ => null
    };

    private static void DrawKeyOverlay(
        SpriteBatch batch,
        SkinResources skin,
        GlTextRenderer text,
        Replay replay,
        double timeMs,
        int width,
        int height,
        float uiScale,
        float osuScale)
    {
        // Count presses up to timeMs
        int k1Count = 0, k2Count = 0, m1Count = 0, m2Count = 0;
        ReplayKeys prev = ReplayKeys.None;
        ReplayKeys current = ReplayKeys.None;

        var frames = replay.Frames;
        for (int i = 0; i < frames.Count; i++)
        {
            var f = frames[i];
            if (f.Time > timeMs) break;
            var cur = f.Keys;
            if (cur.HasFlag(ReplayKeys.K1) && !prev.HasFlag(ReplayKeys.K1)) k1Count++;
            if (cur.HasFlag(ReplayKeys.K2) && !prev.HasFlag(ReplayKeys.K2)) k2Count++;
            if (cur.HasFlag(ReplayKeys.M1) && !prev.HasFlag(ReplayKeys.M1) && !cur.HasFlag(ReplayKeys.K1)) m1Count++;
            if (cur.HasFlag(ReplayKeys.M2) && !prev.HasFlag(ReplayKeys.M2) && !cur.HasFlag(ReplayKeys.K2)) m2Count++;
            prev = cur;
            current = cur;
        }

        bool k1Down = current.HasFlag(ReplayKeys.K1);
        bool k2Down = current.HasFlag(ReplayKeys.K2);
        bool m1Down = current.HasFlag(ReplayKeys.M1) && !k1Down;
        bool m2Down = current.HasFlag(ReplayKeys.M2) && !k2Down;

        var keys = new[]
        {
            ("K1", k1Count, k1Down, new Vector4(0.95f, 0.85f, 0.45f, 1f)),
            ("K2", k2Count, k2Down, new Vector4(0.95f, 0.85f, 0.45f, 1f)),
            ("M1", m1Count, m1Down, new Vector4(0.95f, 0.55f, 0.85f, 1f)),
            ("M2", m2Count, m2Down, new Vector4(0.95f, 0.55f, 0.85f, 1f))
        };

        var keyTex = skin.Get("inputoverlay-key");
        var bgTex = skin.Get("inputoverlay-background");
        bool useSkinKeys = keyTex != null && (keyTex.Width > 4 || keyTex.Height > 4);

        if (useSkinKeys)
        {
            // Exact osu!stable inputoverlay geometry:
            // inputoverlay-background is anchored at top-left = (width, height/2 - 64*s) and rotated +90 deg CW:
            // original +X runs downward from topY, original +Y runs leftward from right edge.
            float topY = height * 0.5f - 64f * osuScale;
            float slotStep = 47f * osuScale;
            float cx = width - 24f * osuScale;

            if (bgTex != null && (bgTex.Width > 4 || bgTex.Height > 4))
            {
                float bgW = bgTex.LogicalWidth * osuScale;
                float bgH = bgTex.LogicalHeight * osuScale;
                batch.Draw(bgTex, new Vector2(width - bgH * 0.5f, topY + bgW * 0.5f), new Vector2(bgW, bgH), Vector4.One, MathF.PI * 0.5f);
            }

            float keyW = keyTex!.LogicalWidth * osuScale;
            float keyH = keyTex.LogicalHeight * osuScale;
            Vector4 textCol = skin.Data.Config.InputOverlayText?.ToVector4(1f) ?? Vector4.One;

            for (int i = 0; i < keys.Length; i++)
            {
                var (label, count, down, activeCol) = keys[i];
                float cy = topY + 24f * osuScale + i * slotStep;
                float pressScale = down ? 0.82f : 1.0f;
                Vector4 tint = down ? activeCol : Vector4.One;
                batch.Draw(keyTex, new Vector2(cx, cy), new Vector2(keyW * pressScale, keyH * pressScale), tint);

                string display = count > 0 ? count.ToString() : label;
                text.DrawText(batch, display, new Vector2(cx, cy), 14f * uiScale * pressScale, textCol, centerX: true, bold: true, shadow: false);
            }
            return;
        }

        float boxSize = 46f * uiScale;
        float gap = 6f * uiScale;
        float x = width - boxSize - 16f * uiScale;
        float y = height * 0.5f - (keys.Length * (boxSize + gap)) * 0.5f;

        foreach (var (label, count, down, activeCol) in keys)
        {
            var bg = down ? activeCol with { W = 0.85f } : new Vector4(0.08f, 0.1f, 0.14f, 0.72f);
            batch.DrawRect(new Vector2(x, y), new Vector2(boxSize, boxSize), bg);
            var border = down ? Vector4.One : new Vector4(1, 1, 1, 0.35f);
            batch.DrawRect(new Vector2(x, y), new Vector2(boxSize, 1.5f), border);
            batch.DrawRect(new Vector2(x, y + boxSize - 1.5f), new Vector2(boxSize, 1.5f), border);

            string display = count > 0 ? count.ToString() : label;
            text.DrawNumericString(batch, display, new Vector2(x + boxSize * 0.5f, y + boxSize * 0.5f), 15f * uiScale, Vector4.One, centerX: true, bold: true);
            y += boxSize + gap;
        }
    }

    private static void DrawResultsScreen(
        SpriteBatch batch,
        GlTextRenderer text,
        Beatmap map,
        Replay replay,
        SimulationResult sim,
        int width,
        int height,
        float uiScale,
        float alpha)
    {
        float panelW = 780f * uiScale;
        float panelH = 440f * uiScale;
        float px = (width - panelW) * 0.5f;
        float py = (height - panelH) * 0.5f;

        batch.DrawRect(new Vector2(0, 0), new Vector2(width, height), new Vector4(0f, 0f, 0f, 0.45f * alpha));
        batch.DrawRect(new Vector2(px, py), new Vector2(panelW, panelH), new Vector4(0.09f, 0.11f, 0.15f, 0.92f * alpha));
        batch.DrawRect(new Vector2(px, py), new Vector2(panelW, 4f * uiScale), new Vector4(0.4f, 0.82f, 1f, alpha));

        Vector4 white = new(1, 1, 1, alpha);
        Vector4 muted = new(0.75f, 0.82f, 0.9f, alpha);

        text.DrawText(batch, map.DisplayTitle, new Vector2(px + 28f * uiScale, py + 34f * uiScale), 24f * uiScale, white, bold: true);
        text.DrawText(batch, $"Played by {replay.PlayerName}   |   Mods: {replay.Mods.ToShortString()}",
            new Vector2(px + 28f * uiScale, py + 66f * uiScale), 16f * uiScale, muted);

        // Grade badge
        string gradeStr = sim.Grade switch
        {
            RankGrade.SSPlus => "SS+",
            RankGrade.SS => "SS",
            RankGrade.SPlus => "S+",
            RankGrade.S => "S",
            RankGrade.A => "A",
            RankGrade.B => "B",
            RankGrade.C => "C",
            _ => "D"
        };
        Vector4 gradeCol = sim.Grade switch
        {
            RankGrade.SSPlus or RankGrade.SPlus => new Vector4(0.86f, 0.92f, 1f, alpha),
            RankGrade.SS or RankGrade.S => new Vector4(1f, 0.85f, 0.3f, alpha),
            RankGrade.A => new Vector4(0.4f, 0.95f, 0.5f, alpha),
            RankGrade.B => new Vector4(0.4f, 0.75f, 1f, alpha),
            _ => new Vector4(1f, 0.5f, 0.4f, alpha)
        };
        text.DrawText(batch, gradeStr, new Vector2(px + panelW - 135f * uiScale, py + 205f * uiScale), 88f * uiScale, gradeCol, centerX: true, bold: true);

        // Stats grid
        float col1 = px + 34f * uiScale;
        float col2 = px + 280f * uiScale;
        float sy = py + 128f * uiScale;
        float row = 46f * uiScale;

        text.DrawText(batch, $"Score:  {sim.TotalScore:N0}", new Vector2(col1, sy), 24f * uiScale, white, bold: true);
        text.DrawText(batch, $"300:  {sim.Count300}", new Vector2(col1, sy + row), 22f * uiScale, new Vector4(0.45f, 0.9f, 1f, alpha), bold: true);
        text.DrawText(batch, $"100:  {sim.Count100}", new Vector2(col2, sy + row), 22f * uiScale, new Vector4(0.45f, 0.95f, 0.5f, alpha), bold: true);
        text.DrawText(batch, $"50:   {sim.Count50}", new Vector2(col1, sy + row * 2), 22f * uiScale, new Vector4(1f, 0.78f, 0.3f, alpha), bold: true);
        text.DrawText(batch, $"Miss: {sim.CountMiss}", new Vector2(col2, sy + row * 2), 22f * uiScale, new Vector4(1f, 0.38f, 0.38f, alpha), bold: true);
        text.DrawText(batch, $"Max Combo:  {sim.MaxCombo}x", new Vector2(col1, sy + row * 3), 22f * uiScale, white, bold: true);
        text.DrawText(batch, $"Accuracy:  {sim.Accuracy:0.00}%", new Vector2(col2, sy + row * 3), 22f * uiScale, white, bold: true);

        text.DrawText(batch, $"Performance: {sim.TotalPp:0.0} pp  ({sim.StarRating:0.00}*)",
            new Vector2(col1, sy + row * 4.2f), 26f * uiScale, new Vector4(0.55f, 0.88f, 1f, alpha), bold: true);
    }

    private static TimelineSample GetStateAtTime(SimulationResult sim, double timeMs)
    {
        var list = sim.Timeline;
        if (list.Count == 0)
            return new TimelineSample(timeMs, 0, 0, 0, 100.0, 1.0, 0, 0, 0, 0, 0.0);
        if (timeMs < list[0].Time)
            return new TimelineSample(timeMs, 0, 0, 0, 100.0, 1.0, 0, 0, 0, 0, 0.0);

        int lo = 0, hi = list.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (list[mid].Time <= timeMs) lo = mid;
            else hi = mid - 1;
        }
        return list[lo];
    }

    private static string FormatTime(double sec)
    {
        int total = Math.Max(0, (int)Math.Floor(sec));
        return $"{total / 60}:{total % 60:D2}";
    }
}
