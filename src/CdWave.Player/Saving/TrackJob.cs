using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using CdWave.Core.Cd;
using CdWave.Core.Localization;
using CdWave.Player.Playlists;

namespace CdWave.Player;

/// <summary>Un brano da salvare in un altro formato, con la sua spunta: una traccia CD oppure un file.</summary>
public sealed class TrackJob : INotifyPropertyChanged
{
    private bool isChecked = true;

    public event PropertyChangedEventHandler? PropertyChanged;

    public required int Number { get; init; }

    public required string Title { get; init; }

    /// <summary>Seconda colonna: l'artista per un CD, il nome del file per la playlist.</summary>
    public string Detail { get; init; } = "";

    public TimeSpan? Duration { get; init; }

    /// <summary>Nome del file da scrivere, senza estensione.</summary>
    public required string FileName { get; init; }

    public string? SourcePath { get; init; }

    public CdDrive? Drive { get; init; }

    public CdTrack? Track { get; init; }

    public bool IsCd => Track is not null;

    /// <summary>False se il file non c'è più, o il CD non è nel lettore: si vede ma non si può scegliere.</summary>
    public bool IsAvailable { get; init; } = true;

    public string DurationText => Duration is { } d ? (d.TotalHours >= 1 ? d.ToString(@"h\:mm\:ss") : d.ToString(@"m\:ss")) : "";

    public bool IsChecked
    {
        get => isChecked && IsAvailable;
        set
        {
            if (isChecked == value)
                return;
            isChecked = value;
            OnChanged();
        }
    }

    public static TrackJob FromCd(CdDrive drive, CdTrack track) => new()
    {
        Number = track.Number,
        Title = drive.CdText?.Get(track.Number)?.Title ?? L.T("cd.track", track.Number),
        Detail = drive.CdText?.Get(track.Number)?.Performer ?? "",
        Duration = track.Duration,
        FileName = TrackNames.ForCdTrack(drive, track),
        Drive = drive,
        Track = track,
    };

    /// <summary>Una voce della playlist; <paramref name="drive"/> è il lettore con il suo CD, se c'è.</summary>
    public static TrackJob FromPlaylist(PlaylistItem item, CdDrive? drive)
    {
        if (!item.IsCd)
        {
            bool exists = File.Exists(item.FilePath);
            return new TrackJob
            {
                Number = item.Number,
                Title = item.Title,
                Detail = exists ? Path.GetFileName(item.FilePath!) : L.T("status.fileNotFound", Path.GetFileName(item.FilePath!)),
                Duration = item.Duration,
                FileName = Path.GetFileNameWithoutExtension(item.FilePath!),
                SourcePath = item.FilePath,
                IsAvailable = exists,
            };
        }

        var track = drive?.Tracks.FirstOrDefault(t => t.Number == item.CdTrack && t.IsAudio);
        return new TrackJob
        {
            Number = item.Number,
            Title = item.Title,
            Detail = track is null ? L.T("cd.none") : $"{L.T("cd.audio")} {item.CdLetter}:",
            Duration = item.Duration,
            FileName = track is null ? "" : TrackNames.ForCdTrack(drive!, track),
            Drive = drive,
            Track = track,
            IsAvailable = track is not null,
        };
    }

    private void OnChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
