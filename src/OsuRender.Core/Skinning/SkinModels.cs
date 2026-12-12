using System.Numerics;
using OsuRender.Core.Beatmaps;

namespace OsuRender.Core.Skinning;

public sealed class SkinConfig
{
    public string Name { get; set; } = "Default";
    public string Author { get; set; } = string.Empty;
    public double Version { get; set; } = 2.5;

    // General
    public bool CursorRotate { get; set; } = true;
    public bool CursorExpand { get; set; } = true;
    public bool CursorCentre { get; set; } = true;
    public bool CursorTrailRotate { get; set; } = false;
    public bool AllowSliderBallTint { get; set; } = false;
    public bool SliderBallFlip { get; set; } = true;
    public bool HitCircleOverlayAboveNumber { get; set; } = true;
    public bool LayeredHitSounds { get; set; } = true;
    public double AnimationFramerate { get; set; } = -1; // -1 = frameCount per second

    // Colours
    public List<RgbColor> ComboColours { get; } = new();
    public RgbColor SliderBorder { get; set; } = new(255, 255, 255);
    public RgbColor? SliderTrackOverride { get; set; }
    public RgbColor? InputOverlayText { get; set; }

    // Fonts
    public string HitCirclePrefix { get; set; } = "default";
    public int HitCircleOverlap { get; set; } = -2;
    public string ScorePrefix { get; set; } = "score";
    public int ScoreOverlap { get; set; } = 0;
    public string ComboPrefix { get; set; } = "score";
    public int ComboOverlap { get; set; } = 0;
}

public sealed record SkinImage(int Width, int Height, byte[] RgbaPixels, bool Is2x)
{
    public float Scale => Is2x ? 2f : 1f;
    public float LogicalWidth => Width / Scale;
    public float LogicalHeight => Height / Scale;
}

public sealed class SkinData
{
    public string SkinDirectory { get; init; } = string.Empty;
    public SkinConfig Config { get; init; } = new();
    public Dictionary<string, SkinImage[]> Textures { get; } = new(StringComparer.OrdinalIgnoreCase);

    public SkinImage[]? GetAnimation(string key) =>
        Textures.TryGetValue(key, out var frames) && frames.Length > 0 ? frames : null;

    public SkinImage? GetTexture(string key) =>
        Textures.TryGetValue(key, out var frames) && frames.Length > 0 ? frames[0] : null;
}
