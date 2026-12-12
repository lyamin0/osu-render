using System.Numerics;

namespace OsuRender.Core.Beatmaps;

public enum SampleSet
{
    Auto = 0,
    Normal = 1,
    Soft = 2,
    Drum = 3
}

[Flags]
public enum HitSoundFlags
{
    None = 0,
    Normal = 1,
    Whistle = 2,
    Finish = 4,
    Clap = 8
}

public enum CurveType
{
    Linear,
    Perfect,
    Bezier,
    Catmull
}

public readonly record struct RgbColor(byte R, byte G, byte B)
{
    public Vector4 ToVector4(float a = 1f) => new(R / 255f, G / 255f, B / 255f, a);
}

public sealed class TimingPoint
{
    public double Time { get; init; }
    public double BeatLength { get; init; }
    public int Meter { get; init; } = 4;
    public SampleSet SampleSet { get; init; } = SampleSet.Normal;
    public int SampleIndex { get; init; }
    public int Volume { get; init; } = 100;
    public bool Uninherited { get; init; } = true;
    public int Effects { get; init; }
    public bool Kiai => (Effects & 1) != 0;

    /// <summary>
    /// Effective slider velocity multiplier (1.0 for uninherited red lines or non-negative/non-finite green lines, -100/BeatLength clamped to [0.1, 10] otherwise).
    /// </summary>
    public double SliderVelocity => (Uninherited || !double.IsFinite(BeatLength) || BeatLength >= 0)
        ? 1.0
        : Math.Clamp(-100.0 / Math.Min(-10.0, Math.Max(-1000.0, BeatLength)), 0.1, 10.0);
}

public readonly record struct BreakPeriod(double StartTime, double EndTime);

public sealed class HitSampleInfo
{
    public SampleSet NormalSet { get; init; } = SampleSet.Auto;
    public SampleSet AdditionSet { get; init; } = SampleSet.Auto;
    public int CustomIndex { get; init; }
    public int Volume { get; init; }
    public string Filename { get; init; } = string.Empty;
}

public abstract class HitObject
{
    public float X { get; set; }
    public float Y { get; set; }
    public float? OriginalY { get; set; }
    public Vector2 Position => new(X, Y);
    public double Time { get; set; }
    public HitSoundFlags HitSound { get; set; }
    public bool NewCombo { get; set; }
    public int ComboOffset { get; set; }
    public HitSampleInfo Samples { get; set; } = new();

    // Computed during beatmap post-processing
    public int StackHeight { get; set; }
    public int ComboNumber { get; set; } = 1;
    public int ComboColourIndex { get; set; }
    public TimingPoint? TimingPoint { get; set; }
    public TimingPoint? UninheritedTimingPoint { get; set; }

    public Vector2 StackedPosition(float stackOffset) =>
        new(X + StackHeight * stackOffset, Y + StackHeight * stackOffset);

    public virtual double EndTime => Time;
}

public sealed class HitCircle : HitObject
{
}

public sealed record SliderTick
{
    public double Time { get; init; }
    public float SpanProgress { get; init; }
    public int SpanIndex { get; init; }
    public Vector2 Position { get; init; }
}

public sealed class Slider : HitObject
{
    public CurveType CurveType { get; set; }
    public List<Vector2> ControlPoints { get; set; } = new();
    public List<Vector2>? OriginalControlPoints { get; set; }
    public int Repeats { get; set; } = 1; // Slides/spans count (1 = no repeat, 2 = 1 repeat, etc.)
    public double PixelLength { get; set; }
    public List<HitSoundFlags> EdgeSounds { get; set; } = new();
    public List<(SampleSet Normal, SampleSet Addition)> EdgeSets { get; set; } = new();

    public SliderPath Path { get; set; } = new();
    public Vector2 EndPosition => (Repeats % 2 == 0) ? Path.PositionAt(0.0) : Path.PositionAt(1.0);
    public double SpanDuration { get; set; }
    public double TotalDuration => SpanDuration * Repeats;
    public override double EndTime => Time + TotalDuration;

    public List<SliderTick> Ticks { get; } = new();
    public double LegacyLastTickOffsetMs { get; set; } = -36.0;
    public double LegacyLastTickTime => Math.Max(Time + TotalDuration / 2.0, EndTime + LegacyLastTickOffsetMs);

    public Vector2 PositionAtTime(double time, float stackOffset)
    {
        if (Repeats <= 0 || TotalDuration <= 0)
            return StackedPosition(stackOffset);
        double elapsed = Math.Clamp(time - Time, 0.0, TotalDuration);
        double spanExact = elapsed / SpanDuration;
        int spanIndex = Math.Min((int)spanExact, Repeats - 1);
        double spanProgress = spanExact - spanIndex;
        if ((spanIndex & 1) == 1)
            spanProgress = 1.0 - spanProgress;
        return Path.PositionAt(spanProgress) + new Vector2(StackHeight * stackOffset);
    }
}

public sealed class Spinner : HitObject
{
    public double SpinnerEndTime { get; set; }
    public override double EndTime => SpinnerEndTime;
}

public sealed class Beatmap
{
    public int FormatVersion { get; set; } = 14;

    // General
    public string AudioFilename { get; set; } = string.Empty;
    public int AudioLeadIn { get; set; }
    public int PreviewTime { get; set; } = -1;
    public int Countdown { get; set; } = 1;
    public SampleSet SampleSet { get; set; } = SampleSet.Normal;
    public float StackLeniency { get; set; } = 0.7f;
    public int Mode { get; set; }

    // Metadata
    public string Title { get; set; } = string.Empty;
    public string TitleUnicode { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public string ArtistUnicode { get; set; } = string.Empty;
    public string Creator { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string Tags { get; set; } = string.Empty;
    public int BeatmapId { get; set; }
    public int BeatmapSetId { get; set; }

    // Difficulty
    public float HPDrainRate { get; set; } = 5f;
    public float CircleSize { get; set; } = 5f;
    public float OverallDifficulty { get; set; } = 5f;
    public float ApproachRate { get; set; } = 5f;
    public double SliderMultiplier { get; set; } = 1.4;
    public double SliderTickRate { get; set; } = 1.0;

    // Events
    public string BackgroundFilename { get; set; } = string.Empty;
    public List<BreakPeriod> BreakPeriods { get; } = new();

    // Timing & Colours & Objects
    public List<TimingPoint> TimingPoints { get; } = new();
    public List<RgbColor> ComboColours { get; } = new();
    public List<HitObject> HitObjects { get; } = new();

    // Source metadata
    public string Md5Hash { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string DirectoryPath { get; set; } = string.Empty;
    public bool HasAppliedMods { get; set; }
    public Mods AppliedMods { get; set; }

    public int MaxCombo
    {
        get
        {
            int combo = 0;
            foreach (var obj in HitObjects)
            {
                if (obj is Slider s)
                    combo += 1 + s.Ticks.Count + s.Repeats; // head + ticks + repeats(incl. tail)
                else
                    combo += 1;
            }
            return combo;
        }
    }

    public string DisplayTitle =>
        $"{(string.IsNullOrEmpty(Artist) ? "Unknown" : Artist)} - {(string.IsNullOrEmpty(Title) ? "Unknown" : Title)} [{Version}]";
}
