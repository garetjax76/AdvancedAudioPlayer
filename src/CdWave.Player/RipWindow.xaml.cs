using System.Windows;
using CdWave.Core.Cd;
using CdWave.Player.Shell;

namespace CdWave.Player;

/// <summary>Avanzamento del ripping, con Annulla e, alla fine, "Apri cartella".</summary>
public partial class RipWindow : Window
{
    private readonly CancellationTokenSource cts = new();
    private readonly string folder;
    private bool running = true;

    private RipWindow(string folder)
    {
        InitializeComponent();
        this.folder = folder;
    }

    /// <summary>Chiede la cartella e rippa tutte le tracce audio del disco.</summary>
    public static void Start(Window owner, CdLibrary library, CdDrive drive)
    {
        var tracks = drive.Tracks.Where(t => t.IsAudio).ToList();
        if (tracks.Count == 0)
        {
            MessageBox.Show(owner, "Il disco non contiene tracce audio.", AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string suggested = CdRipper.SuggestFolder(drive);
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Cartella in cui salvare le tracce (verrà creata una sottocartella per il CD)",
            InitialDirectory = System.IO.Path.GetDirectoryName(suggested),
        };
        if (dialog.ShowDialog(owner) != true)
            return;

        string folder = System.IO.Path.Combine(dialog.FolderName, System.IO.Path.GetFileName(suggested));
        var window = new RipWindow(folder) { Owner = owner };
        window.HeaderText.Text = drive.CdText?.AlbumTitle is { } album
            ? $"{album}{(drive.CdText.AlbumPerformer is { } artist ? " — " + artist : "")}"
            : $"CD audio · unità {drive.Letter}: · {tracks.Count} tracce";
        window.FolderText.Text = folder;
        window.TotalBar.Maximum = tracks.Count;
        window.Loaded += async (_, _) => await window.RunAsync(library, drive, tracks);
        window.Show();
    }

    private async Task RunAsync(CdLibrary library, CdDrive drive, IReadOnlyList<CdTrack> tracks)
    {
        var progress = new Progress<CdRipper.Progress>(p =>
        {
            TrackText.Text = $"{p.FileName}";
            TrackBar.Value = p.TrackProgress;
            TotalText.Text = $"Traccia {p.TrackIndex + 1} di {p.TrackCount}";
            TotalBar.Value = p.TrackIndex + p.TrackProgress;
        });

        try
        {
            var result = await CdRipper.RipAsync(library, drive, tracks, folder, progress, cts.Token);
            ResultText.Text = $"✔ Salvate {result.Files.Count} tracce in WAV."
                              + (result.TracksWithErrors > 0 ? $" Attenzione: {result.TracksWithErrors} tracce avevano settori illeggibili (sostituiti da silenzio)." : "");
            TotalBar.Value = TotalBar.Maximum;
            OpenFolderButton.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException)
        {
            ResultText.Text = "Ripping annullato. Le tracce già salvate restano nella cartella.";
            OpenFolderButton.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            ResultText.Text = $"Ripping interrotto: {ex.Message}";
        }

        running = false;
        ResultText.Visibility = Visibility.Visible;
        CancelButton.Content = "Chiudi";
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (running)
            cts.Cancel();
        else
            Close();
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e) => ShellActions.Open(folder);

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        cts.Cancel(); // chiudere la finestra annulla il ripping
        base.OnClosing(e);
    }
}
