using System.Numerics;
using OsuRender.App.Scene;
using OsuRender.Core.Replays;
using Xunit;

namespace OsuRender.Tests;

public sealed class CursorTrailSamplingTests
{
    [Fact]
    public void SampleReplayAtWithCursor_HandlesIncreasingAndDecreasingSampleTimes()
    {
        var frames = new List<ReplayFrame>
        {
            new(0, 0, 0, ReplayKeys.None),
            new(100, 100, 0, ReplayKeys.None),
            new(200, 200, 0, ReplayKeys.None),
            new(300, 300, 0, ReplayKeys.None)
        };
        int cursor = 2;

        Assert.Equal(new Vector2(250, 0), PlayfieldScene.SampleReplayAtWithCursor(frames, 250, ref cursor));
        Assert.Equal(2, cursor);

        // Seeking and trail sampling can request older frames; the cursor must move backward too.
        Assert.Equal(new Vector2(50, 0), PlayfieldScene.SampleReplayAtWithCursor(frames, 50, ref cursor));
        Assert.Equal(0, cursor);

        // Continuous-trail sampling moves forward through these same replay frames.
        Assert.Equal(new Vector2(275, 0), PlayfieldScene.SampleReplayAtWithCursor(frames, 275, ref cursor));
        Assert.Equal(2, cursor);
    }
}
