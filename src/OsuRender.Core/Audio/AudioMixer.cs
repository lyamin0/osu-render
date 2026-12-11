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

    public void WriteWav(string path)
    {
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs, Encoding.ASCII);

        // Write 16-bit PCM WAV (fast, universally supported by ffmpeg AAC encoder)
        int sampleCount = Samples.Length;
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
            float clamped = Math.Clamp(Samples[i], -1f, 1f);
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
        bool useBeatmapHitsounds)
    {
        double clockRate = mods.ClockRate();
        string? musicPath = FindFileCaseInsensitive(map.DirectoryPath, map.AudioFilename);
        float[] musicSamples = musicPath != null
            ? DecodeAudioWithFfmpeg(musicPath, mods)
            : Array.Empty<float>();

        double musicBeatmapMs = musicSamples.Length / (double)(SampleRate * Channels) * 1000.0 * clockRate;
        double firstObjStart = map.HitObjects.Count > 0 ? map.HitObjects[0].Time - preemptMs - 500.0 : 0.0;
        double startBeatmapMs = Math.Min(0.0, Math.Min(-map.AudioLeadIn, firstObjStart));
        double lastObjEnd = map.HitObjects.Count > 0 ? map.HitObjects[^1].EndTime + 2000.0 : 5000.0;
        double endBeatmapMs = Math.Max(musicBeatmapMs, lastObjEnd);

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

        // 2. Mix hitsounds from simulation events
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
                if (ev.Kind == JudgementKind.HitObject)
                {
                    if (ev.HitObject is Slider)
                    {
                        // Slider head & repeat/end already played; miss on slider only if whole slider missed? (combobreak handled on head/tick/repeat)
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
                    if (ev.Result == HitResult.Miss)
                    {
                        if (ev.Kind != JudgementKind.SliderEnd && runningCombo >= 20)
                            MixSample(mix, totalFrames, ev.Time, startBeatmapMs, clockRate, "combobreak", 0, SampleSet.Normal, hitsoundVolume * 0.85f, sampleCache, mapFiles, skinFiles, useBeatmapHitsounds);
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
                    var tp = ev.HitObject.TimingPoint;
                    float vol = hitsoundVolume * ((tp?.Volume ?? 100) / 100f) * 0.75f;
                    SampleSet set = ResolveSampleSet(ev.HitObject.Samples.NormalSet, tp?.SampleSet ?? map.SampleSet);
                    int idx = ev.HitObject.Samples.CustomIndex > 0 ? ev.HitObject.Samples.CustomIndex : (tp?.SampleIndex ?? 0);
                    MixSample(mix, totalFrames, ev.Time, startBeatmapMs, clockRate, "slidertick", idx, set, vol, sampleCache, mapFiles, skinFiles, useBeatmapHitsounds);
                    continue;
                }

                if (!playsHit) continue;

                var timing = ev.HitObject.TimingPoint;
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

                if (!string.IsNullOrEmpty(ev.HitObject.Samples.Filename) && ev.Kind == JudgementKind.HitObject)
                {
                    MixCustomFile(mix, totalFrames, ev.Time, startBeatmapMs, clockRate, ev.HitObject.Samples.Filename, gain, sampleCache, mapFiles);
                }
                else
                {
                    MixSample(mix, totalFrames, ev.Time, startBeatmapMs, clockRate, "hitnormal", customIdx, normalSet, gain, sampleCache, mapFiles, skinFiles, useBeatmapHitsounds);
                }

                if (flags.HasFlag(HitSoundFlags.Whistle))
                    MixSample(mix, totalFrames, ev.Time, startBeatmapMs, clockRate, "hitwhistle", customIdx, addSet, gain, sampleCache, mapFiles, skinFiles, useBeatmapHitsounds);
                if (flags.HasFlag(HitSoundFlags.Finish))
                    MixSample(mix, totalFrames, ev.Time, startBeatmapMs, clockRate, "hitfinish", customIdx, addSet, gain, sampleCache, mapFiles, skinFiles, useBeatmapHitsounds);
                if (flags.HasFlag(HitSoundFlags.Clap))
                    MixSample(mix, totalFrames, ev.Time, startBeatmapMs, clockRate, "hitclap", customIdx, addSet, gain, sampleCache, mapFiles, skinFiles, useBeatmapHitsounds);
            }
        }

        // Soft limiter to prevent clipping
        for (int i = 0; i < mix.Length; i++)
        {
            if (mix[i] > 0.98f || mix[i] < -0.98f)
                mix[i] = MathF.Tanh(mix[i]);
        }

        return new MixedAudio(mix, startBeatmapMs, clockRate);
    }

    private static SampleSet ResolveSampleSet(SampleSet specific, SampleSet fallback) =>
        specific != SampleSet.Auto ? specific : (fallback != SampleSet.Auto ? fallback : SampleSet.Normal);

    private static void MixCustomFile(
        float[] mix, int totalFrames, double beatmapTimeMs, double startBeatmapMs, double clockRate,
        string filename, float gain, Dictionary<string, float[]> cache, Dictionary<string, string> mapFiles)
    {
        string key = Path.ChangeExtension(filename, null);
        if (!cache.TryGetValue("map:" + key, out var samples))
        {
            samples = mapFiles.TryGetValue(key, out string? path) ? DecodeAudioSmart(path) : Array.Empty<float>();
            cache["map:" + key] = samples;
        }
        AddToMix(mix, totalFrames, beatmapTimeMs, startBeatmapMs, clockRate, samples, gain);
    }

    private static void MixSample(
        float[] mix, int totalFrames, double beatmapTimeMs, double startBeatmapMs, double clockRate,
        string soundName, int customIndex, SampleSet set, float gain,
        Dictionary<string, float[]> cache, Dictionary<string, string> mapFiles, Dictionary<string, string>? skinFiles, bool useBeatmapHitsounds)
    {
        string setPrefix = set switch
        {
            SampleSet.Soft => "soft",
            SampleSet.Drum => "drum",
            _ => "normal"
        };

        string lookupKey = soundName == "combobreak"
            ? "combobreak"
            : $"{setPrefix}-{soundName}{(customIndex > 1 ? customIndex.ToString() : "")}";

        if (!cache.TryGetValue(lookupKey, out var samples))
        {
            samples = ResolveAudioSample(soundName, setPrefix, customIndex, mapFiles, skinFiles, useBeatmapHitsounds);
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
            mix[dIdx] += samples[sIdx] * gain;
            mix[dIdx + 1] += samples[sIdx + 1] * gain;
        }
    }

    private static float[] ResolveAudioSample(
        string soundName, string setPrefix, int customIndex,
        Dictionary<string, string> mapFiles, Dictionary<string, string>? skinFiles, bool useBeatmapHitsounds)
    {
        if (soundName == "combobreak")
        {
            if (skinFiles != null && skinFiles.TryGetValue("combobreak", out string? cbSkin))
                return DecodeAudioSmart(cbSkin);
            return SynthesizeFallback(soundName);
        }

        string baseName = $"{setPrefix}-{soundName}";
        if (useBeatmapHitsounds)
        {
            if (customIndex > 1 && mapFiles.TryGetValue($"{baseName}{customIndex}", out string? mpIdx))
                return DecodeAudioSmart(mpIdx);
            if (customIndex >= 1 && mapFiles.TryGetValue(baseName, out string? mp))
                return DecodeAudioSmart(mp);
        }

        if (skinFiles != null && skinFiles.TryGetValue(baseName, out string? sp))
            return DecodeAudioSmart(sp);

        if (useBeatmapHitsounds && mapFiles.TryGetValue(baseName, out string? mpAny))
            return DecodeAudioSmart(mpAny);

        return SynthesizeFallback(soundName);
    }

    private static float[] SynthesizeFallback(string soundName)
    {
        // Crisp short procedural hitsounds when neither map nor skin has the sample
        int len = soundName == "combobreak" ? (int)(SampleRate * 0.25) : (int)(SampleRate * 0.07);
        var buf = new float[len * Channels];
        var rng = new Random(soundName.GetHashCode());

        for (int i = 0; i < len; i++)
        {
            float t = i / (float)SampleRate;
            float env = MathF.Exp(-t * (soundName == "combobreak" ? 12f : 55f));
            float val = soundName switch
            {
                "hitwhistle" => MathF.Sin(2 * MathF.PI * 2400f * t) * 0.25f * env,
                "hitclap" => ((float)rng.NextDouble() * 2f - 1f) * 0.35f * MathF.Exp(-t * 80f),
                "hitfinish" => (MathF.Sin(2 * MathF.PI * 160f * t) + ((float)rng.NextDouble() * 2f - 1f) * 0.4f) * 0.3f * env,
                "slidertick" => MathF.Sin(2 * MathF.PI * 1200f * t) * 0.2f * MathF.Exp(-t * 110f),
                "combobreak" => MathF.Sin(2 * MathF.PI * (300f - t * 500f) * t) * 0.3f * env,
                _ => MathF.Sin(2 * MathF.PI * (220f * MathF.Exp(-t * 30f) + 80f) * t) * 0.35f * env
            };
            buf[i * 2] = val;
            buf[i * 2 + 1] = val;
        }
        return buf;
    }

    private static float[] DecodeAudioSmart(string path)
    {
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
                pos += size + (size & 1);
            }

            if (dataOffset < 0 || channels <= 0 || sampleRate <= 0) return null;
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

            // Linear resample to 48kHz
            int dstFrames = (int)Math.Ceiling(srcFrames * (double)SampleRate / sampleRate);
            var dst = new float[dstFrames * 2];
            double step = (double)sampleRate / SampleRate;
            for (int i = 0; i < dstFrames; i++)
            {
                double srcPos = i * step;
                int i0 = Math.Min((int)srcPos, srcFrames - 1);
                int i1 = Math.Min(i0 + 1, srcFrames - 1);
                float frac = (float)(srcPos - i0);
                dst[i * 2] = srcStereo[i0 * 2] * (1 - frac) + srcStereo[i1 * 2] * frac;
                dst[i * 2 + 1] = srcStereo[i0 * 2 + 1] * (1 - frac) + srcStereo[i1 * 2 + 1] * frac;
            }
            return dst;
        }
        catch
        {
            return null;
        }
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

        byte[] raw = ms.ToArray();
        int floatCount = raw.Length / 4;
        var samples = new float[floatCount];
        Buffer.BlockCopy(raw, 0, samples, 0, floatCount * 4);
        return samples;
    }

    private static Dictionary<string, string> IndexAudioFiles(string dir)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return dict;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                string ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext is ".wav" or ".ogg" or ".mp3")
                {
                    string key = Path.GetFileNameWithoutExtension(f);
                    // Prefer wav over ogg over mp3
                    if (!dict.ContainsKey(key) || ext == ".wav")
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
