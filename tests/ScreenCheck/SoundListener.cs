using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.Wave;

namespace ScreenCheck;

/// <summary>Ascolta quello che il PC sta suonando e riconosce una nota appena percettibile.</summary>
public sealed class SoundListener : IDisposable
{
    public const double Tone = 1250;
    public const float Level = 0.004f;

    private const double BlockSeconds = 0.008; // 10 periodi della nota

    private readonly WasapiLoopbackCapture capture = new();
    private readonly List<(long Time, bool Tone)> blocks = new();
    private readonly List<float> pending = new();
    private int others;

    public SoundListener()
    {
        capture.DataAvailable += (_, e) =>
        {
            long now = Stopwatch.GetTimestamp();
            int channels = capture.WaveFormat.Channels, rate = capture.WaveFormat.SampleRate, block = (int)(rate * BlockSeconds);
            var data = MemoryMarshal.Cast<byte, float>(e.Buffer.AsSpan(0, e.BytesRecorded));
            for (int i = 0; i + channels <= data.Length; i += channels)
                pending.Add(data[i]);
            int used = 0;
            for (; used + block <= pending.Count; used += block)
            {
                double cosine = 0, sine = 0, energy = 0;
                for (int i = 0; i < block; i++)
                {
                    double angle = 2 * Math.PI * Tone * i / rate;
                    cosine += pending[used + i] * Math.Cos(angle);
                    sine += pending[used + i] * Math.Sin(angle);
                    energy += pending[used + i] * pending[used + i];
                }

                double level = 2 * Math.Sqrt(cosine * cosine + sine * sine) / block;
                long time = now - (long)((pending.Count - used - block) / (double)rate * Stopwatch.Frequency);
                double average = energy / block, share = level * level / 2 / Math.Max(average, 1e-12);
                lock (blocks)
                {
                    blocks.Add((time, level > Level * 0.3 && share > 0.6)); // la nota, e quasi solo quella
                    others += average > Level * Level * 0.1 && share < 0.4 ? 1 : 0;
                }
            }

            pending.RemoveRange(0, used);
        };
        capture.StartRecording();
    }

    /// <summary>Quanta parte del tempo suonava anche altro (musica, notifiche…): allora i risultati non sono attendibili.</summary>
    public double OtherSounds
    {
        get
        {
            lock (blocks)
                return others / (double)Math.Max(1, blocks.Count);
        }
    }

    /// <summary>Millisecondi da <paramref name="from"/> alla prima (o ultima) volta che si sente la nota; null se non si sente.</summary>
    public double? HeardAfter(long from, bool last = false)
    {
        lock (blocks)
        {
            var heard = blocks.Where(b => b.Time > from && b.Tone).Select(b => (b.Time - from) * 1000.0 / Stopwatch.Frequency).ToList();
            return heard.Count == 0 ? null : last ? heard[^1] : heard[0];
        }
    }

    public void Dispose()
    {
        capture.StopRecording();
        capture.Dispose();
    }

    /// <summary>Un WAV con silenzio fino a <paramref name="toneStart"/> secondi e poi la nota.</summary>
    public static void WriteFile(string path, int seconds, double toneStart)
    {
        using var writer = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(44100, 2));
        for (int i = 0; i < seconds * 44100; i++)
        {
            float value = i < toneStart * 44100 ? 0 : (float)(Level / 0.8 * Math.Sin(2 * Math.PI * Tone * i / 44100)); // volume all'80%
            writer.WriteSample(value);
            writer.WriteSample(value);
        }
    }
}
