using System.Collections.Concurrent;
using CdWave.Core.Peaks;

namespace CdWave.Core.Audio;

/// <summary>
/// Silenzio "infinito": riempie gli spazi vuoti quando si uniscono clip separate (Unisci).
/// Una sola istanza per formato.
/// </summary>
public sealed class SilenceSource : IAudioSource
{
    private static readonly ConcurrentDictionary<(int SampleRate, int Channels), SilenceSource> Instances = new();

    private SilenceSource(int sampleRate, int channels)
    {
        SampleRate = sampleRate;
        Channels = channels;
        Peaks = new PeakData(channels, 1); // tutto zero: nessun bisogno di picchi veri
    }

    public static SilenceSource For(int sampleRate, int channels) =>
        Instances.GetOrAdd((sampleRate, channels), key => new SilenceSource(key.SampleRate, key.Channels));

    public int SampleRate { get; }

    public int Channels { get; }

    public long FrameCount => long.MaxValue / 64;

    public PeakData Peaks { get; }

    public bool IsFullyLoaded => true;

    public double LoadProgress => 1;

    public Exception? Error => null;

    public int Read(long frame, Span<float> destination)
    {
        destination.Clear();
        return destination.Length / Channels;
    }

    public void Prioritize(long frame)
    {
    }

    public bool IsRangeLoaded(long frame, long count) => true;

    public void Dispose()
    {
    }
}
