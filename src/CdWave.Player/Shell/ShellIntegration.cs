using System.IO;
using System.Runtime.InteropServices;
using CdWave.Core.Localization;
using CdWave.Player.Playlists;
using Microsoft.Win32;

namespace CdWave.Player.Shell;

/// <summary>
/// Registra AAP in Windows, solo per l'utente corrente (HKCU, niente diritti di amministratore):
/// <list type="bullet">
/// <item>"Apri con" per i file audio e le playlist, e voce in Impostazioni → App predefinite;</item>
/// <item>gestore AutoPlay "Riproduci CD audio (AAP)" per i CD audio.</item>
/// </list>
/// Non imposta da solo i predefiniti: Windows li fa scegliere all'utente.
/// </summary>
public static class ShellIntegration
{
    public const string AppName = AppInfo.Name;

    private const string FileProgId = "AAP.AudioFile";
    private const string PlaylistProgId = "AAP.Playlist";
    private const string CdProgId = "AAP.AudioCD";
    private const string AutoPlayHandler = "AAPPlayCDAudio";
    private const string AppKey = @"Software\AAP";
    private const string CapabilitiesKey = AppKey + @"\Capabilities";
    private const string AutoPlayRoot = @"Software\Microsoft\Windows\CurrentVersion\Explorer\AutoplayHandlers";
    /// <summary>Da aumentare quando cambia quello che si registra: chi è già registrato viene aggiornato all'avvio.</summary>
    private const int Revision = 2;

    private const int SHCNE_ASSOCCHANGED = 0x08000000;

    /// <summary>Dove si scrive: il registro dell'utente (nelle prove, una sua chiave a parte).</summary>
    internal static RegistryKey Root { get; set; } = Registry.CurrentUser;

    private static IEnumerable<(string Extension, string ProgId)> FileTypes =>
        AudioFiles.Extensions.Select(e => (e, FileProgId)).Concat(M3u.Extensions.Select(e => (e, PlaylistProgId)));

    public static string ExecutablePath => Environment.ProcessPath ?? throw new InvalidOperationException("ProcessPath");

    /// <summary>Registrato, e con il percorso dell'eseguibile attuale?</summary>
    public static bool IsRegistered
    {
        get
        {
            using var command = Root.OpenSubKey($@"Software\Classes\{FileProgId}\shell\open\command");
            return command?.GetValue("") is string value && value.Contains(ExecutablePath, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Gira da una cartella di build? Allora la registrazione punterebbe a un percorso che cambia.</summary>
    public static bool IsRunningFromBuildFolder =>
        ExecutablePath.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase)
        || ExecutablePath.Contains(@"\bin\Release\", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Chi aveva già registrato AAP con una versione precedente (o in un'altra lingua) riceve le voci nuove, es. le playlist.
    /// Chi non l'ha mai registrato resta com'è.
    /// </summary>
    public static void RefreshRegistration()
    {
        if (!IsRegistered)
            return;
        using var app = Root.OpenSubKey(AppKey);
        if (app?.GetValue("Registration") as string != RegistrationMark)
            Register();
    }

    private static string RegistrationMark => $"{Revision} {L.Current.Code}";

    public static void Register()
    {
        string exe = ExecutablePath;
        string icon = $"\"{exe}\",0";
        string openFile = $"\"{exe}\" \"%1\"";

        using (var classes = Root.CreateSubKey(@"Software\Classes"))
        {
            // Tipi di file "audio di AAP" e "playlist di AAP"
            foreach (var (id, name) in new[] { (FileProgId, L.T("type.audioFile")), (PlaylistProgId, L.T("type.playlist")) })
            {
                using var progId = classes.CreateSubKey(id);
                progId.SetValue("", $"{name} ({AppInfo.ShortName})");
                using (var key = progId.CreateSubKey("DefaultIcon")) key.SetValue("", icon);
                using (var key = progId.CreateSubKey(@"shell\open\command")) key.SetValue("", openFile);
            }

            // Azione per i CD audio (la usa AutoPlay): riceve la radice dell'unità, es. "E:\"
            using (var progId = classes.CreateSubKey(CdProgId))
            {
                progId.SetValue("", $"{L.T("cd.audio")} ({AppInfo.ShortName})");
                using (var key = progId.CreateSubKey("DefaultIcon")) key.SetValue("", icon);
                using (var key = progId.CreateSubKey(@"shell\play\command")) key.SetValue("", openFile);
            }

            // "Apri con" per ogni estensione
            foreach (var (extension, id) in FileTypes)
            {
                using var openWith = classes.CreateSubKey($@"{extension}\OpenWithProgids");
                openWith.SetValue(id, "");
            }

            // Voce dell'applicazione (nome nell'elenco "Apri con")
            using (var app = classes.CreateSubKey($@"Applications\{Path.GetFileName(exe)}"))
            {
                app.SetValue("FriendlyAppName", AppName);
                using (var key = app.CreateSubKey(@"shell\open\command")) key.SetValue("", openFile);
                using var types = app.CreateSubKey("SupportedTypes");
                foreach (var (extension, _) in FileTypes)
                    types.SetValue(extension, "");
            }
        }

        // Impostazioni → App predefinite
        using (var capabilities = Root.CreateSubKey(CapabilitiesKey))
        {
            capabilities.SetValue("ApplicationName", AppName);
            capabilities.SetValue("ApplicationDescription", L.T("app.description"));
            using var associations = capabilities.CreateSubKey("FileAssociations");
            foreach (var (extension, id) in FileTypes)
                associations.SetValue(extension, id);
        }

        using (var registered = Root.CreateSubKey(@"Software\RegisteredApplications"))
            registered.SetValue(AppName, CapabilitiesKey);

        // AutoPlay: "Riproduci CD audio" di AAP per i CD audio
        using (var handler = Root.CreateSubKey($@"{AutoPlayRoot}\Handlers\{AutoPlayHandler}"))
        {
            handler.SetValue("Action", L.T("windows.playCd"));
            handler.SetValue("Provider", AppName);
            handler.SetValue("DefaultIcon", icon);
            handler.SetValue("InvokeProgID", CdProgId);
            handler.SetValue("InvokeVerb", "play");
        }

        using (var events = Root.CreateSubKey($@"{AutoPlayRoot}\EventHandlers\PlayCDAudioOnArrival"))
            events.SetValue(AutoPlayHandler, "");

        using (var app = Root.CreateSubKey(AppKey))
            app.SetValue("Registration", RegistrationMark);

        NotifyShell();
    }

    public static void Unregister()
    {
        using (var classes = Root.OpenSubKey(@"Software\Classes", writable: true))
        {
            if (classes is not null)
            {
                classes.DeleteSubKeyTree(FileProgId, throwOnMissingSubKey: false);
                classes.DeleteSubKeyTree(PlaylistProgId, throwOnMissingSubKey: false);
                classes.DeleteSubKeyTree(CdProgId, throwOnMissingSubKey: false);
                classes.DeleteSubKeyTree($@"Applications\{Path.GetFileName(ExecutablePath)}", throwOnMissingSubKey: false);
                foreach (var (extension, id) in FileTypes)
                {
                    using var openWith = classes.OpenSubKey($@"{extension}\OpenWithProgids", writable: true);
                    openWith?.DeleteValue(id, throwOnMissingValue: false);
                }
            }
        }

        Root.DeleteSubKeyTree(AppKey, throwOnMissingSubKey: false);
        using (var registered = Root.OpenSubKey(@"Software\RegisteredApplications", writable: true))
            registered?.DeleteValue(AppName, throwOnMissingValue: false);
        Root.DeleteSubKeyTree($@"{AutoPlayRoot}\Handlers\{AutoPlayHandler}", throwOnMissingSubKey: false);
        using (var events = Root.OpenSubKey($@"{AutoPlayRoot}\EventHandlers\PlayCDAudioOnArrival", writable: true))
            events?.DeleteValue(AutoPlayHandler, throwOnMissingValue: false);

        NotifyShell();
    }

    /// <summary>Le pagine di Impostazioni dove l'utente sceglie i predefiniti.</summary>
    public static void OpenAutoPlaySettings() => ShellActions.Open("ms-settings:autoplay");

    public static void OpenDefaultAppsSettings() => ShellActions.Open("ms-settings:defaultapps");

    private static void NotifyShell() => SHChangeNotify(SHCNE_ASSOCCHANGED, 0, IntPtr.Zero, IntPtr.Zero);

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
