using System.Runtime.InteropServices;

namespace CdWave.Core.Peaks;

/// <summary>
/// Riassunto della forma d'onda di una sorgente: per ogni blocco di <see cref="FramesPerPeak"/> frame
/// conserva minimo e massimo di ciascun canale (al massimo 2 canali).
/// Si può riempire progressivamente e in qualsiasi ordine (serve per il CD, che può leggere
/// prima il punto di seek); i blocchi non ancora scritti valgono 0 (linea piatta).
/// </summary>
/// <remarks>
/// Un solo thread scrive, la UI legge: un valore "a metà" al massimo produce un frame disegnato male,
/// che viene corretto al ridisegno successivo (<see cref="Version"/> cambia a ogni scrittura).
/// </remarks>
public sealed class PeakData
{
    /// <summary>147 = 588 / 4: allineato ai settori CD; a 44.1 kHz sono 300 picchi al secondo.</summary>
    public const int DefaultFramesPerPeak = 147;

    private readonly float[] min;
    private readonly float[] max;
    private int version;

    public PeakData(int sourceChannels, long totalFrames, int framesPerPeak = DefaultFramesPerPeak)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(framesPerPeak, 1);
        Channels = Math.Clamp(sourceChannels, 1, 2);
        TotalFrames = Math.Max(0, totalFrames);
        FramesPerPeak = framesPerPeak;
        PeakCount = (int)Math.Max(1, (TotalFrames + framesPerPeak - 1) / framesPerPeak);
        min = new float[PeakCount * Channels];
        max = new float[PeakCount * Channels];
    }

    public int Channels { get; }

    public long TotalFrames { get; }

    public int FramesPerPeak { get; }

    public int PeakCount { get; }

    /// <summary>Incrementato a ogni scrittura: la UI ridisegna solo quando cambia.</summary>
    public int Version => Volatile.Read(ref version);

    /// <summary>Aggiunge campioni float interleaved (-1..1) a partire dal frame <paramref name="startFrame"/>.</summary>
    public void WriteFloat(long startFrame, ReadOnlySpan<float> interleaved, int sourceChannels)
    {
        int frames = interleaved.Length / sourceChannels;
        int lanes = Math.Min(Channels, sourceChannels);
        for (int f = 0; f < frames; f++)
        {
            long peak = (startFrame + f) / FramesPerPeak;
            if (peak >= PeakCount)
                break;

            int target = (int)peak * Channels;
            int source = f * sourceChannels;
            for (int c = 0; c < lanes; c++)
                Accumulate(target + c, interleaved[source + c]);
        }

        Interlocked.Increment(ref version);
    }

    /// <summary>Aggiunge PCM 16 bit little-endian interleaved (il formato dei settori CD).</summary>
    public void WritePcm16(long startFrame, ReadOnlySpan<byte> pcm, int sourceChannels)
    {
        var samples = MemoryMarshal.Cast<byte, short>(pcm);
        int frames = samples.Length / sourceChannels;
        int lanes = Math.Min(Channels, sourceChannels);
        for (int f = 0; f < frames; f++)
        {
            long peak = (startFrame + f) / FramesPerPeak;
            if (peak >= PeakCount)
                break;

            int target = (int)peak * Channels;
            int source = f * sourceChannels;
            for (int c = 0; c < lanes; c++)
                Accumulate(target + c, samples[source + c] * (1f / 32768f));
        }

        Interlocked.Increment(ref version);
    }

    /// <summary>
    /// Minimo e massimo del canale nei frame [startFrame, endFrame).
    /// La risoluzione è quella dei picchi: un intervallo più corto di un blocco restituisce il blocco intero.
    /// </summary>
    public (float Min, float Max) GetRange(int channel, long startFrame, long endFrame)
    {
        channel = Math.Clamp(channel, 0, Channels - 1);
        int first = (int)Math.Clamp(startFrame / FramesPerPeak, 0, PeakCount - 1);
        int last = (int)Math.Clamp((Math.Max(endFrame, startFrame + 1) - 1) / FramesPerPeak + 1, first + 1, PeakCount);

        float lo = 0, hi = 0;
        for (int i = first; i < last; i++)
        {
            int index = i * Channels + channel;
            if (min[index] < lo) lo = min[index];
            if (max[index] > hi) hi = max[index];
        }

        return (lo, hi);
    }

    private void Accumulate(int index, float value)
    {
        if (value < min[index]) min[index] = value;
        if (value > max[index]) max[index] = value;
    }
}
