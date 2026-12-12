using System.Numerics;
using System.Text;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Replays;
using OsuRender.Core.Simulation;
using Xunit;

namespace OsuRender.Tests;

public class Stage1P0Tests
{
    private const string SampleOsuText = """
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

        [Events]
        2,2000,6000

        [TimingPoints]
        0,500,4,1,0,100,1,0
        1000,250,4,1,0,100,0,0

        [HitObjects]
        100,100,1000,1,0,0:0:0:0:
        200,120,1500,2,0,B|300:120|300:120|200:220,2,200
        256,192,7000,12,0,8000,0:0:0:0:
        300,150,8500,1,0,0:0:0:0:
        """;

    [Fact]
    public void BeatmapParser_StripsBom_NormalizesGreenTp_AndForcesNewComboAfterSpinner()
    {
        string withBom = "\uFEFF" + SampleOsuText;
        var map = BeatmapParser.ParseString(withBom);

        Assert.Equal(4, map.HitObjects.Count);
        Assert.Equal(1.0, map.TimingPoints[1].SliderVelocity, 6);
        Assert.True(map.HitObjects[3].NewCombo);
    }

    [Fact]
    public void DifficultyMods_PrepareBeatmapForMods_IsIdempotentAndReversible()
    {
        var map = BeatmapParser.ParseString(SampleOsuText);
        float origCircleY = map.HitObjects[0].Y;
        float origSliderY = map.HitObjects[1].Y;
        var origCpY = ((Slider)map.HitObjects[1]).ControlPoints.Select(p => p.Y).ToArray();

        DifficultyMods.PrepareBeatmapForMods(map, Mods.HardRock);
        float hrCircleY = map.HitObjects[0].Y;
        float hrSliderY = map.HitObjects[1].Y;
        Assert.Equal(384f - origCircleY, hrCircleY, 3);
        Assert.Equal(384f - origSliderY, hrSliderY, 3);

        // Calling HR a second time must NOT double-flip
        DifficultyMods.PrepareBeatmapForMods(map, Mods.HardRock);
        Assert.Equal(hrCircleY, map.HitObjects[0].Y, 3);
        Assert.Equal(hrSliderY, map.HitObjects[1].Y, 3);

        // Calling NM must restore original geometry
        DifficultyMods.PrepareBeatmapForMods(map, Mods.None);
        Assert.Equal(origCircleY, map.HitObjects[0].Y, 3);
        Assert.Equal(origSliderY, map.HitObjects[1].Y, 3);
        Assert.Equal(origCpY, ((Slider)map.HitObjects[1]).ControlPoints.Select(p => p.Y).ToArray());
    }

    [Fact]
    public void SliderPath_HandlesDegenerateZeroLengthAndPerfectArc()
    {
        var degenerate = new SliderPath();
        degenerate.Calculate(
            CurveType.Linear,
            new List<Vector2> { new(100, 100), new(100, 100) },
            expectedDistance: 0);
        Assert.Equal(new Vector2(100, 100), degenerate.PositionAt(0.5));
        Assert.Equal(0.0, degenerate.TotalLength, 4);

        var arc = new SliderPath();
        arc.Calculate(
            CurveType.Perfect,
            new List<Vector2> { new(100, 100), new(200, 200), new(300, 100) },
            expectedDistance: Math.PI * 100.0);
        Assert.Equal(new Vector2(200, 200), arc.PositionAt(0.5), new Vector2ApproxComparer(2.0f));
        var range = new List<Vector2>();
        arc.GetPathRange(0.25, 0.75, range);
        Assert.True(range.Count >= 2);
    }

    [Fact]
    public void ReplayParser_ZeroTimestampFallsBackToUnixEpoch()
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        bw.Write((byte)0); // std
        bw.Write(20240101);
        WriteOsuString(bw, "md5map");
        WriteOsuString(bw, "Tester");
        WriteOsuString(bw, "md5rep");
        bw.Write((ushort)1);
        bw.Write((ushort)0);
        bw.Write((ushort)0);
        bw.Write((ushort)0);
        bw.Write((ushort)0);
        bw.Write((ushort)0);
        bw.Write(300);
        bw.Write((ushort)1);
        bw.Write((byte)1);
        bw.Write(0);
        WriteOsuString(bw, "");
        bw.Write(0L); // zero ticks -> UnixEpoch
        bw.Write(0); // compressed length
        bw.Write(0L);
        bw.Flush();
        ms.Position = 0;

        var replay = ReplayParser.ParseStream(ms);
        Assert.Equal(DateTime.UnixEpoch, replay.Timestamp);
    }

    [Fact]
    public void HitSimulator_AndScoreProcessor_HandleBuzzSlider_SpunOut_Breaks_AndUnstableRate()
    {
        var map = BeatmapParser.ParseString("""
            osu file format v14

            [General]
            AudioFilename: audio.mp3

            [Difficulty]
            HPDrainRate:8
            CircleSize:4
            OverallDifficulty:8
            ApproachRate:9
            SliderMultiplier:1.4
            SliderTickRate:1

            [Events]
            2,2000,6000

            [TimingPoints]
            0,500,4,1,0,100,1,0

            [HitObjects]
            100,100,1000,1,0,0:0:0:0:
            200,120,1200,2,0,L|200:120,3,2
            256,192,7000,12,0,8000,0:0:0:0:
            """);

        var diff = DifficultyMods.PrepareBeatmapForMods(map, Mods.SpunOut);
        var replay = new Replay { Mods = Mods.SpunOut };
        replay.Frames.Add(new ReplayFrame(900, 100, 100, ReplayKeys.None));
        replay.Frames.Add(new ReplayFrame(1010, 100, 100, ReplayKeys.K1)); // +10ms hit error
        replay.Frames.Add(new ReplayFrame(1050, 200, 120, ReplayKeys.None));
        replay.Frames.Add(new ReplayFrame(1190, 200, 120, ReplayKeys.K1)); // slider head (-10ms), held through buzz slider
        replay.Frames.Add(new ReplayFrame(1300, 200, 120, ReplayKeys.None));
        replay.Frames.Add(new ReplayFrame(8500, 256, 192, ReplayKeys.None));

        var sim = HitSimulator.Simulate(map, replay, diff);

        Assert.Equal(0, sim.CountMiss);
        Assert.Contains(sim.Events, e => e.Kind == JudgementKind.SliderEnd && e.Result == HitResult.SliderEnd);
        Assert.Contains(sim.Events, e => e.HitObject is Spinner && e.Kind == JudgementKind.HitObject && e.Result == HitResult.Great);
        Assert.True(sim.UnstableRate > 0);
        Assert.All(sim.Timeline, s => Assert.InRange(s.Hp, 0.0, 1.0));
    }

    private static void WriteOsuString(BinaryWriter bw, string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            bw.Write((byte)0x00);
            return;
        }
        bw.Write((byte)0x0b);
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        uint len = (uint)bytes.Length;
        do
        {
            byte b = (byte)(len & 0x7F);
            len >>= 7;
            if (len != 0) b |= 0x80;
            bw.Write(b);
        } while (len != 0);
        bw.Write(bytes);
    }

    private sealed class Vector2ApproxComparer : IEqualityComparer<Vector2>
    {
        private readonly float _tol;
        public Vector2ApproxComparer(float tol) => _tol = tol;
        public bool Equals(Vector2 x, Vector2 y) => Vector2.Distance(x, y) <= _tol;
        public int GetHashCode(Vector2 obj) => 0;
    }
}
