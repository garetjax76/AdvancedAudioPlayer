using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using CdWave.Core.Localization;

namespace CdWave.Player.Playlists;

public enum RepeatMode
{
    /// <summary>Alla fine della playlist si ferma.</summary>
    Off,

    /// <summary>Ripete il brano corrente.</summary>
    One,

    /// <summary>Alla fine della playlist ricomincia dal primo.</summary>
    All,
}

/// <summary>Una voce della playlist: un file oppure una traccia di un CD (unità + numero).</summary>
public sealed class PlaylistItem : INotifyPropertyChanged
{
    private string title;
    private TimeSpan? duration;
    private int number;
    private bool isCurrent;

    private PlaylistItem(string title) => this.title = title;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string? FilePath { get; private set; }

    public char? CdLetter { get; private init; }

    public int CdTrack { get; private init; }

    public bool IsCd => CdLetter is not null;

    public string Key => IsCd ? AudioRef.CdKey(CdLetter!.Value, CdTrack) : FilePath!;

    public string Title
    {
        get => title;
        set => Set(ref title, value);
    }

    public TimeSpan? Duration
    {
        get => duration;
        set
        {
            if (Set(ref duration, value))
                OnChanged(nameof(DurationText));
        }
    }

    public string DurationText => Duration is { } d ? (d.TotalHours >= 1 ? d.ToString(@"h\:mm\:ss") : d.ToString(@"m\:ss")) : "";

    private DateTime? modified;

    /// <summary>Data di ultima modifica del file (null per le tracce CD o finché non è letta).</summary>
    public DateTime? Modified
    {
        get => modified;
        set
        {
            if (Set(ref modified, value))
                OnChanged(nameof(ModifiedText));
        }
    }

    public string ModifiedText => Modified is { } m ? m.ToString("g") : "";

    /// <summary>Posizione (1, 2, …) mostrata nella prima colonna.</summary>
    public int Number
    {
        get => number;
        set => Set(ref number, value);
    }

    /// <summary>È il brano aperto adesso (in grassetto con ▶).</summary>
    public bool IsCurrent
    {
        get => isCurrent;
        set
        {
            if (Set(ref isCurrent, value))
                OnChanged(nameof(Marker));
        }
    }

    public string Marker => IsCurrent ? "▶" : "";

    public static PlaylistItem ForFile(string path, string? title = null, TimeSpan? duration = null) =>
        new(title ?? Path.GetFileNameWithoutExtension(path)) { FilePath = Path.GetFullPath(path), duration = duration };

    public static PlaylistItem ForCd(char letter, int track, string? title = null, TimeSpan? duration = null) =>
        new(title ?? L.T("cd.track", track)) { CdLetter = char.ToUpperInvariant(letter), CdTrack = track, duration = duration };

    public static PlaylistItem FromAudio(AudioRef audio) => audio.IsCd
        ? ForCd(audio.Drive!.Letter, audio.Track!.Number,
            MusicTags.FromCdText(audio.Drive, audio.Track)?.DisplayTitle ?? audio.Title, audio.Track.Duration)
        : ForFile(audio.FilePath!);

    /// <summary>Il file ha cambiato nome o cartella. Il titolo cambia solo se era il nome del file.</summary>
    public void MoveTo(string newPath)
    {
        if (Title == Path.GetFileNameWithoutExtension(FilePath))
            Title = Path.GetFileNameWithoutExtension(newPath);
        FilePath = newPath;
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? property = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        OnChanged(property);
        return true;
    }

    private void OnChanged(string? property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
