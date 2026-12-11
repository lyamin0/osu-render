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
        byte[] bytes = File.ReadAllBytes(oszPath);
        string hash = Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();
        string destDir = Path.Combine(extractRoot, hash);
        if (!Directory.Exists(destDir) || Directory.GetFiles(destDir, "*.osu").Length == 0)
        {
            Directory.CreateDirectory(destDir);
            ZipFile.ExtractToDirectory(oszPath, destDir, overwriteFiles: true);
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

    public static Beatmap ParseString(string content)
    {
        var map = new Beatmap();
        string section = string.Empty;
        bool hasApproachRate = false;

        using var reader = new StringReader(content);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) != null)
        {
            string line = rawLine.Trim();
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
                    ParseColourLine(line, map);
                    break;

                case "HitObjects":
                    ParseHitObjectLine(line, map);
                    break;
            }
        }

        if (!hasApproachRate)
            map.ApproachRate = map.OverallDifficulty;

        if (map.ComboColours.Count == 0)
            map.ComboColours.AddRange(DefaultComboColours);

        PostProcess(map);
        return map;
    }

    private static void PostProcess(Beatmap map)
    {
        map.TimingPoints.Sort((a, b) =>
        {
            int cmp = a.Time.CompareTo(b.Time);
            if (cmp != 0) return cmp;
            // Uninherited (red) lines come before inherited (green) lines at the same timestamp
            return b.Uninherited.CompareTo(a.Uninherited);
        });

        map.HitObjects.Sort((a, b) => a.Time.CompareTo(b.Time));

        TimingPoint? currentUninherited = map.TimingPoints.FirstOrDefault(tp => tp.Uninherited);
        TimingPoint? currentAny = map.TimingPoints.FirstOrDefault();
        int tpIndex = 0;

        int comboNum = 1;
        int colourIndex = 0;
        bool firstObject = true;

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

            if (firstObject || obj.NewCombo || obj is Spinner)
            {
                if (!firstObject && obj is not Spinner)
                {
                    colourIndex = (colourIndex + 1 + obj.ComboOffset) % map.ComboColours.Count;
                }
                else if (firstObject)
                {
                    colourIndex = obj.ComboOffset % map.ComboColours.Count;
                }
                comboNum = 1;
                firstObject = false;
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
        double beatLength = uninherited?.BeatLength ?? 500.0;
        double sv = active?.SliderVelocity ?? 1.0;
        double scoringDistance = 100.0 * map.SliderMultiplier * sv;
        double velocity = scoringDistance / beatLength; // osu!pixels per ms

        slider.Path.Calculate(slider.CurveType, slider.ControlPoints, slider.PixelLength);
        double spanDuration = velocity > 1e-6 ? slider.PixelLength / velocity : 0.0;
        slider.SpanDuration = spanDuration;

        // Compute ticks (matching osu!stable / lazer rules)
        slider.Ticks.Clear();
        double tickRate = map.SliderTickRate > 0 ? map.SliderTickRate : 1.0;
        double tickIntervalMs = beatLength / tickRate;
        if (tickIntervalMs <= 1.0 || spanDuration <= 0) return;

        // osu!stable places ticks every (beatLength / tickRate) ms, stopping at least 10 ms before span end
        const double minDistanceFromEndMs = 10.0;

        for (int span = 0; span < slider.Repeats; span++)
        {
            double spanStartTime = slider.Time + span * spanDuration;
            bool reversed = (span & 1) == 1;

            // Collect tick offsets within this span
            var spanOffsets = new List<double>();
            for (double t = tickIntervalMs; t < spanDuration - minDistanceFromEndMs; t += tickIntervalMs)
                spanOffsets.Add(t);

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

        if ((parts[0] == "0" && parts[1] == "0") ||
            parts[0].Equals("Background", StringComparison.OrdinalIgnoreCase))
        {
            string filename = parts[2].Trim().Trim('"');
            if (!string.IsNullOrEmpty(filename) && string.IsNullOrEmpty(map.BackgroundFilename))
                map.BackgroundFilename = filename;
        }
        else if (parts[0] == "2" || parts[0].Equals("Break", StringComparison.OrdinalIgnoreCase))
        {
            double start = ParseDouble(parts[1]);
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

    private static void ParseColourLine(string line, Beatmap map)
    {
        int idx = line.IndexOf(':');
        if (idx <= 0) return;
        string key = line[..idx].Trim();
        if (!key.StartsWith("Combo", StringComparison.OrdinalIgnoreCase)) return;
        var rgb = line[(idx + 1)..].Trim().Split(',');
        if (rgb.Length < 3) return;
        byte r = (byte)Math.Clamp(ParseInt(rgb[0]), 0, 255);
        byte g = (byte)Math.Clamp(ParseInt(rgb[1]), 0, 255);
        byte b = (byte)Math.Clamp(ParseInt(rgb[2]), 0, 255);
        map.ComboColours.Add(new RgbColor(r, g, b));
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
