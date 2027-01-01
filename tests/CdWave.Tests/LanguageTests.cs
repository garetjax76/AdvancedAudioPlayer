using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using CdWave.Core.Localization;
using CdWave.Player;

namespace CdWave.Tests;

/// <summary>
/// I testi del programma (languages/*.json). Chi aggiunge una lingua scopre qui se manca qualcosa; chi aggiunge una funzione,
/// se ha dimenticato di tradurla.
/// </summary>
public partial class LanguageTests
{
    private static readonly string[] PluralForms = [".one", ".few", ".many", ".other"];

    private static readonly Language Italian = L.Available.Single(l => l.Code == "it");

    /// <summary>Scritte uguali in tutte le lingue.</summary>
    private static readonly string[] Neutral = ["AAP - Advanced Audio Player", "A-B", "1.00x", "00:00.000", "Ctrl", "Alt+F4"];

    [Fact(DisplayName = "Ci sono almeno italiano e inglese, con il loro nome")]
    public void Italian_and_English()
    {
        Assert.Equal("Italiano", Italian.Name);
        Assert.Contains(L.Available, l => l is { Code: "en", Name: "English" });
    }

    [Fact(DisplayName = "Ogni lingua ha tutti i testi, e nessuno in più")]
    public void Every_language_is_complete() => Assert.All(L.Available, language =>
    {
        var expected = Italian.Texts.Keys.Where(k => !IsPlural(k)).ToHashSet();
        foreach (string key in Italian.Texts.Keys.Where(IsPlural).Select(Base))
        {
            expected.Add(key + ".other");
            for (int n = 0; n <= 200; n++)
                expected.Add($"{key}.{L.PluralForm(language.Code, n)}");
        }

        Assert.Empty(expected.Except(language.Texts.Keys)); // mancano
        Assert.Empty(language.Texts.Keys.Except(expected)); // di troppo, o scritti male
        Assert.DoesNotContain(language.Texts.Values, string.IsNullOrWhiteSpace);
    });

    [Fact(DisplayName = "I segnaposto {0}, {1}… sono gli stessi in tutte le lingue")]
    public void Same_placeholders() => Assert.All(L.Available, language =>
    {
        foreach (var (key, text) in language.Texts)
        {
            string reference = Italian.Texts.GetValueOrDefault(key) ?? Italian.Texts[Base(key) + ".other"];
            var expected = L.Placeholders(reference).ToList();
            var found = L.Placeholders(text).ToList();
            if (IsPlural(key) && !key.EndsWith(".other", StringComparison.Ordinal))
                Assert.Empty(found.Except(expected)); // "un brano" può fare a meno del numero
            else
                Assert.True(expected.SequenceEqual(found), $"{language.Code}: {key}");
        }
    });

    [Fact(DisplayName = "Ogni testo usato nel programma esiste, e ogni testo è usato")]
    public void Keys_match_the_program()
    {
        var all = Italian.Texts.Keys.Select(k => IsPlural(k) ? Base(k) : k).ToHashSet();
        string code = string.Join("\n", Sources("*.cs").Concat(Sources("*.xaml")).Select(File.ReadAllText));
        var used = KeyInCode().Matches(code).Select(m => m.Groups[1].Value).Concat(KeyInXaml().Matches(code).Select(m => m.Groups[1].Value)).ToHashSet();
        Assert.Empty(used.Except(all));
        Assert.DoesNotContain(all, k => k != "language.name" && !used.Contains(k) && !code.Contains($"\"{k}\"", StringComparison.Ordinal));

        foreach (Match plural in PluralInCode().Matches(code))
            Assert.Contains(plural.Groups[1].Value + ".other", Italian.Texts.Keys);
    }

    [Fact(DisplayName = "Nelle finestre non ci sono testi scritti a mano")]
    public void No_literals_in_xaml() => Assert.All(Sources("*.xaml"), file =>
    {
        var literals = TextInXaml().Matches(File.ReadAllText(file)).Select(m => m.Groups[1].Value)
            .Where(t => Letters().IsMatch(EntityPattern().Replace(t, "")) && !Neutral.Any(n => t.StartsWith(n, StringComparison.Ordinal)));
        Assert.Empty(literals);
    });

    [Fact(DisplayName = "Nel codice non ci sono frasi in italiano fuori dai file delle lingue")]
    public void No_Italian_in_code() => Assert.All(Sources("*.cs"), file =>
    {
        var lines = File.ReadLines(file).Select(l => CommentPattern().Replace(l, ""));
        Assert.DoesNotContain(lines.SelectMany(l => LiteralPattern().Matches(l).Select(m => m.Value)), t => ItalianWords().IsMatch(t));
    });

    [Theory(DisplayName = "Lingua di Windows → lingua del programma")]
    [InlineData("it-IT", "it")]
    [InlineData("it-CH", "it")]
    [InlineData("en-GB", "en")]
    [InlineData("ja-JP", "en")] // non c'è: inglese
    public void Follows_Windows(string windows, string expected) => Assert.Equal(expected, L.Match(CultureInfo.GetCultureInfo(windows)).Code);

    [Theory(DisplayName = "Plurali secondo la lingua")]
    [InlineData("it", 1, "one")]
    [InlineData("it", 0, "other")]
    [InlineData("fr", 0, "one")]
    [InlineData("pl", 3, "few")]
    [InlineData("pl", 12, "many")]
    [InlineData("ru", 21, "one")]
    [InlineData("ja", 1, "other")]
    public void Plurals(string code, int count, string form) => Assert.Equal(form, L.PluralForm(code, count));

    [Fact(DisplayName = "Ogni lingua con le sue note di rilascio ha quelle della versione attuale")]
    public void Release_notes_follow()
    {
        var version = typeof(ReleaseNotes).Assembly.GetName().Version!;
        var current = new Version(version.Major, version.Minor, version.Build);
        Assert.Contains(ReleaseNotes.LoadAll("en"), n => n.Version == current);
        Assert.All(L.Available.Select(l => ReleaseNotes.LoadAll(l.Code)).Where(n => n.Count > 0), notes => Assert.Equal(current, notes[0].Version));
    }

    private static bool IsPlural(string key) => PluralForms.Any(f => key.EndsWith(f, StringComparison.Ordinal)) && key != "exists.one";

    private static string Base(string key) => key[..key.LastIndexOf('.')];

    private static IEnumerable<string> Sources(string pattern, [CallerFilePath] string here = "") =>
        Directory.EnumerateFiles(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src"), pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\"));

    [GeneratedRegex(@"\bL\.[TN]\(""([^""]+)""")]
    private static partial Regex KeyInCode();

    [GeneratedRegex(@"\bL\.N\(""([^""]+)""")]
    private static partial Regex PluralInCode();

    [GeneratedRegex(@"\{(?:local|app):T ([\w.]+)\}")]
    private static partial Regex KeyInXaml();

    [GeneratedRegex(@"\b(?:Title|Text|Header|Content|ToolTip|InputGestureText)=""([^""{][^""]*)""")]
    private static partial Regex TextInXaml();

    [GeneratedRegex("[A-Za-zÀ-ÿ]{2}")]
    private static partial Regex Letters();

    [GeneratedRegex("&#?[a-zA-Z0-9]+;")]
    private static partial Regex EntityPattern();

    [GeneratedRegex(@"///.*|(?<![:""])//.*")]
    private static partial Regex CommentPattern();

    [GeneratedRegex(@"""(?:[^""\\]|\\.)*""")]
    private static partial Regex LiteralPattern();

    [GeneratedRegex(@"[àèéìòù]|\b(il|la|lo|le|gli|della|nella|non|brano|brani|traccia|tracce|cartella|salva)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ItalianWords();
}
