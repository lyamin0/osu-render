using System.Numerics;
using OsuRender.Core.Audio;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Simulation;

namespace OsuRender.App.Preview;

internal enum Highlight { Jumps, Stream, Pp, Miss, Combo, Choke }
internal record Moment(Highlight Kind, Cut Cut);

internal static class ShortsFinder
{
    public static Moment[] Find(Beatmap map, SimulationResult sim, MixedAudio audio, double lastFrame, int seconds)
    {
        double clock(double ms) => audio.RealSecondsFromBeatmapTime(ms);
        double end = Math.Min(audio.DurationRealMs / 1000, clock(lastFrame) + 1.5);
        if (end <= 0 || seconds <= 0) return [];
        double length = Math.Min(end, seconds);
        var best = new Dictionary<Highlight, (double Score, double Start)>();
        void Offer(Highlight kind, double value, double start)
        {
            if (value > best.GetValueOrDefault(kind).Score)
                best[kind] = (value, Math.Clamp(start, 0, end - length));
        }

        int run = 0;
        var objects = map.HitObjects;
        for (int i = 1; i < objects.Count && objects[i].Time <= lastFrame; i++)
        {
            var a = objects[i - 1];
            var b = objects[i];
            double t = clock(b.Time);
            double dt = t - clock(a.EndTime);
            double distance = Vector2.Distance(a.Position, b.Position);
            if (dt is > .025 and < .55 && distance >= 135)
                Offer(Highlight.Jumps, distance / dt, t - length / 2);
            run = dt is > .025 and < .15 && distance < 145 ? run + 1 : 0;
            if (run >= 4) Offer(Highlight.Stream, run / Math.Sqrt(dt), t - length * .65);
        }

        int left = 0;
        double cleanStart = 0;
        var points = sim.Timeline;
        double mapEnd = objects.Count == 0 ? end : clock(objects[^1].EndTime);
        for (int i = 0; i < points.Count && points[i].Time <= lastFrame; i++)
        {
            var p = points[i];
            var prev = i > 0 ? points[i - 1] : null;
            double t = clock(p.Time);
            while (left < i && clock(points[left].Time) < t - length + .15) left++;
            Offer(Highlight.Pp, p.LivePp - (left == 0 ? 0 : points[left - 1].LivePp), t - length + .15);
            if (p.CountMiss > (prev?.CountMiss ?? 0))
            {
                double weight = 1 + (prev?.Combo ?? 0);
                Offer(Highlight.Miss, weight, t - length * .72);
                if (t >= mapEnd * .85 && weight >= Math.Max(10, sim.MaxCombo * .45))
                    Offer(Highlight.Choke, weight, t - length * .8);
                cleanStart = t + .05;
            }
            if (p.Combo < (prev?.Combo ?? 0)) cleanStart = t + .05;
            if (t - cleanStart >= length && p.Combo > 0)
                Offer(Highlight.Combo, p.Combo, t - length);
        }
        return best.OrderBy(p => p.Key).Select(p => new Moment(p.Key, new(p.Value.Start, length))).ToArray();
    }

    // Overlapping suggestions often describe the same play. Include that footage just once.
    public static Cut[] Merge(IEnumerable<Cut> cuts)
    {
        var result = new List<Cut>();
        foreach (var cut in cuts.OrderBy(c => c.Start))
        {
            if (result.Count == 0 || result[^1].Start + result[^1].Duration < cut.Start)
                result.Add(cut);
            else
            {
                var prev = result[^1];
                result[^1] = new(prev.Start, Math.Max(prev.Duration, cut.Start + cut.Duration - prev.Start));
            }
        }
        return result.ToArray();
    }
}
