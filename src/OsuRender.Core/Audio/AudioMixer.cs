using System.Diagnostics;
using System.Text;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Simulation;

namespace OsuRender.Core.Audio;

public sealed class MixedAudio
{
    public const int SampleRate = 48000;
    public const int Channels = 2;

    public float[] Samples { get; }
    public double StartBeatmapMs { get; }
    public double ClockRate { get; }
    public double DurationRealMs => Samples.Length / (double)(SampleRate * Channels) * 1000.0;
    public double EndBeatmapMs => StartBeatmapMs + DurationRealMs * ClockRate;

    public MixedAudio(float[] samples, double startBeatmapMs, double clockRate)
    {
        Samples = samples;
        StartBeatmapMs = startBeatmapMs;
        ClockRate = clockRate;
    }

    public double BeatmapTimeFromRealSeconds(double realSeconds) =>
        StartBeatmapMs + realSeconds * 1000.0 * ClockRate;

    public double RealSecondsFromBeatmapTime(double beatmapMs) =>
        (beatmapMs - StartBeatmapMs) / ClockRate / 1000.0;

    public void WriteWav(string path) => WriteWav(path, 0, null);

    public void WriteWav(string path, double startSeconds, double? durationSeconds, EditTimeline? edit = null)
    {
        int frames = Samples.Length / Channels;
        if (!double.IsFinite(startSeconds) || startSeconds < 0 || (startSeconds > 0 && startSeconds >= frames / (double)SampleRate))
            throw new ArgumentOutOfRangeException(nameof(startSeconds));
        if (durationSeconds is double length && (!double.IsFinite(length) || length <= 0))
            throw new ArgumentOutOfRangeException(nameof(durationSeconds));
        int first = (int)Math.Min(Math.Max(0, frames - 1), Math.Round(startSeconds * SampleRate, MidpointRounding.AwayFromZero));
        int count = durationSeconds.HasValue
            ? (int)Math.Min(frames - first, Math.Max(1, Math.Ceiling(durationSeconds.Value * SampleRate - 1e-8)))
            : frames - first;

        if (edit != null) count = (int)Math.Ceiling(edit.Duration * SampleRate - 1e-8);
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs, Encoding.ASCII);

        // Write 16-bit PCM WAV (fast, universally supported by ffmpeg AAC encoder)
        int sampleCount = count * Channels;
        int source = first * Channels;
        float gain = 1;
        int dataBytes = sampleCount * 2;
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataBytes);
        bw.Write(Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write((short)Channels);
        bw.Write(SampleRate);
        bw.Write(SampleRate * Channels * 2);
        bw.Write((short)(Channels * 2));
        bw.Write((short)16);
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataBytes);

        byte[] buf = new byte[Math.Min(dataBytes, 65536)];
        int bufPos = 0;
        for (int i = 0; i < sampleCount; i++)
        {
            if (edit != null && i % Channels == 0)
            {
                var point = edit.At((i / Channels) / (double)SampleRate, 1d / SampleRate);
                source = Math.Clamp((int)Math.Round(point.Source * SampleRate), 0, frames - 1) * Channels;
                gain = point.Gain;
            }
            float clamped = Math.Clamp(Samples[source++] * gain, -1f, 1f);
            short s16 = (short)(clamped * 32767f);
            buf[bufPos++] = (byte)(s16 & 0xFF);
            buf[bufPos++] = (byte)((s16 >> 8) & 0xFF);
            if (bufPos == buf.Length)
            {
                bw.Write(buf, 0, bufPos);
                bufPos = 0;
            }
        }
        if (bufPos > 0)
            bw.Write(buf, 0, bufPos);
    }
}

public static class AudioMixer
{
    private const int SampleRate = MixedAudio.SampleRate;
    private const int Channels = MixedAudio.Channels;

    public static MixedAudio Mix(
        Beatmap map,
        SimulationResult sim,
        Mods mods,
        double preemptMs,
        string? skinDirectory,
        float musicVolume,
        float hitsoundVolume,
        bool useBeatmapHitsounds,
        bool layeredHitSounds = true,
        double resultsTailRealSec = 6.5,
        double? replayEndBeatmapMs = null)
    {
        double clockRate = mods.ClockRate();
        string? musicPath = FindFileCaseInsensitive(map.DirectoryPath, map.AudioFilename);
        float[] musicSamples = musicPath != null
            ? DecodeAudioWithFfmpeg(musicPath, mods)
            : Array.Empty<float>();

        double musicBeatmapMs = musicSamples.Length / (double)(SampleRate * Channels) * 1000.0 * clockRate;
        double firstObjStart = map.HitObjects.Count > 0 ? map.HitObjects[0].Time - preemptMs - 500.0 : 0.0;
        double startBeatmapMs = Math.Min(0.0, Math.Min(-map.AudioLeadIn, firstObjStart));
        double mapLastObjEnd = map.HitObjects.Count > 0 ? map.HitObjects[^1].EndTime : 0.0;
        double minTailRealSec = Math.Max(0.0, resultsTailRealSec);
        double lastObjEnd = map.HitObjects.Count > 0
            ? mapLastObjEnd + minTailRealSec * 1000.0 * clockRate
            : 5000.0;
        double endBeatmapMs = Math.Max(musicBeatmapMs, lastObjEnd);

        bool endedEarly = replayEndBeatmapMs.HasValue && map.HitObjects.Count > 0 &&
            (sim.EndedEarly || replayEndBeatmapMs.Value < mapLastObjEnd - 1500.0);
        if (endedEarly)
        {
            endBeatmapMs = Math.Max(startBeatmapMs + 1000.0 * clockRate, replayEndBeatmapMs!.Value + 1500.0 * clockRate);
        }

        double totalRealSec = Math.Max(1.0, (endBeatmapMs - startBeatmapMs) / clockRate / 1000.0);
        int totalFrames = (int)Math.Ceiling(totalRealSec * SampleRate);
        var mix = new float[totalFrames * Channels];

        // 1. Copy music starting at beatmap time 0
        int musicOffsetFrames = (int)Math.Round((0.0 - startBeatmapMs) / clockRate / 1000.0 * SampleRate);
        int musicFrames = musicSamples.Length / Channels;
        for (int f = 0; f < musicFrames; f++)
        {
            int dstFrame = musicOffsetFrames + f;
            if ((uint)dstFrame >= (uint)totalFrames) continue;
            int srcIdx = f * Channels;
            int dstIdx = dstFrame * Channels;
            mix[dstIdx] += musicSamples[srcIdx] * musicVolume;
            mix[dstIdx + 1] += musicSamples[srcIdx + 1] * musicVolume;
        }

        // 2. Mix hitsounds from simulation events (strictly centered L=R per user preference)
        if (hitsoundVolume > 0.001f)
        {
            var sampleCache = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase);
            var mapFiles = IndexAudioFiles(map.DirectoryPath);
            var skinFiles = !string.IsNullOrEmpty(skinDirectory) && Directory.Exists(skinDirectory)
                ? IndexAudioFiles(skinDirectory)
                : null;

            int runningCombo = 0;
            foreach (var ev in sim.Events)
            {
                bool playsHit = false;
                double eventSoundTime = ev.Time;

                if (ev.Kind == JudgementKind.HitObject)
                {
                    if (ev.HitObject is Slider)
                    {
                        // Slider head & repeat/end already played
                        continue;
                    }

                    if (ev.Result == HitResult.Miss)
                    {
                        if (runningCombo >= 20)
                            MixSample(mix, totalFrames, ev.Time, startBeatmapMs, clockRate, "combobreak", 0, SampleSet.Normal, hitsoundVolume * 0.85f, sampleCache, mapFiles, skinFiles, useBeatmapHitsounds);
                        runningCombo = 0;
                        continue;
                    }
                    runningCombo++;
                    playsHit = true;
                }
                else if (ev.Kind == JudgementKind.SliderHead || ev.Kind == JudgementKind.SliderRepeat || ev.Kind == JudgementKind.SliderEnd)
                {
                    if (ev.HitObject is Slider slForTime && ev.Kind == JudgementKind.SliderEnd)
                        eventSoundTime = slForTime.EndTime;

                    if (ev.Result == HitResult.Miss)
                    {
                        if (ev.Kind != JudgementKind.SliderEnd && runningCombo >= 20)
                            MixSample(mix, totalFrames, eventSoundTime, startBeatmapMs, clockRate, "combobreak", 0, SampleSet.Normal, hitsoundVolume * 0.85f, sampleCache, mapFiles, skinFiles, useBeatmapHitsounds);
                        if (ev.Kind != JudgementKind.SliderEnd) runningCombo = 0;
                        continue;
                    }
                    runningCombo++;
                    playsHit = true;
                }
                else if (ev.Kind == JudgementKind.SliderTick)
                {
                    if (ev.Result == HitResult.Miss)
                    {
                        if (runningCombo >= 20)
                            MixSample(mix, totalFrames, ev.Time, startBeatmapMs, clockRate, "combobreak", 0, SampleSet.Normal, hitsoundVolume * 0.85f, sampleCache, mapFiles, skinFiles, useBeatmapHitsounds);
                        runningCombo = 0;
                        continue;
                    }
                    runningCombo++;
                    var tpTick = FindTimingPointAt(map, ev.Time) ?? ev.HitObject.TimingPoint;
                    float vol = hitsoundVolume * ((tpTick?.Volume ?? 100) / 100f) * 0.75f;
                    SampleSet set = ResolveSampleSet(ev.HitObject.Samples.NormalSet, tpTick?.SampleSet ?? map.SampleSet);
                    int idx = ev.HitObject.Samples.CustomIndex > 0 ? ev.HitObject.Samples.CustomIndex : (tpTick?.SampleIndex ?? 0);
                    MixSample(mix, totalFrames, ev.Time, startBeatmapMs, clockRate, "slidertick", idx, set, vol, sampleCache, mapFiles, skinFiles, useBeatmapHitsounds);
                    continue;
                }

                if (ev.Kind == JudgementKind.SpinnerBonus)
                {
                    var tpSp = FindTimingPointAt(map, ev.Time) ?? ev.HitObject.TimingPoint;
                    float spGain = hitsoundVolume * ((tpSp?.Volume ?? 100) / 100f) * 0.9f;
                    SampleSet spSet = ResolveSampleSet(ev.HitObject.Samples.NormalSet, tpSp?.SampleSet ?? map.SampleSet);
                    int spIdx = ev.HitObject.Samples.CustomIndex > 0 ? ev.HitObject.Samples.CustomIndex : (tpSp?.SampleIndex ?? 0);
                    MixSample(mix, totalFrames, ev.Time, startBeatmapMs, clockRate, "spinnerbonus", spIdx, spSet, spGain, sampleCache, mapFiles, skinFiles, useBeatmapHitsounds);
                    continue;
                }

                if (!playsHit) continue;

                var timing = FindTimingPointAt(map, eventSoundTime) ?? ev.HitObject.TimingPoint;
                float objVol = (ev.HitObject.Samples.Volume > 0 ? ev.HitObject.Samples.Volume : (timing?.Volume ?? 100)) / 100f;
                float gain = hitsoundVolume * objVol;

                HitSoundFlags flags = ev.HitObject.HitSound;
                SampleSet normalSet = ResolveSampleSet(ev.HitObject.Samples.NormalSet, timing?.SampleSet ?? map.SampleSet);
                SampleSet addSet = ResolveSampleSet(ev.HitObject.Samples.AdditionSet, normalSet);
                int customIdx = ev.HitObject.Samples.CustomIndex > 0 ? ev.HitObject.Samples.CustomIndex : (timing?.SampleIndex ?? 0);

                if (ev.HitObject is Slider sl)
                {
                    int edgeIdx = ev.Kind == JudgementKind.SliderHead ? 0 :
                                  ev.Kind == JudgementKind.SliderEnd ? sl.Repeats :
                                  Math.Max(0, (int)Math.Round((ev.Time - sl.Time) / Math.Max(1.0, sl.SpanDuration)));
                    if (edgeIdx < sl.EdgeSounds.Count)
                        flags = sl.EdgeSounds[edgeIdx];
                    if (edgeIdx < sl.EdgeSets.Count)
                    {
                        normalSet = ResolveSampleSet(sl.EdgeSets[edgeIdx].Normal, normalSet);
                        addSet = ResolveSampleSet(sl.EdgeSets[edgeIdx].Addition, normalSet);
                    }
                }

                bool hasAdditions = flags.HasFlag(HitSoundFlags.Whistle) ||
                                    flags.HasFlag(HitSoundFlags.Finish) ||
                                    flags.HasFlag(HitSoundFlags.Clap);

                if (!string.IsNullOrEmpty(ev.HitObject.Samples.Filename) && ev.Kind == JudgementKind.HitObject)
                {
                    if (useBeatmapHitsounds)
                        MixCustomFile(mix, totalFrames, eventSoundTime, startBeatmapMs, clockRate, ev.HitObject.Samples.Filename, gain, sampleCache, map.DirectoryPath, mapFiles);
                    else
                        MixSample(mix, totalFrames, eventSoundTime, startBeatmapMs, clockRate, "hitnormal", 0, normalSet, gain, sampleCache, mapFiles, skinFiles, useBeatmapHitsounds);
                }
                else if (layeredHitSounds || !hasAdditions || flags.HasFlag(HitSoundFlags.Normal))
                {
                    MixSample(mix, totalFrames, eventSoundTime, startBeatmapMs, clockRate, "hitnormal", customIdx, normalSet, gain, sampleCache, mapFiles, skinFiles, useBeatmapHitsounds);
                }

                if (flags.HasFlag(HitSoundFlags.Whistle))
                    MixSample(mix, totalFrames, eventSoundTime, startBeatmapMs, clockRate, "hitwhistle", customIdx, addSet, gain, sampleCache, mapFiles, skinFiles, useBeatmapHitsounds);
                if (flags.HasFlag(HitSoundFlags.Finish))
                    MixSample(mix, totalFrames, eventSoundTime, startBeatmapMs, clockRate, "hitfinish", customIdx, addSet, gain, sampleCache, mapFiles, skinFiles, useBeatmapHitsounds);
                if (flags.HasFlag(HitSoundFlags.Clap))
                    MixSample(mix, totalFrames, eventSoundTime, startBeatmapMs, clockRate, "hitclap", customIdx, addSet, gain, sampleCache, mapFiles, skinFiles, useBeatmapHitsounds);
            }

            // 2b. Mix continuous slider slide / whistle loops across tracking windows
            foreach (var obj in map.HitObjects)
            {
                if (obj is Slider sliderObj && sim.SliderTrackingWindows.TryGetValue(sliderObj, out var windows) && windows.Count > 0)
                {
                    var timing = FindTimingPointAt(map, sliderObj.Time) ?? sliderObj.TimingPoint;
                    float objVol = (sliderObj.Samples.Volume > 0 ? sliderObj.Samples.Volume : (timing?.Volume ?? 100)) / 100f;
                    float gain = hitsoundVolume * objVol * 0.65f;
                    SampleSet normalSet = ResolveSampleSet(sliderObj.Samples.NormalSet, timing?.SampleSet ?? map.SampleSet);
                    SampleSet addSet = ResolveSampleSet(sliderObj.Samples.AdditionSet, normalSet);
                    int customIdx = sliderObj.Samples.CustomIndex > 0 ? sliderObj.Samples.CustomIndex : (timing?.SampleIndex ?? 0);

                    float[]? slideSamples = TryGetOptionalSample("sliderslide", SampleSetPrefix(normalSet), customIdx, sampleCache, mapFiles, skinFiles, useBeatmapHitsounds);
                    float[]? whistleSamples = sliderObj.HitSound.HasFlag(HitSoundFlags.Whistle)
                        ? TryGetOptionalSample("sliderwhistle", SampleSetPrefix(addSet), customIdx, sampleCache, mapFiles, skinFiles, useBeatmapHitsounds)
                        : null;

                    if (slideSamples != null || whistleSamples != null)
                    {
                        foreach (var (wStart, wEnd) in windows)
                        {
                            if (wEnd <= wStart + 5.0) continue;
                            if (slideSamples != null)
                                MixLoopedInterval(mix, totalFrames, wStart, wEnd, startBeatmapMs, clockRate, slideSamples, gain);
                            if (whistleSamples != null)
                                MixLoopedInterval(mix, totalFrames, wStart, wEnd, startBeatmapMs, clockRate, whistleSamples, gain * 0.85f);
                        }
                    }
                }
                else if (obj is Spinner spinnerObj && sim.SpinnerStates.TryGetValue(spinnerObj, out var spinSamples) && spinSamples.Count > 1)
                {
                    var timing = FindTimingPointAt(map, spinnerObj.Time) ?? spinnerObj.TimingPoint;
                    float objVol = (spinnerObj.Samples.Volume > 0 ? spinnerObj.Samples.Volume : (timing?.Volume ?? 100)) / 100f;
                    float gain = hitsoundVolume * objVol * 0.55f;
                    SampleSet normalSet = ResolveSampleSet(spinnerObj.Samples.NormalSet, timing?.SampleSet ?? map.SampleSet);
                    int customIdx = spinnerObj.Samples.CustomIndex > 0 ? spinnerObj.Samples.CustomIndex : (timing?.SampleIndex ?? 0);

                    float[]? loopSamples = TryGetOptionalSample("spinnerspin", SampleSetPrefix(normalSet), customIdx, sampleCache, mapFiles, skinFiles, useBeatmapHitsounds);
                    if (loopSamples != null && loopSamples.Length >= Channels)
                    {
                        MixSpinnerLoop(mix, totalFrames, spinSamples, startBeatmapMs, clockRate, loopSamples, gain);
                    }
                }
            }
        }

        // Gentle fade-out on last 0.6s if music was still playing near the end (or ended early on fail/quit)
        if ((resultsTailRealSec > 0.1 || endedEarly) && musicOffsetFrames + musicFrames >= totalFrames - (int)(0.6 * SampleRate))
        {
            double fadeSec = endedEarly ? 0.5 : 0.6;
            int fadeFrames = Math.Min(totalFrames, (int)(fadeSec * SampleRate));
            int fadeStart = totalFrames - fadeFrames;
            for (int i = 0; i < fadeFrames; i++)
            {
                float fade = 1f - (float)i / fadeFrames;
                int idx = (fadeStart + i) * Channels;
                mix[idx] *= fade;
                mix[idx + 1] *= fade;
            }
        }

        // Continuous stereo-linked soft-knee limiter (eliminates step discontinuity & >0dB AAC clipping)
        ApplySoftKneeLimiter(mix);

        return new MixedAudio(mix, startBeatmapMs, clockRate);
    }

    public static void ApplySoftKneeLimiter(float[] stereoMix)
    {
        const float threshold = 0.92f;
        const float knee = 1.0f - threshold;
        int frames = stereoMix.Length / Channels;
        for (int f = 0; f < frames; f++)
        {
            int idx = f * Channels;
            float l = stereoMix[idx];
            float r = stereoMix[idx + 1];
            float peak = MathF.Max(MathF.Abs(l), MathF.Abs(r));
            if (peak > threshold)
            {
                float limited = threshold + knee * MathF.Tanh((peak - threshold) / knee);
                float scale = limited / peak;
                stereoMix[idx] = l * scale;
                stereoMix[idx + 1] = r * scale;
            }
        }
    }

    public static TimingPoint? FindTimingPointAt(Beatmap map, double timeMs)
    {
        var tps = map.TimingPoints;
        if (tps.Count == 0) return null;

        int lo = 0, hi = tps.Count - 1;
        if (timeMs < tps[0].Time) return tps[0];

        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (tps[mid].Time <= timeMs)
                lo = mid;
            else
                hi = mid - 1;
        }
        return tps[lo];
    }

    private static SampleSet ResolveSampleSet(SampleSet specific, SampleSet fallback) =>
        specific != SampleSet.Auto ? specific : (fallback != SampleSet.Auto ? fallback : SampleSet.Normal);

    private static string SampleSetPrefix(SampleSet set) => set switch
    {
        SampleSet.Soft => "soft",
        SampleSet.Drum => "drum",
        _ => "normal"
    };

    private static void MixCustomFile(
        float[] mix, int totalFrames, double beatmapTimeMs, double startBeatmapMs, double clockRate,
        string filename, float gain, Dictionary<string, float[]> cache, string mapDir, Dictionary<string, string> mapFiles)
    {
        string normalized = filename.Replace('\\', '/').Trim();
        string cacheKey = "map:" + normalized;
        if (!cache.TryGetValue(cacheKey, out var samples))
        {
            samples = Array.Empty<float>();
            if (!string.IsNullOrEmpty(mapDir))
            {
                string? resolvedPath = ResolveSafeSubpath(mapDir, normalized);
                if (resolvedPath != null && File.Exists(resolvedPath))
                {
                    samples = DecodeAudioSmart(resolvedPath);
                }
                else
                {
                    string key = Path.ChangeExtension(Path.GetFileName(normalized), null);
                    if (mapFiles.TryGetValue(key, out string? indexedPath))
                        samples = DecodeAudioSmart(indexedPath);
                }
            }
            cache[cacheKey] = samples;
        }
        AddToMix(mix, totalFrames, beatmapTimeMs, startBeatmapMs, clockRate, samples, gain);
    }

    private static string? ResolveSafeSubpath(string rootDir, string relativePath)
    {
        try
        {
            string rootFull = Path.GetFullPath(rootDir);
            if (!rootFull.EndsWith(Path.DirectorySeparatorChar))
                rootFull += Path.DirectorySeparatorChar;
            string combined = Path.GetFullPath(Path.Combine(rootFull, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            if (!combined.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                return null;
            return combined;
        }
        catch
        {
            return null;
        }
    }

    private static void MixSample(
        float[] mix, int totalFrames, double beatmapTimeMs, double startBeatmapMs, double clockRate,
        string soundName, int customIndex, SampleSet set, float gain,
        Dictionary<string, float[]> cache, Dictionary<string, string> mapFiles, Dictionary<string, string>? skinFiles, bool useBeatmapHitsounds)
    {
        string setPrefix = SampleSetPrefix(set);

        int normalizedIdx = Math.Max(0, customIndex);
        string lookupKey = soundName == "combobreak"
            ? $"combobreak:{(useBeatmapHitsounds ? 1 : 0)}"
            : $"{setPrefix}-{soundName}#{normalizedIdx}:{(useBeatmapHitsounds ? 1 : 0)}";

        if (!cache.TryGetValue(lookupKey, out var samples))
        {
            samples = ResolveAudioSample(soundName, setPrefix, normalizedIdx, mapFiles, skinFiles, useBeatmapHitsounds);
            cache[lookupKey] = samples;
        }
        AddToMix(mix, totalFrames, beatmapTimeMs, startBeatmapMs, clockRate, samples, gain);
    }

    private static void AddToMix(
        float[] mix, int totalFrames, double beatmapTimeMs, double startBeatmapMs, double clockRate,
        float[] samples, float gain)
    {
        if (samples.Length == 0 || gain <= 0.001f) return;
        int startFrame = (int)Math.Round((beatmapTimeMs - startBeatmapMs) / clockRate / 1000.0 * SampleRate);
        int sampleFrames = samples.Length / Channels;
        for (int f = 0; f < sampleFrames; f++)
        {
            int dst = startFrame + f;
            if ((uint)dst >= (uint)totalFrames) continue;
            int sIdx = f * Channels;
            int dIdx = dst * Channels;
            // Strictly centered hitsound (L = R) per user preference
            float mono = 0.5f * (samples[sIdx] + samples[sIdx + 1]) * gain;
            mix[dIdx] += mono;
            mix[dIdx + 1] += mono;
        }
    }

    private static float[]? TryGetOptionalSample(
        string soundName,
        string setPrefix,
        int customIndex,
        Dictionary<string, float[]> cache,
        Dictionary<string, string> mapFiles,
        Dictionary<string, string>? skinFiles,
        bool useBeatmapHitsounds)
    {
        string cacheKey = $"opt|{setPrefix}-{soundName}|{customIndex}|{(useBeatmapHitsounds ? 1 : 0)}";
        if (!cache.TryGetValue(cacheKey, out var samples))
        {
            samples = ResolveAudioSample(soundName, setPrefix, customIndex, mapFiles, skinFiles, useBeatmapHitsounds, allowSyntheticFallback: false);
            cache[cacheKey] = samples;
        }
        return samples.Length >= Channels ? samples : null;
    }

    private static void MixLoopedInterval(
        float[] mix, int totalFrames, double startMs, double endMs, double startBeatmapMs, double clockRate,
        float[] loopSamples, float gain)
    {
        int loopFrames = loopSamples.Length / Channels;
        if (loopFrames <= 0 || gain <= 0.001f) return;

        int fStart = (int)Math.Round((startMs - startBeatmapMs) / clockRate / 1000.0 * SampleRate);
        int fEnd = (int)Math.Round((endMs - startBeatmapMs) / clockRate / 1000.0 * SampleRate);
        int len = fEnd - fStart;
        if (len <= 0) return;

        int fadeFrames = Math.Min(len / 2, (int)(SampleRate * 0.008));
        for (int i = 0; i < len; i++)
        {
            int dst = fStart + i;
            if ((uint)dst >= (uint)totalFrames) continue;

            float env = 1f;
            if (fadeFrames > 0)
            {
                if (i < fadeFrames) env = (float)(i + 1) / fadeFrames;
                else if (i >= len - fadeFrames) env = (float)(len - i) / fadeFrames;
            }

            int srcIdx = (i % loopFrames) * Channels;
            float mono = 0.5f * (loopSamples[srcIdx] + loopSamples[srcIdx + 1]) * gain * env;
            int dIdx = dst * Channels;
            mix[dIdx] += mono;
            mix[dIdx + 1] += mono;
        }
    }

    private static void MixSpinnerLoop(
        float[] mix, int totalFrames, List<(double Time, double TotalAngle, double RequiredSpins)> states,
        double startBeatmapMs, double clockRate, float[] loopSamples, float gain)
    {
        int loopFrames = loopSamples.Length / Channels;
        if (loopFrames <= 1 || gain <= 0.001f) return;

        double reqSpins = states[^1].RequiredSpins;
        double phase = 0.0;

        for (int k = 0; k < states.Count - 1; k++)
        {
            var s0 = states[k];
            var s1 = states[k + 1];
            if (Math.Abs(s1.TotalAngle - s0.TotalAngle) < 0.005)
                continue;

            int fStart = (int)Math.Round((s0.Time - startBeatmapMs) / clockRate / 1000.0 * SampleRate);
            int fEnd = (int)Math.Round((s1.Time - startBeatmapMs) / clockRate / 1000.0 * SampleRate);
            if (fEnd <= fStart) continue;

            double progress = reqSpins > 0.0 ? Math.Clamp(Math.Abs(s1.TotalAngle) / (2.0 * Math.PI) / reqSpins, 0.0, 1.0) : 1.0;
            double rate = 1.0 + 0.65 * progress;

            for (int f = fStart; f < fEnd; f++)
            {
                if ((uint)f < (uint)totalFrames)
                {
                    int i0 = ((int)phase) % loopFrames;
                    int i1 = (i0 + 1) % loopFrames;
                    float frac = (float)(phase - Math.Floor(phase));
                    float m0 = 0.5f * (loopSamples[i0 * Channels] + loopSamples[i0 * Channels + 1]);
                    float m1 = 0.5f * (loopSamples[i1 * Channels] + loopSamples[i1 * Channels + 1]);
                    float mono = (m0 + (m1 - m0) * frac) * gain;
                    int dIdx = f * Channels;
                    mix[dIdx] += mono;
                    mix[dIdx + 1] += mono;
                }
                phase += rate;
                if (phase >= loopFrames) phase -= loopFrames * Math.Floor(phase / loopFrames);
            }
        }
    }

    private static float[] ResolveAudioSample(
        string soundName, string setPrefix, int customIndex,
        Dictionary<string, string> mapFiles, Dictionary<string, string>? skinFiles, bool useBeatmapHitsounds,
        bool allowSyntheticFallback = true)
    {
        if (soundName == "combobreak")
        {
            if (useBeatmapHitsounds && mapFiles.TryGetValue("combobreak", out string? cbMap))
                return DecodeAudioSmart(cbMap);
            if (skinFiles != null && skinFiles.TryGetValue("combobreak", out string? cbSkin))
                return DecodeAudioSmart(cbSkin);
            return allowSyntheticFallback ? SynthesizeFallback(soundName) : Array.Empty<float>();
        }

        string baseName = $"{setPrefix}-{soundName}";
        string unprefixedName = soundName;
        if (useBeatmapHitsounds)
        {
            if (customIndex > 1 && mapFiles.TryGetValue($"{baseName}{customIndex}", out string? mpIdx))
                return DecodeAudioSmart(mpIdx);
            if (customIndex == 1 && mapFiles.TryGetValue(baseName, out string? mp))
                return DecodeAudioSmart(mp);
            if (soundName is "sliderslide" or "sliderwhistle" or "spinnerspin" or "spinnerbonus")
            {
                if (customIndex > 1 && mapFiles.TryGetValue($"{unprefixedName}{customIndex}", out string? mpUnIdx))
                    return DecodeAudioSmart(mpUnIdx);
                if (mapFiles.TryGetValue(unprefixedName, out string? mpUn))
                    return DecodeAudioSmart(mpUn);
            }
        }

        if (skinFiles != null)
        {
            if (skinFiles.TryGetValue(baseName, out string? sp))
                return DecodeAudioSmart(sp);
            if (soundName is "sliderslide" or "sliderwhistle" or "spinnerspin" or "spinnerbonus" &&
                skinFiles.TryGetValue(unprefixedName, out string? spUn))
                return DecodeAudioSmart(spUn);
        }

        return allowSyntheticFallback ? SynthesizeFallback(soundName) : Array.Empty<float>();
    }

    private static float[] SynthesizeFallback(string soundName)
    {
        // Crisp short procedural hitsounds when neither map nor skin has the sample
        int len = soundName == "combobreak" ? (int)(SampleRate * 0.25)
                : soundName == "spinnerbonus" ? (int)(SampleRate * 0.14)
                : (int)(SampleRate * 0.07);
        var buf = new float[len * Channels];
        var rng = new Random(soundName.GetHashCode());

        for (int i = 0; i < len; i++)
        {
            float t = i / (float)SampleRate;
            float env = MathF.Exp(-t * (soundName == "combobreak" ? 12f : soundName == "spinnerbonus" ? 28f : 55f));
            float val = soundName switch
            {
                "hitwhistle" => MathF.Sin(2 * MathF.PI * 2400f * t) * 0.25f * env,
                "hitclap" => ((float)rng.NextDouble() * 2f - 1f) * 0.35f * MathF.Exp(-t * 80f),
                "hitfinish" => (MathF.Sin(2 * MathF.PI * 160f * t) + ((float)rng.NextDouble() * 2f - 1f) * 0.4f) * 0.3f * env,
                "slidertick" => MathF.Sin(2 * MathF.PI * 1200f * t) * 0.2f * MathF.Exp(-t * 110f),
                "combobreak" => MathF.Sin(2 * MathF.PI * (300f - t * 500f) * t) * 0.3f * env,
                "spinnerbonus" => MathF.Sin(2 * MathF.PI * (1400f + 400f * t) * t) * 0.25f * env,
                _ => MathF.Sin(2 * MathF.PI * (220f * MathF.Exp(-t * 30f) + 80f) * t) * 0.35f * env
            };
            buf[i * 2] = val;
            buf[i * 2 + 1] = val;
        }
        return buf;
    }

    private static float[] DecodeAudioSmart(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length == 0) return Array.Empty<float>();
        }
        catch
        {
            return Array.Empty<float>();
        }

        if (path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
        {
            var wav = TryDecodeWavFast(path);
            if (wav != null) return wav;
        }
        return DecodeAudioWithFfmpeg(path, Mods.None);
    }

    private static float[]? TryDecodeWavFast(string path)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length < 44) return null;
            if (Encoding.ASCII.GetString(bytes, 0, 4) != "RIFF" ||
                Encoding.ASCII.GetString(bytes, 8, 4) != "WAVE")
                return null;

            int pos = 12;
            short audioFormat = 0, channels = 0, bitsPerSample = 0;
            int sampleRate = 0;
            int dataOffset = -1, dataSize = 0;

            while (pos + 8 <= bytes.Length)
            {
                string id = Encoding.ASCII.GetString(bytes, pos, 4);
                int size = BitConverter.ToInt32(bytes, pos + 4);
                if (size < 0) return null;
                pos += 8;
                if (id == "fmt " && size >= 16 && pos + 16 <= bytes.Length)
                {
                    audioFormat = BitConverter.ToInt16(bytes, pos);
                    channels = BitConverter.ToInt16(bytes, pos + 2);
                    sampleRate = BitConverter.ToInt32(bytes, pos + 4);
                    bitsPerSample = BitConverter.ToInt16(bytes, pos + 14);
                }
                else if (id == "data")
                {
                    dataOffset = pos;
                    dataSize = Math.Min(size, bytes.Length - pos);
                    break;
                }
                long nextPos = (long)pos + size + (size & 1);
                if (nextPos > bytes.Length) break;
                pos = (int)nextPos;
            }

            if (dataOffset < 0 || channels is not (1 or 2) || sampleRate <= 0) return null;
            if (audioFormat != 1 && audioFormat != 3) return null; // PCM or IEEE float only

            int bytesPerSample = bitsPerSample / 8;
            if (bytesPerSample <= 0) return null;
            int srcFrames = dataSize / (channels * bytesPerSample);
            if (srcFrames <= 0) return Array.Empty<float>();

            // Read into stereo srcRate
            var srcStereo = new float[srcFrames * 2];
            for (int f = 0; f < srcFrames; f++)
            {
                float l = ReadWavSample(bytes, dataOffset + f * channels * bytesPerSample, audioFormat, bitsPerSample);
                float r = channels > 1
                    ? ReadWavSample(bytes, dataOffset + (f * channels + 1) * bytesPerSample, audioFormat, bitsPerSample)
                    : l;
                srcStereo[f * 2] = l;
                srcStereo[f * 2 + 1] = r;
            }

            if (sampleRate == SampleRate) return srcStereo;

            // Cubic Hermite (Catmull-Rom) resample to 48kHz
            int dstFrames = (int)Math.Ceiling(srcFrames * (double)SampleRate / sampleRate);
            var dst = new float[dstFrames * 2];
            double step = (double)sampleRate / SampleRate;
            for (int i = 0; i < dstFrames; i++)
            {
                double srcPos = i * step;
                int i1 = Math.Min((int)srcPos, srcFrames - 1);
                int i0 = Math.Max(0, i1 - 1);
                int i2 = Math.Min(i1 + 1, srcFrames - 1);
                int i3 = Math.Min(i1 + 2, srcFrames - 1);
                float frac = (float)(srcPos - i1);
                dst[i * 2] = CubicHermite(srcStereo[i0 * 2], srcStereo[i1 * 2], srcStereo[i2 * 2], srcStereo[i3 * 2], frac);
                dst[i * 2 + 1] = CubicHermite(srcStereo[i0 * 2 + 1], srcStereo[i1 * 2 + 1], srcStereo[i2 * 2 + 1], srcStereo[i3 * 2 + 1], frac);
            }
            return dst;
        }
        catch
        {
            return null;
        }
    }

    private static float CubicHermite(float y0, float y1, float y2, float y3, float t)
    {
        float c0 = y1;
        float c1 = 0.5f * (y2 - y0);
        float c2 = y0 - 2.5f * y1 + 2f * y2 - 0.5f * y3;
        float c3 = 0.5f * (y3 - y0) + 1.5f * (y1 - y2);
        return ((c3 * t + c2) * t + c1) * t + c0;
    }

    private static float ReadWavSample(byte[] b, int offset, short format, short bits)
    {
        if (format == 3 && bits == 32)
            return BitConverter.ToSingle(b, offset);
        if (bits == 16)
            return BitConverter.ToInt16(b, offset) / 32768f;
        if (bits == 24)
        {
            int val = b[offset] | (b[offset + 1] << 8) | ((sbyte)b[offset + 2] << 16);
            return val / 8388608f;
        }
        if (bits == 32)
            return BitConverter.ToInt32(b, offset) / 2147483648f;
        if (bits == 8)
            return (b[offset] - 128) / 128f;
        return 0f;
    }

    public static float[] DecodeAudioWithFfmpeg(string path, Mods mods)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length == 0) return Array.Empty<float>();
        }
        catch
        {
            return Array.Empty<float>();
        }

        string ffmpeg = FfmpegHelper.FindFfmpeg();
        var psi = new ProcessStartInfo(ffmpeg)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(path);

        if (mods.HasFlag(Mods.Nightcore))
        {
            psi.ArgumentList.Add("-af");
            psi.ArgumentList.Add("aresample=48000,asetrate=72000,aresample=48000");
        }
        else if (mods.HasFlag(Mods.DoubleTime))
        {
            psi.ArgumentList.Add("-af");
            psi.ArgumentList.Add("atempo=1.5");
        }
        else if (mods.HasFlag(Mods.HalfTime))
        {
            psi.ArgumentList.Add("-af");
            psi.ArgumentList.Add("atempo=0.75");
        }

        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("f32le");
        psi.ArgumentList.Add("-ac");
        psi.ArgumentList.Add("2");
        psi.ArgumentList.Add("-ar");
        psi.ArgumentList.Add("48000");
        psi.ArgumentList.Add("-");

        using var proc = Process.Start(psi);
        if (proc == null) return Array.Empty<float>();

        using var ms = new MemoryStream();
        var errTask = proc.StandardError.ReadToEndAsync();
        proc.StandardOutput.BaseStream.CopyTo(ms);
        proc.WaitForExit();
        _ = errTask.Result;

        if (proc.ExitCode != 0)
            return Array.Empty<float>();

        int byteCount = (int)ms.Length;
        int floatCount = byteCount / 4;
        if (floatCount <= 0) return Array.Empty<float>();
        var samples = new float[floatCount];
        Buffer.BlockCopy(ms.GetBuffer(), 0, samples, 0, floatCount * 4);
        return samples;
    }

    private static int GetAudioExtensionPriority(string ext) => ext switch
    {
        ".wav" => 3,
        ".ogg" => 2,
        ".mp3" => 1,
        _ => 0
    };

    private static Dictionary<string, string> IndexAudioFiles(string dir)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return dict;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                string ext = Path.GetExtension(f).ToLowerInvariant();
                int rank = GetAudioExtensionPriority(ext);
                if (rank <= 0) continue;

                string key = Path.GetFileNameWithoutExtension(f);
                if (!dict.TryGetValue(key, out string? existing) ||
                    rank > GetAudioExtensionPriority(Path.GetExtension(existing).ToLowerInvariant()))
                {
                    dict[key] = f;
                }
            }
        }
        catch { }
        return dict;
    }

    public static string? FindFileCaseInsensitive(string dir, string filename)
    {
        if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(filename) || !Directory.Exists(dir))
            return null;
        string direct = Path.Combine(dir, filename);
        if (File.Exists(direct)) return direct;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                if (Path.GetFileName(f).Equals(filename, StringComparison.OrdinalIgnoreCase))
                    return f;
            }
        }
        catch { }
        return null;
    }
}
