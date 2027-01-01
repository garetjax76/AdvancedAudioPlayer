using System.IO;
using System.Reflection;
using CdWave.Core.Localization;

namespace CdWave.Player;

/// <summary>Le novità di una versione: titolo e voci dell'elenco (con i **grassetti** e i `nomi` ancora da interpretare).</summary>
public sealed record ReleaseNotes(Version Version, string Title, IReadOnlyList<string> Items)
{
    private const string Folder = "release-notes/";
    private const string Suffix = ".md";

    /// <summary>
    /// Le note di tutte le versioni nella lingua in uso, dalla più recente. Sono gli stessi file delle release di GitHub
    /// (release-notes/v1.2.3.md in italiano, release-notes/en/v1.2.3.md in inglese…), inclusi nel programma alla compilazione:
    /// si leggono anche senza rete. Una lingua che non ha note mostra quelle in inglese.
    /// </summary>
    public static IReadOnlyList<ReleaseNotes> LoadAll() =>
        LoadAll(L.Current.Code) is { Count: > 0 } notes ? notes : LoadAll("en");

    public static IReadOnlyList<ReleaseNotes> LoadAll(string language)
    {
        string prefix = Folder + (language == "it" ? "" : language + "/") + "v";
        var assembly = Assembly.GetExecutingAssembly();
        var result = new List<ReleaseNotes>();
        foreach (string resource in assembly.GetManifestResourceNames())
        {
            string name = resource.Replace('\\', '/');
            if (!name.StartsWith(prefix, StringComparison.Ordinal) || !name.EndsWith(Suffix, StringComparison.Ordinal)
                || !Version.TryParse(name[prefix.Length..^Suffix.Length], out var version))
                continue;

            using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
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
