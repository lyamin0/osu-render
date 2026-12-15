using OsuRender.Core.Beatmaps;
using OsuRender.Core.Replays;
using OsuRender.Core.Simulation;
using Xunit;

namespace OsuRender.Tests;

public sealed class HighlightFinderTests
{
    private static Beatmap BuildSyntheticMap(int durationSec, int spikeStartSec = -1, int spikeEndSec = -1)
    {
        var map = new Beatmap
        {
            CircleSize = 4f,
            ApproachRate = 9f,
            OverallDifficulty = 8f,
            HPDrainRate = 5f
        };
        map.TimingPoints.Add(new TimingPoint { Time = 0, BeatLength = 500, Uninherited = true });

        double t = 1000.0;
        double endMs = durationSec * 1000.0;
        int idx = 0;

        while (t <= endMs)
        {
            bool inSpike = spikeStartSec >= 0 && t >= spikeStartSec * 1000.0 && t <= spikeEndSec * 1000.0;
            float x = inSpike ? ((idx % 2 == 0) ? 40f : 472f) : (200f + (idx % 3) * 40f);
            float y = inSpike ? ((idx % 2 == 0) ? 40f : 340f) : 192f;

            map.HitObjects.Add(new HitCircle
            {
                Time = t,
                X = x,
                Y = y,
                NewCombo = idx % 8 == 0
            });

            t += inSpike ? 130.0 : 1200.0;
            idx++;
        }

        return map;
    }

    [Fact]
    public void FindBestWindow_ShortBeatmap_ReturnsFullReplay()
    {
        var map = BuildSyntheticMap(durationSec: 30);
        var replay = new Replay();
        replay.Frames.Add(new ReplayFrame(0, 256, 192, ReplayKeys.None));
        replay.Frames.Add(new ReplayFrame(30500, 256, 192, ReplayKeys.None));

        var diff = DifficultyMods.PrepareBeatmapForMods(map, Mods.None);
        var win = HighlightFinder.FindBestWindow(map, replay, diff);

        Assert.True(win.IsFullReplay);
        Assert.Equal(0, win.StartSec);
        Assert.Equal(0, win.EndSec);
    }

    [Fact]
    public void FindBestWindow_LongBeatmap_SelectsWindowCoveringDifficultySpike()
    {
        var map = BuildSyntheticMap(durationSec: 140, spikeStartSec: 90, spikeEndSec: 115);
        var replay = new Replay();
        replay.Frames.Add(new ReplayFrame(0, 256, 192, ReplayKeys.None));
        replay.Frames.Add(new ReplayFrame(140500, 256, 192, ReplayKeys.None));

        var diff = DifficultyMods.PrepareBeatmapForMods(map, Mods.None);
        var win = HighlightFinder.FindBestWindow(map, replay, diff);

        Assert.False(win.IsFullReplay);
        Assert.Equal(52, win.EndSec - win.StartSec);
        Assert.True(win.StartSec <= 92, $"Expected StartSec <= 92 to cover spike, got {win.StartSec}");
        Assert.True(win.EndSec >= 113, $"Expected EndSec >= 113 to cover spike, got {win.EndSec}");
    }

    [Fact]
    public void FindBestWindow_FailedReplay_NeverExtendsPastLastFrame()
    {
        var map = BuildSyntheticMap(durationSec: 140, spikeStartSec: 105, spikeEndSec: 125);
        var replay = new Replay();
        replay.Frames.Add(new ReplayFrame(0, 256, 192, ReplayKeys.None));
        replay.Frames.Add(new ReplayFrame(65000, 256, 192, ReplayKeys.None));

        var diff = DifficultyMods.PrepareBeatmapForMods(map, Mods.None);
        var win = HighlightFinder.FindBestWindow(map, replay, diff);

        Assert.False(win.IsFullReplay);
        Assert.True(win.EndSec <= 67, $"Expected EndSec <= 67 for failed replay, got {win.EndSec}");
    }
}
