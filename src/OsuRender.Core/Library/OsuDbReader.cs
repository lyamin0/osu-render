using System.Text;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Replays;

namespace OsuRender.Core.Library;

public sealed record OsuDbBeatmapEntry(
    string Artist,
    string Title,
    string Creator,
    string Difficulty,
    string AudioFilename,
    string Md5Hash,
    string OsuFilename,
    string FolderName,
    byte Mode,
    int BeatmapId,
    int BeatmapSetId,
    IReadOnlyDictionary<int, double>? StarRatings = null)
{
    public double GetStarRating(Mods mods)
    {
        if (StarRatings == null || StarRatings.Count == 0) return 0.0;

        // osu!.db caches std SR keyed by difficulty-affecting mods (EZ=2, HR=16, DT=64, HT=256)
        Mods normalized = mods;
        if (normalized.HasFlag(Mods.Nightcore))
            normalized = (normalized & ~Mods.Nightcore) | Mods.DoubleTime;

        int key = (int)(normalized & (Mods.Easy | Mods.HardRock | Mods.DoubleTime | Mods.HalfTime));
        if (StarRatings.TryGetValue(key, out double sr) && sr > 0.0)
            return sr;
        if (StarRatings.TryGetValue(0, out double nm) && nm > 0.0)
            return nm;
        return 0.0;
    }
}

public static class OsuDbReader
{
    private const int MaxBeatmapCount = 2_000_000;
    private const int MaxDictEntries = 100_000;
    private const int MaxStringBytes = 16 * 1024 * 1024;

    public static Dictionary<string, OsuDbBeatmapEntry> ReadBeatmapIndex(string osuDbPath)
    {
        var result = new Dictionary<string, OsuDbBeatmapEntry>(StringComparer.OrdinalIgnoreCase);
        using var fs = File.OpenRead(osuDbPath);
        using var bs = new BufferedStream(fs, 65536);
        using var br = new BinaryReader(bs, Encoding.UTF8);

        int version = br.ReadInt32();
        br.ReadInt32(); // FolderCount
        br.ReadBoolean(); // AccountUnlocked
        br.ReadInt64(); // AccountUnlockDate
        SkipOsuString(br, bs); // PlayerName
        int beatmapCount = br.ReadInt32();
        if (beatmapCount < 0 || beatmapCount > MaxBeatmapCount)
            throw new InvalidDataException($"Invalid osu!.db beatmap count: {beatmapCount}");

        for (int i = 0; i < beatmapCount; i++)
        {
            if (version < 20191106)
                br.ReadInt32(); // Entry size in bytes

            string artist = ReplayParser.ReadOsuString(br);
            SkipOsuString(br, bs); // artistUnicode
            string title = ReplayParser.ReadOsuString(br);
            SkipOsuString(br, bs); // titleUnicode
            string creator = ReplayParser.ReadOsuString(br);
            string difficulty = ReplayParser.ReadOsuString(br);
            string audioFilename = ReplayParser.ReadOsuString(br);
            string md5 = ReplayParser.ReadOsuString(br);
            string osuFilename = ReplayParser.ReadOsuString(br);
            br.ReadByte(); // RankedStatus
            br.ReadUInt16(); // Circles
            br.ReadUInt16(); // Sliders
            br.ReadUInt16(); // Spinners
            br.ReadInt64(); // LastModified

            if (version < 20140609)
            {
                br.ReadByte(); // AR
                br.ReadByte(); // CS
                br.ReadByte(); // HP
                br.ReadByte(); // OD
            }
            else
            {
                br.ReadSingle(); // AR
                br.ReadSingle(); // CS
                br.ReadSingle(); // HP
                br.ReadSingle(); // OD
            }

            br.ReadDouble(); // SliderVelocity

            Dictionary<int, double>? stdStars = null;
            if (version >= 20140609)
            {
                // 4 star rating dictionaries (std, taiko, ctb, mania)
                stdStars = ReadStarRatingDict(br);
                for (int m = 1; m < 4; m++)
                    SkipStarRatingDict(br);
            }

            br.ReadInt32(); // DrainTime
            br.ReadInt32(); // TotalTime
            br.ReadInt32(); // AudioPreviewTime

            int timingPointsCount = br.ReadInt32();
            long tpBytes = (long)timingPointsCount * 17L; // double(8) + double(8) + bool(1)
            if (timingPointsCount < 0 || tpBytes > bs.Length - bs.Position)
                throw new InvalidDataException($"Invalid timing points count in osu!.db: {timingPointsCount}");
            bs.Position += tpBytes;

            int beatmapId = br.ReadInt32();
            int beatmapSetId = br.ReadInt32();
            br.ReadInt32(); // ThreadId
            br.ReadByte(); // GradeStd
            br.ReadByte(); // GradeTaiko
            br.ReadByte(); // GradeCtb
            br.ReadByte(); // GradeMania
            br.ReadInt16(); // LocalOffset
            br.ReadSingle(); // StackLeniency
            byte mode = br.ReadByte();
            SkipOsuString(br, bs); // SongSource
            SkipOsuString(br, bs); // SongTags
            br.ReadInt16(); // OnlineOffset
            SkipOsuString(br, bs); // TitleFont
            br.ReadBoolean(); // Unplayed
            br.ReadInt64(); // LastPlayed
            br.ReadBoolean(); // IsOsz2
            string folderName = ReplayParser.ReadOsuString(br);
            br.ReadInt64(); // LastCheckedAgainstRepo
            br.ReadBoolean(); // IgnoreBeatmapSounds
            br.ReadBoolean(); // IgnoreBeatmapSkin
            br.ReadBoolean(); // DisableStoryboard
            br.ReadBoolean(); // DisableVideo
            br.ReadBoolean(); // VisualOverride

            if (version < 20140609)
                br.ReadInt16(); // Unknown

            br.ReadInt32(); // LastModificationTime
            br.ReadByte(); // ManiaScrollSpeed

            if (!string.IsNullOrEmpty(md5))
            {
                result[md5] = new OsuDbBeatmapEntry(
                    artist, title, creator, difficulty, audioFilename,
                    md5, osuFilename, folderName, mode, beatmapId, beatmapSetId, stdStars);
            }
        }

        return result;
    }

    private static void SkipOsuString(BinaryReader br, Stream stream)
    {
        byte marker = br.ReadByte();
        if (marker == 0x00) return;
        if (marker != 0x0B)
            throw new InvalidDataException($"Unexpected osu! string marker 0x{marker:X2}");

        int byteCount = ReplayParser.ReadUleb128(br);
        if (byteCount < 0 || byteCount > MaxStringBytes || byteCount > stream.Length - stream.Position)
            throw new InvalidDataException($"Invalid osu! string byte length in osu!.db: {byteCount}");
        if (byteCount > 0)
            stream.Position += byteCount;
    }

    private static Dictionary<int, double>? ReadStarRatingDict(BinaryReader br)
    {
        int count = br.ReadInt32();
        if (count == 0) return null;
        if (count < 0 || count > MaxDictEntries)
            throw new InvalidDataException($"Invalid star rating dictionary count in osu!.db: {count}");

        var dict = new Dictionary<int, double>(count);
        for (int i = 0; i < count; i++)
        {
            br.ReadByte(); // 0x08 (int key marker)
            int modsKey = br.ReadInt32();
            byte valMarker = br.ReadByte();
            double sr = valMarker switch
            {
                0x0C => br.ReadSingle(),
                0x0D => br.ReadDouble(),
                _ => throw new InvalidDataException($"Unexpected star rating marker 0x{valMarker:X2} in osu!.db")
            };
            dict[modsKey] = sr;
        }
        return dict;
    }

    private static void SkipStarRatingDict(BinaryReader br)
    {
        int count = br.ReadInt32();
        if (count == 0) return;
        if (count < 0 || count > MaxDictEntries)
            throw new InvalidDataException($"Invalid star rating dictionary count in osu!.db: {count}");

        for (int i = 0; i < count; i++)
        {
            br.ReadByte(); // 0x08 (int key marker)
            br.ReadInt32(); // mods bitmask
            byte valMarker = br.ReadByte();
            if (valMarker == 0x0C)
                br.ReadSingle();
            else if (valMarker == 0x0D)
                br.ReadDouble();
            else
                throw new InvalidDataException($"Unexpected star rating marker 0x{valMarker:X2} in osu!.db");
        }
    }
}
