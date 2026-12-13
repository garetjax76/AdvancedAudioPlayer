using CdWave.Core.Peaks;

namespace CdWave.Core.Audio;

/// <summary>Audio già tutto in memoria: lo usano gli appunti (copia/taglia).</summary>
public sealed class MemoryAudioSource : IAudioSource
{
    private readonly float[] data;

    public MemoryAudioSource(float[] interleaved, int sampleRate, int channels)
    {
        data = interleaved;
        SampleRate = sampleRate;
        Channels = channels;
        FrameCount = interleaved.Length / channels;
        Peaks = new PeakData(channels, FrameCount);
        Peaks.WriteFloat(0, interleaved, channels);
    }

    public int SampleRate { get; }

    public int Channels { get; }

    public long FrameCount { get; }

    public PeakData Peaks { get; }

    public bool IsFullyLoaded => true;

    public double LoadProgress => 1;

    public Exception? Error => null;

    public int Read(long frame, Span<float> destination)
    {
        int frames = (int)Math.Clamp(FrameCount - frame, 0, destination.Length / Channels);
        data.AsSpan((int)(frame * Channels), frames * Channels).CopyTo(destination);
        return frames;
    }

    public void Prioritize(long frame)
    {
    }

    public bool IsRangeLoaded(long frame, long count) => true;

    public void Dispose()
    {
    }
}
