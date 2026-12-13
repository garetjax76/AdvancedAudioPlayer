using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace CdWave.Player;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        string? argument = e.Args.FirstOrDefault();

        // Per sviluppo/prove: AAP_MULTI_INSTANCE=1 apre una copia indipendente, senza disturbare quella già aperta.
        bool multiInstance = Environment.GetEnvironmentVariable("AAP_MULTI_INSTANCE") == "1";
        if (multiInstance)
        {
            var standalone = new MainWindow(argument);
            MainWindow = standalone;
            standalone.Show();
            return;
        }

        if (!SingleInstance.TryBecomePrimary())
        {
            // Già aperto: gli passiamo il file/CD e chiudiamo questa copia.
            SingleInstance.SendToPrimary(argument is null ? null : ToAbsolute(argument));
            Shutdown();
            return;
        }

        var window = new MainWindow(argument);
        MainWindow = window;
        window.Show();
        SingleInstance.Listen(path => Dispatcher.InvokeAsync(() => window.OpenFromShell(path)));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SingleInstance.Stop();
        base.OnExit(e);
    }

    /// <summary>La prima istanza ha un'altra cartella di lavoro: i percorsi relativi vanno risolti qui.</summary>
    private static string ToAbsolute(string argument)
    {
        try
        {
            return Path.GetFullPath(argument.Trim().Trim('"'));
        }
        catch (Exception)
        {
            return argument;
        }
    }

    private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.ToString(), "Errore", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
