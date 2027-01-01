using System.Globalization;
using System.Text.RegularExpressions;

namespace CdWave.Core.Localization;

/// <summary>Una lingua del programma: il suo file languages/&lt;codice&gt;.json.</summary>
/// <param name="Code">Codice della lingua, es. "it", "en", "pt-BR": è il nome del file.</param>
/// <param name="Name">Come si chiama nella lingua stessa, es. "Italiano" (voce "language.name" del file).</param>
/// <param name="Texts">Chiave → testo.</param>
public sealed record Language(string Code, string Name, IReadOnlyDictionary<string, string> Texts);

/// <summary>
/// I testi del programma, nella lingua scelta. Stanno tutti in file .json, uno per lingua: quelli di languages/ sono inclusi alla
/// compilazione, altri si leggono mentre il programma gira da una cartella dell'utente (vedi languages/README.md e LanguageFiles).
/// Un testo che manca si prende dall'inglese, poi dall'italiano.
/// </summary>
public static partial class L
{
    private static (IReadOnlyList<Language> Languages, IReadOnlyList<LanguageProblem> Problems) all = LanguageFiles.Load(null);
    private static Language? current;

    /// <summary>Le lingue disponibili, in ordine alfabetico di nome.</summary>
    public static IReadOnlyList<Language> Available => all.Languages;

    /// <summary>Cosa non va nei file della cartella delle lingue.</summary>
    public static IReadOnlyList<LanguageProblem> Problems => all.Problems;

    /// <summary>La lingua in uso: se nessuno l'ha scelta, quella di Windows.</summary>
    public static Language Current => current ??= Match(CultureInfo.CurrentUICulture);

    /// <summary>Sceglie la lingua; null (o un codice sconosciuto) = quella di Windows.</summary>
    public static void Use(string? code) => current = Choose(code);

    /// <summary>
    /// Rilegge i file della cartella delle lingue (può non esserci). I testi in uso cambiano solo con <see cref="Use"/>.
    /// </summary>
    public static void ReadFolder(string folder) => all = LanguageFiles.Load(folder);

    /// <summary>Scegliere questa lingua cambierebbe qualche testo? Anche la stessa, se il suo file è stato modificato.</summary>
    public static bool WouldChange(string? code)
    {
        var next = Choose(code);
        return next.Code != Current.Code || next.Texts.Count != Current.Texts.Count || next.Texts.Except(Current.Texts).Any();
    }

    /// <summary>La lingua più vicina: "pt-BR", poi "pt", altrimenti l'inglese.</summary>
    public static Language Match(CultureInfo culture)
    {
        for (var c = culture; c.Name.Length > 0; c = c.Parent)
        {
            if (Available.FirstOrDefault(l => l.Code.Equals(c.Name, StringComparison.OrdinalIgnoreCase)) is { } found)
                return found;
        }

        return ByCode("en") ?? Available[0];
    }

    /// <summary>Il testo con questa chiave.</summary>
    public static string T(string key) => Find(key) ?? key;

    /// <summary>Il testo con questa chiave, con {0}, {1}… sostituiti.</summary>
    public static string T(string key, params object?[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);

    /// <summary>
    /// Un testo che cambia con la quantità: chiave + ".one", ".few", ".many" o ".other" secondo le regole della lingua.
    /// {0} è la quantità, {1}… gli altri valori.
    /// </summary>
    public static string N(string key, long count, params object?[] args)
    {
        string text = Find($"{key}.{PluralForm(Current.Code, count)}") ?? Find($"{key}.other") ?? key;
        return string.Format(CultureInfo.CurrentCulture, text, [count, .. args]);
    }

    /// <summary>Le forme del plurale secondo Unicode (CLDR), per i numeri interi.</summary>
    public static string PluralForm(string code, long n)
    {
        long ten = n % 10, hundred = n % 100;
        switch (code.Split('-')[0].ToLowerInvariant())
        {
            case "ja" or "zh" or "ko" or "th" or "vi" or "id":
                return "other";
            case "fr" or "pt":
                return n is 0 or 1 ? "one" : "other";
            case "ru" or "uk" or "be":
                return ten == 1 && hundred != 11 ? "one" : ten is >= 2 and <= 4 && hundred is < 12 or > 14 ? "few" : "many";
            case "pl":
                return n == 1 ? "one" : ten is >= 2 and <= 4 && hundred is < 12 or > 14 ? "few" : "many";
            case "cs" or "sk":
                return n == 1 ? "one" : n is >= 2 and <= 4 ? "few" : "other";
            default:
                return n == 1 ? "one" : "other";
        }
    }

    /// <summary>I segnaposto di un testo ("{0}", "{1:P0}"…): devono essere gli stessi in tutte le lingue.</summary>
    public static IEnumerable<string> Placeholders(string text) => PlaceholderPattern().Matches(text).Select(m => m.Value).Distinct().Order();

    private static Language Choose(string? code) =>
        Available.FirstOrDefault(l => l.Code.Equals(code, StringComparison.OrdinalIgnoreCase)) ?? Match(CultureInfo.CurrentUICulture);

    private static Language? ByCode(string code) => Available.FirstOrDefault(l => l.Code == code);

    private static string? Find(string key) =>
        Current.Texts.GetValueOrDefault(key) ?? ByCode("en")?.Texts.GetValueOrDefault(key) ?? ByCode("it")?.Texts.GetValueOrDefault(key);

    [GeneratedRegex(@"\{\d+(:[^}]*)?\}")]
    private static partial Regex PlaceholderPattern();
}
