using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace OsuRender.Core.Beatmaps;

public static class BeatmapParser
{
    private static readonly RgbColor[] DefaultComboColours =
    {
        new(255, 192, 0),
        new(0, 202, 0),
        new(18, 124, 255),
        new(242, 24, 57)
    };

    public static Beatmap ParseFile(string filePath)
    {
        byte[] bytes = File.ReadAllBytes(filePath);
        string md5 = Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();
        string text = Encoding.UTF8.GetString(bytes);
        var beatmap = ParseString(text);
        beatmap.Md5Hash = md5;
        beatmap.FilePath = Path.GetFullPath(filePath);
        beatmap.DirectoryPath = Path.GetDirectoryName(beatmap.FilePath) ?? string.Empty;
        return beatmap;
    }

    public static List<Beatmap> ExtractAndParseOsz(string oszPath, string extractRoot)
    {
        string hash;
        using (var fs = File.OpenRead(oszPath))
        {
            hash = Convert.ToHexString(MD5.HashData(fs)).ToLowerInvariant();
        }

        string destDir = Path.Combine(extractRoot, hash);
        if (!Directory.Exists(destDir) || Directory.GetFiles(destDir, "*.osu", SearchOption.AllDirectories).Length == 0)
        {
            ExtractZipSafely(oszPath, destDir);
        }

        var result = new List<Beatmap>();
        foreach (var osuFile in Directory.GetFiles(destDir, "*.osu", SearchOption.AllDirectories))
        {
            try
            {
                result.Add(ParseFile(osuFile));
            }
            catch
            {
                // Skip unreadable .osu files inside archive
            }
        }
        return result;
    }

    private static void ExtractZipSafely(string zipPath, string destDir)
    {
        const int MaxEntries = 512;
        const long MaxTotalBytes = 512L * 1024 * 1024;

        Directory.CreateDirectory(destDir);
        string destFull = Path.GetFullPath(destDir);
        if (!destFull.EndsWith(Path.DirectorySeparatorChar))
            destFull += Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(zipPath);
        if (archive.Entries.Count > MaxEntries)
            throw new InvalidDataException($"Archive contains too many entries ({archive.Entries.Count} > {MaxEntries}).");

        long totalUncompressed = 0;
        byte[] buffer = new byte[81920];
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
                continue; // Directory entry

            string targetPath = Path.GetFullPath(Path.Combine(destFull, entry.FullName));
            if (!targetPath.StartsWith(destFull, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Blocked unsafe zip entry path: {entry.FullName}");

            string? parent = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);

            using var src = entry.Open();
            using var dst = File.Create(targetPath);
            int read;
            while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
            {
                totalUncompressed += read;
                if (totalUncompressed > MaxTotalBytes)
                    throw new InvalidDataException($"Archive exceeds maximum uncompressed size limit ({MaxTotalBytes} bytes).");
                dst.Write(buffer, 0, read);
            }
        }
    }

    public static Beatmap ParseString(string content)
    {
        if (content.Length > 0 && content[0] == '\uFEFF')
            content = content[1..];

        var map = new Beatmap();
        var numberedComboColours = new List<(int Number, int Order, RgbColor Color)>();
        string section = string.Empty;
        bool hasApproachRate = false;

        using var reader = new StringReader(content);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) != null)
        {
            string line = rawLine.Trim().TrimStart('\uFEFF');
            if (line.Length == 0) continue;

            // Format version header
            if (line.StartsWith("osu file format v", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(line["osu file format v".Length..].Trim(), out int ver))
                    map.FormatVersion = ver;
                continue;
            }

            if (line.StartsWith("//")) continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1].Trim();
                continue;
            }

            switch (section)
            {
                case "General":
                    ParseKeyValue(line, (k, v) =>
                    {
                        switch (k)
                        {
                            case "AudioFilename": map.AudioFilename = v; break;
                            case "AudioLeadIn": map.AudioLeadIn = ParseInt(v); break;
                            case "PreviewTime": map.PreviewTime = ParseInt(v, -1); break;
                            case "Countdown": map.Countdown = ParseInt(v, 1); break;
                            case "SampleSet": map.SampleSet = ParseSampleSet(v); break;
                            case "StackLeniency": map.StackLeniency = ParseFloat(v, 0.7f); break;
                            case "Mode": map.Mode = ParseInt(v); break;
                        }
                    });
                    break;

                case "Metadata":
                    ParseKeyValue(line, (k, v) =>
                    {
                        switch (k)
                        {
                            case "Title": map.Title = v; break;
                            case "TitleUnicode": map.TitleUnicode = v; break;
                            case "Artist": map.Artist = v; break;
                            case "ArtistUnicode": map.ArtistUnicode = v; break;
                            case "Creator": map.Creator = v; break;
                            case "Version": map.Version = v; break;
                            case "Source": map.Source = v; break;
                            case "Tags": map.Tags = v; break;
                            case "BeatmapID": map.BeatmapId = ParseInt(v); break;
                            case "BeatmapSetID": map.BeatmapSetId = ParseInt(v); break;
                        }
                    });
                    break;

                case "Difficulty":
                    ParseKeyValue(line, (k, v) =>
                    {
                        switch (k)
                        {
                            case "HPDrainRate": map.HPDrainRate = ParseFloat(v, 5f); break;
                            case "CircleSize": map.CircleSize = ParseFloat(v, 5f); break;
                            case "OverallDifficulty": map.OverallDifficulty = ParseFloat(v, 5f); break;
                            case "ApproachRate":
                                map.ApproachRate = ParseFloat(v, 5f);
                                hasApproachRate = true;
                                break;
                            case "SliderMultiplier": map.SliderMultiplier = ParseDouble(v, 1.4); break;
                            case "SliderTickRate": map.SliderTickRate = ParseDouble(v, 1.0); break;
                        }
                    });
                    break;

                case "Events":
                    ParseEventLine(line, map);
                    break;

                case "TimingPoints":
                    ParseTimingPointLine(line, map);
                    break;

                case "Colours":
                    ParseColourLine(line, numberedComboColours);
                    break;

                case "HitObjects":
                    ParseHitObjectLine(line, map);
                    break;
            }
        }

        if (!hasApproachRate)
            map.ApproachRate = map.OverallDifficulty;

        if (numberedComboColours.Count > 0)
        {
            numberedComboColours.Sort((a, b) =>
            {
                int cmp = a.Number.CompareTo(b.Number);
                return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
            });
            foreach (var c in numberedComboColours)
                map.ComboColours.Add(c.Color);
        }

        if (map.ComboColours.Count == 0)
            map.ComboColours.AddRange(DefaultComboColours);

        PostProcess(map);
        return map;
    }

    private static void PostProcess(Beatmap map)
    {
        if (map.TimingPoints.Count > 1)
        {
            var sortedTps = map.TimingPoints
                .Select((tp, idx) => (tp, idx))
                .OrderBy(x => x.tp.Time)
                .ThenByDescending(x => x.tp.Uninherited)
                .ThenBy(x => x.idx)
                .Select(x => x.tp)
                .ToList();
            map.TimingPoints.Clear();
            map.TimingPoints.AddRange(sortedTps);
        }

        if (map.HitObjects.Count > 1)
        {
            var sortedObjs = map.HitObjects
                .Select((o, idx) => (o, idx))
                .OrderBy(x => x.o.Time)
                .ThenBy(x => x.idx)
                .Select(x => x.o)
                .ToList();
            map.HitObjects.Clear();
            map.HitObjects.AddRange(sortedObjs);
        }

        TimingPoint? currentUninherited = map.TimingPoints.FirstOrDefault(tp => tp.Uninherited);
        // Before the first inherited green line at or before object time, SV must default to 1.0
        TimingPoint? currentAny = currentUninherited;
        int tpIndex = 0;

        int comboNum = 1;
        int colourIndex = 0;
        bool firstObject = true;
        bool forceNewComboAfterSpinner = false;

        foreach (var obj in map.HitObjects)
        {
            while (tpIndex < map.TimingPoints.Count && map.TimingPoints[tpIndex].Time <= obj.Time)
            {
                var tp = map.TimingPoints[tpIndex];
                if (tp.Uninherited)
                    currentUninherited = tp;
                currentAny = tp;
                tpIndex++;
            }

            obj.TimingPoint = currentAny;
            obj.UninheritedTimingPoint = currentUninherited;

            if (firstObject || obj.NewCombo || obj is Spinner || forceNewComboAfterSpinner)
            {
                if (!firstObject && obj is not Spinner)
                {
                    if (forceNewComboAfterSpinner)
                        obj.NewCombo = true;
                    colourIndex = (colourIndex + 1 + obj.ComboOffset) % map.ComboColours.Count;
                }
                else if (firstObject)
                {
                    colourIndex = obj.ComboOffset % map.ComboColours.Count;
                }
                comboNum = 1;
                firstObject = false;
                forceNewComboAfterSpinner = obj is Spinner;
            }
            else
            {
                comboNum++;
            }

            obj.ComboNumber = comboNum;
            obj.ComboColourIndex = colourIndex;

            if (obj is Slider slider)
            {
                ComputeSliderMetrics(slider, map, currentUninherited, currentAny);
            }
        }
    }

    private static void ComputeSliderMetrics(Slider slider, Beatmap map, TimingPoint? uninherited, TimingPoint? active)
    {
        double beatLength = (uninherited?.BeatLength is > 0 and var bl && double.IsFinite(bl)) ? bl : 500.0;
        double sv = active?.SliderVelocity ?? 1.0;
        double scoringDistance = 100.0 * (map.SliderMultiplier > 0 ? map.SliderMultiplier : 1.4) * sv;
        double velocity = scoringDistance / beatLength; // osu!pixels per ms

        slider.Path.Calculate(slider.CurveType, slider.ControlPoints, slider.PixelLength);
        double spanDuration = velocity > 1e-6 ? slider.PixelLength / velocity : 0.0;
        slider.SpanDuration = spanDuration;

        // Compute ticks (matching osu!stable / lazer rules)
        slider.Ticks.Clear();
        double tickRate = map.SliderTickRate > 0 ? map.SliderTickRate : 1.0;
        double tickIntervalMs = map.FormatVersion < 8
            ? (beatLength / tickRate) / sv
            : beatLength / tickRate;
        if (tickIntervalMs <= 1.0 || spanDuration <= 0) return;

        // osu!stable places ticks every tickIntervalMs, stopping at least 10 ms before span end
        const double minDistanceFromEndMs = 10.0;

        for (int span = 0; span < slider.Repeats; span++)
        {
            double spanStartTime = slider.Time + span * spanDuration;
            bool reversed = (span & 1) == 1;

            // Collect tick offsets within this span using k * tickIntervalMs to prevent cumulative FP drift
            var spanOffsets = new List<double>();
            for (int k = 1; ; k++)
            {
                double t = k * tickIntervalMs;
                if (t >= spanDuration - minDistanceFromEndMs) break;
                spanOffsets.Add(t);
            }

            if (reversed)
                spanOffsets.Reverse();

            foreach (double offsetFromNormalStart in spanOffsets)
            {
                double progressOnPath = offsetFromNormalStart / spanDuration;
                double timeOffsetInSpan = reversed ? spanDuration - offsetFromNormalStart : offsetFromNormalStart;
                slider.Ticks.Add(new SliderTick
                {
                    Time = spanStartTime + timeOffsetInSpan,
                    SpanIndex = span,
                    SpanProgress = (float)progressOnPath,
                    Position = slider.Path.PositionAt(progressOnPath)
                });
            }
        }

        slider.Ticks.Sort((a, b) => a.Time.CompareTo(b.Time));
    }

    private static void ParseKeyValue(string line, Action<string, string> apply)
    {
        int idx = line.IndexOf(':');
        if (idx <= 0) return;
        string key = line[..idx].Trim();
        string val = line[(idx + 1)..].Trim();
        apply(key, val);
    }

    private static void ParseEventLine(string line, Beatmap map)
    {
        var parts = SplitCsvRespectingQuotes(line);
        if (parts.Count < 3) return;

        string p0 = parts[0].Trim();
        string p1 = parts[1].Trim();

        if ((p0 == "0" && p1 == "0") ||
            p0.Equals("Background", StringComparison.OrdinalIgnoreCase))
        {
            string filename = parts[2].Trim().Trim('"');
            if (!string.IsNullOrEmpty(filename) && string.IsNullOrEmpty(map.BackgroundFilename))
                map.BackgroundFilename = filename;
        }
        else if (p0 == "2" || p0.Equals("Break", StringComparison.OrdinalIgnoreCase))
        {
            double start = ParseDouble(p1);
            double end = ParseDouble(parts[2]);
            if (end > start)
                map.BreakPeriods.Add(new BreakPeriod(start, end));
        }
    }

    private static void ParseTimingPointLine(string line, Beatmap map)
    {
        var parts = line.Split(',');
        if (parts.Length < 2) return;

        double time = ParseDouble(parts[0]);
        double beatLength = ParseDouble(parts[1]);
        int meter = parts.Length > 2 ? ParseInt(parts[2], 4) : 4;
        SampleSet sampleSet = parts.Length > 3 ? (SampleSet)ParseInt(parts[3], 1) : SampleSet.Normal;
        int sampleIndex = parts.Length > 4 ? ParseInt(parts[4], 0) : 0;
        int volume = parts.Length > 5 ? ParseInt(parts[5], 100) : 100;
        bool uninherited = parts.Length > 6 ? ParseInt(parts[6], 1) == 1 : beatLength >= 0;
        int effects = parts.Length > 7 ? ParseInt(parts[7], 0) : 0;

        map.TimingPoints.Add(new TimingPoint
        {
            Time = time,
            BeatLength = beatLength,
            Meter = meter,
            SampleSet = sampleSet,
            SampleIndex = sampleIndex,
            Volume = Math.Clamp(volume, 0, 100),
            Uninherited = uninherited,
            Effects = effects
        });
    }

    private static void ParseColourLine(string line, List<(int Number, int Order, RgbColor Color)> list)
    {
        int idx = line.IndexOf(':');
        if (idx <= 0) return;
        string key = line[..idx].Trim();
        if (!key.StartsWith("Combo", StringComparison.OrdinalIgnoreCase)) return;
        int num = int.TryParse(key["Combo".Length..].Trim(), out int n) ? n : int.MaxValue;
        var rgb = line[(idx + 1)..].Trim().Split(',');
        if (rgb.Length < 3) return;
        byte r = (byte)Math.Clamp(ParseInt(rgb[0]), 0, 255);
        byte g = (byte)Math.Clamp(ParseInt(rgb[1]), 0, 255);
        byte b = (byte)Math.Clamp(ParseInt(rgb[2]), 0, 255);
        list.Add((num, list.Count, new RgbColor(r, g, b)));
    }

    private static void ParseHitObjectLine(string line, Beatmap map)
    {
        var parts = line.Split(',');
        if (parts.Length < 5) return;

        float x = ParseFloat(parts[0]);
        float y = ParseFloat(parts[1]);
        double time = ParseDouble(parts[2]);
        int type = ParseInt(parts[3]);
        HitSoundFlags hitSound = (HitSoundFlags)ParseInt(parts[4]);

        bool newCombo = (type & 4) != 0;
        int comboOffset = (type >> 4) & 7;

        if ((type & 1) != 0) // HitCircle
        {
            var sample = parts.Length > 5 ? ParseHitSample(parts[5]) : new HitSampleInfo();
            map.HitObjects.Add(new HitCircle
            {
                X = x,
                Y = y,
                Time = time,
                HitSound = hitSound,
                NewCombo = newCombo,
                ComboOffset = comboOffset,
                Samples = sample
            });
        }
        else if ((type & 2) != 0) // Slider
        {
            if (parts.Length < 8) return;
            var curveParts = parts[5].Split('|');
            CurveType curveType = curveParts[0] switch
            {
                "L" => CurveType.Linear,
                "P" => CurveType.Perfect,
                "C" => CurveType.Catmull,
                _ => CurveType.Bezier
            };

            var controlPoints = new List<Vector2> { new(x, y) };
            for (int i = 1; i < curveParts.Length; i++)
            {
                var xy = curveParts[i].Split(':');
                if (xy.Length >= 2)
                {
                    controlPoints.Add(new Vector2(ParseFloat(xy[0]), ParseFloat(xy[1])));
                }
            }

            int repeats = Math.Max(1, ParseInt(parts[6], 1));
            double pixelLength = Math.Max(0.0, ParseDouble(parts[7]));

            var edgeSounds = new List<HitSoundFlags>();
            if (parts.Length > 8 && !string.IsNullOrWhiteSpace(parts[8]))
            {
                foreach (var es in parts[8].Split('|'))
                    edgeSounds.Add((HitSoundFlags)ParseInt(es));
            }

            var edgeSets = new List<(SampleSet Normal, SampleSet Addition)>();
            if (parts.Length > 9 && !string.IsNullOrWhiteSpace(parts[9]))
            {
                foreach (var es in parts[9].Split('|'))
                {
                    var pair = es.Split(':');
                    var n = pair.Length > 0 ? (SampleSet)ParseInt(pair[0]) : SampleSet.Auto;
                    var a = pair.Length > 1 ? (SampleSet)ParseInt(pair[1]) : SampleSet.Auto;
                    edgeSets.Add((n, a));
                }
            }

            var sample = parts.Length > 10 ? ParseHitSample(parts[10]) : new HitSampleInfo();

            map.HitObjects.Add(new Slider
            {
                X = x,
                Y = y,
                Time = time,
                HitSound = hitSound,
                NewCombo = newCombo,
                ComboOffset = comboOffset,
                CurveType = curveType,
                ControlPoints = controlPoints,
                Repeats = repeats,
                PixelLength = pixelLength,
                EdgeSounds = edgeSounds,
                EdgeSets = edgeSets,
                Samples = sample
            });
        }
        else if ((type & 8) != 0) // Spinner
        {
            double endTime = parts.Length > 5 ? ParseDouble(parts[5], time) : time;
            var sample = parts.Length > 6 ? ParseHitSample(parts[6]) : new HitSampleInfo();
            map.HitObjects.Add(new Spinner
            {
                X = 256,
                Y = 192,
                Time = time,
                SpinnerEndTime = Math.Max(time, endTime),
                HitSound = hitSound,
                NewCombo = newCombo,
                ComboOffset = comboOffset,
                Samples = sample
            });
        }
    }

    private static HitSampleInfo ParseHitSample(string field)
    {
        if (string.IsNullOrWhiteSpace(field)) return new HitSampleInfo();
        var parts = field.Split(':');
        return new HitSampleInfo
        {
            NormalSet = parts.Length > 0 ? (SampleSet)ParseInt(parts[0]) : SampleSet.Auto,
            AdditionSet = parts.Length > 1 ? (SampleSet)ParseInt(parts[1]) : SampleSet.Auto,
            CustomIndex = parts.Length > 2 ? ParseInt(parts[2]) : 0,
            Volume = parts.Length > 3 ? ParseInt(parts[3]) : 0,
            Filename = parts.Length > 4 ? parts[4].Trim() : string.Empty
        };
    }

    private static List<string> SplitCsvRespectingQuotes(string line)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;
        foreach (char c in line)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
                sb.Append(c);
            }
            else if (c == ',' && !inQuotes)
            {
                result.Add(sb.ToString());
                sb.Clear();
            }
            else
            {
                sb.Append(c);
            }
        }
        result.Add(sb.ToString());
        return result;
    }

    private static SampleSet ParseSampleSet(string v) => v.Trim().ToLowerInvariant() switch
    {
        "normal" => SampleSet.Normal,
        "soft" => SampleSet.Soft,
        "drum" => SampleSet.Drum,
        _ => SampleSet.Auto
    };

    private static int ParseInt(string s, int def = 0) =>
        int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : def;

    private static float ParseFloat(string s, float def = 0f) =>
        float.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : def;

    private static double ParseDouble(string s, double def = 0.0) =>
        double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : def;
}
