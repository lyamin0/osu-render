using System.Numerics;
using Silk.NET.OpenGL;
using OsuRender.Core.Skinning;

namespace OsuRender.App.Graphics;

public sealed class SkinResources : IDisposable
{
    public SkinData Data { get; }
    private readonly Dictionary<string, GlTexture[]> _textures = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<GlTexture> _scratchGlyphs = new(32);
    private readonly Dictionary<(string Prefix, char Glyph), GlTexture?> _glyphCache = new();

    public SkinResources(GL gl, SkinData data)
    {
        Data = data;
        foreach (var (key, imgs) in data.Textures)
        {
            var arr = new GlTexture[imgs.Length];
            for (int i = 0; i < imgs.Length; i++)
                arr[i] = GlTexture.FromSkinImage(gl, imgs[i]);
            _textures[key] = arr;
        }
    }

    public GlTexture? Get(string key) =>
        _textures.TryGetValue(key, out var arr) && arr.Length > 0 ? arr[0] : null;

    public GlTexture? GetAnimated(string key, double elapsedMs, bool loop = true, double? defaultFps = null)
    {
        if (!_textures.TryGetValue(key, out var arr) || arr.Length == 0)
            return null;
        if (arr.Length == 1) return arr[0];

        double fps = Data.Config.AnimationFramerate > 0
            ? Data.Config.AnimationFramerate
            : (defaultFps ?? arr.Length);
        double frameDuration = 1000.0 / Math.Max(1.0, fps);
        int idx = (int)Math.Floor(Math.Max(0.0, elapsedMs) / frameDuration);
        idx = loop ? idx % arr.Length : Math.Min(idx, arr.Length - 1);
        return arr[idx];
    }

    public GlTexture[]? GetFrames(string key) =>
        _textures.TryGetValue(key, out var arr) ? arr : null;

    public void DrawCenteredNumber(
        SpriteBatch batch,
        string prefix,
        int overlap,
        int number,
        Vector2 center,
        float scale,
        Vector4 color)
    {
        string text = number.ToString();
        DrawAlignedString(batch, prefix, overlap, text, center, scale, color, alignRight: false, centerAlign: true);
    }

    public void DrawScoreString(
        SpriteBatch batch,
        string prefix,
        int overlap,
        string text,
        Vector2 anchor,
        float scale,
        Vector4 color,
        bool alignRight = false,
        bool centerAlign = false)
    {
        DrawAlignedString(batch, prefix, overlap, text, anchor, scale, color, alignRight, centerAlign);
    }

    private void DrawAlignedString(
        SpriteBatch batch,
        string prefix,
        int overlap,
        string text,
        Vector2 anchor,
        float scale,
        Vector4 color,
        bool alignRight,
        bool centerAlign)
    {
        _scratchGlyphs.Clear();
        float totalW = 0f;
        float prevW = 0f;
        for (int i = 0; i < text.Length; i++)
        {
            var tex = ResolveGlyph(prefix, text[i]);
            if (tex == null) continue;
            _scratchGlyphs.Add(tex);
            float w = tex.LogicalWidth * scale;
            // Prevent extreme negative/positive overlap from collapsing glyphs like '%' or '.' completely
            float effOverlap = _scratchGlyphs.Count > 1 ? Math.Min(overlap * scale, Math.Min(prevW, w) * 0.85f) : 0f;
            totalW += w - effOverlap;
            prevW = w;
        }

        if (_scratchGlyphs.Count == 0) return;

        float x = centerAlign ? anchor.X - totalW * 0.5f :
                  alignRight ? anchor.X - totalW : anchor.X;

        for (int i = 0; i < _scratchGlyphs.Count; i++)
        {
            var g = _scratchGlyphs[i];
            float w = g.LogicalWidth * scale;
            float h = g.LogicalHeight * scale;
            batch.Draw(g, new Vector2(x + w * 0.5f, anchor.Y), new Vector2(w, h), color);
            if (i + 1 < _scratchGlyphs.Count)
            {
                float nextW = _scratchGlyphs[i + 1].LogicalWidth * scale;
                float effOverlap = Math.Min(overlap * scale, Math.Min(w, nextW) * 0.85f);
                x += w - effOverlap;
            }
        }
    }

    private GlTexture? ResolveGlyph(string prefix, char ch)
    {
        if (_glyphCache.TryGetValue((prefix, ch), out var glyph)) return glyph;
        string suffix = ch switch
        {
            '.' => "dot",
            '%' => "percent",
            'x' => "x",
            ',' => "comma",
            _ => ch.ToString()
        };
        return _glyphCache[(prefix, ch)] = Get($"{prefix}-{suffix}")
            ?? Get($"{Data.Config.ScorePrefix}-{suffix}")
            ?? Get($"default-{suffix}")
            ?? Get($"score-{suffix}");
    }

    public void Dispose()
    {
        foreach (var arr in _textures.Values)
            foreach (var tex in arr)
                tex.Dispose();
        _textures.Clear();
        _glyphCache.Clear();
    }
}
