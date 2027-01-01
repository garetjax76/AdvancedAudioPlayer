using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CdWave.Core.Cd;
using CdWave.Core.Localization;
using Microsoft.Win32;

namespace CdWave.Player;

/// <summary>
/// Quali brani salvare, in che formato e dove: serve sia per rippare un CD sia per convertire i brani della playlist.
/// La cartella può essere nuova (le si dà il nome qui) oppure, per i file, la stessa di ogni originale.
/// </summary>
public partial class SaveTracksWindow : Window
{
    private readonly IReadOnlyList<TrackJob> jobs;
    private readonly string buttonKey;
    private string parentFolder;

    private SaveTracksWindow(IReadOnlyList<TrackJob> jobs, IReadOnlyList<SaveFormat> formats, SaveFormat format,
        string buttonKey, string parentFolder, string newFolder, bool createFolder)
    {
        InitializeComponent();
        this.jobs = jobs;
        this.buttonKey = buttonKey;
        this.parentFolder = parentFolder;
        foreach (var job in jobs)
            job.PropertyChanged += (_, _) => UpdateSummary();
        TrackList.ItemsSource = jobs;
        FormatBox.ItemsSource = formats;
        FormatBox.SelectedItem = format;
        NewFolderName.Text = newFolder;
        NewFolderBox.IsChecked = createFolder;
        OtherFolderButton.IsChecked = true;
        UpdateFolder();
        UpdateSummary();
    }

    /// <summary>I brani spuntati con il file in cui salvarli, dopo la conferma.</summary>
    public IReadOnlyList<(TrackJob Job, string Path)> Targets { get; private set; } = [];

    public SaveFormat Format => (SaveFormat)FormatBox.SelectedItem;

    /// <summary>Rip: le tracce del disco, in una cartella nuova con il nome dell'album dentro Musica.</summary>
    public static SaveTracksWindow ForCd(CdDrive drive, string? formatLabel)
    {
        string suggested = TrackNames.SuggestFolder(drive);
        var jobs = drive.Tracks.Where(t => t.IsAudio).Select(t => TrackJob.FromCd(drive, t)).ToList();
        var formats = AudioSaver.CdFormats;
        var window = new SaveTracksWindow(jobs, formats, formats.FirstOrDefault(f => f.Label == formatLabel) ?? formats[0],
            "rip.button", Path.GetDirectoryName(suggested)!, Path.GetFileName(suggested), createFolder: true)
        {
            Title = L.T("rip.title"),
        };
        window.HeaderText.Text = CdTitle(drive);
        window.DetailColumn.Header = L.T("column.artist");
        window.SameFolderButton.Visibility = Visibility.Collapsed;
        return window;
    }

    /// <summary>Conversione: i brani della playlist, di solito accanto agli originali.</summary>
    public static SaveTracksWindow ForPlaylist(IReadOnlyList<TrackJob> jobs, string? formatLabel)
    {
        var formats = AudioSaver.AvailableFormats;
        var format = formats.FirstOrDefault(f => f.Label == formatLabel) ?? formats.FirstOrDefault(f => f.Label == "MP3 192 kbps") ?? formats[0];
        string folder = jobs.Select(j => Path.GetDirectoryName(j.SourcePath)).FirstOrDefault(f => f is not null)
                        ?? Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        var window = new SaveTracksWindow(jobs, formats, format, "convert.button", folder, format.Extension.TrimStart('.').ToUpperInvariant(), createFolder: false)
        {
            Title = L.T("convert.title"),
        };
        window.HeaderText.Text = L.T("convert.header");
        window.DetailColumn.Header = L.T("column.file");
        if (jobs.Any(j => j.IsCd))
            window.SameFolderButton.Visibility = Visibility.Collapsed; // una traccia CD non ha una cartella
        else
            window.SameFolderButton.IsChecked = true;
        return window;
    }

    public static string CdTitle(CdDrive drive) => drive.CdText is { AlbumTitle: { } album } text
        ? album + (text.AlbumPerformer is { } artist ? " — " + artist : "")
        : $"{L.T("cd.audioDrive", drive.Letter)} · {L.N("count.tracks", drive.Tracks.Count(t => t.IsAudio))}";

    private bool InSameFolder => SameFolderButton.IsChecked == true;

    private bool CreatesFolder => NewFolderBox.IsChecked == true && NewFolderName.Text.Trim().Length > 0;

    /// <summary>La cartella scelta, con quella nuova se richiesta (verrà creata al momento di salvare).</summary>
    private string Folder => CreatesFolder ? Path.Combine(parentFolder, TrackNames.Safe(NewFolderName.Text)) : parentFolder;

    private void UpdateFolder()
    {
        ParentText.Text = parentFolder;
        ParentText.ToolTip = parentFolder;
        FolderText.Text = "→ " + Folder;
        FolderText.ToolTip = Folder;
        NewFolderPanel.IsEnabled = !InSameFolder;
        NewFolderPanel.Opacity = InSameFolder ? 0.4 : 1;
        NewFolderName.IsEnabled = NewFolderBox.IsChecked == true;
        FolderText.Visibility = InSameFolder || !CreatesFolder ? Visibility.Hidden : Visibility.Visible;
    }

    private void UpdateSummary()
    {
        var chosen = jobs.Where(j => j.IsChecked).ToList();
        var total = TimeSpan.FromSeconds(chosen.Sum(j => j.Duration?.TotalSeconds ?? 0));
        SummaryText.Text = L.N("tracks.chosen", jobs.Count, chosen.Count)
                           + $" · {(total.TotalHours >= 1 ? total.ToString(@"h\:mm\:ss") : total.ToString(@"m\:ss"))}";
        SaveButton.IsEnabled = chosen.Count > 0;
        SaveButton.Content = chosen.Count == 0 ? L.T(buttonKey) : L.N(buttonKey, chosen.Count);
        SizeText.Text = FormatBox.SelectedItem is SaveFormat format && total > TimeSpan.Zero ? L.T("save.size", SizeOf(format.EstimateBytes(total))) : "";
    }

    private static string SizeOf(double bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (1L << 30):0.0} GB",
        >= 10 << 20 => $"{bytes / (1 << 20):0} MB",
        _ => $"{Math.Max(0.1, bytes / (1 << 20)):0.0} MB",
    };

    private void CheckAll_Click(object sender, RoutedEventArgs e) => SetChecked(jobs, true);

    private void CheckNone_Click(object sender, RoutedEventArgs e) => SetChecked(jobs, false);

    private static void SetChecked(IEnumerable<TrackJob> items, bool value)
    {
        foreach (var item in items)
            item.IsChecked = value;
    }

    /// <summary>Spazio: inverte la spunta dei brani selezionati.</summary>
    private void TrackList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space)
            return;
        var selected = TrackList.SelectedItems.Cast<TrackJob>().ToList();
        if (selected.Count > 0)
            SetChecked(selected, !selected.All(j => j.IsChecked));
        e.Handled = true;
    }

    private void TrackList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(TrackList, source) is ListViewItem { DataContext: TrackJob job })
            job.IsChecked = !job.IsChecked;
    }

    private void FormatBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (jobs is not null)
            UpdateSummary();
    }

    private void Destination_Changed(object sender, RoutedEventArgs e)
    {
        if (parentFolder is not null)
            UpdateFolder();
    }

    private void NewFolderName_TextChanged(object sender, TextChangedEventArgs e) => Destination_Changed(sender, e);

    private void ChangeFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = L.T("save.chooseFolder"), InitialDirectory = Directory.Exists(parentFolder) ? parentFolder : null };
        if (dialog.ShowDialog(this) == true)
            UseFolder(dialog.FolderName);
    }

    /// <summary>Salva in questa cartella (scelta con "Cambia…").</summary>
    internal void UseFolder(string folder)
    {
        parentFolder = folder;
        OtherFolderButton.IsChecked = true;
        UpdateFolder();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var chosen = jobs.Where(j => j.IsChecked).ToList();
        if (chosen.Count == 0)
            return;

        var wanted = chosen.Select(j => Path.Combine(InSameFolder ? Path.GetDirectoryName(j.SourcePath)! : Folder, j.FileName + Format.Extension)).ToList();
        var existing = wanted.Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).ToList();
        var choice = existing.Count == 0 ? ExistingFileChoice.Number : ExistingFilesWindow.Ask(this, existing);
        if (choice == ExistingFileChoice.Cancel)
            return;

        var paths = TrackNames.Plan(wanted, choice == ExistingFileChoice.Overwrite, File.Exists);
        Targets = chosen.Zip(paths).ToList();
        DialogResult = true;
    }
}
