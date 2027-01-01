using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CdWave.Core.Localization;

/// <summary>Cosa non va in un file della cartella delle lingue. Il resto del file, se si legge, vale lo stesso.</summary>
/// <param name="File">Il percorso del file.</param>
/// <param name="Line">La riga con l'errore di scrittura, o 0. Se c'è, il file non si usa.</param>
/// <param name="Keys">I testi che mancano o hanno i segnaposto sbagliati: si vedono in inglese. Vuoto e riga 0: non è il nome di una lingua.</param>
public sealed record LanguageProblem(string File, int Line, IReadOnlyList<string> Keys);

/// <summary>
/// Le lingue da dove vengono: quelle incluse nel programma (languages/*.json alla compilazione) e, sopra, i file della cartella
/// dell'utente. Un file sbagliato non deve mai fermare il programma: si usa quello che si può, e si dice cosa non va.
/// </summary>
public static partial class LanguageFiles
{
    private const string Prefix = "languages/";
    private const string Suffix = ".json";

    private static readonly JsonSerializerOptions Options = new() { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>Le lingue incluse nel programma.</summary>
    public static IReadOnlyList<Language> BuiltIn { get; } = Assembly.GetExecutingAssembly().GetManifestResourceNames()
        .Where(n => n.StartsWith(Prefix, StringComparison.Ordinal))
        .Select(n => Create(n[Prefix.Length..^Suffix.Length], Parse(Resource(n))))
        .ToList();

    /// <summary>Il modello da tradurre: i testi inglesi di questa versione.</summary>
    public static string Template => Resource($"{Prefix}en{Suffix}");

    /// <summary>
    /// Le lingue incluse più quelle della cartella. Un file con il codice di una lingua inclusa ne corregge i testi che contiene.
    /// I file che iniziano con "_" (il modello) non contano.
    /// </summary>
    public static (IReadOnlyList<Language> Languages, IReadOnlyList<LanguageProblem> Problems) Load(string? folder)
    {
        var languages = BuiltIn.ToList();
        var problems = new List<LanguageProblem>();
        var english = BuiltIn.Single(l => l.Code == "en").Texts;

        foreach (string file in Files(folder))
        {
            string code = Path.GetFileNameWithoutExtension(file);
            if (!CodePattern().IsMatch(code))
            {
                problems.Add(new LanguageProblem(file, 0, []));
                continue;
            }

            Dictionary<string, string> texts;
            try
            {
                texts = Parse(File.ReadAllText(file));
            }
            catch (JsonException ex)
            {
                problems.Add(new LanguageProblem(file, (int)(ex.LineNumber ?? 0) + 1, []));
                continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue; // lo sta scrivendo un altro programma: si rilegge la prossima volta
            }

            var wrong = texts.Where(t => !IsValid(t.Key, t.Value, english)).Select(t => t.Key).ToList();
            wrong.ForEach(key => texts.Remove(key));

            int included = languages.FindIndex(l => l.Code.Equals(code, StringComparison.OrdinalIgnoreCase));
            if (included >= 0)
            {
                code = languages[included].Code;
                foreach (var (key, text) in languages[included].Texts)
                    texts.TryAdd(key, text);
            }

            var toFix = wrong.Concat(Required(code, english).Where(k => !texts.ContainsKey(k))).Distinct().ToList();
            if (toFix.Count > 0)
                problems.Add(new LanguageProblem(file, 0, toFix));
            if (included >= 0)
                languages[included] = Create(code, texts);
            else
                languages.Add(Create(code, texts));
        }

        return (languages.OrderBy(l => l.Name, StringComparer.CurrentCulture).ToList(), problems);
    }

    private static IEnumerable<string> Files(string? folder)
    {
        try
        {
            return folder is null || !Directory.Exists(folder)
                ? []
                : Directory.GetFiles(folder, "*" + Suffix).Where(f => !Path.GetFileName(f).StartsWith('_')).Order(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Le chiavi che servono in una lingua: quelle dell'inglese, con le forme del plurale di questa lingua.</summary>
    private static IEnumerable<string> Required(string code, IReadOnlyDictionary<string, string> english)
    {
        foreach (string key in english.Keys)
        {
            if (PluralBase(key, english) is not { } plural)
                yield return key;
            else if (key.EndsWith(".other", StringComparison.Ordinal))
            {
                foreach (string form in Enumerable.Range(0, 201).Select(n => L.PluralForm(code, n)).Append("other").Distinct())
                    yield return $"{plural}.{form}";
            }
        }
    }

    /// <summary>
    /// Un testo si può usare se ha gli stessi segnaposto dell'inglese e si lascia comporre: uno sbagliato farebbe fermare il programma
    /// proprio mentre lo mostra. Nei plurali il numero può mancare ("un brano"). Le chiavi che l'inglese non ha non danno fastidio.
    /// </summary>
    private static bool IsValid(string key, string? text, IReadOnlyDictionary<string, string> english)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;
        string? plural = PluralBase(key, english);
        if ((plural is null ? english.GetValueOrDefault(key) : english[plural + ".other"]) is not { } reference)
            return true;

        var expected = L.Placeholders(reference).ToList();
        var found = L.Placeholders(text).ToList();
        if (plural is not null && !key.EndsWith(".other", StringComparison.Ordinal) ? found.Except(expected).Any() : !expected.SequenceEqual(found))
            return false;
        try
        {
            _ = string.Format(text, [.. Enumerable.Repeat<object>(0, 10)]);
            return true;
        }
        catch (FormatException)
        {
            return false; // una parentesi graffa di troppo
        }
    }

    /// <summary>"queue.tracks" per "queue.tracks.one", se è un testo che cambia con la quantità; altrimenti null.</summary>
    private static string? PluralBase(string key, IReadOnlyDictionary<string, string> english)
    {
        int dot = key.LastIndexOf('.');
        return dot > 0 && key[dot..] is ".one" or ".few" or ".many" or ".other" && english.ContainsKey(key[..dot] + ".other") ? key[..dot] : null;
    }

    private static Language Create(string code, IReadOnlyDictionary<string, string> texts) => new(code, texts.GetValueOrDefault("language.name", code), texts);

    private static Dictionary<string, string> Parse(string json) => JsonSerializer.Deserialize<Dictionary<string, string>>(json, Options) ?? [];

    private static string Resource(string name)
    {
        using var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(name)!);
        return reader.ReadToEnd();
    }

    /// <summary>"fr", "pt-BR", "zh-Hant": i nomi con cui Windows chiama le lingue.</summary>
    [GeneratedRegex("^[a-z]{2,3}(-[a-z0-9]{2,8})*$", RegexOptions.IgnoreCase)]
    private static partial Regex CodePattern();
}
