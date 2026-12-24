namespace OsuRender.Core.Audio;

public readonly record struct Cut(double Start, double Duration);

/// <summary>One output clock for PCM samples and video frames. All times are real seconds.</summary>
public sealed class EditTimeline
{
    private readonly Cut[] cuts;
    private readonly bool fade;
    public double Duration { get; }

    public EditTimeline(double length, IEnumerable<Cut> ranges, bool fade)
    {
        this.fade = fade;
        cuts = ranges.OrderBy(c => c.Start).ToArray();
        double end = 0;
        foreach (var cut in cuts)
        {
            if (!double.IsFinite(cut.Start + cut.Duration) || cut.Start < end - 1e-8 ||
                cut.Start < 0 || cut.Duration <= 0 || cut.Start + cut.Duration > length + 1e-7)
                throw new ArgumentException("Invalid or overlapping clips");
            end = cut.Start + cut.Duration;
            Duration += cut.Duration;
        }
        if (cuts.Length == 0) throw new ArgumentException("Empty edit");
    }

    public (double Source, float Gain) At(double time, double step)
    {
        double local = time;
        int i = 0;
        while (i + 1 < cuts.Length && local >= cuts[i].Duration - 1e-10)
            local -= cuts[i++].Duration;
        double len = cuts[i].Duration;
        double gain = 1;
        if (fade)
        {
            double ramp = Math.Clamp(step * Math.Floor((Duration / step - 1 + 1e-8) / 2), Math.Min(step, 3), 3);
            gain = Math.Min(time, Duration - time - step) / ramp;
        }
        double dip = Math.Min(.25, len / 2);
        if (i > 0) gain = Math.Min(gain, local / dip);
        if (i + 1 < cuts.Length) gain = Math.Min(gain, (len - local - step) / dip);
        gain = Math.Clamp(gain, 0, 1);
        return (cuts[i].Start + Math.Max(0, local), (float)(gain * gain * (3 - 2 * gain)));
    }
}
