using CdWave.Core.Editing;
using CdWave.Core.Playback;
using NAudio.Wave;

namespace CdWave.Player;

/// <summary>
/// Sa quale punto del brano si sta sentendo. Sta tra la catena audio e il dispositivo e annota, per ogni pezzo consegnato,
/// che cosa contiene: così conta giusto anche con l'audio già in coda, le ripetizioni A-B, i cambi di velocità
/// e il silenzio messo mentre si aspetta la lettura del CD (durante il quale il brano non avanza).
/// </summary>
/// <param name="chain">La fine della catena: brano → velocità → volume.</param>
internal sealed class HeardPosition(IWaveProvider chain, TimelineWaveStream stream, TimeStretchSampleProvider stretch) : IWaveProvider
{
    private const int KeptPieces = 256; // qualche secondo: molto più della coda del dispositivo

    private readonly object sync = new();
    private readonly Queue<Piece> pieces = new();
    private long delivered;
    private double restingFrame;
    private int seeks;

    public WaveFormat WaveFormat => chain.WaveFormat;

    /// <summary>Frame consegnati al dispositivo finora.</summary>
    public long FramesDelivered => Interlocked.Read(ref delivered);

    /// <summary>Quanti frame usciti dal brano sono già passati oltre il cambio di velocità.</summary>
    private long Emitted => stream.FramesServed - stretch.SourceLookahead;

    public int Read(byte[] buffer, int offset, int count)
    {
        int seeksBefore = Volatile.Read(ref seeks);
        long from = Emitted;
        double speed = stretch.Speed;
        int read = chain.Read(buffer, offset, count);
        int frames = read / WaveFormat.BlockAlign;
        if (frames == 0)
            return read;

        lock (sync)
        {
            // Se intanto si è fatto seek, dentro c'è ancora audio vecchio: per chi guarda vale già il punto scelto.
            pieces.Enqueue(new Piece(delivered, frames, from, Emitted, speed, Old: seeksBefore != seeks));
            if (pieces.Count > KeptPieces)
                pieces.Dequeue();
            Interlocked.Add(ref delivered, frames);
        }

        return read;
    }

    /// <summary>Dopo un seek: finché il dispositivo suona l'audio vecchio già in coda, il punto è quello scelto.</summary>
    public void Seek(double frame)
    {
        lock (sync)
        {
            pieces.Clear();
            restingFrame = frame;
            seeks++;
        }
    }

    /// <summary>Il punto del brano contenuto nel frame numero <paramref name="played"/> tra quelli consegnati al dispositivo.</summary>
    public double FrameAt(long played)
    {
        lock (sync)
        {
            double frame = restingFrame;
            foreach (var piece in pieces)
            {
                if (played < piece.Start)
                    break;
                if (piece.Old)
                    continue;
                frame = stream.FrameAt(piece.From + Math.Clamp((played - piece.Start) * piece.Speed, 0, Math.Max(0, piece.To - piece.From)));
                if (played < piece.Start + piece.Frames)
                    break;
            }

            return frame;
        }
    }

    private readonly record struct Piece(long Start, int Frames, long From, long To, double Speed, bool Old);
}
