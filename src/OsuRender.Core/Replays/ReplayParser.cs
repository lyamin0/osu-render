using System.Globalization;
using System.Text;
using SevenZip.Compression.LZMA;
using OsuRender.Core.Beatmaps;

namespace OsuRender.Core.Replays;

public static class ReplayParser
{
    public static Replay ParseFile(string filePath, bool parseFrames = true)
    {
        using var fs = File.OpenRead(filePath);
        var replay = ParseStream(fs, parseFrames);
        replay.FilePath = Path.GetFullPath(filePath);
        return replay;
    }

    public static Replay ParseStream(Stream stream, bool parseFrames = true)
    {
        using var br = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        var replay = new Replay
        {
            GameMode = br.ReadByte(),
            GameVersion = br.ReadInt32(),
            BeatmapMd5 = ReadOsuString(br),
            PlayerName = ReadOsuString(br),
            ReplayMd5 = ReadOsuString(br),
            Count300 = br.ReadUInt16(),
            Count100 = br.ReadUInt16(),
            Count50 = br.ReadUInt16(),
            CountGeki = br.ReadUInt16(),
            CountKatu = br.ReadUInt16(),
            CountMiss = br.ReadUInt16(),
            TotalScore = br.ReadInt32(),
            MaxCombo = br.ReadUInt16(),
            PerfectCombo = br.ReadBoolean(),
            Mods = (Mods)br.ReadUInt32(),
            LifeBarGraph = ReadOsuString(br),
            Timestamp = SafeFromTicks(br.ReadInt64())
        };

        int dataLength = br.ReadInt32();
        if (dataLength > 0)
        {
            byte[] compressed = br.ReadBytes(dataLength);
            if (parseFrames)
            {
                string decompressed = DecompressLzma(compressed);
                ParseFramesString(decompressed, replay);
            }
        }

        if (stream.CanSeek && stream.Position + 8 <= stream.Length)
        {
            replay.OnlineScoreId = br.ReadInt64();
        }

        return replay;
    }

    private static DateTime SafeFromTicks(long ticks)
    {
        if (ticks <= DateTime.MinValue.Ticks || ticks >= DateTime.MaxValue.Ticks)
            return DateTime.UtcNow;
        return new DateTime(ticks, DateTimeKind.Utc);
    }

    internal static string ReadOsuString(BinaryReader br)
    {
        byte marker = br.ReadByte();
        if (marker == 0x00) return string.Empty;
        if (marker != 0x0B)
            throw new InvalidDataException($"Unexpected osu! string marker 0x{marker:X2}");

        int byteCount = ReadUleb128(br);
        if (byteCount <= 0) return string.Empty;
        byte[] bytes = br.ReadBytes(byteCount);
        return Encoding.UTF8.GetString(bytes);
    }

    internal static int ReadUleb128(BinaryReader br)
    {
        int result = 0;
        int shift = 0;
        while (true)
        {
            byte b = br.ReadByte();
            result |= (b & 0x7F) << shift;
            if ((b & 0x80) == 0) break;
            shift += 7;
        }
        return result;
    }

    private static string DecompressLzma(byte[] compressed)
    {
        if (compressed.Length < 13) return string.Empty;

        using var input = new MemoryStream(compressed);
        byte[] properties = new byte[5];
        if (input.Read(properties, 0, 5) != 5) return string.Empty;

        byte[] sizeBytes = new byte[8];
        if (input.Read(sizeBytes, 0, 8) != 8) return string.Empty;
        long outSize = BitConverter.ToInt64(sizeBytes, 0);

        var decoder = new SevenZip.Compression.LZMA.Decoder();
        decoder.SetDecoderProperties(properties);

        using var output = new MemoryStream(outSize > 0 && outSize < 64 * 1024 * 1024 ? (int)outSize : 4096);
        long compressedSize = input.Length - input.Position;
        decoder.Code(input, output, compressedSize, outSize, null);
        return Encoding.UTF8.GetString(output.ToArray());
    }

    private static void ParseFramesString(string raw, Replay replay)
    {
        if (string.IsNullOrEmpty(raw)) return;

        double currentTime = 0;
        var span = raw.AsSpan();
        int start = 0;
        int rawIndex = 0;

        while (start < span.Length)
        {
            int comma = span[start..].IndexOf(',');
            var token = comma < 0 ? span[start..] : span.Slice(start, comma);
            start = comma < 0 ? span.Length : start + comma + 1;

            if (token.IsEmpty) continue;

            // Format: w|x|y|keys
            int p1 = token.IndexOf('|');
            if (p1 < 0) continue;
            var sW = token[..p1];

            var rest1 = token[(p1 + 1)..];
            int p2 = rest1.IndexOf('|');
            if (p2 < 0) continue;
            var sX = rest1[..p2];

            var rest2 = rest1[(p2 + 1)..];
            int p3 = rest2.IndexOf('|');
            if (p3 < 0) continue;
            var sY = rest2[..p3];
            var sKeys = rest2[(p3 + 1)..];

            if (!double.TryParse(sW, NumberStyles.Float, CultureInfo.InvariantCulture, out double w))
                continue;
            if (!float.TryParse(sX, NumberStyles.Float, CultureInfo.InvariantCulture, out float x))
                continue;
            if (!float.TryParse(sY, NumberStyles.Float, CultureInfo.InvariantCulture, out float y))
                continue;
            if (!int.TryParse(sKeys, NumberStyles.Integer, CultureInfo.InvariantCulture, out int keys))
                continue;

            if ((long)w == -12345)
            {
                replay.Seed = keys;
                continue;
            }

            currentTime += w;
            int idx = rawIndex++;

            // osu!stable prepends dummy frames at index 0 and 1 with (256, -500)
            if (idx <= 1 && MathF.Abs(x - 256f) < 0.01f && MathF.Abs(y - (-500f)) < 0.01f)
                continue;

            if (w < 0)
                continue;

            replay.Frames.Add(new ReplayFrame(currentTime, x, y, (ReplayKeys)keys));
        }
    }
}
