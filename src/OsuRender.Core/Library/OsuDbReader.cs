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
    public static Dictionary<string, OsuDbBeatmapEntry> ReadBeatmapIndex(string osuDbPath)
    {
        var result = new Dictionary<string, OsuDbBeatmapEntry>(StringComparer.OrdinalIgnoreCase);
        using var fs = File.OpenRead(osuDbPath);
        using var br = new BinaryReader(fs, Encoding.UTF8);

        int version = br.ReadInt32();
        br.ReadInt32(); // FolderCount
        br.ReadBoolean(); // AccountUnlocked
        br.ReadInt64(); // AccountUnlockDate
        ReplayParser.ReadOsuString(br); // PlayerName
        int beatmapCount = br.ReadInt32();

        for (int i = 0; i < beatmapCount; i++)
        {
            if (version < 20191106)
                br.ReadInt32(); // Entry size in bytes

            string artist = ReplayParser.ReadOsuString(br);
            string artistUnicode = ReplayParser.ReadOsuString(br);
            string title = ReplayParser.ReadOsuString(br);
            string titleUnicode = ReplayParser.ReadOsuString(br);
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
                stdStars = ReadStarRatingDict(br, version);
                for (int m = 1; m < 4; m++)
                    SkipStarRatingDict(br, version);
            }

            br.ReadInt32(); // DrainTime
            br.ReadInt32(); // TotalTime
            br.ReadInt32(); // AudioPreviewTime

            int timingPointsCount = br.ReadInt32();
            fs.Position += timingPointsCount * 17L; // double(8) + double(8) + bool(1)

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
            ReplayParser.ReadOsuString(br); // SongSource
            ReplayParser.ReadOsuString(br); // SongTags
            br.ReadInt16(); // OnlineOffset
            ReplayParser.ReadOsuString(br); // TitleFont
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

    private static Dictionary<int, double>? ReadStarRatingDict(BinaryReader br, int version)
    {
        int count = br.ReadInt32();
        if (count <= 0) return null;
        var dict = new Dictionary<int, double>(count);
        for (int i = 0; i < count; i++)
        {
            br.ReadByte(); // 0x08 (int key marker)
            int modsKey = br.ReadInt32();
            byte valMarker = br.ReadByte();
            double sr = (version >= 20250107 || valMarker == 0x0C)
                ? br.ReadSingle()
                : br.ReadDouble();
            dict[modsKey] = sr;
        }
        return dict;
    }

    private static void SkipStarRatingDict(BinaryReader br, int version)
    {
        int count = br.ReadInt32();
        for (int i = 0; i < count; i++)
        {
            br.ReadByte(); // 0x08 (int key marker)
            br.ReadInt32(); // mods bitmask
            byte valMarker = br.ReadByte();
            if (version >= 20250107 || valMarker == 0x0C) // float in newer versions (0x0C = single, 0x0D = double)
                br.ReadSingle();
            else
                br.ReadDouble();
        }
    }
}
