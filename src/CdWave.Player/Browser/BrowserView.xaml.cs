using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CdWave.Core.Cd;
using CdWave.Core.Localization;
using CdWave.Player.Shell;

namespace CdWave.Player.Browser;

/// <summary>
/// Albero in stile Esplora risorse (Accesso rapido, Questo PC) con i file audio supportati e le tracce
/// dei CD come foglie. Selezionare un brano lo apre subito; dal menu del tasto destro (o trascinando)
/// si aggiungono brani e intere cartelle alla playlist.
/// </summary>
public partial class BrowserView : UserControl, IDisposable
{
    /// <summary>Formato di trascinamento delle tracce CD: righe "E:3" (o "E:*" per tutto il disco).</summary>
    public const string CdTracksFormat = "AAP.CdTracks";

    private readonly ObservableCollection<FolderNode> roots = new();
    private readonly DispatcherTimer changesTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly object changesLock = new();
    private readonly HashSet<string> dirtyFolders = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Old, string New)> renames = new();
    private volatile HashSet<string> loadedFolders = new(StringComparer.OrdinalIgnoreCase);
    private FolderChanges? changes;
    private bool everythingDirty;
    private bool applyingChanges;
    private long lastUnwatchedRefresh;
    private FolderNode quickAccessNode = null!;
    private FolderNode thisPcNode = null!;
    private string thisPcName = L.T("tree.thisPc");
    private FolderNode? selectedNode;
    private FolderNode? lastAudioNode;
    private FolderNode? contextNode;
    private FolderNode? dragNode;
    private Point dragStart;
    private bool suppressSelection;
    private int revealId;

    public BrowserView()
    {
        InitializeComponent();
        FolderTree.ContextMenu = new ContextMenu();
        changesTimer.Tick += (_, _) =>
        {
            changesTimer.Stop();
            _ = ApplyChangesAsync();
        };
        BuildTree();
        FolderTree.ItemsSource = roots;
    }

    /// <summary>Selezionato un brano (frecce, click): si apre subito.</summary>
    public event Action<AudioRef>? AudioSelected;

    /// <summary>Invio o doppio click su un brano.</summary>
    public event Action<AudioRef>? AudioActivated;

    /// <summary>"Aggiungi alla playlist" dal menu o da una cartella intera.</summary>
    public event Action<IReadOnlyList<AudioRef>>? AddToPlaylist;

    /// <summary>"Rippa CD…" su un'unità CD.</summary>
    public event Action<CdDrive>? RipRequested;

    /// <summary>Lettori CD condivisi con playlist e riproduzione (va impostato prima dell'uso).</summary>
    public CdLibrary Cds { get; set; } = null!;

    /// <summary>Da chi sapere che file e cartelle sono cambiati (condiviso tra le finestre).</summary>
    public FolderChanges? Changes
    {
        get => changes;
        set
        {
            Subscribe(false);
            changes = value;
            Subscribe(true);
        }
    }

    /// <summary>Cartella del nodo selezionato (null = Questo PC).</summary>
    public string? CurrentFolder { get; private set; }

    public bool IsTreeFocused => FolderTree.IsKeyboardFocusWithin;

    public bool IsDragSource { get; private set; }

    /// <summary>Usato come selettore in una finestra di dialogo: niente menu del tasto destro e niente trascinamento.</summary>
    public bool IsPicker { get; set; }

    /// <summary>Il nodo selezionato è cambiato (cartella, file, traccia CD).</summary>
    public event Action<FolderNode>? NodeSelected;

    // ================================================================ navigazione

    /// <summary>Apre un percorso qualsiasi (barra degli indirizzi, riga di comando, trascinamento): lo mostra nell'albero.</summary>
    public async void OpenPath(string text, bool notify = true)
    {
        string path = Environment.ExpandEnvironmentVariables(text.Trim().Trim('"'));
        if (path.Length == 0)
            return;

        int kind;
        try
        {
            path = Path.GetFullPath(path);
            kind = await Task.Run(() => File.Exists(path) ? 1 : Directory.Exists(path) ? 2 : 0);
        }
        catch (Exception)
        {
            kind = 0;
        }

        if (kind == 0)
        {
            AddressBox.Text = L.T("tree.pathNotFound", path);
            return;
        }

        await RevealAsync(path, notify);
    }

    /// <summary>
    /// Espande l'albero fino al percorso (cartella o file) e lo seleziona, come Esplora risorse.
    /// Parte dal nodo di "Questo PC" più vicino (Musica, Download… oppure l'unità).
    /// </summary>
    public async Task RevealAsync(string? path, bool notify = false)
    {
        int id = ++revealId;
        if (path is null)
        {
            Select(thisPcNode, notify: false);
            return;
        }

        await thisPcNode.EnsureChildrenAsync();
        var node = ClosestAncestor(thisPcNode.Children, path);
        while (node is not null && id == revealId && !SamePath(node.Path, path))
        {
            node.IsExpanded = true;
            await node.EnsureChildrenAsync();
            var next = ClosestAncestor(node.Children, path);
            if (next is null)
            {
                await node.ReloadAsync(); // appena creata: l'albero non l'ha ancora vista
                next = ClosestAncestor(node.Children, path);
            }

            if (next is null)
                break; // cartella nascosta o non leggibile: ci si ferma all'ultima trovata
            node = next;
        }

        if (node is not null && id == revealId)
        {
            thisPcNode.IsExpanded = true;
            Select(node, notify);
        }
    }

    /// <summary>Seleziona il brano precedente/successivo nella stessa cartella dell'ultimo aperto dall'albero.</summary>
    public bool SelectAdjacentAudio(string? currentKey, int direction)
    {
        var current = currentKey is null ? lastAudioNode : FindLoaded(currentKey) ?? lastAudioNode;
        if (current?.Parent is not { } parent)
            return false;
        var siblings = parent.Children.Where(c => c.IsAudio).ToList();
        int index = siblings.IndexOf(current);
        int next = index + direction;
        if (index < 0 || next < 0 || next >= siblings.Count)
            return false;
        Select(siblings[next], notify: true);
        return true;
    }

    /// <summary>Rimette la selezione su un brano (per chiave) senza aprirlo.</summary>
    public void RestoreSelection(string? key)
    {
        if (key is not null && FindLoaded(key) is { } node)
            Select(node, notify: false);
    }

    /// <summary>Rilegge una cartella già caricata nell'albero (es. dopo aver salvato un file lì).</summary>
    public async Task RefreshFolderAsync(string folder)
    {
        // Può comparire due volte: in Accesso rapido e sotto Questo PC.
        foreach (var node in Nodes().Where(n => n.IsLoaded && n.Kind != NodeKind.Group && SamePath(n.Path, folder)).ToList())
            await node.ReloadAsync();
    }

    /// <summary>Le tracce audio di un'unità CD (apre il lettore e rilegge la TOC).</summary>
    public async Task<CdDrive?> OpenCdAsync(char letter)
    {
        try
        {
            return await Task.Run(() => Cds.OpenDrive(letter));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void Select(FolderNode node, bool notify)
    {
        suppressSelection = true;
        node.IsSelected = true;
        suppressSelection = false;
        OnNodeSelected(node, notify);
    }

    private void OnNodeSelected(FolderNode node, bool notify)
    {
        string? folder = node.Kind switch
        {
            NodeKind.File => Path.GetDirectoryName(node.Path),
            NodeKind.CdTrack => $"{node.Drive!.Letter}:\\",
            NodeKind.Group => null,
            _ => node.Path,
        };
        selectedNode = node;
        CurrentFolder = folder;
        NodeSelected?.Invoke(node);
        AddressBox.Text = node.Kind == NodeKind.File ? node.Path : folder ?? (node == quickAccessNode ? node.Name : thisPcName);
        UpButton.IsEnabled = node.Parent is not null;

        if (node.IsAudio)
        {
            lastAudioNode = node;
            if (notify && node.ToAudioRef() is { } audio)
                AudioSelected?.Invoke(audio);
        }
    }

    /// <summary>Un nodo già caricato con questa chiave (percorso o traccia CD), cercato in tutto l'albero.</summary>
    private FolderNode? FindLoaded(string key) => Nodes().FirstOrDefault(node =>
        node.Kind != NodeKind.Placeholder && node.Kind != NodeKind.Group && node.Key.Equals(key, StringComparison.OrdinalIgnoreCase)
        && (node.Parent?.Parent is not null || node.Parent == thisPcNode || node.IsAudio));

    /// <summary>Tutti i nodi già caricati.</summary>
    private IEnumerable<FolderNode> Nodes()
    {
        var stack = new Stack<FolderNode>(roots);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            yield return node;
            foreach (var child in node.Children)
                stack.Push(child);
        }
    }

    private static FolderNode? ClosestAncestor(IEnumerable<FolderNode> nodes, string path) =>
        nodes.Where(n => n.Path is { } p && n.Kind != NodeKind.Placeholder && IsSameOrInside(p, path))
            .OrderByDescending(n => n.Path!.Length)
            .FirstOrDefault();

    private static bool IsSameOrInside(string folder, string path)
    {
        folder = folder.TrimEnd(Path.DirectorySeparatorChar);
        return path.Equals(folder, StringComparison.OrdinalIgnoreCase)
               || path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>"E:\" (o "E:") di un'unità CD/DVD.</summary>
    public static bool IsCdRoot(string path)
    {
        if (path.Length == 2 && path[1] == ':')
            path += Path.DirectorySeparatorChar;
        if (Path.GetPathRoot(path) is not { } root || !root.Equals(path, StringComparison.OrdinalIgnoreCase))
            return false;
        try
        {
            return new DriveInfo(root).DriveType == DriveType.CDRom;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool SamePath(string? a, string? b) =>
        string.Equals(a?.TrimEnd(Path.DirectorySeparatorChar), b?.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

    // ================================================================ albero

    private void BuildTree()
    {
        quickAccessNode = new FolderNode(NodeKind.Group, L.T("tree.quickAccess"), null, _ => LoadQuickAccessAsync());
        thisPcNode = new FolderNode(NodeKind.Group, thisPcName, null, _ => LoadThisPcAsync());
        roots.Add(quickAccessNode);
        roots.Add(thisPcNode);
        foreach (var root in roots)
            root.BranchChanged += RememberLoadedFolders;
        quickAccessNode.IsExpanded = true;
        thisPcNode.IsExpanded = true;

        _ = Task.Run(() =>
        {
            var (quickName, quickIcon) = ShellInfo.ForParsingName(ShellInfo.QuickAccessId);
            var (pcName, pcIcon) = ShellInfo.ForParsingName(ShellInfo.ThisPcId);
            Dispatcher.InvokeAsync(() =>
            {
                if (quickName is not null) quickAccessNode.Name = quickName;
                quickAccessNode.Icon = quickIcon ?? ShellIcons.Folder;
                if (pcName is not null)
                    thisPcNode.Name = thisPcName = pcName;
                thisPcNode.Icon = pcIcon ?? ShellIcons.Folder;
            });
        });
    }

    private static async Task<List<FolderNode>> LoadQuickAccessAsync()
    {
        var folders = await QuickAccess.GetFoldersAsync();
        return await Task.Run(() => folders
            .Select(p => FolderNode.ForFolder(p, ShellInfo.DisplayName(p) ?? Path.GetFileName(p), ShellIcons.ForPath(p)))
            .ToList());
    }

    private Task<List<FolderNode>> LoadThisPcAsync() => Task.Run(() =>
    {
        var nodes = ShellInfo.KnownFolders()
            .Select(k => FolderNode.ForFolder(k.Path, k.Name, ShellIcons.ForPath(k.Path)))
            .ToList();

        foreach (var drive in DriveInfo.GetDrives())
        {
            var node = FolderNode.ForDrive(drive, LoadCdAsync);
            nodes.Add(node);
            _ = Task.Run(() => ShowDriveNames(node)); // un'unità di rete irraggiungibile può metterci secondi
        }

        return nodes;
    });

    /// <summary>Nome e icona veri di un'unità, in background.</summary>
    private static void ShowDriveNames(FolderNode node)
    {
        if (ShellIcons.ForPath(node.Path!) is { } icon)
            node.Icon = icon;
        if (ShellInfo.DisplayName(node.Path!) is { } name)
            node.Name = name;
    }

    /// <summary>Le tracce di un CD audio (con i titoli del CD-Text), o i file se è un disco dati.</summary>
    private async Task<List<FolderNode>> LoadCdAsync(string root)
    {
        var nodes = new List<FolderNode>();
        var drive = await OpenCdAsync(root[0]);
        if (FindLoaded(root) is { } cdNode)
            cdNode.Detail = drive?.CdText?.AlbumTitle ?? "";
        if (drive is not null)
        {
            var audio = drive.Tracks.Where(t => t.IsAudio).ToList();
            nodes.AddRange(audio.Select(t => FolderNode.ForCdTrack(drive, t)));
            if (audio.Count == drive.Tracks.Count)
                return nodes; // solo audio: i file .cda di Windows non servono
        }

        try
        {
            nodes.AddRange(await FolderNode.ChildrenAsync(root)); // disco dati o misto
        }
        catch (Exception)
        {
            // nessun disco
        }

        return nodes;
    }

    private void FolderTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        // Lo stesso nodo può essere selezionato di nuovo da WPF quando l'albero si aggiorna: non va riaperto.
        if (!suppressSelection && e.NewValue is FolderNode node && node != selectedNode)
            OnNodeSelected(node, notify: true);
    }

    private void FolderTree_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<ToggleButton>(e.OriginalSource as DependencyObject) is null
            && NodeFrom(e.OriginalSource) is { IsAudio: true } node && node.ToAudioRef() is { } audio)
        {
            AudioActivated?.Invoke(audio);
            e.Handled = true;
        }
    }

    private void TreeItem_Selected(object sender, RoutedEventArgs e)
    {
        // Dopo il layout: i nodi appena caricati non hanno ancora la loro posizione definitiva.
        if (ReferenceEquals(e.OriginalSource, sender) && sender is TreeViewItem item)
            Dispatcher.InvokeAsync(item.BringIntoView, DispatcherPriority.Background);
    }

    // ---------------------------------------------------------------- menu contestuale

    private void FolderTree_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e) =>
        contextNode = NodeFrom(e.OriginalSource);

    private void FolderTree_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (IsPicker)
        {
            e.Handled = true;
            return;
        }

        var node = contextNode ?? FolderTree.SelectedItem as FolderNode;
        contextNode = null;
        var menu = FolderTree.ContextMenu!;
        menu.Items.Clear();
        if (node is null || node.Kind is NodeKind.Placeholder or NodeKind.Group)
        {
            e.Handled = true;
            return;
        }

        switch (node.Kind)
        {
            case NodeKind.File or NodeKind.CdTrack:
                menu.Items.Add(CreateMenuItem(L.T("menu.play"), () => AudioActivated?.Invoke(node.ToAudioRef()!), "", bold: true));
                menu.Items.Add(CreateMenuItem(L.T("menu.addToPlaylist"), () => AddToPlaylist?.Invoke([node.ToAudioRef()!]), ""));
                break;
            case NodeKind.CdDrive:
                menu.Items.Add(CreateMenuItem(L.T("menu.addAllTracks"), () => _ = AddCdAsync(node.Path![0]), "", bold: true));
                menu.Items.Add(CreateMenuItem(L.T("menu.rip"), () => _ = RipAsync(node.Path![0]), ""));
                break;
            default:
                menu.Items.Add(CreateMenuItem(L.T("menu.addAudioFiles"), () => _ = AddFolderAsync(node.Path!, recursive: false), "", bold: true));
                menu.Items.Add(CreateMenuItem(L.T("menu.addSubfolders"), () => _ = AddFolderAsync(node.Path!, recursive: true), ""));
                break;
        }

        if (node.Path is { } path)
        {
            menu.Items.Add(new Separator());
            if (node.Kind == NodeKind.File)
            {
                menu.Items.Add(CreateMenuItem(L.T("menu.openDefaultApp"), () => ShellActions.Open(path)));
                menu.Items.Add(CreateMenuItem(L.T("menu.showInExplorer"), () => ShellActions.ShowInExplorer(path), ""));
            }
            else
            {
                menu.Items.Add(CreateMenuItem(L.T("menu.openInExplorer"), () => ShellActions.Open(path), ""));
            }

            menu.Items.Add(CreateMenuItem(L.T("menu.copyPath"), () => Clipboard.SetText(path), ""));
            menu.Items.Add(CreateMenuItem(L.T("menu.properties"), () => ShellActions.ShowProperties(path), ""));
        }
    }

    private async Task AddFolderAsync(string folder, bool recursive)
    {
        var files = await Task.Run(() => FolderNode.AudioFilesIn(folder, recursive));
        if (files.Count > 0)
            AddToPlaylist?.Invoke(files.Select(AudioRef.FromFile).ToList());
    }

    private async Task AddCdAsync(char letter)
    {
        if (await OpenCdAsync(letter) is { } drive)
            AddToPlaylist?.Invoke(drive.Tracks.Where(t => t.IsAudio).Select(t => AudioRef.FromCd(drive, t)).ToList());
    }

    private async Task RipAsync(char letter)
    {
        if (await OpenCdAsync(letter) is { } drive)
            RipRequested?.Invoke(drive);
        else
            MessageBox.Show(Window.GetWindow(this)!, L.T("cd.noneInDrive"), AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ---------------------------------------------------------------- trascinamento verso playlist ed Esplora risorse

    private void FolderTree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        dragStart = e.GetPosition(null);
        dragNode = FindAncestor<ToggleButton>(e.OriginalSource as DependencyObject) is null ? NodeFrom(e.OriginalSource) : null;
    }

    private void FolderTree_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (IsPicker || e.LeftButton != MouseButtonState.Pressed || dragNode is not { } node)
            return;
        var delta = e.GetPosition(null) - dragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        dragNode = null;

        var data = new DataObject();
        switch (node.Kind)
        {
            case NodeKind.File or NodeKind.Folder or NodeKind.Drive when node.Path is not null:
                data.SetData(DataFormats.FileDrop, new[] { node.Path });
                break;
            case NodeKind.CdTrack:
                data.SetData(CdTracksFormat, $"{node.Drive!.Letter}:{node.Track!.Number}");
                break;
            case NodeKind.CdDrive when node.Path is not null:
                data.SetData(CdTracksFormat, $"{node.Path[0]}:*");
                break;
            default:
                return;
        }

        IsDragSource = true;
        try
        {
            DragDrop.DoDragDrop(FolderTree, data, DragDropEffects.Copy | DragDropEffects.Link);
        }
        finally
        {
            IsDragSource = false;
        }
    }

    // ================================================================ barra, tasti, aggiornamento

    private void AddressBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            string text = AddressBox.Text.Trim();
            if (text.Length == 0 || text.Equals(thisPcName, StringComparison.CurrentCultureIgnoreCase))
                Select(thisPcNode, notify: false);
            else
                OpenPath(text);
            FolderTree.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            AddressBox.Text = CurrentFolder ?? thisPcName;
            FolderTree.Focus();
            e.Handled = true;
        }
    }

    private void AddressBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        Dispatcher.InvokeAsync(AddressBox.SelectAll);

    private void UserControl_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool inTree = FolderTree.IsKeyboardFocusWithin;
        var selected = FolderTree.SelectedItem as FolderNode;

        switch (key)
        {
            case Key.Up when alt:
            case Key.Back when inTree:
                GoUp();
                break;
            case Key.F5:
                Refresh();
                break;
            case Key.L when ctrl:
            case Key.D when alt:
                AddressBox.Focus();
                break;
            case Key.Enter when inTree && selected is { IsAudio: true } && selected.ToAudioRef() is { } audio:
                AudioActivated?.Invoke(audio);
                break;
            case Key.Enter when inTree && selected is { IsContainer: true }:
                selected.IsExpanded = !selected.IsExpanded;
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void GoUp()
    {
        if ((FolderTree.SelectedItem as FolderNode)?.Parent is { } parent)
            Select(parent, notify: false);
    }

    private void Refresh()
    {
        var node = FolderTree.SelectedItem as FolderNode;
        var target = node is { IsAudio: true } ? node.Parent : node;
        if (target is not null)
            _ = target.ReloadAsync();
    }

    private void UpButton_Click(object sender, RoutedEventArgs e) => GoUp();

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => Refresh();

    // ================================================================ modifiche fatte fuori da AAP

    private void Subscribe(bool on)
    {
        if (changes is null)
            return;
        if (on)
        {
            changes.Changed += OnPathChanged;
            changes.Renamed += OnPathRenamed;
            changes.FolderUpdated += OnFolderUpdated;
            changes.DrivesChanged += OnDrivesChanged;
            changes.MediaChanged += OnMediaChanged;
        }
        else
        {
            changes.Changed -= OnPathChanged;
            changes.Renamed -= OnPathRenamed;
            changes.FolderUpdated -= OnFolderUpdated;
            changes.DrivesChanged -= OnDrivesChanged;
            changes.MediaChanged -= OnMediaChanged;
        }
    }

    /// <summary>Le cartelle di cui si vede il contenuto: il resto del disco non interessa. Letto anche da altri thread.</summary>
    private void RememberLoadedFolders() => loadedFolders = Nodes()
        .Where(n => n.IsLoaded && n.Kind is NodeKind.Folder or NodeKind.Drive)
        .Select(n => n.Path!.TrimEnd(Path.DirectorySeparatorChar))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private bool IsFolderLoaded(string folder) => loadedFolders.Contains(folder.TrimEnd(Path.DirectorySeparatorChar));

    private void OnPathChanged(string path)
    {
        if (Path.GetDirectoryName(path) is not { } folder)
            return;
        if (IsFolderLoaded(folder))
            MarkDirty(folder);
        else if (Path.GetExtension(path) is { } extension && (extension.Length == 0 || AudioFiles.Extensions.Contains(extension))
                 && Path.GetDirectoryName(folder) is { } above && IsFolderLoaded(above))
            MarkDirty(above); // la cartella può essersi riempita o svuotata: compare o sparisce la freccia
    }

    private void OnPathRenamed(string oldPath, string newPath)
    {
        OnPathChanged(oldPath);
        OnPathChanged(newPath);
        if (Path.GetDirectoryName(oldPath) is not { } folder || !IsFolderLoaded(folder) || !SamePath(folder, Path.GetDirectoryName(newPath)))
            return;
        lock (changesLock)
            renames.Add((oldPath, newPath));
    }

    private void OnFolderUpdated(string? folder)
    {
        if (folder is null)
        {
            lock (changesLock)
                everythingDirty = true;
            Dispatcher.InvokeAsync(changesTimer.Start);
        }
        else if (IsFolderLoaded(folder))
        {
            MarkDirty(folder);
        }
    }

    private void OnDrivesChanged() => Dispatcher.InvokeAsync(() => _ = thisPcNode.ReloadAsync());

    private void OnMediaChanged(string root) => Dispatcher.InvokeAsync(() =>
    {
        if (Nodes().FirstOrDefault(n => n.Kind is NodeKind.CdDrive or NodeKind.Drive && SamePath(n.Path, root)) is not { } node)
            return;
        _ = Task.Run(() => ShowDriveNames(node));
        if (node.IsLoaded)
            _ = node.ReloadAsync();
    });

    private void MarkDirty(string folder)
    {
        bool first;
        lock (changesLock)
            first = dirtyFolders.Add(folder);
        if (first)
            Dispatcher.InvokeAsync(changesTimer.Start); // se è già partito non riparte: con modifiche continue si aggiorna lo stesso
    }

    private async Task ApplyChangesAsync()
    {
        if (applyingChanges)
            return; // se ne accorge il giro in corso
        applyingChanges = true;
        try
        {
            while (true)
            {
                List<string> folders;
                List<(string Old, string New)> moved;
                bool all;
                lock (changesLock)
                {
                    (folders, moved, all) = (dirtyFolders.ToList(), renames.ToList(), everythingDirty);
                    dirtyFolders.Clear();
                    renames.Clear();
                    everythingDirty = false;
                }

                if (folders.Count == 0 && !all)
                    return;

                foreach (var (oldPath, newPath) in moved)
                {
                    if (await Task.Run(() => PathChange.Happened(oldPath, newPath)))
                        RenameNodes(oldPath, newPath);
                }

                if (all)
                    folders = loadedFolders.Select(f => f.EndsWith(':') ? f + Path.DirectorySeparatorChar : f).ToList();
                foreach (string folder in folders)
                    await RefreshFolderAsync(folder);
                await Task.Delay(changesTimer.Interval);
            }
        }
        finally
        {
            applyingChanges = false;
        }
    }

    /// <summary>Il nodo cambia nome restando dov'è, con il suo ramo aperto e la selezione; l'ordine lo sistema la rilettura della cartella.</summary>
    private void RenameNodes(string oldPath, string newPath)
    {
        var nodes = Nodes().Where(n => n.Kind is NodeKind.File or NodeKind.Folder && SamePath(n.Path, oldPath)).ToList();
        foreach (var node in nodes)
        {
            if (node.Kind == NodeKind.Folder || AudioFiles.Extensions.Contains(Path.GetExtension(newPath)))
                node.MoveTo(newPath);
        }

        if (nodes.Count == 0)
            return;
        RememberLoadedFolders();
        if (CurrentFolder is { } folder && PathChange.Apply(folder, oldPath, newPath) is { } current)
            CurrentFolder = current;
        if (!AddressBox.IsKeyboardFocused && PathChange.Apply(AddressBox.Text, oldPath, newPath) is { } shown)
            AddressBox.Text = shown;
    }

    /// <summary>
    /// Rilegge le cartelle aperte delle unità di cui non si vede ogni modifica (rete, USB).
    /// Da chiamare quando si torna ad AAP da un altro programma.
    /// </summary>
    public void RefreshUnwatched()
    {
        if (changes is null || Environment.TickCount64 - lastUnwatchedRefresh < 2000)
            return;
        lastUnwatchedRefresh = Environment.TickCount64;
        var watched = changes.WatchedRoots;
        foreach (var node in Nodes().Where(n => n.IsLoaded && n.IsExpanded && n.Kind is NodeKind.Folder or NodeKind.Drive).ToList())
        {
            if (!watched.Contains(Path.GetPathRoot(node.Path!)!, StringComparer.OrdinalIgnoreCase))
                _ = node.ReloadAsync();
        }
    }

    public void Dispose()
    {
        changesTimer.Stop();
        Changes = null;
    }

    // ================================================================ utilità

    private static MenuItem CreateMenuItem(string header, Action action, string? glyph = null, bool bold = false)
    {
        var item = new MenuItem { Header = header, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
        if (glyph is not null)
            item.Icon = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 13 };
        item.Click += (_, _) =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        return item;
    }

    private static FolderNode? NodeFrom(object source) =>
        FindAncestor<TreeViewItem>(source as DependencyObject)?.DataContext as FolderNode;

    private static T? FindAncestor<T>(DependencyObject? element) where T : DependencyObject
    {
        while (element is not null and not T)
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        return element as T;
    }
}
