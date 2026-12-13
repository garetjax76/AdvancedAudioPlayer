using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CdWave.Player.Browser;
using CdWave.Player.Shell;

namespace CdWave.Player.Playlists;

/// <summary>
/// Scelta di una cartella da aggiungere alla playlist, vedendo i file: a sinistra l'albero (con i file audio),
/// a destra l'elenco dei file che verranno aggiunti, con spunta, durata e l'opzione per le sottocartelle.
/// </summary>
public partial class FolderPickerWindow : Window
{
    /// <summary>Oltre questo numero di file la ricerca nelle sottocartelle si ferma (es. se si sceglie un disco intero).</summary>
    private const int MaxFiles = 5000;

    /// <summary>L'ultima cartella scelta: la prossima volta si riparte da lì.</summary>
    private static string? lastFolder;

    private readonly ObservableCollection<FileChoice> files = new();
    private CancellationTokenSource? scanCts;
    private string? folder;
    private string? fileToReveal;

    public FolderPickerWindow(CdLibrary cds)
    {
        InitializeComponent();
        Browser.Cds = cds;
        FileList.ItemsSource = files;
        Browser.NodeSelected += OnNodeSelected;
        Loaded += async (_, _) =>
        {
            string start = lastFolder is not null && Directory.Exists(lastFolder)
                ? lastFolder
                : Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            await Browser.RevealAsync(start);
            if (folder is null)
                ShowFolder(start, null);
        };
        Closed += (_, _) =>
        {
            scanCts?.Cancel();
            Browser.Dispose();
        };
    }

    /// <summary>I file spuntati, nell'ordine dell'elenco.</summary>
    public List<string> SelectedFiles { get; } = new();

    // ================================================================ scelta nell'albero

    private void OnNodeSelected(FolderNode node)
    {
        switch (node.Kind)
        {
            case NodeKind.Folder or NodeKind.Drive:
                ShowFolder(node.Path!, null);
                break;
            case NodeKind.File:
                ShowFolder(Path.GetDirectoryName(node.Path!)!, node.Path);
                break;
            case NodeKind.CdDrive or NodeKind.CdTrack:
                ShowMessage(node.Name, "Per le tracce di un CD audio usa il pulsante \"Aggiungi le tracce del CD\" della playlist.");
                break;
            default:
                ShowMessage(node.Name, "Scegli una cartella nell'albero: a destra compariranno i file audio che contiene.");
                break;
        }
    }

    private void ShowFolder(string path, string? revealFile)
    {
        fileToReveal = revealFile;
        if (string.Equals(folder, path, StringComparison.OrdinalIgnoreCase))
        {
            RevealFile();
            return;
        }

        folder = path;
        FolderText.Text = ShellInfo.DisplayName(path) ?? Path.GetFileName(path.TrimEnd('\\'));
        FolderPathText.Text = path;
        _ = ScanAsync();
    }

    private void ShowMessage(string title, string message)
    {
        scanCts?.Cancel();
        folder = null;
        files.Clear();
        FolderText.Text = title;
        FolderPathText.Text = "";
        EmptyText.Text = message;
        EmptyText.Visibility = Visibility.Visible;
        UpdateSummary();
    }

    private void RecursiveBox_Changed(object sender, RoutedEventArgs e)
    {
        if (folder is not null)
            _ = ScanAsync();
    }

    // ================================================================ ricerca dei file

    private async Task ScanAsync()
    {
        scanCts?.Cancel();
        var cts = scanCts = new CancellationTokenSource();
        string root = folder!;
        bool recursive = RecursiveBox.IsChecked == true;

        files.Clear();
        EmptyText.Text = "Ricerca dei file audio…";
        EmptyText.Visibility = Visibility.Visible;
        SummaryText.Text = "";
        AddButton.IsEnabled = false;

        List<string> found;
        bool truncated;
        try
        {
            (found, truncated) = await Task.Run(() => FindAudio(root, recursive, cts.Token), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (cts.IsCancellationRequested)
            return;

        foreach (string path in found)
        {
            string? sub = Path.GetDirectoryName(path);
            sub = sub is null || sub.Length <= root.TrimEnd('\\').Length ? "" : sub[(root.TrimEnd('\\').Length + 1)..];
            var choice = new FileChoice(path, sub);
            choice.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(FileChoice.IsChecked))
                    UpdateSummary();
            };
            files.Add(choice);
        }

        EmptyText.Visibility = files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = recursive
            ? "Nessun file audio in questa cartella né nelle sottocartelle."
            : "Nessun file audio in questa cartella. Prova \"Includi le sottocartelle\".";
        UpdateSummary(truncated);
        RevealFile();
        _ = LoadDurationsAsync(files.ToList(), cts.Token);
    }

    private static (List<string> Files, bool Truncated) FindAudio(string root, bool recursive, CancellationToken token)
    {
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };
        var result = new List<string>();
        bool truncated = false;

        void Walk(DirectoryInfo dir)
        {
            if (truncated)
                return;
            token.ThrowIfCancellationRequested();
            foreach (var f in dir.EnumerateFiles("*", options)
                         .Where(f => ExplorerSettings.IsVisible(f) && AudioFiles.Extensions.Contains(f.Extension))
                         .OrderBy(f => f.Name, LogicalComparer.Instance))
            {
                if (result.Count >= MaxFiles)
                {
                    truncated = true;
                    return;
                }

                result.Add(f.FullName);
            }

            if (!recursive)
                return;
            foreach (var sub in dir.EnumerateDirectories("*", options).Where(ExplorerSettings.IsVisible).OrderBy(d => d.Name, LogicalComparer.Instance))
                Walk(sub);
        }

        Walk(new DirectoryInfo(root));
        return (result, truncated);
    }

    private async Task LoadDurationsAsync(List<FileChoice> choices, CancellationToken token)
    {
        foreach (var choice in choices)
        {
            if (token.IsCancellationRequested)
                return;
            var duration = await Task.Run(() =>
            {
                if (Path.GetExtension(choice.Path).Equals(".flac", StringComparison.OrdinalIgnoreCase)
                    && FlacInfo.TryReadTotalFrames(choice.Path, out long frames, out int rate))
                    return TimeSpan.FromSeconds(frames / (double)rate);
                return ShellInfo.GetDuration(choice.Path);
            });
            if (token.IsCancellationRequested)
                return;
            choice.Duration = duration;
            UpdateSummary();
        }
    }

    private void RevealFile()
    {
        if (fileToReveal is null)
            return;
        var match = files.FirstOrDefault(f => f.Path.Equals(fileToReveal, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            FileList.SelectedItem = match;
            FileList.ScrollIntoView(match);
        }
    }

    private void UpdateSummary(bool truncated = false)
    {
        var chosen = files.Where(f => f.IsChecked).ToList();
        var total = TimeSpan.FromSeconds(chosen.Sum(f => f.Duration?.TotalSeconds ?? 0));
        string length = total > TimeSpan.Zero
            ? " · " + (total.TotalHours >= 1 ? total.ToString(@"h\:mm\:ss") : total.ToString(@"m\:ss"))
            : "";
        SummaryText.Text = files.Count == 0
            ? ""
            : $"{chosen.Count} di {files.Count} file selezionati{length}" + (truncated ? $" (mostrati i primi {MaxFiles})" : "");
        AddButton.IsEnabled = chosen.Count > 0;
        AddButton.Content = chosen.Count > 0 ? $"Aggiungi {chosen.Count} {(chosen.Count == 1 ? "brano" : "brani")}" : "Aggiungi alla playlist";
    }

    // ================================================================ comandi

    private void CheckAll_Click(object sender, RoutedEventArgs e) => SetChecked(files, true);

    private void CheckNone_Click(object sender, RoutedEventArgs e) => SetChecked(files, false);

    private static void SetChecked(IEnumerable<FileChoice> choices, bool value)
    {
        foreach (var choice in choices)
            choice.IsChecked = value;
    }

    /// <summary>Spazio: inverte la spunta dei file selezionati nell'elenco.</summary>
    private void FileList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space)
            return;
        var selected = FileList.SelectedItems.Cast<FileChoice>().ToList();
        if (selected.Count > 0)
            SetChecked(selected, !selected.All(c => c.IsChecked));
        e.Handled = true;
    }

    private void FileList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(FileList, source) is ListViewItem { DataContext: FileChoice choice })
            choice.IsChecked = !choice.IsChecked;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && AddButton.IsEnabled && !Browser.IsKeyboardFocusWithin)
        {
            Add_Click(sender, e);
            e.Handled = true;
        }
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        SelectedFiles.Clear();
        SelectedFiles.AddRange(files.Where(f => f.IsChecked).Select(f => f.Path));
        if (SelectedFiles.Count == 0)
            return;
        lastFolder = folder;
        DialogResult = true;
    }
}

/// <summary>Un file nell'elenco di anteprima.</summary>
public sealed class FileChoice : INotifyPropertyChanged
{
    private bool isChecked = true;
    private TimeSpan? duration;

    public FileChoice(string path, string subFolder)
    {
        Path = path;
        SubFolder = subFolder;
        Name = ExplorerSettings.HideFileExtensions ? System.IO.Path.GetFileNameWithoutExtension(path) : System.IO.Path.GetFileName(path);
        Icon = ShellIcons.ForExtension(System.IO.Path.GetExtension(path));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Path { get; }

    public string Name { get; }

    public string SubFolder { get; }

    public ImageSource? Icon { get; }

    public bool IsChecked
    {
        get => isChecked;
        set
        {
            if (isChecked == value)
                return;
            isChecked = value;
            OnChanged();
        }
    }

    public TimeSpan? Duration
    {
        get => duration;
        set
        {
            duration = value;
            OnChanged();
            OnChanged(nameof(DurationText));
        }
    }

    public string DurationText => duration is { } d ? (d.TotalHours >= 1 ? d.ToString(@"h\:mm\:ss") : d.ToString(@"m\:ss")) : "";

    private void OnChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
