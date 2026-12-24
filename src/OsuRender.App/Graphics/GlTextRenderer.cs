using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Numerics;
using Silk.NET.OpenGL;

namespace OsuRender.App.Graphics;

/// <summary>
/// Renders crisp TrueType UI text into cached OpenGL textures using Windows GDI+ (Segoe UI).
/// </summary>
public sealed class GlTextRenderer : IDisposable
{
    private readonly GL _gl;
    private readonly Dictionary<(int Font, int Size, bool Bold, string Text), GlTexture> _cache = new();
    private readonly Dictionary<(int Font, int Size, bool Bold, char Glyph), GlTexture> _glyphCache = new();
    private readonly List<GlTexture> _scratchGlyphs = new(32);
    private const int MaxCacheEntries = 256;

    public GlTextRenderer(GL gl)
    {
        _gl = gl;
    }

    public void DrawText(
        SpriteBatch batch,
        string text,
        Vector2 anchor,
        float fontSizePx,
        Vector4 color,
        bool centerX = false,
        bool rightAlign = false,
        bool bold = false,
        bool shadow = true)
    {
        if (string.IsNullOrEmpty(text) || color.W <= 0.001f) return;

        // Quantize font size to integer px so cache hits nicely
        int sizeKey = Math.Clamp((int)MathF.Round(fontSizePx), 10, 160);
        var key = (batch.Style?.Font ?? 0, sizeKey, bold, text);

        if (!_cache.TryGetValue(key, out var tex))
        {
            if (_cache.Count + _glyphCache.Count >= MaxCacheEntries)
            {
                // A pending draw run can still refer to these texture handles.
                batch.Flush();
                ClearTextures();
            }
            tex = RasterizeText(key.Item1, text, sizeKey, bold);
            _cache[key] = tex;
        }

        float scale = fontSizePx / sizeKey;
        float w = tex.Width * scale;
        float h = tex.Height * scale;
        float cx = centerX ? anchor.X : rightAlign ? anchor.X - w * 0.5f : anchor.X + w * 0.5f;
        float cy = anchor.Y;

        if (shadow && batch.Style?.Shadow != false)
        {
            float off = Math.Max(1f, fontSizePx * 0.07f);
            batch.Draw(tex, new Vector2(cx + off, cy + off), new Vector2(w, h), new Vector4(0f, 0f, 0f, color.W * 0.65f));
        }
        batch.Draw(tex, new Vector2(cx, cy), new Vector2(w, h), color);
    }

    public void DrawNumericString(
        SpriteBatch batch,
        string text,
        Vector2 anchor,
        float fontSizePx,
        Vector4 color,
        bool centerX = false,
        bool rightAlign = false,
        bool bold = false,
        bool shadow = true)
    {
        if (string.IsNullOrEmpty(text) || color.W <= 0.001f) return;

        // Render per-character from cached glyph textures so numbers don't thrash the cache every frame
        int sizeKey = Math.Clamp((int)MathF.Round(fontSizePx), 10, 160);
        float scale = fontSizePx / sizeKey;

        _scratchGlyphs.Clear();
        float totalW = 0f;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            var key = (batch.Style?.Font ?? 0, sizeKey, bold, c);
            if (!_glyphCache.TryGetValue(key, out var tex))
            {
                tex = RasterizeText(key.Item1, c.ToString(), sizeKey, bold, tight: true);
                _glyphCache[key] = tex;
            }
            _scratchGlyphs.Add(tex);
            totalW += tex.Width * scale * 0.85f;
        }

        float x = centerX ? anchor.X - totalW * 0.5f : rightAlign ? anchor.X - totalW : anchor.X;
        for (int i = 0; i < _scratchGlyphs.Count; i++)
        {
            var g = _scratchGlyphs[i];
            float w = g.Width * scale;
            float h = g.Height * scale;
            float adv = w * 0.85f;
            if (shadow && batch.Style?.Shadow != false)
                batch.Draw(g, new Vector2(x + adv * 0.5f + 1.5f, anchor.Y + 1.5f), new Vector2(w, h), new Vector4(0, 0, 0, color.W * 0.6f));
            batch.Draw(g, new Vector2(x + adv * 0.5f, anchor.Y), new Vector2(w, h), color);
            x += adv;
        }
    }

    private GlTexture RasterizeText(int fontIndex, string text, int fontSizePx, bool bold, bool tight = false)
    {
        using var font = new Font(OsuRender.Core.Settings.HudStyle.Fonts[fontIndex], fontSizePx, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        using var measureBmp = new Bitmap(1, 1, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var measureG = System.Drawing.Graphics.FromImage(measureBmp);
        measureG.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        using var fmt = StringFormat.GenericTypographic;
        fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
        var sz = measureG.MeasureString(text, font, 4096, fmt);

        int pad = tight ? 2 : 6;
        int w = Math.Max(4, (int)Math.Ceiling(sz.Width) + pad * 2);
        int h = Math.Max(4, (int)Math.Ceiling(sz.Height) + 4);

        using var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = System.Drawing.Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var brush = new SolidBrush(Color.White);
        g.DrawString(text, font, brush, pad, 2, fmt);

        var rect = new Rectangle(0, 0, w, h);
        var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        byte[] rgba = new byte[w * h * 4];
        unsafe
        {
            byte* src = (byte*)data.Scan0;
            for (int y = 0; y < h; y++)
            {
                byte* row = src + y * data.Stride;
                for (int x = 0; x < w; x++)
                {
                    int dst = (y * w + x) * 4;
                    // BGRA -> RGBA
                    rgba[dst] = row[x * 4 + 2];
                    rgba[dst + 1] = row[x * 4 + 1];
                    rgba[dst + 2] = row[x * 4];
                    rgba[dst + 3] = row[x * 4 + 3];
                }
            }
        }
        bmp.UnlockBits(data);
        return new GlTexture(_gl, w, h, rgba, is2x: false, mipmaps: false);
    }

    public void Dispose() => ClearTextures();

    private void ClearTextures()
    {
        foreach (var tex in _cache.Values) tex.Dispose();
        foreach (var tex in _glyphCache.Values) tex.Dispose();
        _cache.Clear();
        _glyphCache.Clear();
    }
}
