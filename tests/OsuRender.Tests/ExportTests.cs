using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Silk.NET.OpenGL;
using Silk.NET.Windowing;
using OsuRender.App.Export;
using OsuRender.App.Graphics;
using OsuRender.App.Scene;
using OsuRender.Core.Audio;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Library;
using OsuRender.Core.Replays;
using OsuRender.Core.Settings;
using OsuRender.Core.Simulation;
using OsuRender.Core.Skinning;
using Xunit;
using Xunit.Abstractions;

namespace OsuRender.Tests;

public class ExportTests
{
    private readonly ITestOutputHelper _output;

    public ExportTests(ITestOutputHelper output) => _output = output;

    private static string GetOsuPath() =>
        Environment.GetEnvironmentVariable("OSU_PATH") ?? @"A:\osu!";

    [Fact]
    public async Task Export15Seconds_1080p60And720p120_ProducesValidMp4FasterThanRealtime()
    {
        string osuPath = GetOsuPath();
        if (!Directory.Exists(osuPath)) return;

        var lib = new OsuLibrary();
        lib.Load(osuPath);
        var entry = lib.Replays.FirstOrDefault(r => r.BeatmapPath != null && r.Mods == Mods.None)
                    ?? lib.Replays.First(r => r.BeatmapPath != null);

        var map = BeatmapParser.ParseFile(entry.BeatmapPath!);
        var replay = ReplayParser.ParseFile(entry.FilePath);
        var diff = DifficultyMods.PrepareBeatmapForMods(map, replay.Mods);
        var sim = HitSimulator.Simulate(map, replay, diff);
        PpTimeline.PopulatePp(map, replay.Mods, sim);
        string? skinDir = lib.Skins.Count > 0 ? Path.Combine(osuPath, "Skins", lib.Skins[0]) : null;
        var skinData = SkinLoader.LoadSkin(skinDir);
        var audio = AudioMixer.Mix(map, sim, replay.Mods, diff.PreemptMs, skinDir, 0.7f, 0.7f, true);
        var settings = new AppSettings();

        string out1080 = Path.Combine(Path.GetTempPath(), $"osurender_test_1080p60_{Guid.NewGuid():N}.mp4");
        string out720 = Path.Combine(Path.GetTempPath(), $"osurender_test_720p120_{Guid.NewGuid():N}.mp4");

        try
        {
            var options = WindowOptions.Default with
            {
                Size = new Silk.NET.Maths.Vector2D<int>(640, 360),
                Title = "ExportTest",
                IsVisible = false,
                VSync = false,
                API = new GraphicsAPI(ContextAPI.OpenGL, ContextProfile.Core, ContextFlags.ForwardCompatible, new APIVersion(3, 3))
            };

            using var window = Window.Create(options);
            double fps1080 = 0, fps720 = 0;
            string codec1080 = "", codec720 = "";

            window.Load += () =>
            {
                using var gl = window.CreateOpenGL();
                using var skinRes = new SkinResources(gl, skinData);
                using var scene = new PlayfieldScene(gl, 1920, 1080);
                scene.LoadSession(map, replay, diff, sim, skinRes, settings, audio.StartBeatmapMs, audio.EndBeatmapMs);

                using (var exp1 = new VideoExporter(gl, scene, audio, 1920, 1080, 60, VideoCodecType.AutoNvenc, 20, out1080, maxDurationRealSec: 15.0))
                {
                    exp1.RunToCompletion();
                    Assert.True(string.IsNullOrEmpty(exp1.ErrorMessage), exp1.ErrorMessage + "\n" + exp1.FfmpegLog);
                    fps1080 = exp1.RenderFps;
                    codec1080 = exp1.CodecUsed;
                }

                using (var exp2 = new VideoExporter(gl, scene, audio, 1280, 720, 120, VideoCodecType.AutoNvenc, 20, out720,
                           maxDurationRealSec: 15.0, startOffsetRealSec: 0.125))
                {
                    exp2.RunToCompletion();
                    Assert.True(string.IsNullOrEmpty(exp2.ErrorMessage), exp2.ErrorMessage + "\n" + exp2.FfmpegLog);
                    fps720 = exp2.RenderFps;
                    codec720 = exp2.CodecUsed;
                }

                window.Close();
            };

            window.Run();

            _output.WriteLine($"1080p60 ({codec1080}): {fps1080:0.1} render fps");
            _output.WriteLine($"720p120 ({codec720}): {fps720:0.1} render fps");

            await VerifyWithFfprobeAsync(out1080, 1920, 1080, "60/1", 15.0);
            await VerifyWithFfprobeAsync(out720, 1280, 720, "120/1", 15.0);

            Assert.True(fps1080 >= 60.0, $"1080p60 too slow: {fps1080:0.1} fps");
        }
        finally
        {
            if (File.Exists(out1080)) File.Delete(out1080);
            if (File.Exists(out720)) File.Delete(out720);
        }
    }

    private async Task VerifyWithFfprobeAsync(string file, int expW, int expH, string expRate, double expDurationSec)
    {
        var psi = new ProcessStartInfo(FfmpegHelper.FindFfprobe())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-show_streams");
        psi.ArgumentList.Add("-show_format");
        psi.ArgumentList.Add("-of");
        psi.ArgumentList.Add("json");
        psi.ArgumentList.Add(file);

        using var proc = Process.Start(psi)!;
        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        string json = await outTask;
        string err = await errTask;
        Assert.True(proc.ExitCode == 0, err);

        using var doc = JsonDocument.Parse(json);
        var streams = doc.RootElement.GetProperty("streams");
        JsonElement? video = null, audio = null;
        foreach (var s in streams.EnumerateArray())
        {
            string type = s.GetProperty("codec_type").GetString() ?? "";
            if (type == "video") video = s;
            else if (type == "audio") audio = s;
        }

        Assert.NotNull(video);
        Assert.NotNull(audio);
        Assert.Equal(expW, video!.Value.GetProperty("width").GetInt32());
        Assert.Equal(expH, video.Value.GetProperty("height").GetInt32());
        Assert.Equal(expRate, video.Value.GetProperty("r_frame_rate").GetString());
        Assert.Equal("aac", audio!.Value.GetProperty("codec_name").GetString());
        double audioSec = double.Parse(audio.Value.GetProperty("duration").GetString()!, CultureInfo.InvariantCulture);
        Assert.InRange(Math.Abs(audioSec - expDurationSec), 0.0, 0.025);

        double duration = double.Parse(doc.RootElement.GetProperty("format").GetProperty("duration").GetString()!, CultureInfo.InvariantCulture);
        _output.WriteLine($"ffprobe {Path.GetFileName(file)}: {expW}x{expH} {expRate}, AAC, duration={duration:0.00}s");
        Assert.InRange(Math.Abs(duration - expDurationSec), 0.0, 0.15);
    }

    [Fact]
    public async Task ExportVisualSample_20s1080p60_ExtractsInspectableFrames()
    {
        string osuPath = GetOsuPath();
        if (!Directory.Exists(osuPath)) return;

        var lib = new OsuLibrary();
        lib.Load(osuPath);
        var entry = lib.Replays.FirstOrDefault(r => r.BeatmapPath != null && r.FileName.Contains("bbydoll", StringComparison.OrdinalIgnoreCase))
                    ?? lib.Replays.First(r => r.BeatmapPath != null);

        var map = BeatmapParser.ParseFile(entry.BeatmapPath!);
        var replay = ReplayParser.ParseFile(entry.FilePath);
        var diff = DifficultyMods.PrepareBeatmapForMods(map, replay.Mods);
        var sim = HitSimulator.Simulate(map, replay, diff);
        PpTimeline.PopulatePp(map, replay.Mods, sim);

        string? skinDir = lib.Skins.FirstOrDefault(s => s.Contains("WhiteCat", StringComparison.OrdinalIgnoreCase)) is string wc
            ? Path.Combine(osuPath, "Skins", wc)
            : (lib.Skins.Count > 0 ? Path.Combine(osuPath, "Skins", lib.Skins[0]) : null);
        var skinData = SkinLoader.LoadSkin(skinDir);
        var audio = AudioMixer.Mix(map, sim, replay.Mods, diff.PreemptMs, skinDir, 0.7f, 0.7f, true);
        var settings = new AppSettings { BackgroundDim = 0.75f };

        string outMp4 = Path.Combine(Path.GetTempPath(), $"osurender_visual_{Guid.NewGuid():N}.mp4");
        string? envVisualDir = Environment.GetEnvironmentVariable("OSURENDER_VISUAL_DIR");
        bool ownsArtifactDir = string.IsNullOrEmpty(envVisualDir);
        string artifactDir = envVisualDir ?? Path.Combine(Path.GetTempPath(), $"osurender_frames_{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(artifactDir);
            var options = WindowOptions.Default with
            {
                Size = new Silk.NET.Maths.Vector2D<int>(640, 360),
                Title = "VisualCheck",
                IsVisible = false,
                VSync = false,
                API = new GraphicsAPI(ContextAPI.OpenGL, ContextProfile.Core, ContextFlags.ForwardCompatible, new APIVersion(3, 3))
            };

            using var window = Window.Create(options);
            window.Load += () =>
            {
                using var gl = window.CreateOpenGL();
                using var skinRes = new SkinResources(gl, skinData);
                using var scene = new PlayfieldScene(gl, 1920, 1080);
                scene.LoadSession(map, replay, diff, sim, skinRes, settings, audio.StartBeatmapMs, audio.EndBeatmapMs);

                using var exp = new VideoExporter(gl, scene, audio, 1920, 1080, 60, VideoCodecType.AutoNvenc, 20, outMp4,
                    maxDurationRealSec: 20.0, startOffsetRealSec: 15.0);
                exp.RunToCompletion();
                Assert.True(string.IsNullOrEmpty(exp.ErrorMessage), exp.ErrorMessage + "\n" + exp.FfmpegLog);
                _output.WriteLine($"Visual 20s 1080p60 rendered at {exp.RenderFps:0.1} fps using {exp.CodecUsed}");
                window.Close();
            };
            window.Run();

            // Extract 3 frames at 3s, 9s, 15s into the 20s clip
            string ffmpeg = FfmpegHelper.FindFfmpeg();
            var timestamps = new[] { "3.2", "9.5", "15.8" };
            for (int i = 0; i < timestamps.Length; i++)
            {
                string framePath = Path.Combine(artifactDir, $"frame{i + 1}.png");
                var psi = new ProcessStartInfo(ffmpeg)
                {
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-y");
                psi.ArgumentList.Add("-ss");
                psi.ArgumentList.Add(timestamps[i]);
                psi.ArgumentList.Add("-i");
                psi.ArgumentList.Add(outMp4);
                psi.ArgumentList.Add("-frames:v");
                psi.ArgumentList.Add("1");
                psi.ArgumentList.Add(framePath);
                using var proc = Process.Start(psi)!;
                var outTask = proc.StandardOutput.ReadToEndAsync();
                var errTask = proc.StandardError.ReadToEndAsync();
                await proc.WaitForExitAsync();
                _ = await outTask;
                string err = await errTask;
                Assert.True(proc.ExitCode == 0, err);
                Assert.True(File.Exists(framePath));
            }
        }
        finally
        {
            if (File.Exists(outMp4)) File.Delete(outMp4);
            if (ownsArtifactDir && Directory.Exists(artifactDir))
                Directory.Delete(artifactDir, recursive: true);
        }
    }
}
