using CdWave.Core.Cd;

namespace CdWave.Player;

/// <summary>Informazioni sul brano: dai tag del file o dal CD-Text del disco.</summary>
public sealed record MusicTags(
    string? Title,
    string? Artist,
    string? Album,
    string? AlbumArtist = null,
    string? Year = null,
    string? TrackNumber = null,
    string? Genre = null)
{
    public bool IsEmpty => Title is null && Artist is null && Album is null;

    /// <summary>"Artista – Titolo" per la playlist (null se manca il titolo).</summary>
    public string? DisplayTitle => Title is null ? null : Artist is null ? Title : $"{Artist} – {Title}";

    public static MusicTags? FromCdText(CdDrive drive, CdTrack track)
    {
        if (drive.CdText is not { } text)
            return null;
        var entry = text.Get(track.Number);
        var tags = new MusicTags(
            Title: entry?.Title,
            Artist: entry?.Performer ?? text.AlbumPerformer,
            Album: text.AlbumTitle,
            AlbumArtist: text.AlbumPerformer,
            TrackNumber: track.Number.ToString());
        return tags.IsEmpty ? null : tags;
    }
}
