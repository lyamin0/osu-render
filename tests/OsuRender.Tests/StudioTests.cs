using OsuRender.App.Preview;
using OsuRender.App.Ui;
using OsuRender.Core.Audio;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Replays;
using OsuRender.Core.Settings;
using OsuRender.Core.Simulation;
using Xunit;

namespace OsuRender.Tests;

public class StudioTests
{
    [Fact]
    public void PreviewWritesStereoPcmAtByteOffsetWithoutChangingExportMix()
    {
        float[] input = [.5f, -.5f, .25f, -.25f];
        var provider = new PreviewPlayer.MixedSampleProvider(new MixedAudio(input, 0, 1)) { Volume = .5f };
        var output = new PreviewPlayer.FloatOutput(provider);
        byte[] bytes = Enumerable.Repeat((byte)255, 32).ToArray();
        Assert.Equal(24, output.Read(bytes, 4, 24));
        Assert.Equal(.25f, BitConverter.ToSingle(bytes, 4));
        Assert.Equal(-.25f, BitConverter.ToSingle(bytes, 8));
        Assert.Equal(0f, BitConverter.ToSingle(bytes, 20));
        Assert.Equal(255, bytes[28]);
        Assert.Equal(.5f, input[0]);
    }

    [Fact]
    public void FadesUseOutputClockAndDipOnlyAtInternalCuts()
    {
        var edit = new EditTimeline(40, [new(20, 6), new(1, 7)], true);
        Assert.Equal(13, edit.Duration);
        Assert.Equal((1d, 0f), edit.At(0, .01));
        Assert.Equal(.5f, edit.At(1.5, .01).Gain, 5);
        Assert.Equal(1, edit.At(3, .01).Gain);
        Assert.Equal((20d, 0f), edit.At(7, .01));
        Assert.Equal(1, edit.At(7.25, .01).Gain);
        Assert.Equal(.5f, edit.At(11.49, .01).Gain, 5);
        Assert.Equal(0, edit.At(12.99, .01).Gain, 5);
        var shortEdit = new EditTimeline(10, [new(5, 2)], true);
        Assert.Equal(1, shortEdit.At(1, 1d / 60).Gain, 3);
        Assert.Throws<ArgumentException>(() => new EditTimeline(10, [new(0, 3), new(2, 1)], false));
    }

    [Fact]
    public void PcmUsesBothSourceRangesAndFadesBothChannels()
    {
        var samples = new float[8 * MixedAudio.SampleRate * 2];
        Array.Fill(samples, .5f, 0, samples.Length / 2);
        Array.Fill(samples, -.5f, samples.Length / 2, samples.Length / 2);
        var audio = new MixedAudio(samples, -200, 1.5);
        var edit = new EditTimeline(8, [new(1, 3), new(5, 3)], true);
        string file = Path.GetTempFileName();
        try
        {
            audio.WriteWav(file, 0, edit.Duration, edit);
            byte[] data = File.ReadAllBytes(file);
            Assert.Equal(44 + 6 * 48000 * 4, data.Length);
            short At(double t, int ch) => BitConverter.ToInt16(data, 44 + (int)(t * 48000) * 4 + 2 * ch);
            foreach (int ch in new[] { 0, 1 })
            {
                Assert.Equal(0, At(0, ch));
                Assert.Equal(8191, At(1.5, ch));
                Assert.Equal(0, At(3, ch));
                Assert.InRange(At(4.5, ch), -8192, -8190);
                Assert.Equal(0, At(6 - 1d / 48000, ch));
            }
            Assert.Equal(.5f, samples[0]);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void SettingsAreIndependentAndExcludePreviewBounds()
    {
        var cfg = new AppSettings { FadeEdges = true, Codec = VideoCodecType.Av1Nvenc, NvencPreset = 6 };
        cfg.Hud.Landscape["Combo"] = new() { Scale = 2 };
        cfg.Hud.Bounds = new();
        var copy = cfg.Snapshot();
        cfg.Hud.Landscape["Combo"].Scale = 1;
        Assert.Equal(2, copy.Hud.Landscape["Combo"].Scale);
        Assert.Empty(copy.Hud.Portrait);
        Assert.Null(copy.Hud.Bounds);
        Assert.True(copy.FadeEdges);
        Assert.Equal(6, copy.NvencPreset);
        Assert.Equal(VideoCodecType.Av1Nvenc, copy.Codec);
    }

    [Fact]
    public void ShortReplayDoesNotGenerateMissesAfterLastInput()
    {
        var map = new Beatmap();
        map.HitObjects.Add(new HitCircle { Time = 500 });
        map.HitObjects.Add(new HitCircle { Time = 6000 });
        var replay = new Replay { CountMiss = 1 };
        replay.Frames.Add(new(0, 0, 0, ReplayKeys.None));
        replay.Frames.Add(new(1200, 0, 0, ReplayKeys.None));
        var sim = HitSimulator.Simulate(map, replay, DifficultyMods.PrepareBeatmapForMods(map, replay.Mods));
        Assert.Equal(1, sim.CountMiss);
        Assert.All(sim.Events, e => Assert.True(e.Time <= 1200));
    }

    [Fact]
    public void ShortsUseRealSecondsAndCoalesceOverlaps()
    {
        var map = new Beatmap();
        for (int i = 0; i < 10; i++) map.HitObjects.Add(new HitCircle { Time = 3000 + 150 * i, X = 10 * i });
        map.HitObjects.Add(new HitCircle { Time = 4500, X = 480 });
        var audio = new MixedAudio(new float[96000 * 10], -1500, 1.5);
        var found = ShortsFinder.Find(map, new(), audio, 9000, 3);
        Assert.Contains(found, m => m.Kind == Highlight.Stream);
        Assert.Equal(2.5, found.Single(m => m.Kind == Highlight.Jumps).Cut.Start, 6);
        Assert.Equal(new Cut(1, 5), Assert.Single(ShortsFinder.Merge([new(3,3), new(1,3)])));
    }
}
