using System.Buffers;
using System.Runtime.InteropServices;
using CdWave.Core.Cd;
using CdWave.Core.Peaks;

namespace CdWave.Core.Audio;

/// <summary>Una traccia CD come <see cref="IAudioSource"/>: avvia la lettura e converte il PCM 16 bit in float.</summary>
public sealed class CdAudioSource : IAudioSource
{
    private const int BytesPerFrame = 4; // 2 canali * 16 bit

    private readonly bool ownsCache;

    /// <param name="ownsCache">
    /// False se la cache appartiene a chi la gestisce (precaricamento delle tracce): allora chiudere
    /// questa sorgente non butta via l'audio già letto, che resta pronto per la prossima volta.
    /// </param>
    public CdAudioSource(CdTrackCache cache, bool ownsCache = true)
    {
        Cache = cache;
        this.ownsCache = ownsCache;
        Peaks = new PeakData(2, cache.Track.FrameCount);

        // Ogni blocco letto dal disco aggiorna subito la forma d'onda (dal thread di lettura).
        cache.ChunkLoaded += OnChunkLoaded;

        // Traccia (in parte) già in memoria: la forma d'onda dei blocchi già letti si calcola subito, in background.
        if (cache.LoadedChunkCount > 0)
        {
            _ = Task.Run(() =>
            {
                for (int chunk = 0; chunk < cache.ChunkCount; chunk++)
                {
                    if (cache.IsChunkLoaded(chunk))
                        Peaks.WritePcm16(cache.ChunkStartFrame(chunk), cache.GetChunk(chunk), 2);
                }
            });
        }

        cache.Start();
    }

    private void OnChunkLoaded(CdTrackCache cache, int chunk) =>
        Peaks.WritePcm16(cache.ChunkStartFrame(chunk), cache.GetChunk(chunk), 2);

    public CdTrackCache Cache { get; }

    public int SampleRate => 44100;

    public int Channels => 2;

    public long FrameCount => Cache.Track.FrameCount;

    public PeakData Peaks { get; }

    public bool IsFullyLoaded => Cache.IsComplete;

    public double LoadProgress => Cache.Progress;

    public Exception? Error => Cache.Error;

    public int Read(long frame, Span<float> destination)
    {
        int wanted = destination.Length / Channels;
        byte[] pcm = ArrayPool<byte>.Shared.Rent(wanted * BytesPerFrame);
        try
        {
            int frames = Cache.ReadAvailable(frame * BytesPerFrame, pcm.AsSpan(0, wanted * BytesPerFrame)) / BytesPerFrame;
            var samples = MemoryMarshal.Cast<byte, short>(pcm.AsSpan(0, frames * BytesPerFrame));
            for (int i = 0; i < samples.Length; i++)
                destination[i] = samples[i] * (1f / 32768f);
            return frames;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(pcm);
        }
    }

    public void Prioritize(long frame) => Cache.Prioritize(frame * BytesPerFrame);

    public bool IsRangeLoaded(long frame, long count)
    {
        if (Cache.Error is not null || Cache.IsComplete)
            return true; // con un errore fatale non arriverà altro: non aspettare all'infinito
        if (count <= 0)
            return true;

        int first = (int)(frame * BytesPerFrame / CdTrackCache.ChunkBytes);
        int last = (int)(((frame + count) * BytesPerFrame - 1) / CdTrackCache.ChunkBytes);
        for (int chunk = first; chunk <= Math.Min(last, Cache.ChunkCount - 1); chunk++)
        {
            if (!Cache.IsChunkLoaded(chunk))
                return false;
        }

        return true;
    }

    public void Dispose()
    {
        Cache.ChunkLoaded -= OnChunkLoaded;
        if (ownsCache)
            Cache.Dispose();
    }
}
