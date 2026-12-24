using System.Diagnostics;
using NAudio.Wave;
using OsuRender.Core.Audio;

namespace OsuRender.App.Preview;

public sealed class PreviewPlayer : IDisposable
{
    private const double OutputLatencyCompensationSec = 0.040;
    private const int SeekFadeInFrames = MixedAudio.SampleRate / 100; // 10ms fade-in after seek

    internal sealed class MixedSampleProvider : ISampleProvider
    {
        private readonly MixedAudio _audio;
        private long _positionFloat;
        private long _anchorFrame;
        private long _anchorTimestampTicks;
        private bool _hasAudioAnchor;
        private int _fadeInRemaining;
        private readonly object _lock = new();

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(MixedAudio.SampleRate, MixedAudio.Channels);

        public long PositionFrames
        {
            get { lock (_lock) return _positionFloat / MixedAudio.Channels; }
            set
            {
                lock (_lock)
                {
                    long maxFrames = _audio.Samples.Length / MixedAudio.Channels;
                    long clamped = Math.Clamp(value, 0, maxFrames);
                    _positionFloat = clamped * MixedAudio.Channels;
                    _anchorFrame = clamped;
                    _anchorTimestampTicks = Stopwatch.GetTimestamp();
                    _hasAudioAnchor = false;
                    _fadeInRemaining = SeekFadeInFrames;
                }
            }
        }

        public bool IsFinished
        {
            get { lock (_lock) return _positionFloat >= _audio.Samples.Length; }
        }

        public void GetSyncState(out long anchorFrame, out long anchorTicks, out bool hasAudioAnchor)
        {
            lock (_lock)
            {
                anchorFrame = _anchorFrame;
                anchorTicks = _anchorTimestampTicks;
                hasAudioAnchor = _hasAudioAnchor;
            }
        }

        public void ResetSyncAnchor(long frame)
        {
            lock (_lock)
            {
                _anchorFrame = frame;
                _anchorTimestampTicks = Stopwatch.GetTimestamp();
                _hasAudioAnchor = false;
            }
        }

        public MixedSampleProvider(MixedAudio audio)
        {
            _audio = audio;
            _anchorTimestampTicks = Stopwatch.GetTimestamp();
        }

        private EditTimeline? _edit;
        public void SetEdit(EditTimeline? edit)
        {
            lock (_lock) _edit = edit;
        }

        public volatile float Volume = 1;
        public volatile float Peak;

        public int Read(float[] buffer, int offset, int count)
        {
            lock (_lock)
            {
                int avail = (int)Math.Min(count, _audio.Samples.Length - _positionFloat);
                if (avail > 0)
                {
                    if (_edit == null)
                        Array.Copy(_audio.Samples, (int)_positionFloat, buffer, offset, avail);
                    else
                    {
                        for (int i = 0; i < avail; i += MixedAudio.Channels)
                        {
                            double t = (_positionFloat + i) / (double)(MixedAudio.SampleRate * MixedAudio.Channels);
                            var (source, gain) = _edit.At(t, 1d / MixedAudio.SampleRate);
                            int pos = Math.Clamp((int)Math.Round(source * MixedAudio.SampleRate), 0,
                                _audio.Samples.Length / MixedAudio.Channels - 1) * MixedAudio.Channels;
                            if (t >= _edit.Duration) gain = 0;
                            buffer[offset + i] = _audio.Samples[pos] * gain;
                            if (i + 1 < avail) buffer[offset + i + 1] = _audio.Samples[pos + 1] * gain;
                        }
                    }
                    if (_fadeInRemaining > 0)
                    {
                        int framesToFade = Math.Min(avail / MixedAudio.Channels, _fadeInRemaining);
                        for (int f = 0; f < framesToFade; f++)
                        {
                            float gain = (SeekFadeInFrames - _fadeInRemaining + f + 1) / (float)SeekFadeInFrames;
                            int idx = offset + f * MixedAudio.Channels;
                            buffer[idx] *= gain;
                            if (idx + 1 < offset + avail)
                                buffer[idx + 1] *= gain;
                        }
                        _fadeInRemaining -= framesToFade;
                    }
                    _positionFloat += avail;
                }
                if (avail < count)
                {
                    buffer.AsSpan(offset + avail, count - avail).Clear();
                }

                float volume = Volume, peak = 0;
                for (int i = offset; i < offset + avail; i++)
                {
                    buffer[i] *= volume;
                    peak = Math.Max(peak, Math.Abs(buffer[i]));
                }
                Peak = peak;
                _anchorFrame = _positionFloat / MixedAudio.Channels;
                _anchorTimestampTicks = Stopwatch.GetTimestamp();
                _hasAudioAnchor = true;
                return count;
            }
        }
    }

    private readonly MixedAudio _audio;
    private readonly MixedSampleProvider _provider;
    private readonly Stopwatch _playWatch = new();
    private readonly double _durationSec;
    private IWavePlayer? _output;
    private volatile IWavePlayer? _failed;
    private int _device = -1;
    private bool _retry;
    public string? AudioError { get; private set; }
    public string Backend => _output is WaveOutEvent ? "WaveOut" : "WASAPI";
    public int Device => _device;
    public float Volume { get => _provider.Volume; set => _provider.Volume = Math.Clamp(value, 0, 1); }
    public float Peak => _isPlaying && HasAudioDevice ? _provider.Peak : 0;

    public static IEnumerable<(int Id, string Name)> Devices()
    {
        var devices = new List<(int, string)>();
        try
        {
            for (int i = 0; i < WaveOut.DeviceCount; i++)
                devices.Add((i, WaveOut.GetCapabilities(i).ProductName));
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
        return devices;
    }
    private bool _isPlaying;
    private double _pausedRealSec;
    private double _playStartRealSec;
    private double _lastPlayingRealSec;
    private bool _disposed;

    public bool IsPlaying => _isPlaying;
    public bool HasAudioDevice => _output != null;

    public PreviewPlayer(MixedAudio audio)
    {
        _audio = audio;
        _durationSec = Math.Max(0.0, audio.DurationRealMs / 1000.0);
        _provider = new MixedSampleProvider(audio);
        OpenOutput(true);
        if (_output == null) OpenOutput(false);
    }

    private void CloseOutput()
    {
        var old = _output;
        _output = null;
        if (old == null) return;
        old.PlaybackStopped -= OnStopped;
        try { old.Stop(); } catch (Exception ex) { Debug.WriteLine(ex); }
        try { old.Dispose(); } catch (Exception ex) { Debug.WriteLine(ex); }
    }

    private void OnStopped(object? sender, StoppedEventArgs args)
    {
        if (sender is IWavePlayer player && player == _output)
        {
            AudioError = args.Exception?.Message ?? "Audio stream stopped";
            _failed = player;
        }
    }

    // WASAPI's float adapter can pass a byte[] aliased as float[] to ISampleProvider.
    // Read into a real float buffer before copying the PCM bytes to the device.
    internal sealed class FloatOutput(ISampleProvider source) : IWaveProvider
    {
        public WaveFormat WaveFormat => source.WaveFormat;
        private float[] samples = [];
        public int Read(byte[] buffer, int offset, int count)
        {
            int floats = count / sizeof(float);
            if (samples.Length < floats) samples = new float[floats];
            int bytes = source.Read(samples, 0, floats) * sizeof(float);
            Buffer.BlockCopy(samples, 0, buffer, offset, bytes);
            return bytes;
        }
    }

    private void OpenOutput(bool wasapi)
    {
        CloseOutput();
        _failed = null;
        try
        {
            _output = wasapi
                ? new WasapiOut(NAudio.CoreAudioApi.AudioClientShareMode.Shared, true, 40)
                : new WaveOutEvent { DeviceNumber = _device, DesiredLatency = 60, NumberOfBuffers = 3 };
            if (wasapi) _output.Init(new FloatOutput(_provider));
            else _output.Init(_provider.ToWaveProvider16());
            _output.PlaybackStopped += OnStopped;
            AudioError = null;
        }
        catch (Exception ex)
        {
            CloseOutput();
            AudioError = ex.Message;
        }
    }

    public void SwitchOutput(int device, bool wasapi = false)
    {
        if (_disposed) return;
        bool resume = _isPlaying;
        if (resume) Pause();
        _device = wasapi ? -1 : device;
        OpenOutput(wasapi);
        SeekSeconds(_pausedRealSec);
        if (resume) Play();
    }

    private void Recover()
    {
        if (_retry || _output == null) return;
        _retry = true;
        bool alternate = _output is WaveOutEvent;
        CloseOutput();
        _device = -1;
        OpenOutput(alternate);
        SeekSeconds(_lastPlayingRealSec);
        StartOutput();
    }

    private void StartOutput()
    {
        try { _output?.Play(); }
        catch (Exception ex)
        {
            AudioError = ex.Message;
            _failed = _output;
        }
    }

    private double ComputeCurrentRealSec(out bool reachedEnd)
    {
        reachedEnd = false;
        if (!_isPlaying)
            return _pausedRealSec;

        double realSec;
        if (_output != null)
        {
            _provider.GetSyncState(out long anchorFrame, out long anchorTicks, out bool hasAudioAnchor);
            if (hasAudioAnchor)
            {
                double sinceCallbackSec = Math.Max(0.0, (Stopwatch.GetTimestamp() - anchorTicks) / (double)Stopwatch.Frequency);
                double audioEstSec = Math.Max(0.0, anchorFrame / (double)MixedAudio.SampleRate - OutputLatencyCompensationSec + sinceCallbackSec);
                // Guard against backward jitter while tracking smooth real-time playback
                realSec = Math.Max(_lastPlayingRealSec, audioEstSec);
                // Keep silent drift bounded if audio callback stalls temporarily
                double wallEstSec = _playStartRealSec + _playWatch.Elapsed.TotalSeconds;
                if (Math.Abs(realSec - wallEstSec) > 0.25)
                    realSec = Math.Max(_lastPlayingRealSec, wallEstSec);
            }
            else
            {
                realSec = _playStartRealSec + _playWatch.Elapsed.TotalSeconds;
            }
        }
        else
        {
            realSec = _playStartRealSec + _playWatch.Elapsed.TotalSeconds;
        }

        if (realSec >= _durationSec)
        {
            realSec = _durationSec;
            reachedEnd = true;
        }

        _lastPlayingRealSec = realSec;
        return realSec;
    }

    public double CurrentBeatmapMs => _audio.BeatmapTimeFromRealSeconds(CurrentRealSeconds);

    public double CurrentRealSeconds
    {
        get
        {
            if (_isPlaying && _output != null && !_retry)
            {
                _provider.GetSyncState(out _, out long ticks, out bool active);
                if (_failed == _output || (_playWatch.Elapsed.TotalSeconds > 1 &&
                    (!active || Stopwatch.GetElapsedTime(ticks).TotalSeconds > 1)))
                    Recover();
            }
            double realSec = ComputeCurrentRealSec(out bool reachedEnd);
            if (reachedEnd && _isPlaying)
            {
                _pausedRealSec = _durationSec;
                _isPlaying = false;
                _playWatch.Stop();
                try { _output?.Pause(); } catch { }
            }
            return realSec;
        }
    }

    public void Play()
    {
        if (_disposed) return;
        if (_pausedRealSec >= _durationSec && _durationSec > 0.0)
            SeekBeatmapMs(_audio.StartBeatmapMs);

        _playStartRealSec = _pausedRealSec;
        _lastPlayingRealSec = _pausedRealSec;
        _provider.ResetSyncAnchor((long)(_pausedRealSec * MixedAudio.SampleRate));
        _playWatch.Restart();
        _isPlaying = true;
        _retry = false;
        if (_output == null) OpenOutput(false);
        StartOutput();
    }

    public void Pause()
    {
        try { _output?.Pause(); } catch { }
        double cur = ComputeCurrentRealSec(out _);
        _pausedRealSec = Math.Clamp(cur, 0.0, _durationSec);
        _isPlaying = false;
        _playWatch.Stop();
    }

    internal void SetEdit(EditTimeline? edit) => _provider.SetEdit(edit);

    public void TogglePause()
    {
        if (_isPlaying) Pause();
        else Play();
    }

    public void SeekBeatmapMs(double beatmapMs) => SeekSeconds(_audio.RealSecondsFromBeatmapTime(beatmapMs));

    public void SeekSeconds(double seconds)
    {
        double realSec = Math.Clamp(seconds, 0.0, _durationSec);
        _pausedRealSec = realSec;
        _playStartRealSec = realSec;
        _lastPlayingRealSec = realSec;
        _provider.PositionFrames = (long)(realSec * MixedAudio.SampleRate);
        if (_isPlaying)
            _playWatch.Restart();
    }

    public bool IsAtEnd => _output != null
        ? (_provider.IsFinished && ComputeCurrentRealSec(out _) >= _durationSec - 0.005)
        : ComputeCurrentRealSec(out _) >= _durationSec - 0.005;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _isPlaying = false;
        _playWatch.Stop();
        CloseOutput();
    }
}
