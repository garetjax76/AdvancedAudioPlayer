using NAudio.Wave;

namespace CdWave.Core.Playback;

/// <summary>
/// Cambia la velocità di riproduzione (0.25x–2x) senza cambiare l'intonazione, come YouTube.
/// Algoritmo WSOLA: l'audio viene preso a finestre di ~50 ms sovrapposte a metà; la velocità
/// decide di quanto si avanza nell'audio di partenza tra una finestra e l'altra, e ogni finestra
/// viene cercata (±12 ms) nel punto in cui combacia meglio con la precedente, così le onde restano
/// in fase e non si sentono battimenti.
/// <para>
/// A 1x l'audio passa così com'è (identico al campione). I passaggi tra 1x e le altre velocità
/// sono continui: l'ultima finestra prima del ritorno a 1x è la continuazione naturale della
/// precedente, e la somma delle due mezze finestre di Hann ricostruisce esattamente l'originale.
/// </para>
/// </summary>
public sealed class TimeStretchSampleProvider : ISampleProvider
{
    public const double MinSpeed = 0.25;
    public const double MaxSpeed = 2.0;

    private const long NoSegment = long.MinValue;
    private const int ReadBlockFrames = 4096;

    private readonly ISampleProvider source;
    private readonly int channels;
    private readonly int frameLength;   // N: lunghezza della finestra
    private readonly int hop;           // N/2: passo in uscita (e sovrapposizione)
    private readonly int searchRadius;  // tolleranza della ricerca
    private readonly float[] window;    // Hann periodica: le due metà sommate fanno 1
    private readonly float[] tail;      // seconda metà (già pesata) della finestra precedente
    private readonly float[] pending;   // uscita pronta ma non ancora consegnata
    private readonly float[] readBlock;

    private float[] input;              // audio di partenza bufferizzato (interleaved)
    private long inputStart;            // indice (dall'ultimo reset) del primo frame in "input"
    private int inputFrames;
    private bool sourceEnded;
    private bool finished;

    private long rawPos;                // a 1x: prossimo frame da consegnare
    private long prevPos = NoSegment;   // inizio della finestra precedente (modalità stretch)
    private double idealPos;            // dove "dovrebbe" iniziare la prossima finestra
    private int pendingOffset;
    private int pendingFrames;

    private double speed = 1.0;
    private volatile bool resetRequested;

    public TimeStretchSampleProvider(ISampleProvider source)
    {
        this.source = source;
        WaveFormat = source.WaveFormat;
        channels = source.WaveFormat.Channels;
        int rate = source.WaveFormat.SampleRate;

        frameLength = Math.Max(64, (int)(rate * 0.050) / 2 * 2);
        hop = frameLength / 2;
        searchRadius = Math.Max(16, (int)(rate * 0.012));

        window = new float[frameLength];
        for (int i = 0; i < frameLength; i++)
            window[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / frameLength));

        tail = new float[hop * channels];
        pending = new float[hop * channels];
        readBlock = new float[ReadBlockFrames * channels];
        input = new float[(frameLength * 4 + 2 * searchRadius) * channels];
    }

    public WaveFormat WaveFormat { get; }

    /// <summary>Velocità (0.25–2). Si può cambiare durante l'ascolto, da qualsiasi thread.</summary>
    public double Speed
    {
        get => Volatile.Read(ref speed);
        set => Volatile.Write(ref speed, Math.Clamp(value, MinSpeed, MaxSpeed));
    }

    /// <summary>Da chiamare dopo un seek della sorgente: svuota i buffer alla prossima lettura.</summary>
    public void Reset() => resetRequested = true;

    /// <summary>
    /// Frame già letti dalla sorgente ma non ancora usciti: servono a calcolare quale punto del brano
    /// si sta davvero sentendo (la posizione di lettura è sempre un po' più avanti).
    /// Valore indicativo, letto senza lock dal thread della UI.
    /// </summary>
    public long SourceLookahead
    {
        get
        {
            if (resetRequested)
                return 0;
            long read = inputStart + inputFrames;
            // In stretch ogni finestra dura "hop" in uscita ma nel brano se ne avanza di hop × velocità.
            long emitted = prevPos != NoSegment
                ? prevPos + (long)((pendingFrames > 0 ? pendingOffset : hop) * Speed)
                : rawPos - pendingFrames;
            return Math.Max(0, read - emitted);
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        if (resetRequested)
            DoReset();

        int wanted = count / channels;
        int written = 0;
        while (written < wanted && !finished)
        {
            if (pendingFrames > 0)
            {
                int n = Math.Min(pendingFrames, wanted - written);
                // Span e non Array.Copy: NAudio può passare un byte[] "visto" come float[] (WaveBuffer),
                // che Array.Copy rifiuta per tipo.
                pending.AsSpan(pendingOffset * channels, n * channels).CopyTo(buffer.AsSpan(offset + written * channels));
                pendingOffset += n;
                pendingFrames -= n;
                written += n;
                continue;
            }

            bool stretching = Math.Abs(Speed - 1.0) > 1e-9;
            if (!stretching)
            {
                if (prevPos != NoSegment)
                {
                    FinishStretch(); // ultima finestra = continuazione naturale: poi si prosegue identici
                    continue;
                }

                written += ReadRaw(buffer, offset + written * channels, wanted - written);
                if (written < wanted && sourceEnded && inputStart + inputFrames <= rawPos)
                    break;
                continue;
            }

            if (prevPos == NoSegment)
                StartStretch();
            if (!ProduceFrame())
                break;
        }

        return written * channels;
    }

    // ------------------------------------------------------------------ 1x

    private int ReadRaw(float[] buffer, int offset, int frames)
    {
        // Prima quello che è rimasto nel buffer (dopo un passaggio da un'altra velocità)…
        long available = inputStart + inputFrames - rawPos;
        if (available > 0)
        {
            int n = (int)Math.Min(available, frames);
            input.AsSpan((int)(rawPos - inputStart) * channels, n * channels).CopyTo(buffer.AsSpan(offset));
            rawPos += n;
            return n;
        }

        // …poi direttamente dalla sorgente, senza copie.
        inputStart = rawPos;
        inputFrames = 0;
        if (sourceEnded)
            return 0;
        int got = source.Read(buffer, offset, frames * channels) / channels;
        if (got == 0)
            sourceEnded = true;
        rawPos += got;
        inputStart = rawPos;
        return got;
    }

    // ------------------------------------------------------------------ stretch

    /// <summary>Entra in modalità stretch come se la finestra precedente finisse esattamente a rawPos.</summary>
    private void StartStretch()
    {
        Ensure(rawPos + hop);
        prevPos = rawPos - hop;
        for (int i = 0; i < hop; i++)
            for (int c = 0; c < channels; c++)
                tail[i * channels + c] = window[hop + i] * Sample(rawPos + i, c);
        idealPos = prevPos + hop * Speed;
    }

    /// <summary>Torna a 1x: la finestra "naturale" più la coda ricostruiscono l'originale, poi si legge diretto.</summary>
    private void FinishStretch()
    {
        long position = prevPos + hop;
        Ensure(position + hop);
        for (int i = 0; i < hop; i++)
            for (int c = 0; c < channels; c++)
                pending[i * channels + c] = tail[i * channels + c] + window[i] * Sample(position + i, c);
        pendingOffset = 0;
        pendingFrames = hop;
        rawPos = position + hop;
        prevPos = NoSegment;
    }

    private bool ProduceFrame()
    {
        long natural = prevPos + hop;
        long ideal = (long)Math.Round(idealPos);
        long low = Math.Max(Math.Max(ideal - searchRadius, inputStart), 0);
        long high = Math.Max(low, ideal + searchRadius);
        Ensure(Math.Max(high + frameLength, natural + hop));

        if (sourceEnded && natural >= inputStart + inputFrames)
        {
            // Fine dell'audio: resta solo la coda (che sfuma).
            Array.Copy(tail, pending, tail.Length);
            pendingOffset = 0;
            pendingFrames = hop;
            prevPos = NoSegment;
            finished = true;
            return true;
        }

        long best = FindBestMatch(natural, low, high);
        for (int i = 0; i < hop; i++)
        {
            for (int c = 0; c < channels; c++)
            {
                int k = i * channels + c;
                pending[k] = tail[k] + window[i] * Sample(best + i, c);
                tail[k] = window[hop + i] * Sample(best + hop + i, c);
            }
        }

        pendingOffset = 0;
        pendingFrames = hop;
        prevPos = best;
        idealPos += hop * Speed;
        Compact(Math.Min(prevPos + hop, (long)idealPos - searchRadius));
        return true;
    }

    /// <summary>
    /// La posizione in [low, high] il cui inizio somiglia di più alla continuazione naturale
    /// della finestra precedente (correlazione normalizzata sul mix mono): prima a passi larghi, poi fine.
    /// </summary>
    private long FindBestMatch(long natural, long low, long high)
    {
        int length = hop;
        long best = Math.Clamp(natural, low, high);
        double bestScore = double.NegativeInfinity;

        void Try(long p, int stride)
        {
            double dot = 0, energy = 1e-9;
            for (int i = 0; i < length; i += stride)
            {
                double a = Mono(natural + i), b = Mono(p + i);
                dot += a * b;
                energy += b * b;
            }

            double score = dot / Math.Sqrt(energy);
            if (score > bestScore)
            {
                bestScore = score;
                best = p;
            }
        }

        for (long p = low; p <= high; p += 4)
            Try(p, 4);
        long center = best;
        bestScore = double.NegativeInfinity;
        for (long p = Math.Max(low, center - 4); p <= Math.Min(high, center + 4); p++)
            Try(p, 1);
        return best;
    }

    // ------------------------------------------------------------------ buffer di ingresso

    private float Sample(long frame, int channel)
    {
        long index = frame - inputStart;
        return index >= 0 && index < inputFrames ? input[index * channels + channel] : 0f;
    }

    private double Mono(long frame)
    {
        long index = frame - inputStart;
        if (index < 0 || index >= inputFrames)
            return 0;
        double sum = 0;
        long baseIndex = index * channels;
        for (int c = 0; c < channels; c++)
            sum += input[baseIndex + c];
        return sum / channels;
    }

    /// <summary>Legge dalla sorgente finché il buffer arriva (almeno) a <paramref name="endFrame"/>.</summary>
    private void Ensure(long endFrame)
    {
        while (!sourceEnded && inputStart + inputFrames < endFrame)
        {
            int got = source.Read(readBlock, 0, readBlock.Length) / channels;
            if (got == 0)
            {
                sourceEnded = true;
                break;
            }

            int needed = (inputFrames + got) * channels;
            if (needed > input.Length)
                Array.Resize(ref input, Math.Max(needed, input.Length * 2));
            Array.Copy(readBlock, 0, input, inputFrames * channels, got * channels);
            inputFrames += got;
        }
    }

    /// <summary>Scarta l'audio di partenza prima di <paramref name="keepFrom"/> (a blocchi, per non copiare sempre).</summary>
    private void Compact(long keepFrom)
    {
        long drop = keepFrom - inputStart;
        if (drop < frameLength * 2)
            return;
        drop = Math.Min(drop, inputFrames);
        Array.Copy(input, drop * channels, input, 0, (inputFrames - drop) * channels);
        inputFrames -= (int)drop;
        inputStart += drop;
    }

    private void DoReset()
    {
        resetRequested = false;
        inputStart = 0;
        inputFrames = 0;
        rawPos = 0;
        prevPos = NoSegment;
        idealPos = 0;
        pendingFrames = 0;
        pendingOffset = 0;
        sourceEnded = false;
        finished = false;
    }
}
