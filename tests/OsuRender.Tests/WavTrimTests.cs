using System.Buffers.Binary;
using OsuRender.Core.Audio;
using Xunit;

namespace OsuRender.Tests;

public sealed class WavTrimTests
{
    [Theory]
    [InlineData(2.0, 3.0, 2, 3)]
    [InlineData(2.4, null, 2, 6)]
    [InlineData(7.7, 0.3, 7, 1)]
    public void WriteWav_ExportsOnlySelectedStereoFrames(double start, double? duration, int firstFrame, int frameCount)
    {
        float[] samples = Enumerable.Range(0, 16).Select(i => (i - 8) / 8f).ToArray();
        var audio = new MixedAudio(samples, -500, 1.5);
        string fullPath = Path.GetTempFileName();
        string clipPath = Path.GetTempFileName();
        try
        {
            audio.WriteWav(fullPath);
            audio.WriteWav(clipPath, start / MixedAudio.SampleRate, duration / MixedAudio.SampleRate);
            byte[] full = File.ReadAllBytes(fullPath);
            byte[] clip = File.ReadAllBytes(clipPath);
            const int waveHeaderBytes = 44, stereoFrameBytes = 4;
            int payloadBytes = frameCount * stereoFrameBytes;
            Assert.Equal(payloadBytes, BinaryPrimitives.ReadInt32LittleEndian(clip.AsSpan(40)));
            Assert.Equal(payloadBytes + 36, BinaryPrimitives.ReadInt32LittleEndian(clip.AsSpan(4)));
            Assert.Equal(full.AsSpan(waveHeaderBytes + firstFrame * stereoFrameBytes, payloadBytes).ToArray(),
                clip.AsSpan(waveHeaderBytes).ToArray());
        }
        finally
        {
            File.Delete(fullPath);
            File.Delete(clipPath);
        }
    }
}
