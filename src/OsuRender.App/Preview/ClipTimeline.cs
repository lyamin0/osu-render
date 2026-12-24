using OsuRender.Core.Audio;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Simulation;

namespace OsuRender.App.Preview;

// All positions here are seconds from the first audio sample, including lead-in.
// Only beatmap events and scene rendering use the mod-adjusted clock.
internal sealed class ClipTimeline
{
    public double Duration { get; }
    public double Start { get; private set; }
    public double End { get; private set; }
    public double Length => End - Start;
    public bool IsTrimmed => Start > 0 || End < Duration;
    public double FrameStep { get; }

    public ClipTimeline(double duration, int fps, double start = 0, double? length = null)
    {
        if (!double.IsFinite(duration) || duration <= 0)
            throw new ArgumentOutOfRangeException(nameof(duration));
        Duration = duration;
        FrameStep = Math.Min(duration, 1.0 / Math.Max(1, fps));
        End = duration;
        if (start >= 0 && start < duration)
        {
            SetStart(start);
            if (length is > 0) SetEnd(start + length.Value);
        }
    }

    public void SetStart(double seconds) =>
        Start = Math.Clamp(seconds, 0, Math.Max(0, End - FrameStep));

    public void SetEnd(double seconds) =>
        End = Math.Clamp(seconds, Math.Min(Duration, Start + FrameStep), Duration);

    public void Reset() => (Start, End) = (0, Duration);

    public double PositionForPlay(double seconds) =>
        seconds < Start || seconds >= End ? Start : seconds;

    public static string FormatTime(double seconds)
    {
        long ms = (long)Math.Round(seconds * 1000);
        return $"{ms / 60000}:{ms / 1000 % 60:00}.{ms % 1000:000}";
    }

    public static (float[] Density, double[] Misses) BuildGraph(
        MixedAudio audio, Beatmap map, SimulationResult sim, double lastFrameMs)
    {
        double duration = audio.DurationRealMs / 1000.0;
        var density = new float[Math.Clamp((int)Math.Ceiling(duration * 2), 1, 1200)];
        foreach (var obj in map.HitObjects)
        {
            double sec = audio.RealSecondsFromBeatmapTime(obj.Time);
            if (sec < 0 || sec >= duration || obj.Time > lastFrameMs) continue;
            density[Math.Min(density.Length - 1, (int)(sec / duration * density.Length))]++;
        }
        float max = Math.Max(1, density.Max());
        for (int i = 0; i < density.Length; i++)
            density[i] /= max;

        var misses = sim.Events
            .Where(e => e.Kind == JudgementKind.HitObject && e.Result == HitResult.Miss && e.Time <= lastFrameMs)
            .Select(e => audio.RealSecondsFromBeatmapTime(e.Time))
            .Where(t => t >= 0 && t <= duration)
            .ToArray();
        return (density, misses);
    }
}
