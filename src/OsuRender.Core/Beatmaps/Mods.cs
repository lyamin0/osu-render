namespace OsuRender.Core.Beatmaps;

[Flags]
public enum Mods : uint
{
    None = 0,
    NoFail = 1 << 0,
    Easy = 1 << 1,
    TouchDevice = 1 << 2,
    Hidden = 1 << 3,
    HardRock = 1 << 4,
    SuddenDeath = 1 << 5,
    DoubleTime = 1 << 6,
    Relax = 1 << 7,
    HalfTime = 1 << 8,
    Nightcore = 1 << 9, // Always paired with DoubleTime in osu!
    Flashlight = 1 << 10,
    Autoplay = 1 << 11,
    SpunOut = 1 << 12,
    Relax2 = 1 << 13, // Autopilot
    Perfect = 1 << 14, // Always paired with SuddenDeath
    Key4 = 1 << 15,
    Key5 = 1 << 16,
    Key6 = 1 << 17,
    Key7 = 1 << 18,
    Key8 = 1 << 19,
    FadeIn = 1 << 20,
    Random = 1 << 21,
    Cinema = 1 << 22,
    Target = 1 << 23,
    Key9 = 1 << 24,
    KeyCoop = 1 << 25,
    Key1 = 1 << 26,
    Key3 = 1 << 27,
    Key2 = 1 << 28,
    ScoreV2 = 1 << 29,
    Mirror = 1 << 30,
}

public static class ModsExtensions
{
    public static double ClockRate(this Mods mods)
    {
        if (mods.HasFlag(Mods.DoubleTime) || mods.HasFlag(Mods.Nightcore))
            return 1.5;
        if (mods.HasFlag(Mods.HalfTime))
            return 0.75;
        return 1.0;
    }

    public static string ToShortString(this Mods mods)
    {
        if (mods == Mods.None) return "NM";
        var parts = new List<string>();
        if (mods.HasFlag(Mods.Easy)) parts.Add("EZ");
        if (mods.HasFlag(Mods.NoFail)) parts.Add("NF");
        if (mods.HasFlag(Mods.HalfTime)) parts.Add("HT");
        if (mods.HasFlag(Mods.Hidden)) parts.Add("HD");
        if (mods.HasFlag(Mods.HardRock)) parts.Add("HR");
        if (mods.HasFlag(Mods.Nightcore)) parts.Add("NC");
        else if (mods.HasFlag(Mods.DoubleTime)) parts.Add("DT");
        if (mods.HasFlag(Mods.Perfect)) parts.Add("PF");
        else if (mods.HasFlag(Mods.SuddenDeath)) parts.Add("SD");
        if (mods.HasFlag(Mods.Flashlight)) parts.Add("FL");
        if (mods.HasFlag(Mods.SpunOut)) parts.Add("SO");
        if (mods.HasFlag(Mods.Relax)) parts.Add("RX");
        if (mods.HasFlag(Mods.Relax2)) parts.Add("AP");
        if (mods.HasFlag(Mods.Autoplay)) parts.Add("AT");
        if (mods.HasFlag(Mods.ScoreV2)) parts.Add("V2");
        if (mods.HasFlag(Mods.TouchDevice)) parts.Add("TD");
        return parts.Count == 0 ? "NM" : string.Join("", parts);
    }

    public static List<string> ToModIcons(this Mods mods)
    {
        var list = new List<string>();
        if (mods.HasFlag(Mods.Easy)) list.Add("EZ");
        if (mods.HasFlag(Mods.NoFail)) list.Add("NF");
        if (mods.HasFlag(Mods.HalfTime)) list.Add("HT");
        if (mods.HasFlag(Mods.Hidden)) list.Add("HD");
        if (mods.HasFlag(Mods.HardRock)) list.Add("HR");
        if (mods.HasFlag(Mods.Nightcore)) list.Add("NC");
        else if (mods.HasFlag(Mods.DoubleTime)) list.Add("DT");
        if (mods.HasFlag(Mods.Perfect)) list.Add("PF");
        else if (mods.HasFlag(Mods.SuddenDeath)) list.Add("SD");
        if (mods.HasFlag(Mods.Flashlight)) list.Add("FL");
        if (mods.HasFlag(Mods.SpunOut)) list.Add("SO");
        if (mods.HasFlag(Mods.Relax)) list.Add("RX");
        if (mods.HasFlag(Mods.Relax2)) list.Add("AP");
        if (mods.HasFlag(Mods.Autoplay)) list.Add("AT");
        if (mods.HasFlag(Mods.Cinema)) list.Add("CM");
        if (mods.HasFlag(Mods.TouchDevice)) list.Add("TD");
        if (mods.HasFlag(Mods.ScoreV2)) list.Add("V2");
        return list;
    }

    public static double ScoreMultiplier(this Mods mods)
    {
        double mult = 1.0;
        if (mods.HasFlag(Mods.NoFail)) mult *= 0.50;
        if (mods.HasFlag(Mods.Easy)) mult *= 0.50;
        if (mods.HasFlag(Mods.HalfTime)) mult *= 0.30;
        if (mods.HasFlag(Mods.Hidden)) mult *= 1.06;
        if (mods.HasFlag(Mods.HardRock)) mult *= 1.06;
        if (mods.HasFlag(Mods.DoubleTime) || mods.HasFlag(Mods.Nightcore)) mult *= 1.12;
        if (mods.HasFlag(Mods.Flashlight)) mult *= 1.12;
        if (mods.HasFlag(Mods.SpunOut)) mult *= 0.90;
        return mult;
    }
}
