using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace CdWave.Player.Shell;

/// <summary>
/// Registra AAP in Windows, solo per l'utente corrente (HKCU, niente diritti di amministratore):
/// <list type="bullet">
/// <item>"Apri con" per i file audio e voce in Impostazioni → App predefinite;</item>
/// <item>gestore AutoPlay "Riproduci CD audio (AAP)" per i CD audio.</item>
/// </list>
/// Non imposta da solo i predefiniti: Windows li fa scegliere all'utente.
/// </summary>
public static class ShellIntegration
{
    public const string AppName = AppInfo.Name;

    private const string FileProgId = "AAP.AudioFile";
    private const string CdProgId = "AAP.AudioCD";
    private const string AutoPlayHandler = "AAPPlayCDAudio";
    private const string AppKey = @"Software\AAP";
    private const string CapabilitiesKey = AppKey + @"\Capabilities";
    private const string AutoPlayRoot = @"Software\Microsoft\Windows\CurrentVersion\Explorer\AutoplayHandlers";
    private const int SHCNE_ASSOCCHANGED = 0x08000000;

    public static IReadOnlyList<string> Extensions { get; } = [".wav", ".mp3", ".flac", ".aif", ".aiff", ".m4a", ".aac", ".wma"];

    public static string ExecutablePath => Environment.ProcessPath ?? throw new InvalidOperationException("Percorso del programma sconosciuto.");

    /// <summary>Registrato, e con il percorso dell'eseguibile attuale?</summary>
    public static bool IsRegistered
    {
        get
        {
            using var command = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{FileProgId}\shell\open\command");
            return command?.GetValue("") is string value && value.Contains(ExecutablePath, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Gira da una cartella di build? Allora la registrazione punterebbe a un percorso che cambia.</summary>
    public static bool IsRunningFromBuildFolder =>
        ExecutablePath.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase)
        || ExecutablePath.Contains(@"\bin\Release\", StringComparison.OrdinalIgnoreCase);

    public static void Register()
    {
        string exe = ExecutablePath;
        string icon = $"\"{exe}\",0";
        string openFile = $"\"{exe}\" \"%1\"";

        using (var classes = Registry.CurrentUser.CreateSubKey(@"Software\Classes"))
        {
            // Tipo di file "audio di AAP"
            using (var progId = classes.CreateSubKey(FileProgId))
            {
                progId.SetValue("", $"File audio ({AppInfo.ShortName})");
                using (var key = progId.CreateSubKey("DefaultIcon")) key.SetValue("", icon);
                using (var key = progId.CreateSubKey(@"shell\open\command")) key.SetValue("", openFile);
            }

            // Azione per i CD audio (la usa AutoPlay): riceve la radice dell'unità, es. "E:\"
            using (var progId = classes.CreateSubKey(CdProgId))
            {
                progId.SetValue("", $"CD audio ({AppInfo.ShortName})");
                using (var key = progId.CreateSubKey("DefaultIcon")) key.SetValue("", icon);
                using (var key = progId.CreateSubKey(@"shell\play\command")) key.SetValue("", openFile);
            }

            // "Apri con" per ogni estensione
            foreach (string extension in Extensions)
            {
                using var openWith = classes.CreateSubKey($@"{extension}\OpenWithProgids");
                openWith.SetValue(FileProgId, "");
            }

            // Voce dell'applicazione (nome nell'elenco "Apri con")
            using (var app = classes.CreateSubKey($@"Applications\{Path.GetFileName(exe)}"))
            {
                app.SetValue("FriendlyAppName", AppName);
                using (var key = app.CreateSubKey(@"shell\open\command")) key.SetValue("", openFile);
                using var types = app.CreateSubKey("SupportedTypes");
                foreach (string extension in Extensions)
                    types.SetValue(extension, "");
            }
        }

        // Impostazioni → App predefinite
        using (var capabilities = Registry.CurrentUser.CreateSubKey(CapabilitiesKey))
        {
            capabilities.SetValue("ApplicationName", AppName);
            capabilities.SetValue("ApplicationDescription", "Player ed editor audio che legge anche i CD audio");
            using var associations = capabilities.CreateSubKey("FileAssociations");
            foreach (string extension in Extensions)
                associations.SetValue(extension, FileProgId);
        }

        using (var registered = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
            registered.SetValue(AppName, CapabilitiesKey);

        // AutoPlay: "Riproduci CD audio" di AAP per i CD audio
        using (var handler = Registry.CurrentUser.CreateSubKey($@"{AutoPlayRoot}\Handlers\{AutoPlayHandler}"))
        {
            handler.SetValue("Action", "Riproduci CD audio");
            handler.SetValue("Provider", AppName);
            handler.SetValue("DefaultIcon", icon);
            handler.SetValue("InvokeProgID", CdProgId);
            handler.SetValue("InvokeVerb", "play");
        }

        using (var events = Registry.CurrentUser.CreateSubKey($@"{AutoPlayRoot}\EventHandlers\PlayCDAudioOnArrival"))
            events.SetValue(AutoPlayHandler, "");

        NotifyShell();
    }

    public static void Unregister()
    {
        using (var classes = Registry.CurrentUser.OpenSubKey(@"Software\Classes", writable: true))
        {
            if (classes is not null)
            {
                classes.DeleteSubKeyTree(FileProgId, throwOnMissingSubKey: false);
                classes.DeleteSubKeyTree(CdProgId, throwOnMissingSubKey: false);
                classes.DeleteSubKeyTree($@"Applications\{Path.GetFileName(ExecutablePath)}", throwOnMissingSubKey: false);
                foreach (string extension in Extensions)
                {
                    using var openWith = classes.OpenSubKey($@"{extension}\OpenWithProgids", writable: true);
                    openWith?.DeleteValue(FileProgId, throwOnMissingValue: false);
                }
            }
        }

        Registry.CurrentUser.DeleteSubKeyTree(AppKey, throwOnMissingSubKey: false);
        using (var registered = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", writable: true))
            registered?.DeleteValue(AppName, throwOnMissingValue: false);
        Registry.CurrentUser.DeleteSubKeyTree($@"{AutoPlayRoot}\Handlers\{AutoPlayHandler}", throwOnMissingSubKey: false);
        using (var events = Registry.CurrentUser.OpenSubKey($@"{AutoPlayRoot}\EventHandlers\PlayCDAudioOnArrival", writable: true))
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
