using System.Globalization;
using System.IO;
using System.Text;

namespace CdWave.Player.Playlists;

/// <summary>
/// Playlist in formato M3U8 (UTF-8), leggibile anche da VLC, foobar2000, Winamp… per i file.
/// Le tracce CD sono scritte come "cdda://E:/3" (unità E:, traccia 3): le capisce solo AAP.
/// </summary>
public static class M3u
{
    private const string CdPrefix = "cdda://";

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

    public static List<PlaylistItem> Load(string path)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
        var items = new List<PlaylistItem>();
        string? title = null;
        TimeSpan? duration = null;

        foreach (string raw in File.ReadAllLines(path))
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
                if (rest.Length > 0 && char.IsLetter(rest[0]) && slash > 0 && int.TryParse(rest[(slash + 1)..], out int track))
                    items.Add(PlaylistItem.ForCd(rest[0], track, title, duration));
            }
            else
            {
                string file = Path.IsPathRooted(line) ? line : Path.GetFullPath(Path.Combine(folder, line));
                items.Add(PlaylistItem.ForFile(file, string.IsNullOrWhiteSpace(title) ? null : title, duration));
            }

            title = null;
            duration = null;
        }

        return items;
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
