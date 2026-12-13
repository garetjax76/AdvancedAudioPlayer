using System.Buffers;
using System.Collections.Immutable;
using CdWave.Core.Audio;

namespace CdWave.Core.Editing;

/// <summary>
/// Una clip: un blocco di audio continuo posizionato sulla linea del tempo (come in Audacity).
/// Dentro è una sequenza di segmenti che puntano alle sorgenti; tra una clip e l'altra può esserci
/// silenzio. Immutabile: ogni modifica crea una clip nuova.
/// </summary>
public sealed class Clip
{
    private readonly long[] starts; // inizio di ogni segmento, relativo alla clip

    public Clip(long position, IEnumerable<Segment> segments)
    {
        // Unisce i segmenti contigui della stessa sorgente: dentro una clip sono indistinguibili.
        var merged = new List<Segment>();
        foreach (var segment in segments)
        {
            if (segment.Length <= 0)
                continue;
            if (merged.Count > 0)
            {
                var previous = merged[^1];
                if (ReferenceEquals(previous.Source, segment.Source) && previous.Start + previous.Length == segment.Start)
                {
                    merged[^1] = previous with { Length = previous.Length + segment.Length };
                    continue;
                }
            }

            merged.Add(segment);
        }

        Position = position;
        Segments = merged.ToImmutableArray();
        starts = new long[merged.Count];
        long offset = 0;
        for (int i = 0; i < merged.Count; i++)
        {
            starts[i] = offset;
            offset += merged[i].Length;
        }

        Length = offset;
    }

    private Clip(long position, Clip other)
    {
        Position = position;
        Segments = other.Segments;
        starts = other.starts;
        Length = other.Length;
    }

    /// <summary>Primo frame della clip sulla linea del tempo.</summary>
    public long Position { get; }

    public ImmutableArray<Segment> Segments { get; }

    public long Length { get; }

    public long End => Position + Length;

    /// <summary>Audio nascosto prima del bordo sinistro (recuperabile allargando la clip).</summary>
    public long HeadRoom => Segments.IsEmpty ? 0 : Segments[0].Start;

    /// <summary>Audio nascosto dopo il bordo destro.</summary>
    public long TailRoom => Segments.IsEmpty ? 0 : Segments[^1].Source.FrameCount - (Segments[^1].Start + Segments[^1].Length);

    public Clip WithPosition(long position) => position == Position ? this : new Clip(position, this);

    /// <summary>Segmenti che coprono [start, end) in coordinate della clip, tagliati ai bordi.</summary>
    public ImmutableArray<Segment> Slice(long start, long end)
    {
        start = Math.Clamp(start, 0, Length);
        end = Math.Clamp(end, start, Length);
        if (end <= start)
            return ImmutableArray<Segment>.Empty;

        var result = ImmutableArray.CreateBuilder<Segment>();
        for (int i = IndexAt(start); i < Segments.Length && starts[i] < end; i++)
        {
            var segment = Segments[i];
            long s = Math.Max(start, starts[i]);
            long e = Math.Min(end, starts[i] + segment.Length);
            if (e > s)
                result.Add(new Segment(segment.Source, segment.Start + (s - starts[i]), e - s));
        }

        return result.ToImmutable();
    }

    /// <summary>Legge a partire da <paramref name="offset"/> (coordinate della clip). Si ferma al primo dato non caricato.</summary>
    public int Read(long offset, Span<float> destination, int channels)
    {
        if (offset < 0 || offset >= Length)
            return 0;

        int wanted = destination.Length / channels;
        int done = 0;
        for (int i = IndexAt(offset); done < wanted && i < Segments.Length; i++)
        {
            var segment = Segments[i];
            long local = offset + done - starts[i];
            int count = (int)Math.Min(wanted - done, segment.Length - local);
            int got = segment.Source.Read(segment.Start + local, destination.Slice(done * channels, count * channels));
            done += got;
            if (got < count)
                break;
        }

        return done;
    }

    public void Prioritize(long offset)
    {
        if (Segments.IsEmpty)
            return;
        offset = Math.Clamp(offset, 0, Length - 1);
        int i = IndexAt(offset);
        Segments[i].Source.Prioritize(Segments[i].Start + (offset - starts[i]));
    }

    public bool IsRangeLoaded(long start, long end)
    {
        foreach (var segment in Slice(start, end))
        {
            if (!segment.Source.IsRangeLoaded(segment.Start, segment.Length))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Aggiunge a lo/hi minimo e massimo del canale in [start, end) (coordinate della clip).
    /// I blocchi di picchi interi vengono dai picchi precalcolati, i pezzi ai bordi dai campioni
    /// veri: altrimenti un taglio mostrerebbe fino a 147 frame dell'audio nascosto.
    /// </summary>
    public void AccumulateRange(int channel, long start, long end, ref float lo, ref float hi)
    {
        start = Math.Clamp(start, 0, Length);
        end = Math.Clamp(end, start, Length);
        for (int i = IndexAt(start); end > start && i < Segments.Length && starts[i] < end; i++)
        {
            var segment = Segments[i];
            long s = Math.Max(start, starts[i]);
            long e = Math.Min(end, starts[i] + segment.Length);
            if (e > s)
                SourceRange(segment.Source, channel, segment.Start + (s - starts[i]), segment.Start + (e - starts[i]), ref lo, ref hi);
        }
    }

    private int IndexAt(long offset)
    {
        int i = Array.BinarySearch(starts, offset);
        return i >= 0 ? i : Math.Max(0, ~i - 1);
    }

    private static void SourceRange(IAudioSource source, int channel, long a, long b, ref float lo, ref float hi)
    {
        int framesPerPeak = source.Peaks.FramesPerPeak;
        long firstBoundary = (a + framesPerPeak - 1) / framesPerPeak * framesPerPeak;
        long lastBoundary = b / framesPerPeak * framesPerPeak;

        if (firstBoundary >= lastBoundary)
        {
            ExactRange(source, channel, a, b, ref lo, ref hi);
            return;
        }

        if (a < firstBoundary)
            ExactRange(source, channel, a, firstBoundary, ref lo, ref hi);

        var (pLo, pHi) = source.Peaks.GetRange(channel, firstBoundary, lastBoundary);
        lo = Math.Min(lo, pLo);
        hi = Math.Max(hi, pHi);

        if (b > lastBoundary)
            ExactRange(source, channel, lastBoundary, b, ref lo, ref hi);
    }

    private static void ExactRange(IAudioSource source, int channel, long a, long b, ref float lo, ref float hi)
    {
        int channels = source.Channels;
        channel = Math.Min(channel, channels - 1);
        int frames = (int)(b - a); // al massimo ~2 blocchi di picchi
        float[] buffer = ArrayPool<float>.Shared.Rent(frames * channels);
        try
        {
            int got = source.Read(a, buffer.AsSpan(0, frames * channels));
            if (got < frames)
            {
                // Non ancora caricato: meglio i picchi (approssimati) che niente.
                var (pLo, pHi) = source.Peaks.GetRange(channel, a, b);
                lo = Math.Min(lo, pLo);
                hi = Math.Max(hi, pHi);
                return;
            }

            for (int f = 0; f < got; f++)
            {
                float v = buffer[f * channels + channel];
                if (v < lo) lo = v;
                if (v > hi) hi = v;
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(buffer);
        }
    }
}
