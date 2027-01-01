using System.Globalization;
using System.IO;
using System.Text;

namespace CdWave.Player.Playlists;

/// <summary>
/// Playlist in formato M3U8 (UTF-8), leggibile anche da VLC, foobar2000, Winamp… per i file.
/// Le tracce CD sono scritte come "cdda://E:/3" (unità E:, traccia 3): le capisce solo AAP.
/// <para>
/// Una playlist si può portare su un altro PC insieme ai suoi brani: se un file non è dove dice la playlist,
/// lo si cerca accanto a lei e nei posti corrispondenti di questo PC (vedi <see cref="Locate"/>).
/// </para>
/// </summary>
public static class M3u
{
    public static readonly IReadOnlyList<string> Extensions = [".m3u8", ".m3u"];

    private const string CdPrefix = "cdda://";

    /// <summary>I file .m3u dei programmi vecchi sono spesso nella codifica di Windows, non in UTF-8.</summary>
    private static readonly Encoding Ansi = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    public static bool IsPlaylist(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static void Save(string path, IEnumerable<PlaylistItem> items)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
        var text = new StringBuilder("#EXTM3U\n");
        foreach (var item in items)
        {
            int seconds = item.Duration is { } d ? (int)Math.Round(d.TotalSeconds) : -1;
            text.Append(CultureInfo.InvariantCulture, $"#EXTINF:{seconds},{item.Title}\n");
            text.Append(item.IsCd ? $"{CdPrefix}{item.CdLetter}:/{item.CdTrack}" : Relative(folder, item.FilePath!)).Append('\n');
        }

        File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
    }

    /// <summary>Legge una playlist. Controlla che i file esistano, quindi può essere lenta (rete): meglio in background.</summary>
    public static List<PlaylistItem> Load(string path) => Parse(ReadText(path), Path.GetDirectoryName(Path.GetFullPath(path)) ?? "",
        File.Exists, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.CDRom).Select(d => d.Name[0]).ToList());

    /// <param name="folder">La cartella della playlist.</param>
    /// <param name="userProfile">La cartella dell'utente su questo PC (es. C:\Users\carlo).</param>
    /// <param name="cdDrives">I lettori CD di questo PC.</param>
    public static List<PlaylistItem> Parse(string text, string folder, Func<string, bool> exists, string userProfile, IReadOnlyList<char> cdDrives)
    {
        var items = new List<PlaylistItem>();
        string? title = null;
        TimeSpan? duration = null;

        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0)
                continue;
            if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                string info = line["#EXTINF:".Length..];
                int comma = info.IndexOf(',');
                if (comma >= 0)
                {
                    if (int.TryParse(info[..comma].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int seconds) && seconds >= 0)
                        duration = TimeSpan.FromSeconds(seconds);
                    title = info[(comma + 1)..].Trim();
                }

                continue;
            }

            if (line.StartsWith('#'))
                continue;

            if (line.StartsWith(CdPrefix, StringComparison.OrdinalIgnoreCase))
            {
                // cdda://E:/3
                string rest = line[CdPrefix.Length..];
                int slash = rest.LastIndexOf('/');
                if (rest.Length > 0 && char.IsAsciiLetter(rest[0]) && slash > 0 && int.TryParse(rest[(slash + 1)..], out int track))
                {
                    char letter = char.ToUpperInvariant(rest[0]);
                    if (!cdDrives.Contains(letter) && cdDrives.Count > 0)
                        letter = cdDrives[0]; // su questo PC il lettore ha un'altra lettera
                    items.Add(PlaylistItem.ForCd(letter, track, title, duration));
                }
            }
            else if (FilePath(line, folder) is { } file)
            {
                items.Add(PlaylistItem.ForFile(Locate(file, folder, exists, userProfile), string.IsNullOrWhiteSpace(title) ? null : title, duration));
            }

            title = null;
            duration = null;
        }

        return items;
    }

    /// <summary>
    /// Dov'è il file su questo PC. Se non è dove dice la playlist si prova, nell'ordine: lo stesso percorso sull'unità della playlist
    /// (una chiavetta a cui Windows ha dato un'altra lettera), la stessa cartella dell'utente di qui, e accanto alla playlist
    /// (con le ultime cartelle del percorso, poi solo il nome). Se non si trova resta il percorso originale.
    /// </summary>
    private static string Locate(string file, string folder, Func<string, bool> exists, string userProfile)
    {
        if (exists(file))
            return file;

        string[] parts = file[(Path.GetPathRoot(file)?.Length ?? 0)..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var candidates = new List<string>();
        if (Path.GetPathRoot(folder) is { Length: > 0 } root)
            candidates.Add(Path.Combine([root, .. parts]));
        if (parts.Length > 2 && parts[0].Equals("Users", StringComparison.OrdinalIgnoreCase))
            candidates.Add(Path.Combine([userProfile, .. parts[2..]]));
        for (int i = 0; i < parts.Length; i++)
            candidates.Add(Path.Combine([folder, .. parts[i..]]));
        return candidates.FirstOrDefault(exists) ?? file;
    }

    /// <summary>Il percorso completo scritto in una riga, o null se non è un file (es. una radio su Internet).</summary>
    private static string? FilePath(string line, string folder)
    {
        try
        {
            if (line.Contains("://", StringComparison.Ordinal))
                return Uri.TryCreate(line, UriKind.Absolute, out var uri) && uri.IsFile ? uri.LocalPath : null;
            return Path.GetFullPath(line, folder);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string ReadText(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Ansi.GetString(bytes);
        }
    }

    private static string Relative(string folder, string file)
    {
        try
        {
            string relative = Path.GetRelativePath(folder, file);
            return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? file : relative;
        }
        catch (Exception)
        {
            return file;
        }
    }
}
