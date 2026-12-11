using System.Numerics;
using Silk.NET.OpenGL;
using OsuRender.App.Graphics;
using OsuRender.App.Hud;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Replays;
using OsuRender.Core.Settings;
using OsuRender.Core.Simulation;
using OsuRender.Core.Audio;

namespace OsuRender.App.Scene;

public sealed class PlayfieldScene : IDisposable
{
    private readonly GL _gl;
    private readonly SpriteBatch _batch;
    private readonly SliderRenderer _sliderRenderer;
    private readonly GlTextRenderer _textRenderer;
    private readonly HudRenderer _hud = new();

    private Beatmap? _map;
    private Replay? _replay;
    private BeatmapDifficulty? _diff;
    private SimulationResult? _sim;
    private SkinResources? _skin;
    private GlTexture? _bgTexture;
    private AppSettings _settings = new();

    public double StartTimeMs { get; private set; }
    public double EndTimeMs { get; private set; }
    public double ClockRate => _diff?.ClockRate ?? 1.0;

    public PlayfieldScene(GL gl, int initialWidth, int initialHeight)
    {
        _gl = gl;
        _batch = new SpriteBatch(gl);
        _sliderRenderer = new SliderRenderer(gl, initialWidth, initialHeight);
        _textRenderer = new GlTextRenderer(gl);
    }

    public void LoadSession(
        Beatmap map,
        Replay replay,
        BeatmapDifficulty diff,
        SimulationResult sim,
        SkinResources skin,
        AppSettings settings,
        double startTimeMs,
        double endTimeMs)
    {
        _map = map;
        _replay = replay;
        _diff = diff;
        _sim = sim;
        _skin = skin;
        _settings = settings;
        StartTimeMs = startTimeMs;
        EndTimeMs = endTimeMs;

        _sliderRenderer.ClearCache();
        _bgTexture?.Dispose();
        _bgTexture = null;

        if (!string.IsNullOrEmpty(map.BackgroundFilename))
        {
            string? bgPath = AudioMixer.FindFileCaseInsensitive(map.DirectoryPath, map.BackgroundFilename);
            if (bgPath != null)
                _bgTexture = GlTexture.TryFromImageFile(_gl, bgPath);
        }
    }

    public void Draw(double beatmapTimeMs, uint targetFbo, int width, int height)
    {
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, targetFbo);
        _gl.Viewport(0, 0, (uint)width, (uint)height);
        _gl.Disable(EnableCap.DepthTest);
        _gl.ClearColor(0.03f, 0.03f, 0.04f, 1f);
        _gl.Clear(ClearBufferMask.ColorBufferBit);

        if (_map == null || _replay == null || _diff == null || _sim == null || _skin == null)
            return;

        var screenProj = Matrix4x4.CreateOrthographicOffCenter(0, width, height, 0, -1f, 1f);
        _batch.Begin(screenProj);

        // 1. Background with dim (and break brightening)
        DrawBackground(beatmapTimeMs, width, height);
        _batch.Flush();

        // 2. Playfield projection (512x384 osu!pixels -> screen)
        float pfHeight = height * 0.80f;
        float pfWidth = pfHeight * (512f / 384f);
        float pfScale = pfHeight / 384f;
        float pfLeft = (width - pfWidth) * 0.5f;
        float pfTop = (height - pfHeight) * 0.5f + height * 0.015f;

        // Map osu!playfield coords directly to NDC via orthographic bounds
        float orthoLeft = -pfLeft / pfScale;
        float orthoRight = (width - pfLeft) / pfScale;
        float orthoTop = -pfTop / pfScale;
        float orthoBottom = (height - pfTop) / pfScale;
        var pfProj = Matrix4x4.CreateOrthographicOffCenter(orthoLeft, orthoRight, orthoBottom, orthoTop, -1f, 1f);

        _batch.Begin(pfProj);

        // 3. Draw hit objects back-to-front
        DrawHitObjects(beatmapTimeMs, pfProj, targetFbo, width, height);

        // 4. Draw judgement hit bursts (300/100/50/0)
        DrawJudgements(beatmapTimeMs);

        // 5. Draw cursor trail + cursor
        DrawCursor(beatmapTimeMs);

        _batch.Flush();

        // 6. Draw HUD in screen space
        _batch.Begin(screenProj);
        _hud.DrawHud(_batch, _skin, _textRenderer, _map, _replay, _sim, _settings,
            beatmapTimeMs, ClockRate, StartTimeMs, EndTimeMs, width, height);
        _batch.Flush();
    }

    private void DrawBackground(double beatmapTimeMs, int width, int height)
    {
        if (_bgTexture == null) return;

        float brightness = 1f - Math.Clamp(_settings.BackgroundDim, 0f, 1f);
        foreach (var bp in _map!.BreakPeriods)
        {
            if (beatmapTimeMs >= bp.StartTime && beatmapTimeMs <= bp.EndTime)
            {
                brightness = Math.Min(0.65f, brightness + 0.30f);
                break;
            }
        }
        // Fade out background slightly on results screen
        double mapEnd = _map.HitObjects.Count > 0 ? _map.HitObjects[^1].EndTime : 0;
        if (beatmapTimeMs > mapEnd + 1600.0)
            brightness = Math.Max(0.15f, brightness * 0.5f);

        if (brightness <= 0.01f) return;

        float texAspect = (float)_bgTexture.Width / _bgTexture.Height;
        float scrAspect = (float)width / height;
        float drawW, drawH;
        if (scrAspect > texAspect)
        {
            drawW = width;
            drawH = width / texAspect;
        }
        else
        {
            drawH = height;
            drawW = height * texAspect;
        }

        _batch.Draw(_bgTexture, new Vector2(width * 0.5f, height * 0.5f), new Vector2(drawW, drawH),
            new Vector4(brightness, brightness, brightness, 1f));
    }

    private void DrawHitObjects(double timeMs, Matrix4x4 pfProj, uint targetFbo, int width, int height)
    {
        var objects = _map!.HitObjects;
        var diff = _diff!;
        var sim = _sim!;
        var skin = _skin!;
        bool hidden = _replay!.Mods.HasFlag(Mods.Hidden);

        double preempt = diff.PreemptMs;
        double fadeIn = diff.FadeInMs;
        float radius = diff.CircleRadius;
        float diameter = radius * 2f;

        var comboColours = skin.Data.Config.ComboColours.Count > 0
            ? skin.Data.Config.ComboColours
            : _map.ComboColours;

        // Collect visible indices in chronological order, then draw in reverse
        int firstIdx = LowerBoundTime(objects, timeMs - 1000.0);
        // Also check long sliders/spinners that started earlier
        int scanBack = Math.Max(0, firstIdx - 32);

        var visible = new List<HitObject>(64);
        for (int i = scanBack; i < objects.Count; i++)
        {
            var obj = objects[i];
            if (obj.Time - preempt > timeMs) break;
            if (obj.EndTime + 500.0 < timeMs) continue;
            visible.Add(obj);
        }

        for (int i = visible.Count - 1; i >= 0; i--)
        {
            var obj = visible[i];
            var col = comboColours[obj.ComboColourIndex % comboColours.Count].ToVector4(1f);

            if (obj is HitCircle circle)
            {
                DrawHitCircle(circle, timeMs, preempt, fadeIn, radius, diameter, col, hidden);
            }
            else if (obj is Slider slider)
            {
                DrawSliderObject(slider, timeMs, preempt, fadeIn, radius, diameter, col, hidden, pfProj, targetFbo, width, height);
            }
            else if (obj is Spinner spinner)
            {
                DrawSpinnerObject(spinner, timeMs, preempt);
            }
        }
    }

    private void DrawHitCircle(
        HitCircle circle, double timeMs, double preempt, double fadeIn,
        float radius, float diameter, Vector4 comboCol, bool hidden)
    {
        Vector2 pos = circle.StackedPosition(_diff!.StackOffset);
        float alpha = ComputeAppearAlpha(circle.Time, timeMs, preempt, fadeIn);
        float scale = 1f;

        if (_sim!.ObjectJudgements.TryGetValue(circle, out var j))
        {
            if (timeMs >= j.Time)
            {
                double post = timeMs - j.Time;
                if (j.Result == HitResult.Miss)
                {
                    if (post > 160.0) return;
                    alpha *= (float)(1.0 - post / 160.0);
                    pos.Y += (float)(post * 0.15);
                }
                else
                {
                    if (post > 220.0) return;
                    float t = (float)(post / 220.0);
                    alpha *= 1f - t;
                    scale = 1f + 0.35f * t;
                }
            }
        }
        else if (timeMs > circle.Time + _diff.HitWindow50)
        {
            return;
        }

        if (hidden && timeMs >= circle.Time - preempt * 0.4)
        {
            double fadeStart = circle.Time - preempt * 0.4;
            double fadeEnd = circle.Time - preempt * 0.1;
            float hdAlpha = 1f - (float)Math.Clamp((timeMs - fadeStart) / Math.Max(1.0, fadeEnd - fadeStart), 0.0, 1.0);
            alpha *= hdAlpha;
        }

        if (alpha <= 0.005f) return;

        // Shake if clicked early
        pos.X += GetShakeOffset(circle, timeMs);

        DrawCircleSprites(pos, diameter * scale, comboCol, alpha, circle.ComboNumber);

        // Approach circle
        if (!hidden && timeMs <= circle.Time && (!_sim.ObjectJudgements.TryGetValue(circle, out var j2) || timeMs < j2.Time))
        {
            DrawApproachCircle(circle.Time, timeMs, preempt, pos, diameter, comboCol, alpha);
        }
    }

    private void DrawCircleSprites(Vector2 pos, float diameter, Vector4 comboCol, float alpha, int comboNumber)
    {
        var skin = _skin!;
        var hitcircle = skin.Get("hitcircle");
        var overlay = skin.Get("hitcircleoverlay");

        // osu! skin circle textures usually include transparent padding around the 128px (or 256px @2x) circle
        // Standard sizing: diameter * (tex.LogicalWidth / 118f)
        if (hitcircle != null)
        {
            float size = diameter * (hitcircle.LogicalWidth / 118f);
            _batch.Draw(hitcircle, pos, new Vector2(size), comboCol with { W = alpha });
        }

        bool overlayAbove = skin.Data.Config.HitCircleOverlayAboveNumber;
        if (!overlayAbove && overlay != null)
        {
            float size = diameter * (overlay.LogicalWidth / 118f);
            _batch.Draw(overlay, pos, new Vector2(size), new Vector4(1, 1, 1, alpha));
        }

        float numScale = (diameter / 118f) * 0.9f;
        skin.DrawCenteredNumber(_batch, skin.Data.Config.HitCirclePrefix, skin.Data.Config.HitCircleOverlap,
            comboNumber, pos, numScale, new Vector4(1, 1, 1, alpha));

        if (overlayAbove && overlay != null)
        {
            float size = diameter * (overlay.LogicalWidth / 118f);
            _batch.Draw(overlay, pos, new Vector2(size), new Vector4(1, 1, 1, alpha));
        }
    }

    private void DrawApproachCircle(double objTime, double timeMs, double preempt, Vector2 pos, float diameter, Vector4 comboCol, float alpha)
    {
        var app = _skin!.Get("approachcircle");
        if (app == null) return;
        float progress = (float)Math.Clamp((objTime - timeMs) / preempt, 0.0, 1.0);
        float appScale = 1f + 2.5f * progress;
        float size = diameter * appScale * (app.LogicalWidth / 118f);
        _batch.Draw(app, pos, new Vector2(size), comboCol with { W = alpha * 0.9f });
    }

    private void DrawSliderObject(
        Slider slider, double timeMs, double preempt, double fadeIn,
        float radius, float diameter, Vector4 comboCol, bool hidden,
        Matrix4x4 pfProj, uint targetFbo, int width, int height)
    {
        float alpha = ComputeAppearAlpha(slider.Time, timeMs, preempt, fadeIn);
        if (timeMs > slider.EndTime)
        {
            double post = timeMs - slider.EndTime;
            if (post > 240.0) return;
            alpha *= (float)(1.0 - post / 240.0);
        }
        if (alpha <= 0.005f) return;

        float bodyAlpha = alpha;
        if (hidden && timeMs > slider.Time - preempt * 0.4)
        {
            // osu!stable HD fades out slider body over its duration
            double hdStart = slider.Time - preempt * 0.4;
            double hdEnd = Math.Max(hdStart + 100.0, slider.EndTime);
            bodyAlpha *= 1f - (float)Math.Clamp((timeMs - hdStart) / (hdEnd - hdStart), 0.0, 1.0);
        }

        double snakeProgress = 1.0;
        if (_settings.SnakingSliders && timeMs < slider.Time)
        {
            double snakeStart = slider.Time - preempt;
            double snakeEnd = slider.Time - preempt * 0.45;
            snakeProgress = Math.Clamp((timeMs - snakeStart) / Math.Max(1.0, snakeEnd - snakeStart), 0.01, 1.0);
        }

        // Flush sprite batch before FBO switch for slider body
        if (bodyAlpha > 0.005f)
        {
            _batch.Flush();
            Vector4 trackCol = _skin!.Data.Config.SliderTrackOverride?.ToVector4(1f) ?? comboCol;
            Vector4 borderCol = _skin.Data.Config.SliderBorder.ToVector4(1f);
            _sliderRenderer.DrawSlider(slider, radius, _diff!.StackOffset, snakeProgress,
                pfProj, targetFbo, width, height, trackCol, borderCol, bodyAlpha);
        }

        // Draw ticks (only during active slider spans before they are hit)
        var tickTex = _skin!.Get("sliderscorepoint");
        if (tickTex != null && timeMs <= slider.EndTime)
        {
            Vector2 stackOff = new(slider.StackHeight * _diff!.StackOffset);
            foreach (var tick in slider.Ticks)
            {
                if (timeMs > tick.Time) continue;
                // Show ticks only for current/upcoming span
                double spanStart = slider.Time + tick.SpanIndex * slider.SpanDuration;
                if (timeMs < spanStart - preempt * 0.5) continue;
                float tickAppear = (float)Math.Clamp((timeMs - (slider.Time - preempt * 0.6)) / 150.0, 0.0, 1.0);
                float tickSz = radius * 0.35f;
                _batch.Draw(tickTex, tick.Position + stackOff, new Vector2(tickSz), new Vector4(1, 1, 1, bodyAlpha * tickAppear));
            }
        }

        // Draw reverse arrows at repeats
        var arrowTex = _skin.Get("reversearrow");
        if (arrowTex != null && slider.Repeats > 1 && timeMs < slider.EndTime)
        {
            double beatLen = slider.UninheritedTimingPoint?.BeatLength ?? 500.0;
            float beatPulse = 1f + 0.14f * (float)Math.Abs(Math.Sin(timeMs / Math.Max(100.0, beatLen) * Math.PI));
            Vector2 stackOff = new(slider.StackHeight * _diff!.StackOffset);

            for (int r = 1; r < slider.Repeats; r++)
            {
                double repTime = slider.Time + r * slider.SpanDuration;
                if (timeMs > repTime) continue;
                // Only show the next upcoming repeat at each end
                if (r > 1 && timeMs < slider.Time + (r - 2) * slider.SpanDuration) continue;

                bool atEnd = (r & 1) == 1;
                Vector2 pt = (atEnd ? slider.Path.PositionAt(1.0) : slider.Path.PositionAt(0.0)) + stackOff;
                Vector2 prevPt = (atEnd ? slider.Path.PositionAt(0.97) : slider.Path.PositionAt(0.03)) + stackOff;
                Vector2 tangent = prevPt - pt;
                float rot = tangent.LengthSquared() > 1e-4f ? MathF.Atan2(tangent.Y, tangent.X) : 0f;
                float sz = radius * 1.15f * beatPulse;
                _batch.Draw(arrowTex, pt, new Vector2(sz), new Vector4(1, 1, 1, bodyAlpha), rot);
            }
        }

        // Slider head circle (visible before slider start, or fade-out after start)
        if (timeMs <= slider.Time + 200.0)
        {
            float headAlpha = alpha;
            if (hidden && timeMs >= slider.Time - preempt * 0.4)
            {
                double fadeStart = slider.Time - preempt * 0.4;
                double fadeEnd = slider.Time - preempt * 0.1;
                headAlpha *= 1f - (float)Math.Clamp((timeMs - fadeStart) / Math.Max(1.0, fadeEnd - fadeStart), 0.0, 1.0);
            }
            if (timeMs > slider.Time)
            {
                headAlpha *= 1f - (float)Math.Clamp((timeMs - slider.Time) / 180.0, 0.0, 1.0);
            }
            if (headAlpha > 0.005f)
            {
                Vector2 headPos = slider.StackedPosition(_diff!.StackOffset);
                DrawCircleSprites(headPos, diameter, comboCol, headAlpha, slider.ComboNumber);
            }
        }

        if (!hidden && timeMs <= slider.Time)
        {
            DrawApproachCircle(slider.Time, timeMs, preempt, slider.StackedPosition(_diff!.StackOffset), diameter, comboCol, alpha);
        }

        // Slider ball & follow circle during active slider
        if (timeMs >= slider.Time && timeMs <= slider.EndTime)
        {
            Vector2 ballPos = slider.PositionAtTime(timeMs, _diff!.StackOffset);
            Vector2 aheadPos = slider.PositionAtTime(Math.Min(slider.EndTime, timeMs + 4.0), _diff.StackOffset);
            Vector2 dir = aheadPos - ballPos;
            float rot = dir.LengthSquared() > 1e-4f ? MathF.Atan2(dir.Y, dir.X) : 0f;

            var ballTex = _skin.GetAnimated("sliderb", timeMs - slider.Time) ?? _skin.Get("sliderb0");
            if (ballTex != null)
            {
                Vector4 ballTint = _skin.Data.Config.AllowSliderBallTint ? comboCol with { W = alpha } : new Vector4(1, 1, 1, alpha);
                _batch.Draw(ballTex, ballPos, new Vector2(diameter * 0.98f), ballTint, rot);
            }

            bool isTracked = IsSliderTrackedAt(slider, timeMs);
            var followTex = _skin.GetAnimated("sliderfollowcircle", timeMs - slider.Time) ?? _skin.Get("sliderfollowcircle");
            if (followTex != null && isTracked)
            {
                float followDiam = diameter * 2.25f;
                _batch.Draw(followTex, ballPos, new Vector2(followDiam), new Vector4(1, 1, 1, alpha * 0.92f));
            }
        }
    }

    private bool IsSliderTrackedAt(Slider slider, double timeMs)
    {
        if (!_sim!.SliderTrackingWindows.TryGetValue(slider, out var windows))
            return false;
        foreach (var (s, e) in windows)
        {
            if (timeMs >= s && timeMs <= e) return true;
        }
        return false;
    }

    private void DrawSpinnerObject(Spinner spinner, double timeMs, double preempt)
    {
        Vector2 center = new(256, 192);
        float alpha = ComputeAppearAlpha(spinner.Time, timeMs, preempt * 0.6, preempt * 0.3);
        if (timeMs > spinner.EndTime)
        {
            double post = timeMs - spinner.EndTime;
            if (post > 200.0) return;
            alpha *= (float)(1.0 - post / 200.0);
        }
        if (alpha <= 0.005f) return;

        float angle = 0f;
        if (_sim!.SpinnerStates.TryGetValue(spinner, out var samples) && samples.Count > 0)
        {
            for (int i = 0; i < samples.Count; i++)
            {
                if (samples[i].Time >= timeMs)
                {
                    angle = (float)samples[i].TotalAngle;
                    break;
                }
                angle = (float)samples[i].TotalAngle;
            }
        }

        var circleTex = _skin!.Get("spinner-circle");
        if (circleTex != null)
            _batch.Draw(circleTex, center, new Vector2(360f), new Vector4(1, 1, 1, alpha * 0.85f), angle);

        var appTex = _skin.Get("spinner-approachcircle");
        if (appTex != null && timeMs <= spinner.EndTime)
        {
            double dur = Math.Max(1.0, spinner.EndTime - spinner.Time);
            float t = 1f - (float)Math.Clamp((timeMs - spinner.Time) / dur, 0.0, 1.0);
            _batch.Draw(appTex, center, new Vector2(360f * t), new Vector4(1, 1, 1, alpha * 0.9f));
        }
    }

    private void DrawJudgements(double timeMs)
    {
        const double displayDuration = 550.0;
        var skin = _skin!;

        foreach (var ev in _sim!.Events)
        {
            if (ev.Time > timeMs) break;
            if (ev.Kind != JudgementKind.HitObject) continue;
            double age = timeMs - ev.Time;
            if (age > displayDuration) continue;

            string key = ev.Result switch
            {
                HitResult.Great => "hit300",
                HitResult.Ok => "hit100",
                HitResult.Meh => "hit50",
                _ => "hit0"
            };

            var frames = skin.GetFrames(key);
            if (frames == null || frames.Length == 0) continue;

            var tex = skin.GetAnimated(key, age, loop: false) ?? frames[0];
            if (tex.Width <= 4 && tex.Height <= 4) continue; // hidden procedural 300

            float t = (float)(age / displayDuration);
            float pop = age < 70.0 ? 0.85f + 0.3f * (float)(age / 70.0) : 1.15f - 0.15f * MathF.Min(1f, (float)((age - 70.0) / 100.0));
            float alpha = t > 0.6f ? 1f - (t - 0.6f) / 0.4f : 1f;

            float scale = (_diff!.CircleRadius / 36f) * 0.55f * pop;
            Vector2 pos = ev.Position;
            if (ev.Result == HitResult.Miss)
                pos.Y += t * 18f;

            _batch.Draw(tex, pos, new Vector2(tex.LogicalWidth * scale, tex.LogicalHeight * scale), new Vector4(1, 1, 1, alpha));
        }
    }

    private void DrawCursor(double timeMs)
    {
        var frames = _replay!.Frames;
        if (frames.Count == 0) return;

        var (pos, keys) = SampleReplayAt(frames, timeMs);
        float cSize = 38f * _settings.CursorSize;
        bool anyHeld = (keys & (ReplayKeys.M1 | ReplayKeys.M2 | ReplayKeys.K1 | ReplayKeys.K2)) != 0;
        float expand = (_skin!.Data.Config.CursorExpand && anyHeld) ? 1.28f : 1.0f;

        // Cursor trail
        var trailTex = _skin.Get("cursortrail");
        if (trailTex != null && _settings.CursorTrailLength > 0.01f)
        {
            double trailSpanMs = 180.0 * _settings.CursorTrailLength;
            const int steps = 22;
            for (int s = steps; s >= 1; s--)
            {
                double dt = (s / (double)steps) * trailSpanMs;
                var (tPos, _) = SampleReplayAt(frames, timeMs - dt);
                float frac = 1f - (float)(s / (double)(steps + 1));
                float a = frac * frac * 0.55f;
                float sz = cSize * (0.45f + 0.45f * frac);
                _batch.Draw(trailTex, tPos, new Vector2(sz), new Vector4(1, 1, 1, a), additive: true);
            }
        }

        var cursorTex = _skin.Get("cursor");
        if (cursorTex != null)
        {
            float rot = _skin.Data.Config.CursorRotate ? (float)(timeMs * 0.0012) : 0f;
            float sz = cSize * expand * (cursorTex.LogicalWidth / 64f);
            _batch.Draw(cursorTex, pos, new Vector2(sz), Vector4.One, rot);
        }

        var midTex = _skin.Get("cursormiddle");
        if (midTex != null)
        {
            float sz = cSize * 0.35f * (midTex.LogicalWidth / 16f);
            _batch.Draw(midTex, pos, new Vector2(sz), Vector4.One);
        }
    }

    private static (Vector2 Pos, ReplayKeys Keys) SampleReplayAt(List<ReplayFrame> frames, double timeMs)
    {
        if (timeMs <= frames[0].Time)
            return (new Vector2(frames[0].X, frames[0].Y), frames[0].Keys);
        if (timeMs >= frames[^1].Time)
            return (new Vector2(frames[^1].X, frames[^1].Y), frames[^1].Keys);

        int lo = 0, hi = frames.Count - 1;
        while (lo < hi - 1)
        {
            int mid = (lo + hi) >> 1;
            if (frames[mid].Time <= timeMs) lo = mid;
            else hi = mid;
        }

        var f0 = frames[lo];
        var f1 = frames[hi];
        double dt = f1.Time - f0.Time;
        float t = dt > 1e-5 ? (float)Math.Clamp((timeMs - f0.Time) / dt, 0.0, 1.0) : 0f;
        return (Vector2.Lerp(new Vector2(f0.X, f0.Y), new Vector2(f1.X, f1.Y), t), f0.Keys);
    }

    private float GetShakeOffset(HitObject obj, double timeMs)
    {
        foreach (var sh in _sim!.Shakes)
        {
            if (ReferenceEquals(sh.HitObject, obj) && timeMs >= sh.Time && timeMs <= sh.Time + 150.0)
            {
                double t = (timeMs - sh.Time) / 150.0;
                return MathF.Sin((float)(t * Math.PI * 6)) * 5f * (1f - (float)t);
            }
        }
        return 0f;
    }

    private static float ComputeAppearAlpha(double objTime, double timeMs, double preempt, double fadeIn)
    {
        double start = objTime - preempt;
        if (timeMs < start) return 0f;
        if (fadeIn <= 1.0) return 1f;
        return (float)Math.Clamp((timeMs - start) / fadeIn, 0.0, 1.0);
    }

    private static int LowerBoundTime(List<HitObject> objects, double targetTime)
    {
        int lo = 0, hi = objects.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (objects[mid].Time < targetTime) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    public void Dispose()
    {
        _bgTexture?.Dispose();
        _textRenderer.Dispose();
        _sliderRenderer.Dispose();
        _batch.Dispose();
    }
}
