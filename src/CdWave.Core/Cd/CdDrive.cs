using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using static CdWave.Core.Cd.NativeMethods;
using CdWave.Core.Localization;

namespace CdWave.Core.Cd;

/// <summary>
/// Accesso diretto a un'unità CD tramite DeviceIoControl:
/// lettura della TOC e dei settori audio grezzi (CD-DA), senza passare dal filesystem.
/// Non servono privilegi di amministratore.
/// </summary>
public sealed unsafe class CdDrive : IDisposable
{
    /// <summary>
    /// 27 settori * 2352 = 63 504 byte: sotto il limite di trasferimento di 64 KB
    /// che molti driver/controller impongono. 27 * 588 frame è anche multiplo di
    /// <see cref="Peaks.PeakData.DefaultFramesPerPeak"/>.
    /// </summary>
    public const int MaxSectorsPerRead = 27;

    /// <summary>Nei CD Extra c'è un gap di 11 400 settori tra la sessione audio e quella dati.</summary>
    private const int CdExtraSessionGap = 11400;

    private readonly SafeFileHandle handle;
    private readonly SectorReader? simulated;

    private CdDrive(char letter, SafeFileHandle handle)
    {
        Letter = letter;
        this.handle = handle;
        Tracks = ReadToc();
        CdText = TryReadCdText();
    }

    /// <summary>Un disco finto per le prove: i settori li dà <paramref name="read"/>.</summary>
    internal CdDrive(char letter, IReadOnlyList<CdTrack> tracks, CdText? text, SectorReader read)
    {
        Letter = letter;
        handle = new SafeFileHandle(IntPtr.Zero, ownsHandle: false);
        Tracks = tracks;
        CdText = text;
        simulated = read;
    }

    internal delegate void SectorReader(int lba, int sectorCount, Span<byte> destination);

    public char Letter { get; }

    public IReadOnlyList<CdTrack> Tracks { get; }

    /// <summary>Titoli e artisti dal disco, se il CD li contiene (null altrimenti).</summary>
    public CdText? CdText { get; }

    /// <summary>
    /// Legge il CD-Text (IOCTL_CDROM_READ_TOC_EX, formato 5). Molti lettori/dischi non lo supportano:
    /// in quel caso restituisce null senza errori.
    /// </summary>
    private CdText? TryReadCdText()
    {
        try
        {
            // CDROM_READ_TOC_EX: Format (4 bit) | Reserved (3) | Msf (1), SessionTrack, Reserved2, Reserved3
            byte* request = stackalloc byte[4];
            request[0] = TOC_FORMAT_CDTEXT;
            request[1] = 0;
            request[2] = 0;
            request[3] = 0;

            const int size = 4 + 8 * 256 * 18; // header + fino a 8 blocchi da 256 pacchetti
            byte[] buffer = new byte[size];
            fixed (byte* output = buffer)
            {
                if (!DeviceIoControl(handle, IOCTL_CDROM_READ_TOC_EX, request, 4, output, size, out int returned, IntPtr.Zero)
                    || returned < 4)
                    return null;

                int length = (output[0] << 8) | output[1]; // lunghezza dopo questo campo (big-endian)
                int packsBytes = Math.Min(length - 2, returned - 4);
                return packsBytes >= 18 ? CdText.Parse(buffer.AsSpan(4, packsBytes)) : null;
            }
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Apre l'unità (es. 'D') e legge la TOC. Lancia un'eccezione se non c'è un disco.</summary>
    public static CdDrive Open(char driveLetter)
    {
        driveLetter = char.ToUpperInvariant(driveLetter);
        var h = CreateFileW($@"\\.\{driveLetter}:", GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error(), L.T("cd.cannotOpen", driveLetter));

        try
        {
            return new CdDrive(driveLetter, h);
        }
        catch
        {
            h.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Legge <paramref name="sectorCount"/> settori audio a partire da <paramref name="lba"/>.
    /// Ogni settore produce 2352 byte di PCM 44.1 kHz / 16 bit / stereo little-endian.
    /// </summary>
    public void ReadSectors(int lba, int sectorCount, Span<byte> destination)
    {
        if (sectorCount < 1 || sectorCount > MaxSectorsPerRead)
            throw new ArgumentOutOfRangeException(nameof(sectorCount));
        int bytes = sectorCount * CdTrack.BytesPerSector;
        if (destination.Length < bytes)
            throw new ArgumentException("Buffer", nameof(destination));

        if (simulated is not null)
        {
            simulated(lba, sectorCount, destination[..bytes]);
            return;
        }

        var info = new RAW_READ_INFO
        {
            DiskOffset = (long)lba * 2048,
            SectorCount = (uint)sectorCount,
            TrackMode = TRACK_MODE_CDDA,
        };

        fixed (byte* dst = destination)
        {
            if (!DeviceIoControl(handle, IOCTL_CDROM_RAW_READ, &info, sizeof(RAW_READ_INFO), dst, bytes,
                    out int read, IntPtr.Zero))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(),
                    L.T("cd.readFailed", lba, lba + sectorCount - 1));
            }

            if (read != bytes)
                throw new Win32Exception(30 /* ERROR_READ_FAULT */, L.T("cd.readPartial", read, bytes));
        }
    }

    private List<CdTrack> ReadToc()
    {
        // CDROM_TOC (formato legacy con indirizzi MSF):
        //   [0..1] Length, [2] FirstTrack, [3] LastTrack, poi TRACK_DATA[100] da 8 byte:
        //   [0] Reserved, [1] Control (nibble basso) | Adr (nibble alto), [2] TrackNumber,
        //   [3] Reserved, [4..7] Address = { 0, M, S, F }
        // Dopo l'ultima traccia c'è il lead-out (TrackNumber 0xAA), che dà la fine del disco.
        byte* toc = stackalloc byte[CDROM_TOC_SIZE];
        if (!DeviceIoControl(handle, IOCTL_CDROM_READ_TOC, null, 0, toc, CDROM_TOC_SIZE, out _, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), L.T("cd.noToc", Letter));

        int first = toc[2], last = toc[3];
        int count = last - first + 1;
        if (first < 1 || count < 1 || count > 99)
            throw new InvalidDataException(L.T("cd.badToc", first, last));

        var entries = new (int Number, int Lba, bool IsAudio)[count + 1]; // + lead-out
        for (int i = 0; i <= count; i++)
        {
            byte* e = toc + 4 + i * 8;
            int control = e[1] & 0x0F;
            int lba = (e[5] * 60 + e[6]) * 75 + e[7] - 150; // MSF -> LBA (i primi 2 s sono pre-gap)
            entries[i] = (e[2], lba, (control & 0x04) == 0); // bit 2 del Control = traccia dati
        }

        var tracks = new List<CdTrack>(count);
        for (int i = 0; i < count; i++)
        {
            int length = entries[i + 1].Lba - entries[i].Lba;

            // CD Extra / Enhanced CD: l'ultima traccia audio è seguita da una sessione dati;
            // nella TOC la traccia audio "finisce" all'inizio della traccia dati, ma gli ultimi
            // 11 400 settori sono lead-out/lead-in della seconda sessione, non audio.
            if (entries[i].IsAudio && i + 1 < count && !entries[i + 1].IsAudio)
                length -= CdExtraSessionGap;

            tracks.Add(new CdTrack(entries[i].Number, entries[i].Lba, Math.Max(0, length), entries[i].IsAudio));
        }

        return tracks;
    }

    public void Dispose() => handle.Dispose();
}
