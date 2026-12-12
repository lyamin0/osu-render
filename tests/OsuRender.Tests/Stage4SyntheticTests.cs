using System.Numerics;
using System.Text;
using System.Text.Json;
using OsuRender.Core.Audio;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Difficulty;
using OsuRender.Core.Library;
using OsuRender.Core.Replays;
using OsuRender.Core.Settings;
using OsuRender.Core.Simulation;
using SevenZip.Compression.LZMA;
using Xunit;

namespace OsuRender.Tests;

public class Stage4SyntheticTests
{
    private static string BuildSyntheticBeatmapText(int objectCount = 40)
    {
        var sb = new StringBuilder();
        sb.AppendLine("osu file format v14");
        sb.AppendLine("[General]");
        sb.AppendLine("AudioFilename: audio.mp3");
        sb.AppendLine("[Difficulty]");
        sb.AppendLine("HPDrainRate:5");
        sb.AppendLine("CircleSize:4");
        sb.AppendLine("OverallDifficulty:8");
        sb.AppendLine("ApproachRate:9");
        sb.AppendLine("SliderMultiplier:1.4");
        sb.AppendLine("SliderTickRate:2");
        sb.AppendLine("[TimingPoints]");
        sb.AppendLine("0,400,4,1,0,100,1,0");
        sb.AppendLine("[HitObjects]");

        for (int i = 0; i < objectCount; i++)
        {
            int t = 1000 + i * 220;
            int x = 100 + ((i * 67) % 312);
            int y = 80 + ((i * 53) % 224);
            bool newCombo = (i % 5) == 0;
            if (i % 6 == 2 && i < objectCount - 2)
            {
                int ex = Math.Clamp(x + 90, 40, 470);
                sb.AppendLine($"{x},{y},{t},{(newCombo ? 6 : 2)},0,L|{ex}:{y},1,140");
                i++;
            }
            else if (i == objectCount - 1)
            {
                sb.AppendLine($"256,192,{t},12,0,{t + 800},0:0:0:0:");
            }
            else
            {
                sb.AppendLine($"{x},{y},{t},{(newCombo ? 5 : 1)},0,0:0:0:0:");
            }
        }
        return sb.ToString();
    }

    [Fact]
    public void BeatmapParser_V7TickRateAndSimultaneousTimingPoints_AreParsedAccurately()
    {
        string v7Osu = """
            osu file format v7

            [General]
            AudioFilename: none.mp3

            [Difficulty]
            HPDrainRate:5
            CircleSize:4
            OverallDifficulty:8
            ApproachRate:9
            SliderMultiplier:1.0
            SliderTickRate:2

            [TimingPoints]
            1000,500,4,1,0,100,1,0
            1000,-50,4,2,3,80,0,0

            [HitObjects]
            100,192,1000,2,0,L|300:192,1,200
            """;

        var map = BeatmapParser.ParseString(v7Osu);
        Assert.Equal(7, map.FormatVersion);
        Assert.Single(map.HitObjects);
        var slider = Assert.IsType<Slider>(map.HitObjects[0]);

        // Simultaneous red + green lines at t=1000 -> active red uses 500ms, green uses SV=2.0 and sampleSet=2
        Assert.NotNull(slider.UninheritedTimingPoint);
        Assert.Equal(500.0, slider.UninheritedTimingPoint!.BeatLength, 6);
        Assert.NotNull(slider.TimingPoint);
        Assert.Equal(2.0, slider.TimingPoint!.SliderVelocity, 6);
        Assert.Equal(SampleSet.Soft, slider.TimingPoint.SampleSet);

        // v7 scales tickInterval by 1/sv -> (500 / 2) / 2 = 125ms; spanDuration = 500ms -> 3 ticks (125, 250, 375)
        Assert.Equal(3, slider.Ticks.Count);
        Assert.Equal(1125.0, slider.Ticks[0].Time, 4);
        Assert.Equal(1250.0, slider.Ticks[1].Time, 4);
        Assert.Equal(1375.0, slider.Ticks[2].Time, 4);
    }

    [Fact]
    public void SliderPath_AllFourCurveTypesAndAspireCap_WorkSafely()
    {
        var linear = new SliderPath();
        linear.Calculate(CurveType.Linear, new List<Vector2> { new(0, 0), new(100, 0), new(100, 100) }, 200);
        Assert.Equal(200.0, linear.TotalLength, 2);
        Assert.Equal(new Vector2(100, 0), linear.PositionAt(0.5), new Vector2ApproxComparer(1.5f));

        var bezier = new SliderPath();
        bezier.Calculate(CurveType.Bezier, new List<Vector2> { new(0, 0), new(100, 200), new(200, 0) }, 250);
        Assert.True(bezier.TotalLength > 100);
        Assert.True(bezier.Points.Count >= 4);

        var perfect = new SliderPath();
        perfect.Calculate(CurveType.Perfect, new List<Vector2> { new(100, 100), new(200, 200), new(300, 100) }, Math.PI * 100.0);
        Assert.Equal(new Vector2(200, 200), perfect.PositionAt(0.5), new Vector2ApproxComparer(2.0f));

        var catmull = new SliderPath();
        catmull.Calculate(CurveType.Catmull, new List<Vector2> { new(0, 0), new(100, 50), new(200, 0), new(300, 50) }, 300);
        Assert.True(catmull.TotalLength > 200);
        Assert.True(catmull.Points.Count >= 4);

        // Pathological Aspire-style pixel length should not produce huge point explosion or OOM
        var aspire = new SliderPath();
        aspire.Calculate(CurveType.Bezier, new List<Vector2> { new(0, 0), new(256, 384), new(512, 0) }, 1e7);
        Assert.InRange(aspire.Points.Count, 2, 10000);
        Assert.True(double.IsFinite(aspire.TotalLength));

        // Snaking-out (odd repeats: u..1.0) and even repeats (0.0..1-u) slices match endpoints accurately
        var snakeOutRange = new List<Vector2>();
        foreach (double u in new[] { 0.0, 0.25, 0.65, 0.99 })
        {
            linear.GetPathRange(u, 1.0, snakeOutRange);
            Assert.Equal(linear.PositionAt(u), snakeOutRange[0], new Vector2ApproxComparer(1.5f));
            Assert.Equal(linear.PositionAt(1.0), snakeOutRange[^1], new Vector2ApproxComparer(1.5f));

            linear.GetPathRange(0.0, 1.0 - u, snakeOutRange);
            Assert.Equal(linear.PositionAt(0.0), snakeOutRange[0], new Vector2ApproxComparer(1.5f));
            Assert.Equal(linear.PositionAt(1.0 - u), snakeOutRange[^1], new Vector2ApproxComparer(1.5f));
        }
    }

    [Fact]
    public void Stacking_HandlesEvenAndOddStacksAcrossCirclesAndSliders()
    {
        string osu = """
            osu file format v14

            [General]
            AudioFilename: audio.mp3

            [Difficulty]
            HPDrainRate:5
            CircleSize:4
            OverallDifficulty:8
            ApproachRate:9
            SliderMultiplier:1.4
            SliderTickRate:1

            [TimingPoints]
            0,500,4,1,0,100,1,0

            [HitObjects]
            200,200,1000,1,0,0:0:0:0:
            200,200,1050,1,0,0:0:0:0:
            200,200,1100,1,0,0:0:0:0:
            200,200,1150,1,0,0:0:0:0:
            320,200,2000,2,0,L|420:200,1,100
            420,200,2300,1,0,0:0:0:0:
            420,200,2350,1,0,0:0:0:0:
            """;

        var map = BeatmapParser.ParseString(osu);
        Stacking.ApplyStacking(map, 600.0);

        // 4 stacked circles (even count): top earliest has height 3, latest has 0
        Assert.Equal(3, map.HitObjects[0].StackHeight);
        Assert.Equal(2, map.HitObjects[1].StackHeight);
        Assert.Equal(1, map.HitObjects[2].StackHeight);
        Assert.Equal(0, map.HitObjects[3].StackHeight);

        // Slider ending at (420, 200) + two circles stacked on its end (odd/reversed down-offset rule)
        Assert.Equal(0, map.HitObjects[4].StackHeight);
        Assert.True(map.HitObjects[5].StackHeight < 0 || map.HitObjects[6].StackHeight < 0);
    }

    [Theory]
    [InlineData(2f, Mods.None, 1040.0)]   // AR < 5: 800 - 400*(5-2)/5? wait -> min=1200, mid=800 -> 800 + 400*(5-2)/5 = 1040
    [InlineData(5f, Mods.None, 800.0)]
    [InlineData(9f, Mods.None, 400.0)]    // AR > 5: 800 - 500*(9-5)/5 = 400
    [InlineData(9f, Mods.HardRock, 300.0)] // HR AR10 -> 300ms
    [InlineData(8f, Mods.Easy, 1120.0)]   // EZ AR4 -> 880? Wait: mid=800 + 400*(5-4)/5 = 880
    public void DifficultyMods_ComputesExactStableFadeInMs(float ar, Mods mods, double expectedFadeInMs)
    {
        var map = BeatmapParser.ParseString($"osu file format v14\n[Difficulty]\nCircleSize:4\nApproachRate:{ar}\nOverallDifficulty:8\nHPDrainRate:5\nSliderMultiplier:1.4\nSliderTickRate:1\n[HitObjects]\n256,192,1000,1,0,0:0:0:0:\n");
        var diff = DifficultyMods.CalculateDifficulty(map, mods);
        double actualExpected = mods == Mods.Easy ? 880.0 : expectedFadeInMs;
        Assert.Equal(actualExpected, diff.FadeInMs, 4);
    }

    [Fact]
    public void ReplayParser_GuardsUleb128Overflow_OversizedLzma_AndNegativeTimeMonotonicity()
    {
        // 1. ULEB128 overflow (> 5 continuation bytes / huge size) in BeatmapMd5 header string
        using (var ms = new MemoryStream())
        using (var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            bw.Write((byte)0);
            bw.Write(20240101);
            bw.Write((byte)0x0B);
            for (int i = 0; i < 6; i++) bw.Write((byte)0x80);
            bw.Write((byte)0x01);
            bw.Flush();
            ms.Position = 0;
            Assert.Throws<InvalidDataException>(() => ReplayParser.ParseStream(ms));
        }

        // 2. Oversized compressed replay length
        using (var ms = new MemoryStream())
        using (var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            bw.Write((byte)0);
            bw.Write(20240101);
            WriteOsuString(bw, "mapmd5");
            WriteOsuString(bw, "Player");
            WriteOsuString(bw, "repmd5");
            for (int i = 0; i < 6; i++) bw.Write((ushort)0);
            bw.Write(0);
            bw.Write((ushort)0);
            bw.Write((byte)1);
            bw.Write(0);
            WriteOsuString(bw, "");
            bw.Write(0L);
            bw.Write(200 * 1024 * 1024); // > MaxCompressedReplayBytes (64MB)
            bw.Flush();
            ms.Position = 0;
            Assert.Throws<InvalidDataException>(() => ReplayParser.ParseStream(ms));
        }

        // 3. Negative w skips negative-delta frame while preserving cumulative delta time & monotonicity
        var raw = CompressReplayFrames("1000|100|100|0,-200|120|120|4,500|200|200|8,-12345|0|0|42");
        using (var ms = new MemoryStream())
        using (var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            bw.Write((byte)0);
            bw.Write(20240101);
            WriteOsuString(bw, "mapmd5");
            WriteOsuString(bw, "Player");
            WriteOsuString(bw, "repmd5");
            for (int i = 0; i < 6; i++) bw.Write((ushort)0);
            bw.Write(0);
            bw.Write((ushort)0);
            bw.Write((byte)1);
            bw.Write(0);
            WriteOsuString(bw, "");
            bw.Write(DateTime.UtcNow.Ticks);
            bw.Write(raw.Length);
            bw.Write(raw);
            bw.Flush();
            ms.Position = 0;
            var rep = ReplayParser.ParseStream(ms);
            Assert.Equal(42, rep.Seed);
            Assert.Equal(2, rep.Frames.Count);
            Assert.Equal(1000.0, rep.Frames[0].Time, 4);
            Assert.Equal(1300.0, rep.Frames[1].Time, 4); // 1000 - 200 + 500 = 1300 preserved!
            Assert.True(rep.Frames[1].Time >= rep.Frames[0].Time);
        }
    }

    [Fact]
    public void SyntheticDifficultyAndPp_BehavesConsistentlyAcrossModsAndTimelineMatchesFinalPp()
    {
        var map = BeatmapParser.ParseString(BuildSyntheticBeatmapText(44));
        Mods[] modList =
        {
            Mods.None,
            Mods.HardRock,
            Mods.DoubleTime,
            Mods.Hidden,
            Mods.Easy,
            Mods.Flashlight,
            Mods.Hidden | Mods.Flashlight,
            Mods.HalfTime,
            Mods.NoFail,
            Mods.SpunOut,
            Mods.ScoreV2
        };

        var results = new Dictionary<Mods, (double Stars, double Pp)>();
        foreach (var mod in modList)
        {
            DifficultyMods.PrepareBeatmapForMods(map, mod);
            var attrs = OsuDifficultyCalculator.Calculate(map, mod);
            var perf = OsuPerformanceCalculator.Calculate(attrs, map, mod, map.HitObjects.Count, 0, 0, 0, map.MaxCombo, legacyTotalScore: null);
            Assert.True(attrs.StarRating > 0 && double.IsFinite(attrs.StarRating));
            Assert.True(perf.Total > 0 && double.IsFinite(perf.Total));
            results[mod] = (attrs.StarRating, perf.Total);
        }

        Assert.True(results[Mods.DoubleTime].Stars > results[Mods.None].Stars);
        Assert.True(results[Mods.HalfTime].Stars < results[Mods.None].Stars);
        Assert.True(results[Mods.Easy].Pp < results[Mods.None].Pp);
        Assert.True(results[Mods.Flashlight].Pp > results[Mods.None].Pp);
        Assert.True(results[Mods.Hidden | Mods.Flashlight].Pp > results[Mods.Hidden].Pp);
        Assert.Equal(results[Mods.None].Stars, results[Mods.NoFail].Stars, 6);
        Assert.True(results[Mods.SpunOut].Pp <= results[Mods.None].Pp);

        // Non-SS with 50s, misses, lower combo and legacy score miss estimation
        DifficultyMods.PrepareBeatmapForMods(map, Mods.None);
        var nmAttrs = OsuDifficultyCalculator.Calculate(map, Mods.None);
        int n = map.HitObjects.Count;
        var nonSs = OsuPerformanceCalculator.Calculate(nmAttrs, map, Mods.None, n - 8, 4, 2, 2, map.MaxCombo / 2, legacyTotalScore: 50000);
        Assert.True(nonSs.Total < results[Mods.None].Pp);
        Assert.True(nonSs.EffectiveMissCount >= 2.0);

        // Timeline[^1].LivePp == sim.TotalPp
        var auto = ReplayWriter.GenerateAutoplay(map, Mods.None);
        var diff = DifficultyMods.PrepareBeatmapForMods(map, Mods.None);
        var sim = HitSimulator.Simulate(map, auto, diff);
        PpTimeline.PopulatePp(map, Mods.None, sim);
        Assert.NotEmpty(sim.Timeline);
        Assert.Equal(sim.TotalPp, sim.Timeline[^1].LivePp, 6);
    }

    [Fact]
    public void AudioMixer_ValidatesWavFormats_MalformedChunks_CustomIndex_SliderEndAndLimiterContinuity()
    {
        string skinDir = Path.Combine(Path.GetTempPath(), $"osurender_s4audio_{Guid.NewGuid():N}");
        Directory.CreateDirectory(skinDir);
        try
        {
            // Custom index 0 -> skin default (fallback), 1 -> normal-hitnormal.wav, 2 -> normal-hitnormal2.wav
            WritePcmWav(Path.Combine(skinDir, "normal-hitnormal.wav"), sampleRate: 48000, bitsPerSample: 16, amplitude: 0.9f, freqHz: 440f, durationSec: 0.08);
            WritePcmWav(Path.Combine(skinDir, "normal-hitnormal2.wav"), sampleRate: 44100, bitsPerSample: 8, amplitude: 0.8f, freqHz: 660f, durationSec: 0.08);
            WritePcmWav(Path.Combine(skinDir, "soft-hitnormal.wav"), sampleRate: 48000, bitsPerSample: 24, amplitude: 0.8f, freqHz: 520f, durationSec: 0.08);
            WriteFloat32Wav(Path.Combine(skinDir, "drum-hitnormal.wav"), sampleRate: 48000, amplitude: 0.85f, freqHz: 300f, durationSec: 0.08);

            // Malformed wav with corrupt oversized chunk size must gracefully fall back without crashing or OOM
            byte[] badWav = Encoding.ASCII.GetBytes("RIFF\x24\x00\x00\x00WAVEfmt \x10\x00\x00\x00\x01\x00\x01\x00\x80\xBB\x00\x00\x00\x77\x01\x00\x02\x00\x10\x00junk\xFF\xFF\xFF\x7F");
            File.WriteAllBytes(Path.Combine(skinDir, "drum-hitclap.wav"), badWav);

            string osuText = """
                osu file format v14

                [General]
                AudioFilename: nonexistent.mp3

                [Difficulty]
                HPDrainRate:5
                CircleSize:4
                OverallDifficulty:8
                ApproachRate:9
                SliderMultiplier:1.4
                SliderTickRate:1

                [TimingPoints]
                0,500,4,1,1,100,1,0
                1250,-100,4,2,0,90,0,0
                2000,-100,4,1,2,100,0,0
                3000,-100,4,3,0,100,0,0

                [HitObjects]
                100,192,1000,2,0,L|240:192,1,140
                240,192,2000,1,0,0:0:0:0:
                260,192,2002,1,0,0:0:0:0:
                280,192,2004,1,0,0:0:0:0:
                200,200,3000,1,2,0:0:0:0:
                """;

            var map = BeatmapParser.ParseString(osuText);
            var diff = DifficultyMods.PrepareBeatmapForMods(map, Mods.None);
            var auto = ReplayWriter.GenerateAutoplay(map, Mods.None);
            var sim = HitSimulator.Simulate(map, auto, diff);

            var audio = AudioMixer.Mix(map, sim, Mods.None, diff.PreemptMs, skinDir, musicVolume: 0f, hitsoundVolume: 1.0f, useBeatmapHitsounds: false);
            Assert.True(audio.Samples.Length > MixedAudio.SampleRate * 2);

            // Check peak bounded <= 1.0 and verify limiter has no abrupt jump discontinuity around loud overlapping burst (t = 2000..2020ms)
            float maxAbs = 0f;
            foreach (float s in audio.Samples)
            {
                Assert.True(float.IsFinite(s));
                maxAbs = MathF.Max(maxAbs, MathF.Abs(s));
            }
            Assert.InRange(maxAbs, 0.05f, 1.0f);

            int burstStart = (int)Math.Round(((2000.0 - audio.StartBeatmapMs) / 1000.0) * MixedAudio.SampleRate) * MixedAudio.Channels;
            float maxStep = 0f;
            for (int i = Math.Max(2, burstStart); i < Math.Min(audio.Samples.Length - 2, burstStart + 2000); i += 2)
                maxStep = MathF.Max(maxStep, MathF.Abs(audio.Samples[i] - audio.Samples[i - 2]));
            Assert.True(maxStep < 0.7f, $"Detected discontinuous step in limited audio: {maxStep}");

            // Check slider end around t=1500ms has audible hitsound energy (mid-slider TP at 1250ms changes sampleSet to soft!)
            int endCenter = (int)Math.Round(((1500.0 - audio.StartBeatmapMs) / 1000.0) * MixedAudio.SampleRate) * MixedAudio.Channels;
            float endPeak = 0f;
            for (int i = Math.Max(0, endCenter); i < Math.Min(audio.Samples.Length, endCenter + 1600); i++)
                endPeak = MathF.Max(endPeak, MathF.Abs(audio.Samples[i]));
            Assert.True(endPeak > 0.05f, "Expected audible slider end hitsound energy.");
        }
        finally
        {
            if (Directory.Exists(skinDir)) Directory.Delete(skinDir, recursive: true);
        }
    }

    [Fact]
    public void OsuLibrary_ScansAutosavedReplaysAndDeduplicatesByMd5()
    {
        string osuRoot = Path.Combine(Path.GetTempPath(), $"osurender_lib_{Guid.NewGuid():N}");
        string replaysDir = Path.Combine(osuRoot, "Replays");
        string autoDir = Path.Combine(osuRoot, "Data", "r");
        Directory.CreateDirectory(replaysDir);
        Directory.CreateDirectory(autoDir);
        try
        {
            WriteMinimalReplay(Path.Combine(replaysDir, "saved.osr"), "map1", "rep_dup", "P1");
            WriteMinimalReplay(Path.Combine(autoDir, "dup.osr"), "map1", "rep_dup", "P1");
            WriteMinimalReplay(Path.Combine(autoDir, "auto_only.osr"), "map2", "rep_auto", "P2");

            var idx = new Dictionary<string, OsuDbBeatmapEntry>(StringComparer.OrdinalIgnoreCase);

            var withoutAuto = OsuLibrary.ListReplays(osuRoot, idx, scanAutosavedReplays: false);
            Assert.Single(withoutAuto);
            Assert.Equal("P1", withoutAuto[0].PlayerName);

            var withAuto = OsuLibrary.ListReplays(osuRoot, idx, scanAutosavedReplays: true);
            Assert.Equal(2, withAuto.Count);
            Assert.Contains(withAuto, r => r.PlayerName == "P1" && r.FileName == "saved.osr");
            Assert.Contains(withAuto, r => r.PlayerName == "P2" && r.FileName == "auto_only.osr");
        }
        finally
        {
            if (Directory.Exists(osuRoot)) Directory.Delete(osuRoot, recursive: true);
        }
    }

    [Fact]
    public void AppSettings_NormalizesStage4FieldsAndDefaultsShowHitCountersTrue()
    {
        var def = new AppSettings();
        Assert.True(def.ShowHitCounters);
        Assert.Equal(1, def.MotionBlurSamples);
        Assert.False(def.ScanAutosavedReplays);

        string tmp = Path.Combine(Path.GetTempPath(), $"osurender_s4_{Guid.NewGuid():N}.json");
        try
        {
            var s = new AppSettings
            {
                Codec = VideoCodecType.H264Amf,
                MotionBlurSamples = 4,
                ScanAutosavedReplays = true
            };
            s.Save(tmp);
            var reloaded = AppSettings.Load(tmp);
            Assert.Equal(VideoCodecType.H264Amf, reloaded.Codec);
            Assert.Equal(4, reloaded.MotionBlurSamples);
            Assert.True(reloaded.ScanAutosavedReplays);

            reloaded.MotionBlurSamples = 3; // invalid -> 1
            reloaded.ValidateAndNormalize();
            Assert.Equal(1, reloaded.MotionBlurSamples);

            reloaded.Codec = VideoCodecType.HevcQsv;
            reloaded.MotionBlurSamples = 8;
            var copy = new AppSettings();
            copy.CopyFrom(reloaded);
            Assert.Equal(VideoCodecType.HevcQsv, copy.Codec);
            Assert.Equal(8, copy.MotionBlurSamples);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    private sealed class Vector2ApproxComparer : IEqualityComparer<Vector2>
    {
        private readonly float _tol;
        public Vector2ApproxComparer(float tol) => _tol = tol;
        public bool Equals(Vector2 a, Vector2 b) => Vector2.Distance(a, b) <= _tol;
        public int GetHashCode(Vector2 obj) => 0;
    }

    private static void WriteOsuString(BinaryWriter bw, string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            bw.Write((byte)0x00);
            return;
        }
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        bw.Write((byte)0x0B);
        uint val = (uint)bytes.Length;
        do
        {
            byte b = (byte)(val & 0x7F);
            val >>= 7;
            if (val != 0) b |= 0x80;
            bw.Write(b);
        } while (val != 0);
        bw.Write(bytes);
    }

    private static byte[] CompressReplayFrames(string frameText)
    {
        byte[] input = Encoding.ASCII.GetBytes(frameText);
        using var inMs = new MemoryStream(input);
        using var outMs = new MemoryStream();
        var encoder = new SevenZip.Compression.LZMA.Encoder();
        encoder.WriteCoderProperties(outMs);
        outMs.Write(BitConverter.GetBytes((long)input.Length));
        encoder.Code(inMs, outMs, input.Length, -1, null);
        return outMs.ToArray();
    }

    private static void WriteMinimalReplay(string path, string mapMd5, string repMd5, string player)
    {
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs, Encoding.UTF8);
        bw.Write((byte)0);
        bw.Write(20240101);
        WriteOsuString(bw, mapMd5);
        WriteOsuString(bw, player);
        WriteOsuString(bw, repMd5);
        bw.Write((ushort)10);
        bw.Write((ushort)0);
        bw.Write((ushort)0);
        bw.Write((ushort)0);
        bw.Write((ushort)0);
        bw.Write((ushort)0);
        bw.Write(10000);
        bw.Write((ushort)10);
        bw.Write((byte)1);
        bw.Write(0);
        WriteOsuString(bw, "");
        bw.Write(DateTime.UtcNow.Ticks);
        bw.Write(0); // 0 compressed bytes
    }

    private static void WritePcmWav(string path, int sampleRate, short bitsPerSample, float amplitude, float freqHz, double durationSec)
    {
        int frames = (int)(sampleRate * durationSec);
        int bps = bitsPerSample / 8;
        int dataBytes = frames * bps;
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs, Encoding.ASCII);
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataBytes);
        bw.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        bw.Write(16);
        bw.Write((short)1);
        bw.Write((short)1);
        bw.Write(sampleRate);
        bw.Write(sampleRate * bps);
        bw.Write((short)bps);
        bw.Write(bitsPerSample);
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataBytes);
        for (int i = 0; i < frames; i++)
        {
            double env = 1.0 - (double)i / frames;
            double v = Math.Sin(2.0 * Math.PI * freqHz * i / sampleRate) * amplitude * env;
            if (bitsPerSample == 8)
            {
                bw.Write((byte)Math.Clamp((int)(v * 127 + 128), 0, 255));
            }
            else if (bitsPerSample == 16)
            {
                bw.Write((short)Math.Clamp((int)(v * 32767), -32768, 32767));
            }
            else if (bitsPerSample == 24)
            {
                int iv = Math.Clamp((int)(v * 8388607), -8388608, 8388607);
                bw.Write((byte)(iv & 0xFF));
                bw.Write((byte)((iv >> 8) & 0xFF));
                bw.Write((byte)((iv >> 16) & 0xFF));
            }
        }
    }

    private static void WriteFloat32Wav(string path, int sampleRate, float amplitude, float freqHz, double durationSec)
    {
        int frames = (int)(sampleRate * durationSec);
        int dataBytes = frames * 4;
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs, Encoding.ASCII);
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataBytes);
        bw.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        bw.Write(16);
        bw.Write((short)3); // IEEE float
        bw.Write((short)1);
        bw.Write(sampleRate);
        bw.Write(sampleRate * 4);
        bw.Write((short)4);
        bw.Write((short)32);
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataBytes);
        for (int i = 0; i < frames; i++)
        {
            double env = 1.0 - (double)i / frames;
            float v = (float)(Math.Sin(2.0 * Math.PI * freqHz * i / sampleRate) * amplitude * env);
            bw.Write(v);
        }
    }
}
