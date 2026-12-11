using NAudio.Wave;
using OsuRender.Core.Audio;

namespace OsuRender.App.Preview;

public sealed class PreviewPlayer : IDisposable
{
    private sealed class MixedSampleProvider : ISampleProvider
    {
        private readonly MixedAudio _audio;
        private long _positionFloat;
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
                }
            }
        }

        public bool IsFinished
        {
            get { lock (_lock) return _positionFloat >= _audio.Samples.Length; }
        }

        public MixedSampleProvider(MixedAudio audio) => _audio = audio;

        public int Read(float[] buffer, int offset, int count)
        {
            lock (_lock)
            {
                int avail = (int)Math.Min(count, _audio.Samples.Length - _positionFloat);
                if (avail > 0)
                {
                    Array.Copy(_audio.Samples, (int)_positionFloat, buffer, offset, avail);
                    _positionFloat += avail;
                }
                if (avail < count)
                {
                    Array.Clear(buffer, offset + avail, count - avail);
                }
                return count;
            }
        }
    }

    private readonly MixedAudio _audio;
    private readonly MixedSampleProvider _provider;
    private WasapiOut? _output;
    private bool _isPlaying;
    private double _pausedRealSec;

    public bool IsPlaying => _isPlaying;

    public PreviewPlayer(MixedAudio audio)
    {
        _audio = audio;
        _provider = new MixedSampleProvider(audio);
        try
        {
            _output = new WasapiOut(NAudio.CoreAudioApi.AudioClientShareMode.Shared, 40);
            _output.Init(_provider);
        }
        catch
        {
            _output = null;
        }
    }

    public double CurrentBeatmapMs
    {
        get
        {
            double realSec = _provider.PositionFrames / (double)MixedAudio.SampleRate;
            if (!_isPlaying) realSec = _pausedRealSec;
            return _audio.BeatmapTimeFromRealSeconds(realSec);
        }
    }

    public void Play()
    {
        if (_output == null) return;
        _isPlaying = true;
        _output.Play();
    }

    public void Pause()
    {
        _pausedRealSec = _provider.PositionFrames / (double)MixedAudio.SampleRate;
        _isPlaying = false;
        _output?.Pause();
    }

    public void TogglePause()
    {
        if (_isPlaying) Pause();
        else Play();
    }

    public void SeekBeatmapMs(double beatmapMs)
    {
        double realSec = Math.Clamp(_audio.RealSecondsFromBeatmapTime(beatmapMs), 0.0, _audio.DurationRealMs / 1000.0);
        _pausedRealSec = realSec;
        _provider.PositionFrames = (long)(realSec * MixedAudio.SampleRate);
    }

    public bool IsAtEnd => _provider.IsFinished;

    public void Dispose()
    {
        _isPlaying = false;
        _output?.Stop();
        _output?.Dispose();
        _output = null;
    }
}
