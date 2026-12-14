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

    /// <summary>Fa scegliere tracce e cartella, poi rippa quelle tracce mostrando l'avanzamento.</summary>
    public static void Start(Window owner, CdLibrary library, CdDrive drive)
    {
        if (!drive.Tracks.Any(t => t.IsAudio))
        {
            MessageBox.Show(owner, "Il disco non contiene tracce audio.", AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var chooser = new RipTracksWindow(drive) { Owner = owner };
        if (chooser.ShowDialog() != true)
            return;

        var tracks = chooser.SelectedTracks;
        string folder = chooser.Folder;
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
