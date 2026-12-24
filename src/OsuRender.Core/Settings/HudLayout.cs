using System.Text.Json;
using System.Text.Json.Serialization;

namespace OsuRender.Core.Settings;

public sealed class HudStyle
{
    public float X { get; set; }
    public float Y { get; set; }
    public float Scale { get; set; } = 1;
    public float R { get; set; } = 1;
    public float G { get; set; } = 1;
    public float B { get; set; } = 1;
    public float Alpha { get; set; } = 1;
    public bool Shadow { get; set; } = true;
    public int Font { get; set; }
    public static readonly string[] Fonts = ["Segoe UI", "Arial", "Consolas", "Georgia", "Verdana"];

    public void Normalize()
    {
        X = Math.Clamp(X, -1, 1);
        Y = Math.Clamp(Y, -1, 1);
        Scale = Math.Clamp(Scale, .25f, 3);
        R = Math.Clamp(R, 0, 1);
        G = Math.Clamp(G, 0, 1);
        B = Math.Clamp(B, 0, 1);
        Alpha = Math.Clamp(Alpha, 0, 1);
        Font = Math.Clamp(Font, 0, Fonts.Length - 1);
    }
}

public sealed class HudLayout
{
    [JsonIgnore] public Dictionary<string, System.Numerics.Vector4>? Bounds { get; set; }
    public Dictionary<string, HudStyle> Landscape { get; set; } = new();
    public Dictionary<string, HudStyle> Portrait { get; set; } = new();
    public Dictionary<string, HudStyle> For(bool portrait) => portrait ? Portrait : Landscape;
    public HudLayout Clone() => Parse(JsonSerializer.Serialize(this));

    public static HudLayout Parse(string json)
    {
        var layout = JsonSerializer.Deserialize<HudLayout>(json) ?? throw new JsonException();
        layout.Normalize();
        return layout;
    }

    public void Normalize()
    {
        Landscape ??= new();
        Portrait ??= new();
        foreach (var group in new[] { Landscape, Portrait })
            foreach (var (key, style) in group.ToArray())
                if (style == null) group.Remove(key);
                else style.Normalize();
    }
}
