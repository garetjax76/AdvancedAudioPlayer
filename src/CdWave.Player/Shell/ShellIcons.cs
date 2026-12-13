using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static CdWave.Player.Shell.ShellNative;

namespace CdWave.Player.Shell;

/// <summary>
/// Icone piccole di Esplora risorse, con cache. Le immagini sono "frozen":
/// si possono creare in background e usare dalla UI.
/// </summary>
/// <remarks>
/// Le funzioni della shell (SHGetFileInfo) vogliono un thread STA: chiamate da un thread del pool a volte
/// non restituiscono l'icona, e su alcuni PC succede proprio alla prima richiesta. Per questo passano tutte
/// da <see cref="Sta.Run{T}"/>, i fallimenti non vengono memorizzati e le cartelle hanno un'icona di riserva.
/// </remarks>
public static class ShellIcons
{
    private static readonly ConcurrentDictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Icona generica di cartella (non tocca il disco). Mai null: se Windows non la dà, se ne disegna una.</summary>
    public static ImageSource Folder =>
        Cached("<folder>", () => Load("folder", FILE_ATTRIBUTE_DIRECTORY, SHGFI_USEFILEATTRIBUTES)) ?? FallbackFolder;

    /// <summary>Icona del tipo di file, es. ".wav" (non tocca il disco).</summary>
    public static ImageSource? ForExtension(string extension) =>
        Cached("<ext>" + extension, () => Load("file" + extension, FILE_ATTRIBUTE_NORMAL, SHGFI_USEFILEATTRIBUTES)) ?? FallbackFile;

    /// <summary>
    /// Icona vera di un percorso (unità, cartelle speciali come Musica o Download).
    /// Può bloccare per secondi su un'unità di rete irraggiungibile: chiamarla in background.
    /// </summary>
    public static ImageSource? ForPath(string path) => Cached(path, () => Load(path, 0, 0));

    internal static ImageSource? FromHIcon(IntPtr hIcon)
    {
        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    /// <summary>Come GetOrAdd, ma un risultato nullo (errore) non resta in cache: la volta dopo si riprova.</summary>
    private static ImageSource? Cached(string key, Func<ImageSource?> load)
    {
        if (Cache.TryGetValue(key, out var cached))
            return cached;
        var loaded = load();
        return loaded is null ? null : Cache.GetOrAdd(key, loaded);
    }

    private static ImageSource? Load(string path, uint attributes, uint flags) => Sta.Run(() =>
    {
        var info = new SHFILEINFO();
        IntPtr result = SHGetFileInfo(path, attributes, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_ICON | SHGFI_SMALLICON | flags);
        return result == IntPtr.Zero || info.hIcon == IntPtr.Zero ? null : FromHIcon(info.hIcon);
    });

    // ---------------------------------------------------------------- icone di riserva (16×16, vettoriali)

    private static readonly ImageSource FallbackFolder = MakeIcon(
        ("M 1,3.5 L 6,3.5 L 7.5,5 L 15,5 L 15,13.5 L 1,13.5 Z", "#DCB04C", "#B8902E"),
        ("M 1,6.5 L 15,6.5 L 15,13.5 L 1,13.5 Z", "#F2CD5C", "#B8902E"));

    private static readonly ImageSource FallbackFile = MakeIcon(
        ("M 3,1.5 L 10,1.5 L 13,4.5 L 13,14.5 L 3,14.5 Z", "#F4F4F4", "#8A8A8A"),
        ("M 7,6 L 7,11 M 7,6 L 10,5.2 L 10,10", null, "#2E7D52"));

    private static ImageSource MakeIcon(params (string Geometry, string? Fill, string Stroke)[] parts)
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 16, 16))));
        foreach (var (geometry, fill, stroke) in parts)
        {
            var fillBrush = fill is null ? null : (Brush)new BrushConverter().ConvertFromString(fill)!;
            var pen = new Pen((Brush)new BrushConverter().ConvertFromString(stroke)!, 1) { LineJoin = PenLineJoin.Round };
            group.Children.Add(new GeometryDrawing(fillBrush, pen, Geometry.Parse(geometry)));
        }

        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }
}

/// <summary>Esegue una chiamata alla shell su un thread STA (quello corrente, se lo è già).</summary>
internal static class Sta
{
    public static T Run<T>(Func<T> action)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            return action();

        // Un thread nuovo per chiamata: le chiamate sono poche (i risultati vanno in cache) e così
        // un'unità di rete che blocca per secondi non ferma le icone delle altre.
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        })
        {
            IsBackground = true,
            Name = "Shell STA",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
            throw error;
        return result;
    }
}
