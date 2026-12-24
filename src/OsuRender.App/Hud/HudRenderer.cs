using System.Globalization;
using System.Numerics;
using OsuRender.App.Graphics;
using OsuRender.App.Ui;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Replays;
using OsuRender.Core.Settings;
using OsuRender.Core.Simulation;

namespace OsuRender.App.Hud;

public sealed class HudRenderer
{
    private readonly record struct KeySnapshot(
        double Time,
        int K1,
        int K2,
        int M1,
        int M2,
        bool K1Down,
        bool K2Down,
        bool M1Down,
        bool M2Down);

    private Replay? _loadedReplay;
    private KeySnapshot[] _keyTimeline = Array.Empty<KeySnapshot>();

    private double _lastTimeMs = double.NaN;
    private double _displayedScore;
    private double _displayedHp = 1.0;
    private double _displayedPp;
    private int _lastCombo;
    private double _comboBounceStartMs = double.NegativeInfinity;

    public void LoadSession(Replay replay, SimulationResult sim)
    {
        _loadedReplay = replay;
        _lastTimeMs = double.NaN;
        _displayedScore = 0.0;
        _displayedHp = 1.0;
        _displayedPp = 0.0;
        _lastCombo = 0;
        _comboBounceStartMs = double.NegativeInfinity;

        var frames = replay.Frames;
        if (frames.Count == 0)
        {
            _keyTimeline = Array.Empty<KeySnapshot>();
            return;
        }

        var timeline = new KeySnapshot[frames.Count];
        int k1Count = 0, k2Count = 0, m1Count = 0, m2Count = 0;
        bool prevK1 = false, prevK2 = false, prevM1Raw = false, prevM2Raw = false;
        bool m1Active = false, m2Active = false;

        for (int i = 0; i < frames.Count; i++)
        {
            var f = frames[i];
            var cur = f.Keys;
            bool curK1 = (cur & ReplayKeys.K1) != 0;
            bool curK2 = (cur & ReplayKeys.K2) != 0;
            bool curM1Raw = (cur & ReplayKeys.M1) != 0;
            bool curM2Raw = (cur & ReplayKeys.M2) != 0;

            bool k1Pressed = curK1 && !prevK1;
            bool k2Pressed = curK2 && !prevK2;
            bool m1Pressed = curM1Raw && !prevM1Raw && !k1Pressed;
            bool m2Pressed = curM2Raw && !prevM2Raw && !k2Pressed;

            if (k1Pressed) k1Count++;
            if (k2Pressed) k2Count++;

            if (m1Pressed)
            {
                m1Count++;
                m1Active = true;
            }
            else if (!curM1Raw)
            {
                m1Active = false;
            }

            if (m2Pressed)
            {
                m2Count++;
                m2Active = true;
            }
            else if (!curM2Raw)
            {
                m2Active = false;
            }

            bool m1Down = m1Active || (curM1Raw && !curK1);
            bool m2Down = m2Active || (curM2Raw && !curK2);

            timeline[i] = new KeySnapshot(f.Time, k1Count, k2Count, m1Count, m2Count, curK1, curK2, m1Down, m2Down);

            prevK1 = curK1;
            prevK2 = curK2;
            prevM1Raw = curM1Raw;
            prevM2Raw = curM2Raw;
        }

        _keyTimeline = timeline;
    }

    public void DrawHud(
        SpriteBatch batch,
        SkinResources skin,
        GlTextRenderer text,
        Beatmap map,
        Replay replay,
        BeatmapDifficulty diff,
        SimulationResult sim,
        AppSettings settings,
        double beatmapTimeMs,
        double clockRate,
        double startTimeMs,
        double endTimeMs,
        int width,
        int height,
        GlTexture? bgTexture = null)
    {
        settings.Hud.Bounds?.Clear();
        if (!settings.ShowHud) return;

        bool isPortrait = height > width;
        float uiScale = isPortrait ? width / 920f : height / 1080f;
        float osuScale = isPortrait ? width / 768f : height / 768f;
        float pfScale = isPortrait
            ? MathF.Min((height * 0.72f) / 384f, (width * 0.88f) / 512f)
            : MathF.Min((height * 0.80f) / 384f, (width * 0.92f) / 512f);
        float pfH = 384f * pfScale;
        float pfTop = isPortrait
            ? height * 0.275f
            : (height - pfH) * 0.5f + height * 0.015f;
        float pfBottom = pfTop + pfH;

        TimelineSample state = GetStateAtTime(sim, beatmapTimeMs);

        bool snap = double.IsNaN(_lastTimeMs)
                 || beatmapTimeMs < _lastTimeMs - 40.0
                 || Math.Abs(beatmapTimeMs - _lastTimeMs) > 400.0;
        if (snap)
        {
            _displayedScore = state.Score;
            _displayedHp = state.Hp;
            _displayedPp = state.LivePp;
            _lastCombo = state.Combo;
            _comboBounceStartMs = double.NegativeInfinity;
        }
        else
        {
            double dtRealSec = Math.Clamp((beatmapTimeMs - _lastTimeMs) / Math.Max(0.25, clockRate) / 1000.0, 0.0, 0.25);
            double smooth = 1.0 - Math.Exp(-18.0 * dtRealSec);
            _displayedScore += (state.Score - _displayedScore) * smooth;
            _displayedHp += (state.Hp - _displayedHp) * smooth;
            double ppSmooth = 1.0 - Math.Exp(-10.0 * dtRealSec);
            _displayedPp += (state.LivePp - _displayedPp) * ppSmooth;
            if (Math.Abs(state.LivePp - _displayedPp) < 0.05) _displayedPp = state.LivePp;
            if (state.Combo > _lastCombo)
                _comboBounceStartMs = beatmapTimeMs;
            _lastCombo = state.Combo;
        }
        _lastTimeMs = beatmapTimeMs;

        // Results Screen visibility + smooth fade-out of gameplay HUD underneath (only if replay completed the map)
        double mapEnd = map.HitObjects.Count > 0 ? map.HitObjects[^1].EndTime : 0;
        bool reachedMapEnd = !sim.EndedEarly;
        float resultsAlpha = reachedMapEnd && beatmapTimeMs > mapEnd + 1600.0
            ? (float)Math.Clamp((beatmapTimeMs - (mapEnd + 1600.0)) / 500.0, 0.0, 1.0)
            : 0f;
        float hudAlpha = 1f - resultsAlpha;

        if (hudAlpha > 0.01f)
        {
            if (isPortrait)
            {
                DrawPortraitHud(
                    batch, skin, text, map, replay, diff, sim, settings,
                    state, beatmapTimeMs, clockRate, startTimeMs, endTimeMs,
                    width, height, pfTop, pfBottom, uiScale, osuScale, hudAlpha, bgTexture);
            }
            else
            {
                Vector4 hudWhite = new(1, 1, 1, hudAlpha);

            // 1. Top-right: Score, Accuracy, Mods
            if (settings.ShowScore)
            {
                using var element = batch.Element(settings.Hud, "Score", width, height);
                long shownScore = (long)Math.Round(_displayedScore);
                string scoreStr = shownScore.ToString("D8", CultureInfo.InvariantCulture);
                float scoreScale = (isPortrait ? 0.78f : 0.96f) * osuScale;
                float scoreX = width - (isPortrait ? 20f * uiScale : 14f * osuScale);
                float scoreY = isPortrait ? 72f * uiScale : 24f * osuScale;
                if (batch.Style is { Font: > 0 })
                    text.DrawNumericString(batch, scoreStr, new Vector2(scoreX, scoreY), 40 * scoreScale, hudWhite, rightAlign: true, bold: true);
                else
                    skin.DrawScoreString(batch, skin.Data.Config.ScorePrefix, skin.Data.Config.ScoreOverlap,
                        scoreStr, new Vector2(scoreX, scoreY), scoreScale, hudWhite, alignRight: true);
            }

            if (settings.ShowAccuracy)
            {
                using var element = batch.Element(settings.Hud, "Accuracy", width, height);
                string accStr = string.Create(CultureInfo.InvariantCulture, $"{state.Accuracy:0.00}%");
                float accScale = (isPortrait ? 0.66f : 0.76f) * osuScale;
                float accX = width - (isPortrait ? 20f * uiScale : 14f * osuScale);
                float accY = isPortrait ? 114f * uiScale : 62f * osuScale;
                if (batch.Style is { Font: > 0 })
                    text.DrawNumericString(batch, accStr, new Vector2(accX, accY), 40 * accScale, hudWhite, rightAlign: true, bold: true);
                else
                    skin.DrawScoreString(batch, skin.Data.Config.ScorePrefix, skin.Data.Config.ScoreOverlap,
                        accStr, new Vector2(accX, accY), accScale, hudWhite, alignRight: true);
            }

            if (settings.ShowMods)
            {
                using var element = batch.Element(settings.Hud, "Mods", width, height);
                var modIcons = replay.Mods.ToModIcons();
                float mx = width - (isPortrait ? 24f * uiScale : 26f * osuScale);
                float my = isPortrait ? 158f * uiScale : 108f * osuScale;
                for (int i = modIcons.Count - 1; i >= 0; i--)
                {
                    string m = modIcons[i];
                    var modTex = ResolveModTexture(skin, m);
                    if (modTex != null && (modTex.Width > 4 || modTex.Height > 4))
                    {
                        float mw = modTex.LogicalWidth * 0.65f * osuScale;
                        float mh = modTex.LogicalHeight * 0.65f * osuScale;
                        batch.Draw(modTex, new Vector2(mx - mw * 0.5f, my), new Vector2(mw, mh), hudWhite);
                        mx -= mw + 4f * osuScale;
                    }
                    else
                    {
                        float bw = 46f * uiScale, bh = 26f * uiScale;
                        batch.DrawRect(new Vector2(mx - bw, my - bh * 0.5f), new Vector2(bw, bh), new Vector4(0.12f, 0.14f, 0.2f, 0.8f * hudAlpha));
                        text.DrawText(batch, m, new Vector2(mx - bw * 0.5f, my), 15f * uiScale, new Vector4(0.92f, 0.95f, 1f, hudAlpha), centerX: true, bold: true);
                        mx -= bw + 6f * uiScale;
                    }
                }
            }

            // 2. Top-left: HP Bar + Player / Beatmap info
            float scorebarBottomY = isPortrait ? 56f * uiScale : 24f * uiScale;
            double shownHp = Math.Clamp(_displayedHp, 0.0, 1.0);
            if (settings.ShowHpBar)
            {
                using var element = batch.Element(settings.Hud, "HpBar", width, height);
                var sbBg = isPortrait ? null : skin.Get("scorebar-bg");
                var sbCol = isPortrait ? null : (skin.GetAnimated("scorebar-colour", beatmapTimeMs, loop: true) ?? skin.Get("scorebar-colour"));
                if (sbBg != null && sbCol != null && (sbBg.Width > 4 || sbBg.Height > 4) && (sbCol.Width > 4 || sbCol.Height > 4))
                {
                    float bgW = sbBg.LogicalWidth * osuScale;
                    float bgH = sbBg.LogicalHeight * osuScale;
                    scorebarBottomY = MathF.Max(bgH + 10f * uiScale, 86f * uiScale);
                    batch.DrawSubRect(sbBg, Vector2.Zero, new Vector2(bgW, bgH), Vector2.Zero, Vector2.One, hudWhite);

                    float hp = (float)shownHp;
                    if (hp > 0.002f)
                    {
                        Vector2 colPos = skin.Data.Config.Version >= 2.0
                            ? new Vector2(7.5f * osuScale, 7.8f * osuScale)
                            : new Vector2(3f * osuScale, 10f * osuScale);
                        float fullW = sbCol.LogicalWidth * osuScale;
                        float colH = sbCol.LogicalHeight * osuScale;
                        batch.DrawSubRect(sbCol, colPos, new Vector2(fullW * hp, colH), Vector2.Zero, new Vector2(hp, 1f), hudWhite);

                        var ki = shownHp < 0.2 ? skin.Get("scorebar-kidanger2") ?? skin.Get("scorebar-ki")
                               : shownHp < 0.5 ? skin.Get("scorebar-kidanger") ?? skin.Get("scorebar-ki")
                               : skin.Get("scorebar-ki");
                        if (ki != null && (ki.Width > 4 || ki.Height > 4))
                        {
                            batch.Draw(
                                ki,
                                new Vector2(colPos.X + fullW * hp, colPos.Y + colH * 0.5f),
                                new Vector2(ki.LogicalWidth * osuScale, ki.LogicalHeight * osuScale),
                                hudWhite);
                        }
                    }
                }
                else
                {
                    float barW = isPortrait ? width - 48f * uiScale : 340f * uiScale;
                    float barH = 14f * uiScale;
                    float bx = isPortrait ? 24f * uiScale : 22f * uiScale;
                    float by = isPortrait ? 24f * uiScale : 22f * uiScale;
                    scorebarBottomY = isPortrait ? 58f * uiScale : 50f * uiScale;

                    batch.DrawRect(new Vector2(bx, by), new Vector2(barW, barH), new Vector4(0.1f, 0.1f, 0.13f, 0.8f * hudAlpha));
                    float fillW = barW * (float)shownHp;
                    Vector4 hpCol = shownHp > 0.5
                        ? new Vector4(0.35f, 0.9f, 0.6f, 0.95f * hudAlpha)
                        : shownHp > 0.25
                            ? new Vector4(0.98f, 0.78f, 0.25f, 0.95f * hudAlpha)
                            : new Vector4(0.98f, 0.3f, 0.3f, 0.95f * hudAlpha);
                    batch.DrawRect(new Vector2(bx + 2f * uiScale, by + 2f * uiScale),
                        new Vector2(Math.Max(0f, fillW - 4f * uiScale), Math.Max(1f, barH - 4f * uiScale)), hpCol);
                }
            }

            if (settings.ShowPlayerName)
            {
                using var element = batch.Element(settings.Hud, "PlayerName", width, height);
                float py = scorebarBottomY;
                float px = isPortrait ? 24f * uiScale : 22f * uiScale;
                float pNameSz = isPortrait ? 28f * uiScale : 22f * uiScale;
                float mapSz = isPortrait ? 18f * uiScale : 15f * uiScale;
                string titleText = isPortrait && map.DisplayTitle.Length > 34
                    ? map.DisplayTitle[..31] + "..."
                    : map.DisplayTitle;
                text.DrawText(batch, replay.PlayerName, new Vector2(px, py), pNameSz, hudWhite, bold: true);
                text.DrawText(batch, titleText, new Vector2(px, py + (isPortrait ? 32f : 24f) * uiScale), mapSz, new Vector4(0.8f, 0.85f, 0.92f, 0.88f * hudAlpha));
            }

            // 3. Bottom-left: Combo with subtle bounce on increment
            if (settings.ShowCombo && state.Combo > 0)
            {
                using var element = batch.Element(settings.Hud, "Combo", width, height);
                float bounceMul = 1f;
                double bounceAge = beatmapTimeMs - _comboBounceStartMs;
                if (bounceAge >= 0.0 && bounceAge < 140.0)
                    bounceMul = 1f + 0.14f * (1f - (float)(bounceAge / 140.0));

                string comboStr = string.Create(CultureInfo.InvariantCulture, $"{state.Combo}x");
                float comboScale = (isPortrait ? 1.05f : 1.20f) * osuScale * bounceMul;
                float comboX = isPortrait ? 24f * uiScale : 18f * osuScale;
                float comboY = height - (isPortrait ? 46f * uiScale : 38f * uiScale);
                if (batch.Style is { Font: > 0 })
                    text.DrawNumericString(batch, comboStr, new Vector2(comboX, comboY), 40 * comboScale, hudWhite, rightAlign: false, bold: true);
                else
                    skin.DrawScoreString(batch, skin.Data.Config.ComboPrefix, skin.Data.Config.ComboOverlap,
                        comboStr, new Vector2(comboX, comboY), comboScale, hudWhite);
            }

            // 4. Bottom-center: Optional Strain Graph + Hit Error Meter
            double span = Math.Max(1.0, endTimeMs - startTimeMs);
            float songProgress = (float)Math.Clamp((beatmapTimeMs - startTimeMs) / span, 0.0, 1.0);

            if (settings.ShowStrainGraph && sim.StrainGraph.Length > 0)
            {
                using var element = batch.Element(settings.Hud, "StrainGraph", width, height);
                DrawStrainGraph(batch, sim.StrainGraph, songProgress, width, height, pfBottom, isPortrait, uiScale, hudAlpha);
            }

            if (settings.ShowHitError)
            {
                using var element = batch.Element(settings.Hud, "HitError", width, height);
                DrawHitErrorMeter(batch, text, diff, sim, beatmapTimeMs, clockRate, width, height, pfBottom, isPortrait, uiScale, hudAlpha);
            }

            // 5. Right side: Key Overlay (placed below playfield in 9:16 portrait so it doesn't cover notes)
            if (settings.ShowKeyOverlay)
            {
                using var element = batch.Element(settings.Hud, "KeyOverlay", width, height);
                if (!ReferenceEquals(_loadedReplay, replay))
                    LoadSession(replay, sim);
                DrawKeyOverlay(batch, skin, text, beatmapTimeMs, width, height, pfBottom, isPortrait, uiScale, osuScale, hudAlpha);
            }

            // 6. Live PP + 100/50/Miss counters (top-left in 16:9, large centered cluster below playfield in 9:16)
            float leftX = 22f * uiScale;
            float pillW = (isPortrait ? 86f : 62f) * uiScale;
            float pillGap = (isPortrait ? 8f : 6f) * uiScale;
            float clusterMinW = pillW * 3f + pillGap * 2f;
            float clusterY = isPortrait
                ? MathF.Max(186f * uiScale, pfTop - 178f * uiScale)
                : (settings.ShowPlayerName ? scorebarBottomY + 52f * uiScale : scorebarBottomY + 6f * uiScale);

            if (settings.ShowLivePp)
            {
                using var element = batch.Element(settings.Hud, "LivePp", width, height);
                string ppStr = string.Create(CultureInfo.InvariantCulture, $"{Math.Max(0.0, _displayedPp):0} pp");
                float ppFont = (isPortrait ? 38f : 30f) * uiScale;
                float ppBoxW = MathF.Max(clusterMinW, (ppStr.Length * (isPortrait ? 22f : 18.5f) + 34f) * uiScale);
                float ppBoxH = (isPortrait ? 54f : 44f) * uiScale;
                float ppX = isPortrait ? (width - ppBoxW) * 0.5f : leftX;
                batch.DrawRect(new Vector2(ppX, clusterY), new Vector2(ppBoxW, ppBoxH), new Vector4(0.06f, 0.08f, 0.12f, 0.72f * hudAlpha));
                batch.DrawRect(new Vector2(ppX, clusterY), new Vector2(4f * uiScale, ppBoxH), new Vector4(0.42f, 0.85f, 1f, 0.95f * hudAlpha));
                if (isPortrait)
                    text.DrawNumericString(batch, ppStr, new Vector2(ppX + ppBoxW * 0.5f, clusterY + ppBoxH * 0.5f), ppFont, new Vector4(0.55f, 0.88f, 1f, hudAlpha), centerX: true, bold: true);
                else
                    text.DrawNumericString(batch, ppStr, new Vector2(ppX + 14f * uiScale, clusterY + ppBoxH * 0.5f), ppFont, new Vector4(0.55f, 0.88f, 1f, hudAlpha), bold: true);
                clusterY += ppBoxH + (isPortrait ? 8f : 6f) * uiScale;
            }

            if (settings.ShowHitCounters)
            {
                using var element = batch.Element(settings.Hud, "HitCounters", width, height);
                float pillsX = isPortrait ? (width - clusterMinW) * 0.5f : leftX;
                DrawLiveHitCounters(batch, text, state, pillsX, clusterY, pillW, pillGap, isPortrait, uiScale, hudAlpha);
            }

            // 7. Bottom thin progress bar + time
            if (settings.ShowProgressBar)
            {
                using var element = batch.Element(settings.Hud, "ProgressBar", width, height);
                batch.DrawRect(new Vector2(0, height - 5f * uiScale), new Vector2(width, 5f * uiScale), new Vector4(0f, 0f, 0f, 0.5f * hudAlpha));
                batch.DrawRect(new Vector2(0, height - 5f * uiScale), new Vector2(width * songProgress, 5f * uiScale), new Vector4(0.42f, 0.82f, 1f, 0.92f * hudAlpha));

                double elapsedReal = Math.Max(0.0, (beatmapTimeMs - startTimeMs) / clockRate / 1000.0);
                double totalReal = Math.Max(0.0, span / clockRate / 1000.0);
                string timeText = $"{FormatTime(elapsedReal)} / {FormatTime(totalReal)}";
                float timeFont = isPortrait ? 18f * uiScale : 14f * uiScale;
                float timeY = height - (isPortrait ? 22f * uiScale : 17f * uiScale);
                text.DrawNumericString(batch, timeText, new Vector2(width * 0.5f, timeY), timeFont, new Vector4(0.85f, 0.9f, 0.95f, 0.85f * hudAlpha), centerX: true);
            }
            }
        }

        // 8. Results Screen at the end of the map
        if (resultsAlpha > 0.005f)
        {
            DrawResultsScreen(batch, skin, text, map, replay, sim, clockRate, width, height, uiScale, resultsAlpha);
        }
    }

    private static void DrawStrainGraph(SpriteBatch batch, float[] strains, float progress, int width, int height, float pfBottom, bool isPortrait, float uiScale, float alpha)
    {
        float graphW = (isPortrait ? 380f : 280f) * uiScale;
        float graphH = (isPortrait ? 36f : 30f) * uiScale;
        float gx = (width - graphW) * 0.5f;
        float gy = isPortrait ? pfBottom + 232f * uiScale : height - 104f * uiScale;
        float step = graphW / strains.Length;

        batch.DrawRect(new Vector2(gx - 4f * uiScale, gy - 4f * uiScale),
            new Vector2(graphW + 8f * uiScale, graphH + 6f * uiScale),
            new Vector4(0.06f, 0.08f, 0.12f, 0.55f * alpha));

        for (int i = 0; i < strains.Length; i++)
        {
            float barH = MathF.Max(2f * uiScale, strains[i] * graphH);
            float bx = gx + i * step;
            float by = gy + graphH - barH;
            bool played = (i + 0.5f) / strains.Length <= progress;
            Vector4 col = played
                ? new Vector4(0.38f, 0.85f, 1f, 0.88f * alpha)
                : new Vector4(0.45f, 0.52f, 0.65f, 0.42f * alpha);
            batch.DrawRect(new Vector2(bx, by), new Vector2(MathF.Max(1f, step * 0.85f), barH), col);
        }
    }

    private static void DrawLiveHitCounters(SpriteBatch batch, GlTextRenderer text, TimelineSample state, float leftX, float topY, float boxW, float gap, bool isPortrait, float uiScale, float alpha)
    {
        float h = (isPortrait ? 40f : 32f) * uiScale;
        float cy = topY + h * 0.5f;

        DrawCountPill(batch, text, leftX + (boxW + gap) * 0, cy, boxW, h, state.Count100, new Vector4(0.42f, 0.94f, 0.48f, alpha), isPortrait, uiScale, alpha);
        DrawCountPill(batch, text, leftX + (boxW + gap) * 1, cy, boxW, h, state.Count50, new Vector4(1f, 0.78f, 0.28f, alpha), isPortrait, uiScale, alpha);
        DrawCountPill(batch, text, leftX + (boxW + gap) * 2, cy, boxW, h, state.CountMiss, new Vector4(1f, 0.36f, 0.36f, alpha), isPortrait, uiScale, alpha);
    }

    private static void DrawCountPill(SpriteBatch batch, GlTextRenderer text, float x, float y, float w, float h, int val, Vector4 fg, bool isPortrait, float uiScale, float alpha)
    {
        batch.DrawRect(new Vector2(x, y - h * 0.5f), new Vector2(w, h), new Vector4(0.06f, 0.08f, 0.12f, 0.72f * alpha));
        batch.DrawRect(new Vector2(x, y - h * 0.5f), new Vector2(w, 3f * uiScale), fg);
        float fontSz = (isPortrait ? 24f : 19f) * uiScale;
        text.DrawNumericString(batch, val.ToString(CultureInfo.InvariantCulture), new Vector2(x + w * 0.5f, y + 1f * uiScale), fontSz, fg, centerX: true, bold: true);
    }

    private static void DrawHitErrorMeter(
        SpriteBatch batch,
        GlTextRenderer text,
        BeatmapDifficulty diff,
        SimulationResult sim,
        double timeMs,
        double clockRate,
        int width,
        int height,
        float pfBottom,
        bool isPortrait,
        float uiScale,
        float hudAlpha,
        float? overrideCy = null,
        string? urSuffix = null)
    {
        float cx = width * 0.5f;
        float cy = overrideCy ?? (isPortrait ? pfBottom + 180f * uiScale : height - 56f * uiScale);
        float halfW = (isPortrait ? 230f : 160f) * uiScale;
        float barH = (isPortrait ? 8f : 6f) * uiScale;

        double hw50 = Math.Max(diff.HitWindow50, 40.0);
        double hw100 = Math.Clamp(diff.HitWindow100, 1.0, hw50);
        double hw300 = Math.Clamp(diff.HitWindow300, 1.0, hw100);

        float frac100 = (float)(hw100 / hw50);
        float frac300 = (float)(hw300 / hw50);

        batch.DrawRect(new Vector2(cx - halfW, cy - barH * 0.5f), new Vector2(halfW * 2f, barH), new Vector4(0.85f, 0.55f, 0.2f, 0.45f * hudAlpha));
        batch.DrawRect(new Vector2(cx - halfW * frac100, cy - barH * 0.5f), new Vector2(halfW * frac100 * 2f, barH), new Vector4(0.3f, 0.85f, 0.4f, 0.55f * hudAlpha));
        batch.DrawRect(new Vector2(cx - halfW * frac300, cy - barH * 0.5f), new Vector2(halfW * frac300 * 2f, barH), new Vector4(0.3f, 0.85f, 1f, 0.65f * hudAlpha));
        batch.DrawRect(new Vector2(cx - 1f, cy - 10f * uiScale), new Vector2(2f, 20f * uiScale), new Vector4(1f, 1f, 1f, 0.85f * hudAlpha));

        const double fadeMs = 4500.0;
        var events = sim.Events;
        if (events.Count > 0)
        {
            double avgSum = 0.0;
            double avgW = 0.0;
            int lastIdx = UpperBoundEventTime(events, timeMs);
            for (int i = lastIdx; i >= 0; i--)
            {
                var ev = events[i];
                double age = timeMs - ev.Time;
                if (age > fadeMs) break;

                if (ev.Kind != JudgementKind.HitObject && ev.Kind != JudgementKind.SliderHead) continue;
                if (ev.HitObject is Slider && ev.Kind == JudgementKind.HitObject) continue;
                if (ev.Result == HitResult.Miss) continue;

                float xOff = (float)Math.Clamp(ev.HitErrorMs / hw50, -1.0, 1.0) * halfW;
                double w = 1.0 - age / fadeMs;
                float a = (float)w * 0.85f * hudAlpha;
                double absErr = Math.Abs(ev.HitErrorMs);
                Vector4 col = absErr <= hw300 ? new Vector4(0.35f, 0.9f, 1f, a) :
                              absErr <= hw100 ? new Vector4(0.4f, 0.95f, 0.45f, a) :
                              new Vector4(1f, 0.7f, 0.25f, a);
                batch.DrawRect(new Vector2(cx + xOff - 1.5f * uiScale, cy - 9f * uiScale), new Vector2(3f * uiScale, 18f * uiScale), col);

                avgSum += ev.HitErrorMs * w;
                avgW += w;
            }

            if (avgW > 0.001)
            {
                double meanErr = avgSum / avgW;
                float avgX = cx + (float)Math.Clamp(meanErr / hw50, -1.0, 1.0) * halfW;
                batch.DrawRect(new Vector2(avgX - 3f * uiScale, cy - 14f * uiScale), new Vector2(6f * uiScale, 4f * uiScale), new Vector4(1f, 1f, 1f, 0.9f * hudAlpha));
            }
        }

        if (sim.UnstableRate > 0.1)
        {
            string urText = Math.Abs(clockRate - 1.0) > 0.01
                ? string.Create(CultureInfo.InvariantCulture, $"UR {sim.UnstableRate:0} (cv {sim.ConvertedUnstableRate:0})")
                : string.Create(CultureInfo.InvariantCulture, $"UR {sim.UnstableRate:0}");
            if (!string.IsNullOrEmpty(urSuffix))
                urText = $"{urText}  ·  {urSuffix}";
            float urOffset = overrideCy.HasValue ? 24f * (width / 1080f) : (isPortrait ? 20f : 16f) * uiScale;
            float urFont = overrideCy.HasValue ? 18f * (width / 1080f) : (isPortrait ? 15f : 11f) * uiScale;
            text.DrawNumericString(batch, urText, new Vector2(cx, cy + urOffset), urFont, new Vector4(0.85f, 0.9f, 0.96f, 0.78f * hudAlpha), centerX: true);
        }
    }

    private static int UpperBoundEventTime(IReadOnlyList<JudgementEvent> events, double timeMs)
    {
        if (events.Count == 0 || timeMs < events[0].Time) return -1;
        int lo = 0, hi = events.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (events[mid].Time <= timeMs) lo = mid;
            else hi = mid - 1;
        }
        return lo;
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
        "RX" => skin.Get("selection-mod-relax"),
        "AP" => skin.Get("selection-mod-relax2"),
        "AT" => skin.Get("selection-mod-autoplay"),
        "CM" => skin.Get("selection-mod-cinema"),
        "TD" => skin.Get("selection-mod-touchdevice"),
        "V2" => skin.Get("selection-mod-scorev2"),
        _ => null
    };

    private KeySnapshot GetKeySnapshotAt(double timeMs)
    {
        if (_keyTimeline.Length == 0 || timeMs < _keyTimeline[0].Time)
            return default;

        int lo = 0, hi = _keyTimeline.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (_keyTimeline[mid].Time <= timeMs) lo = mid;
            else hi = mid - 1;
        }
        return _keyTimeline[lo];
    }

    private void DrawKeyOverlay(
        SpriteBatch batch,
        SkinResources skin,
        GlTextRenderer text,
        double timeMs,
        int width,
        int height,
        float pfBottom,
        bool isPortrait,
        float uiScale,
        float osuScale,
        float hudAlpha,
        float? overridePortraitCy = null,
        float? overridePortraitBoxSize = null)
    {
        KeySnapshot snap = GetKeySnapshotAt(timeMs);

        var keyTex = skin.Get("inputoverlay-key");
        var bgTex = skin.Get("inputoverlay-background");
        bool useSkinKeys = keyTex != null && (keyTex.Width > 4 || keyTex.Height > 4);

        Vector4 kCol = new(0.95f, 0.85f, 0.45f, hudAlpha);
        Vector4 mCol = new(0.95f, 0.55f, 0.85f, hudAlpha);
        Vector4 white = new(1, 1, 1, hudAlpha);

        if (useSkinKeys)
        {
            if (isPortrait)
            {
                float s = width / 1080f;
                float koScale = overridePortraitBoxSize.HasValue
                    ? overridePortraitBoxSize.Value / MathF.Max(1f, MathF.Max(keyTex!.LogicalWidth, keyTex.LogicalHeight))
                    : osuScale * 0.92f;
                float slotStep = overridePortraitBoxSize.HasValue
                    ? overridePortraitBoxSize.Value + 12f * s
                    : 56f * koScale;
                float keyW = keyTex!.LogicalWidth * koScale;
                float keyH = keyTex.LogicalHeight * koScale;
                float startX = width * 0.5f - slotStep * 1.5f;
                float cy = overridePortraitCy ?? (pfBottom + 96f * uiScale);
                Vector4 textCol = skin.Data.Config.InputOverlayText?.ToVector4(hudAlpha) ?? white;

                DrawSkinKeySlot(batch, text, keyTex, startX + 0 * slotStep, cy, keyW, keyH, "K1", snap.K1, snap.K1Down, kCol, textCol, white, uiScale);
                DrawSkinKeySlot(batch, text, keyTex, startX + 1 * slotStep, cy, keyW, keyH, "K2", snap.K2, snap.K2Down, kCol, textCol, white, uiScale);
                DrawSkinKeySlot(batch, text, keyTex, startX + 2 * slotStep, cy, keyW, keyH, "M1", snap.M1, snap.M1Down, mCol, textCol, white, uiScale);
                DrawSkinKeySlot(batch, text, keyTex, startX + 3 * slotStep, cy, keyW, keyH, "M2", snap.M2, snap.M2Down, mCol, textCol, white, uiScale);
                return;
            }

            float topY = height * 0.5f - 64f * osuScale;
            float vSlotStep = 47f * osuScale;
            float cx = width - 24f * osuScale;

            if (bgTex != null && (bgTex.Width > 4 || bgTex.Height > 4))
            {
                float bgW = bgTex.LogicalWidth * osuScale;
                float bgH = bgTex.LogicalHeight * osuScale;
                batch.Draw(bgTex, new Vector2(width - bgH * 0.5f, topY + bgW * 0.5f), new Vector2(bgW, bgH), white, MathF.PI * 0.5f);
            }

            float vKeyW = keyTex!.LogicalWidth * osuScale;
            float vKeyH = keyTex.LogicalHeight * osuScale;
            Vector4 vTextCol = skin.Data.Config.InputOverlayText?.ToVector4(hudAlpha) ?? white;

            DrawSkinKeySlot(batch, text, keyTex, cx, topY + 24f * osuScale + 0 * vSlotStep, vKeyW, vKeyH, "K1", snap.K1, snap.K1Down, kCol, vTextCol, white, uiScale);
            DrawSkinKeySlot(batch, text, keyTex, cx, topY + 24f * osuScale + 1 * vSlotStep, vKeyW, vKeyH, "K2", snap.K2, snap.K2Down, kCol, vTextCol, white, uiScale);
            DrawSkinKeySlot(batch, text, keyTex, cx, topY + 24f * osuScale + 2 * vSlotStep, vKeyW, vKeyH, "M1", snap.M1, snap.M1Down, mCol, vTextCol, white, uiScale);
            DrawSkinKeySlot(batch, text, keyTex, cx, topY + 24f * osuScale + 3 * vSlotStep, vKeyW, vKeyH, "M2", snap.M2, snap.M2Down, mCol, vTextCol, white, uiScale);
            return;
        }

        if (isPortrait)
        {
            float s = width / 1080f;
            float pBoxSize = overridePortraitBoxSize ?? (52f * uiScale);
            float pGap = overridePortraitBoxSize.HasValue ? 12f * s : 10f * uiScale;
            float totalW = 4 * pBoxSize + 3 * pGap;
            float startX = (width - totalW) * 0.5f;
            float py = overridePortraitCy.HasValue
                ? overridePortraitCy.Value - pBoxSize * 0.5f
                : pfBottom + 70f * uiScale;
            DrawFallbackKeySlot(batch, text, startX + (pBoxSize + pGap) * 0, py, pBoxSize, "K1", snap.K1, snap.K1Down, kCol, uiScale, hudAlpha);
            DrawFallbackKeySlot(batch, text, startX + (pBoxSize + pGap) * 1, py, pBoxSize, "K2", snap.K2, snap.K2Down, kCol, uiScale, hudAlpha);
            DrawFallbackKeySlot(batch, text, startX + (pBoxSize + pGap) * 2, py, pBoxSize, "M1", snap.M1, snap.M1Down, mCol, uiScale, hudAlpha);
            DrawFallbackKeySlot(batch, text, startX + (pBoxSize + pGap) * 3, py, pBoxSize, "M2", snap.M2, snap.M2Down, mCol, uiScale, hudAlpha);
            return;
        }

        float boxSize = 46f * uiScale;
        float gap = 6f * uiScale;
        float x = width - boxSize - 16f * uiScale;
        float y = height * 0.5f - (4 * (boxSize + gap)) * 0.5f;

        DrawFallbackKeySlot(batch, text, x, y, boxSize, "K1", snap.K1, snap.K1Down, kCol, uiScale, hudAlpha);
        DrawFallbackKeySlot(batch, text, x, y + (boxSize + gap) * 1, boxSize, "K2", snap.K2, snap.K2Down, kCol, uiScale, hudAlpha);
        DrawFallbackKeySlot(batch, text, x, y + (boxSize + gap) * 2, boxSize, "M1", snap.M1, snap.M1Down, mCol, uiScale, hudAlpha);
        DrawFallbackKeySlot(batch, text, x, y + (boxSize + gap) * 3, boxSize, "M2", snap.M2, snap.M2Down, mCol, uiScale, hudAlpha);
    }

    private static void DrawSkinKeySlot(
        SpriteBatch batch, GlTextRenderer text, GlTexture keyTex,
        float cx, float cy, float keyW, float keyH,
        string label, int count, bool down, Vector4 activeCol, Vector4 textCol, Vector4 neutralCol, float uiScale)
    {
        float pressScale = down ? 0.82f : 1.0f;
        Vector4 tint = down ? activeCol : neutralCol;
        batch.Draw(keyTex, new Vector2(cx, cy), new Vector2(keyW * pressScale, keyH * pressScale), tint);

        if (count > 0)
            text.DrawNumericString(batch, count.ToString(CultureInfo.InvariantCulture), new Vector2(cx, cy), 14f * uiScale * pressScale, textCol, centerX: true, bold: true, shadow: false);
        else
            text.DrawText(batch, label, new Vector2(cx, cy), 14f * uiScale * pressScale, textCol, centerX: true, bold: true, shadow: false);
    }

    private static void DrawFallbackKeySlot(
        SpriteBatch batch, GlTextRenderer text,
        float x, float y, float boxSize,
        string label, int count, bool down, Vector4 activeCol, float uiScale, float hudAlpha)
    {
        var bg = down ? activeCol with { W = 0.85f * hudAlpha } : new Vector4(0.08f, 0.1f, 0.14f, 0.72f * hudAlpha);
        batch.DrawRect(new Vector2(x, y), new Vector2(boxSize, boxSize), bg);
        var border = down ? new Vector4(1, 1, 1, hudAlpha) : new Vector4(1, 1, 1, 0.35f * hudAlpha);
        batch.DrawRect(new Vector2(x, y), new Vector2(boxSize, 1.5f), border);
        batch.DrawRect(new Vector2(x, y + boxSize - 1.5f), new Vector2(boxSize, 1.5f), border);

        string display = count > 0 ? count.ToString(CultureInfo.InvariantCulture) : label;
        text.DrawNumericString(batch, display, new Vector2(x + boxSize * 0.5f, y + boxSize * 0.5f), 15f * uiScale, new Vector4(1, 1, 1, hudAlpha), centerX: true, bold: true);
    }

    private static void DrawResultsScreen(
        SpriteBatch batch,
        SkinResources skin,
        GlTextRenderer text,
        Beatmap map,
        Replay replay,
        SimulationResult sim,
        double clockRate,
        int width,
        int height,
        float uiScale,
        float alpha)
    {
        float panelW = 820f * uiScale;
        float panelH = 460f * uiScale;
        float px = (width - panelW) * 0.5f;
        float py = (height - panelH) * 0.5f;

        batch.DrawRect(new Vector2(0, 0), new Vector2(width, height), new Vector4(0f, 0f, 0f, 0.52f * alpha));
        batch.DrawRect(new Vector2(px, py), new Vector2(panelW, panelH), new Vector4(0.09f, 0.11f, 0.15f, 0.94f * alpha));
        batch.DrawRect(new Vector2(px, py), new Vector2(panelW, 4f * uiScale), new Vector4(0.4f, 0.82f, 1f, alpha));

        Vector4 white = new(1, 1, 1, alpha);
        Vector4 muted = new(0.75f, 0.82f, 0.9f, alpha);

        text.DrawText(batch, map.DisplayTitle, new Vector2(px + 28f * uiScale, py + 34f * uiScale), 24f * uiScale, white, bold: true);
        text.DrawText(batch, L10n.ResultsPlayedBy(replay.PlayerName, replay.Mods.ToShortString()),
            new Vector2(px + 28f * uiScale, py + 66f * uiScale), 16f * uiScale, muted);

        // Skin ranking sprite or styled letter badge
        string rankTexKey = sim.Grade switch
        {
            RankGrade.SSPlus => "ranking-XH",
            RankGrade.SS => "ranking-X",
            RankGrade.SPlus => "ranking-SH",
            RankGrade.S => "ranking-S",
            RankGrade.A => "ranking-A",
            RankGrade.B => "ranking-B",
            RankGrade.C => "ranking-C",
            _ => "ranking-D"
        };
        var rankTex = skin.Get(rankTexKey);
        Vector2 rankCenter = new(px + panelW - 140f * uiScale, py + 215f * uiScale);
        if (rankTex != null && (rankTex.Width > 4 || rankTex.Height > 4))
        {
            float maxDim = 210f * uiScale;
            float fit = MathF.Min(maxDim / MathF.Max(1f, rankTex.LogicalWidth), maxDim / MathF.Max(1f, rankTex.LogicalHeight));
            float rw = rankTex.LogicalWidth * fit;
            float rh = rankTex.LogicalHeight * fit;
            batch.Draw(rankTex, rankCenter, new Vector2(rw, rh), white);
        }
        else
        {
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
            text.DrawText(batch, gradeStr, rankCenter, 88f * uiScale, gradeCol, centerX: true, bold: true);
        }

        // Stats grid
        float col1 = px + 34f * uiScale;
        float col2 = px + 300f * uiScale;
        float sy = py + 124f * uiScale;
        float row = 44f * uiScale;

        text.DrawText(batch, string.Create(CultureInfo.InvariantCulture, $"{L10n.ResultsScore}:  {sim.TotalScore:N0}"), new Vector2(col1, sy), 24f * uiScale, white, bold: true);
        text.DrawText(batch, string.Create(CultureInfo.InvariantCulture, $"300:  {sim.Count300}"), new Vector2(col1, sy + row), 22f * uiScale, new Vector4(0.45f, 0.9f, 1f, alpha), bold: true);
        text.DrawText(batch, string.Create(CultureInfo.InvariantCulture, $"100:  {sim.Count100}"), new Vector2(col2, sy + row), 22f * uiScale, new Vector4(0.45f, 0.95f, 0.5f, alpha), bold: true);
        text.DrawText(batch, string.Create(CultureInfo.InvariantCulture, $"50:   {sim.Count50}"), new Vector2(col1, sy + row * 2), 22f * uiScale, new Vector4(1f, 0.78f, 0.3f, alpha), bold: true);
        text.DrawText(batch, string.Create(CultureInfo.InvariantCulture, $"{L10n.ResultsMiss}: {sim.CountMiss}"), new Vector2(col2, sy + row * 2), 22f * uiScale, new Vector4(1f, 0.38f, 0.38f, alpha), bold: true);
        text.DrawText(batch, string.Create(CultureInfo.InvariantCulture, $"{L10n.ResultsMaxCombo}:  {sim.MaxCombo}x"), new Vector2(col1, sy + row * 3), 22f * uiScale, white, bold: true);
        text.DrawText(batch, string.Create(CultureInfo.InvariantCulture, $"{L10n.ResultsAccuracy}:  {sim.Accuracy:0.00}%"), new Vector2(col2, sy + row * 3), 22f * uiScale, white, bold: true);

        string urLine = Math.Abs(clockRate - 1.0) > 0.01
            ? string.Create(CultureInfo.InvariantCulture, $"{L10n.ResultsUnstableRate}:  {sim.UnstableRate:0.00}  (cv. {sim.ConvertedUnstableRate:0.00})")
            : string.Create(CultureInfo.InvariantCulture, $"{L10n.ResultsUnstableRate}:  {sim.UnstableRate:0.00}");
        text.DrawText(batch, urLine, new Vector2(col1, sy + row * 4.0f), 19f * uiScale, muted, bold: true);

        text.DrawText(batch, string.Create(CultureInfo.InvariantCulture, $"{L10n.ResultsPerformance}: {sim.TotalPp:0.0} pp  ({sim.StarRating:0.00}*)"),
            new Vector2(col1, sy + row * 5.05f), 26f * uiScale, new Vector4(0.55f, 0.88f, 1f, alpha), bold: true);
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

    private void DrawPortraitHud(
        SpriteBatch batch,
        SkinResources skin,
        GlTextRenderer text,
        Beatmap map,
        Replay replay,
        BeatmapDifficulty diff,
        SimulationResult sim,
        AppSettings settings,
        TimelineSample state,
        double beatmapTimeMs,
        double clockRate,
        double startTimeMs,
        double endTimeMs,
        int width,
        int height,
        float pfTop,
        float pfBottom,
        float uiScale,
        float osuScale,
        float hudAlpha,
        GlTexture? bgTexture)
    {
        float s = width / 1080f;
        float padY = MathF.Round(40f * s);
        float bandBottom = pfBottom + padY;

        double span = Math.Max(1.0, endTimeMs - startTimeMs);
        float songProgress = (float)Math.Clamp((beatmapTimeMs - startTimeMs) / span, 0.0, 1.0);
        double elapsedSec = Math.Max(0.0, (beatmapTimeMs - startTimeMs) / 1000.0) / Math.Max(0.01, clockRate);
        double totalSec = Math.Max(0.0, span / 1000.0) / Math.Max(0.01, clockRate);

        // 1. Top Card (positioned below TikTok/Shorts top UI safe margin y=208*s, above playfield band)
        float cardX = 40f * s;
        float cardW = width - 80f * s;
        float cardY = MathF.Min(208f * s, MathF.Max(24f * s, pfTop - padY - 276f * s));
        float cardH = 248f * s;

        batch.DrawRect(new Vector2(cardX, cardY), new Vector2(cardW, cardH),
            new Vector4(0.055f, 0.075f, 0.125f, 0.86f * hudAlpha));
        Vector4 cardBorder = new(0.62f, 0.76f, 1f, 0.16f * hudAlpha);
        batch.DrawRect(new Vector2(cardX, cardY), new Vector2(cardW, 1.5f), cardBorder);
        batch.DrawRect(new Vector2(cardX, cardY + cardH - 1.5f), new Vector2(cardW, 1.5f), cardBorder);
        batch.DrawRect(new Vector2(cardX, cardY), new Vector2(1.5f, cardH), cardBorder);
        batch.DrawRect(new Vector2(cardX + cardW - 1.5f, cardY), new Vector2(1.5f, cardH), cardBorder);

        if (settings.ShowHpBar)
        {
            using var element = batch.Element(settings.Hud, "HpBar", width, height);
            double shownHp = Math.Clamp(_displayedHp, 0.0, 1.0);
            float hpH = 6f * s;
            batch.DrawRect(new Vector2(cardX, cardY), new Vector2(cardW, hpH),
                new Vector4(0.10f, 0.12f, 0.18f, 0.90f * hudAlpha));
            Vector4 hpCol = shownHp > 0.5
                ? new Vector4(0.28f, 0.88f, 0.62f, 0.96f * hudAlpha)
                : shownHp > 0.25
                    ? new Vector4(0.96f, 0.74f, 0.26f, 0.96f * hudAlpha)
                    : new Vector4(0.98f, 0.32f, 0.36f, 0.96f * hudAlpha);
            batch.DrawRect(new Vector2(cardX, cardY), new Vector2(cardW * (float)shownHp, hpH), hpCol);
        }

        using (batch.Element(settings.Hud, "PlayerName", width, height))
        {
            float covSz = 84f * s;
            float covX = cardX + 20f * s;
            float covY = cardY + 22f * s;
            if (bgTexture != null && bgTexture.Width > 0 && bgTexture.Height > 0)
            {
                float texAspect = (float)bgTexture.Width / bgTexture.Height;
                float uvX0 = 0f, uvY0 = 0f, uvX1 = 1f, uvY1 = 1f;
                if (texAspect > 1f)
                {
                    float uvW = 1f / texAspect;
                    uvX0 = (1f - uvW) * 0.5f;
                    uvX1 = 1f - uvX0;
                }
                else if (texAspect < 1f)
                {
                    float uvH = texAspect;
                    uvY0 = (1f - uvH) * 0.5f;
                    uvY1 = 1f - uvY0;
                }
                batch.DrawSubRect(bgTexture, new Vector2(covX, covY), new Vector2(covSz, covSz),
                    new Vector2(uvX0, uvY0), new Vector2(uvX1, uvY1), new Vector4(1f, 1f, 1f, hudAlpha));
            }
            else
            {
                batch.DrawRect(new Vector2(covX, covY), new Vector2(covSz, covSz),
                    new Vector4(0.11f, 0.15f, 0.24f, 0.92f * hudAlpha));
        }
        Vector4 covBorder = new(0.72f, 0.84f, 1f, 0.22f * hudAlpha);
        batch.DrawRect(new Vector2(covX, covY), new Vector2(covSz, 1.5f), covBorder);
        batch.DrawRect(new Vector2(covX, covY + covSz - 1.5f), new Vector2(covSz, 1.5f), covBorder);
        batch.DrawRect(new Vector2(covX, covY), new Vector2(1.5f, covSz), covBorder);
        batch.DrawRect(new Vector2(covX + covSz - 1.5f, covY), new Vector2(1.5f, covSz), covBorder);

        float metaX = covX + covSz + 18f * s;
        string fullTitle = map.DisplayTitle;
        if (fullTitle.Length > 58)
            fullTitle = fullTitle[..55] + "...";
        text.DrawText(batch, fullTitle, new Vector2(metaX, covY + 26f * s), 27f * s,
            new Vector4(0.96f, 0.97f, 1f, hudAlpha), bold: true);

        var modIcons = replay.Mods.ToModIcons();
        string modsStr = modIcons.Count > 0 ? string.Join("", modIcons) : "NM";
        string subMeta = settings.ShowPlayerName
            ? string.Create(CultureInfo.InvariantCulture, $"{replay.PlayerName}  ·  ★ {sim.StarRating:0.00}  ·  {modsStr}")
            : string.Create(CultureInfo.InvariantCulture, $"★ {sim.StarRating:0.00}  ·  {modsStr}");
        text.DrawText(batch, subMeta, new Vector2(metaX, covY + 60f * s), 21f * s,
            new Vector4(0.74f, 0.81f, 0.90f, 0.92f * hudAlpha));

        }

        float tilePad = 20f * s;
        float tileGap = 14f * s;
        float tileW = (cardW - tilePad * 2f - tileGap * 2f) / 3f;
        float tileH = 104f * s;
        float tileY = cardY + 124f * s;
        Vector4 tileBg = new(0.085f, 0.115f, 0.175f, 0.92f * hudAlpha);
        Vector4 tileBorder = new(1f, 1f, 1f, 0.08f * hudAlpha);
        Vector4 labelCol = new(0.58f, 0.65f, 0.78f, 0.92f * hudAlpha);

        for (int i = 0; i < 3; i++)
        {
            using var tile = batch.Element(settings.Hud, i switch { 0 => "LivePp", 1 => "Accuracy", _ => "Combo" }, width, height);
            float tx = cardX + tilePad + i * (tileW + tileGap);
            batch.DrawRect(new Vector2(tx, tileY), new Vector2(tileW, tileH), tileBg);
            batch.DrawRect(new Vector2(tx, tileY), new Vector2(tileW, 1.5f), tileBorder);
            batch.DrawRect(new Vector2(tx, tileY + tileH - 1.5f), new Vector2(tileW, 1.5f), tileBorder);
            batch.DrawRect(new Vector2(tx, tileY), new Vector2(1.5f, tileH), tileBorder);
            batch.DrawRect(new Vector2(tx + tileW - 1.5f, tileY), new Vector2(1.5f, tileH), tileBorder);
        }

        float t1X = cardX + tilePad;
        float t2X = t1X + tileW + tileGap;
        float t3X = t2X + tileW + tileGap;

        if (settings.ShowLivePp)
        {
            using var element = batch.Element(settings.Hud, "LivePp", width, height);
            text.DrawText(batch, "PP", new Vector2(t1X + 20f * s, tileY + 24f * s), 18f * s, labelCol, bold: true);
            string ppStr = string.Create(CultureInfo.InvariantCulture, $"{Math.Max(0.0, _displayedPp):0} pp");
            text.DrawNumericString(batch, ppStr, new Vector2(t1X + 20f * s, tileY + 66f * s), 40f * s,
                new Vector4(0.35f, 0.84f, 1f, hudAlpha), bold: true);
        }

        if (settings.ShowAccuracy)
        {
            using var element = batch.Element(settings.Hud, "Accuracy", width, height);
            text.DrawText(batch, "ACC", new Vector2(t2X + 20f * s, tileY + 24f * s), 18f * s, labelCol, bold: true);
            string accStr = string.Create(CultureInfo.InvariantCulture, $"{state.Accuracy:0.00}%");
            text.DrawNumericString(batch, accStr, new Vector2(t2X + 20f * s, tileY + 66f * s), 40f * s,
                new Vector4(0.35f, 0.92f, 0.56f, hudAlpha), bold: true);
        }

        if (settings.ShowCombo)
        {
            using var element = batch.Element(settings.Hud, "Combo", width, height);
            text.DrawText(batch, "COMBO", new Vector2(t3X + 20f * s, tileY + 24f * s), 18f * s, labelCol, bold: true);
            string comboStr = string.Create(CultureInfo.InvariantCulture, $"{state.Combo}x");
            text.DrawNumericString(batch, comboStr, new Vector2(t3X + 20f * s, tileY + 66f * s), 40f * s,
                new Vector4(1f, 0.44f, 0.70f, hudAlpha), bold: true);
        }

        if (settings.ShowProgressBar)
        {
            using var element = batch.Element(settings.Hud, "ProgressBar", width, height);
            float barH = 6f * s;
            float barY = bandBottom - barH;
            batch.DrawRect(new Vector2(0f, barY), new Vector2(width, barH),
                new Vector4(0.10f, 0.13f, 0.20f, 0.95f * hudAlpha));
            batch.DrawRect(new Vector2(0f, barY), new Vector2(width * songProgress, barH),
                new Vector4(0.36f, 0.80f, 1f, 0.98f * hudAlpha));
        }

        float nextY = bandBottom + 20f * s;

        if (settings.ShowKeyOverlay)
        {
            using var element = batch.Element(settings.Hud, "KeyOverlay", width, height);
            float keyCy = nextY + 34f * s;
            DrawKeyOverlay(batch, skin, text, beatmapTimeMs, width, height, pfBottom,
                true, uiScale, osuScale, hudAlpha,
                overridePortraitCy: keyCy, overridePortraitBoxSize: 68f * s);
            nextY += 84f * s;
        }

        if (settings.ShowHitCounters)
        {
            using var element = batch.Element(settings.Hud, "HitCounters", width, height);
            float pillW = 148f * s;
            float pillH = 40f * s;
            float pillGap = 14f * s;
            float totalW = pillW * 3f + pillGap * 2f;
            float startX = (width - totalW) * 0.5f;

            DrawLabeledCountPill(batch, text, startX + (pillW + pillGap) * 0, nextY, pillW, pillH,
                "100", state.Count100, new Vector4(0.38f, 0.92f, 0.52f, hudAlpha), s, hudAlpha);
            DrawLabeledCountPill(batch, text, startX + (pillW + pillGap) * 1, nextY, pillW, pillH,
                "50", state.Count50, new Vector4(1f, 0.78f, 0.28f, hudAlpha), s, hudAlpha);
            DrawLabeledCountPill(batch, text, startX + (pillW + pillGap) * 2, nextY, pillW, pillH,
                "MISS", state.CountMiss, new Vector4(1f, 0.36f, 0.40f, hudAlpha), s, hudAlpha);

            nextY += 72f * s;
        }

        if (settings.ShowHitError)
        {
            using var element = batch.Element(settings.Hud, "HitError", width, height);
            string timeSuffix = $"{FormatTime(elapsedSec)} / {FormatTime(totalSec)}";
            DrawHitErrorMeter(batch, text, diff, sim, beatmapTimeMs, clockRate, width, height,
                pfBottom, true, uiScale, hudAlpha,
                overrideCy: nextY, urSuffix: timeSuffix);
        }
    }

    private static void DrawLabeledCountPill(
        SpriteBatch batch,
        GlTextRenderer text,
        float x,
        float topY,
        float w,
        float h,
        string label,
        int val,
        Vector4 fg,
        float s,
        float alpha)
    {
        batch.DrawRect(new Vector2(x, topY), new Vector2(w, h), new Vector4(0.06f, 0.08f, 0.13f, 0.85f * alpha));
        batch.DrawRect(new Vector2(x, topY), new Vector2(w, 4f * s), fg);
        string caption = string.Create(CultureInfo.InvariantCulture, $"{label}: {val}");
        text.DrawText(batch, caption, new Vector2(x + w * 0.5f, topY + h * 0.5f + 2f * s), 20f * s, fg,
            centerX: true, bold: true);
    }

    private static string FormatTime(double sec)
    {
        int total = Math.Max(0, (int)Math.Floor(sec));
        return $"{total / 60}:{total % 60:D2}";
    }
}
