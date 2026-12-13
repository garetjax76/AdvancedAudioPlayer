using System.Reflection;
using Velopack;
using Velopack.Sources;

namespace CdWave.Player;

/// <summary>
/// Aggiornamenti dalle release di GitHub, con Velopack. Funzionano solo nella copia installata con AdvancedAudioPlayer-win-Setup.exe:
/// lanciato da una cartella di build o da uno zip, il programma non si aggiorna da solo.
/// </summary>
public static class AppUpdater
{
    public const string RepositoryUrl = "https://github.com/garetjax76/AdvancedAudioPlayer";

    private static UpdateManager? manager;

    private static UpdateManager Manager => manager ??= new UpdateManager(new GithubSource(RepositoryUrl, null, false));

    /// <summary>Installato con il setup (e quindi aggiornabile)?</summary>
    public static bool IsInstalled
    {
        get
        {
            try
            {
                return Manager.IsInstalled;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    /// <summary>Versione in uso, es. "1.1.0".</summary>
    public static string CurrentVersion
    {
        get
        {
            if (IsInstalled && Manager.CurrentVersion is { } installed)
                return installed.ToString();
            var assembly = typeof(AppUpdater).Assembly;
            string? informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return informational?.Split('+')[0] ?? assembly.GetName().Version?.ToString(3) ?? "?";
        }
    }

    /// <summary>La versione più recente su GitHub, se è più nuova di quella in uso; altrimenti null.</summary>
    public static async Task<UpdateInfo?> CheckAsync()
    {
        if (!IsInstalled)
            return null;
        return await Manager.CheckForUpdatesAsync().ConfigureAwait(false);
    }

    /// <summary>Scarica l'aggiornamento (se possibile solo le differenze). <paramref name="progress"/> va da 0 a 100.</summary>
    public static Task DownloadAsync(UpdateInfo update, Action<int> progress, CancellationToken token = default) =>
        Manager.DownloadUpdatesAsync(update, progress, token);

    /// <summary>Chiude il programma, installa l'aggiornamento scaricato e lo riapre.</summary>
    public static void ApplyAndRestart(UpdateInfo update) => Manager.ApplyUpdatesAndRestart(update.TargetFullRelease);
}
