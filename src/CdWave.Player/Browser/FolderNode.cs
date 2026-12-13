using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using CdWave.Core.Cd;
using CdWave.Player.Shell;

namespace CdWave.Player.Browser;

public enum NodeKind
{
    Group,
    Folder,
    Drive,
    CdDrive,
    File,
    CdTrack,
    Placeholder,
}

/// <summary>
/// Nodo dell'albero: gruppi (Accesso rapido, Questo PC), cartelle, unità e, come foglie,
/// i file audio supportati e le tracce dei CD. I figli si caricano in background la prima volta
/// che il nodo viene espanso (come il riquadro di spostamento di Esplora risorse).
/// </summary>
public sealed class FolderNode : INotifyPropertyChanged
{
    /// <summary>Oltre questo numero di sottocartelle non si controlla se ognuna ha contenuto (troppo lento in rete).</summary>
    private const int MaxChildrenProbe = 300;

    private readonly Func<Task<List<FolderNode>>>? loader;
    private Task? loading;
    private bool isExpanded;
    private bool isSelected;
    private string name;
    private string detail = "";
    private ImageSource? icon;

    public FolderNode(NodeKind kind, string name, string? path, Func<Task<List<FolderNode>>>? loader, ImageSource? icon = null)
    {
        Kind = kind;
        this.name = name;
        Path = path;
        this.loader = loader;
        this.icon = icon;
        if (loader is not null)
            Children.Add(new FolderNode(NodeKind.Placeholder, "Caricamento…", null, null)); // mostra la freccia di espansione
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public NodeKind Kind { get; }

    public string? Path { get; }

    public FolderNode? Parent { get; private set; }

    public CdDrive? Drive { get; init; }

    public CdTrack? Track { get; init; }

    public ObservableCollection<FolderNode> Children { get; } = new();

    public bool IsAudio => Kind is NodeKind.File or NodeKind.CdTrack;

    public bool IsContainer => Kind is NodeKind.Folder or NodeKind.Drive or NodeKind.CdDrive or NodeKind.Group;

    /// <summary>Identità stabile: il percorso, oppure "cd:E:3" per una traccia.</summary>
    public string Key => Kind == NodeKind.CdTrack ? AudioRef.CdKey(Drive!.Letter, Track!.Number) : Path ?? Name;

    public string Name
    {
        get => name;
        set => Set(ref name, value);
    }

    /// <summary>Testo grigio dopo il nome (es. durata di una traccia CD).</summary>
    public string Detail
    {
        get => detail;
        set => Set(ref detail, value);
    }

    public ImageSource? Icon
    {
        get => icon;
        set => Set(ref icon, value);
    }

    public bool IsSelected
    {
        get => isSelected;
        set => Set(ref isSelected, value);
    }

    public bool IsExpanded
    {
        get => isExpanded;
        set
        {
            if (Set(ref isExpanded, value) && value)
                _ = EnsureChildrenAsync();
        }
    }

    public AudioRef? ToAudioRef() => Kind switch
    {
        NodeKind.File => AudioRef.FromFile(Path!),
        NodeKind.CdTrack => AudioRef.FromCd(Drive!, Track!),
        _ => null,
    };

    /// <summary>Carica i figli (una volta sola) e aspetta che siano pronti.</summary>
    public Task EnsureChildrenAsync() => loading ??= LoadChildrenAsync();

    /// <summary>Rilegge i figli mantenendo i nodi già presenti (e quindi le cartelle già espanse).</summary>
    public async Task ReloadAsync()
    {
        if (loader is null)
            return;
        if (loading is null)
        {
            await EnsureChildrenAsync();
            return;
        }

        List<FolderNode> fresh;
        try
        {
            fresh = await loader();
        }
        catch (Exception)
        {
            return;
        }

        var existing = Children.Where(c => c.Kind != NodeKind.Placeholder).ToDictionary(c => c.Key, StringComparer.OrdinalIgnoreCase);
        var merged = fresh.Select(n => existing.TryGetValue(n.Key, out var old) ? old : n).ToList();
        Children.Clear();
        foreach (var child in merged)
        {
            child.Parent = this;
            Children.Add(child);
        }
    }

    public static FolderNode ForFolder(string path, string displayName, ImageSource? icon, bool hasChildren = true) =>
        new(NodeKind.Folder, displayName, path, hasChildren ? () => ChildrenAsync(path) : null, icon ?? ShellIcons.Folder);

    /// <summary>Nome e icona veri arrivano dopo: qui non si tocca l'unità. Le unità CD usano <paramref name="cdLoader"/>.</summary>
    public static FolderNode ForDrive(DriveInfo drive, Func<string, Task<List<FolderNode>>> cdLoader) =>
        drive.DriveType == DriveType.CDRom
            ? new FolderNode(NodeKind.CdDrive, drive.Name, drive.Name, () => cdLoader(drive.Name), ShellIcons.Folder)
            : new FolderNode(NodeKind.Drive, drive.Name, drive.Name, () => ChildrenAsync(drive.Name), ShellIcons.Folder);

    public static FolderNode ForFile(FileInfo file)
    {
        string shown = ExplorerSettings.HideFileExtensions ? System.IO.Path.GetFileNameWithoutExtension(file.Name) : file.Name;
        return new FolderNode(NodeKind.File, shown, file.FullName, null, ShellIcons.ForExtension(file.Extension));
    }

    public static FolderNode ForCdTrack(CdDrive drive, CdTrack track)
    {
        var tags = MusicTags.FromCdText(drive, track);
        string name = tags?.Title is { } title ? $"{track.Number:00} · {title}" : $"Traccia {track.Number:00}";
        return new FolderNode(NodeKind.CdTrack, name, null, null, ShellIcons.ForExtension(".cda"))
        {
            Drive = drive,
            Track = track,
            Detail = (tags?.Artist is { } artist ? artist + " · " : "") + track.Duration.ToString(@"m\:ss"),
        };
    }

    private async Task LoadChildrenAsync()
    {
        if (loader is null)
            return;

        List<FolderNode> children;
        try
        {
            children = await loader();
        }
        catch (Exception)
        {
            children = new List<FolderNode>();
        }

        Children.Clear();
        foreach (var child in children)
        {
            child.Parent = this;
            Children.Add(child);
        }
    }

    /// <summary>Sottocartelle e file audio supportati (nascosti secondo le impostazioni di Esplora risorse).</summary>
    public static Task<List<FolderNode>> ChildrenAsync(string path) => Task.Run(() =>
    {
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };
        var dir = new DirectoryInfo(path);
        var dirs = dir.EnumerateDirectories("*", options)
            .Where(ExplorerSettings.IsVisible)
            .OrderBy(d => d.Name, LogicalComparer.Instance)
            .ToList();
        var files = dir.EnumerateFiles("*", options)
            .Where(f => ExplorerSettings.IsVisible(f) && AudioFiles.Extensions.Contains(f.Extension))
            .OrderBy(f => f.Name, LogicalComparer.Instance)
            .Select(ForFile);

        bool probe = dirs.Count <= MaxChildrenProbe;
        return dirs.Select(d => ForFolder(d.FullName, d.Name, ShellIcons.Folder, !probe || HasContent(d, options)))
            .Concat(files)
            .ToList();
    });

    /// <summary>Tutti i file audio supportati di una cartella (e, se richiesto, delle sottocartelle), in ordine naturale.</summary>
    public static List<string> AudioFilesIn(string folder, bool recursive)
    {
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false };
        var result = new List<string>();
        void Walk(DirectoryInfo dir)
        {
            result.AddRange(dir.EnumerateFiles("*", options)
                .Where(f => ExplorerSettings.IsVisible(f) && AudioFiles.Extensions.Contains(f.Extension))
                .OrderBy(f => f.Name, LogicalComparer.Instance)
                .Select(f => f.FullName));
            if (!recursive)
                return;
            foreach (var sub in dir.EnumerateDirectories("*", options).Where(ExplorerSettings.IsVisible).OrderBy(d => d.Name, LogicalComparer.Instance))
                Walk(sub);
        }

        try
        {
            Walk(new DirectoryInfo(folder));
        }
        catch (Exception)
        {
            // cartella non leggibile: quello che c'è
        }

        return result;
    }

    private static bool HasContent(DirectoryInfo dir, EnumerationOptions options)
    {
        try
        {
            return dir.EnumerateFileSystemInfos("*", options).Any(i => ExplorerSettings.IsVisible(i)
                && (i is DirectoryInfo || AudioFiles.Extensions.Contains(i.Extension)));
        }
        catch (Exception)
        {
            return false;
        }
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? property = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        return true;
    }
}
