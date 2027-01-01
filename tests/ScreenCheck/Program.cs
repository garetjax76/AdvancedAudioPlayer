using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using CdWave.Player;

namespace ScreenCheck;

/// <summary>
/// Apre AAP con impostazioni e playlist sue (cartella temporanea) e controlla sullo schermo quello che nelle versioni passate
/// si è rotto: barra e conteggio fluidi, pausa, ripresa, ripetizione, lettura da CD, CPU. Dura circa un minuto.
/// <para>Uso: <c>dotnet run --project tests/ScreenCheck -c Release</c>; <c>-- --wpf</c> prova la riserva senza
/// compositore, <c>-- barra conteggio pausa ab cpu cd suono uso</c> solo alcune prove, <c>-- uso --foto=cartella</c> salva le immagini.</para>
/// Esito: 0 = tutto bene, 1 = qualcosa non va, 2 = non si è potuto provare (schermo spento o bloccato).
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var only = args.Where(a => !a.StartsWith('-')).ToList();
        bool usage = only.Count == 0 || only.Remove("uso"), screen = !usage || only.Count > 0 || args.All(a => a.StartsWith('-'));
        if (screen && Process.GetProcessesByName("LogonUI").Length > 0)
        {
            Console.WriteLine("Schermo bloccato: le prove leggono i pixel, serve lo schermo acceso e sbloccato.");
            return 2;
        }

        string data = Path.Combine(Path.GetTempPath(), $"aap-prove-{Environment.ProcessId}");
        Directory.CreateDirectory(Path.Combine(data, AppInfo.ShortName));
        File.WriteAllText(Path.Combine(data, AppInfo.ShortName, "settings.json"),
            """{ "WindowWidth": 1250, "WindowHeight": 470, "BrowserWidth": 281, "Volume": 80, "Muted": true, "Language": "it" }""");
        Environment.SetEnvironmentVariable("AAP_DATA", data);
        Environment.SetEnvironmentVariable("AAP_MULTI_INSTANCE", "1");

        int result = 1;
        try
        {
            // Senza rubare la tastiera a chi sta lavorando.
            foreach (var type in new[] { typeof(MainWindow), typeof(SaveTracksWindow), typeof(SaveProgressWindow), typeof(ExistingFilesWindow) })
                Window.ShowActivatedProperty.OverrideMetadata(type, new FrameworkPropertyMetadata(false));
            var app = new App();
            app.InitializeComponent();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            app.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    result = screen ? await new Checks((MainWindow)app.MainWindow, data, useWpf: args.Contains("--wpf"), only).RunAsync() : 0;
                    if (usage && result != 2)
                        result = Math.Max(result, await new UsageChecks((MainWindow)app.MainWindow, args.FirstOrDefault(a => a.StartsWith("--foto="))?[7..]).RunAsync());
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Prove interrotte: {ex}");
                }

                app.Shutdown();
            }, DispatcherPriority.ApplicationIdle);
            app.Run();
        }
        finally
        {
            Directory.Delete(data, recursive: true);
        }

        return result;
    }
}
