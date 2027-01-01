using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CdWave.Core.Cd;
using CdWave.Core.Localization;
using CdWave.Player.Browser;
using CdWave.Player.Shell;
using Microsoft.Win32;

namespace CdWave.Player.Playlists;

/// <summary>
/// Pannello playlist: aggiungi (file, cartelle, CD, trascinamento), rimuovi, sposta, svuota, carica/salva M3U8,
/// modalità di ripetizione (nessuna → brano → playlist). La riproduzione la gestisce la finestra principale.
/// </summary>
public partial class PlaylistView : UserControl
{
    private const string MoveFormat = "AAP.PlaylistMove";

    private Point dragStart;
    private bool dragCandidate;
    private RepeatMode repeat = RepeatMode.Off;

    public PlaylistView()
    {
        InitializeComponent();
        List.ItemsSource = Items;
        Items.CollectionChanged += (_, _) => Renumber();
        UpdateRepeatButton();
    }

    /// <summary>Doppio click / Invio su un brano.</summary>
    public event Action<PlaylistItem>? PlayRequested;

    public event Action<RepeatMode>? RepeatModeChanged;

    /// <summary>"Rippa CD" premuto: chi lo gestisce sceglie l'unità.</summary>
    public event Action? RipRequested;

    /// <summary>"Converti", con i brani da spuntare: quelli selezionati se sono più d'uno, altrimenti tutti.</summary>
    public event Action<IReadOnlyList<PlaylistItem>>? ConvertRequested;

    public ObservableCollection<PlaylistItem> Items { get; } = new();

    /// <summary>Lettori CD condivisi (va impostato prima dell'uso).</summary>
    public CdLibrary Cds { get; set; } = null!;

    public FolderChanges? Changes { get; set; }

    public RepeatMode Repeat
    {
        get => repeat;
        set
        {
            repeat = value;
            UpdateRepeatButton();
            RepeatModeChanged?.Invoke(value);
        }
    }

    public PlaylistItem? Current => Items.FirstOrDefault(i => i.IsCurrent);

    public bool HasFocus => IsKeyboardFocusWithin;

    // ================================================================ API

    public void SetCurrent(PlaylistItem? item)
    {
        foreach (var i in Items)
            i.IsCurrent = ReferenceEquals(i, item);
        if (item is not null)
            List.ScrollIntoView(item);
    }

    /// <summary>Il brano dopo (o prima) di <paramref name="from"/>; con <paramref name="wrap"/> si ricomincia dall'altro capo.</summary>
    public PlaylistItem? Adjacent(PlaylistItem? from, int direction, bool wrap)
    {
        if (Items.Count == 0)
            return null;
        int index = from is null ? (direction > 0 ? -1 : Items.Count) : Items.IndexOf(from);
        if (from is not null && index < 0)
            index = direction > 0 ? Math.Max(-1, from.Number - 2) : from.Number - 1; // tolto dalla coda: si prosegue da dov'era
        int next = index + direction;
        if (next >= 0 && next < Items.Count)
            return Items[next];
        return wrap ? Items[direction > 0 ? 0 : Items.Count - 1] : null;
    }

    public PlaylistItem? Find(string key) => Items.FirstOrDefault(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    /// <summary>File e cartelle a cui è stato cambiato nome o posto: la coda li segue.</summary>
    public void MovePaths(string oldPath, string newPath)
    {
        foreach (var item in Items)
        {
            if (item.FilePath is { } path && PathChange.Apply(path, oldPath, newPath) is { } moved)
                item.MoveTo(moved);
        }
    }

    /// <summary>Aggiunge brani (in fondo o alla posizione indicata) e ne legge titoli e durate in background.</summary>
    public List<PlaylistItem> Add(IEnumerable<AudioRef> audio, int? at = null)
    {
        var added = audio.Select(PlaylistItem.FromAudio).ToList();
        Insert(added, at);
        return added;
    }

    public void Insert(IReadOnlyList<PlaylistItem> items, int? at = null)
    {
        int index = Math.Clamp(at ?? Items.Count, 0, Items.Count);
        foreach (var item in items)
            Items.Insert(index++, item);
        LoadDetails(items);
        ClearSortArrows();
        UpdateStatus();
    }

    /// <summary>File, cartelle (anche dalle sottocartelle, in ordine naturale) e i brani di altre playlist.</summary>
    public async Task AddPathsAsync(IEnumerable<string> paths, int? at = null)
    {
        var list = paths.ToList();
        var items = await Task.Run(() => list.SelectMany(ItemsIn).ToList());
        Insert(items, at);
    }

    private static IEnumerable<PlaylistItem> ItemsIn(string path)
    {
        if (Directory.Exists(path))
            return FolderNode.AudioFilesIn(path, recursive: true).Select(f => PlaylistItem.ForFile(f));
        if (!File.Exists(path))
            return [];
        if (!M3u.IsPlaylist(path))
            return AudioFiles.IsSupported(path) ? [PlaylistItem.ForFile(path)] : [];
        try
        {
            return M3u.Load(path);
        }
        catch (Exception)
        {
            return []; // playlist illeggibile
        }
    }

    /// <summary>Le tracce audio del CD nell'unità indicata (o nella prima unità CD).</summary>
    public async Task AddCdAsync(char? letter = null, int? at = null)
    {
        var drives = letter is { } l ? [l] : DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.CDRom).Select(d => d.Name[0]).ToList();
        foreach (char drive in drives)
        {
            var cd = await Task.Run(() =>
            {
                try
                {
                    return Cds.OpenDrive(drive);
                }
                catch (Exception)
                {
                    return null;
                }
            });
            if (cd is null)
                continue;
            Add(cd.Tracks.Where(t => t.IsAudio).Select(t => AudioRef.FromCd(cd, t)), at);
            return;
        }

        StatusText.Text = L.T("cd.none");
    }

    public void SaveTo(string path) => M3u.Save(path, Items);

    /// <summary>Mette questi brani al posto di quelli che ci sono.</summary>
    public void Replace(IReadOnlyList<PlaylistItem> items)
    {
        Items.Clear();
        Insert(items);
    }

    // ================================================================ comandi

    /// <summary>Riproduce la playlist dal primo brano.</summary>
    public void PlayAll()
    {
        if (Items.Count == 0)
        {
            StatusText.Text = L.T("playlist.emptyHint");
            return;
        }

        List.SelectedItem = Items[0];
        PlayRequested?.Invoke(Items[0]);
    }

    private void PlayAll_Click(object sender, RoutedEventArgs e) => PlayAll();

    private void AddFiles_Click(object sender, RoutedEventArgs e) => AddFilesDialog();

    private void AddFolder_Click(object sender, RoutedEventArgs e) => AddFolderDialog();

    public void AddFilesDialog()
    {
        var dialog = new OpenFileDialog { Title = L.T("menu.addToPlaylist"), Filter = AudioFiles.DialogFilter, Multiselect = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            _ = AddPathsAsync(dialog.FileNames);
    }

    /// <summary>Finestra con l'albero delle cartelle e l'anteprima dei file audio che verranno aggiunti.</summary>
    public void AddFolderDialog()
    {
        var picker = new FolderPickerWindow(Cds, Changes) { Owner = Window.GetWindow(this) };
        if (picker.ShowDialog() == true && picker.SelectedFiles.Count > 0)
            Add(picker.SelectedFiles.Select(AudioRef.FromFile));
    }

    private void AddCd_Click(object sender, RoutedEventArgs e) => _ = AddCdAsync();

    private void Rip_Click(object sender, RoutedEventArgs e) => RipRequested?.Invoke();

    private void Convert_Click(object sender, RoutedEventArgs e) => RequestConversion();

    /// <summary>Converte i brani della coda in un altro formato: la finestra li mostra tutti, da scegliere con le spunte.</summary>
    public void RequestConversion()
    {
        if (Items.Count == 0)
            StatusText.Text = L.T("playlist.emptyHint");
        else
            ConvertRequested?.Invoke(List.SelectedItems.Count > 1 ? Items.Where(List.SelectedItems.Contains).ToList() : Items.ToList());
    }

    private void Remove_Click(object sender, RoutedEventArgs e) => RemoveSelected();

    private void MoveUp_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);

    private void MoveDown_Click(object sender, RoutedEventArgs e) => MoveSelected(+1);

    private void Clear_Click(object sender, RoutedEventArgs e) => ClearAll();

    private void Load_Click(object sender, RoutedEventArgs e) => LoadDialog();

    private void Save_Click(object sender, RoutedEventArgs e) => SaveDialog();

    private void Repeat_Click(object sender, RoutedEventArgs e) =>
        Repeat = Repeat switch { RepeatMode.Off => RepeatMode.One, RepeatMode.One => RepeatMode.All, _ => RepeatMode.Off };

    public void ClearAll()
    {
        if (Items.Count > 0 && MessageBox.Show(Window.GetWindow(this)!, L.T("playlist.clearQuestion"), AppInfo.Name,
                MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
        {
            Items.Clear();
            UpdateStatus();
        }
    }

    public async void LoadDialog()
    {
        var dialog = new OpenFileDialog { Title = L.T("playlist.loadTitle"), Filter = $"Playlist|*.m3u8;*.m3u|{L.T("filter.all")}|*.*" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            return;
        try
        {
            Replace(await Task.Run(() => M3u.Load(dialog.FileName)));
        }
        catch (Exception ex)
        {
            StatusText.Text = L.T("playlist.unreadable", ex.Message);
        }
    }

    public void SaveDialog()
    {
        var dialog = new SaveFileDialog
        {
            Title = L.T("playlist.saveTitle"),
            Filter = "Playlist M3U8|*.m3u8",
            FileName = "Playlist.m3u8",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            return;
        try
        {
            SaveTo(dialog.FileName);
            StatusText.Text = L.T("playlist.saved", dialog.FileName);
        }
        catch (Exception ex)
        {
            StatusText.Text = L.T("status.saveFailed", ex.Message);
        }
    }

    private void RemoveSelected()
    {
        foreach (var item in List.SelectedItems.Cast<PlaylistItem>().ToList())
            Items.Remove(item);
        UpdateStatus();
    }

    /// <summary>Menu del tasto destro sui brani della coda.</summary>
    private void List_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        bool any = List.SelectedItems.Count > 0;
        MenuPlay.IsEnabled = List.SelectedItems.Count == 1;
        MenuRemove.IsEnabled = any;
        MenuShow.IsEnabled = List.SelectedItem is PlaylistItem { IsCd: false };
        MenuConvert.IsEnabled = Items.Count > 0;
    }

    private void MenuPlay_Click(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is PlaylistItem item)
            PlayRequested?.Invoke(item);
    }

    private void MenuShow_Click(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is PlaylistItem { FilePath: { } path })
            ShellActions.ShowInExplorer(path);
    }

    private void MoveSelected(int direction)
    {
        var selected = List.SelectedItems.Cast<PlaylistItem>().OrderBy(i => Items.IndexOf(i)).ToList();
        if (selected.Count == 0)
            return;
        if (direction > 0)
            selected.Reverse();
        foreach (var item in selected)
        {
            int index = Items.IndexOf(item);
            int target = index + direction;
            if (target < 0 || target >= Items.Count || selected.Contains(Items[target]))
                return; // il blocco è già in cima / in fondo
            Items.Move(index, target);
        }

        ClearSortArrows();

        List.ScrollIntoView(selected[0]);
    }

    private void UserControl_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        switch (key)
        {
            case Key.Delete when List.IsKeyboardFocusWithin:
                RemoveSelected();
                break;
            case Key.Enter when List.SelectedItem is PlaylistItem item:
                PlayRequested?.Invoke(item);
                break;
            case Key.Up when alt:
                MoveSelected(-1);
                break;
            case Key.Down when alt:
                MoveSelected(+1);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemFrom(e.OriginalSource) is { } item)
            PlayRequested?.Invoke(item);
    }

    // ================================================================ trascinamento

    private void List_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        dragStart = e.GetPosition(null);
        dragCandidate = ItemFrom(e.OriginalSource) is not null;
    }

    private void List_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!dragCandidate || e.LeftButton != MouseButtonState.Pressed)
            return;
        var delta = e.GetPosition(null) - dragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        dragCandidate = false;
        var selected = List.SelectedItems.Cast<PlaylistItem>().OrderBy(i => Items.IndexOf(i)).ToList();
        if (selected.Count > 0)
            DragDrop.DoDragDrop(List, new DataObject(MoveFormat, selected), DragDropEffects.Move);
    }

    private void List_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(MoveFormat) ? DragDropEffects.Move
            : e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(BrowserView.CdTracksFormat) ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void List_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        int at = DropIndex(e);

        if (e.Data.GetData(MoveFormat) is List<PlaylistItem> moving)
        {
            // Riordino: si tolgono e si reinseriscono alla posizione di rilascio.
            int before = moving.Count(i => Items.IndexOf(i) < at);
            foreach (var item in moving)
                Items.Remove(item);
            at = Math.Clamp(at - before, 0, Items.Count);
            foreach (var item in moving)
                Items.Insert(at++, item);
            ClearSortArrows();
            List.SelectedItems.Clear();
            foreach (var item in moving)
                List.SelectedItems.Add(item);
            return;
        }

        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            _ = AddPathsAsync(paths, at);
            return;
        }

        if (e.Data.GetData(BrowserView.CdTracksFormat) is string cdTracks)
            _ = AddCdTracksAsync(cdTracks, at);
    }

    /// <summary>"E:3" (una traccia) oppure "E:*" (tutto il disco).</summary>
    private async Task AddCdTracksAsync(string spec, int at)
    {
        char letter = spec[0];
        string which = spec[(spec.IndexOf(':') + 1)..];
        if (which == "*")
        {
            await AddCdAsync(letter, at);
            return;
        }

        if (int.TryParse(which, out int number) && Cds.GetDrive(letter) is { } drive
            && drive.Tracks.FirstOrDefault(t => t.Number == number) is { IsAudio: true } track)
            Add([AudioRef.FromCd(drive, track)], at);
    }

    private int DropIndex(DragEventArgs e)
    {
        if (ItemFrom(e.OriginalSource) is { } over && List.ItemContainerGenerator.ContainerFromItem(over) is ListViewItem container)
        {
            int index = Items.IndexOf(over);
            return e.GetPosition(container).Y > container.ActualHeight / 2 ? index + 1 : index;
        }

        return Items.Count;
    }

    // ================================================================ dettagli

    /// <summary>Titoli ("Artista – Titolo") e durate dai tag dei file, in background.</summary>
    private void LoadDetails(IReadOnlyList<PlaylistItem> items)
    {
        var files = items.Where(i => !i.IsCd).ToList();
        if (files.Count == 0)
            return;
        _ = Task.Run(() =>
        {
            foreach (var item in files)
            {
                DateTime? modified = File.Exists(item.FilePath!) ? File.GetLastWriteTime(item.FilePath!) : null;
                var tags = ShellInfo.GetMusicTags(item.FilePath!);
                var duration = item.Duration ?? ShellInfo.GetDuration(item.FilePath!);
                if (Path.GetExtension(item.FilePath!).Equals(".flac", StringComparison.OrdinalIgnoreCase)
                    && FlacInfo.TryReadTotalFrames(item.FilePath!, out long frames, out int rate))
                    duration = TimeSpan.FromSeconds(frames / (double)rate);

                Dispatcher.InvokeAsync(() =>
                {
                    if (tags?.DisplayTitle is { } title)
                        item.Title = title;
                    item.Duration = duration;
                    item.Modified = modified;
                    UpdateStatus();
                });
            }
        });
    }

    // ================================================================ ordinamento

    public enum SortKey
    {
        Title,
        Duration,
        Modified,
    }

    private SortKey? sortKey;
    private bool sortDescending;

    /// <summary>Click su un'intestazione: riordina la playlist; un secondo click sulla stessa inverte l'ordine.</summary>
    private void Header_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader { Column: { } column })
            return;
        SortKey? key = KeyOf(column);
        if (key is { } k)
            SortBy(k, sortKey == k ? !sortDescending : k == SortKey.Modified);
    }

    /// <summary>
    /// Riordina la playlist (l'ordine nuovo resta, anche nel file salvato). Le date mancanti (tracce CD) vanno in fondo.
    /// Per la data il primo click mette prima i file più recenti.
    /// </summary>
    public void SortBy(SortKey key, bool descending)
    {
        if (Items.Count < 2)
            return;

        int Compare(PlaylistItem a, PlaylistItem b)
        {
            int result = key switch
            {
                SortKey.Title => LogicalComparer.Instance.Compare(a.Title, b.Title),
                SortKey.Duration => Nullable.Compare(a.Duration, b.Duration),
                _ => Nullable.Compare(ModifiedOf(a), ModifiedOf(b)),
            };
            return descending ? -result : result;
        }

        // Ordinamento stabile: a parità resta l'ordine attuale. Le voci senza valore restano in fondo in entrambi i versi.
        var sorted = Items
            .Select((item, index) => (item, index))
            .OrderBy(x => HasValue(x.item, key) ? 0 : 1)
            .ThenBy(x => x.item, Comparer<PlaylistItem>.Create(Compare))
            .ThenBy(x => x.index)
            .Select(x => x.item)
            .ToList();
        var selected = List.SelectedItems.Cast<PlaylistItem>().ToList();
        for (int i = 0; i < sorted.Count; i++)
        {
            int from = Items.IndexOf(sorted[i]);
            if (from != i)
                Items.Move(from, i);
        }

        foreach (var item in selected)
            List.SelectedItems.Add(item);
        sortKey = key;
        sortDescending = descending;
        UpdateSortArrows();
        if (Current is { } current)
            List.ScrollIntoView(current);
    }

    private static DateTime? ModifiedOf(PlaylistItem item)
    {
        if (item.Modified is null && item.FilePath is { } path && File.Exists(path))
            item.Modified = File.GetLastWriteTime(path);
        return item.Modified;
    }

    private static bool HasValue(PlaylistItem item, SortKey key) => key switch
    {
        SortKey.Duration => item.Duration is not null,
        SortKey.Modified => ModifiedOf(item) is not null,
        _ => true,
    };

    private SortKey? KeyOf(GridViewColumn column) =>
        column == TitleColumn ? SortKey.Title : column == DurationColumn ? SortKey.Duration : column == ModifiedColumn ? SortKey.Modified : null;

    private void UpdateSortArrows()
    {
        foreach (var column in new[] { TitleColumn, DurationColumn, ModifiedColumn })
        {
            string name = ((string)column.Header).TrimEnd(' ', '▲', '▼');
            column.Header = sortKey is { } key && KeyOf(column) == key ? $"{name} {(sortDescending ? "▼" : "▲")}" : name;
        }
    }

    /// <summary>Dopo uno spostamento a mano l'ordine non è più quello della colonna: si tolgono le frecce.</summary>
    private void ClearSortArrows()
    {
        if (sortKey is null)
            return;
        sortKey = null;
        UpdateSortArrows();
    }

    private void Renumber()
    {
        for (int i = 0; i < Items.Count; i++)
            Items[i].Number = i + 1;
    }

    private void UpdateStatus()
    {
        if (Items.Count == 0)
        {
            StatusText.Text = L.T("playlist.dropHint");
            return;
        }

        var total = TimeSpan.FromSeconds(Items.Sum(i => i.Duration?.TotalSeconds ?? 0));
        StatusText.Text = L.N("count.songs", Items.Count) + $" · {(total.TotalHours >= 1 ? total.ToString(@"h\:mm\:ss") : total.ToString(@"m\:ss"))}";
    }

    private void UpdateRepeatButton()
    {
        (string glyph, string tip, bool on) = repeat switch
        {
            RepeatMode.One => ("", L.T("repeat.oneTip"), true),
            RepeatMode.All => ("", L.T("repeat.allTip"), true),
            _ => ("", L.T("repeat.offTip"), false),
        };
        RepeatButton.Content = glyph;
        RepeatButton.ToolTip = tip;
        RepeatButton.Foreground = on ? new SolidColorBrush(Color.FromRgb(0x7D, 0xEB, 0xA8)) : new SolidColorBrush(Color.FromRgb(0x77, 0x77, 0x77));
        RepeatButton.Background = on ? new SolidColorBrush(Color.FromRgb(0x1E, 0x6B, 0x45)) : Brushes.Transparent;
    }

    private PlaylistItem? ItemFrom(object source) =>
        source is Visual visual && ItemsControl.ContainerFromElement(List, visual) is ListViewItem item
            ? item.DataContext as PlaylistItem
            : null;
}
