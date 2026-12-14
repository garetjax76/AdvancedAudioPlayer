using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CdWave.Core.Cd;

namespace CdWave.Player;

/// <summary>Prima del ripping: quali tracce salvare e in quale cartella.</summary>
public partial class RipTracksWindow : Window
{
    private readonly List<RipChoice> choices;
    private readonly string subFolder;
    private string parentFolder;

    public RipTracksWindow(CdDrive drive)
    {
        InitializeComponent();
        var text = drive.CdText;
        choices = drive.Tracks.Where(t => t.IsAudio).Select(t => new RipChoice(
            t,
            text?.Get(t.Number)?.Title ?? $"Traccia {t.Number:00}",
            text?.Get(t.Number)?.Performer ?? "")).ToList();
        foreach (var choice in choices)
            choice.PropertyChanged += (_, _) => UpdateSummary();
        TrackList.ItemsSource = choices;

        HeaderText.Text = text?.AlbumTitle is { } album
            ? $"{album}{(text.AlbumPerformer is { } artist ? " — " + artist : "")}"
            : $"CD audio · unità {drive.Letter}: · {choices.Count} tracce";

        // Proposta: Musica\<album> (o "CD audio <data>"); con "Cambia…" si sceglie dove mettere quella sottocartella.
        string suggested = CdRipper.SuggestFolder(drive);
        parentFolder = Path.GetDirectoryName(suggested)!;
        subFolder = Path.GetFileName(suggested);
        UpdateFolder();
        UpdateSummary();
    }

    /// <summary>Le tracce spuntate, in ordine.</summary>
    public List<CdTrack> SelectedTracks => choices.Where(c => c.IsChecked).Select(c => c.Track).ToList();

    /// <summary>Cartella in cui salvare (viene creata).</summary>
    public string Folder => Path.Combine(parentFolder, subFolder);

    private void UpdateFolder() => FolderText.Text = Folder;

    private void UpdateSummary()
    {
        var chosen = choices.Where(c => c.IsChecked).ToList();
        var total = TimeSpan.FromSeconds(chosen.Sum(c => c.Track.Duration.TotalSeconds));
        SummaryText.Text = $"{chosen.Count} di {choices.Count} tracce · {(total.TotalHours >= 1 ? total.ToString(@"h\:mm\:ss") : total.ToString(@"m\:ss"))}";
        RipButton.IsEnabled = chosen.Count > 0;
        RipButton.Content = chosen.Count switch
        {
            0 => "Rippa",
            1 => "Rippa 1 traccia",
            _ => $"Rippa {chosen.Count} tracce",
        };
    }

    private void CheckAll_Click(object sender, RoutedEventArgs e) => SetChecked(choices, true);

    private void CheckNone_Click(object sender, RoutedEventArgs e) => SetChecked(choices, false);

    private static void SetChecked(IEnumerable<RipChoice> items, bool value)
    {
        foreach (var item in items)
            item.IsChecked = value;
    }

    /// <summary>Spazio: inverte la spunta delle tracce selezionate.</summary>
    private void TrackList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space)
            return;
        var selected = TrackList.SelectedItems.Cast<RipChoice>().ToList();
        if (selected.Count > 0)
            SetChecked(selected, !selected.All(c => c.IsChecked));
        e.Handled = true;
    }

    private void TrackList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(TrackList, source) is ListViewItem { DataContext: RipChoice choice })
            choice.IsChecked = !choice.IsChecked;
    }

    private void ChangeFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = $"Dove salvare le tracce (verrà creata la sottocartella \"{subFolder}\")",
            InitialDirectory = Directory.Exists(parentFolder) ? parentFolder : null,
        };
        if (dialog.ShowDialog(this) != true)
            return;
        parentFolder = dialog.FolderName;
        UpdateFolder();
    }

    private void Rip_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedTracks.Count > 0)
            DialogResult = true;
    }
}

/// <summary>Una traccia nell'elenco di scelta.</summary>
public sealed class RipChoice(CdTrack track, string title, string artist) : INotifyPropertyChanged
{
    private bool isChecked = true;

    public event PropertyChangedEventHandler? PropertyChanged;

    public CdTrack Track { get; } = track;

    public int Number => Track.Number;

    public string Title { get; } = title;

    public string Artist { get; } = artist;

    public string DurationText => Track.Duration.ToString(@"m\:ss");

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

    private void OnChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
