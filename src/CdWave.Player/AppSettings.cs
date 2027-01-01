using System.IO;
using System.Text.Json;

namespace CdWave.Player;

/// <summary>
/// Preferenze salvate in %LOCALAPPDATA%\AAP\settings.json. Per le prove, AAP_DATA=&lt;cartella&gt; le tiene altrove:
/// così non toccano quelle vere.
/// </summary>
public sealed class AppSettings
{
    private static readonly string Folder = Environment.GetEnvironmentVariable("AAP_DATA") is { Length: > 0 } data
        ? data
        : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string FilePath = Path.Combine(Folder, AppInfo.ShortName, "settings.json");

    /// <summary>Dove le salvava la versione con il vecchio nome (CdWave Player): lette una volta, poi si usa la nuova.</summary>
    private static readonly string LegacyFilePath = Path.Combine(Folder, "CdWavePlayer", "settings.json");

    /// <summary>Ultima cartella aperta (null = Questo PC).</summary>
    public string? LastFolder { get; set; }

    /// <summary>Dimensioni della finestra all'ultima chiusura (null = quelle iniziali); se era ingrandita, quelle di prima.</summary>
    public double? WindowWidth { get; set; }

    public double? WindowHeight { get; set; }

    public bool WindowMaximized { get; set; }

    public double BrowserWidth { get; set; } = 580;

    /// <summary>Quota dell'altezza del pannello di sinistra occupata dalla playlist (0,25–0,75).</summary>
    public double PlaylistShare { get; set; } = 0.55;

    /// <summary>False (default): una forma d'onda sola anche per i file stereo.</summary>
    public bool SeparateChannels { get; set; }

    /// <summary>Volume 0–100.</summary>
    public double Volume { get; set; } = 80;

    public bool Muted { get; set; }

    /// <summary>Ripetizione della playlist: Off, One, All.</summary>
    public string Repeat { get; set; } = "Off";

    /// <summary>Lingua scelta (es. "it"); null = quella di Windows.</summary>
    public string? Language { get; set; }

    /// <summary>Ultimo formato scelto per rippare un CD e per convertire, es. "MP3 192 kbps".</summary>
    public string? RipFormat { get; set; }

    public string? ConvertFormat { get; set; }

    /// <summary>
    /// Qui la coda sta solo mentre AAP si riavvia per un aggiornamento: chiudendo il programma si svuota
    /// (per tenerla si salva una playlist).
    /// </summary>
    public static string PlaylistPath => Path.Combine(Folder, AppInfo.ShortName, "playlist.m3u8");

    /// <summary>Le lingue aggiunte o corrette dall'utente: fuori dalla cartella del programma, così restano dopo un aggiornamento.</summary>
    public static string LanguagesFolder => Path.Combine(Folder, AppInfo.ShortName, "languages");

    public static AppSettings Load()
    {
        foreach (string path in new[] { FilePath, LegacyFilePath })
        {
            try
            {
                if (File.Exists(path))
                    return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings();
            }
            catch (Exception)
            {
                // file illeggibile: si prova il successivo
            }
        }

        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception)
        {
            // preferenze non salvate: pazienza
        }
    }
}
