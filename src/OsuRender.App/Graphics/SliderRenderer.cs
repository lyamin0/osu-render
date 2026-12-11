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
        public float Dist; // 0 = centerline, 1 = outer edge
    }

    private sealed class CachedMesh : IDisposable
    {
        public uint Vao;
        public uint Vbo;
        public int VertexCount;
        private readonly GL _gl;

        public CachedMesh(GL gl, uint vao, uint vbo, int count)
        {
            _gl = gl;
            Vao = vao;
            Vbo = vbo;
            VertexCount = count;
        }

        public void Dispose()
        {
            _gl.DeleteBuffer(Vbo);
            _gl.DeleteVertexArray(Vao);
        }
    }

    private const int ConeSegments = 36;

    private readonly GL _gl;
    private readonly GlShader _coneShader;
    private readonly GlShader _compositeShader;
    private GlFramebuffer _fbo;

    private readonly uint _quadVao;
    private readonly uint _quadVbo;
    private readonly uint _dynVao;
    private readonly uint _dynVbo;
    private readonly Dictionary<Slider, CachedMesh> _meshCache = new();
    private readonly List<ConeVertex> _scratchVerts = new(4096);

    private const string ConeVert = """
        #version 330 core
        layout(location = 0) in vec2 aPos;
        layout(location = 1) in float aDist;
        uniform mat4 uProj;
        out float vDist;
        void main() {
            vDist = aDist;
            vec4 p = uProj * vec4(aPos, 0.0, 1.0);
            gl_Position = vec4(p.xy, aDist * 2.0 - 1.0, 1.0);
        }
        """;

    private const string ConeFrag = """
        #version 330 core
        in float vDist;
        out vec4 FragColor;
        void main() {
            FragColor = vec4(1.0 - vDist, 0.0, 0.0, 1.0);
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
        out vec4 FragColor;
        void main() {
            float r = texture(uSliderTex, vUv).r;
            if (r <= 0.0005) discard;
            float dist = 1.0 - r; // 0 = center, 1 = outer edge

            // Screen-space derivative anti-aliasing: 1px crisp edges at every resolution (720p..4K)
            float aa = clamp(fwidth(dist) * 1.15, 0.006, 0.025);
            const float borderStart = 0.885;

            float edgeAlpha = 1.0 - smoothstep(1.0 - aa, 1.0, dist);
            float borderMix = smoothstep(borderStart - aa, borderStart + aa, dist);

            // Authentic osu!stable SliderStyle 2 gradient (darker outer track, subtle lighter center)
            float innerT = clamp(dist / borderStart, 0.0, 1.0);
            vec3 innerCol = mix(uTrackColor.rgb * 0.78, uTrackColor.rgb * 0.42, innerT * innerT);
            vec4 body = vec4(innerCol, 0.72);
            vec4 border = vec4(uBorderColor.rgb, 0.98);

            vec4 col = mix(body, border, borderMix);
            col.a *= edgeAlpha * uAlpha;
            FragColor = col;
        }
        """;

    public unsafe SliderRenderer(GL gl, int width, int height)
    {
        _gl = gl;
        _coneShader = new GlShader(gl, ConeVert, ConeFrag);
        _compositeShader = new GlShader(gl, CompositeVert, CompositeFrag);
        _fbo = new GlFramebuffer(gl, width, height, samples: 0, withDepth: true);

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
        _fbo = new GlFramebuffer(_gl, width, height, samples: 0, withDepth: true);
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
        float alpha)
    {
        if (alpha <= 0.002f) return;
        Resize(targetWidth, targetHeight);

        Vector2 offset = new(slider.StackHeight * stackOffset);

        // 1. Render slider geometry into offscreen depth FBO
        _fbo.Bind();
        _gl.Disable(EnableCap.Blend);
        _gl.Enable(EnableCap.DepthTest);
        _gl.DepthMask(true);
        _gl.DepthFunc(DepthFunction.Less);
        _gl.ClearColor(0f, 0f, 0f, 0f);
        _gl.ClearDepth(1.0f);
        _gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);

        _coneShader.Use();
        _coneShader.SetMatrix4("uProj", playfieldProjection);

        if (snakeProgress < 0.999)
        {
            var pts = slider.Path.GetPathRange(0.0, Math.Max(0.01, snakeProgress));
            BuildMeshVertices(pts, offset, radius, _scratchVerts);
            if (_scratchVerts.Count > 0)
            {
                _gl.BindVertexArray(_dynVao);
                _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _dynVbo);
                fixed (ConeVertex* pVerts = CollectionsMarshal.AsSpan(_scratchVerts))
                {
                    _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(_scratchVerts.Count * sizeof(ConeVertex)), pVerts, BufferUsageARB.StreamDraw);
                }
                _gl.DrawArrays(PrimitiveType.Triangles, 0, (uint)_scratchVerts.Count);
            }
        }
        else
        {
            var mesh = GetOrCreateStaticMesh(slider, offset, radius);
            if (mesh.VertexCount > 0)
            {
                _gl.BindVertexArray(mesh.Vao);
                _gl.DrawArrays(PrimitiveType.Triangles, 0, (uint)mesh.VertexCount);
            }
        }

        // 2. Composite slider FBO back onto target FBO
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, targetFbo);
        _gl.Viewport(0, 0, (uint)targetWidth, (uint)targetHeight);
        _gl.Disable(EnableCap.DepthTest);
        _gl.Enable(EnableCap.Blend);
        _gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);

        _compositeShader.Use();
        _compositeShader.SetInt("uSliderTex", 0);
        _compositeShader.SetVector4("uTrackColor", trackColor);
        _compositeShader.SetVector4("uBorderColor", borderColor);
        _compositeShader.SetFloat("uAlpha", alpha);

        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.BindTexture(TextureTarget.Texture2D, _fbo.ColorTexture);

        _gl.BindVertexArray(_quadVao);
        _gl.DrawArrays(PrimitiveType.Triangles, 0, 6);
        _gl.BindVertexArray(0);
    }

    private unsafe CachedMesh GetOrCreateStaticMesh(Slider slider, Vector2 offset, float radius)
    {
        if (_meshCache.TryGetValue(slider, out var cached))
            return cached;

        BuildMeshVertices(slider.Path.Points, offset, radius, _scratchVerts);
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

        cached = new CachedMesh(_gl, vao, vbo, _scratchVerts.Count);
        _meshCache[slider] = cached;
        return cached;
    }

    private static void BuildMeshVertices(IReadOnlyList<Vector2> points, Vector2 offset, float radius, List<ConeVertex> outVerts)
    {
        outVerts.Clear();
        if (points.Count == 0) return;

        // Exact osu!stable visual slider radius matching 128px hitcircle overlay outer border
        float r = radius * 0.97f;

        if (points.Count == 1)
        {
            EmitCone(points[0] + offset, r, outVerts);
            return;
        }

        for (int i = 0; i < points.Count - 1; i++)
        {
            Vector2 p0 = points[i] + offset;
            Vector2 p1 = points[i + 1] + offset;
            Vector2 d = p1 - p0;
            float len = d.Length();
            if (len < 1e-4f) continue;

            Vector2 n = new(-d.Y / len * r, d.X / len * r);

            // Left half-ribbon (centerline z=0 to outer +n z=1)
            outVerts.Add(new ConeVertex { Pos = p0, Dist = 0f });
            outVerts.Add(new ConeVertex { Pos = p0 + n, Dist = 1f });
            outVerts.Add(new ConeVertex { Pos = p1 + n, Dist = 1f });

            outVerts.Add(new ConeVertex { Pos = p0, Dist = 0f });
            outVerts.Add(new ConeVertex { Pos = p1 + n, Dist = 1f });
            outVerts.Add(new ConeVertex { Pos = p1, Dist = 0f });

            // Right half-ribbon (centerline z=0 to outer -n z=1)
            outVerts.Add(new ConeVertex { Pos = p0, Dist = 0f });
            outVerts.Add(new ConeVertex { Pos = p1 - n, Dist = 1f });
            outVerts.Add(new ConeVertex { Pos = p0 - n, Dist = 1f });

            outVerts.Add(new ConeVertex { Pos = p0, Dist = 0f });
            outVerts.Add(new ConeVertex { Pos = p1, Dist = 0f });
            outVerts.Add(new ConeVertex { Pos = p1 - n, Dist = 1f });
        }

        // Emit caps/joins at vertices
        for (int i = 0; i < points.Count; i++)
        {
            EmitCone(points[i] + offset, r, outVerts);
        }
    }

    private static void EmitCone(Vector2 center, float radius, List<ConeVertex> outVerts)
    {
        for (int s = 0; s < ConeSegments; s++)
        {
            float a0 = s * (2f * MathF.PI / ConeSegments);
            float a1 = (s + 1) * (2f * MathF.PI / ConeSegments);
            Vector2 p0 = center + new Vector2(MathF.Cos(a0), MathF.Sin(a0)) * radius;
            Vector2 p1 = center + new Vector2(MathF.Cos(a1), MathF.Sin(a1)) * radius;

            outVerts.Add(new ConeVertex { Pos = center, Dist = 0f });
            outVerts.Add(new ConeVertex { Pos = p0, Dist = 1f });
            outVerts.Add(new ConeVertex { Pos = p1, Dist = 1f });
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
