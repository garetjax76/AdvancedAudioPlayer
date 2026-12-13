using System.IO;
using CdWave.Core.Cd;

namespace CdWave.Player;

/// <summary>Formati audio che AAP sa aprire.</summary>
public static class AudioFiles
{
    public static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".wav", ".mp3", ".flac", ".aif", ".aiff", ".m4a", ".aac", ".wma",
    };

    public static bool IsSupported(string path) => Extensions.Contains(Path.GetExtension(path));

    public static string DialogFilter =>
        "File audio|" + string.Join(";", Extensions.Select(e => "*" + e)) + "|Tutti i file|*.*";
}

/// <summary>Un brano da aprire: un file oppure una traccia di un CD.</summary>
public sealed record AudioRef(string Key, string Title, string? FilePath, CdDrive? Drive, CdTrack? Track)
{
    public bool IsCd => Track is not null;

    public static AudioRef FromFile(string path) =>
        new(Path.GetFullPath(path), Path.GetFileNameWithoutExtension(path), Path.GetFullPath(path), null, null);

    public static AudioRef FromCd(CdDrive drive, CdTrack track) =>
        new(CdKey(drive.Letter, track.Number),
            MusicTags.FromCdText(drive, track)?.Title is { } title ? $"{track.Number:00} · {title}" : $"Traccia {track.Number:00}",
            null, drive, track);

    public static string CdKey(char letter, int trackNumber) => $"cd:{char.ToUpperInvariant(letter)}:{trackNumber}";
}
