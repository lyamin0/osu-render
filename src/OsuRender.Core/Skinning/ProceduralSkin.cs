using System.Numerics;

namespace OsuRender.Core.Skinning;

/// <summary>
/// Generates clean procedural RGBA textures for every skin element so rendering works
/// even without any skin files or when a user skin omits specific elements.
/// </summary>
public static class ProceduralSkin
{
    public static void PopulateMissingDefaults(SkinData skin)
    {
        Ensure(skin, "hitcircle", () => MakeCircleFill(256, 256, 118, 0.85f));
        Ensure(skin, "hitcircleoverlay", () => MakeRing(256, 256, 118, 12f, new Vector4(1, 1, 1, 0.95f)));
        Ensure(skin, "approachcircle", () => MakeRing(256, 256, 118, 8f, new Vector4(1, 1, 1, 0.95f)));
        if (!skin.Textures.ContainsKey("sliderb") && !skin.Textures.ContainsKey("sliderb0"))
            skin.Textures["sliderb0"] = new[] { MakeSliderBall(128) };
        Ensure(skin, "sliderfollowcircle", () => MakeFollowCircle(256));
        Ensure(skin, "sliderscorepoint", () => MakeDisc(32, 10, new Vector4(1, 1, 1, 0.95f)));
        Ensure(skin, "reversearrow", () => MakeArrow(128));

        // Only populate procedural cursor/cursormiddle/cursortrail if the skin has NO cursor at all!
        // Real osu! skins frequently omit cursormiddle.png intentionally.
        if (!skin.Textures.ContainsKey("cursor"))
        {
            skin.Textures["cursor"] = new[] { MakeCursor(128) };
            Ensure(skin, "cursormiddle", () => MakeDisc(32, 8, new Vector4(1, 1, 1, 1)));
            Ensure(skin, "cursortrail", () => MakeSoftGlow(64, new Vector4(0.45f, 0.85f, 1.0f, 0.7f)));
        }

        Ensure(skin, "spinner-circle", () => MakeSpinnerRing(512));
        Ensure(skin, "spinner-approachcircle", () => MakeRing(512, 512, 240, 6f, new Vector4(0.6f, 0.9f, 1f, 0.9f)));

        Ensure(skin, "hit0", () => MakeCross(128, new Vector4(1f, 0.25f, 0.25f, 1f)));
        Ensure(skin, "hit50", () => MakeLabelBadge(128, 64, new Vector4(1f, 0.7f, 0.2f, 1f), "50"));
        Ensure(skin, "hit100", () => MakeLabelBadge(128, 64, new Vector4(0.35f, 0.95f, 0.45f, 1f), "100"));
        Ensure(skin, "hit300", () => MakeLabelBadge(128, 64, new Vector4(0.4f, 0.88f, 1f, 0.0f), "")); // osu! hides 300 by default or subtle

        // Digits 0..9 for hitcircle (default-*), score (score-*), combo (combo-*)
        string hcPrefix = skin.Config.HitCirclePrefix;
        string scPrefix = skin.Config.ScorePrefix;
        string cbPrefix = skin.Config.ComboPrefix;

        for (int d = 0; d <= 9; d++)
        {
            char ch = (char)('0' + d);
            Ensure(skin, $"{hcPrefix}-{d}", () => MakeGlyph(64, 80, ch));
            Ensure(skin, $"{scPrefix}-{d}", () => MakeGlyph(48, 64, ch));
            if (!cbPrefix.Equals(scPrefix, StringComparison.OrdinalIgnoreCase) && !skin.Textures.ContainsKey($"{scPrefix}-{d}"))
                Ensure(skin, $"{cbPrefix}-{d}", () => MakeGlyph(48, 64, ch));
        }
        Ensure(skin, $"{scPrefix}-dot", () => MakeGlyph(24, 64, '.'));
        Ensure(skin, $"{scPrefix}-percent", () => MakeGlyph(48, 64, '%'));
        Ensure(skin, $"{scPrefix}-x", () => MakeGlyph(40, 64, 'x'));
        Ensure(skin, $"{scPrefix}-comma", () => MakeGlyph(24, 64, ','));
        if (!cbPrefix.Equals(scPrefix, StringComparison.OrdinalIgnoreCase) && !skin.Textures.ContainsKey($"{scPrefix}-x"))
            Ensure(skin, $"{cbPrefix}-x", () => MakeGlyph(40, 64, 'x'));
    }

    private static void Ensure(SkinData skin, string key, Func<SkinImage> factory)
    {
        if (!skin.Textures.ContainsKey(key))
            skin.Textures[key] = new[] { factory() };
    }

    private static SkinImage MakeCircleFill(int w, int h, float radius, float centerAlpha)
    {
        byte[] px = new byte[w * h * 4];
        float cx = w * 0.5f, cy = h * 0.5f;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            float d = MathF.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
            float edge = Math.Clamp(radius - d, 0f, 1.5f) / 1.5f;
            if (edge <= 0) continue;
            float t = d / radius;
            float shade = 1.0f - 0.25f * t * t;
            float a = edge * centerAlpha;
            int idx = (y * w + x) * 4;
            px[idx] = (byte)(255 * shade);
            px[idx + 1] = (byte)(255 * shade);
            px[idx + 2] = (byte)(255 * shade);
            px[idx + 3] = (byte)(255 * a);
        }
        return new SkinImage(w, h, px, Is2x: true);
    }

    private static SkinImage MakeRing(int w, int h, float radius, float thickness, Vector4 color)
    {
        byte[] px = new byte[w * h * 4];
        float cx = w * 0.5f, cy = h * 0.5f;
        float halfT = thickness * 0.5f;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            float d = MathF.Abs(MathF.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) - radius);
            float a = Math.Clamp(halfT + 1.5f - d, 0f, 1.5f) / 1.5f;
            if (a <= 0) continue;
            int idx = (y * w + x) * 4;
            px[idx] = (byte)(color.X * 255);
            px[idx + 1] = (byte)(color.Y * 255);
            px[idx + 2] = (byte)(color.Z * 255);
            px[idx + 3] = (byte)(color.W * a * 255);
        }
        return new SkinImage(w, h, px, Is2x: true);
    }

    private static SkinImage MakeSliderBall(int size)
    {
        byte[] px = new byte[size * size * 4];
        float c = size * 0.5f;
        float r = size * 0.45f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float d = MathF.Sqrt((x - c) * (x - c) + (y - c) * (y - c));
            float a = Math.Clamp(r - d, 0f, 1.5f) / 1.5f;
            if (a <= 0) continue;
            float ring = d > r - 6f ? 1f : 0.25f;
            int idx = (y * size + x) * 4;
            px[idx] = (byte)(255 * ring);
            px[idx + 1] = (byte)(255 * ring);
            px[idx + 2] = (byte)(255 * ring);
            px[idx + 3] = (byte)(a * 235);
        }
        return new SkinImage(size, size, px, Is2x: true);
    }

    private static SkinImage MakeFollowCircle(int size)
    {
        byte[] px = new byte[size * size * 4];
        float c = size * 0.5f;
        float r = size * 0.47f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float d = MathF.Sqrt((x - c) * (x - c) + (y - c) * (y - c));
            float outer = Math.Clamp(r - d, 0f, 1.5f) / 1.5f;
            if (outer <= 0) continue;
            float ringAlpha = Math.Clamp(5f - MathF.Abs(d - (r - 4f)), 0f, 1.5f) / 1.5f;
            float fillAlpha = d < r - 4f ? 0.14f : 0f;
            float a = MathF.Max(ringAlpha * 0.9f, fillAlpha) * outer;
            int idx = (y * size + x) * 4;
            px[idx] = 255;
            px[idx + 1] = 255;
            px[idx + 2] = 255;
            px[idx + 3] = (byte)(a * 255);
        }
        return new SkinImage(size, size, px, Is2x: true);
    }

    private static SkinImage MakeDisc(int size, float radius, Vector4 color)
    {
        byte[] px = new byte[size * size * 4];
        float c = size * 0.5f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float d = MathF.Sqrt((x - c) * (x - c) + (y - c) * (y - c));
            float a = Math.Clamp(radius - d, 0f, 1.5f) / 1.5f;
            if (a <= 0) continue;
            int idx = (y * size + x) * 4;
            px[idx] = (byte)(color.X * 255);
            px[idx + 1] = (byte)(color.Y * 255);
            px[idx + 2] = (byte)(color.Z * 255);
            px[idx + 3] = (byte)(color.W * a * 255);
        }
        return new SkinImage(size, size, px, Is2x: true);
    }

    private static SkinImage MakeArrow(int size)
    {
        byte[] px = new byte[size * size * 4];
        float c = size * 0.5f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dx = x - c;
            float dy = MathF.Abs(y - c);
            // Right-pointing chevron
            float d1 = MathF.Abs((dx + dy) - 18f);
            float d2 = MathF.Abs((dx - dy) + 18f);
            bool inWing = dx >= -16 && dx <= 22 && dy <= 28;
            float dist = MathF.Min(d1, inWing ? MathF.Abs(dx + dy - 18f) : 100f);
            if (dx < 0 && dy < 4.5f && dx > -24) dist = MathF.Min(dist, dy);
            float a = Math.Clamp(4.5f - dist, 0f, 1.5f) / 1.5f;
            if (a <= 0 || !inWing && !(dx < 0 && dx > -24 && dy < 5f)) continue;
            int idx = (y * size + x) * 4;
            px[idx] = 255; px[idx + 1] = 255; px[idx + 2] = 255; px[idx + 3] = (byte)(a * 240);
        }
        return new SkinImage(size, size, px, Is2x: true);
    }

    private static SkinImage MakeCursor(int size)
    {
        byte[] px = new byte[size * size * 4];
        float c = size * 0.5f;
        float rOuter = size * 0.36f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float d = MathF.Sqrt((x - c) * (x - c) + (y - c) * (y - c));
            float ring = Math.Clamp(4.5f - MathF.Abs(d - rOuter * 0.65f), 0f, 1.5f) / 1.5f;
            float glow = Math.Clamp(1.0f - d / rOuter, 0f, 1f);
            float a = MathF.Max(ring, glow * glow * 0.55f);
            if (a <= 0.01f) continue;
            int idx = (y * size + x) * 4;
            px[idx] = (byte)(120 + 135 * ring);
            px[idx + 1] = (byte)(210 + 45 * ring);
            px[idx + 2] = 255;
            px[idx + 3] = (byte)(Math.Clamp(a, 0f, 1f) * 255);
        }
        return new SkinImage(size, size, px, Is2x: true);
    }

    private static SkinImage MakeSoftGlow(int size, Vector4 color)
    {
        byte[] px = new byte[size * size * 4];
        float c = size * 0.5f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float d = MathF.Sqrt((x - c) * (x - c) + (y - c) * (y - c)) / c;
            float a = MathF.Max(0f, 1f - d);
            a = a * a;
            int idx = (y * size + x) * 4;
            px[idx] = (byte)(color.X * 255);
            px[idx + 1] = (byte)(color.Y * 255);
            px[idx + 2] = (byte)(color.Z * 255);
            px[idx + 3] = (byte)(color.W * a * 255);
        }
        return new SkinImage(size, size, px, Is2x: true);
    }

    private static SkinImage MakeSpinnerRing(int size)
    {
        byte[] px = new byte[size * size * 4];
        float c = size * 0.5f;
        float r = size * 0.45f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float d = MathF.Sqrt((x - c) * (x - c) + (y - c) * (y - c));
            float outer = Math.Clamp(6f - MathF.Abs(d - r), 0f, 1.5f) / 1.5f;
            float inner = Math.Clamp(4f - MathF.Abs(d - r * 0.25f), 0f, 1.5f) / 1.5f;
            float spokes = (MathF.Abs(x - c) < 2.5f || MathF.Abs(y - c) < 2.5f) && d < r ? 0.35f : 0f;
            float a = MathF.Max(outer, MathF.Max(inner, spokes));
            if (a <= 0.01f) continue;
            int idx = (y * size + x) * 4;
            px[idx] = 240; px[idx + 1] = 245; px[idx + 2] = 255; px[idx + 3] = (byte)(a * 220);
        }
        return new SkinImage(size, size, px, Is2x: true);
    }

    private static SkinImage MakeCross(int size, Vector4 color)
    {
        byte[] px = new byte[size * size * 4];
        float c = size * 0.5f;
        float halfLen = size * 0.28f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dx = x - c, dy = y - c;
            if (MathF.Abs(dx) > halfLen || MathF.Abs(dy) > halfLen) continue;
            float d = MathF.Min(MathF.Abs(dx - dy), MathF.Abs(dx + dy)) / 1.414f;
            float a = Math.Clamp(5.5f - d, 0f, 1.5f) / 1.5f;
            if (a <= 0) continue;
            int idx = (y * size + x) * 4;
            px[idx] = (byte)(color.X * 255);
            px[idx + 1] = (byte)(color.Y * 255);
            px[idx + 2] = (byte)(color.Z * 255);
            px[idx + 3] = (byte)(color.W * a * 255);
        }
        return new SkinImage(size, size, px, Is2x: true);
    }

    private static SkinImage MakeLabelBadge(int w, int h, Vector4 color, string text)
    {
        if (string.IsNullOrEmpty(text))
            return new SkinImage(4, 4, new byte[64], Is2x: true);

        byte[] px = new byte[w * h * 4];
        int charW = w / Math.Max(1, text.Length);
        for (int ci = 0; ci < text.Length; ci++)
        {
            var g = MakeGlyph(charW, h, text[ci]);
            for (int y = 0; y < h; y++)
            for (int x = 0; x < charW; x++)
            {
                int src = (y * charW + x) * 4;
                int dst = (y * w + ci * charW + x) * 4;
                byte a = g.RgbaPixels[src + 3];
                if (a == 0) continue;
                px[dst] = (byte)(color.X * 255);
                px[dst + 1] = (byte)(color.Y * 255);
                px[dst + 2] = (byte)(color.Z * 255);
                px[dst + 3] = a;
            }
        }
        return new SkinImage(w, h, px, Is2x: true);
    }

    // Simple 5x7 bitmap font scaled smoothly for procedural digits/symbols
    private static readonly Dictionary<char, string[]> Font5x7 = new()
    {
        ['0'] = new[] { "01110", "10001", "10011", "10101", "11001", "10001", "01110" },
        ['1'] = new[] { "00100", "01100", "00100", "00100", "00100", "00100", "01110" },
        ['2'] = new[] { "01110", "10001", "00001", "00110", "01000", "10000", "11111" },
        ['3'] = new[] { "11110", "00001", "00001", "01110", "00001", "00001", "11110" },
        ['4'] = new[] { "00010", "00110", "01010", "10010", "11111", "00010", "00010" },
        ['5'] = new[] { "11111", "10000", "11110", "00001", "00001", "10001", "01110" },
        ['6'] = new[] { "01110", "10000", "10000", "11110", "10001", "10001", "01110" },
        ['7'] = new[] { "11111", "00001", "00010", "00100", "01000", "01000", "01000" },
        ['8'] = new[] { "01110", "10001", "10001", "01110", "10001", "10001", "01110" },
        ['9'] = new[] { "01110", "10001", "10001", "01111", "00001", "00001", "01110" },
        ['.'] = new[] { "00000", "00000", "00000", "00000", "00000", "01100", "01100" },
        [','] = new[] { "00000", "00000", "00000", "00000", "00110", "00110", "01000" },
        ['%'] = new[] { "11001", "11010", "00010", "00100", "01000", "01011", "10011" },
        ['x'] = new[] { "00000", "00000", "10001", "01010", "00100", "01010", "10001" },
    };

    private static SkinImage MakeGlyph(int w, int h, char ch)
    {
        byte[] px = new byte[w * h * 4];
        if (!Font5x7.TryGetValue(ch, out var rows))
            return new SkinImage(w, h, px, Is2x: true);

        float padX = w * 0.14f, padY = h * 0.14f;
        float gw = w - 2 * padX, gh = h - 2 * padY;

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            float gx = (x - padX) / gw * 5f;
            float gy = (y - padY) / gh * 7f;
            int col = (int)MathF.Floor(gx);
            int row = (int)MathF.Floor(gy);
            if (col < 0 || col >= 5 || row < 0 || row >= 7) continue;
            if (rows[row][col] != '1') continue;

            int idx = (y * w + x) * 4;
            px[idx] = 255; px[idx + 1] = 255; px[idx + 2] = 255; px[idx + 3] = 255;
        }
        return new SkinImage(w, h, px, Is2x: true);
    }
}
