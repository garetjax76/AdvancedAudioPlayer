using System.IO;
using CdWave.Core.Cd;
using CdWave.Core.Localization;

namespace CdWave.Player;

/// <summary>Nomi proposti per file e cartelle, e cosa fare quando un file con quel nome c'è già.</summary>
public static class TrackNames
{
    /// <summary>Cartella proposta per un CD: Musica\Artista - Album (dal CD-Text) oppure Musica\CD audio data.</summary>
    public static string SuggestFolder(CdDrive drive)
    {
        string music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        string name = drive.CdText is { } text && (text.AlbumTitle ?? text.AlbumPerformer) is not null
            ? string.Join(" - ", new[] { text.AlbumPerformer, text.AlbumTitle }.Where(s => !string.IsNullOrWhiteSpace(s)))
            : $"{L.T("cd.audio")} {DateTime.Now:yyyy-MM-dd HH.mm}";
        return Path.Combine(music, Safe(name));
    }

    /// <summary>"01 - Titolo" se c'è il CD-Text, altrimenti "Traccia 01" (senza estensione).</summary>
    public static string ForCdTrack(CdDrive drive, CdTrack track) =>
        Safe(drive.CdText?.Get(track.Number)?.Title is { } title ? $"{track.Number:00} - {title}" : L.T("cd.track", track.Number));

    /// <summary>Toglie i caratteri che Windows non accetta nei nomi.</summary>
    public static string Safe(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.', ' ');
        return clean.Length == 0 ? L.T("cd.audio") : clean;
    }

    /// <summary>
    /// Il primo nome libero con un numero tra parentesi: "Brano.mp3" → "Brano (1).mp3", poi "Brano (2).mp3"…
    /// Da "Brano (1).mp3", se esiste "Brano.mp3", si continua la stessa serie invece di scrivere "Brano (1) (1).mp3".
    /// </summary>
    public static string Numbered(string path, Func<string, bool> exists)
    {
        string folder = Path.GetDirectoryName(path) ?? "", extension = Path.GetExtension(path), name = Path.GetFileNameWithoutExtension(path);
        int open = name.LastIndexOf(" (", StringComparison.Ordinal);
        if (open > 0 && name[^1] == ')' && int.TryParse(name.AsSpan(open + 2, name.Length - open - 3), out _)
            && exists(Path.Combine(folder, name[..open] + extension)))
            name = name[..open];

        for (int n = 1; ; n++)
        {
            string candidate = Path.Combine(folder, $"{name} ({n}){extension}");
            if (!exists(candidate))
                return candidate;
        }
    }

    /// <summary>
    /// I percorsi in cui salvare più brani insieme. Due brani dello stesso gruppo non finiscono mai sullo stesso file;
    /// con <paramref name="overwrite"/> si sovrascrivono solo i file che c'erano già.
    /// </summary>
    public static List<string> Plan(IEnumerable<string> wanted, bool overwrite, Func<string, bool> exists)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (string path in wanted)
        {
            string target = taken.Contains(path) || (!overwrite && exists(path))
                ? Numbered(path, p => taken.Contains(p) || exists(p))
                : path;
            taken.Add(target);
            result.Add(target);
        }

        return result;
    }
}
