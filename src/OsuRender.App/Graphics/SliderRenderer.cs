using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.OpenGL;
using OsuRender.Core.Beatmaps;

namespace OsuRender.App.Graphics;

public sealed class SliderRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ConeVertex
    {
        public Vector2 Pos;
        public float Dist; // 0 = centerline, 1 = outer edge, SkirtFactor = outer AA skirt
    }

    private readonly record struct MeshKey(Slider Slider, int RadiusKey, int OffsetXKey, int OffsetYKey);

    private sealed class CachedMesh : IDisposable
    {
        public uint Vao;
        public uint Vbo;
        public int VertexCount;
        public Vector2 MinBound;
        public Vector2 MaxBound;
        private readonly GL _gl;

        public CachedMesh(GL gl, uint vao, uint vbo, int count, Vector2 minBound, Vector2 maxBound)
        {
            _gl = gl;
            Vao = vao;
            Vbo = vbo;
            VertexCount = count;
            MinBound = minBound;
            MaxBound = maxBound;
        }

        public void Dispose()
        {
            _gl.DeleteBuffer(Vbo);
            _gl.DeleteVertexArray(Vao);
        }
    }

    private const int ConeSegments = 64;
    private const float SkirtFactor = 1.12f;
    private static readonly Vector2[] ConeDirections = BuildConeDirections();

    private readonly GL _gl;
    private readonly GlShader _coneShader;
    private readonly GlShader _compositeShader;
    private GlFramebuffer _fbo;

    private readonly uint _quadVao;
    private readonly uint _quadVbo;
    private readonly uint _dynVao;
    private readonly uint _dynVbo;
    private readonly Dictionary<MeshKey, CachedMesh> _meshCache = new();
    private readonly List<ConeVertex> _scratchVerts = new(4096);
    private readonly List<Vector2> _scratchPoints = new(256);

    private const string ConeVert = """
        #version 330 core
        layout(location = 0) in vec2 aPos;
        layout(location = 1) in float aDist;
        uniform mat4 uProj;
        uniform float uSkirtFactor;
        out float vDist;
        void main() {
            vDist = aDist;
            vec4 p = uProj * vec4(aPos, 0.0, 1.0);
            gl_Position = vec4(p.xy, (aDist / uSkirtFactor) * 2.0 - 1.0, 1.0);
        }
        """;

    private const string ConeFrag = """
        #version 330 core
        in float vDist;
        uniform float uSkirtFactor;
        out vec4 FragColor;
        void main() {
            FragColor = vec4(max(0.0, uSkirtFactor - vDist), 0.0, 0.0, 1.0);
        }
        """;

    private const string CompositeVert = """
        #version 330 core
        layout(location = 0) in vec2 aPos;
        layout(location = 1) in vec2 aUv;
        out vec2 vUv;
        void main() {
            vUv = aUv;
            gl_Position = vec4(aPos, 0.0, 1.0);
        }
        """;

    private const string CompositeFrag = """
        #version 330 core
        in vec2 vUv;
        uniform sampler2D uSliderTex;
        uniform vec4 uBorderColor;
        uniform vec4 uTrackColor;
        uniform float uAlpha;
        uniform float uBodyOpacity;
        uniform float uSkirtFactor;
        out vec4 FragColor;
        void main() {
            float r = texture(uSliderTex, vUv).r;
            if (r <= 0.0001) discard;
            float dist = uSkirtFactor - r; // 0 = center, 1 = outer border edge, 1..uSkirtFactor = outer shadow

            float aa = clamp(fwidth(dist) * 1.25, 0.003, 0.035);
            const float borderStart = 0.905;

            // Soft outer drop shadow (authentic osu! slider depth)
            float shadowT = clamp((dist - 1.0) / 0.10, 0.0, 1.0);
            float shadowAlpha = 0.30 * (1.0 - shadowT) * (1.0 - shadowT);
            vec4 outerShadow = vec4(0.0, 0.0, 0.0, shadowAlpha);

            // Inner track gradient (SliderStyle 2: subtle darker center, lighter outer edge near border)
            float innerT = clamp(dist / borderStart, 0.0, 1.0);
            vec3 centerCol = uTrackColor.rgb * 0.62;
            vec3 outerBodyCol = mix(uTrackColor.rgb, vec3(1.0), 0.08);
            vec3 innerCol = mix(centerCol, outerBodyCol, innerT);
            vec4 body = vec4(innerCol, uBodyOpacity);

            // Sleek border with subtle bevel
            float borderT = clamp((dist - borderStart) / (1.0 - borderStart), 0.0, 1.0);
            vec3 borderRgb = mix(uBorderColor.rgb * 0.84, uBorderColor.rgb, smoothstep(0.0, 0.75, borderT));
            vec4 border = vec4(borderRgb, 0.96);

            float borderMix = smoothstep(borderStart - aa, borderStart + aa, dist);
            vec4 sliderCol = mix(body, border, borderMix);
            float edgeMask = 1.0 - smoothstep(1.0 - aa, 1.0 + aa, dist);

            float outA = (sliderCol.a * edgeMask + outerShadow.a * (1.0 - edgeMask)) * uAlpha;
            if (outA <= 0.001) discard;
            vec3 outPremul = (sliderCol.rgb * sliderCol.a * edgeMask + outerShadow.rgb * outerShadow.a * (1.0 - edgeMask)) * uAlpha;
            FragColor = vec4(outPremul, outA);
        }
        """;

    public unsafe SliderRenderer(GL gl, int width, int height)
    {
        _gl = gl;
        _coneShader = new GlShader(gl, ConeVert, ConeFrag);
        _compositeShader = new GlShader(gl, CompositeVert, CompositeFrag);
        _fbo = new GlFramebuffer(gl, width, height, samples: 0, withDepth: true, colorFormat: InternalFormat.R16f);

        // Fullscreen quad for compositing
        float[] quad =
        {
            -1f, -1f, 0f, 0f,
             1f, -1f, 1f, 0f,
             1f,  1f, 1f, 1f,
             1f,  1f, 1f, 1f,
            -1f,  1f, 0f, 1f,
            -1f, -1f, 0f, 0f
        };
        _quadVao = _gl.GenVertexArray();
        _quadVbo = _gl.GenBuffer();
        _gl.BindVertexArray(_quadVao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _quadVbo);
        fixed (float* p = quad)
            _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(quad.Length * sizeof(float)), p, BufferUsageARB.StaticDraw);
        _gl.EnableVertexAttribArray(0);
        _gl.VertexAttribPointer(0, 2, VertexAttribPointerType.Float, false, 4 * sizeof(float), (void*)0);
        _gl.EnableVertexAttribArray(1);
        _gl.VertexAttribPointer(1, 2, VertexAttribPointerType.Float, false, 4 * sizeof(float), (void*)(2 * sizeof(float)));

        // Dynamic VAO/VBO for snaking sliders
        _dynVao = _gl.GenVertexArray();
        _dynVbo = _gl.GenBuffer();
        _gl.BindVertexArray(_dynVao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _dynVbo);
        _gl.EnableVertexAttribArray(0);
        _gl.VertexAttribPointer(0, 2, VertexAttribPointerType.Float, false, (uint)sizeof(ConeVertex), (void*)0);
        _gl.EnableVertexAttribArray(1);
        _gl.VertexAttribPointer(1, 1, VertexAttribPointerType.Float, false, (uint)sizeof(ConeVertex), (void*)sizeof(Vector2));

        _gl.BindVertexArray(0);
    }

    public void Resize(int width, int height)
    {
        if (_fbo.Width == width && _fbo.Height == height) return;
        _fbo.Dispose();
        _fbo = new GlFramebuffer(_gl, width, height, samples: 0, withDepth: true, colorFormat: InternalFormat.R16f);
    }

    public void ClearCache()
    {
        foreach (var m in _meshCache.Values) m.Dispose();
        _meshCache.Clear();
    }

    public unsafe void DrawSlider(
        Slider slider,
        float radius,
        float stackOffset,
        double snakeProgress,
        Matrix4x4 playfieldProjection,
        uint targetFbo,
        int targetWidth,
        int targetHeight,
        Vector4 trackColor,
        Vector4 borderColor,
        float alpha,
        float bodyOpacity = 0.45f,
        double snakeStart = 0.0)
    {
        if (alpha <= 0.002f) return;
        Resize(targetWidth, targetHeight);

        Vector2 offset = new(slider.StackHeight * stackOffset);

        int drawVertexCount;
        uint drawVao;
        Vector2 pfMin;
        Vector2 pfMax;

        double sStart = Math.Clamp(snakeStart, 0.0, 1.0);
        double sEnd = Math.Clamp(snakeProgress, 0.0, 1.0);
        if (sEnd < sStart) (sStart, sEnd) = (sEnd, sStart);
        if (sStart > 0.0005 || sEnd < 0.9995)
        {
            if (sEnd - sStart <= 0.001)
            {
                _scratchPoints.Clear();
                _scratchPoints.Add(slider.Path.PositionAt((sStart + sEnd) * 0.5));
            }
            else
            {
                slider.Path.GetPathRange(sStart, sEnd, _scratchPoints);
            }
            BuildMeshVertices(_scratchPoints, offset, radius, _scratchVerts, out pfMin, out pfMax);
            if (_scratchVerts.Count == 0) return;

            _gl.BindVertexArray(_dynVao);
            _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _dynVbo);
            fixed (ConeVertex* pVerts = CollectionsMarshal.AsSpan(_scratchVerts))
            {
                _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(_scratchVerts.Count * sizeof(ConeVertex)), pVerts, BufferUsageARB.StreamDraw);
            }
            drawVao = _dynVao;
            drawVertexCount = _scratchVerts.Count;
        }
        else
        {
            var mesh = GetOrCreateStaticMesh(slider, offset, radius);
            if (mesh.VertexCount == 0) return;
            drawVao = mesh.Vao;
            drawVertexCount = mesh.VertexCount;
            pfMin = mesh.MinBound;
            pfMax = mesh.MaxBound;
        }

        // Convert playfield AABB to screen-space scissor box (reduces fillrate dramatically at high resolutions)
        Vector4 ndc0 = Vector4.Transform(new Vector4(pfMin, 0f, 1f), playfieldProjection);
        Vector4 ndc1 = Vector4.Transform(new Vector4(pfMax, 0f, 1f), playfieldProjection);
        float minNdcX = MathF.Min(ndc0.X, ndc1.X);
        float maxNdcX = MathF.Max(ndc0.X, ndc1.X);
        float minNdcY = MathF.Min(ndc0.Y, ndc1.Y);
        float maxNdcY = MathF.Max(ndc0.Y, ndc1.Y);

        int scX0 = Math.Clamp((int)MathF.Floor((minNdcX * 0.5f + 0.5f) * targetWidth) - 4, 0, targetWidth);
        int scX1 = Math.Clamp((int)MathF.Ceiling((maxNdcX * 0.5f + 0.5f) * targetWidth) + 4, 0, targetWidth);
        int scY0 = Math.Clamp((int)MathF.Floor((minNdcY * 0.5f + 0.5f) * targetHeight) - 4, 0, targetHeight);
        int scY1 = Math.Clamp((int)MathF.Ceiling((maxNdcY * 0.5f + 0.5f) * targetHeight) + 4, 0, targetHeight);
        int scW = scX1 - scX0;
        int scH = scY1 - scY0;
        if (scW <= 0 || scH <= 0)
        {
            _gl.BindVertexArray(0);
            return;
        }

        // 1. Render slider geometry into offscreen depth FBO inside scissor bounds
        _fbo.Bind();
        _gl.Enable(EnableCap.ScissorTest);
        _gl.Scissor(scX0, scY0, (uint)scW, (uint)scH);
        _gl.Disable(EnableCap.Blend);
        _gl.Enable(EnableCap.DepthTest);
        _gl.DepthMask(true);
        _gl.DepthFunc(DepthFunction.Less);
        _gl.ClearColor(0f, 0f, 0f, 0f);
        _gl.ClearDepth(1.0f);
        _gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);

        _coneShader.Use();
        _coneShader.SetMatrix4("uProj", playfieldProjection);
        _coneShader.SetFloat("uSkirtFactor", SkirtFactor);

        _gl.BindVertexArray(drawVao);
        _gl.DrawArrays(PrimitiveType.Triangles, 0, (uint)drawVertexCount);

        // 2. Composite slider FBO back onto target FBO (premultiplied alpha + scissor bounds)
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, targetFbo);
        _gl.Viewport(0, 0, (uint)targetWidth, (uint)targetHeight);
        _gl.Disable(EnableCap.DepthTest);
        _gl.Enable(EnableCap.Blend);
        _gl.BlendFunc(BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha);

        _compositeShader.Use();
        _compositeShader.SetInt("uSliderTex", 0);
        _compositeShader.SetVector4("uTrackColor", trackColor);
        _compositeShader.SetVector4("uBorderColor", borderColor);
        _compositeShader.SetFloat("uAlpha", alpha);
        _compositeShader.SetFloat("uBodyOpacity", Math.Clamp(bodyOpacity, 0f, 1f));
        _compositeShader.SetFloat("uSkirtFactor", SkirtFactor);

        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.BindTexture(TextureTarget.Texture2D, _fbo.ColorTexture);

        _gl.BindVertexArray(_quadVao);
        _gl.DrawArrays(PrimitiveType.Triangles, 0, 6);
        _gl.Disable(EnableCap.ScissorTest);
        _gl.BindVertexArray(0);
    }

    private unsafe CachedMesh GetOrCreateStaticMesh(Slider slider, Vector2 offset, float radius)
    {
        var key = new MeshKey(
            slider,
            (int)MathF.Round(radius * 100f),
            (int)MathF.Round(offset.X * 100f),
            (int)MathF.Round(offset.Y * 100f));

        if (_meshCache.TryGetValue(key, out var cached))
            return cached;

        BuildMeshVertices(slider.Path.Points, offset, radius, _scratchVerts, out var minB, out var maxB);
        uint vao = _gl.GenVertexArray();
        uint vbo = _gl.GenBuffer();

        _gl.BindVertexArray(vao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, vbo);
        if (_scratchVerts.Count > 0)
        {
            fixed (ConeVertex* p = CollectionsMarshal.AsSpan(_scratchVerts))
            {
                _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(_scratchVerts.Count * sizeof(ConeVertex)), p, BufferUsageARB.StaticDraw);
            }
        }
        _gl.EnableVertexAttribArray(0);
        _gl.VertexAttribPointer(0, 2, VertexAttribPointerType.Float, false, (uint)sizeof(ConeVertex), (void*)0);
        _gl.EnableVertexAttribArray(1);
        _gl.VertexAttribPointer(1, 1, VertexAttribPointerType.Float, false, (uint)sizeof(ConeVertex), (void*)sizeof(Vector2));
        _gl.BindVertexArray(0);

        cached = new CachedMesh(_gl, vao, vbo, _scratchVerts.Count, minB, maxB);
        _meshCache[key] = cached;
        return cached;
    }

    private static void BuildMeshVertices(
        IReadOnlyList<Vector2> points,
        Vector2 offset,
        float radius,
        List<ConeVertex> outVerts,
        out Vector2 minBound,
        out Vector2 maxBound)
    {
        outVerts.Clear();
        if (points.Count == 0)
        {
            minBound = Vector2.Zero;
            maxBound = Vector2.Zero;
            return;
        }

        // Exact osu!stable/lazer visual slider radius matching the 118/128 hitcircle inner ring
        float r = radius * (59f / 64f);
        float outerR = r * SkirtFactor;

        Vector2 minP = new(float.MaxValue, float.MaxValue);
        Vector2 maxP = new(float.MinValue, float.MinValue);
        for (int i = 0; i < points.Count; i++)
        {
            Vector2 pt = points[i] + offset;
            if (pt.X < minP.X) minP.X = pt.X;
            if (pt.Y < minP.Y) minP.Y = pt.Y;
            if (pt.X > maxP.X) maxP.X = pt.X;
            if (pt.Y > maxP.Y) maxP.Y = pt.Y;
        }
        Vector2 pad = new(outerR + 2f, outerR + 2f);
        minBound = minP - pad;
        maxBound = maxP + pad;

        if (points.Count == 1)
        {
            EmitCone(points[0] + offset, outerR, outVerts);
            return;
        }

        for (int i = 0; i < points.Count - 1; i++)
        {
            Vector2 p0 = points[i] + offset;
            Vector2 p1 = points[i + 1] + offset;
            Vector2 d = p1 - p0;
            float len = d.Length();
            if (len < 1e-4f) continue;

            Vector2 n = new(-d.Y / len * outerR, d.X / len * outerR);

            // Left half-ribbon (centerline Dist=0 to outer +n Dist=SkirtFactor)
            outVerts.Add(new ConeVertex { Pos = p0, Dist = 0f });
            outVerts.Add(new ConeVertex { Pos = p0 + n, Dist = SkirtFactor });
            outVerts.Add(new ConeVertex { Pos = p1 + n, Dist = SkirtFactor });

            outVerts.Add(new ConeVertex { Pos = p0, Dist = 0f });
            outVerts.Add(new ConeVertex { Pos = p1 + n, Dist = SkirtFactor });
            outVerts.Add(new ConeVertex { Pos = p1, Dist = 0f });

            // Right half-ribbon (centerline Dist=0 to outer -n Dist=SkirtFactor)
            outVerts.Add(new ConeVertex { Pos = p0, Dist = 0f });
            outVerts.Add(new ConeVertex { Pos = p1 - n, Dist = SkirtFactor });
            outVerts.Add(new ConeVertex { Pos = p0 - n, Dist = SkirtFactor });

            outVerts.Add(new ConeVertex { Pos = p0, Dist = 0f });
            outVerts.Add(new ConeVertex { Pos = p1, Dist = 0f });
            outVerts.Add(new ConeVertex { Pos = p1 - n, Dist = SkirtFactor });
        }

        // Emit caps at endpoints and cones only at non-collinear joints
        EmitCone(points[0] + offset, outerR, outVerts);
        for (int i = 1; i < points.Count - 1; i++)
        {
            Vector2 dPrev = points[i] - points[i - 1];
            Vector2 dNext = points[i + 1] - points[i];
            float lenPrev = dPrev.Length();
            float lenNext = dNext.Length();
            if (lenPrev > 1e-4f && lenNext > 1e-4f)
            {
                float dot = Vector2.Dot(dPrev / lenPrev, dNext / lenNext);
                if (dot > 0.9999f)
                    continue;
            }
            EmitCone(points[i] + offset, outerR, outVerts);
        }
        EmitCone(points[^1] + offset, outerR, outVerts);
    }

    private static Vector2[] BuildConeDirections()
    {
        // Keep the original angle calculation (including the last vertex at 2 pi).
        var directions = new Vector2[ConeSegments + 1];
        for (int i = 0; i <= ConeSegments; i++)
        {
            float angle = i * (2f * MathF.PI / ConeSegments);
            directions[i] = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
        }
        return directions;
    }

    private static void EmitCone(Vector2 center, float radius, List<ConeVertex> outVerts)
    {
        Vector2 p0 = center + ConeDirections[0] * radius;
        for (int s = 0; s < ConeSegments; s++)
        {
            Vector2 p1 = center + ConeDirections[s + 1] * radius;

            outVerts.Add(new ConeVertex { Pos = center, Dist = 0f });
            outVerts.Add(new ConeVertex { Pos = p0, Dist = SkirtFactor });
            outVerts.Add(new ConeVertex { Pos = p1, Dist = SkirtFactor });
            p0 = p1;
        }
    }

    public void Dispose()
    {
        ClearCache();
        _fbo.Dispose();
        _coneShader.Dispose();
        _compositeShader.Dispose();
        _gl.DeleteBuffer(_quadVbo);
        _gl.DeleteVertexArray(_quadVao);
        _gl.DeleteBuffer(_dynVbo);
        _gl.DeleteVertexArray(_dynVao);
    }
}
