using System.Globalization;
using System.Numerics;
using System.Text;
using SevenZip;
using SevenZip.Compression.LZMA;
using OsuRender.Core.Beatmaps;

namespace OsuRender.Core.Replays;

public static class ReplayWriter
{
    public static void WriteFile(string filePath, Replay replay)
    {
        using var fs = File.Create(filePath);
        WriteStream(fs, replay);
    }

    public static void WriteStream(Stream stream, Replay replay)
    {
        using var bw = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        bw.Write((byte)replay.GameMode);
        bw.Write(replay.GameVersion);
        WriteOsuString(bw, replay.BeatmapMd5);
        WriteOsuString(bw, replay.PlayerName);
        WriteOsuString(bw, replay.ReplayMd5);
        bw.Write(replay.Count300);
        bw.Write(replay.Count100);
        bw.Write(replay.Count50);
        bw.Write(replay.CountGeki);
        bw.Write(replay.CountKatu);
        bw.Write(replay.CountMiss);
        bw.Write(replay.TotalScore);
        bw.Write(replay.MaxCombo);
        bw.Write(replay.PerfectCombo);
        bw.Write((uint)replay.Mods);
        WriteOsuString(bw, replay.LifeBarGraph);
        bw.Write(replay.Timestamp.ToUniversalTime().Ticks);

        byte[] compressed = CompressFrames(replay);
        bw.Write(compressed.Length);
        bw.Write(compressed);
        bw.Write(replay.OnlineScoreId);
    }

    private static void WriteOsuString(BinaryWriter bw, string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            bw.Write((byte)0x00);
            return;
        }
        bw.Write((byte)0x0B);
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        WriteUleb128(bw, bytes.Length);
        bw.Write(bytes);
    }

    private static void WriteUleb128(BinaryWriter bw, int value)
    {
        uint v = (uint)value;
        do
        {
            byte b = (byte)(v & 0x7F);
            v >>= 7;
            if (v != 0) b |= 0x80;
            bw.Write(b);
        } while (v != 0);
    }

    private static byte[] CompressFrames(Replay replay)
    {
        var sb = new StringBuilder();
        double lastTime = 0;
        foreach (var f in replay.Frames)
        {
            long delta = (long)Math.Round(f.Time - lastTime);
            lastTime += delta;
            sb.Append(delta.ToString(CultureInfo.InvariantCulture)).Append('|')
              .Append(f.X.ToString("0.###", CultureInfo.InvariantCulture)).Append('|')
              .Append(f.Y.ToString("0.###", CultureInfo.InvariantCulture)).Append('|')
              .Append(((int)f.Keys).ToString(CultureInfo.InvariantCulture)).Append(',');
        }
        sb.Append("-12345|0|0|").Append(replay.Seed).Append(',');

        byte[] raw = Encoding.UTF8.GetBytes(sb.ToString());
        using var input = new MemoryStream(raw);
        using var output = new MemoryStream();

        var encoder = new SevenZip.Compression.LZMA.Encoder();
        encoder.SetCoderProperties(
            new[] { CoderPropID.DictionarySize },
            new object[] { 1 << 20 });
        encoder.WriteCoderProperties(output);
        output.Write(BitConverter.GetBytes((long)raw.Length), 0, 8);
        encoder.Code(input, output, raw.Length, -1, null);
        return output.ToArray();
    }

    /// <summary>
    /// Generates a deterministic autoplay replay for testing simulation accuracy.
    /// </summary>
    public static Replay GenerateAutoplay(Beatmap map, Mods mods)
    {
        var diff = DifficultyMods.CalculateDifficulty(map, mods);
        var replay = new Replay
        {
            GameMode = 0,
            GameVersion = 20250101,
            BeatmapMd5 = map.Md5Hash,
            PlayerName = "Autoplay",
            Mods = mods | Mods.Autoplay,
            Timestamp = DateTime.UtcNow
        };

        if (map.HitObjects.Count == 0) return replay;

        const double stepMs = 1000.0 / 120.0; // 120 Hz frames
        double startTime = Math.Min(0, map.HitObjects[0].Time - 500);
        double endTime = map.HitObjects[^1].EndTime + 500;

        // Build target trajectory waypoints: (time, pos, keys)
        var frames = replay.Frames;
        frames.Add(new ReplayFrame(0, 256, -500, ReplayKeys.None));

        var objects = map.HitObjects;
        int objIdx = 0;
        Vector2 lastPos = new(256, 192);
        double lastTime = startTime;

        for (int i = 0; i < objects.Count; i++)
        {
            var obj = objects[i];
            var objStartPos = obj.StackedPosition(diff.StackOffset);

            // Move smoothly to objStartPos before obj.Time
            double moveStart = Math.Max(lastTime, obj.Time - Math.Min(150, obj.Time - lastTime));
            if (obj.Time - moveStart > stepMs)
            {
                for (double t = moveStart + stepMs; t < obj.Time - 1; t += stepMs)
                {
                    float alpha = (float)((t - moveStart) / (obj.Time - moveStart));
                    var pos = Vector2.Lerp(lastPos, objStartPos, alpha);
                    frames.Add(new ReplayFrame(t, pos.X, pos.Y, ReplayKeys.None));
                }
            }

            if (obj is HitCircle)
            {
                frames.Add(new ReplayFrame(obj.Time, objStartPos.X, objStartPos.Y, ReplayKeys.K1));
                frames.Add(new ReplayFrame(obj.Time + 20, objStartPos.X, objStartPos.Y, ReplayKeys.None));
                lastPos = objStartPos;
                lastTime = obj.Time + 20;
            }
            else if (obj is Slider slider)
            {
                for (double t = slider.Time; t < slider.EndTime; t += stepMs)
                {
                    var pos = slider.PositionAtTime(t, diff.StackOffset);
                    frames.Add(new ReplayFrame(t, pos.X, pos.Y, ReplayKeys.K1));
                }
                var endPos = slider.PositionAtTime(slider.EndTime, diff.StackOffset);
                frames.Add(new ReplayFrame(slider.EndTime, endPos.X, endPos.Y, ReplayKeys.K1));
                frames.Add(new ReplayFrame(slider.EndTime + 15, endPos.X, endPos.Y, ReplayKeys.None));
                lastPos = endPos;
                lastTime = slider.EndTime + 15;
            }
            else if (obj is Spinner spinner)
            {
                var center = new Vector2(256, 192);
                double angle = 0;
                const double spinRadius = 60.0;
                const double radPerMs = 0.030; // ~286 RPM (fast enough for any OD)
                for (double t = spinner.Time; t <= spinner.EndTime; t += stepMs)
                {
                    angle += stepMs * radPerMs;
                    var pos = center + new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle)) * (float)spinRadius;
                    frames.Add(new ReplayFrame(t, pos.X, pos.Y, ReplayKeys.K1));
                }
                frames.Add(new ReplayFrame(spinner.EndTime + 15, center.X, center.Y, ReplayKeys.None));
                lastPos = center;
                lastTime = spinner.EndTime + 15;
            }

            objIdx++;
        }

        // Ensure monotonic times
        for (int i = 1; i < frames.Count; i++)
        {
            if (frames[i].Time < frames[i - 1].Time)
                frames[i] = frames[i] with { Time = frames[i - 1].Time };
        }

        return replay;
    }
}
