using System.Diagnostics;
using System.Runtime.InteropServices;
using CdWave.Core.Audio;
using CdWave.Core.Peaks;

namespace ScreenCheck;

/// <summary>Un brano finto che arriva a blocchi da 27 settori, come una traccia CD letta a <paramref name="speed"/> volte la velocità di ascolto.</summary>
public sealed class FakeCdSource : IAudioSource
{
    private const int ChunkFrames = 27 * 588;

    private readonly short[] samples;
    private readonly Thread reader;
    private long available;
    private volatile bool stop;

    public FakeCdSource(int seconds, double speed)
    {
        FrameCount = 44100L * seconds;
        samples = new short[FrameCount * 2];
        var random = new Random(1);
        for (long i = 0; i < samples.Length; i++)
            samples[i] = (short)((random.NextDouble() * 2 - 1) * 9000 * (0.6 + 0.4 * Math.Sin(i / 70000.0)));
        Peaks = new PeakData(2, FrameCount);
        reader = new Thread(() =>
        {
            var clock = Stopwatch.StartNew();
            for (long start = 0; start < FrameCount && !stop; start += ChunkFrames)
            {
                int frames = (int)Math.Min(ChunkFrames, FrameCount - start);
                double due = start / 44100.0 / speed;
                while (clock.Elapsed.TotalSeconds < due && !stop)
                    Thread.Sleep(2);
                Peaks.WritePcm16(start, MemoryMarshal.AsBytes(samples.AsSpan((int)start * 2, frames * 2)), 2);
                Interlocked.Exchange(ref available, start + frames);
            }
        }) { IsBackground = true };
        reader.Start();
    }

    public int SampleRate => 44100;

    public int Channels => 2;

    public long FrameCount { get; }

    public PeakData Peaks { get; }

    public bool IsFullyLoaded => Interlocked.Read(ref available) >= FrameCount;

    public double LoadProgress => Interlocked.Read(ref available) / (double)FrameCount;

    public Exception? Error => null;

    public int Read(long frame, Span<float> destination)
    {
        int frames = (int)Math.Clamp(Interlocked.Read(ref available) - frame, 0, destination.Length / 2);
        for (int i = 0; i < frames * 2; i++)
            destination[i] = samples[frame * 2 + i] / 32768f;
        return frames;
    }

    public void Prioritize(long frame)
    {
    }

    public bool IsRangeLoaded(long frame, long count) => frame + count <= Interlocked.Read(ref available);

    public void Dispose() => stop = true;
}
