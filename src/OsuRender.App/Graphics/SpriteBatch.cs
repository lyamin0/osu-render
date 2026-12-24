using OsuRender.Core.Settings;
using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.OpenGL;

namespace OsuRender.App.Graphics;

public sealed class SpriteBatch : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex
    {
        public Vector2 Pos;
        public Vector2 Uv;
        public Vector4 Color;
    }

    private const int MaxQuads = 4096;
    private const int MaxVertices = MaxQuads * 4;
    private const int MaxIndices = MaxQuads * 6;

    private readonly GL _gl;
    private readonly GlShader _shader;
    private readonly uint _vao;
    private readonly uint _vbo;
    private readonly uint _ebo;
    private readonly Vertex[] _vertices = new Vertex[MaxVertices];

    public GlTexture WhiteTexture { get; }

    private int _quadCount;
    // Keep painter's order, but upload vertices once per pass instead of once per texture.
    private readonly record struct DrawRun(uint Texture, bool Additive, int FirstQuad);
    private readonly DrawRun[] _runs = new DrawRun[MaxQuads];
    private int _runCount;
    private Matrix4x4 _projection = Matrix4x4.Identity;

    private const string VertexSrc = """
        #version 330 core
        layout(location = 0) in vec2 aPos;
        layout(location = 1) in vec2 aUv;
        layout(location = 2) in vec4 aColor;
        uniform mat4 uProj;
        out vec2 vUv;
        out vec4 vColor;
        void main() {
            vUv = aUv;
            vColor = aColor;
            gl_Position = uProj * vec4(aPos, 0.0, 1.0);
        }
        """;

    private const string FragmentSrc = """
        #version 330 core
        in vec2 vUv;
        in vec4 vColor;
        uniform sampler2D uTex;
        out vec4 FragColor;
        void main() {
            vec4 t = texture(uTex, vUv);
            FragColor = vec4(t.rgb * vColor.rgb * vColor.a, t.a * vColor.a);
        }
        """;

    public unsafe SpriteBatch(GL gl)
    {
        _gl = gl;
        _shader = new GlShader(gl, VertexSrc, FragmentSrc);
        WhiteTexture = GlTexture.CreateWhite1x1(gl);

        _vao = _gl.GenVertexArray();
        _vbo = _gl.GenBuffer();
        _ebo = _gl.GenBuffer();

        _gl.BindVertexArray(_vao);

        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vbo);
        _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(MaxVertices * sizeof(Vertex)), null, BufferUsageARB.StreamDraw);

        uint[] indices = new uint[MaxIndices];
        for (uint i = 0; i < MaxQuads; i++)
        {
            uint v = i * 4;
            uint idx = i * 6;
            indices[idx] = v;
            indices[idx + 1] = v + 1;
            indices[idx + 2] = v + 2;
            indices[idx + 3] = v + 2;
            indices[idx + 4] = v + 3;
            indices[idx + 5] = v;
        }
        _gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, _ebo);
        fixed (uint* pIdx = indices)
            _gl.BufferData(BufferTargetARB.ElementArrayBuffer, (nuint)(indices.Length * sizeof(uint)), pIdx, BufferUsageARB.StaticDraw);

        uint stride = (uint)sizeof(Vertex);
        _gl.EnableVertexAttribArray(0);
        _gl.VertexAttribPointer(0, 2, VertexAttribPointerType.Float, false, stride, (void*)0);
        _gl.EnableVertexAttribArray(1);
        _gl.VertexAttribPointer(1, 2, VertexAttribPointerType.Float, false, stride, (void*)sizeof(Vector2));
        _gl.EnableVertexAttribArray(2);
        _gl.VertexAttribPointer(2, 4, VertexAttribPointerType.Float, false, stride, (void*)(sizeof(Vector2) * 2));

        _gl.BindVertexArray(0);
    }

    public void Begin(Matrix4x4 projection)
    {
        _projection = projection;
        _quadCount = 0;
        _runCount = 0;
    }

    private void StartQuad(uint texture, bool additive)
    {
        if (_quadCount == MaxQuads) Flush();
        if (_runCount == 0 || _runs[_runCount - 1].Texture != texture || _runs[_runCount - 1].Additive != additive)
            _runs[_runCount++] = new DrawRun(texture, additive, _quadCount);
    }

    internal HudStyle? Style { get; private set; }
    private Vector2 _screen, _pivot;
    private Dictionary<string, Vector4>? _bounds;
    private string _element = "";

    internal readonly struct HudScope(SpriteBatch batch) : IDisposable
    {
        public void Dispose()
        {
            batch.Style = null;
            batch._bounds = null;
        }
    }

    internal HudScope Element(HudLayout hud, string name, int w, int h)
    {
        _element = name;
        _bounds = hud.Bounds;
        Style = hud.For(h > w).GetValueOrDefault(name);
        _screen = new(w, h);
        _pivot = _screen * (h > w ? name switch
        {
            "Combo" => new Vector2(.8f, .22f),
            "Accuracy" => new Vector2(.5f, .22f),
            "LivePp" => new Vector2(.2f, .22f),
            "PlayerName" or "HpBar" => new Vector2(.5f, .13f),
            _ => new Vector2(.5f, .8f)
        } : name switch
        {
            "Score" or "Accuracy" or "Mods" => Vector2.UnitX,
            "Combo" => Vector2.UnitY,
            "HitError" or "StrainGraph" or "ProgressBar" => new Vector2(.5f, 1),
            "KeyOverlay" => new Vector2(1, .5f),
            _ => Vector2.Zero
        });
        return new(this);
    }

    private void Transform(ref Vector2 pos, ref Vector2 size, ref Vector4 color, bool centered)
    {
        if (Style is { } style)
        {
            if (style.Scale != 1) pos = _pivot + (pos - _pivot) * style.Scale;
            pos += _screen * new Vector2(style.X, style.Y);
            size *= style.Scale;
            color *= new Vector4(style.R, style.G, style.B, style.Alpha);
        }
        if (_bounds == null) return;
        var a = centered ? pos - size * .5f : pos;
        var b = a + size;
        if (_bounds.TryGetValue(_element, out var r))
        {
            a = Vector2.Min(a, new(r.X, r.Y));
            b = Vector2.Max(b, new(r.Z, r.W));
        }
        _bounds[_element] = new(a.X, a.Y, b.X, b.Y);
    }

    public void Draw(GlTexture tex, Vector2 center, Vector2 size, Vector4 color, float rotationRad = 0f, bool additive = false, bool flipX = false, bool flipY = false)
    {
        if (Style != null || _bounds != null) Transform(ref center, ref size, ref color, true);
        if (color.W <= 0.001f || size.X <= 0f || size.Y <= 0f) return;

        StartQuad(tex.Handle, additive);

        float hw = size.X * 0.5f;
        float hh = size.Y * 0.5f;

        Vector2 p0, p1, p2, p3;
        if (MathF.Abs(rotationRad) < 1e-5f)
        {
            p0 = new Vector2(center.X - hw, center.Y - hh);
            p1 = new Vector2(center.X + hw, center.Y - hh);
            p2 = new Vector2(center.X + hw, center.Y + hh);
            p3 = new Vector2(center.X - hw, center.Y + hh);
        }
        else
        {
            float c = MathF.Cos(rotationRad);
            float s = MathF.Sin(rotationRad);
            p0 = center + Rotate(-hw, -hh, c, s);
            p1 = center + Rotate(hw, -hh, c, s);
            p2 = center + Rotate(hw, hh, c, s);
            p3 = center + Rotate(-hw, hh, c, s);
        }

        float u0 = flipX ? 1f : 0f;
        float u1 = flipX ? 0f : 1f;
        float v0 = flipY ? 1f : 0f;
        float v1 = flipY ? 0f : 1f;

        int v = _quadCount * 4;
        _vertices[v] = new Vertex { Pos = p0, Uv = new Vector2(u0, v0), Color = color };
        _vertices[v + 1] = new Vertex { Pos = p1, Uv = new Vector2(u1, v0), Color = color };
        _vertices[v + 2] = new Vertex { Pos = p2, Uv = new Vector2(u1, v1), Color = color };
        _vertices[v + 3] = new Vertex { Pos = p3, Uv = new Vector2(u0, v1), Color = color };
        _quadCount++;
    }

    public void DrawRect(Vector2 topLeft, Vector2 size, Vector4 color, bool additive = false)
    {
        Draw(WhiteTexture, topLeft + size * 0.5f, size, color, 0f, additive);
    }

    public void DrawSubRect(GlTexture tex, Vector2 topLeft, Vector2 size, Vector2 uv0, Vector2 uv1, Vector4 color, bool additive = false)
    {
        if (Style != null || _bounds != null) Transform(ref topLeft, ref size, ref color, false);
        if (color.W <= 0.001f || size.X <= 0f || size.Y <= 0f) return;

        StartQuad(tex.Handle, additive);

        int v = _quadCount * 4;
        _vertices[v] = new Vertex { Pos = topLeft, Uv = new Vector2(uv0.X, uv0.Y), Color = color };
        _vertices[v + 1] = new Vertex { Pos = new Vector2(topLeft.X + size.X, topLeft.Y), Uv = new Vector2(uv1.X, uv0.Y), Color = color };
        _vertices[v + 2] = new Vertex { Pos = topLeft + size, Uv = new Vector2(uv1.X, uv1.Y), Color = color };
        _vertices[v + 3] = new Vertex { Pos = new Vector2(topLeft.X, topLeft.Y + size.Y), Uv = new Vector2(uv0.X, uv1.Y), Color = color };
        _quadCount++;
    }

    private static Vector2 Rotate(float x, float y, float c, float s) => new(x * c - y * s, x * s + y * c);

    public unsafe void Flush()
    {
        if (_quadCount == 0) return;

        _gl.Disable(EnableCap.DepthTest);
        _gl.Enable(EnableCap.Blend);

        _shader.Use();
        _shader.SetMatrix4("uProj", _projection);
        _shader.SetInt("uTex", 0);

        _gl.ActiveTexture(TextureUnit.Texture0);

        _gl.BindVertexArray(_vao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vbo);
        fixed (Vertex* pVerts = _vertices)
        {
            // Orphan VBO each flush to avoid GPU pipeline stalls on synchronized subdata writes
            _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(_quadCount * 4 * sizeof(Vertex)), pVerts, BufferUsageARB.StreamDraw);
        }
        for (int i = 0; i < _runCount; i++)
        {
            var run = _runs[i];
            int end = i + 1 == _runCount ? _quadCount : _runs[i + 1].FirstQuad;
            if (i == 0 || run.Additive != _runs[i - 1].Additive)
                _gl.BlendFunc(BlendingFactor.One, run.Additive ? BlendingFactor.One : BlendingFactor.OneMinusSrcAlpha);
            _gl.BindTexture(TextureTarget.Texture2D, run.Texture);
            _gl.DrawElements(PrimitiveType.Triangles, (uint)((end - run.FirstQuad) * 6),
                DrawElementsType.UnsignedInt, (void*)(run.FirstQuad * 6 * sizeof(uint)));
        }
        _gl.BindVertexArray(0);

        _runCount = 0;
        _quadCount = 0;
    }

    public void Dispose()
    {
        WhiteTexture.Dispose();
        _shader.Dispose();
        _gl.DeleteBuffer(_vbo);
        _gl.DeleteBuffer(_ebo);
        _gl.DeleteVertexArray(_vao);
    }
}
