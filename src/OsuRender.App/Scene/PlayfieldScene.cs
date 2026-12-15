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
    private readonly record struct PendingApproach(double ObjTime, Vector2 Pos, float Diameter, Vector4 Color, float Alpha);

    private readonly GL _gl;
    private readonly SpriteBatch _batch;
    private readonly SliderRenderer _sliderRenderer;
    private readonly GlTextRenderer _textRenderer;
    private readonly HudRenderer _hud = new();

    private readonly GlShader _flShader;
    private readonly GlShader _bgBlurShader;
    private readonly uint _flVao;
    private readonly uint _flVbo;
    private bool _disposed;

    private const string FlVert = """
        #version 330 core
        layout(location = 0) in vec2 aPos;
        layout(location = 1) in vec2 aUv;
        out vec2 vUv;
        void main() {
            vUv = aUv;
            gl_Position = vec4(aPos, 0.0, 1.0);
        }
        """;

    private const string FlFrag = """
        #version 330 core
        in vec2 vUv;
        uniform vec2 uResolution;
        uniform vec2 uCursorPx;
        uniform float uRadiusPx;
        uniform float uEdgeDarkness;
        uniform float uInnerDarkness;
        out vec4 FragColor;
        void main() {
            vec2 fragPx = vUv * uResolution;
            float d = distance(fragPx, uCursorPx);
            float innerA = smoothstep(uRadiusPx * 0.45, uRadiusPx, d);
            float outerA = smoothstep(uRadiusPx * 0.85, uRadiusPx * 1.15, d);
            float a = mix(uInnerDarkness, uEdgeDarkness, clamp(innerA * 0.65 + outerA * 0.35, 0.0, 1.0));
            FragColor = vec4(0.0, 0.0, 0.0, a);
        }
        """;

    private const string BgBlurFrag = """
        #version 330 core
        in vec2 vUv;
        uniform sampler2D uTex;
        uniform float uTexAspect;
        uniform float uScrAspect;
        uniform float uBrightness;
        uniform vec2 uBlurRadius;
        out vec4 FragColor;

        vec3 sampleClamped(vec2 uv) {
            return texture(uTex, clamp(uv, vec2(0.002), vec2(0.998))).rgb;
        }

        void main() {
            float sx = vUv.x;
            float sy = 1.0 - vUv.y;
            float scaleX = uScrAspect < uTexAspect ? uScrAspect / uTexAspect : 1.0;
            float scaleY = uScrAspect > uTexAspect ? uTexAspect / uScrAspect : 1.0;
            vec2 baseUv = vec2(0.5 + (sx - 0.5) * scaleX, 0.5 + (sy - 0.5) * scaleY);

            vec3 col = sampleClamped(baseUv) * 0.16;
            col += sampleClamped(baseUv + vec2(-0.45, -0.45) * uBlurRadius) * 0.10;
            col += sampleClamped(baseUv + vec2( 0.45, -0.45) * uBlurRadius) * 0.10;
            col += sampleClamped(baseUv + vec2(-0.45,  0.45) * uBlurRadius) * 0.10;
            col += sampleClamped(baseUv + vec2( 0.45,  0.45) * uBlurRadius) * 0.10;

            col += sampleClamped(baseUv + vec2( 1.00,  0.00) * uBlurRadius) * 0.055;
            col += sampleClamped(baseUv + vec2(-1.00,  0.00) * uBlurRadius) * 0.055;
            col += sampleClamped(baseUv + vec2( 0.00,  1.00) * uBlurRadius) * 0.055;
            col += sampleClamped(baseUv + vec2( 0.00, -1.00) * uBlurRadius) * 0.055;
            col += sampleClamped(baseUv + vec2( 0.71,  0.71) * uBlurRadius) * 0.055;
            col += sampleClamped(baseUv + vec2(-0.71,  0.71) * uBlurRadius) * 0.055;
            col += sampleClamped(baseUv + vec2( 0.71, -0.71) * uBlurRadius) * 0.055;
            col += sampleClamped(baseUv + vec2(-0.71, -0.71) * uBlurRadius) * 0.055;

            FragColor = vec4(col * uBrightness, 1.0);
        }
        """;

    private Beatmap? _map;
    private Replay? _replay;
    private BeatmapDifficulty? _diff;
    private SimulationResult? _sim;
    private SkinResources? _skin;
    private GlTexture? _bgTexture;
    private AppSettings _settings = new();

    private readonly Dictionary<Slider, double> _sliderHeadHitTimes = new();
    private readonly Dictionary<HitObject, List<double>> _shakesByObject = new();
    private readonly List<HitObject> _visibleObjects = new(64);
    private readonly List<PendingApproach> _pendingApproaches = new(32);
    private readonly List<(Vector2 P, float Frac)> _trailPoints = new(192);
    private readonly List<(double Time, Vector2 Pos)> _clickRipples = new(512);
    private readonly List<(double Time, Vector2 Pos)> _smokePoints = new(256);

    public double StartTimeMs { get; private set; }
    public double EndTimeMs { get; private set; }
    public double ClockRate => _diff?.ClockRate ?? 1.0;

    public unsafe PlayfieldScene(GL gl, int initialWidth, int initialHeight)
    {
        _gl = gl;
        _batch = new SpriteBatch(gl);
        _sliderRenderer = new SliderRenderer(gl, initialWidth, initialHeight);
        _textRenderer = new GlTextRenderer(gl);

        _flShader = new GlShader(gl, FlVert, FlFrag);
        _bgBlurShader = new GlShader(gl, FlVert, BgBlurFrag);
        float[] quad =
        {
            -1f, -1f, 0f, 0f,
             1f, -1f, 1f, 0f,
             1f,  1f, 1f, 1f,
             1f,  1f, 1f, 1f,
            -1f,  1f, 0f, 1f,
            -1f, -1f, 0f, 0f
        };
        _flVao = _gl.GenVertexArray();
        _flVbo = _gl.GenBuffer();
        _gl.BindVertexArray(_flVao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _flVbo);
        fixed (float* p = quad)
            _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(quad.Length * sizeof(float)), p, BufferUsageARB.StaticDraw);
        _gl.EnableVertexAttribArray(0);
        _gl.VertexAttribPointer(0, 2, VertexAttribPointerType.Float, false, 4 * sizeof(float), (void*)0);
        _gl.EnableVertexAttribArray(1);
        _gl.VertexAttribPointer(1, 2, VertexAttribPointerType.Float, false, 4 * sizeof(float), (void*)(2 * sizeof(float)));
        _gl.BindVertexArray(0);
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

        _hud.LoadSession(replay, sim);

        _sliderHeadHitTimes.Clear();
        foreach (var ev in sim.Events)
        {
            if (ev.Kind == JudgementKind.SliderHead && ev.HitObject is Slider s && !_sliderHeadHitTimes.ContainsKey(s))
                _sliderHeadHitTimes[s] = ev.Time;
        }

        _shakesByObject.Clear();
        foreach (var sh in sim.Shakes)
        {
            if (!_shakesByObject.TryGetValue(sh.HitObject, out var times))
            {
                times = new List<double>(2);
                _shakesByObject[sh.HitObject] = times;
            }
            times.Add(sh.Time);
        }

        _clickRipples.Clear();
        _smokePoints.Clear();
        ReplayKeys prevKeys = ReplayKeys.None;
        double lastSmokeEmit = double.NegativeInfinity;
        const ReplayKeys clickMask = ReplayKeys.M1 | ReplayKeys.M2 | ReplayKeys.K1 | ReplayKeys.K2;
        foreach (var f in replay.Frames)
        {
            ReplayKeys pressed = (f.Keys & clickMask) & ~prevKeys;
            if (pressed != 0)
                _clickRipples.Add((f.Time, new Vector2(f.X, f.Y)));
            if ((f.Keys & ReplayKeys.Smoke) != 0 && f.Time - lastSmokeEmit >= 16.0)
            {
                _smokePoints.Add((f.Time, new Vector2(f.X, f.Y)));
                lastSmokeEmit = f.Time;
            }
            prevKeys = f.Keys;
        }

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

        // 1. Background with dim, smooth break brightening, and intro/outro fade
        double mapEnd = _map.HitObjects.Count > 0 ? _map.HitObjects[^1].EndTime : 0.0;
        float breakFactor = ComputeBreakFactor(beatmapTimeMs);
        DrawBackground(beatmapTimeMs, mapEnd, breakFactor, width, height, targetFbo, screenProj);
        _batch.Flush();

        // 2. Playfield projection (512x384 osu!pixels -> screen, safely clamped for 9:16 vertical layouts too)
        bool isPortrait = height > width;
        float pfScale = isPortrait
            ? MathF.Min((height * 0.72f) / 384f, (width * 0.88f) / 512f)
            : MathF.Min((height * 0.80f) / 384f, (width * 0.92f) / 512f);
        float pfWidth = 512f * pfScale;
        float pfHeight = 384f * pfScale;
        float pfLeft = (width - pfWidth) * 0.5f;
        float pfTop = isPortrait
            ? height * 0.275f
            : (height - pfHeight) * 0.5f + height * 0.015f;

        float orthoLeft = -pfLeft / pfScale;
        float orthoRight = (width - pfLeft) / pfScale;
        float orthoTop = -pfTop / pfScale;
        float orthoBottom = (height - pfTop) / pfScale;
        var pfProj = Matrix4x4.CreateOrthographicOffCenter(orthoLeft, orthoRight, orthoBottom, orthoTop, -1f, 1f);

        _batch.Begin(pfProj);

        // 3. Follow points behind hit objects
        DrawFollowPoints(beatmapTimeMs);

        // 4. Hit objects back-to-front + top-pass approach circles
        DrawHitObjects(beatmapTimeMs, pfProj, targetFbo, width, height);

        // 5. Judgement bursts & lighting
        DrawJudgements(beatmapTimeMs);

        // 6. Cursor smoke, ripples, trail, cursor, cursormiddle
        Vector2 cursorPfPos = DrawCursor(beatmapTimeMs);

        _batch.Flush();

        // 7. Flashlight radial vignette overlay (between playfield objects/cursor and HUD)
        if (_replay.Mods.HasFlag(Mods.Flashlight) && beatmapTimeMs <= mapEnd + 1800.0)
        {
            DrawFlashlightOverlay(beatmapTimeMs, breakFactor, cursorPfPos, pfLeft, pfTop, pfScale, targetFbo, width, height);
        }

        // 8. Draw HUD in screen space
        _batch.Begin(screenProj);
        _hud.DrawHud(_batch, _skin, _textRenderer, _map, _replay, _diff, _sim, _settings,
            beatmapTimeMs, ClockRate, StartTimeMs, EndTimeMs, width, height, _bgTexture);
        _batch.Flush();
    }

    private float ComputeBreakFactor(double beatmapTimeMs)
    {
        const double easeMs = 300.0;
        float maxFactor = 0f;
        foreach (var bp in _map!.BreakPeriods)
        {
            if (beatmapTimeMs < bp.StartTime - easeMs || beatmapTimeMs > bp.EndTime + easeMs)
                continue;
            float fIn = (float)Math.Clamp((beatmapTimeMs - (bp.StartTime - easeMs)) / easeMs, 0.0, 1.0);
            float fOut = (float)Math.Clamp((bp.EndTime + easeMs - beatmapTimeMs) / easeMs, 0.0, 1.0);
            maxFactor = MathF.Max(maxFactor, MathF.Min(fIn, fOut));
        }
        return maxFactor;
    }

    private void DrawBackground(double beatmapTimeMs, double mapEnd, float breakFactor, int width, int height, uint targetFbo, Matrix4x4 screenProj)
    {
        if (_bgTexture == null) return;

        float baseBrightness = 1f - Math.Clamp(_settings.BackgroundDim, 0f, 1f);
        float breakBrightness = Math.Min(0.65f, baseBrightness + 0.30f);
        float brightness = baseBrightness + (breakBrightness - baseBrightness) * breakFactor;

        // Smooth intro fade-in (first 400ms of map timeline) and results screen fade
        float introMul = (float)Math.Clamp((beatmapTimeMs - StartTimeMs) / 400.0, 0.0, 1.0);
        brightness *= introMul;

        if (beatmapTimeMs > mapEnd + 1600.0)
        {
            float resT = (float)Math.Clamp((beatmapTimeMs - (mapEnd + 1600.0)) / 500.0, 0.0, 1.0);
            float resBright = Math.Max(0.15f, baseBrightness * 0.5f);
            brightness = brightness + (resBright - brightness) * resT;
        }

        if (brightness <= 0.005f) return;

        float texAspect = (float)_bgTexture.Width / _bgTexture.Height;
        float scrAspect = (float)width / height;

        // Portrait 9:16 layout (Shorts/TikTok): draw full-bleed GPU-blurred beatmap background
        // plus a subtle dark backdrop panel behind the centered 4:3 playfield.
        if (height > width)
        {
            _batch.Flush();

            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, targetFbo);
            _gl.Viewport(0, 0, (uint)width, (uint)height);
            _gl.Disable(EnableCap.Blend);
            _gl.Disable(EnableCap.ScissorTest);

            float ambientBright = _settings.BackgroundDim >= 0.99f ? brightness : MathF.Max(brightness, 0.24f * introMul);

            _bgBlurShader.Use();
            _gl.ActiveTexture(TextureUnit.Texture0);
            _gl.BindTexture(TextureTarget.Texture2D, _bgTexture.Handle);
            _bgBlurShader.SetInt("uTex", 0);
            _bgBlurShader.SetFloat("uTexAspect", texAspect);
            _bgBlurShader.SetFloat("uScrAspect", scrAspect);
            _bgBlurShader.SetFloat("uBrightness", ambientBright);
            _bgBlurShader.SetVector2("uBlurRadius", new Vector2(0.024f, 0.024f * texAspect));

            _gl.BindVertexArray(_flVao);
            _gl.DrawArrays(PrimitiveType.Triangles, 0, 6);
            _gl.BindVertexArray(0);

            _gl.Enable(EnableCap.Blend);
            _gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
            _batch.Begin(screenProj);

            float pfScale = MathF.Min((height * 0.72f) / 384f, (width * 0.88f) / 512f);
            float pfW = 512f * pfScale;
            float pfH = 384f * pfScale;
            float pfTop = height * 0.275f;
            float padY = MathF.Round(40f * (width / 1080f));
            float bandTop = pfTop - padY;
            float bandH = pfH + padY * 2f;
            _batch.DrawRect(
                new Vector2(0f, bandTop),
                new Vector2(width, bandH),
                new Vector4(0.02f, 0.02f, 0.03f, 0.68f * introMul));
            Vector4 bandBorder = new Vector4(0.35f, 0.65f, 0.95f, 0.28f * introMul);
            _batch.DrawRect(new Vector2(0f, bandTop), new Vector2(width, 2f), bandBorder);
            _batch.DrawRect(new Vector2(0f, bandTop + bandH - 2f), new Vector2(width, 2f), bandBorder);
            return;
        }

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
        var skin = _skin!;
        bool hidden = _replay!.Mods.HasFlag(Mods.Hidden);

        double preempt = diff.PreemptMs;
        double fadeIn = hidden ? preempt * 0.4 : diff.FadeInMs;
        float radius = diff.CircleRadius;
        float diameter = radius * 2f;

        var comboColours = skin.Data.Config.ComboColours.Count > 0
            ? skin.Data.Config.ComboColours
            : _map.ComboColours;

        int firstIdx = LowerBoundTime(objects, timeMs - 1000.0);
        int scanBack = Math.Max(0, firstIdx - 32);

        _visibleObjects.Clear();
        for (int i = scanBack; i < objects.Count; i++)
        {
            var obj = objects[i];
            if (obj.Time - preempt > timeMs) break;
            if (obj.EndTime + 500.0 < timeMs) continue;
            _visibleObjects.Add(obj);
        }

        _pendingApproaches.Clear();

        for (int i = _visibleObjects.Count - 1; i >= 0; i--)
        {
            var obj = _visibleObjects[i];
            var col = comboColours[obj.ComboColourIndex % comboColours.Count].ToVector4(1f);
            bool isFirstObject = objects.Count > 0 && ReferenceEquals(obj, objects[0]);

            if (obj is HitCircle circle)
            {
                DrawHitCircle(circle, timeMs, preempt, fadeIn, radius, diameter, col, hidden, isFirstObject);
            }
            else if (obj is Slider slider)
            {
                DrawSliderObject(slider, timeMs, preempt, fadeIn, radius, diameter, col, hidden, isFirstObject, pfProj, targetFbo, width, height);
            }
            else if (obj is Spinner spinner)
            {
                DrawSpinnerObject(spinner, timeMs, preempt);
            }
        }

        // Draw all approach circles in a dedicated top pass (chronological back-to-front so earliest sits on top)
        for (int i = _pendingApproaches.Count - 1; i >= 0; i--)
        {
            var a = _pendingApproaches[i];
            DrawApproachCircle(a.ObjTime, timeMs, preempt, a.Pos, a.Diameter, a.Color, a.Alpha);
        }
    }

    private void DrawFollowPoints(double timeMs)
    {
        var objects = _map!.HitObjects;
        var diff = _diff!;
        var skin = _skin!;
        var fpFrames = skin.GetFrames("followpoint");
        if (fpFrames == null || fpFrames.Length == 0) return;

        double preempt = Math.Min(diff.PreemptMs, 800.0);
        int startIdx = Math.Max(1, LowerBoundTime(objects, timeMs - 500.0) - 8);

        for (int i = startIdx; i < objects.Count; i++)
        {
            var curr = objects[i];
            if (curr.Time - preempt > timeMs) break;
            if (curr.ComboNumber <= 1 || curr is Spinner) continue;

            var prev = objects[i - 1];
            if (prev is Spinner) continue;
            if (timeMs > curr.Time + 50.0) continue;

            Vector2 p0 = prev is Slider ps
                ? ps.PositionAtTime(ps.EndTime, diff.StackOffset)
                : prev.StackedPosition(diff.StackOffset);
            Vector2 p1 = curr.StackedPosition(diff.StackOffset);

            Vector2 delta = p1 - p0;
            float dist = delta.Length();
            if (dist < 64f) continue;

            float rot = MathF.Atan2(delta.Y, delta.X);
            double duration = Math.Max(1.0, curr.Time - prev.EndTime);

            const float spacing = 32f;
            for (float d = spacing * 1.5f; d < dist - spacing * 1.5f; d += spacing)
            {
                float frac = d / dist;
                double fadeInTime = prev.EndTime + frac * duration - preempt;
                double fadeOutTime = prev.EndTime + frac * duration;
                if (timeMs < fadeInTime || timeMs > fadeOutTime + 120.0) continue;

                float alpha;
                if (timeMs < fadeInTime + 160.0)
                    alpha = (float)Math.Clamp((timeMs - fadeInTime) / 160.0, 0.0, 1.0);
                else if (timeMs > fadeOutTime)
                    alpha = 1f - (float)Math.Clamp((timeMs - fadeOutTime) / 120.0, 0.0, 1.0);
                else
                    alpha = 1f;

                if (alpha <= 0.01f) continue;

                var tex = skin.GetAnimated("followpoint", timeMs - fadeInTime, loop: true) ?? fpFrames[0];
                if (tex.Width <= 2 && tex.Height <= 2) continue;

                Vector2 pos = p0 + delta * frac;
                float w = tex.LogicalWidth * 0.625f;
                float h = tex.LogicalHeight * 0.625f;
                _batch.Draw(tex, pos, new Vector2(w, h), new Vector4(1, 1, 1, alpha * 0.85f), rot);
            }
        }
    }

    private void DrawHitCircle(
        HitCircle circle, double timeMs, double preempt, double fadeIn,
        float radius, float diameter, Vector4 comboCol, bool hidden, bool isFirstObject)
    {
        Vector2 pos = circle.StackedPosition(_diff!.StackOffset);
        float alpha = ComputeAppearAlpha(circle.Time, timeMs, preempt, fadeIn);
        float scale = 1f;
        float numberAlpha = 1f;

        if (_sim!.ObjectJudgements.TryGetValue(circle, out var j))
        {
            if (timeMs >= j.Time)
            {
                double post = timeMs - j.Time;
                if (j.Result == HitResult.Miss)
                {
                    if (post > 160.0) return;
                    alpha *= (float)(1.0 - post / 160.0);
                    numberAlpha = alpha;
                }
                else
                {
                    if (post > 200.0) return;
                    float t = (float)(post / 200.0);
                    alpha *= 1f - t;
                    numberAlpha = 0f;
                    scale = 1f + 0.40f * t;
                }
            }
        }
        else if (timeMs > circle.Time + _diff.HitWindow50)
        {
            return;
        }

        if (hidden && timeMs >= circle.Time - preempt * 0.6)
        {
            double fadeStart = circle.Time - preempt * 0.6;
            double fadeEnd = circle.Time - preempt * 0.3;
            float hdAlpha = 1f - (float)Math.Clamp((timeMs - fadeStart) / Math.Max(1.0, fadeEnd - fadeStart), 0.0, 1.0);
            alpha *= hdAlpha;
        }

        if (alpha <= 0.005f) return;

        pos.X += GetShakeOffset(circle, timeMs);

        DrawCircleSprites(pos, diameter * scale, comboCol, alpha, circle.ComboNumber, isSliderHead: false, numberAlpha: alpha * numberAlpha);

        // First object shows approach circle even under Hidden
        if ((!hidden || isFirstObject) && timeMs <= circle.Time && (!_sim.ObjectJudgements.TryGetValue(circle, out var j2) || timeMs < j2.Time))
        {
            float appAlpha = ComputeAppearAlpha(circle.Time, timeMs, preempt, fadeIn);
            _pendingApproaches.Add(new PendingApproach(circle.Time, pos, diameter, comboCol, appAlpha));
        }
    }

    private void DrawCircleSprites(
        Vector2 pos,
        float diameter,
        Vector4 comboCol,
        float alpha,
        int comboNumber,
        bool isSliderHead = false,
        float? numberAlpha = null)
    {
        var skin = _skin!;
        var hitcircle = (isSliderHead ? skin.Get("sliderstartcircle") : null) ?? skin.Get("hitcircle");
        var overlay = (isSliderHead ? skin.Get("sliderstartcircleoverlay") : null) ?? skin.Get("hitcircleoverlay");

        float objScale = (diameter / 128f) * 1.00041f;

        if (hitcircle != null && (hitcircle.Width > 2 || hitcircle.Height > 2))
        {
            _batch.Draw(
                hitcircle,
                pos,
                new Vector2(hitcircle.LogicalWidth * objScale, hitcircle.LogicalHeight * objScale),
                comboCol with { W = alpha });
        }

        bool overlayAbove = skin.Data.Config.HitCircleOverlayAboveNumber;
        if (!overlayAbove && overlay != null && (overlay.Width > 2 || overlay.Height > 2))
        {
            _batch.Draw(
                overlay,
                pos,
                new Vector2(overlay.LogicalWidth * objScale, overlay.LogicalHeight * objScale),
                new Vector4(1, 1, 1, alpha));
        }

        float nAlpha = numberAlpha ?? alpha;
        if (nAlpha > 0.005f)
        {
            float numScale = objScale * 0.8f;
            skin.DrawCenteredNumber(_batch, skin.Data.Config.HitCirclePrefix, skin.Data.Config.HitCircleOverlap,
                comboNumber, pos, numScale, new Vector4(1, 1, 1, nAlpha));
        }

        if (overlayAbove && overlay != null && (overlay.Width > 2 || overlay.Height > 2))
        {
            _batch.Draw(
                overlay,
                pos,
                new Vector2(overlay.LogicalWidth * objScale, overlay.LogicalHeight * objScale),
                new Vector4(1, 1, 1, alpha));
        }
    }

    private void DrawApproachCircle(double objTime, double timeMs, double preempt, Vector2 pos, float diameter, Vector4 comboCol, float alpha)
    {
        var app = _skin!.Get("approachcircle");
        if (app == null || (app.Width <= 2 && app.Height <= 2) || alpha <= 0.005f) return;
        float progress = (float)Math.Clamp((objTime - timeMs) / preempt, 0.0, 1.0);
        float appScale = 1f + 3f * progress;
        float objScale = (diameter / 128f) * 1.00041f;
        _batch.Draw(
            app,
            pos,
            new Vector2(app.LogicalWidth * objScale * appScale, app.LogicalHeight * objScale * appScale),
            comboCol with { W = alpha * 0.9f });
    }

    private void DrawSliderObject(
        Slider slider, double timeMs, double preempt, double fadeIn,
        float radius, float diameter, Vector4 comboCol, bool hidden, bool isFirstObject,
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
        if (hidden && timeMs > slider.Time - preempt * 0.6)
        {
            double hdStart = slider.Time - preempt * 0.6;
            double hdEnd = Math.Max(hdStart + 100.0, slider.EndTime);
            bodyAlpha *= 1f - (float)Math.Clamp((timeMs - hdStart) / (hdEnd - hdStart), 0.0, 1.0);
        }

        double snakeStart = 0.0;
        double snakeProgress = 1.0;
        if (_settings.SnakingSliders && timeMs < slider.Time)
        {
            double snakeStartT = slider.Time - preempt;
            double snakeEndT = slider.Time - preempt * 0.25;
            snakeProgress = Math.Clamp((timeMs - snakeStartT) / Math.Max(1.0, snakeEndT - snakeStartT), 0.0, 1.0);
        }
        else if (_settings.SnakingOutSliders)
        {
            double finalSpanStart = slider.EndTime - slider.SpanDuration;
            if (timeMs >= slider.EndTime)
            {
                bodyAlpha = 0f;
            }
            else if (timeMs > finalSpanStart)
            {
                double u = Math.Clamp((timeMs - finalSpanStart) / Math.Max(1.0, slider.SpanDuration), 0.0, 1.0);
                if ((slider.Repeats & 1) == 1)
                {
                    snakeStart = u;
                    snakeProgress = 1.0;
                }
                else
                {
                    snakeStart = 0.0;
                    snakeProgress = 1.0 - u;
                }
            }
        }

        if (bodyAlpha > 0.005f)
        {
            _batch.Flush();
            Vector4 trackCol = _skin!.Data.Config.SliderTrackOverride?.ToVector4(1f) ?? comboCol;
            Vector4 borderCol = _skin.Data.Config.SliderBorder.ToVector4(1f);
            _sliderRenderer.DrawSlider(slider, radius, _diff!.StackOffset, snakeProgress,
                pfProj, targetFbo, width, height, trackCol, borderCol, bodyAlpha, _settings.SliderBodyOpacity, snakeStart);
        }

        float objScale = (diameter / 128f) * 1.00041f;
        Vector2 stackOff = new(slider.StackHeight * _diff!.StackOffset);

        // Slider end circle sprites (if provided by skin)
        double endCapCutoff = _settings.SnakingOutSliders ? slider.EndTime : slider.EndTime + 240.0;
        if (bodyAlpha > 0.005f && snakeProgress >= 0.98 && snakeStart < 0.95 && timeMs <= endCapCutoff)
        {
            var endCircle = _skin!.Get("sliderendcircle");
            var endOverlay = _skin.Get("sliderendcircleoverlay");
            Vector2 endPos = slider.EndPosition + stackOff;
            if (endCircle != null && (endCircle.Width > 2 || endCircle.Height > 2))
            {
                _batch.Draw(endCircle, endPos,
                    new Vector2(endCircle.LogicalWidth * objScale, endCircle.LogicalHeight * objScale),
                    comboCol with { W = bodyAlpha });
            }
            if (endOverlay != null && (endOverlay.Width > 2 || endOverlay.Height > 2))
            {
                _batch.Draw(endOverlay, endPos,
                    new Vector2(endOverlay.LogicalWidth * objScale, endOverlay.LogicalHeight * objScale),
                    new Vector4(1, 1, 1, bodyAlpha));
            }
        }

        // Draw ticks (only during active slider spans before they are hit)
        var tickTex = _skin!.Get("sliderscorepoint");
        if (tickTex != null && (tickTex.Width > 2 || tickTex.Height > 2) && timeMs <= slider.EndTime)
        {
            foreach (var tick in slider.Ticks)
            {
                if (timeMs > tick.Time) continue;
                double spanStart = slider.Time + tick.SpanIndex * slider.SpanDuration;
                if (timeMs < spanStart - preempt * 0.5) continue;
                float tickAppear = (float)Math.Clamp((timeMs - (slider.Time - preempt * 0.6)) / 150.0, 0.0, 1.0);
                _batch.Draw(
                    tickTex,
                    tick.Position + stackOff,
                    new Vector2(tickTex.LogicalWidth * objScale, tickTex.LogicalHeight * objScale),
                    new Vector4(1, 1, 1, bodyAlpha * tickAppear));
            }
        }

        // Draw reverse arrows at repeats (first reverse arrow moves along growing end when snaking in)
        var arrowTex = _skin.Get("reversearrow");
        if (arrowTex != null && (arrowTex.Width > 2 || arrowTex.Height > 2) && slider.Repeats > 1 && timeMs < slider.EndTime)
        {
            double beatLen = slider.UninheritedTimingPoint?.BeatLength ?? 500.0;
            float beatPulse = 1f + 0.14f * (float)Math.Abs(Math.Sin(timeMs / Math.Max(100.0, beatLen) * Math.PI));
            float arrowCap = MathF.Min(arrowTex.LogicalWidth, 128f) / MathF.Max(1f, arrowTex.LogicalWidth);

            for (int r = 1; r < slider.Repeats; r++)
            {
                double repTime = slider.Time + r * slider.SpanDuration;
                if (timeMs > repTime) continue;
                if (r > 1 && timeMs < slider.Time + (r - 2) * slider.SpanDuration) continue;

                bool atEnd = (r & 1) == 1;
                double uPos = atEnd ? (r == 1 ? snakeProgress : 1.0) : 0.0;
                double uPrev = atEnd ? Math.Max(0.0, uPos - 0.03) : 0.03;
                Vector2 pt = slider.Path.PositionAt(uPos) + stackOff;
                Vector2 prevPt = slider.Path.PositionAt(uPrev) + stackOff;
                Vector2 tangent = prevPt - pt;
                float rot = tangent.LengthSquared() > 1e-4f ? MathF.Atan2(tangent.Y, tangent.X) : 0f;
                float w = arrowTex.LogicalWidth * arrowCap * objScale * beatPulse;
                float h = arrowTex.LogicalHeight * arrowCap * objScale * beatPulse;
                _batch.Draw(arrowTex, pt, new Vector2(w, h), new Vector4(1, 1, 1, bodyAlpha), rot);
            }
        }

        // Slider head fades and expands briefly after judgement, like osu!stable.
        double headHitTime = _sliderHeadHitTimes.TryGetValue(slider, out double recordedHeadTime)
            ? recordedHeadTime
            : slider.Time;

        if (timeMs <= headHitTime + 180.0)
        {
            float headAlpha = alpha;
            float headScale = 1f;
            float headNumberAlpha = 1f;

            if (hidden && timeMs >= slider.Time - preempt * 0.6)
            {
                double fadeStart = slider.Time - preempt * 0.6;
                double fadeEnd = slider.Time - preempt * 0.3;
                headAlpha *= 1f - (float)Math.Clamp((timeMs - fadeStart) / Math.Max(1.0, fadeEnd - fadeStart), 0.0, 1.0);
            }
            if (timeMs > headHitTime)
            {
                float t = (float)Math.Clamp((timeMs - headHitTime) / 160.0, 0.0, 1.0);
                headAlpha *= 1f - t;
                headScale = 1f + 0.35f * t;
                headNumberAlpha = 0f;
            }
            if (headAlpha > 0.005f)
            {
                Vector2 headPos = slider.StackedPosition(_diff!.StackOffset);
                headPos.X += GetShakeOffset(slider, timeMs);
                DrawCircleSprites(headPos, diameter * headScale, comboCol, headAlpha, slider.ComboNumber, isSliderHead: true, numberAlpha: headAlpha * headNumberAlpha);
            }
        }

        if ((!hidden || isFirstObject) && timeMs <= Math.Min(slider.Time, headHitTime))
        {
            float appAlpha = ComputeAppearAlpha(slider.Time, timeMs, preempt, fadeIn);
            _pendingApproaches.Add(new PendingApproach(slider.Time, slider.StackedPosition(_diff!.StackOffset), diameter, comboCol, appAlpha));
        }

        // Slider ball & follow circle during active slider (plus follow-circle fade-out up to 180ms after EndTime)
        if (timeMs >= slider.Time && timeMs <= slider.EndTime + 180.0)
        {
            double clampedTime = Math.Min(timeMs, slider.EndTime);
            Vector2 ballPos = slider.PositionAtTime(clampedTime, _diff!.StackOffset);

            if (timeMs <= slider.EndTime)
            {
                // Avoid backward/zero tangent during last 4ms of slider
                Vector2 dir = clampedTime >= slider.EndTime - 4.0
                    ? ballPos - slider.PositionAtTime(Math.Max(slider.Time, clampedTime - 4.0), _diff.StackOffset)
                    : slider.PositionAtTime(Math.Min(slider.EndTime, clampedTime + 4.0), _diff.StackOffset) - ballPos;
                float rot = dir.LengthSquared() > 1e-4f ? MathF.Atan2(dir.Y, dir.X) : 0f;
                int spanIdx = slider.SpanDuration > 1e-3 ? (int)Math.Floor((clampedTime - slider.Time) / slider.SpanDuration) : 0;
                bool flipBallY = _skin.Data.Config.SliderBallFlip && (spanIdx & 1) == 1;

                var ballTex = _skin.GetAnimated("sliderb", clampedTime - slider.Time) ?? _skin.Get("sliderb0");
                if (ballTex != null && (ballTex.Width > 2 || ballTex.Height > 2))
                {
                    Vector4 ballTint = _skin.Data.Config.AllowSliderBallTint ? comboCol with { W = alpha } : new Vector4(1, 1, 1, alpha);
                    _batch.Draw(
                        ballTex,
                        ballPos,
                        new Vector2(ballTex.LogicalWidth * objScale, ballTex.LogicalHeight * objScale),
                        ballTint,
                        rot,
                        flipY: flipBallY);
                }
            }

            if (TryGetFollowCircleState(slider, timeMs, out float followAlpha, out float followScale))
            {
                var followTex = _skin.GetAnimated("sliderfollowcircle", clampedTime - slider.Time) ?? _skin.Get("sliderfollowcircle");
                if (followTex != null && (followTex.Width > 4 || followTex.Height > 4))
                {
                    // Gentle tick pulse
                    float tickPulse = 1f;
                    foreach (var tick in slider.Ticks)
                    {
                        double sinceTick = timeMs - tick.Time;
                        if (sinceTick >= 0 && sinceTick <= 140.0)
                        {
                            tickPulse = 1f + 0.08f * (1f - (float)(sinceTick / 140.0));
                            break;
                        }
                    }
                    _batch.Draw(
                        followTex,
                        ballPos,
                        new Vector2(followTex.LogicalWidth * objScale * followScale * tickPulse, followTex.LogicalHeight * objScale * followScale * tickPulse),
                        new Vector4(1, 1, 1, alpha * followAlpha));
                }
            }
        }
    }

    private bool TryGetFollowCircleState(Slider slider, double timeMs, out float alpha, out float scale)
    {
        alpha = 0f;
        scale = 1f;
        if (!_sim!.SliderTrackingWindows.TryGetValue(slider, out var windows) || windows.Count == 0)
            return false;

        double latestEnded = double.NegativeInfinity;
        for (int i = 0; i < windows.Count; i++)
        {
            var (s, e) = windows[i];
            if (timeMs >= s && timeMs <= e && timeMs <= slider.EndTime)
            {
                float tIn = (float)Math.Clamp((timeMs - s) / 100.0, 0.0, 1.0);
                alpha = tIn;
                scale = 0.65f + 0.35f * tIn;
                return true;
            }
            if (e < timeMs && e > latestEnded)
                latestEnded = e;
        }

        double post = timeMs - latestEnded;
        if (post > 0.0 && post <= 180.0)
        {
            float tOut = 1f - (float)(post / 180.0);
            alpha = tOut;
            scale = 0.75f + 0.25f * tOut;
            return true;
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
        double progress = 0.0;
        double rpm = 0.0;

        if (_sim!.SpinnerStates.TryGetValue(spinner, out var samples) && samples.Count > 0)
        {
            angle = SampleSpinnerAngle(samples, timeMs, out int hiIdx);
            double reqSpins = samples[^1].RequiredSpins;
            progress = reqSpins > 0 ? Math.Clamp(Math.Abs(angle) / (2.0 * Math.PI) / reqSpins, 0.0, 1.0) : 1.0;

            int backIdx = hiIdx;
            while (backIdx > 0 && timeMs - samples[backIdx].Time < 120.0)
                backIdx--;
            double dtSec = (samples[hiIdx].Time - samples[backIdx].Time) / 1000.0;
            if (dtSec > 0.02)
                rpm = Math.Abs(samples[hiIdx].TotalAngle - samples[backIdx].TotalAngle) / (2.0 * Math.PI) / dtSec * 60.0;
        }

        const float osuScale = 0.625f; // 1 logical skin pixel = 0.625 osu!playfield pixels
        var skin = _skin!;
        double dur = Math.Max(1.0, spinner.EndTime - spinner.Time);
        float timeRatio = (float)Math.Clamp((timeMs - spinner.Time) / dur, 0.0, 1.0);
        bool cleared = progress >= 1.0;

        var bgTex = skin.Get("spinner-background");
        if (bgTex != null && (bgTex.Width > 2 || bgTex.Height > 2))
            _batch.Draw(bgTex, center, new Vector2(bgTex.LogicalWidth * osuScale, bgTex.LogicalHeight * osuScale), new Vector4(1, 1, 1, alpha * 0.7f));

        bool hasV2 = skin.Get("spinner-top") is { Width: > 2 }
                  || skin.Get("spinner-bottom") is { Width: > 2 }
                  || skin.Get("spinner-middle") is { Width: > 2 };

        if (hasV2)
        {
            var glowTex = skin.Get("spinner-glow");
            if (glowTex != null && (glowTex.Width > 2 || glowTex.Height > 2) && progress > 0.02)
            {
                float glowA = (float)Math.Clamp(progress, 0.0, 1.0) * alpha * 0.85f;
                _batch.Draw(glowTex, center, new Vector2(glowTex.LogicalWidth * osuScale, glowTex.LogicalHeight * osuScale), new Vector4(0.45f, 0.85f, 1f, glowA), angle, additive: true);
            }

            var botTex = skin.Get("spinner-bottom");
            if (botTex != null && (botTex.Width > 2 || botTex.Height > 2))
                _batch.Draw(botTex, center, new Vector2(botTex.LogicalWidth * osuScale, botTex.LogicalHeight * osuScale), new Vector4(1, 1, 1, alpha), angle * 0.5f);

            var topTex = skin.Get("spinner-top");
            if (topTex != null && (topTex.Width > 2 || topTex.Height > 2))
                _batch.Draw(topTex, center, new Vector2(topTex.LogicalWidth * osuScale, topTex.LogicalHeight * osuScale), new Vector4(1, 1, 1, alpha), angle);

            var mid2Tex = skin.Get("spinner-middle2");
            if (mid2Tex != null && (mid2Tex.Width > 2 || mid2Tex.Height > 2))
                _batch.Draw(mid2Tex, center, new Vector2(mid2Tex.LogicalWidth * osuScale, mid2Tex.LogicalHeight * osuScale), new Vector4(1, 1, 1, alpha), angle);

            var midTex = skin.Get("spinner-middle");
            if (midTex != null && (midTex.Width > 2 || midTex.Height > 2))
            {
                Vector4 midTint = new(1f, 1f - 0.72f * timeRatio, 1f - 0.72f * timeRatio, alpha);
                _batch.Draw(midTex, center, new Vector2(midTex.LogicalWidth * osuScale, midTex.LogicalHeight * osuScale), midTint);
            }
        }
        else
        {
            var circleTex = skin.Get("spinner-circle");
            if (circleTex != null && (circleTex.Width > 2 || circleTex.Height > 2))
                _batch.Draw(circleTex, center, new Vector2(circleTex.LogicalWidth * osuScale, circleTex.LogicalHeight * osuScale), new Vector4(1, 1, 1, alpha * 0.9f), angle);
        }

        var appTex = skin.Get("spinner-approachcircle");
        if (appTex != null && (appTex.Width > 2 || appTex.Height > 2) && timeMs <= spinner.EndTime)
        {
            float shrink = (1f - timeRatio) * 1.86f;
            _batch.Draw(appTex, center, new Vector2(appTex.LogicalWidth * osuScale * shrink, appTex.LogicalHeight * osuScale * shrink), new Vector4(1, 1, 1, alpha * 0.9f));
        }

        var metreTex = skin.Get("spinner-metre");
        if (metreTex != null && (metreTex.Width > 2 || metreTex.Height > 2) && progress > 0.005)
        {
            float mW = metreTex.LogicalWidth * osuScale;
            float mH = metreTex.LogicalHeight * osuScale;
            float p = (float)progress;
            Vector2 fullTopLeft = center - new Vector2(mW * 0.5f, mH * 0.5f);
            float visH = mH * p;
            _batch.DrawSubRect(metreTex, new Vector2(fullTopLeft.X, fullTopLeft.Y + (mH - visH)), new Vector2(mW, visH),
                new Vector2(0f, 1f - p), Vector2.One, new Vector4(1, 1, 1, alpha));
        }

        var spinTex = skin.Get("spinner-spin");
        if (spinTex != null && (spinTex.Width > 2 || spinTex.Height > 2) && Math.Abs(angle) < 1.5f)
        {
            float spinA = alpha * (1f - Math.Clamp(Math.Abs(angle) / 1.5f, 0f, 1f));
            _batch.Draw(spinTex, center + new Vector2(0f, 105f), new Vector2(spinTex.LogicalWidth * osuScale, spinTex.LogicalHeight * osuScale), new Vector4(1, 1, 1, spinA));
        }

        var clearTex = skin.Get("spinner-clear");
        if (clearTex != null && (clearTex.Width > 2 || clearTex.Height > 2) && cleared)
        {
            _batch.Draw(clearTex, center + new Vector2(0f, -105f), new Vector2(clearTex.LogicalWidth * osuScale, clearTex.LogicalHeight * osuScale), new Vector4(1, 1, 1, alpha));
        }

        if (rpm >= 5.0 && timeMs <= spinner.EndTime)
        {
            string rpmText = $"{Math.Round(rpm):0}";
            _textRenderer.DrawNumericString(_batch, rpmText, center + new Vector2(0f, 140f), 16f, new Vector4(1, 1, 1, alpha * 0.9f), centerX: true, bold: true);
        }
    }

    private static float SampleSpinnerAngle(List<(double Time, double TotalAngle, double RequiredSpins)> samples, double timeMs, out int hiIdx)
    {
        if (samples.Count == 1 || timeMs <= samples[0].Time)
        {
            hiIdx = 0;
            return (float)samples[0].TotalAngle;
        }
        if (timeMs >= samples[^1].Time)
        {
            hiIdx = samples.Count - 1;
            return (float)samples[^1].TotalAngle;
        }

        int lo = 0, hi = samples.Count - 1;
        while (lo < hi - 1)
        {
            int mid = (lo + hi) >> 1;
            if (samples[mid].Time <= timeMs) lo = mid;
            else hi = mid;
        }
        hiIdx = hi;
        var s0 = samples[lo];
        var s1 = samples[hi];
        double dt = s1.Time - s0.Time;
        double u = dt > 1e-5 ? Math.Clamp((timeMs - s0.Time) / dt, 0.0, 1.0) : 0.0;
        return (float)(s0.TotalAngle + (s1.TotalAngle - s0.TotalAngle) * u);
    }

    private void DrawJudgements(double timeMs)
    {
        const double spriteDuration = 550.0;
        var skin = _skin!;
        var events = _sim!.Events;
        if (events.Count == 0) return;

        int startIdx = LowerBoundEventTime(events, timeMs - spriteDuration);
        for (int i = startIdx; i < events.Count; i++)
        {
            var ev = events[i];
            if (ev.Time > timeMs) break;
            if (ev.Kind != JudgementKind.HitObject) continue;
            double age = timeMs - ev.Time;
            if (age > spriteDuration) continue;

            string key = ev.Result switch
            {
                HitResult.Great => ev.IsGeki && HasSprite(skin, "hit300g") ? "hit300g"
                                 : ev.IsKatu && HasSprite(skin, "hit300k") ? "hit300k"
                                 : "hit300",
                HitResult.Ok => ev.IsKatu && HasSprite(skin, "hit100k") ? "hit100k" : "hit100",
                HitResult.Meh => "hit50",
                _ => "hit0"
            };

            var frames = skin.GetFrames(key);
            if (frames == null || frames.Length == 0) continue;

            var tex = skin.GetAnimated(key, age, loop: false, defaultFps: 60.0) ?? frames[0];
            if (tex.Width <= 4 && tex.Height <= 4) continue;

            float t = (float)(age / spriteDuration);
            float pop = age < 70.0 ? 0.85f + 0.30f * (float)(age / 70.0) : 1.15f - 0.15f * MathF.Min(1f, (float)((age - 70.0) / 100.0));
            float alpha = t > 0.6f ? 1f - (t - 0.6f) / 0.4f : 1f;

            const float screenToPlayfield = 0.625f;
            float scale = screenToPlayfield * 0.78f * pop;
            Vector2 pos = ev.Position;
            if (ev.Result == HitResult.Miss)
                pos.Y += t * 18f;

            _batch.Draw(tex, pos, new Vector2(tex.LogicalWidth * scale, tex.LogicalHeight * scale), new Vector4(1, 1, 1, alpha));
        }
    }

    private static bool HasSprite(SkinResources skin, string key)
    {
        var tex = skin.Get(key);
        return tex != null && (tex.Width > 4 || tex.Height > 4);
    }

    private Vector2 DrawCursor(double timeMs)
    {
        var frames = _replay!.Frames;
        if (frames.Count == 0) return new Vector2(256, 192);

        const float screenToPlayfield = 0.625f;
        var (pos, keys, loIndex) = SampleReplayAtWithIndex(frames, timeMs);
        float cScale = screenToPlayfield * _settings.CursorSize;

        // Smooth 100ms CursorExpand transition (osu!stable ease)
        float expand = 1.0f;
        if (_skin!.Data.Config.CursorExpand)
            expand = ComputeSmoothCursorExpand(frames, loIndex, timeMs, keys);

        float rot = _skin.Data.Config.CursorRotate ? (float)(timeMs * (2.0 * Math.PI / 10000.0)) : 0f;

        // Cursor smoke trails
        var smokeTex = _skin.Get("cursor-smoke");
        if (smokeTex != null && (smokeTex.Width > 2 || smokeTex.Height > 2) && _smokePoints.Count > 0)
        {
            const double smokeDuration = 2000.0;
            int sStart = LowerBoundPointTime(_smokePoints, timeMs - smokeDuration);
            float sw = smokeTex.LogicalWidth * screenToPlayfield;
            float sh = smokeTex.LogicalHeight * screenToPlayfield;
            for (int i = sStart; i < _smokePoints.Count; i++)
            {
                var sp = _smokePoints[i];
                if (sp.Time > timeMs) break;
                double age = timeMs - sp.Time;
                float a = (float)(1.0 - age / smokeDuration) * 0.75f;
                if (a > 0.01f)
                    _batch.Draw(smokeTex, sp.Pos, new Vector2(sw, sh), new Vector4(1, 1, 1, a));
            }
        }

        // Cursor ripples on key clicks
        var rippleTex = _skin.Get("cursor-ripple");
        if (rippleTex != null && (rippleTex.Width > 2 || rippleTex.Height > 2) && _clickRipples.Count > 0)
        {
            const double rippleDuration = 400.0;
            int rStart = LowerBoundPointTime(_clickRipples, timeMs - rippleDuration);
            for (int i = rStart; i < _clickRipples.Count; i++)
            {
                var rp = _clickRipples[i];
                if (rp.Time > timeMs) break;
                double age = timeMs - rp.Time;
                float u = (float)(age / rippleDuration);
                float rScale = 0.5f + 1.3f * u;
                float a = (1f - u) * 0.75f;
                _batch.Draw(rippleTex, rp.Pos,
                    new Vector2(rippleTex.LogicalWidth * cScale * rScale, rippleTex.LogicalHeight * cScale * rScale),
                    new Vector4(1, 1, 1, a), additive: true);
            }
        }

        // Cursor trail (authentic osu!stable discrete time dots unless skin has cursormiddle or user picked Continuous)
        var trailTex = _skin.Get("cursortrail");
        if (trailTex != null && (trailTex.Width > 2 || trailTex.Height > 2) && _settings.CursorTrailLength > 0.01f)
        {
            bool hasMiddle = _skin.Get("cursormiddle") is { Width: > 2 };
            bool useContinuous = _settings.TrailStyle == CursorTrailStyle.SmoothContinuous || hasMiddle;
            float baseW = trailTex.LogicalWidth * cScale;
            float baseH = trailTex.LogicalHeight * cScale;
            float trailRot = _skin.Data.Config.CursorTrailRotate ? rot : 0f;

            if (useContinuous)
            {
                // Smooth trail (osu!'s cursormiddle style): long fade, dense distance-based
                // interpolation so the path is a solid ribbon instead of separate stamps.
                double trailSpanMs = (hasMiddle ? 500.0 : 420.0) * _settings.CursorTrailLength;
                const int timeSamples = 64;
                float spacing = MathF.Max(2.5f, MathF.Min(baseW, baseH) * 0.10f);

                _trailPoints.Clear();
                Vector2 prevPos = pos;
                int frameCursor = loIndex;
                for (int s = 1; s <= timeSamples; s++)
                {
                    double targetT = timeMs - (s / (double)timeSamples) * trailSpanMs;
                    Vector2 curPos = SampleReplayAtWithCursor(frames, targetT, ref frameCursor);
                    float frac0 = 1f - (float)((s - 1) / (double)(timeSamples + 1));
                    float frac1 = 1f - (float)(s / (double)(timeSamples + 1));
                    float dist = Vector2.Distance(prevPos, curPos);
                    int subSteps = Math.Clamp((int)MathF.Ceiling(dist / spacing), 1, 12);
                    for (int k = 1; k <= subSteps; k++)
                    {
                        float u = k / (float)subSteps;
                        _trailPoints.Add((Vector2.Lerp(prevPos, curPos, u), frac0 + (frac1 - frac0) * u));
                        if (_trailPoints.Count >= 280) break;
                    }
                    prevPos = curPos;
                    if (_trailPoints.Count >= 280) break;
                }

                for (int i = _trailPoints.Count - 1; i >= 0; i--)
                {
                    var (tPos, frac) = _trailPoints[i];
                    float a = hasMiddle ? frac * 0.85f : MathF.Pow(frac, 1.25f) * 0.55f;
                    float sizeMul = hasMiddle ? 1.0f : (0.80f + 0.20f * frac);
                    _batch.Draw(trailTex, tPos, new Vector2(baseW * sizeMul, baseH * sizeMul),
                        new Vector4(1, 1, 1, a), trailRot, additive: hasMiddle);
                }
            }
            else
            {
                // osu!stable's disjoint trail: one stamp per 60 Hz sample, 150 ms linear
                // fade, no movement interpolation, normal alpha blending. The stamps overlap
                // while moving slowly and visibly separate on fast flicks, exactly like stable.
                double fadeMs = 150.0 * _settings.CursorTrailLength;
                int stampCount = Math.Clamp((int)Math.Round(fadeMs / (1000.0 / 60.0)), 1, 64);
                int frameCursor = loIndex;
                for (int s = stampCount; s >= 1; s--)
                {
                    double targetT = timeMs - s * (fadeMs / stampCount);
                    Vector2 trailPos = SampleReplayAtWithCursor(frames, targetT, ref frameCursor);
                    float alpha = 1f - (float)s / (stampCount + 1);
                    _batch.Draw(trailTex, trailPos, new Vector2(baseW, baseH),
                        new Vector4(1, 1, 1, alpha), trailRot, additive: false);
                }
            }
        }

        var cursorTex = _skin.Get("cursor");
        if (cursorTex != null && (cursorTex.Width > 2 || cursorTex.Height > 2))
        {
            float cw = cursorTex.LogicalWidth * cScale * expand;
            float ch = cursorTex.LogicalHeight * cScale * expand;
            Vector2 drawCenter = _skin.Data.Config.CursorCentre ? pos : pos + new Vector2(cw * 0.5f, ch * 0.5f);
            _batch.Draw(cursorTex, drawCenter, new Vector2(cw, ch), Vector4.One, rot);
        }

        var midTex = _skin.Get("cursormiddle");
        if (midTex != null && (midTex.Width > 2 || midTex.Height > 2))
        {
            float mw = midTex.LogicalWidth * cScale;
            float mh = midTex.LogicalHeight * cScale;
            Vector2 drawCenter = _skin.Data.Config.CursorCentre ? pos : pos + new Vector2(mw * 0.5f, mh * 0.5f);
            _batch.Draw(midTex, drawCenter, new Vector2(mw, mh), Vector4.One);
        }

        return pos;
    }

    private void DrawFlashlightOverlay(
        double timeMs, float breakFactor, Vector2 cursorPfPos,
        float pfLeft, float pfTop, float pfScale,
        uint targetFbo, int width, int height)
    {
        const double radiusTransitionMs = 450.0;
        var list = _sim!.Timeline;
        int combo = 0;
        if (list.Count > 0 && timeMs >= list[0].Time)
        {
            int lo = 0, hi = list.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) >> 1;
                if (list[mid].Time <= timeMs) lo = mid;
                else hi = mid - 1;
            }
            combo = list[lo].Combo;
        }

        float targetRadiusPf = combo >= 200 ? 108f : combo >= 100 ? 144f : 180f;
        if (breakFactor > 0.01f)
            targetRadiusPf += 180f * breakFactor;

        // Check if player is currently sliding (dims interior in osu!stable FL)
        bool sliding = false;
        var objects = _map!.HitObjects;
        int firstIdx = Math.Max(0, LowerBoundTime(objects, timeMs - 5000.0));
        for (int i = firstIdx; i < objects.Count; i++)
        {
            var o = objects[i];
            if (o.Time > timeMs) break;
            if (o is Slider && timeMs <= o.EndTime)
            {
                sliding = true;
                break;
            }
        }
        _ = radiusTransitionMs;

        float screenX = pfLeft + cursorPfPos.X * pfScale;
        float screenYTopDown = pfTop + cursorPfPos.Y * pfScale;
        float glCursorY = height - screenYTopDown;

        float edgeDarkness = 1.0f - breakFactor * 0.72f;
        float innerDarkness = sliding ? 0.52f * (1f - breakFactor * 0.75f) : 0f;

        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, targetFbo);
        _gl.Viewport(0, 0, (uint)width, (uint)height);
        _gl.Disable(EnableCap.DepthTest);
        _gl.Enable(EnableCap.Blend);
        _gl.BlendFunc(BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha);

        _flShader.Use();
        _flShader.SetVector2("uResolution", new Vector2(width, height));
        _flShader.SetVector2("uCursorPx", new Vector2(screenX, glCursorY));
        _flShader.SetFloat("uRadiusPx", targetRadiusPf * pfScale);
        _flShader.SetFloat("uEdgeDarkness", edgeDarkness);
        _flShader.SetFloat("uInnerDarkness", innerDarkness);

        _gl.BindVertexArray(_flVao);
        _gl.DrawArrays(PrimitiveType.Triangles, 0, 6);
        _gl.BindVertexArray(0);
    }

    private static float ComputeSmoothCursorExpand(List<ReplayFrame> frames, int loIndex, double timeMs, ReplayKeys currentKeys)
    {
        const ReplayKeys hitMask = ReplayKeys.M1 | ReplayKeys.M2 | ReplayKeys.K1 | ReplayKeys.K2;
        bool currentlyHeld = (currentKeys & hitMask) != 0;

        // Scan backwards at most 100ms to find most recent key edge
        double edgeTime = timeMs - 100.0;
        for (int i = loIndex; i >= 1; i--)
        {
            if (timeMs - frames[i].Time > 100.0) break;
            bool kNow = (frames[i].Keys & hitMask) != 0;
            bool kPrev = (frames[i - 1].Keys & hitMask) != 0;
            if (kNow != kPrev)
            {
                edgeTime = frames[i].Time;
                break;
            }
        }

        float t = (float)Math.Clamp((timeMs - edgeTime) / 100.0, 0.0, 1.0);
        return currentlyHeld ? 1.0f + 0.30f * t : 1.30f - 0.30f * t;
    }

    private static (Vector2 Pos, ReplayKeys Keys, int Index) SampleReplayAtWithIndex(List<ReplayFrame> frames, double timeMs)
    {
        if (timeMs <= frames[0].Time)
            return (new Vector2(frames[0].X, frames[0].Y), frames[0].Keys, 0);
        if (timeMs >= frames[^1].Time)
            return (new Vector2(frames[^1].X, frames[^1].Y), frames[^1].Keys, frames.Count - 1);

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
        return (Vector2.Lerp(new Vector2(f0.X, f0.Y), new Vector2(f1.X, f1.Y), t), f0.Keys, lo);
    }

    internal static Vector2 SampleReplayAtWithCursor(List<ReplayFrame> frames, double timeMs, ref int cursor)
    {
        if (frames.Count == 0) return Vector2.Zero;
        if (timeMs <= frames[0].Time)
        {
            cursor = 0;
            return new Vector2(frames[0].X, frames[0].Y);
        }
        if (timeMs >= frames[^1].Time)
        {
            cursor = frames.Count - 1;
            return new Vector2(frames[^1].X, frames[^1].Y);
        }

        cursor = Math.Clamp(cursor, 0, frames.Count - 2);
        while (cursor > 0 && frames[cursor].Time > timeMs)
            cursor--;
        while (cursor < frames.Count - 1 && frames[cursor + 1].Time <= timeMs)
            cursor++;

        int hi = Math.Min(cursor + 1, frames.Count - 1);
        var f0 = frames[cursor];
        var f1 = frames[hi];
        double dt = f1.Time - f0.Time;
        float t = dt > 1e-5 ? (float)Math.Clamp((timeMs - f0.Time) / dt, 0.0, 1.0) : 0f;
        return Vector2.Lerp(new Vector2(f0.X, f0.Y), new Vector2(f1.X, f1.Y), t);
    }

    private float GetShakeOffset(HitObject obj, double timeMs)
    {
        if (!_shakesByObject.TryGetValue(obj, out var times))
            return 0f;
        for (int i = 0; i < times.Count; i++)
        {
            double shTime = times[i];
            if (timeMs >= shTime && timeMs <= shTime + 150.0)
            {
                double t = (timeMs - shTime) / 150.0;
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

    private static int LowerBoundEventTime(List<JudgementEvent> events, double targetTime)
    {
        int lo = 0, hi = events.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (events[mid].Time < targetTime) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private static int LowerBoundPointTime(List<(double Time, Vector2 Pos)> pts, double targetTime)
    {
        int lo = 0, hi = pts.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (pts[mid].Time < targetTime) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _bgTexture?.Dispose();
        _bgBlurShader.Dispose();
        _flShader.Dispose();
        _gl.DeleteBuffer(_flVbo);
        _gl.DeleteVertexArray(_flVao);
        _textRenderer.Dispose();
        _sliderRenderer.Dispose();
        _batch.Dispose();
    }
}
