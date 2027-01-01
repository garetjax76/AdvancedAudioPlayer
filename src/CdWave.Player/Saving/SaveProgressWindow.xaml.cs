using System.IO;
using System.Windows;
using CdWave.Core.Localization;
using CdWave.Player.Shell;

namespace CdWave.Player;

/// <summary>Avanzamento di un rip o di una conversione, con Annulla e, alla fine, l'esito e "Apri cartella".</summary>
public partial class SaveProgressWindow : Window
{
    private const int MaxErrors = 4;

    private readonly CancellationTokenSource cts = new();
    private readonly IReadOnlyList<(TrackJob Job, string Path)> items;
    private bool running = true;

    private SaveProgressWindow(string title, string header, IReadOnlyList<(TrackJob Job, string Path)> items)
    {
        InitializeComponent();
        this.items = items;
        Title = title;
        HeaderText.Text = header;
        var folders = items.Select(i => Path.GetDirectoryName(i.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        FolderText.Text = folders.Count == 1 ? folders[0] : L.T("save.sameFolder");
        TotalBar.Maximum = items.Count;
    }

    /// <summary>Sta ancora salvando?</summary>
    public bool IsRunning => running;

    /// <summary>Ha finito, in un modo o nell'altro.</summary>
    public event Action? Finished;

    /// <summary>Com'è finita (null finché lavora o se è stato annullato).</summary>
    internal BatchSaver.Result? Result { get; private set; }

    /// <summary>Apre la finestra e comincia subito.</summary>
    internal static SaveProgressWindow Start(Window owner, string title, string header, CdLibrary library,
        IReadOnlyList<(TrackJob Job, string Path)> items, SaveFormat format)
    {
        var window = new SaveProgressWindow(title, header, items) { Owner = owner };
        window.Loaded += async (_, _) => await window.RunAsync(library, format);
        window.Show();
        return window;
    }

    private async Task RunAsync(CdLibrary library, SaveFormat format)
    {
        var progress = new Progress<BatchSaver.Progress>(p =>
        {
            if (!running)
                return;
            TrackText.Text = p.FileName;
            TrackBar.Value = p.Fraction;
            TotalText.Text = L.T("save.trackOf", p.Index + 1, p.Count);
            TotalBar.Value = p.Index + p.Fraction;
        });

        try
        {
            var result = await BatchSaver.RunAsync(library, items, format, progress, cts.Token);
            running = false;
            var lines = new List<string>();
            if (result.Files.Count > 0)
                lines.Add("✔ " + L.N("save.done", result.Files.Count, format.Label));
            if (result.WithErrors > 0)
                lines.Add(L.N("save.badSectors", result.WithErrors));
            if (result.Failed.Count > 0)
            {
                lines.Add("✖ " + L.N("save.failed", result.Failed.Count));
                lines.AddRange(result.Failed.Take(MaxErrors).Select(f => $"   {f.Name}: {f.Error}"));
                if (result.Failed.Count > MaxErrors)
                    lines.Add("   …");
            }

            ResultText.Text = string.Join("\n", lines);
            TrackBar.Value = 1;
            TotalBar.Value = TotalBar.Maximum;
            Result = result;
        }
        catch (OperationCanceledException)
        {
            ResultText.Text = L.T("save.cancelled");
        }
        catch (Exception ex)
        {
            ResultText.Text = L.T("status.saveFailed", ex.Message);
        }

        running = false;
        OpenFolderButton.Visibility = items.Any(i => File.Exists(i.Path)) ? Visibility.Visible : Visibility.Collapsed;
        ResultText.Visibility = Visibility.Visible;
        CancelButton.Content = L.T("button.close");
        Finished?.Invoke();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (running)
            cts.Cancel();
        else
            Close();
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (items.Select(i => i.Path).FirstOrDefault(File.Exists) is { } file)
            ShellActions.ShowInExplorer(file);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        cts.Cancel(); // chiudere la finestra annulla il lavoro
        base.OnClosing(e);
    }
}
