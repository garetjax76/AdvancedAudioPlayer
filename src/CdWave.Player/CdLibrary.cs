using CdWave.Core.Cd;

namespace CdWave.Player;

/// <summary>
/// Lettori CD e tracce in memoria, condivisi da albero, playlist, riproduzione e ripping.
/// <list type="bullet">
/// <item>Ogni traccia letta resta in memoria (entro un limite proporzionato alla RAM): riascoltarla è immediato.</item>
/// <item>Il lettore legge una traccia alla volta: prima quella che si ascolta, poi le richieste del ripping,
/// poi il precaricamento delle prossime (in ordine di playlist, poi di disco).</item>
/// </list>
/// Va usata dal thread della UI (<see cref="OpenDrive"/> anche in background).
/// </summary>
public sealed class CdLibrary : IDisposable
{
    private readonly object sync = new();
    private readonly Dictionary<char, CdDrive> drives = new();
    private readonly List<CdDrive> retired = new();          // istanze vecchie: possono servire ancora a cache aperte
    private readonly Dictionary<string, Entry> caches = new();
    private readonly List<string> requested = new();          // richieste esplicite (ripping), in ordine
    private long clock;

    /// <summary>Come si apre un lettore (nelle prove, un disco finto).</summary>
    internal Func<char, CdDrive> Opener { get; set; } = CdDrive.Open;

    private CdTrackCache? active;

    public CdLibrary()
    {
        long available = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        BudgetBytes = Math.Clamp(available / 4, 300L << 20, 1200L << 20);
    }

    /// <summary>Memoria massima per le tracce CD (un CD intero sono ~700–800 MB).</summary>
    public long BudgetBytes { get; }

    public long UsedBytes => caches.Values.Sum(e => e.Cache.Length);

    /// <summary>Quante tracce sono già tutte in memoria.</summary>
    public int CompleteCount => caches.Values.Count(e => e.Cache.IsComplete);

    public static string KeyFor(char letter, CdTrack track) => $"{letter}:{track.StartLba}:{track.SectorCount}";

    /// <summary>Apre il lettore e rilegge la TOC (il disco può essere cambiato). Si può chiamare in background.</summary>
    public CdDrive OpenDrive(char letter)
    {
        var drive = Opener(letter);
        lock (sync)
        {
            if (drives.Remove(char.ToUpperInvariant(letter), out var old))
                retired.Add(old);
            drives[drive.Letter] = drive;
        }

        return drive;
    }

    /// <summary>Il lettore se è già aperto (senza toccare il disco: non blocca mai).</summary>
    public CdDrive? TryGetOpenDrive(char letter)
    {
        lock (sync)
            return drives.GetValueOrDefault(char.ToUpperInvariant(letter));
    }

    /// <summary>Il lettore già aperto, oppure lo apre. Null se non c'è un CD audio.</summary>
    public CdDrive? GetDrive(char letter)
    {
        lock (sync)
        {
            if (drives.TryGetValue(char.ToUpperInvariant(letter), out var drive))
                return drive;
        }

        try
        {
            return OpenDrive(letter);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public bool IsComplete(CdDrive drive, CdTrack track) =>
        caches.TryGetValue(KeyFor(drive.Letter, track), out var entry) && entry.Cache.IsComplete;

    /// <summary>La traccia da ascoltare: la sua lettura ha la precedenza su tutto il resto.</summary>
    public CdTrackCache Acquire(CdDrive drive, CdTrack track)
    {
        var entry = GetOrCreate(drive, track);
        active = entry.Cache;
        foreach (var other in caches.Values)
        {
            if (other.Cache != active && !other.Cache.IsComplete)
                other.Cache.Suspend();
        }

        active.Resume();
        active.Start();
        EnforceBudget();
        return active;
    }

    /// <summary>Non si ascolta più nessuna traccia CD: il lettore è libero per ripping e precaricamento.</summary>
    public void Release(CdTrackCache cache)
    {
        if (active == cache)
            active = null;
    }

    /// <summary>
    /// Richiede la lettura di una traccia (ripping). Resta in memoria finché non si chiama <see cref="Unpin"/>.
    /// </summary>
    public CdTrackCache Request(CdDrive drive, CdTrack track)
    {
        var entry = GetOrCreate(drive, track);
        entry.Pins++;
        string key = KeyFor(drive.Letter, track);
        if (!requested.Contains(key))
            requested.Add(key);
        return entry.Cache;
    }

    public void Unpin(CdDrive drive, CdTrack track)
    {
        string key = KeyFor(drive.Letter, track);
        if (caches.TryGetValue(key, out var entry))
            entry.Pins = Math.Max(0, entry.Pins - 1);
        requested.Remove(key);
        EnforceBudget();
    }

    /// <summary>
    /// Da chiamare spesso (timer della UI). Se il lettore è libero fa partire la prossima lettura:
    /// richieste del ripping, poi i <paramref name="preload"/> (prossime tracce), finché c'è memoria.
    /// </summary>
    public void Pump(IEnumerable<(CdDrive Drive, CdTrack Track)> preload)
    {
        if (active is { IsComplete: false, Error: null })
        {
            // la traccia che si ascolta usa il lettore: le altre aspettano
            foreach (var entry in caches.Values)
            {
                if (entry.Cache != active && !entry.Cache.IsComplete)
                    entry.Cache.Suspend();
            }

            return;
        }

        // Una lettura per volta: se ce n'è già una in corso, la si lascia finire.
        if (caches.Values.Any(e => e.Cache.IsStarted && !e.Cache.IsSuspended && !e.Cache.IsComplete && e.Cache.Error is null))
            return;

        foreach (string key in requested)
        {
            if (caches.TryGetValue(key, out var entry) && !entry.Cache.IsComplete && entry.Cache.Error is null)
            {
                entry.Cache.Resume();
                entry.Cache.Start();
                return;
            }
        }

        foreach (var (drive, track) in preload)
        {
            if (!track.IsAudio)
                continue;
            string key = KeyFor(drive.Letter, track);
            if (caches.TryGetValue(key, out var existing))
            {
                if (existing.Cache.IsComplete || existing.Cache.Error is not null)
                    continue;
                existing.Cache.Resume();
                existing.Cache.Start();
                return;
            }

            if (!MakeRoom(track.ByteLength))
                return; // memoria piena: il precaricamento si ferma qui
            var created = GetOrCreate(drive, track);
            created.Cache.Start();
            return;
        }
    }

    private Entry GetOrCreate(CdDrive drive, CdTrack track)
    {
        string key = KeyFor(drive.Letter, track);
        if (!caches.TryGetValue(key, out var entry))
        {
            entry = new Entry(new CdTrackCache(drive, track));
            caches[key] = entry;
        }

        entry.LastUsed = ++clock;
        return entry;
    }

    private void EnforceBudget() => MakeRoom(0);

    /// <summary>Libera le tracce usate meno di recente (mai quella in ascolto né quelle richieste) finché c'è posto.</summary>
    private bool MakeRoom(long extra)
    {
        while (UsedBytes + extra > BudgetBytes)
        {
            var victim = caches
                .Where(kv => kv.Value.Cache != active && kv.Value.Pins == 0)
                .OrderBy(kv => kv.Value.LastUsed)
                .FirstOrDefault();
            if (victim.Value is null)
                return false;
            victim.Value.Cache.Dispose();
            caches.Remove(victim.Key);
        }

        return true;
    }

    public void Dispose()
    {
        foreach (var entry in caches.Values)
            entry.Cache.Dispose();
        caches.Clear();
        lock (sync)
        {
            foreach (var drive in drives.Values.Concat(retired))
                drive.Dispose();
            drives.Clear();
            retired.Clear();
        }
    }

    private sealed class Entry(CdTrackCache cache)
    {
        public CdTrackCache Cache { get; } = cache;

        public long LastUsed { get; set; }

        public int Pins { get; set; }
    }
}
