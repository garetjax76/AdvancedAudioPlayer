using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;
using Microsoft.Win32.SafeHandles;
using static CdWave.Player.Shell.ShellNative;

namespace CdWave.Player.Shell;

/// <summary>
/// Dice quando file e cartelle cambiano nel sistema, da due fonti:
/// <list type="bullet">
/// <item>gli avvisi di Esplora risorse: tutto quello che si fa da lì, su ogni unità (anche di rete e USB), più le unità e i dischi inseriti o tolti;</item>
/// <item>i dischi interni, per quello che fanno gli altri programmi.</item>
/// </list>
/// Si controlla sempre il disco intero, mai una cartella: Windows non lascia rinominare una cartella se dentro ce n'è una
/// controllata, e non lascia rimuovere una chiavetta USB controllata.
/// Va creata nel thread della UI; gli eventi arrivano da thread qualsiasi.
/// </summary>
public sealed class FolderChanges : IDisposable
{
    private const int Message = 0x0400 + 100;
    private const int ShellLevel = 0x0002, NewDelivery = 0x8000;
    private const int RenameItem = 0x1, Create = 0x2, Delete = 0x4, MakeDirectory = 0x8, RemoveDirectory = 0x10,
        MediaInserted = 0x20, MediaRemoved = 0x40, DriveRemoved = 0x80, DriveAdded = 0x100, UpdateDirectory = 0x1000,
        DriveAddedGui = 0x10000, RenameFolder = 0x20000;

    private readonly List<FileSystemWatcher> watchers = new();
    private readonly HwndSource window;
    private readonly uint registration;
    private volatile bool disposed;

    public FolderChanges()
    {
        window = new HwndSource(new HwndSourceParameters("AAP.FolderChanges") { Width = 0, Height = 0, ParentWindow = new IntPtr(-3 /* HWND_MESSAGE */) });
        window.AddHook(OnMessage);
        if (SHGetSpecialFolderLocation(IntPtr.Zero, 0 /* Desktop: la radice di tutto */, out IntPtr desktop) == 0)
        {
            var entry = new SHChangeNotifyEntry { pidl = desktop, fRecursive = true };
            registration = SHChangeNotifyRegister(window.Handle, ShellLevel | NewDelivery,
                RenameItem | Create | Delete | MakeDirectory | RemoveDirectory | MediaInserted | MediaRemoved | DriveRemoved | DriveAdded
                | UpdateDirectory | DriveAddedGui | RenameFolder, Message, 1, ref entry);
            CoTaskMemFree(desktop);
        }

        _ = Task.Run(WatchInternalDrives);
    }

    /// <summary>Creato o tolto un file o una cartella (percorso completo).</summary>
    public event Action<string>? Changed;

    /// <summary>Rinominato o spostato: percorso vecchio e nuovo.</summary>
    public event Action<string, string>? Renamed;

    /// <summary>Molte modifiche insieme in questa cartella: va riletta. Null = può essere cambiato di tutto.</summary>
    public event Action<string?>? FolderUpdated;

    /// <summary>Unità aggiunta o tolta (es. una chiavetta USB).</summary>
    public event Action? DrivesChanged;

    /// <summary>Disco inserito o tolto da un'unità (radice, es. "E:\").</summary>
    public event Action<string>? MediaChanged;

    /// <summary>Le radici dei dischi interni, di cui si vede ogni modifica. Per le altre unità arrivano solo gli avvisi di Esplora risorse.</summary>
    public IReadOnlyCollection<string> WatchedRoots
    {
        get
        {
            lock (watchers)
                return watchers.Select(w => w.Path).ToList();
        }
    }

    private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != Message)
            return IntPtr.Zero;
        handled = true;
        IntPtr notification = SHChangeNotification_Lock(wParam, (uint)lParam, out IntPtr items, out int change);
        if (notification == IntPtr.Zero)
            return IntPtr.Zero;
        string? first, second;
        try
        {
            first = PathOf(Marshal.ReadIntPtr(items));
            second = PathOf(Marshal.ReadIntPtr(items, IntPtr.Size));
        }
        finally
        {
            SHChangeNotification_Unlock(notification);
        }

        switch (change)
        {
            case RenameItem or RenameFolder when first is not null && second is not null:
                Renamed?.Invoke(first, second);
                break;
            case RenameItem or RenameFolder or Create or Delete or MakeDirectory or RemoveDirectory when (first ?? second) is { } path:
                Changed?.Invoke(path);
                break;
            case UpdateDirectory when first is not null:
                FolderUpdated?.Invoke(first);
                break;
            case MediaInserted or MediaRemoved when first is not null:
                MediaChanged?.Invoke(first);
                break;
            case DriveAdded or DriveAddedGui or DriveRemoved:
                DrivesChanged?.Invoke();
                break;
        }

        return IntPtr.Zero;
    }

    private static string? PathOf(IntPtr pidl)
    {
        if (pidl == IntPtr.Zero)
            return null;
        var path = new StringBuilder(4096);
        return SHGetPathFromIDListEx(pidl, path, path.Capacity, 0) && path.Length > 0 ? path.ToString() : null;
    }

    // ---------------------------------------------------------------- dischi interni

    private void WatchInternalDrives()
    {
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && IsInternal(d.Name[0])))
        {
            FileSystemWatcher? watcher = null;
            try
            {
                watcher = new FileSystemWatcher(drive.Name)
                {
                    IncludeSubdirectories = true,
                    InternalBufferSize = 65536,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                };
                watcher.Created += (_, e) => Changed?.Invoke(e.FullPath);
                watcher.Deleted += (_, e) => Changed?.Invoke(e.FullPath);
                watcher.Renamed += (_, e) => Renamed?.Invoke(e.OldFullPath, e.FullPath);
                watcher.Error += (_, _) => FolderUpdated?.Invoke(null); // troppe modifiche insieme: qualcuna è andata persa
                watcher.EnableRaisingEvents = true;
                lock (watchers)
                {
                    if (!disposed)
                    {
                        watchers.Add(watcher);
                        continue;
                    }
                }

                watcher.Dispose();
            }
            catch (Exception)
            {
                watcher?.Dispose(); // non controllabile: restano gli avvisi di Esplora risorse
            }
        }
    }

    /// <summary>Un disco interno, non USB o scheda di memoria: quelli si devono poter rimuovere mentre AAP è aperto.</summary>
    private static unsafe bool IsInternal(char letter)
    {
        const int busTypeOffset = 28, usb = 7, firewire = 4, sd = 12, mmc = 13;
        using var volume = CreateFileW($@"\\.\{letter}:", 0, 3 /* lettura e scrittura condivise */, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero);
        if (volume.IsInvalid)
            return false;
        byte* query = stackalloc byte[12]; // STORAGE_PROPERTY_QUERY: StorageDeviceProperty, PropertyStandardQuery
        new Span<byte>(query, 12).Clear();
        byte* descriptor = stackalloc byte[1024];
        return DeviceIoControl(volume, 0x002D1400 /* IOCTL_STORAGE_QUERY_PROPERTY */, query, 12, descriptor, 1024, out int size, IntPtr.Zero)
               && size > busTypeOffset + 3
               && *(int*)(descriptor + busTypeOffset) is not (usb or firewire or sd or mmc);
    }

    public void Dispose()
    {
        disposed = true;
        if (registration != 0)
            SHChangeNotifyDeregister(registration);
        window.Dispose();
        lock (watchers)
        {
            foreach (var watcher in watchers)
                watcher.Dispose();
            watchers.Clear();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SHChangeNotifyEntry
    {
        public IntPtr pidl;

        [MarshalAs(UnmanagedType.Bool)]
        public bool fRecursive;
    }

    [DllImport("shell32.dll")]
    private static extern uint SHChangeNotifyRegister(IntPtr hwnd, int sources, int events, uint message, int count, ref SHChangeNotifyEntry entry);

    [DllImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SHChangeNotifyDeregister(uint id);

    [DllImport("shell32.dll")]
    private static extern IntPtr SHChangeNotification_Lock(IntPtr change, uint processId, out IntPtr items, out int change2);

    [DllImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SHChangeNotification_Unlock(IntPtr notification);

    [DllImport("shell32.dll")]
    private static extern int SHGetSpecialFolderLocation(IntPtr hwnd, int folder, out IntPtr pidl);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SHGetPathFromIDListEx(IntPtr pidl, StringBuilder path, int size, int options);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool DeviceIoControl(SafeFileHandle handle, uint code, void* input, int inputSize, void* output, int outputSize, out int returned, IntPtr overlapped);
}
