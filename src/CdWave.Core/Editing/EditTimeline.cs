using CdWave.Core.Audio;
using CdWave.Core.Localization;

namespace CdWave.Core.Editing;

/// <summary>
/// Montaggio non distruttivo di un brano. All'inizio è una sola clip (la sorgente intera);
/// tagliare, incollare, dividere, spostare e accorciare le clip creano una nuova
/// <see cref="TimelineLayout"/> che punta agli stessi dati, senza copiare audio.
/// Annulla/ripeti = tornare alla layout precedente.
/// </summary>
/// <remarks>Va usata dal thread della UI; il thread audio legge solo <see cref="Layout"/>.</remarks>
public sealed class EditTimeline
{
    private readonly Stack<TimelineLayout> undo = new();
    private readonly Stack<TimelineLayout> redo = new();
    private TimelineLayout layout;
    private TimelineLayout saved;
    private int editVersion;

    public EditTimeline(IAudioSource source)
    {
        Original = source;
        SampleRate = source.SampleRate;
        Channels = source.Channels;
        layout = saved = TimelineLayout.FromSource(source);
    }

    public IAudioSource Original { get; }

    public int SampleRate { get; }

    public int Channels { get; }

    public TimelineLayout Layout => Volatile.Read(ref layout);

    public long FrameCount => Layout.Length;

    public bool CanUndo => undo.Count > 0;

    public bool CanRedo => redo.Count > 0;

    /// <summary>True se la versione attuale non è quella originale o quella esportata per ultima.</summary>
    public bool IsModified => Layout != saved;

    /// <summary>Cambia a ogni modifica e mentre i picchi si caricano: la vista ridisegna quando cambia.</summary>
    public int Version => unchecked(Volatile.Read(ref editVersion) * 1_000_003 + Layout.PeakVersion);

    public bool IsCompatible(IAudioSource clip) => clip.SampleRate == SampleRate && clip.Channels == Channels;

    // ------------------------------------------------------------------ modifiche

    public void Delete(long start, long end) => Apply(Layout.Delete(start, end));

    public void Insert(long at, IReadOnlyList<Segment> clip) => Apply(Layout.Insert(at, clip));

    /// <summary>Incolla sostituendo la selezione (un solo passo di annulla).</summary>
    public void Replace(long start, long end, IReadOnlyList<Segment> clip) =>
        Apply(Layout.Delete(start, end).Insert(Math.Min(start, end), clip));

    /// <summary>Sposta la selezione [start, end) in modo che inizi a <paramref name="newStart"/>.</summary>
    public long Move(long start, long end, long newStart)
    {
        var (next, position) = Layout.MoveRegion(start, end, newStart);
        Apply(next);
        return position;
    }

    /// <summary>Divide le clip nei punti dati (come "Dividi" di Audacity). False se non c'era niente da dividere.</summary>
    public bool Split(params long[] points)
    {
        var current = Layout;
        var next = current.Split(points);
        if (next == current)
            return false;
        Apply(next);
        return true;
    }

    /// <summary>Unisce le clip che toccano [start, end) (come "Unisci" di Audacity). False se non c'era niente da unire.</summary>
    public bool Join(long start, long end)
    {
        var current = Layout;
        var next = current.Join(start, end);
        if (next == current)
            return false;
        Apply(next);
        return true;
    }

    public long MoveClip(int index, long position)
    {
        var (next, actual) = Layout.MoveClip(index, position);
        Apply(next);
        return actual;
    }

    public long TrimClip(int index, ClipEdge edge, long position)
    {
        var (next, actual) = Layout.TrimClip(index, edge, position);
        Apply(next);
        return actual;
    }

    /// <summary>
    /// Applica una versione calcolata altrove (es. l'anteprima di un trascinamento nella vista).
    /// Deve derivare dalla versione attuale: se nel frattempo è cambiata viene ignorata.
    /// </summary>
    public bool Commit(TimelineLayout basedOn, TimelineLayout next)
    {
        if (basedOn != Layout)
            return false;
        Apply(next);
        return true;
    }

    public bool Undo()
    {
        if (!undo.TryPop(out var previous))
            return false;
        redo.Push(Layout);
        Set(previous);
        return true;
    }

    public bool Redo()
    {
        if (!redo.TryPop(out var next))
            return false;
        undo.Push(Layout);
        Set(next);
        return true;
    }

    /// <summary>Segna <paramref name="exported"/> come versione salvata (dopo un export riuscito).</summary>
    public void MarkSaved(TimelineLayout exported) => saved = exported;

    // ------------------------------------------------------------------ appunti

    /// <summary>
    /// Copia [start, end) in memoria (il silenzio tra le clip diventa silenzio vero).
    /// I dati devono essere già caricati (vedi <see cref="TimelineLayout.WaitUntilLoadedAsync"/>).
    /// </summary>
    public MemoryAudioSource Render(long start, long end)
    {
        var l = Layout;
        if (end < start)
            (start, end) = (end, start);
        start = Math.Clamp(start, 0, l.Length);
        end = Math.Clamp(end, 0, l.Length);

        var data = new float[(end - start) * Channels];
        int got = l.Read(start, data, Channels);
        if (got < end - start)
            throw new InvalidOperationException(L.T("error.selectionNotLoaded"));
        return new MemoryAudioSource(data, SampleRate, Channels);
    }

    // ------------------------------------------------------------------

    private void Apply(TimelineLayout next)
    {
        if (next == Layout)
            return;
        undo.Push(Layout);
        redo.Clear();
        Set(next);
    }

    private void Set(TimelineLayout next)
    {
        Volatile.Write(ref layout, next);
        Interlocked.Increment(ref editVersion);
    }
}
