using System.Globalization;
using System.Text;
using SevenZip.Compression.LZMA;
using OsuRender.Core.Beatmaps;

namespace OsuRender.Core.Replays;

public static class ReplayParser
{
    private const int MaxReplayStringBytes = 16 * 1024 * 1024;
    private const int MaxCompressedReplayBytes = 64 * 1024 * 1024;
    private const int MaxDecompressedReplayBytes = 64 * 1024 * 1024;

    private sealed class BoundedMemoryStream : MemoryStream
    {
        private readonly int _maxBytes;
        public BoundedMemoryStream(int maxBytes, int initialCapacity) : base(initialCapacity) => _maxBytes = maxBytes;

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (Length + count > _maxBytes)
                throw new InvalidDataException($"Decompressed replay exceeds limit of {_maxBytes} bytes.");
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (Length + buffer.Length > _maxBytes)
                throw new InvalidDataException($"Decompressed replay exceeds limit of {_maxBytes} bytes.");
            base.Write(buffer);
        }

        public override void WriteByte(byte value)
        {
            if (Length + 1 > _maxBytes)
                throw new InvalidDataException($"Decompressed replay exceeds limit of {_maxBytes} bytes.");
            base.WriteByte(value);
        }
    }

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
        if (dataLength < 0 || dataLength > MaxCompressedReplayBytes)
            throw new InvalidDataException($"Invalid compressed replay length: {dataLength}");

        if (dataLength > 0)
        {
            if (!parseFrames && stream.CanSeek)
            {
                if (stream.Position + dataLength > stream.Length)
                    throw new EndOfStreamException("Replay data length exceeds stream length.");
                stream.Seek(dataLength, SeekOrigin.Current);
            }
            else
            {
                byte[] compressed = ReadExactBytes(br, dataLength);
                if (parseFrames)
                {
                    string decompressed = DecompressLzma(compressed);
                    ParseFramesString(decompressed, replay);
                }
            }
        }

        if (stream.CanSeek && stream.Position + 8 <= stream.Length)
        {
            replay.OnlineScoreId = br.ReadInt64();
        }

        return replay;
    }

    private static byte[] ReadExactBytes(BinaryReader br, int count)
    {
        byte[] bytes = new byte[count];
        int offset = 0;
        while (offset < count)
        {
            int n = br.Read(bytes, offset, count - offset);
            if (n == 0)
                throw new EndOfStreamException($"Unexpected end of stream while reading {count} bytes.");
            offset += n;
        }
        return bytes;
    }

    private static DateTime SafeFromTicks(long ticks)
    {
        if (ticks <= DateTime.MinValue.Ticks || ticks >= DateTime.MaxValue.Ticks || ticks == 0)
            return DateTime.UnixEpoch;
        return new DateTime(ticks, DateTimeKind.Utc);
    }

    internal static string ReadOsuString(BinaryReader br)
    {
        byte marker = br.ReadByte();
        if (marker == 0x00) return string.Empty;
        if (marker != 0x0B)
            throw new InvalidDataException($"Unexpected osu! string marker 0x{marker:X2}");

        int byteCount = ReadUleb128(br);
        if (byteCount < 0 || byteCount > MaxReplayStringBytes)
            throw new InvalidDataException($"Invalid osu! string byte length: {byteCount}");
        if (byteCount == 0) return string.Empty;

        byte[] bytes = ReadExactBytes(br, byteCount);
        return Encoding.UTF8.GetString(bytes);
    }

    internal static int ReadUleb128(BinaryReader br)
    {
        uint result = 0;
        int shift = 0;
        for (int i = 0; i < 5; i++)
        {
            byte b = br.ReadByte();
            result |= (uint)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                if (result > int.MaxValue)
                    throw new InvalidDataException("ULEB128 length exceeds Int32.MaxValue.");
                return (int)result;
            }
            shift += 7;
        }
        throw new InvalidDataException("Malformed ULEB128 exceeded 5 bytes.");
    }

    private static string DecompressLzma(byte[] compressed)
    {
        if (compressed.Length < 13) return string.Empty;

        using var input = new MemoryStream(compressed);
        byte[] properties = new byte[5];
        input.ReadExactly(properties, 0, 5);

        byte[] sizeBytes = new byte[8];
        input.ReadExactly(sizeBytes, 0, 8);
        long outSize = BitConverter.ToInt64(sizeBytes, 0);
        if (outSize > MaxDecompressedReplayBytes)
            throw new InvalidDataException($"Declared replay uncompressed size {outSize} exceeds limit.");

        var decoder = new SevenZip.Compression.LZMA.Decoder();
        decoder.SetDecoderProperties(properties);

        int initCap = outSize > 0 ? (int)Math.Min(outSize, MaxDecompressedReplayBytes) : 4096;
        using var output = new BoundedMemoryStream(MaxDecompressedReplayBytes, initCap);
        long compressedSize = input.Length - input.Position;
        decoder.Code(input, output, compressedSize, outSize, null);
        return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
    }

    private static void ParseFramesString(string raw, Replay replay)
    {
        if (string.IsNullOrEmpty(raw)) return;

        double currentTime = 0;
        double lastEmittedTime = double.NegativeInfinity;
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

            if (!double.TryParse(sW, NumberStyles.Float, CultureInfo.InvariantCulture, out double w) || !double.IsFinite(w))
                continue;
            if (!float.TryParse(sX, NumberStyles.Float, CultureInfo.InvariantCulture, out float x) || !float.IsFinite(x))
                continue;
            if (!float.TryParse(sY, NumberStyles.Float, CultureInfo.InvariantCulture, out float y) || !float.IsFinite(y))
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

            double emittedTime = double.IsNegativeInfinity(lastEmittedTime)
                ? currentTime
                : Math.Max(lastEmittedTime, currentTime);
            lastEmittedTime = emittedTime;
            replay.Frames.Add(new ReplayFrame(emittedTime, x, y, (ReplayKeys)keys));
        }
    }
}
