using System.ComponentModel;

namespace CdWave.Core.Cd;

/// <summary>
/// Legge un'intera traccia del CD in memoria, in background, a blocchi da 27 settori.
/// Parte dal blocco "prioritario" (inizio traccia, o il punto dove l'utente ha fatto seek)
/// e poi riempie tutto il resto, così la riproduzione parte subito e il seek diventa istantaneo
/// una volta completata la lettura.
/// </summary>
/// <remarks>
/// Scheletro: i dati stanno in un array in RAM (~10 MB al minuto; una traccia unica da 74 minuti
/// sarebbe ~780 MB). In una versione seria si userebbe un file temporaneo o un MemoryMappedFile,
/// e in caso di errore si rileggerebbe settore per settore per isolare quelli rovinati.
/// </remarks>
public sealed class CdTrackCache : IDisposable
{
    public const int SectorsPerChunk = CdDrive.MaxSectorsPerRead;
    public const int ChunkBytes = SectorsPerChunk * CdTrack.BytesPerSector;

    private const int MaxAttempts = 3;
    private const int StatePending = 0;
    private const int StateLoaded = 1;
    private const int StateFailed = 2;

    private readonly CdDrive drive;
    private readonly byte[] data;
    private readonly int[] chunkState;
    private readonly CancellationTokenSource cts = new();
    private readonly ManualResetEventSlim runGate = new(initialState: true);
    private Task? worker;
    private int priorityChunk;
    private int loadedChunks;
    private int failedChunks;

    public CdTrackCache(CdDrive drive, CdTrack track)
    {
        if (!track.IsAudio)
            throw new ArgumentException("La traccia non è audio.", nameof(track));

        this.drive = drive;
        Track = track;
        data = new byte[track.ByteLength];
        ChunkCount = Math.Max(1, (track.SectorCount + SectorsPerChunk - 1) / SectorsPerChunk);
        chunkState = new int[ChunkCount];
    }

    public CdTrack Track { get; }

    public int ChunkCount { get; }

    public long Length => data.LongLength;

    public double Progress => Volatile.Read(ref loadedChunks) / (double)ChunkCount;

    public bool IsComplete => Volatile.Read(ref loadedChunks) >= ChunkCount;

    /// <summary>Blocchi che non è stato possibile leggere (riempiti di silenzio).</summary>
    public int FailedChunks => Volatile.Read(ref failedChunks);

    /// <summary>
    /// Invocato dal thread di lettura quando un blocco è disponibile
    /// (anche se è stato riempito di silenzio per errore). Non è il thread della UI.
    /// </summary>
    public event Action<CdTrackCache, int>? ChunkLoaded;

    /// <summary>Errore non recuperabile del thread di lettura (es. disco espulso).</summary>
    public Exception? Error { get; private set; }

    public void Start() => worker ??= Task.Run(ReadLoop);

    public bool IsStarted => worker is not null;

    public bool IsSuspended => !runGate.IsSet;

    /// <summary>
    /// Mette in pausa la lettura dopo il blocco in corso: il lettore CD legge una traccia alla volta,
    /// così quella che si sta ascoltando ha sempre la precedenza sul precaricamento delle altre.
    /// </summary>
    public void Suspend() => runGate.Reset();

    public void Resume() => runGate.Set();

    public int LoadedChunkCount => Volatile.Read(ref loadedChunks);

    /// <summary>Chiede di leggere per prima la zona che contiene <paramref name="bytePosition"/>.</summary>
    public void Prioritize(long bytePosition)
    {
        int chunk = (int)Math.Clamp(bytePosition / ChunkBytes, 0, ChunkCount - 1);
        Volatile.Write(ref priorityChunk, chunk);
    }

    public bool IsChunkLoaded(int chunk) => Volatile.Read(ref chunkState[chunk]) != StatePending;

    public long ChunkStartFrame(int chunk) => (long)chunk * SectorsPerChunk * CdTrack.FramesPerSector;

    public ReadOnlySpan<byte> GetChunk(int chunk)
    {
        int start = chunk * ChunkBytes;
        int length = (int)Math.Min(ChunkBytes, data.LongLength - start);
        return data.AsSpan(start, Math.Max(0, length));
    }

    /// <summary>
    /// Copia in <paramref name="destination"/> i byte già letti a partire da <paramref name="position"/>.
    /// Si ferma al primo blocco non ancora disponibile. Ritorna il numero di byte copiati.
    /// </summary>
    public int ReadAvailable(long position, Span<byte> destination)
    {
        int copied = 0;
        while (copied < destination.Length && position < data.LongLength)
        {
            int chunk = (int)(position / ChunkBytes);
            if (!IsChunkLoaded(chunk))
                break;

            long chunkEnd = Math.Min((long)(chunk + 1) * ChunkBytes, data.LongLength);
            int n = (int)Math.Min(destination.Length - copied, chunkEnd - position);
            data.AsSpan((int)position, n).CopyTo(destination[copied..]);
            copied += n;
            position += n;
        }

        return copied;
    }

    private void ReadLoop()
    {
        var token = cts.Token;
        int cursor = 0;
        int lastPriority = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                runGate.Wait(token);
                int priority = Volatile.Read(ref priorityChunk);
                if (priority != lastPriority)
                {
                    cursor = priority;
                    lastPriority = priority;
                }

                int next = FindNextPending(cursor);
                if (next < 0)
                    return; // traccia completa

                ReadChunk(next);
                cursor = next + 1;
            }
        }
        catch (OperationCanceledException)
        {
            // chiusura
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            Error = ex;
        }
    }

    private int FindNextPending(int from)
    {
        for (int i = 0; i < ChunkCount; i++)
        {
            int index = (from + i) % ChunkCount;
            if (!IsChunkLoaded(index))
                return index;
        }

        return -1;
    }

    private void ReadChunk(int chunk)
    {
        int firstSector = chunk * SectorsPerChunk;
        int sectors = Math.Max(0, Math.Min(SectorsPerChunk, Track.SectorCount - firstSector));
        var target = data.AsSpan(firstSector * CdTrack.BytesPerSector, sectors * CdTrack.BytesPerSector);
        int state = StateLoaded;

        for (int attempt = 1; sectors > 0; attempt++)
        {
            try
            {
                drive.ReadSectors(Track.StartLba + firstSector, sectors, target);
                break;
            }
            catch (Win32Exception) when (attempt < MaxAttempts)
            {
                // riprova
            }
            catch (Win32Exception)
            {
                target.Clear();
                state = StateFailed;
                Interlocked.Increment(ref failedChunks);
                break;
            }
        }

        Volatile.Write(ref chunkState[chunk], state);
        Interlocked.Increment(ref loadedChunks);
        ChunkLoaded?.Invoke(this, chunk);
    }

    public void Dispose()
    {
        cts.Cancel();
        try
        {
            // Una singola lettura può bloccarsi qualche secondo (spin-up, settori rovinati).
            worker?.Wait(TimeSpan.FromSeconds(3));
        }
        catch (AggregateException)
        {
        }
    }
}
