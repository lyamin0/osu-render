using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;
using Silk.NET.OpenGL;
using OsuRender.App.Graphics;
using OsuRender.App.Scene;
using OsuRender.Core.Audio;
using OsuRender.Core.Settings;

namespace OsuRender.App.Export;

public sealed class VideoExporter : IDisposable
{
    private const int PboCount = 3;
    private const int PipeBufferPoolSize = 4;

    private static readonly ConcurrentDictionary<string, bool> EncoderProbeCache = new(StringComparer.OrdinalIgnoreCase);

    private const string AccumVert = """
        #version 330 core
        out vec2 vUv;
        void main() {
            vec2 pos = vec2((gl_VertexID == 1) ? 3.0 : -1.0, (gl_VertexID == 2) ? 3.0 : -1.0);
            vUv = pos * 0.5 + 0.5;
            gl_Position = vec4(pos, 0.0, 1.0);
        }
        """;

    private const string AccumFrag = """
        #version 330 core
        in vec2 vUv;
        uniform sampler2D uTex;
        uniform float uWeight;
        out vec4 FragColor;
        void main() {
            vec3 c = texture(uTex, vUv).rgb;
            FragColor = vec4(c * uWeight, 1.0);
        }
        """;

    private const string Nv12Vert = """
        #version 330 core
        void main() {
            vec2 pos = vec2((gl_VertexID == 1) ? 3.0 : -1.0, (gl_VertexID == 2) ? 3.0 : -1.0);
            gl_Position = vec4(pos, 0.0, 1.0);
        }
        """;

    private const string Nv12Frag = """
        #version 330 core
        uniform sampler2D uTex;
        uniform float uGain;
        uniform int uWidth;
        uniform int uHeight;
        out float FragColor;
        void main() {
            int px = int(gl_FragCoord.x);
            int py = int(gl_FragCoord.y);
            if (py < uHeight) {
                vec2 uv = vec2((float(px) + 0.5) / float(uWidth), 1.0 - (float(py) + 0.5) / float(uHeight));
                vec3 rgb = texture(uTex, uv).rgb * uGain;
                FragColor = clamp(0.0627451 + 0.1825859 * rgb.r + 0.6142306 * rgb.g + 0.0620071 * rgb.b, 16.0 / 255.0, 235.0 / 255.0);
            } else {
                int uvRow = py - uHeight;
                int pairX = px & ~1;
                vec2 uv = vec2((float(pairX) + 1.0) / float(uWidth), 1.0 - (float(uvRow) * 2.0 + 1.0) / float(uHeight));
                vec3 rgb = texture(uTex, uv).rgb * uGain;
                if ((px & 1) == 0) {
                    FragColor = clamp(0.5019608 - 0.1006437 * rgb.r - 0.3385720 * rgb.g + 0.4392157 * rgb.b, 16.0 / 255.0, 240.0 / 255.0);
                } else {
                    FragColor = clamp(0.5019608 + 0.4392157 * rgb.r - 0.3989422 * rgb.g - 0.0402735 * rgb.b, 16.0 / 255.0, 240.0 / 255.0);
                }
            }
        }
        """;

    private readonly GL _gl;
    private readonly PlayfieldScene _scene;
    private GlFramebuffer? _fbo;
    private GlFramebuffer? _accumFbo;
    private GlShader? _accumShader;
    private GlShader? _nv12Shader;
    private uint _fullscreenVao;
    private uint _nv12Fbo;
    private uint _nv12Tex;
    private readonly int _nv12Height;
    private readonly int _motionBlurSamples;
    private readonly uint[] _pbos = new uint[PboCount];
    private bool _pbosAllocated;
    private readonly int _byteSize;
    private readonly Channel<byte[]> _freeBuffers;
    private readonly Channel<byte[]> _writeChannel;
    private Task? _writerTask;
    private Task? _finishTask;
    private bool _finalizing;
    private volatile Exception? _writerError;
    private Process? _ffmpeg;
    private Stream? _ffmpegStdin;
    private readonly string _tempWavPath;
    private Task<string>? _stderrTask;

    public int Width { get; }
    public int Height { get; }
    public int Fps { get; }
    public int MotionBlurSamples => _motionBlurSamples;
    public string OutputPath { get; }
    public string CodecUsed { get; }
    public int TotalFrames { get; }
    public int CurrentFrame { get; private set; }

    private volatile bool _isCompleted;
    private volatile bool _isCancelled;
    public bool IsCompleted => _isCompleted;
    public bool IsCancelled => _isCancelled;
    public string? ErrorMessage { get; private set; }
    public string FfmpegLog { get; private set; } = string.Empty;

    // Optional read-only tap for pixel equivalence tests. Buffers return to the pool after Write.
    internal delegate void FrameObserver(ReadOnlySpan<byte> nv12);
    internal FrameObserver? ObserveFrame { get; set; }

    private readonly EditTimeline? _edit;
    private readonly double _startBeatmapMs;
    private readonly double _stepBeatmapMs;
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
    private bool _disposed;

    public double ElapsedSeconds => _stopwatch.Elapsed.TotalSeconds;
    public double Progress => TotalFrames > 0 ? Math.Clamp((double)CurrentFrame / TotalFrames, 0.0, 1.0) : 1.0;
    public double RenderFps => ElapsedSeconds > 0.05 ? CurrentFrame / ElapsedSeconds : 0.0;
    public double EtaSeconds => RenderFps > 0.1 ? (TotalFrames - CurrentFrame) / RenderFps : 0.0;

    public static bool ProbeNvenc(string codec = "h264_nvenc") => ProbeEncoder(codec);

    public static bool ProbeEncoder(string codec)
    {
        if (string.Equals(codec, "libx264", StringComparison.OrdinalIgnoreCase))
            return true;

        return EncoderProbeCache.GetOrAdd(codec, static c =>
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
                psi.ArgumentList.Add(c);
                psi.ArgumentList.Add("-f");
                psi.ArgumentList.Add("null");
                psi.ArgumentList.Add("-");
                using var proc = Process.Start(psi);
                if (proc == null) return false;
                var outTask = proc.StandardOutput.ReadToEndAsync();
                var errTask = proc.StandardError.ReadToEndAsync();
                if (!proc.WaitForExit(8000))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    return false;
                }
                Task.WaitAll(new Task[] { outTask, errTask }, 1000);
                return proc.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        });
    }

    public static string ResolveCodec(VideoCodecType choice) => choice switch
    {
        VideoCodecType.H264Nvenc => ProbeEncoder("h264_nvenc") ? "h264_nvenc" : "libx264",
        VideoCodecType.Av1Nvenc => ProbeEncoder("av1_nvenc") ? "av1_nvenc" : "libx264",
        VideoCodecType.HevcNvenc => ProbeEncoder("hevc_nvenc") ? "hevc_nvenc" : "libx264",
        VideoCodecType.H264Amf => ProbeEncoder("h264_amf") ? "h264_amf" : "libx264",
        VideoCodecType.HevcAmf => ProbeEncoder("hevc_amf") ? "hevc_amf" : "libx264",
        VideoCodecType.H264Qsv => ProbeEncoder("h264_qsv") ? "h264_qsv" : "libx264",
        VideoCodecType.HevcQsv => ProbeEncoder("hevc_qsv") ? "hevc_qsv" : "libx264",
        VideoCodecType.LibX264 => "libx264",
        _ => ProbeEncoder("h264_nvenc") ? "h264_nvenc"
           : ProbeEncoder("h264_amf") ? "h264_amf"
           : ProbeEncoder("h264_qsv") ? "h264_qsv"
           : "libx264"
    };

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
        double startOffsetRealSec = 0.0,
        string? preWrittenWavPath = null,
        string? preResolvedCodec = null,
        int motionBlurSamples = 1,
        bool preWrittenWavIsTrimmed = false, EditTimeline? edit = null, int nvencPreset = 4)
    {
        _gl = gl;
        _scene = scene;
        Width = Math.Max(2, width & ~1);
        Height = Math.Max(2, height & ~1);
        Fps = Math.Clamp(fps, 1, 480);
        _motionBlurSamples = motionBlurSamples is 2 or 4 or 8 ? motionBlurSamples : 1;
        OutputPath = outputPath;

        string? outDir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        _edit = edit;
        if (edit != null)
        {
            startOffsetRealSec = 0;
            maxDurationRealSec = edit.Duration;
        }
        double durationSec = audio.DurationRealMs / 1000.0 - startOffsetRealSec;
        if (maxDurationRealSec.HasValue)
            durationSec = Math.Min(durationSec, maxDurationRealSec.Value);

        if (startOffsetRealSec < 0 || !double.IsFinite(durationSec) || durationSec <= 0)
            throw new ArgumentException(Ui.L10n.ClipInvalid);
        // Subtracting fractional in/out points can put an exact frame boundary a few ulps above an integer.
        TotalFrames = Math.Max(1, (int)Math.Ceiling(durationSec * Fps - 1e-8));
        _startBeatmapMs = audio.BeatmapTimeFromRealSeconds(startOffsetRealSec);
        _stepBeatmapMs = (1000.0 / Fps) * audio.ClockRate;

        _tempWavPath = preWrittenWavPath ?? Path.Combine(Path.GetTempPath(), $"osurender_{Guid.NewGuid():N}.wav");
        _nv12Height = Height * 3 / 2;
        _byteSize = Width * _nv12Height;
        _freeBuffers = Channel.CreateBounded<byte[]>(PipeBufferPoolSize);
        _writeChannel = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(PipeBufferPoolSize)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait
        });

        CodecUsed = string.IsNullOrEmpty(preResolvedCodec) ? ResolveCodec(codecChoice) : preResolvedCodec;

        try
        {
            if (IsOutputFileLocked(outputPath))
                throw new IOException(Ui.L10n.ErrOutputFileLocked);

            if (preWrittenWavPath == null)
                audio.WriteWav(_tempWavPath, startOffsetRealSec, maxDurationRealSec, edit);

            _fbo = new GlFramebuffer(gl, Width, Height, samples: 4, withDepth: false, withFlipTarget: false);
            _fullscreenVao = _gl.GenVertexArray();
            if (_motionBlurSamples > 1)
            {
                _accumFbo = new GlFramebuffer(gl, Width, Height, samples: 0, withDepth: false, colorFormat: InternalFormat.Rgba16f, withFlipTarget: false);
                _accumShader = new GlShader(gl, AccumVert, AccumFrag);
            }

            _nv12Shader = new GlShader(gl, Nv12Vert, Nv12Frag);
            _nv12Fbo = _gl.GenFramebuffer();
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _nv12Fbo);
            _nv12Tex = _gl.GenTexture();
            _gl.BindTexture(TextureTarget.Texture2D, _nv12Tex);
            _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.R8, (uint)Width, (uint)_nv12Height, 0,
                PixelFormat.Red, PixelType.UnsignedByte, null);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
            _gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, _nv12Tex, 0);
            GLEnum nv12Status = _gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
            if (nv12Status != GLEnum.FramebufferComplete)
                throw new InvalidOperationException($"NV12 FBO incomplete: {nv12Status}");
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
            for (int i = 0; i < PipeBufferPoolSize; i++)
                _freeBuffers.Writer.TryWrite(new byte[_byteSize]);

            _gl.GenBuffers(PboCount, _pbos);
            _pbosAllocated = true;
            for (int i = 0; i < PboCount; i++)
            {
                _gl.BindBuffer(BufferTargetARB.PixelPackBuffer, _pbos[i]);
                _gl.BufferData(BufferTargetARB.PixelPackBuffer, (nuint)_byteSize, null, BufferUsageARB.StreamRead);
            }
            _gl.BindBuffer(BufferTargetARB.PixelPackBuffer, 0);

            // Launch FFmpeg expecting GPU-converted BT.709 NV12 frames (zero CPU swscale or vflip)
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
            psi.ArgumentList.Add("nv12");
            psi.ArgumentList.Add("-video_size");
            psi.ArgumentList.Add($"{Width}x{Height}");
            psi.ArgumentList.Add("-framerate");
            psi.ArgumentList.Add(Fps.ToString());
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add("-");
            if (startOffsetRealSec > 0.0 && preWrittenWavPath != null && !preWrittenWavIsTrimmed)
            {
                psi.ArgumentList.Add("-ss");
                psi.ArgumentList.Add(startOffsetRealSec.ToString(CultureInfo.InvariantCulture));
            }
            if (maxDurationRealSec.HasValue)
            {
                // Limit the WAV input itself. With -shortest alone AAC may extend past the out point.
                psi.ArgumentList.Add("-t");
                psi.ArgumentList.Add(durationSec.ToString(CultureInfo.InvariantCulture));
            }
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(_tempWavPath);
            psi.ArgumentList.Add("-color_primaries");
            psi.ArgumentList.Add("bt709");
            psi.ArgumentList.Add("-color_trc");
            psi.ArgumentList.Add("bt709");
            psi.ArgumentList.Add("-colorspace");
            psi.ArgumentList.Add("bt709");
            psi.ArgumentList.Add("-color_range");
            psi.ArgumentList.Add("tv");

            int clampedQ = Math.Clamp(quality, 10, 40);
            if (CodecUsed is "h264_nvenc" or "hevc_nvenc" or "av1_nvenc")
            {
                psi.ArgumentList.Add("-c:v");
                psi.ArgumentList.Add(CodecUsed);
                psi.ArgumentList.Add("-preset");
                psi.ArgumentList.Add($"p{Math.Clamp(nvencPreset, 1, 7)}");
                psi.ArgumentList.Add("-rc");
                psi.ArgumentList.Add("vbr");
                psi.ArgumentList.Add("-cq");
                psi.ArgumentList.Add(clampedQ.ToString());
                psi.ArgumentList.Add("-b:v");
                psi.ArgumentList.Add("0");
                if (CodecUsed == "av1_nvenc")
                {
                    // With unconstrained VBR the driver may tag even small clips as 7.3,
                    // which the bundled libaom decoder rejects.
                    long pixels = (long)Width * Height;
                    long rate = pixels * Fps;
                    int side = Math.Max(Width, Height);
                    string level = side <= 4352 && pixels <= 8912896 && rate <= 534773760 ? "5.1"
                        : side <= 4352 && pixels <= 8912896 && rate <= 1069547520 ? "5.2"
                        : rate <= 2139095040 ? "6.1" : "6.2";
                    psi.ArgumentList.Add("-level");
                    psi.ArgumentList.Add(level);
                }
                if (CodecUsed == "hevc_nvenc")
                {
                    psi.ArgumentList.Add("-tag:v");
                    psi.ArgumentList.Add("hvc1");
                }
            }
            else if (CodecUsed is "h264_amf" or "hevc_amf")
            {
                string qStr = clampedQ.ToString();
                psi.ArgumentList.Add("-c:v");
                psi.ArgumentList.Add(CodecUsed);
                psi.ArgumentList.Add("-quality");
                psi.ArgumentList.Add("balanced");
                psi.ArgumentList.Add("-rc");
                psi.ArgumentList.Add("cqp");
                psi.ArgumentList.Add("-qp_i");
                psi.ArgumentList.Add(qStr);
                psi.ArgumentList.Add("-qp_p");
                psi.ArgumentList.Add(qStr);
                if (CodecUsed == "h264_amf")
                {
                    psi.ArgumentList.Add("-qp_b");
                    psi.ArgumentList.Add(qStr);
                }
                else
                {
                    psi.ArgumentList.Add("-tag:v");
                    psi.ArgumentList.Add("hvc1");
                }
            }
            else if (CodecUsed is "h264_qsv" or "hevc_qsv")
            {
                psi.ArgumentList.Add("-c:v");
                psi.ArgumentList.Add(CodecUsed);
                psi.ArgumentList.Add("-preset");
                psi.ArgumentList.Add("medium");
                psi.ArgumentList.Add("-global_quality");
                psi.ArgumentList.Add(clampedQ.ToString());
                if (CodecUsed == "hevc_qsv")
                {
                    psi.ArgumentList.Add("-tag:v");
                    psi.ArgumentList.Add("hvc1");
                }
            }
            else
            {
                psi.ArgumentList.Add("-c:v");
                psi.ArgumentList.Add("libx264");
                psi.ArgumentList.Add("-preset");
                psi.ArgumentList.Add("veryfast");
                psi.ArgumentList.Add("-crf");
                psi.ArgumentList.Add(clampedQ.ToString());
            }

            psi.ArgumentList.Add("-pix_fmt");
            psi.ArgumentList.Add(CodecUsed == "libx264" ? "yuv420p" : "nv12");
            psi.ArgumentList.Add("-c:a");
            psi.ArgumentList.Add("aac");
            psi.ArgumentList.Add("-b:a");
            psi.ArgumentList.Add("256k");
            psi.ArgumentList.Add("-shortest");
            psi.ArgumentList.Add("-movflags");
            psi.ArgumentList.Add("+faststart");
            psi.ArgumentList.Add(outputPath);

            _ffmpeg = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start ffmpeg.exe");
            _ffmpegStdin = _ffmpeg.StandardInput.BaseStream;
            _stderrTask = _ffmpeg.StandardError.ReadToEndAsync();
            _ = _ffmpeg.StandardOutput.ReadToEndAsync();
            _writerTask = Task.Run(PipeWriterLoop);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void PipeWriterLoop()
    {
        try
        {
            var reader = _writeChannel.Reader;
            while (reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
            {
                while (reader.TryRead(out var buf))
                {
                    if (_isCancelled)
                    {
                        _freeBuffers.Writer.TryWrite(buf);
                        continue;
                    }
                    ObserveFrame?.Invoke(buf);
                    _ffmpegStdin!.Write(buf, 0, buf.Length);
                    _freeBuffers.Writer.TryWrite(buf);
                }
            }
        }
        catch (Exception ex)
        {
            if (!_isCancelled)
                _writerError = ex;
            _freeBuffers.Writer.TryComplete();
            _writeChannel.Writer.TryComplete();
        }
    }

    public void StepBatch(double maxSliceMs) => StepBatchInternal(maxSliceMs, waitForFinish: false);

    public void RunToCompletion() => StepBatchInternal(double.MaxValue, waitForFinish: true);

    private void StepBatchInternal(double maxSliceMs, bool waitForFinish)
    {
        if (_isCompleted || _isCancelled) return;
        var sliceTimer = Stopwatch.StartNew();

        try
        {
            if (_writerError != null)
                throw new IOException(ResolveFriendlyErrorMessage(FfmpegLog, _writerError.Message, OutputPath), _writerError);

            if (!_finalizing)
            {
                while (CurrentFrame < TotalFrames)
                {
                    StepSingleFrame();
                    if (_writerError != null)
                        throw new IOException(_writerError.Message, _writerError);
                    if (sliceTimer.Elapsed.TotalMilliseconds >= maxSliceMs)
                        return;
                }

                // Drain remaining PBOs in flight on the GL thread and hand finalization to background task
                int remaining = Math.Min(PboCount - 1, TotalFrames);
                int startDrain = TotalFrames - remaining;
                for (int i = 0; i < remaining; i++)
                    DrainPbo((startDrain + i) % PboCount);
                _gl.BindBuffer(BufferTargetARB.PixelPackBuffer, 0);

                _writeChannel.Writer.TryComplete();
                _finalizing = true;
                _finishTask = Task.Run(CompleteFfmpegAsync);
            }

            if (waitForFinish && _finishTask != null)
                _finishTask.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Cancel();
            ErrorMessage = ResolveFriendlyErrorMessage(FfmpegLog, ex.Message, OutputPath);
        }
    }

    private unsafe void StepSingleFrame()
    {
        double beatmapTimeMs = _startBeatmapMs + CurrentFrame * _stepBeatmapMs;
        float gain = 1;
        if (_edit != null)
        {
            var point = _edit.At(CurrentFrame / (double)Fps, 1d / Fps);
            beatmapTimeMs = _startBeatmapMs + point.Source * Fps * _stepBeatmapMs;
            gain = point.Gain;
        }
        uint srcTex;
        if (_motionBlurSamples <= 1)
        {
            _scene.Draw(beatmapTimeMs, _fbo!.Fbo, Width, Height);
            _fbo.Resolve(flipY: false);
            srcTex = _fbo.ColorTexture;
        }
        else
        {
            _accumFbo!.Bind();
            _gl.Disable(EnableCap.ScissorTest);
            _gl.Disable(EnableCap.DepthTest);
            _gl.ClearColor(0f, 0f, 0f, 0f);
            _gl.Clear(ClearBufferMask.ColorBufferBit);

            float weight = 1f / _motionBlurSamples;
            for (int s = 0; s < _motionBlurSamples; s++)
            {
                double subTime = beatmapTimeMs + (s / (double)_motionBlurSamples) * _stepBeatmapMs;
                _scene.Draw(subTime, _fbo!.Fbo, Width, Height);
                _fbo.Resolve(flipY: false);

                _accumFbo.Bind();
                _gl.Enable(EnableCap.Blend);
                _gl.BlendEquation(BlendEquationModeEXT.FuncAdd);
                _gl.BlendFunc(BlendingFactor.One, BlendingFactor.One);

                _accumShader!.Use();
                _gl.ActiveTexture(TextureUnit.Texture0);
                _gl.BindTexture(TextureTarget.Texture2D, _fbo.ColorTexture);
                _accumShader.SetInt("uTex", 0);
                _accumShader.SetFloat("uWeight", weight);

                _gl.BindVertexArray(_fullscreenVao);
                _gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
                _gl.BindVertexArray(0);
            }

            _gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
            srcTex = _accumFbo.ColorTexture;
        }

        // Convert RGB color texture -> packed BT.709 NV12 (R8) on GPU before PBO readback
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _nv12Fbo);
        _gl.Viewport(0, 0, (uint)Width, (uint)_nv12Height);
        _gl.Disable(EnableCap.Blend);
        _gl.Disable(EnableCap.ScissorTest);
        _gl.Disable(EnableCap.DepthTest);

        _nv12Shader!.Use();
        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.BindTexture(TextureTarget.Texture2D, srcTex);
        _nv12Shader.SetInt("uTex", 0);
        _nv12Shader.SetFloat("uGain", gain);
        _nv12Shader.SetInt("uWidth", Width);
        _nv12Shader.SetInt("uHeight", Height);

        _gl.BindVertexArray(_fullscreenVao);
        _gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
        _gl.BindVertexArray(0);

        int pboIdx = CurrentFrame % PboCount;
        _gl.BindBuffer(BufferTargetARB.PixelPackBuffer, _pbos[pboIdx]);
        _gl.PixelStore(PixelStoreParameter.PackAlignment, 1);
        // The entire texture holds one packed NV12 frame, so read it into the PBO directly.
        _gl.BindTexture(TextureTarget.Texture2D, _nv12Tex);
        _gl.GetTexImage(TextureTarget.Texture2D, 0, PixelFormat.Red, PixelType.UnsignedByte, null);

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
        if (!_freeBuffers.Reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
            return;
        if (!_freeBuffers.Reader.TryRead(out var buf))
            return;

        _gl.BindBuffer(BufferTargetARB.PixelPackBuffer, _pbos[pboIdx]);
        // Let the driver copy into the reusable pipe buffer without mapping the PBO in managed code.
        fixed (byte* dst = buf)
            _gl.GetBufferSubData(BufferTargetARB.PixelPackBuffer, 0, (nuint)_byteSize, dst);

        if (_writerError != null)
        {
            _freeBuffers.Writer.TryWrite(buf);
            throw new IOException(_writerError.Message, _writerError);
        }

        _writeChannel.Writer.WriteAsync(buf).AsTask().GetAwaiter().GetResult();
    }

    private void CompleteFfmpegAsync()
    {
        try
        {
            _writerTask?.GetAwaiter().GetResult();
            if (_writerError != null)
            {
                if (_stderrTask != null)
                {
                    try
                    {
                        if (Task.WhenAny(_stderrTask, Task.Delay(500)).GetAwaiter().GetResult() == _stderrTask)
                            FfmpegLog = _stderrTask.GetAwaiter().GetResult();
                    }
                    catch { }
                }
                ErrorMessage = ResolveFriendlyErrorMessage(FfmpegLog, _writerError.Message, OutputPath);
                _isCancelled = true;
                return;
            }

            if (_isCancelled) return;

            _ffmpegStdin!.Flush();
            _ffmpegStdin.Close();
            _ffmpeg!.WaitForExit();
            if (_stderrTask != null)
                FfmpegLog = _stderrTask.GetAwaiter().GetResult();

            if (_ffmpeg.ExitCode != 0 && string.IsNullOrEmpty(ErrorMessage))
                ErrorMessage = ResolveFriendlyErrorMessage(FfmpegLog, $"FFmpeg exited with code {_ffmpeg.ExitCode}", OutputPath);
            _isCompleted = true;
        }
        catch (Exception ex)
        {
            if (!_isCancelled)
                ErrorMessage = ResolveFriendlyErrorMessage(FfmpegLog, ex.Message, OutputPath);
            _isCompleted = true;
        }
        finally
        {
            _stopwatch.Stop();
        }
    }

    public static bool IsOutputFileLocked(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return false;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string ResolveFriendlyErrorMessage(string? ffmpegLog, string? rawMessage, string outputPath)
    {
        if (IsOutputFileLocked(outputPath))
            return Ui.L10n.ErrOutputFileLocked;

        string combined = $"{ffmpegLog}\n{rawMessage}";
        if (combined.Contains("Permission denied", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Resource temporarily unavailable", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Error opening output", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Could not open", StringComparison.OrdinalIgnoreCase))
        {
            return Ui.L10n.ErrOutputFileLocked;
        }

        return string.IsNullOrWhiteSpace(rawMessage) ? Ui.L10n.ErrOutputFileLocked : rawMessage;
    }

    public void Cancel()
    {
        if (_isCancelled || _isCompleted) return;
        _isCancelled = true;
        _writeChannel.Writer.TryComplete();
        _freeBuffers.Writer.TryComplete();

        try
        {
            if (_ffmpeg != null)
            {
                if (!_ffmpeg.HasExited)
                    _ffmpeg.Kill(entireProcessTree: true);
                _ffmpeg.WaitForExit(3000);
            }
        }
        catch { }

        try { _writerTask?.Wait(1500); } catch { }
        try { _finishTask?.Wait(1500); } catch { }

        try
        {
            if (_stderrTask != null && Task.WhenAny(_stderrTask, Task.Delay(1500)).GetAwaiter().GetResult() == _stderrTask)
                FfmpegLog = _stderrTask.GetAwaiter().GetResult();
        }
        catch { }

        _stopwatch.Stop();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!_isCompleted && !_isCancelled) Cancel();

        _writeChannel.Writer.TryComplete();
        _freeBuffers.Writer.TryComplete();
        try { _writerTask?.Wait(1500); } catch { }
        try { _finishTask?.Wait(1500); } catch { }

        _gl.BindBuffer(BufferTargetARB.PixelPackBuffer, 0);
        if (_pbosAllocated)
            _gl.DeleteBuffers(_pbos);
        if (_fullscreenVao != 0)
        {
            _gl.DeleteVertexArray(_fullscreenVao);
            _fullscreenVao = 0;
        }
        if (_nv12Fbo != 0)
        {
            _gl.DeleteFramebuffer(_nv12Fbo);
            _nv12Fbo = 0;
        }
        if (_nv12Tex != 0)
        {
            _gl.DeleteTexture(_nv12Tex);
            _nv12Tex = 0;
        }
        _nv12Shader?.Dispose();
        _accumShader?.Dispose();
        _accumFbo?.Dispose();
        _fbo?.Dispose();
        _ffmpeg?.Dispose();

        try
        {
            if (File.Exists(_tempWavPath))
                File.Delete(_tempWavPath);
        }
        catch { }
    }
}
