using System.Globalization;
using System.Numerics;
using System.Text;
using OsuRender.App.Ui;
using OsuRender.Core.Audio;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Difficulty;
using OsuRender.Core.Simulation;
using OsuRender.Core.Skinning;
using Xunit;

namespace OsuRender.Tests;

public class Stage3AuthenticityTests
{
    [Fact]
    public void SkinLoader_ParsesColorsSection_NumericCombos_BoolTrue_AndPreservesNameSlashes()
    {
        string skinDir = Path.Combine(Path.GetTempPath(), $"osurender_skin_{Guid.NewGuid():N}");
        Directory.CreateDirectory(skinDir);
        try
        {
            File.WriteAllText(Path.Combine(skinDir, "skin.ini"), """
                [General]
                Name: My // Cool Skin
                Author: https://example.com
                CursorCentre: true
                CursorTrailRotate: 1
                LayeredHitSounds: false

                [Colors]
                Combo3: 0, 0, 255
                Combo1: 255, 0, 0
                Combo2: 0, 255, 0
                """, Encoding.UTF8);

            var data = SkinLoader.LoadSkin(skinDir);
            Assert.Equal("My // Cool Skin", data.Config.Name);
            Assert.Equal("https://example.com", data.Config.Author);
            Assert.True(data.Config.CursorCentre);
            Assert.True(data.Config.CursorTrailRotate);
            Assert.False(data.Config.LayeredHitSounds);

            Assert.Equal(3, data.Config.ComboColours.Count);
            Assert.Equal(new RgbColor(255, 0, 0), data.Config.ComboColours[0]);
            Assert.Equal(new RgbColor(0, 255, 0), data.Config.ComboColours[1]);
            Assert.Equal(new RgbColor(0, 0, 255), data.Config.ComboColours[2]);

            // Procedural fallback should use "sliderb" and allow custom ComboPrefix fallback
            Assert.True(data.Textures.ContainsKey("sliderb"));
        }
        finally
        {
            if (Directory.Exists(skinDir)) Directory.Delete(skinDir, recursive: true);
        }
    }

    [Fact]
    public void ProceduralSkin_GeneratesIndependentComboPrefixDigits_AndArrow()
    {
        var skin = new SkinData();
        skin.Config.ScorePrefix = "score";
        skin.Config.ComboPrefix = "combo";
        skin.Textures["score-0"] = new[] { new SkinImage(16, 16, new byte[16 * 16 * 4], false) };

        ProceduralSkin.PopulateMissingDefaults(skin);

        Assert.True(skin.Textures.ContainsKey("combo-0"));
        Assert.True(skin.Textures.ContainsKey("combo-x"));
        Assert.True(skin.Textures.ContainsKey("sliderb"));
        Assert.True(skin.Textures.ContainsKey("reversearrow"));
    }

    [Fact]
    public void L10n_LabelDate_UsesColonEvenUnderRussianCulture()
    {
        var prev = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("ru-RU");
            string text = L10n.LabelDate(new DateTime(2026, 12, 12, 11, 45, 0));
            Assert.Contains("11:45", text);
        }
        finally
        {
            CultureInfo.CurrentCulture = prev;
        }
    }

    [Fact]
    public void AudioMixer_MixesSliderSlideLoop_SpinnerLoop_Bonus_AndCubicResampledWav()
    {
        string skinDir = Path.Combine(Path.GetTempPath(), $"osurender_hs_skin_{Guid.NewGuid():N}");
        Directory.CreateDirectory(skinDir);
        try
        {
            // Write a 22050 Hz 16-bit mono WAV sine wave for normal-sliderslide and normal-spinnerspin
            WriteSineWav22k(Path.Combine(skinDir, "normal-sliderslide.wav"), 440f, 0.25);
            WriteSineWav22k(Path.Combine(skinDir, "normal-spinnerspin.wav"), 330f, 0.25);

            var map = BeatmapParser.ParseString("""
                osu file format v14

                [General]
                AudioFilename: missing.mp3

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
                100,192,1000,2,0,L|260:192,1,140
                256,192,2500,12,0,3500,0:0:0:0:
                """);

            var slider = (Slider)map.HitObjects[0];
            var spinner = (Spinner)map.HitObjects[1];
            var sim = new SimulationResult();
            sim.SliderTrackingWindows[slider] = new List<(double, double)> { (1000.0, 1500.0) };
            sim.SpinnerStates[spinner] = new List<(double, double, double)>
            {
                (2500.0, 0.0, 1.0),
                (3000.0, 12.0, 1.0),
                (3500.0, 26.0, 1.0)
            };
            sim.Events.Add(new JudgementEvent(3400.0, spinner, HitResult.SpinnerBonus, JudgementKind.SpinnerBonus, new Vector2(256, 192)));

            var mixed = AudioMixer.Mix(map, sim, Mods.None, 600.0, skinDir, 0f, 0.8f, false);

            // Check that audio energy exists during slider tracking [1000..1500] and spinner [2500..3500]
            int sliderSampleIdx = (int)((1250.0 - mixed.StartBeatmapMs) / 1000.0 * MixedAudio.SampleRate) * 2;
            int spinnerSampleIdx = (int)((3100.0 - mixed.StartBeatmapMs) / 1000.0 * MixedAudio.SampleRate) * 2;

            double sliderPeak = PeakAround(mixed.Samples, sliderSampleIdx, 2000);
            double spinnerPeak = PeakAround(mixed.Samples, spinnerSampleIdx, 2000);
            Assert.True(sliderPeak > 0.01, $"Expected sliderslide audio during slider, peak={sliderPeak}");
            Assert.True(spinnerPeak > 0.01, $"Expected spinnerspin audio during spinner, peak={spinnerPeak}");
        }
        finally
        {
            if (Directory.Exists(skinDir)) Directory.Delete(skinDir, recursive: true);
        }
    }

    [Fact]
    public void OsuDifficultyCalculator_ComputeStrainGraph_ReturnsNormalizedBuckets()
    {
        var sb = new StringBuilder();
        sb.AppendLine("osu file format v14\n[Difficulty]\nHPDrainRate:5\nCircleSize:4\nOverallDifficulty:8\nApproachRate:9\nSliderMultiplier:1.4\n[TimingPoints]\n0,300,4,1,0,100,1,0\n[HitObjects]");
        for (int i = 0; i < 30; i++)
            sb.AppendLine($"{100 + (i % 5) * 80},{120 + (i % 3) * 80},{1000 + i * 150},1,0,0:0:0:0:");

        var map = BeatmapParser.ParseString(sb.ToString());
        DifficultyMods.PrepareBeatmapForMods(map, Mods.None);
        var graph = OsuDifficultyCalculator.ComputeStrainGraph(map, Mods.None, buckets: 40);

        Assert.Equal(40, graph.Length);
        Assert.All(graph, v => Assert.InRange(v, 0f, 1.0001f));
        Assert.Contains(graph, v => v > 0.99f);
    }

    private static double PeakAround(float[] samples, int centerIdx, int radiusSamples)
    {
        double peak = 0;
        int start = Math.Max(0, centerIdx - radiusSamples);
        int end = Math.Min(samples.Length - 1, centerIdx + radiusSamples);
        for (int i = start; i <= end; i++)
            peak = Math.Max(peak, Math.Abs(samples[i]));
        return peak;
    }

    private static void WriteSineWav22k(string path, float freqHz, double durationSec)
    {
        const int sr = 22050;
        int n = (int)(sr * durationSec);
        int dataBytes = n * 2;
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs, Encoding.ASCII);
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataBytes);
        bw.Write(Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);
        bw.Write((short)1);
        bw.Write((short)1);
        bw.Write(sr);
        bw.Write(sr * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataBytes);
        for (int i = 0; i < n; i++)
        {
            short val = (short)(MathF.Sin(2f * MathF.PI * freqHz * (i / (float)sr)) * 16000f);
            bw.Write(val);
        }
    }
}
