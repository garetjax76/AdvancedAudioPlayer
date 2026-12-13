using CdWave.Core.Peaks;
using NAudio.Wave;

namespace CdWave.Core.Audio;

/// <summary>
/// Decodifica un file in memoria (float) in background, il più velocemente possibile.
/// La riproduzione può partire subito: legge i primi blocchi mentre il resto si decodifica,
/// e la stessa decodifica riempie i picchi della forma d'onda.
/// </summary>
/// <remarks>
/// La memoria è divisa in blocchi da 4 MB allocati man mano che si decodifica (~21 MB al minuto in stereo
/// a 44.1 kHz): niente array giganti e niente limite fisso, solo quello della RAM disponibile.
/// La lunghezza viene dal reader: se è una stima (alcuni formati compressi) e il file risulta
/// più corto, la coda resta silenzio; se è più lungo, l'eccedenza viene troncata.
/// </remarks>
public sealed class DecodingAudioSource : IAudioSource
{
    private const int BlockShift = 20;                 // 1M campioni = 4 MB per blocco
    private const int BlockSamples = 1 << BlockShift;
    private const long BlockMask = BlockSamples - 1;
    private const int ReadFrames = 16384;

    private readonly ISampleProvider provider;
    private readonly IDisposable? ownedReader;
    private readonly float[]?[] blocks;
    private readonly CancellationTokenSource cts = new();
    private readonly Task worker;
    private long decodedFrames;
    private volatile bool complete;

    /// <param name="provider">Sorgente float (es. AudioFileReader).</param>
    /// <param name="frameCount">Lunghezza in frame dichiarata dal reader.</param>
    /// <param name="ownedReader">Chiuso a fine decodifica (il file torna libero, si può anche sovrascrivere).</param>
    public DecodingAudioSource(ISampleProvider provider, long frameCount, IDisposable? ownedReader = null)
    {
        SampleRate = provider.WaveFormat.SampleRate;
        Channels = provider.WaveFormat.Channels;
        FrameCount = Math.Max(0, frameCount);

        long samples = FrameCount * Channels;
        if (samples > MaxSamples)
        {
            double minutes = FrameCount / (double)SampleRate / 60;
            double maxMinutes = MaxSamples / (double)Channels / SampleRate / 60;
            throw new NotSupportedException(
                $"File troppo lungo per la memoria disponibile ({minutes:0} min; con questa RAM il massimo è circa {maxMinutes:0} min).");
        }

        this.provider = provider;
        this.ownedReader = ownedReader;
        blocks = new float[(samples + BlockSamples - 1) >> BlockShift][];
        Peaks = new PeakData(Channels, FrameCount);
        worker = Task.Run(DecodeLoop);
    }

    /// <summary>Al massimo metà della memoria disponibile (almeno ~37 minuti di stereo a 44.1 kHz).</summary>
    public static long MaxSamples => Math.Max(200_000_000L, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 2 / sizeof(float));

    public int SampleRate { get; }

    public int Channels { get; }

    public long FrameCount { get; }

    public PeakData Peaks { get; }

    public bool IsFullyLoaded => complete;

    public double LoadProgress => complete || FrameCount == 0 ? 1 : Volatile.Read(ref decodedFrames) / (double)FrameCount;

    public Exception? Error { get; private set; }

    /// <summary>
    /// True se il file conteneva <i>molto</i> più audio della durata dichiarata (oltre 1 s o l'1%), che è stato tagliato.
    /// I pochi millisecondi di "padding" che i codificatori MP3/AAC/WMA aggiungono sempre non contano.
    /// </summary>
    public bool WasTruncated { get; private set; }

    public int Read(long frame, Span<float> destination)
    {
        // A decodifica finita tutto è leggibile (l'eventuale coda mancante è già silenzio).
        long available = complete ? FrameCount : Volatile.Read(ref decodedFrames);
        int frames = (int)Math.Clamp(available - frame, 0, destination.Length / Channels);
        CopyOut(frame * Channels, destination[..(frames * Channels)]);
        return frames;
    }

    public void Prioritize(long frame)
    {
        // La decodifica è sequenziale e molto più veloce del tempo reale: niente da fare.
    }

    public bool IsRangeLoaded(long frame, long count) => complete || frame + count <= Volatile.Read(ref decodedFrames);

    private void CopyOut(long sample, Span<float> destination)
    {
        int done = 0;
        while (done < destination.Length)
        {
            int block = (int)(sample >> BlockShift);
            int offset = (int)(sample & BlockMask);
            int n = Math.Min(destination.Length - done, BlockSamples - offset);
            if (Volatile.Read(ref blocks[block]) is { } data)
                data.AsSpan(offset, n).CopyTo(destination[done..]);
            else
                destination.Slice(done, n).Clear(); // mai decodificato (file più corto del previsto): silenzio
            done += n;
            sample += n;
        }
    }

    private void CopyIn(long sample, ReadOnlySpan<float> source)
    {
        int done = 0;
        while (done < source.Length)
        {
            int block = (int)(sample >> BlockShift);
            int offset = (int)(sample & BlockMask);
            int n = Math.Min(source.Length - done, BlockSamples - offset);
            var data = blocks[block];
            if (data is null)
            {
                data = new float[BlockSamples];
                Volatile.Write(ref blocks[block], data);
            }

            source.Slice(done, n).CopyTo(data.AsSpan(offset));
            done += n;
            sample += n;
        }
    }

    private void DecodeLoop()
    {
        var token = cts.Token;
        var buffer = new float[ReadFrames * Channels];
        long overflow = 0;
        long tolerance = Math.Max(SampleRate, FrameCount / 100); // 1 s o l'1%
        try
        {
            while (!token.IsCancellationRequested)
            {
                int read = provider.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                    break;

                long at = decodedFrames;
                int frames = (int)Math.Min(read / Channels, FrameCount - at);
                if (frames < read / Channels)
                {
                    // Audio oltre la durata dichiarata: si conta (senza tenerlo) per capire se è solo padding.
                    overflow += read / Channels - Math.Max(0, frames);
                    if (overflow > tolerance)
                    {
                        WasTruncated = true;
                        break;
                    }
                }

                if (frames <= 0)
                    continue;

                var block = buffer.AsSpan(0, frames * Channels);
                CopyIn(at * Channels, block);
                Peaks.WriteFloat(at, block, Channels);
                Volatile.Write(ref decodedFrames, at + frames);
            }
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            Error = ex;
        }
        finally
        {
            ownedReader?.Dispose();
            complete = true;
        }
    }

    public void Dispose()
    {
        cts.Cancel();
        try
        {
            worker.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }
    }
}
