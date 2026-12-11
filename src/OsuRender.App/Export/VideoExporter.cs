using System.Diagnostics;
using Silk.NET.OpenGL;
using OsuRender.App.Graphics;
using OsuRender.App.Scene;
using OsuRender.Core.Audio;
using OsuRender.Core.Settings;

namespace OsuRender.App.Export;

public sealed class VideoExporter : IDisposable
{
    private const int PboCount = 3;

    private readonly GL _gl;
    private readonly PlayfieldScene _scene;
    private readonly GlFramebuffer _fbo;
    private readonly uint[] _pbos = new uint[PboCount];
    private readonly byte[] _frameBuffer;
    private readonly Process _ffmpeg;
    private readonly Stream _ffmpegStdin;
    private readonly string _tempWavPath;
    private readonly Task<string> _stderrTask;

    public int Width { get; }
    public int Height { get; }
    public int Fps { get; }
    public string OutputPath { get; }
    public string CodecUsed { get; }
    public int TotalFrames { get; }
    public int CurrentFrame { get; private set; }
    public bool IsCompleted { get; private set; }
    public bool IsCancelled { get; private set; }
    public string? ErrorMessage { get; private set; }
    public string FfmpegLog { get; private set; } = string.Empty;

    private readonly double _startBeatmapMs;
    private readonly double _stepBeatmapMs;
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
    private bool _disposed;

    public double ElapsedSeconds => _stopwatch.Elapsed.TotalSeconds;
    public double Progress => TotalFrames > 0 ? Math.Clamp((double)CurrentFrame / TotalFrames, 0.0, 1.0) : 1.0;
    public double RenderFps => ElapsedSeconds > 0.05 ? CurrentFrame / ElapsedSeconds : 0.0;
    public double EtaSeconds => RenderFps > 0.1 ? (TotalFrames - CurrentFrame) / RenderFps : 0.0;

    public static bool ProbeNvenc(string codec = "h264_nvenc")
    {
        try
        {
            var psi = new ProcessStartInfo(FfmpegHelper.FindFfmpeg())
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-v");
            psi.ArgumentList.Add("error");
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add("lavfi");
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add("color=black:s=256x256:d=0.1");
            psi.ArgumentList.Add("-c:v");
            psi.ArgumentList.Add(codec);
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add("null");
            psi.ArgumentList.Add("-");
            using var proc = Process.Start(psi);
            if (proc == null) return false;
            proc.WaitForExit(8000);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public unsafe VideoExporter(
        GL gl,
        PlayfieldScene scene,
        MixedAudio audio,
        int width,
        int height,
        int fps,
        VideoCodecType codecChoice,
        int quality,
        string outputPath,
        double? maxDurationRealSec = null,
        double startOffsetRealSec = 0.0)
    {
        _gl = gl;
        _scene = scene;
        Width = Math.Max(2, width & ~1);
        Height = Math.Max(2, height & ~1);
        Fps = Math.Clamp(fps, 1, 480);
        OutputPath = outputPath;

        string? outDir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        double durationSec = Math.Max(0.1, audio.DurationRealMs / 1000.0 - startOffsetRealSec);
        if (maxDurationRealSec.HasValue)
            durationSec = Math.Min(durationSec, maxDurationRealSec.Value);

        TotalFrames = Math.Max(1, (int)Math.Ceiling(durationSec * Fps));
        _startBeatmapMs = audio.StartBeatmapMs + startOffsetRealSec * 1000.0 * audio.ClockRate;
        _stepBeatmapMs = (1000.0 / Fps) * audio.ClockRate;

        // Write temp audio WAV
        _tempWavPath = Path.Combine(Path.GetTempPath(), $"osurender_{Guid.NewGuid():N}.wav");
        audio.WriteWav(_tempWavPath);

        // Select codec
        CodecUsed = ResolveCodec(codecChoice);

        _fbo = new GlFramebuffer(gl, Width, Height, samples: 4, withDepth: false);
        int byteSize = Width * Height * 4;
        _frameBuffer = new byte[byteSize];

        _gl.GenBuffers(PboCount, _pbos);
        for (int i = 0; i < PboCount; i++)
        {
            _gl.BindBuffer(BufferTargetARB.PixelPackBuffer, _pbos[i]);
            _gl.BufferData(BufferTargetARB.PixelPackBuffer, (nuint)byteSize, null, BufferUsageARB.StreamRead);
        }
        _gl.BindBuffer(BufferTargetARB.PixelPackBuffer, 0);

        // Launch FFmpeg
        var psi = new ProcessStartInfo(FfmpegHelper.FindFfmpeg())
        {
            RedirectStandardInput = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        psi.ArgumentList.Add("-y");
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("rawvideo");
        psi.ArgumentList.Add("-pixel_format");
        psi.ArgumentList.Add("rgba");
        psi.ArgumentList.Add("-video_size");
        psi.ArgumentList.Add($"{Width}x{Height}");
        psi.ArgumentList.Add("-framerate");
        psi.ArgumentList.Add(Fps.ToString());
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add("-");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(_tempWavPath);
        psi.ArgumentList.Add("-vf");
        psi.ArgumentList.Add("vflip");

        if (CodecUsed is "h264_nvenc" or "hevc_nvenc")
        {
            psi.ArgumentList.Add("-c:v");
            psi.ArgumentList.Add(CodecUsed);
            psi.ArgumentList.Add("-preset");
            psi.ArgumentList.Add("p5");
            psi.ArgumentList.Add("-rc");
            psi.ArgumentList.Add("vbr");
            psi.ArgumentList.Add("-cq");
            psi.ArgumentList.Add(Math.Clamp(quality, 10, 40).ToString());
        }
        else
        {
            psi.ArgumentList.Add("-c:v");
            psi.ArgumentList.Add("libx264");
            psi.ArgumentList.Add("-preset");
            psi.ArgumentList.Add("veryfast");
            psi.ArgumentList.Add("-crf");
            psi.ArgumentList.Add(Math.Clamp(quality, 10, 40).ToString());
        }

        psi.ArgumentList.Add("-pix_fmt");
        psi.ArgumentList.Add("yuv420p");
        psi.ArgumentList.Add("-c:a");
        psi.ArgumentList.Add("aac");
        psi.ArgumentList.Add("-b:a");
        psi.ArgumentList.Add("192k");
        psi.ArgumentList.Add("-shortest");
        psi.ArgumentList.Add("-movflags");
        psi.ArgumentList.Add("+faststart");
        psi.ArgumentList.Add(outputPath);

        _ffmpeg = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start ffmpeg.exe");
        _ffmpegStdin = _ffmpeg.StandardInput.BaseStream;
        _stderrTask = _ffmpeg.StandardError.ReadToEndAsync();
        _ = _ffmpeg.StandardOutput.ReadToEndAsync();
    }

    private static string ResolveCodec(VideoCodecType choice) => choice switch
    {
        VideoCodecType.H264Nvenc => ProbeNvenc("h264_nvenc") ? "h264_nvenc" : "libx264",
        VideoCodecType.HevcNvenc => ProbeNvenc("hevc_nvenc") ? "hevc_nvenc" : "libx264",
        VideoCodecType.LibX264 => "libx264",
        _ => ProbeNvenc("h264_nvenc") ? "h264_nvenc" : "libx264"
    };

    public void StepBatch(double maxSliceMs)
    {
        if (IsCompleted || IsCancelled) return;
        var sliceTimer = Stopwatch.StartNew();

        try
        {
            while (CurrentFrame < TotalFrames)
            {
                StepSingleFrame();
                if (sliceTimer.Elapsed.TotalMilliseconds >= maxSliceMs)
                    return;
            }

            FinishInternal();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            Cancel();
        }
    }

    public void RunToCompletion()
    {
        StepBatch(double.MaxValue);
    }

    private unsafe void StepSingleFrame()
    {
        double beatmapTimeMs = _startBeatmapMs + CurrentFrame * _stepBeatmapMs;
        _scene.Draw(beatmapTimeMs, _fbo.Fbo, Width, Height);
        _fbo.Resolve();

        int pboIdx = CurrentFrame % PboCount;
        _gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, _fbo.ReadbackFbo);
        _gl.BindBuffer(BufferTargetARB.PixelPackBuffer, _pbos[pboIdx]);
        _gl.ReadPixels(0, 0, (uint)Width, (uint)Height, PixelFormat.Rgba, PixelType.UnsignedByte, null);

        if (CurrentFrame >= PboCount - 1)
        {
            int readIdx = (CurrentFrame - (PboCount - 1)) % PboCount;
            DrainPbo(readIdx);
        }

        _gl.BindBuffer(BufferTargetARB.PixelPackBuffer, 0);
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        CurrentFrame++;
    }

    private unsafe void DrainPbo(int pboIdx)
    {
        _gl.BindBuffer(BufferTargetARB.PixelPackBuffer, _pbos[pboIdx]);
        void* ptr = _gl.MapBuffer(BufferTargetARB.PixelPackBuffer, BufferAccessARB.ReadOnly);
        if (ptr != null)
        {
            fixed (byte* dst = _frameBuffer)
            {
                System.Buffer.MemoryCopy(ptr, dst, _frameBuffer.Length, _frameBuffer.Length);
            }
            _gl.UnmapBuffer(BufferTargetARB.PixelPackBuffer);
            _ffmpegStdin.Write(_frameBuffer, 0, _frameBuffer.Length);
        }
    }

    private void FinishInternal()
    {
        // Drain remaining PBOs in flight
        int remaining = Math.Min(PboCount - 1, TotalFrames);
        int startDrain = TotalFrames - remaining;
        for (int i = 0; i < remaining; i++)
        {
            DrainPbo((startDrain + i) % PboCount);
        }
        _gl.BindBuffer(BufferTargetARB.PixelPackBuffer, 0);

        _ffmpegStdin.Flush();
        _ffmpegStdin.Close();
        _ffmpeg.WaitForExit();
        FfmpegLog = _stderrTask.GetAwaiter().GetResult();

        if (_ffmpeg.ExitCode != 0)
        {
            ErrorMessage = $"FFmpeg exited with code {_ffmpeg.ExitCode}";
        }
        IsCompleted = true;
        _stopwatch.Stop();
    }

    public void Cancel()
    {
        if (IsCancelled || IsCompleted) return;
        IsCancelled = true;
        try
        {
            if (!_ffmpeg.HasExited)
            {
                _ffmpeg.Kill(entireProcessTree: true);
            }
        }
        catch { }
        _stopwatch.Stop();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!IsCompleted && !IsCancelled) Cancel();

        _gl.BindBuffer(BufferTargetARB.PixelPackBuffer, 0);
        _gl.DeleteBuffers(_pbos);
        _fbo.Dispose();
        _ffmpeg.Dispose();

        try
        {
            if (File.Exists(_tempWavPath))
                File.Delete(_tempWavPath);
        }
        catch { }
    }
}
