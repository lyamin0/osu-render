using System.Numerics;
using Silk.NET.OpenGL;
using OsuRender.Core.Skinning;

namespace OsuRender.App.Graphics;

public sealed class SkinResources : IDisposable
{
    public SkinData Data { get; }
    private readonly Dictionary<string, GlTexture[]> _textures = new(StringComparer.OrdinalIgnoreCase);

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

    public GlTexture? GetAnimated(string key, double elapsedMs, bool loop = true)
    {
        if (!_textures.TryGetValue(key, out var arr) || arr.Length == 0)
            return null;
        if (arr.Length == 1) return arr[0];

        double fps = Data.Config.AnimationFramerate > 0 ? Data.Config.AnimationFramerate : arr.Length;
        double frameDuration = 1000.0 / fps;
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
        var glyphs = new List<GlTexture>(text.Length);
        float totalW = 0f;
        for (int i = 0; i < text.Length; i++)
        {
            var tex = ResolveGlyph(prefix, text[i]);
            if (tex == null) continue;
            glyphs.Add(tex);
            totalW += tex.LogicalWidth * scale;
            if (i > 0) totalW -= overlap * scale;
        }

        if (glyphs.Count == 0) return;

        float x = centerAlign ? anchor.X - totalW * 0.5f :
                  alignRight ? anchor.X - totalW : anchor.X;

        for (int i = 0; i < glyphs.Count; i++)
        {
            var g = glyphs[i];
            float w = g.LogicalWidth * scale;
            float h = g.LogicalHeight * scale;
            batch.Draw(g, new Vector2(x + w * 0.5f, anchor.Y), new Vector2(w, h), color);
            x += w - overlap * scale;
        }
    }

    private GlTexture? ResolveGlyph(string prefix, char ch)
    {
        string suffix = ch switch
        {
            '.' => "dot",
            '%' => "percent",
            'x' => "x",
            ',' => "comma",
            _ => ch.ToString()
        };
        return Get($"{prefix}-{suffix}") ?? Get($"default-{suffix}") ?? Get($"score-{suffix}");
    }

    public void Dispose()
    {
        foreach (var arr in _textures.Values)
            foreach (var tex in arr)
                tex.Dispose();
        _textures.Clear();
    }
}
