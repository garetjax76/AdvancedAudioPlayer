using CdWave.Player.Shell;
using Velopack;

namespace CdWave.Player;

/// <summary>
/// Punto di avvio. Velopack (installazione e aggiornamenti) deve intervenire per primo: durante installazione,
/// aggiornamento e disinstallazione avvia il programma con argomenti speciali, esegue i suoi passi e lo chiude
/// prima che parta l'interfaccia.
/// </summary>
public static class Program
{
    [STAThread]
    public static void Main()
    {
        VelopackApp.Build()
            // Disinstallando si tolgono anche le voci di "Integrazione con Windows" (Apri con, AutoPlay), se c'erano.
            .OnBeforeUninstallFastCallback(_ =>
            {
                try
                {
                    ShellIntegration.Unregister();
                }
                catch (Exception)
                {
                    // non deve bloccare la disinstallazione
                }
            })
            .Run();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
