using System.Numerics;
using OsuRender.Core.Beatmaps;

namespace OsuRender.Core.Simulation;

public enum HitResult
{
    None,
    Miss,
    Meh,    // 50
    Ok,     // 100
    Great,  // 300
    SliderTick,
    SliderRepeat,
    SliderEnd,
    SpinnerBonus
}

public enum JudgementKind
{
    HitObject,
    SliderHead,
    SliderTick,
    SliderRepeat,
    SliderEnd,
    SpinnerTick,
    SpinnerBonus
}

public sealed record JudgementEvent(
    double Time,
    HitObject HitObject,
    HitResult Result,
    JudgementKind Kind,
    Vector2 Position,
    double HitErrorMs = 0.0,
    bool IsKatu = false,
    bool IsGeki = false);

public sealed record ShakeEvent(double Time, HitObject HitObject);

public sealed record TimelineSample(
    double Time,
    long Score,
    int Combo,
    int MaxCombo,
    double Accuracy,
    double Hp,
    int Count300,
    int Count100,
    int Count50,
    int CountMiss,
    double LivePp);

public enum RankGrade
{
    SSPlus, // Silver SS (HD/FL)
    SS,
    SPlus,  // Silver S (HD/FL)
    S,
    A,
    B,
    C,
    D
}

public sealed class SimulationResult
{
    public bool EndedEarly { get; internal set; }
    public List<JudgementEvent> Events { get; } = new();
    public List<ShakeEvent> Shakes { get; } = new();
    public List<TimelineSample> Timeline { get; } = new();

    public int Count300 { get; set; }
    public int Count100 { get; set; }
    public int Count50 { get; set; }
    public int CountMiss { get; set; }
    public int CountGeki { get; set; }
    public int CountKatu { get; set; }
    public int MaxCombo { get; set; }
    public long TotalScore { get; set; }
    public double Accuracy { get; set; }
    public RankGrade Grade { get; set; }
    public double UnstableRate { get; set; }
    public double ConvertedUnstableRate { get; set; }

    public double TotalPp { get; set; }
    public double AimPp { get; set; }
    public double SpeedPp { get; set; }
    public double AccPp { get; set; }
    public double FlashlightPp { get; set; }
    public double StarRating { get; set; }
    public float[] StrainGraph { get; set; } = Array.Empty<float>();

    /// <summary>
    /// Per-slider tracking intervals [start, end] for visual follow circle scaling.
    /// </summary>
    public Dictionary<Slider, List<(double Start, double End)>> SliderTrackingWindows { get; } = new();

    /// <summary>
    /// Per-spinner accumulated rotation progress at frame times.
    /// </summary>
    public Dictionary<Spinner, List<(double Time, double TotalAngle, double RequiredSpins)>> SpinnerStates { get; } = new();

    /// <summary>
    /// Per-object actual hit time (for fade-out animations).
    /// </summary>
    public Dictionary<HitObject, (double Time, HitResult Result)> ObjectJudgements { get; } = new();
}
