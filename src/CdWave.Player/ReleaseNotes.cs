using System.IO;
using System.Reflection;

namespace CdWave.Player;

/// <summary>Le novità di una versione: titolo e voci dell'elenco (con i **grassetti** e i `nomi` ancora da interpretare).</summary>
public sealed record ReleaseNotes(Version Version, string Title, IReadOnlyList<string> Items)
{
    private const string Prefix = "release-notes/v";
    private const string Suffix = ".md";

    /// <summary>
    /// Le note di tutte le versioni, dalla più recente. Sono gli stessi file delle release di GitHub (release-notes/v1.2.3.md),
    /// inclusi nel programma alla compilazione: si leggono anche senza rete.
    /// </summary>
    public static IReadOnlyList<ReleaseNotes> LoadAll()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var result = new List<ReleaseNotes>();
        foreach (string name in assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(Prefix, StringComparison.Ordinal) || !name.EndsWith(Suffix, StringComparison.Ordinal)
                || !Version.TryParse(name[Prefix.Length..^Suffix.Length], out var version))
                continue;

            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            result.Add(Parse(version, reader.ReadToEnd()));
        }

        return result.OrderByDescending(n => n.Version).ToList();
    }

    /// <summary>Tiene titolo ed elenco; il resto (come installare o aggiornare) serve solo sulla pagina della release.</summary>
    private static ReleaseNotes Parse(Version version, string markdown)
    {
        string title = "";
        var items = new List<string>();
        foreach (string line in markdown.Split('\n').Select(l => l.Trim()))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal) && title.Length == 0)
                title = line[3..];
            else if (line.StartsWith("- ", StringComparison.Ordinal))
                items.Add(line[2..]);
        }

        return new ReleaseNotes(version, title, items);
    }
}
