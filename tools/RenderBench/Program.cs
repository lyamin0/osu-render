using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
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
using Silk.NET.OpenGL;
using Silk.NET.Windowing;
using Silk.NET.Windowing.Glfw;

if (args.Length < 3)
{
    Console.Error.WriteLine("RenderBench <osu-directory> <beatmap-md5-prefix> <new-report.json> [runs=5] [reference.json]");
    return 2;
}

int runs = args.Length > 3 ? int.Parse(args[3]) : 5;
if (runs < 1 || runs > 50) throw new ArgumentOutOfRangeException(nameof(runs));
var reference = args.Length > 4 ? JsonSerializer.Deserialize<Report>(File.ReadAllText(args[4])) : null;
string? pixelDirectory = Environment.GetEnvironmentVariable("BENCH_PIXELS");
if (!string.IsNullOrEmpty(pixelDirectory)) Directory.CreateDirectory(pixelDirectory);
if (File.Exists(args[2])) throw new IOException("Choose a new report name.");

var library = new OsuLibrary();
library.Load(args[0]);
var entry = library.Replays.First(r => r.BeatmapPath != null &&
    r.BeatmapMd5.StartsWith(args[1], StringComparison.OrdinalIgnoreCase));
var replay = ReplayParser.ParseFile(entry.FilePath);
var map = BeatmapParser.ParseFile(entry.BeatmapPath!);
if (!string.Equals(replay.BeatmapMd5, map.Md5Hash, StringComparison.OrdinalIgnoreCase))
    throw new InvalidDataException("Map mismatch");
var diff = DifficultyMods.PrepareBeatmapForMods(map, replay.Mods);
var sim = HitSimulator.Simulate(map, replay, diff);
PpTimeline.PopulatePp(map, replay.Mods, sim);
var settings = new AppSettings();
const int seconds = 6, fps = 60;

// Use the same slider-heavy window for all runs. No audio files are read.
var end = Math.Min(map.HitObjects[^1].EndTime, replay.Frames[^1].Time);
int length = (int)Math.Floor(end / (1000 * diff.ClockRate));
if (length < seconds) throw new InvalidDataException("Replay too short");
int start = Enumerable.Range(0, length - seconds + 1)
    .MaxBy(t => map.HitObjects.OfType<Slider>().Where(sl =>
        sl.Time >= t * 1000 * diff.ClockRate && sl.Time < (t + seconds) * 1000 * diff.ClockRate)
        .Sum(sl => sl.Path.Points.Count));
var audio = new MixedAudio(new float[(length + 1) * MixedAudio.SampleRate * MixedAudio.Channels], 0, diff.ClockRate);
string codec = VideoExporter.ResolveCodec(VideoCodecType.AutoNvenc);
string replayId = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(entry.FilePath)));

GlfwWindowing.RegisterPlatform();
using var window = Window.Create(WindowOptions.Default with
{
    Size = new Silk.NET.Maths.Vector2D<int>(320, 240), IsVisible = false, VSync = false,
    API = new GraphicsAPI(ContextAPI.OpenGL, ContextProfile.Core, ContextFlags.ForwardCompatible, new APIVersion(3, 3))
});
window.Initialize();
using var gl = window.CreateOpenGL();
using var skin = new SkinResources(gl, SkinLoader.LoadSkin(null));
var report = new Report(gl.GetStringS(StringName.Renderer), codec, map.Md5Hash, replayId, start, fps, seconds, []);
Console.WriteLine($"{report.Gpu} / {codec} / {map.Title} / {start}..{start + seconds}s");
if (reference != null && (replayId != reference.Replay || start != reference.Start || codec != reference.Codec ||
    report.Gpu != reference.Gpu || reference.Map != map.Md5Hash || fps != reference.Fps || seconds != reference.Seconds))
    throw new InvalidDataException("Reference uses a different GPU, codec, clip or replay.");

int mismatch = 0;
foreach (var (w, h, samples) in new[] { (1920,1080,1), (1920,1080,4), (1080,1920,4), (1920,1080,8) })
{
    string name = $"{w}x{h}-{samples}x";
    var result = new Scenario(name, [], [], [], []);
    report.Scenarios.Add(result);
    using var scene = new PlayfieldScene(gl, w, h);
    using var fbo = new GlFramebuffer(gl, w, h, samples: 4);
    void ResetScene() => scene.LoadSession(map, replay, diff, sim, skin, settings, audio.StartBeatmapMs, audio.EndBeatmapMs);
    void Export(bool verify)
    {
        ResetScene();
        gl.Finish();
        string path = Path.Combine(Path.GetTempPath(), $"osurender-bench-{Guid.NewGuid():N}.mp4");
        try
        {
            byte[]? original = null;
            var timer = Stopwatch.StartNew();
            using var exp = new VideoExporter(gl, scene, audio, w, h, fps, VideoCodecType.AutoNvenc,
                20, path, maxDurationRealSec: seconds, startOffsetRealSec: start, preResolvedCodec: codec,
                motionBlurSamples: samples);
            if (verify)
                exp.ObserveFrame = frame =>
                {
                    if (!string.IsNullOrEmpty(pixelDirectory))
                    {
                        string file = Path.Combine(pixelDirectory, $"{name}-{result.Hashes.Count:D4}.nv12.gz");
                        if (reference == null)
                        {
                            using var output = new FileStream(file, FileMode.CreateNew);
                            using var zip = new GZipStream(output, CompressionLevel.Fastest);
                            zip.Write(frame);
                        }
                        else
                        {
                            using var input = File.OpenRead(file);
                            using var zip = new GZipStream(input, CompressionMode.Decompress);
                            original ??= new byte[frame.Length];
                            zip.ReadExactly(original);
                            if (!frame.SequenceEqual(original))
                            {
                                int changed = 0, max = 0, first = -1;
                                for (int i = 0; i < frame.Length; i++)
                                {
                                    if (original[i] == frame[i]) continue;
                                    if (first < 0) first = i;
                                    changed++;
                                    max = Math.Max(max, Math.Abs(frame[i] - original[i]));
                                }
                                Console.WriteLine($"{name} frame {result.Hashes.Count}: {changed} bytes differ, max delta {max}, first at {first % w},{first / w}");
                            }
                        }
                    }
                    result.Hashes.Add(Convert.ToHexString(SHA256.HashData(frame)));
                };
            exp.RunToCompletion();
            timer.Stop();
            if (!exp.IsCompleted || exp.CurrentFrame != fps * seconds || exp.ErrorMessage != null || !File.Exists(path))
                throw new Exception(exp.ErrorMessage + exp.FfmpegLog);
            if (!verify) result.ExportFps.Add(exp.CurrentFrame / timer.Elapsed.TotalSeconds);
        }
        finally { File.Delete(path); }
    }

    // Hash only the warm-up export. Timed runs include FFmpeg startup and finalization.
    Export(true);
    if (result.Hashes.Count != fps * seconds) throw new InvalidDataException("Missing frames");
    if (reference != null)
    {
        var baseline = reference.Scenarios.Single(s => s.Name == name);
        if (result.Hashes.Count != baseline.Hashes.Count) throw new InvalidDataException("Frame counts differ");
        int changed = result.Hashes.Where((hash, i) => hash != baseline.Hashes[i]).Count();
        Console.WriteLine($"{name}: {changed}/{result.Hashes.Count} changed frames");
        mismatch += changed;
    }

    for (int run = 0; run < runs; run++)
    {
        ResetScene();
        gl.Finish();
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        var timer = Stopwatch.StartNew();
        for (int i = 0; i < fps * seconds; i++)
        {
            scene.Draw(audio.BeatmapTimeFromRealSeconds(start + (double)i / fps), fbo.Fbo, w, h);
            fbo.Resolve();
        }
        gl.Finish();
        timer.Stop();
        result.DrawBytes.Add((GC.GetAllocatedBytesForCurrentThread() - bytes) / (fps * seconds));
        result.DrawFps.Add(fps * seconds / timer.Elapsed.TotalSeconds);
        Export(false);
        Console.WriteLine($"{name} #{run + 1} draw {result.DrawFps[^1]:F1} FPS, {result.DrawBytes[^1]} B/frame, MP4 {result.ExportFps[^1]:F1} FPS");
    }
    if (gl.GetError() != GLEnum.NoError) throw new InvalidOperationException("OpenGL error");
}
File.WriteAllText(args[2], JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
return mismatch > 0 ? 1 : 0;

record Report(string Gpu, string Codec, string Map, string Replay, int Start, int Fps, int Seconds, List<Scenario> Scenarios);
record Scenario(string Name, List<double> ExportFps, List<double> DrawFps, List<long> DrawBytes, List<string> Hashes);
