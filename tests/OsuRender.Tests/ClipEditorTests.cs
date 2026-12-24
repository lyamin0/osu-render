using System.Numerics;
using ImGuiNET;
using OsuRender.App.Preview;
using OsuRender.App.Ui;
using OsuRender.Core.Audio;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Simulation;
using Silk.NET.Input;
using Xunit;

namespace OsuRender.Tests;

public sealed class ClipEditorTests
{
    [Fact]
    public void HandlesStayOrderedAndClampedToAudio()
    {
        var range = new ClipTimeline(75.5, 120, 23.125, 10.25);
        Assert.Equal(33.375, range.End);
        Assert.Equal(23.125, range.PositionForPlay(33.375));
        Assert.Equal(24, range.PositionForPlay(24));
        range.SetEnd(0);
        Assert.Equal(1.0 / 120, range.Length, 9);
        range.SetStart(100);
        Assert.Equal(23.125, range.Start, 9);
        range.SetStart(-1);
        range.SetEnd(80);
        Assert.False(range.IsTrimmed);
        range.SetStart(3);
        range.Reset();
        Assert.Equal(0, range.Start);
        Assert.Equal(75.5, range.End);
        Assert.Equal("1:15.500", ClipTimeline.FormatTime(range.End));
        Assert.Equal("1:00.000", ClipTimeline.FormatTime(59.9998));
    }

    [Theory]
    [InlineData(0.75)]
    [InlineData(1.5)]
    public void TimelineUsesRealTimeIncludingLeadInAndExcludesMissesAfterQuit(double rate)
    {
        var audio = new MixedAudio(new float[MixedAudio.SampleRate * 2 * 4], -450, rate);
        var map = new Beatmap();
        var sim = new SimulationResult();
        foreach (double time in new[] { 1.125, 1.25, 2.25, 3.125 })
        {
            var obj = new HitCircle { Time = audio.BeatmapTimeFromRealSeconds(time) };
            map.HitObjects.Add(obj);
            sim.Events.Add(new JudgementEvent(obj.Time, obj, HitResult.Miss, JudgementKind.HitObject, Vector2.Zero));
        }
        var (density, misses) = ClipTimeline.BuildGraph(audio, map, sim, audio.BeatmapTimeFromRealSeconds(3));
        Assert.Equal(new float[] { 0, 0, 1, 0, 0.5f, 0, 0, 0 }, density);
        Assert.Equal(new[] { 1.125, 1.25, 2.25 }, misses);
    }

    [Fact]
    public void KeysSetFramePreciseBoundsAndLoopAtTheOutPoint()
    {
        var audio = new MixedAudio(new float[MixedAudio.SampleRate * 2 * 3], -250, 1.5);
        using var player = new PreviewPlayer(audio);
        var range = new ClipTimeline(3, 60, 0.5, 2);
        var editor = new ClipEditor(player, range, (new float[4], []));
        Assert.Equal(500, player.CurrentBeatmapMs, 6);
        editor.HandleKey(Key.Period);
        editor.HandleKey(Key.I);
        Assert.Equal(0.5 + 1.0 / 60, range.Start, 9);
        player.SeekSeconds(1.75);
        editor.HandleKey(Key.O);
        Assert.Equal(1.75, range.End);
        editor.HandleKey(Key.Space);
        Assert.True(player.IsPlaying);
        player.SeekSeconds(2);
        Assert.Equal(1.75, editor.Tick());
        Assert.False(player.IsPlaying);
        editor.HandleKey(Key.L);
        editor.HandleKey(Key.Space);
        player.SeekSeconds(2);
        Assert.Equal(range.Start, editor.Tick());
        Assert.True(player.IsPlaying);
    }

    [Fact]
    public unsafe void TimelineSupportsPointerDragAndApplyWithoutOpenGl()
    {
        var audio = new MixedAudio(new float[MixedAudio.SampleRate * 2 * 10], 0, 1);
        using var player = new PreviewPlayer(audio);
        var range = new ClipTimeline(10, 60);
        var editor = new ClipEditor(player, range, (new float[20], [3]));
        var previous = ImGui.GetCurrentContext();
        var ctx = ImGui.CreateContext();
        try
        {
            ImGui.SetCurrentContext(ctx);
            var io = ImGui.GetIO();
            io.NativePtr->IniFilename = null;
            io.DisplaySize = new Vector2(1036, 720);
            io.Fonts.AddFontDefault();
            io.Fonts.Build();
            EditorAction Frame(float x, float y, bool down = false)
            {
                io.AddMousePosEvent(x, y);
                io.AddMouseButtonEvent(0, down);
                ImGui.NewFrame();
                var result = editor.Draw(editor.Tick());
                ImGui.Render();
                Assert.True(ImGui.GetDrawData().TotalVtxCount > 0);
                return result;
            }

            // 1000 px track, 18 px margins and a 152 px panel.
            Frame(18, 640);
            Frame(18, 640, true);
            Frame(218, 640, true);
            Frame(218, 640);
            Assert.Equal(2, range.Start, 5);
            Frame(1018, 640, true);
            Frame(818, 640, true);
            Frame(818, 640);
            Assert.Equal(8, range.End, 5);
            Frame(518, 640, true);
            Frame(518, 640);
            Assert.Equal(5, player.CurrentRealSeconds, 5);
            Frame(958, 690, true);
            Assert.Equal(EditorAction.Apply, Frame(958, 690));
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            ImGui.SetCurrentContext(previous);
        }
    }

    [Fact]
    public unsafe void HudPanelCanDragAndSnapAWidgetOnTheCanvas()
    {
        var audio = new MixedAudio(new float[96000], 0, 1);
        using var player = new PreviewPlayer(audio);
        var editor = new ClipEditor(player, new ClipTimeline(1, 60), (new float[20], []));
        var settings = new OsuRender.Core.Settings.AppSettings();
        var panel = new StudioPanel(settings, editor, new(), new(), new(), audio, 1000);
        var previous = ImGui.GetCurrentContext();
        var ctx = ImGui.CreateContext();
        try
        {
            ImGui.SetCurrentContext(ctx);
            var io = ImGui.GetIO();
            io.NativePtr->IniFilename = null;
            io.DisplaySize = new Vector2(1100, 770);
            io.Fonts.AddFontDefault();
            io.Fonts.Build();
            void Frame(int x, int y, bool down = false)
            {
                io.AddMousePosEvent(x, y);
                io.AddMouseButtonEvent(0, down);
                ImGui.NewFrame();
                panel.Draw(io.DisplaySize);
                if (settings.Hud.Bounds != null)
                    settings.Hud.Bounds["Combo"] = new Vector4(10, 100, 110, 150);
                panel.Overlay(new(0,100), new(800,450), new(800,450));
                ImGui.Render();
            }
            Frame(148, 18);
            Frame(148, 18, true);
            Frame(148, 18);
            Assert.NotNull(settings.Hud.Bounds);
            Frame(50, 225);
            Frame(50, 225, true);
            Frame(736, 285, true);
            Frame(736, 285);
            Assert.Equal(690f / 800, settings.Hud.Landscape["Combo"].X, 5);
            Assert.Empty(settings.Hud.Portrait);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            ImGui.SetCurrentContext(previous);
        }
    }
}
