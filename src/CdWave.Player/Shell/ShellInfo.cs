using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using CdWave.Core.Localization;
using static CdWave.Player.Shell.ShellNative;

namespace CdWave.Player.Shell;

/// <summary>Nomi, tipi, cartelle note e proprietà dei file come li mostra Esplora risorse.</summary>
public static class ShellInfo
{
    public const string QuickAccessId = "::{679F85CB-0220-4080-B29B-5540CC05AAB6}";
    public const string ThisPcId = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";

    private static readonly Guid DownloadsFolderId = new("374DE290-123F-4565-9164-39C4925E467B");

    /// <summary>System.Media.Duration: durata in unità da 100 ns (= tick di TimeSpan).</summary>
    private static readonly PROPERTYKEY DurationKey = new()
    {
        fmtid = new Guid("64440490-4C8B-11D1-8B70-080036B11A03"),
        pid = 3,
    };

    private static readonly ConcurrentDictionary<string, string> TypeNames = new(StringComparer.OrdinalIgnoreCase);

    private static uint InfoSize => (uint)Marshal.SizeOf<SHFILEINFO>();

    /// <summary>Nome visualizzato, es. "Disco locale (C:)" o "Documenti". Può bloccare sulle unità di rete.</summary>
    public static string? DisplayName(string path) => Sta.Run(() =>
    {
        var info = new SHFILEINFO();
        return SHGetFileInfo(path, 0, ref info, InfoSize, SHGFI_DISPLAYNAME) != IntPtr.Zero && !string.IsNullOrEmpty(info.szDisplayName)
            ? info.szDisplayName
            : null;
    });

    /// <summary>Descrizione del tipo, es. "Audio WAV" per ".wav" (non tocca il disco).</summary>
    public static string TypeName(string extension) =>
        TypeNames.GetOrAdd(extension, ext => QueryTypeName("file" + ext, FILE_ATTRIBUTE_NORMAL) ?? ext.TrimStart('.').ToUpperInvariant());

    public static string FolderTypeName => TypeNames.GetOrAdd("<folder>", _ => QueryTypeName("folder", FILE_ATTRIBUTE_DIRECTORY) ?? L.T("type.folder"));

    /// <summary>Nome e icona di un oggetto virtuale della shell, es. <see cref="ThisPcId"/> ("Questo PC").</summary>
    public static (string? Name, ImageSource? Icon) ForParsingName(string parsingName) =>
        Sta.Run(() => ForParsingNameSta(parsingName));

    private static (string? Name, ImageSource? Icon) ForParsingNameSta(string parsingName)
    {
        // Alcuni oggetti (es. Accesso rapido) si risolvono solo nella forma "shell:::{...}".
        if ((SHParseDisplayName(parsingName, IntPtr.Zero, out IntPtr pidl, 0, out _) != 0 || pidl == IntPtr.Zero)
            && (SHParseDisplayName("shell:" + parsingName, IntPtr.Zero, out pidl, 0, out _) != 0 || pidl == IntPtr.Zero))
            return (null, null);

        try
        {
            var info = new SHFILEINFO();
            if (SHGetFileInfoPidl(pidl, 0, ref info, InfoSize, SHGFI_PIDL | SHGFI_DISPLAYNAME | SHGFI_ICON | SHGFI_SMALLICON) == IntPtr.Zero)
                return (null, null);
            return (info.szDisplayName, info.hIcon != IntPtr.Zero ? ShellIcons.FromHIcon(info.hIcon) : null);
        }
        finally
        {
            CoTaskMemFree(pidl);
        }
    }

    /// <summary>Desktop, Documenti, Download, Musica, Video: percorso e nome localizzato.</summary>
    public static List<(string Path, string Name)> KnownFolders()
    {
        string?[] paths =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            DownloadsPath(),
            Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        ];

        var result = new List<(string, string)>();
        foreach (var path in paths)
        {
            if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
                result.Add((path, DisplayName(path) ?? Path.GetFileName(path)));
        }

        return result;
    }

    /// <summary>
    /// Durata dalla proprietà "Durata" di Windows (la stessa colonna di Esplora risorse).
    /// Legge solo l'intestazione tramite i gestori di proprietà installati; null se non disponibile.
    /// </summary>
    public static TimeSpan? GetDuration(string path)
    {
        IPropertyStore? store = null;
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0, ref iid, out store);
            var key = DurationKey;
            store.GetValue(ref key, out var value);
            try
            {
                return value.vt == VT_UI8 ? TimeSpan.FromTicks((long)value.uhVal) : null;
            }
            finally
            {
                PropVariantClear(ref value);
            }
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (store is not null)
                Marshal.ReleaseComObject(store);
        }
    }

    // Proprietà audio di Windows (propkey.h): PKEY_Audio_EncodingBitrate (4) e PKEY_Audio_SampleSize (6)
    private static readonly Guid AudioFormat = new("64440490-4C8B-11D1-8B70-080036B11A03");

    /// <summary>Bitrate (bit/s) e bit per campione dichiarati dal file, come le colonne di Esplora risorse; null se mancano.</summary>
    public static (uint? BitsPerSecond, uint? BitsPerSample) GetAudioFormat(string path)
    {
        IPropertyStore? store = null;
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0, ref iid, out store);
            return (ReadUInt32(store, AudioFormat, 4), ReadUInt32(store, AudioFormat, 6));
        }
        catch (Exception)
        {
            return (null, null);
        }
        finally
        {
            if (store is not null)
                Marshal.ReleaseComObject(store);
        }
    }

    private static uint? ReadUInt32(IPropertyStore store, Guid format, uint id)
    {
        var key = new PROPERTYKEY { fmtid = format, pid = id };
        store.GetValue(ref key, out var value);
        try
        {
            return value.vt == VT_UI4 && (uint)value.uhVal > 0 ? (uint)value.uhVal : null;
        }
        finally
        {
            PropVariantClear(ref value);
        }
    }

    // Chiavi delle proprietà musicali di Windows (propkey.h)
    private static readonly Guid MusicFormat = new("56A3372E-CE9C-11D2-9F0E-006097C686F6");
    private static readonly Guid SummaryFormat = new("F29F85E0-4FF9-1068-AB91-08002B27B3D9");

    /// <summary>
    /// Titolo, artista, album, anno, traccia e genere dai tag del file, letti dai gestori di proprietà
    /// di Windows (gli stessi dati che mostra Esplora risorse: ID3, tag FLAC/Vorbis, M4A, WMA, WAV INFO…).
    /// Null se il file non ha tag leggibili.
    /// </summary>
    public static MusicTags? GetMusicTags(string path)
    {
        IPropertyStore? store = null;
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0, ref iid, out store);
            var tags = new MusicTags(
                Title: ReadString(store, SummaryFormat, 2),
                Artist: ReadString(store, MusicFormat, 2),
                Album: ReadString(store, MusicFormat, 4),
                AlbumArtist: ReadString(store, MusicFormat, 13),
                Year: ReadString(store, MusicFormat, 5),
                TrackNumber: ReadString(store, MusicFormat, 7),
                Genre: ReadString(store, MusicFormat, 11));
            return tags.IsEmpty ? null : tags;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (store is not null)
                Marshal.ReleaseComObject(store);
        }
    }

    /// <summary>Le proprietà che si ritrovano nel file convertito: titolo, artista, album, anno, traccia, genere, compositore, disco, commento.</summary>
    private static readonly (Guid Format, uint Id)[] CopiedTags =
    [
        (SummaryFormat, 2), (MusicFormat, 2), (MusicFormat, 4), (MusicFormat, 13), (MusicFormat, 5), (MusicFormat, 7), (MusicFormat, 11),
        (new Guid("64440492-4C8B-11D1-8B70-080036B11A03"), 19), (MusicFormat, 37), (SummaryFormat, 6),
    ];

    /// <summary>PKEY_ThumbnailStream: la copertina.</summary>
    private static readonly (Guid Format, uint Id) Cover = (SummaryFormat, 27);

    /// <summary>
    /// Copia i tag (e la copertina) da un file all'altro, anche di formato diverso, con i gestori di proprietà di Windows.
    /// Quello che il formato di arrivo non prevede si salta.
    /// </summary>
    public static void CopyMusicTags(string source, string destination)
    {
        if (!TryCopy([.. CopiedTags, Cover]))
            TryCopy(CopiedTags); // una copertina che il formato di arrivo non accetta farebbe perdere anche il resto

        bool TryCopy((Guid Format, uint Id)[] keys)
        {
            IPropertyStore? from = null;
            try
            {
                from = OpenStore(source, write: false);
                return Write(destination, keys, (ref PROPERTYKEY key) =>
                {
                    from.GetValue(ref key, out var value);
                    return value;
                });
            }
            catch (Exception)
            {
                return true; // niente tag leggibili all'origine: niente da copiare
            }
            finally
            {
                if (from is not null)
                    Marshal.ReleaseComObject(from);
            }
        }
    }

    /// <summary>Scrive i tag in un file (es. quelli del CD-Text). Se il formato non li prevede non succede niente.</summary>
    public static void SetMusicTags(string path, MusicTags tags)
    {
        var values = new Dictionary<(Guid, uint), string?>
        {
            [(SummaryFormat, 2)] = tags.Title,
            [(MusicFormat, 2)] = tags.Artist,
            [(MusicFormat, 4)] = tags.Album,
            [(MusicFormat, 13)] = tags.AlbumArtist,
            [(MusicFormat, 5)] = tags.Year,
            [(MusicFormat, 7)] = tags.TrackNumber,
            [(MusicFormat, 11)] = tags.Genre,
        };
        Write(path, values.Keys, (ref PROPERTYKEY key) =>
        {
            var value = new PROPVARIANT();
            if (values[(key.fmtid, key.pid)] is not { } text)
                return value;
            value.vt = VT_LPWSTR;
            value.uhVal = (ulong)Marshal.StringToCoTaskMemUni(text);
            PSCoerceToCanonicalValue(ref key, ref value);
            return value;
        });
    }

    private delegate PROPVARIANT ValueOf(ref PROPERTYKEY key);

    private static IPropertyStore OpenStore(string path, bool write)
    {
        var iid = typeof(IPropertyStore).GUID;
        SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, write ? 2 /* GPS_READWRITE */ : 0, ref iid, out var store);
        return store;
    }

    /// <returns>True se i valori sono stati salvati nel file.</returns>
    private static bool Write(string path, IEnumerable<(Guid Format, uint Id)> keys, ValueOf valueOf)
    {
        IPropertyStore? store = null;
        try
        {
            store = OpenStore(path, write: true);
            foreach (var (format, id) in keys)
            {
                var key = new PROPERTYKEY { fmtid = format, pid = id };
                var value = valueOf(ref key);
                try
                {
                    if (value.vt != 0)
                        store.SetValue(ref key, ref value);
                }
                catch (Exception)
                {
                    // proprietà non prevista da questo formato
                }
                finally
                {
                    PropVariantClear(ref value);
                }
            }

            store.Commit();
            return true;
        }
        catch (Exception)
        {
            return false; // formato senza tag scrivibili (es. AIFF): il file audio resta valido
        }
        finally
        {
            if (store is not null)
                Marshal.ReleaseComObject(store);
        }
    }

    private static string? ReadString(IPropertyStore store, Guid format, uint id)
    {
        var key = new PROPERTYKEY { fmtid = format, pid = id };
        store.GetValue(ref key, out var value);
        try
        {
            if (value.vt == 0 || PropVariantToStringAlloc(ref value, out IntPtr text) != 0 || text == IntPtr.Zero)
                return null;
            try
            {
                string? result = Marshal.PtrToStringUni(text);
                return string.IsNullOrWhiteSpace(result) || result == "0" ? null : result.Trim();
            }
            finally
            {
                CoTaskMemFree(text);
            }
        }
        finally
        {
            PropVariantClear(ref value);
        }
    }

    private static string? DownloadsPath()
    {
        var id = DownloadsFolderId;
        if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out IntPtr pointer) != 0)
            return null;
        try
        {
            return Marshal.PtrToStringUni(pointer);
        }
        finally
        {
            CoTaskMemFree(pointer);
        }
    }

    private static string? QueryTypeName(string fakePath, uint attributes) => Sta.Run(() =>
    {
        var info = new SHFILEINFO();
        return SHGetFileInfo(fakePath, attributes, ref info, InfoSize, SHGFI_TYPENAME | SHGFI_USEFILEATTRIBUTES) != IntPtr.Zero
               && !string.IsNullOrEmpty(info.szTypeName)
            ? info.szTypeName
            : null;
    });
}
