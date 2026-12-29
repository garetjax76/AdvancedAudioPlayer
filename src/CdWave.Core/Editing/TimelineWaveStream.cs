using System.Runtime.InteropServices;
using NAudio.Wave;

namespace CdWave.Core.Editing;

/// <summary>
/// Riproduce il brano montato (float 32 bit). Le modifiche si sentono subito, anche durante l'ascolto.
/// Se la zona richiesta non è ancora caricata restituisce silenzio senza avanzare (buffering),
/// così il dispositivo audio non si ferma. Con un loop attivo, arrivato alla fine della zona
/// riparte dall'inizio dentro lo stesso buffer: il salto è esatto al campione, senza pause.
/// </summary>
public sealed class TimelineWaveStream : WaveStream
{
    /// <summary>Un loop più corto di così (~1,5 ms) viene ignorato.</summary>
    private const long MinLoopFrames = 64;

    private readonly EditTimeline timeline;
    private readonly WaveFormat format;
    private long position;
    private LoopRange? loop;

    // Che cosa è uscito da Read, pezzo per pezzo (gli ultimi secondi): serve a sapere cosa si sta sentendo.
    private const int KeptPieces = 512;
    private readonly Queue<ServedPiece> served = new();
    private long framesServed;

    public TimelineWaveStream(EditTimeline timeline)
    {
        this.timeline = timeline;
        format = WaveFormat.CreateIeeeFloatWaveFormat(timeline.SampleRate, timeline.Channels);
    }

    /// <summary>True se l'ultima Read ha dovuto inserire silenzio perché i dati non erano pronti.</summary>
    public bool IsBuffering { get; private set; }

    /// <summary>Frame restituiti finora da Read, silenzio di attesa compreso.</summary>
    public long FramesServed => Interlocked.Read(ref framesServed);

    /// <summary>
    /// Il punto del brano contenuto nel frame numero <paramref name="index"/> tra quelli restituiti da Read. Nel silenzio di
    /// attesa è il punto che si sta aspettando.
    /// </summary>
    public double FrameAt(double index)
    {
        lock (served)
        {
            double frame = 0;
            foreach (var piece in served)
            {
                if (index < piece.Start)
                    break;
                frame = piece.Frame + (piece.Waiting ? 0 : Math.Min(index - piece.Start, piece.Count));
            }

            return frame;
        }
    }

    public bool IsLooping => Volatile.Read(ref loop) is not null;

    public override WaveFormat WaveFormat => format;

    public override long Length => timeline.FrameCount * format.BlockAlign;

    public override long Position
    {
        get => Interlocked.Read(ref position);
        set
        {
            long aligned = Math.Clamp(value, 0, Length);
            aligned -= aligned % format.BlockAlign;
            Interlocked.Exchange(ref position, aligned);
            timeline.Layout.Prioritize(aligned / format.BlockAlign);
        }
    }

    /// <summary>Ripete i frame [start, end) finché non si toglie il loop (null). Si può cambiare durante l'ascolto.</summary>
    public void SetLoop(long? start, long? end)
    {
        var next = start is { } s && end is { } e && e - s >= MinLoopFrames ? new LoopRange(Math.Max(0, s), e) : null;
        if (next != Volatile.Read(ref loop))
            Volatile.Write(ref loop, next);
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var layout = timeline.Layout;
        int channels = format.Channels;
        int blockAlign = format.BlockAlign;
        int wanted = count / blockAlign;
        int done = 0;
        IsBuffering = false;

        while (done < wanted)
        {
            long pos = Interlocked.Read(ref position);
            long frame = pos / blockAlign;

            // Loop valido rispetto al brano attuale (le modifiche possono averlo accorciato).
            var range = Volatile.Read(ref loop);
            long loopEnd = range is null ? 0 : Math.Min(range.End, layout.Length);
            if (range is not null && loopEnd - range.Start < MinLoopFrames)
                range = null;

            long limit = range is not null ? loopEnd : layout.Length;
            if (frame >= limit)
            {
                if (range is null)
                    break; // fine del brano
                Interlocked.CompareExchange(ref position, range.Start * blockAlign, pos);
                continue; // riparte dall'inizio del loop nello stesso buffer
            }

            int frames = (int)Math.Min(wanted - done, limit - frame);
            var destination = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(offset + done * blockAlign, frames * blockAlign));
            int got = layout.Read(frame, destination, channels);

            // Se nel frattempo la UI ha fatto seek, non sovrascrivere la nuova posizione.
            Interlocked.CompareExchange(ref position, pos + (long)got * blockAlign, pos);
            done += got;
            Note(got, frame, waiting: false);

            if (got < frames)
            {
                // Dati non ancora caricati: silenzio per il resto del buffer, senza avanzare.
                IsBuffering = true;
                buffer.AsSpan(offset + done * blockAlign, (wanted - done) * blockAlign).Clear();
                Note(wanted - done, frame + got, waiting: true);
                layout.Prioritize(frame + got);
                return wanted * blockAlign;
            }
        }

        return done * blockAlign;
    }

    private void Note(int count, long frame, bool waiting)
    {
        if (count == 0)
            return;
        lock (served)
        {
            served.Enqueue(new ServedPiece(framesServed, count, frame, waiting));
            if (served.Count > KeptPieces)
                served.Dequeue();
            Interlocked.Add(ref framesServed, count);
        }
    }

    private sealed record LoopRange(long Start, long End);

    private readonly record struct ServedPiece(long Start, int Count, long Frame, bool Waiting);
}
