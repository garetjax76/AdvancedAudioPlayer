using System.Collections.Immutable;
using CdWave.Core.Audio;

namespace CdWave.Core.Editing;

public enum ClipEdge
{
    Start,
    End,
}

/// <summary>Un pezzo di linea del tempo tolto con <see cref="TimelineLayout.ExtractRegion"/>: clip con posizioni relative.</summary>
public sealed record TimelineRegion(ImmutableArray<Clip> Clips, long Length);

/// <summary>
/// Una "versione" del brano montato: clip ordinate e mai sovrapposte, con eventuale silenzio tra l'una e l'altra.
/// Immutabile: il thread audio, l'export e la UI la leggono senza lock; ogni modifica ne crea una nuova
/// (i metodi di modifica qui sotto non cambiano nulla, restituiscono la versione modificata).
/// </summary>
public sealed class TimelineLayout
{
    /// <summary>Una clip non si può accorciare sotto questa durata (~1,5 ms a 44.1 kHz).</summary>
    public const long MinClipFrames = 64;

    public TimelineLayout(IEnumerable<Clip> clips)
    {
        Clips = clips.Where(c => c.Length > 0).OrderBy(c => c.Position).ToImmutableArray();
        Length = Clips.IsEmpty ? 0 : Clips.Max(c => c.End);
    }

    public ImmutableArray<Clip> Clips { get; }

    /// <summary>Fine dell'ultima clip, in frame.</summary>
    public long Length { get; }

    /// <summary>Somma delle versioni dei picchi delle sorgenti: cresce mentre si caricano.</summary>
    public int PeakVersion
    {
        get
        {
            int sum = 0;
            foreach (var source in Clips.SelectMany(c => c.Segments).Select(s => s.Source).Distinct())
                sum = unchecked(sum + source.Peaks.Version);
            return sum;
        }
    }

    public static TimelineLayout FromSource(IAudioSource source) =>
        new([new Clip(0, [new Segment(source, 0, source.FrameCount)])]);

    /// <summary>Indice della clip che contiene <paramref name="frame"/>, -1 se è nel silenzio tra le clip.</summary>
    public int ClipIndexAt(long frame)
    {
        for (int i = 0; i < Clips.Length; i++)
        {
            if (frame >= Clips[i].Position && frame < Clips[i].End)
                return i;
        }

        return -1;
    }

    /// <summary>
    /// Il primo inizio o fine di clip dopo <paramref name="frame"/> (direction &gt; 0) o l'ultimo prima (&lt; 0);
    /// null se non ce n'è. Dove due clip si toccano è un punto solo.
    /// </summary>
    public long? NextClipEdge(long frame, int direction)
    {
        var edges = Clips.Select(c => c.Position).Concat(Clips.Select(c => c.End));
        return direction > 0
            ? edges.Where(e => e > frame).Select(e => (long?)e).Min()
            : edges.Where(e => e < frame).Select(e => (long?)e).Max();
    }

    // ================================================================ lettura

    /// <summary>Legge frame montati: il silenzio tra le clip è zero. Si ferma alla fine o al primo dato non caricato.</summary>
    public int Read(long frame, Span<float> destination, int channels)
    {
        if (frame < 0 || frame >= Length)
            return 0;

        int wanted = destination.Length / channels;
        int done = 0;
        int i = FirstClipEndingAfter(frame);
        while (done < wanted && i < Clips.Length)
        {
            long position = frame + done;
            var clip = Clips[i];
            if (position < clip.Position)
            {
                int gap = (int)Math.Min(wanted - done, clip.Position - position);
                destination.Slice(done * channels, gap * channels).Clear();
                done += gap;
                continue;
            }

            int count = (int)Math.Min(wanted - done, clip.End - position);
            int got = clip.Read(position - clip.Position, destination.Slice(done * channels, count * channels), channels);
            done += got;
            if (got < count)
                break; // dati non ancora disponibili
            i++;
        }

        return done;
    }

    public void Prioritize(long frame)
    {
        int i = FirstClipEndingAfter(frame);
        if (i < Clips.Length)
            Clips[i].Prioritize(Math.Max(0, frame - Clips[i].Position));
    }

    public bool IsRangeLoaded(long start, long end)
    {
        foreach (var clip in Clips)
        {
            if (clip.End <= start || clip.Position >= end)
                continue;
            if (!clip.IsRangeLoaded(Math.Max(start, clip.Position) - clip.Position, Math.Min(end, clip.End) - clip.Position))
                return false;
        }

        return true;
    }

    public async Task WaitUntilLoadedAsync(long start, long end, CancellationToken token)
    {
        Prioritize(start);
        while (!IsRangeLoaded(start, end))
            await Task.Delay(50, token);
    }

    // ================================================================ modifiche (restituiscono una nuova versione)

    /// <summary>Elimina [start, end) e fa scorrere a sinistra tutto quello che segue.</summary>
    public TimelineLayout Delete(long start, long end)
    {
        (start, end) = Normalize(start, end);
        long removed = end - start;
        if (removed <= 0)
            return this;

        var result = new List<Clip>();
        foreach (var clip in Clips)
        {
            if (clip.End <= start)
                result.Add(clip);
            else if (clip.Position >= end)
                result.Add(clip.WithPosition(clip.Position - removed));
            else
                result.Add(new Clip(Math.Min(clip.Position, start),
                    clip.Slice(0, start - clip.Position).Concat(clip.Slice(end - clip.Position, clip.Length))));
        }

        return new TimelineLayout(result);
    }

    /// <summary>
    /// Inserisce audio continuo in <paramref name="at"/> facendo scorrere a destra quello che segue.
    /// Se <paramref name="at"/> cade in una clip (o al suo bordo) l'audio entra in quella clip,
    /// altrimenti diventa una clip nuova.
    /// </summary>
    public TimelineLayout Insert(long at, IReadOnlyList<Segment> segments)
    {
        long length = segments.Sum(s => s.Length);
        if (length <= 0)
            return this;

        at = Math.Clamp(at, 0, Length);
        int host = -1;
        for (int i = 0; i < Clips.Length && host < 0; i++)
        {
            if (Clips[i].Position <= at && at <= Clips[i].End)
                host = i;
        }

        var result = new List<Clip>();
        for (int i = 0; i < Clips.Length; i++)
        {
            var clip = Clips[i];
            if (i == host)
            {
                long local = at - clip.Position;
                result.Add(new Clip(clip.Position, clip.Slice(0, local).Concat(segments).Concat(clip.Slice(local, clip.Length))));
            }
            else
            {
                result.Add(clip.Position >= at ? clip.WithPosition(clip.Position + length) : clip);
            }
        }

        if (host < 0)
            result.Add(new Clip(at, segments));
        return new TimelineLayout(result);
    }

    /// <summary>Le clip (o pezzi di clip) in [start, end), con posizioni relative a <paramref name="start"/>.</summary>
    public TimelineRegion ExtractRegion(long start, long end)
    {
        (start, end) = Normalize(start, end);
        var clips = new List<Clip>();
        foreach (var clip in Clips)
        {
            long s = Math.Max(start, clip.Position);
            long e = Math.Min(end, clip.End);
            if (e > s)
                clips.Add(new Clip(s - start, clip.Slice(s - clip.Position, e - clip.Position)));
        }

        return new TimelineRegion(clips.ToImmutableArray(), end - start);
    }

    /// <summary>Inserisce una regione estratta, facendo scorrere a destra quello che segue.</summary>
    public TimelineLayout InsertRegion(long at, TimelineRegion region)
    {
        if (region.Length <= 0)
            return this;

        // Audio continuo senza silenzi: si comporta come un incolla normale (entra nella clip ospite).
        if (region.Clips.Length == 1 && region.Clips[0].Position == 0 && region.Clips[0].Length == region.Length)
            return Insert(at, region.Clips[0].Segments);

        at = Math.Clamp(at, 0, Length);
        var result = Split([at]).Clips
            .Select(c => c.Position >= at ? c.WithPosition(c.Position + region.Length) : c)
            .Concat(region.Clips.Select(c => c.WithPosition(c.Position + at)));
        return new TimelineLayout(result);
    }

    /// <summary>
    /// Sposta [start, end) in modo che inizi a <paramref name="newStart"/> nel risultato
    /// (toglie e reinserisce, con scorrimento). Restituisce anche la posizione effettiva.
    /// </summary>
    public (TimelineLayout Layout, long Position) MoveRegion(long start, long end, long newStart)
    {
        (start, end) = Normalize(start, end);
        if (end <= start)
            return (this, start);

        var region = ExtractRegion(start, end);
        var rest = Delete(start, end);
        newStart = Math.Clamp(newStart, 0, rest.Length);
        return newStart == start ? (this, start) : (rest.InsertRegion(newStart, region), newStart);
    }

    /// <summary>Divide in due la clip che contiene ciascun punto (i punti sui bordi o nel silenzio vengono ignorati).</summary>
    public TimelineLayout Split(IEnumerable<long> points)
    {
        var clips = Clips.ToList();
        bool changed = false;
        foreach (long point in points.Distinct())
        {
            int i = clips.FindIndex(c => c.Position < point && point < c.End);
            if (i < 0)
                continue;

            var clip = clips[i];
            long local = point - clip.Position;
            clips[i] = new Clip(clip.Position, clip.Slice(0, local));
            clips.Insert(i + 1, new Clip(point, clip.Slice(local, clip.Length)));
            changed = true;
        }

        return changed ? new TimelineLayout(clips) : this;
    }

    /// <summary>
    /// "Unisci" di Audacity: fonde in una sola clip tutte le clip che toccano [start, end),
    /// riempiendo di silenzio gli spazi tra l'una e l'altra. Senza almeno due clip non fa nulla.
    /// </summary>
    public TimelineLayout Join(long start, long end)
    {
        if (end < start)
            (start, end) = (end, start);

        var joined = Clips.Where(c => c.End > start && c.Position < end).ToList();
        if (joined.Count < 2)
            return this;

        var format = joined[0].Segments[0].Source;
        var silence = SilenceSource.For(format.SampleRate, format.Channels);
        var segments = new List<Segment>();
        long position = joined[0].Position;
        foreach (var clip in joined)
        {
            if (clip.Position > position)
                segments.Add(new Segment(silence, 0, clip.Position - position));
            segments.AddRange(clip.Segments);
            position = clip.End;
        }

        return new TimelineLayout(Clips.Except(joined).Append(new Clip(joined[0].Position, segments)));
    }

    /// <summary>
    /// Sposta una clip il più vicino possibile a <paramref name="desired"/> senza sovrapporla alle altre:
    /// se lì non c'è posto, nel primo spazio libero abbastanza grande (anche oltre un'altra clip).
    /// </summary>
    public (TimelineLayout Layout, long Position) MoveClip(int index, long desired)
    {
        var clip = Clips[index];
        var others = Clips.RemoveAt(index);
        long position = FindFreeSlot(others, clip.Length, Math.Max(0, desired));
        return position == clip.Position ? (this, position) : (new TimelineLayout(others.Add(clip.WithPosition(position))), position);
    }

    /// <summary>
    /// Sposta un bordo della clip: verso l'interno nasconde audio, verso l'esterno recupera quello nascosto
    /// (fino all'inizio/fine della sorgente o alla clip vicina). Restituisce anche la posizione effettiva del bordo.
    /// </summary>
    public (TimelineLayout Layout, long Edge) TrimClip(int index, ClipEdge edge, long desired)
    {
        var clip = Clips[index];
        long previousEnd = index > 0 ? Clips[index - 1].End : 0;
        long nextStart = index + 1 < Clips.Length ? Clips[index + 1].Position : long.MaxValue;

        Clip trimmed;
        long position;
        if (edge == ClipEdge.Start)
        {
            long min = Math.Max(previousEnd, clip.Position - clip.HeadRoom);
            long max = clip.End - MinClipFrames;
            if (max < min)
                return (this, clip.Position);
            position = Math.Clamp(desired, min, max);
            if (position == clip.Position)
                return (this, position);

            if (position > clip.Position)
            {
                trimmed = new Clip(position, clip.Slice(position - clip.Position, clip.Length));
            }
            else
            {
                long extra = clip.Position - position;
                var first = clip.Segments[0];
                trimmed = new Clip(position,
                    clip.Segments.Skip(1).Prepend(first with { Start = first.Start - extra, Length = first.Length + extra }));
            }
        }
        else
        {
            long min = clip.Position + MinClipFrames;
            long max = Math.Min(nextStart, clip.End + clip.TailRoom);
            if (max < min)
                return (this, clip.End);
            position = Math.Clamp(desired, min, max);
            if (position == clip.End)
                return (this, position);

            if (position < clip.End)
            {
                trimmed = new Clip(clip.Position, clip.Slice(0, position - clip.Position));
            }
            else
            {
                var last = clip.Segments[^1];
                trimmed = new Clip(clip.Position,
                    clip.Segments.RemoveAt(clip.Segments.Length - 1).Add(last with { Length = last.Length + (position - clip.End) }));
            }
        }

        return (new TimelineLayout(Clips.SetItem(index, trimmed)), position);
    }

    /// <summary>
    /// Sposta il punto di divisione tra la clip <paramref name="leftIndex"/> e la successiva (che devono essere attaccate):
    /// una si allunga e l'altra si accorcia dello stesso tratto, e l'audio resta dov'è. Il limite è l'audio nascosto
    /// disponibile (dopo una divisione è proprio l'audio dell'altra clip) e la durata minima delle clip.
    /// Restituisce anche la posizione effettiva del punto.
    /// </summary>
    public (TimelineLayout Layout, long Position) MoveSplit(int leftIndex, long desired)
    {
        if (leftIndex < 0 || leftIndex + 1 >= Clips.Length)
            return (this, desired);
        var left = Clips[leftIndex];
        var right = Clips[leftIndex + 1];
        long boundary = left.End;
        if (right.Position != boundary)
            return (this, boundary); // non attaccate: non è un punto di divisione

        long min = Math.Max(left.Position + MinClipFrames, boundary - right.HeadRoom);
        long max = Math.Min(right.End - MinClipFrames, boundary + left.TailRoom);
        if (max < min)
            return (this, boundary);
        long position = Math.Clamp(desired, min, max);
        if (position == boundary)
            return (this, boundary);

        // Prima si accorcia la clip che cede spazio, poi si allunga l'altra (che altrimenti urterebbe la vicina).
        var result = position < boundary
            ? TrimClip(leftIndex, ClipEdge.End, position).Layout.TrimClip(leftIndex + 1, ClipEdge.Start, position).Layout
            : TrimClip(leftIndex + 1, ClipEdge.Start, position).Layout.TrimClip(leftIndex, ClipEdge.End, position).Layout;
        return (result, position);
    }

    // ================================================================

    private (long Start, long End) Normalize(long start, long end)
    {
        if (end < start)
            (start, end) = (end, start);
        return (Math.Clamp(start, 0, Length), Math.Clamp(end, 0, Length));
    }

    private int FirstClipEndingAfter(long frame)
    {
        int i = 0;
        while (i < Clips.Length && Clips[i].End <= frame)
            i++;
        return i;
    }

    private static long FindFreeSlot(ImmutableArray<Clip> others, long length, long desired)
    {
        long best = desired;
        long bestDistance = long.MaxValue;
        long freeStart = 0;
        for (int i = 0; i <= others.Length; i++)
        {
            long freeEnd = i < others.Length ? others[i].Position : long.MaxValue;
            if (freeEnd - freeStart >= length)
            {
                long candidate = Math.Clamp(desired, freeStart, freeEnd - length);
                long distance = Math.Abs(candidate - desired);
                if (distance < bestDistance)
                {
                    best = candidate;
                    bestDistance = distance;
                }
            }

            if (i < others.Length)
                freeStart = Math.Max(freeStart, others[i].End);
        }

        return best;
    }
}
