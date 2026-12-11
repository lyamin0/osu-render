using OsuRender.Core.Beatmaps;

namespace OsuRender.Core.Replays;

[Flags]
public enum ReplayKeys
{
    None = 0,
    M1 = 1 << 0,
    M2 = 1 << 1,
    K1 = 1 << 2,
    K2 = 1 << 3,
    Smoke = 1 << 4
}

public readonly record struct ReplayFrame(
    double Time,
    float X,
    float Y,
    ReplayKeys Keys)
{
    public bool IsAnyHitKey => (Keys & (ReplayKeys.M1 | ReplayKeys.M2 | ReplayKeys.K1 | ReplayKeys.K2)) != 0;
}

public sealed class Replay
{
    public int GameMode { get; set; }
    public int GameVersion { get; set; }
    public string BeatmapMd5 { get; set; } = string.Empty;
    public string PlayerName { get; set; } = string.Empty;
    public string ReplayMd5 { get; set; } = string.Empty;
    public ushort Count300 { get; set; }
    public ushort Count100 { get; set; }
    public ushort Count50 { get; set; }
    public ushort CountGeki { get; set; }
    public ushort CountKatu { get; set; }
    public ushort CountMiss { get; set; }
    public int TotalScore { get; set; }
    public ushort MaxCombo { get; set; }
    public bool PerfectCombo { get; set; }
    public Mods Mods { get; set; }
    public string LifeBarGraph { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; }
    public long OnlineScoreId { get; set; }
    public int Seed { get; set; }
    public string FilePath { get; set; } = string.Empty;

    public List<ReplayFrame> Frames { get; } = new();

    public double Accuracy
    {
        get
        {
            int total = Count300 + Count100 + Count50 + CountMiss;
            if (total == 0) return 100.0;
            return 100.0 * (300 * Count300 + 100 * Count100 + 50 * Count50) / (300.0 * total);
        }
    }
}
