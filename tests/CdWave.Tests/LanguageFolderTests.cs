using CdWave.Core.Localization;

namespace CdWave.Tests;

/// <summary>La cartella delle lingue dell'utente: si legge mentre il programma gira, e un file sbagliato non fa danni.</summary>
public sealed class LanguageFolderTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("aap-lingue-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private static Language English => LanguageFiles.BuiltIn.Single(l => l.Code == "en");

    [Fact(DisplayName = "Il modello copiato e rinominato è già una lingua completa")]
    public void Template_works()
    {
        Write("fr", "// un commento in cima\n" + LanguageFiles.Template.Replace("\"English\"", "\"Français\"").Replace("\"_File\"", "\"_Fichier\""));
        var (languages, problems) = LanguageFiles.Load(folder);
        var french = languages.Single(l => l.Code == "fr");
        Assert.Equal("Français", french.Name);
        Assert.Equal("_Fichier", french.Texts["menu.file"]);
        Assert.Empty(problems);
        Assert.Equal(LanguageFiles.BuiltIn.Count + 1, languages.Count);
    }

    [Fact(DisplayName = "Un file con il nome di una lingua inclusa ne corregge solo i testi che contiene")]
    public void Fixes_a_built_in_language()
    {
        Write("EN", """{ "menu.file": "_Files" }""");
        var (languages, problems) = LanguageFiles.Load(folder);
        var english = languages.Single(l => l.Code == "en");
        Assert.Equal("_Files", english.Texts["menu.file"]);
        Assert.Equal(English.Texts["menu.edit"], english.Texts["menu.edit"]);
        Assert.Equal("English", english.Name);
        Assert.Empty(problems);
        Assert.Equal(LanguageFiles.BuiltIn.Count, languages.Count);
    }

    [Fact(DisplayName = "I testi che mancano si segnalano, e la lingua si usa lo stesso")]
    public void Missing_texts()
    {
        Write("fr", """{ "language.name": "Français", "menu.file": "_Fichier" }""");
        var (languages, problems) = LanguageFiles.Load(folder);
        Assert.Contains(languages, l => l.Name == "Français");
        var problem = Assert.Single(problems);
        Assert.Contains("menu.edit", problem.Keys);
        Assert.DoesNotContain("menu.file", problem.Keys);
    }

    [Theory(DisplayName = "Un testo che farebbe fermare il programma non si usa")]
    [InlineData("language.badLine", "{0} seulement")] // manca {1}
    [InlineData("language.badLine", "{0} {1} {2}")]
    [InlineData("language.badLine", "{0} {1} {")]
    [InlineData("language.toFix.one", "{5}")]
    [InlineData("menu.file", "")]
    [InlineData("menu.file", "{0}")]
    public void Dangerous_texts(string key, string text)
    {
        Write("fr", LanguageFiles.Template.Replace($"\"{key}\": \"{English.Texts[key]}\"", $"\"{key}\": \"{text}\""));
        var (languages, problems) = LanguageFiles.Load(folder);
        Assert.DoesNotContain(key, languages.Single(l => l.Code == "fr").Texts.Keys);
        Assert.Equal([key], Assert.Single(problems).Keys);
    }

    [Fact(DisplayName = "Nei plurali il numero può mancare, e ogni lingua ha le sue forme")]
    public void Plurals()
    {
        Write("pl", LanguageFiles.Template.Replace($"\"{English.Texts["language.toFix.one"]}\"", "\"{1}: jeden\""));
        var problem = Assert.Single(LanguageFiles.Load(folder).Problems);
        Assert.Contains("language.toFix.few", problem.Keys);
        Assert.Contains("language.toFix.many", problem.Keys);
        Assert.DoesNotContain("language.toFix.one", problem.Keys);
    }

    [Fact(DisplayName = "Di un file scritto male si dice la riga, e gli altri valgono")]
    public void Broken_file()
    {
        Write("de", "{\n  \"language.name\": \"Deutsch\",\n  \"menu.file\": \"_Datei\n}");
        Write("fr", LanguageFiles.Template);
        var (languages, problems) = LanguageFiles.Load(folder);
        Assert.Equal(3, Assert.Single(problems).Line);
        Assert.DoesNotContain(languages, l => l.Code == "de");
        Assert.Contains(languages, l => l.Code == "fr");
    }

    [Theory(DisplayName = "Il nome del file è il codice della lingua")]
    [InlineData("francese", 1)]
    [InlineData("pt_BR", 1)]
    [InlineData("pt-BR", 0)]
    [InlineData("_template", 0)] // il modello non conta
    public void File_names(string name, int problems)
    {
        Write(name, LanguageFiles.Template);
        Assert.Equal(problems, LanguageFiles.Load(folder).Problems.Count);
    }

    [Theory(DisplayName = "Senza cartella, o con un file vuoto, restano le lingue incluse")]
    [InlineData(false)]
    [InlineData(true)]
    public void No_folder(bool emptyFile)
    {
        if (emptyFile)
            Write("fr", "");
        var (languages, problems) = LanguageFiles.Load(emptyFile ? folder : Path.Combine(folder, "non-esiste"));
        Assert.Equal(LanguageFiles.BuiltIn.Select(l => l.Code).Order(), languages.Select(l => l.Code).Order());
        Assert.Equal(emptyFile ? 1 : 0, problems.Count);
    }

    private void Write(string code, string text) => File.WriteAllText(Path.Combine(folder, code + ".json"), text);
}
