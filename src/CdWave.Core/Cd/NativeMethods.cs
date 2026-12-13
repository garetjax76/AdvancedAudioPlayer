using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace CdWave.Core.Cd;

/// <summary>
/// P/Invoke verso kernel32 e costanti di ntddcdrm.h.
/// IOCTL = CTL_CODE(DeviceType, Function, Method, Access)
///       = (DeviceType &lt;&lt; 16) | (Access &lt;&lt; 14) | (Function &lt;&lt; 2) | Method
/// </summary>
internal static unsafe class NativeMethods
{
    public const uint GENERIC_READ = 0x80000000;
    public const uint FILE_SHARE_READ = 0x00000001;
    public const uint FILE_SHARE_WRITE = 0x00000002;
    public const uint OPEN_EXISTING = 3;

    /// <summary>CTL_CODE(FILE_DEVICE_CD_ROM, 0x0000, METHOD_BUFFERED, FILE_READ_ACCESS)</summary>
    public const uint IOCTL_CDROM_READ_TOC = 0x00024000;

    /// <summary>CTL_CODE(FILE_DEVICE_CD_ROM, 0x0015, METHOD_BUFFERED, FILE_READ_ACCESS)</summary>
    public const uint IOCTL_CDROM_READ_TOC_EX = 0x00024054;

    /// <summary>CDROM_READ_TOC_EX_FORMAT_CDTEXT</summary>
    public const byte TOC_FORMAT_CDTEXT = 5;

    /// <summary>CTL_CODE(FILE_DEVICE_CD_ROM, 0x000F, METHOD_OUT_DIRECT, FILE_READ_ACCESS)</summary>
    public const uint IOCTL_CDROM_RAW_READ = 0x0002403E;

    /// <summary>TRACK_MODE_TYPE.CDDA</summary>
    public const int TRACK_MODE_CDDA = 2;

    /// <summary>Dimensione di CDROM_TOC: 4 byte di header + 100 TRACK_DATA da 8 byte.</summary>
    public const int CDROM_TOC_SIZE = 4 + 100 * 8;

    [StructLayout(LayoutKind.Sequential)]
    public struct RAW_READ_INFO
    {
        /// <summary>
        /// Attenzione: è un offset in byte calcolato con settori da 2048 byte (LBA * 2048),
        /// anche se i settori audio restituiti sono da 2352 byte. È una stranezza storica dell'API.
        /// </summary>
        public long DiskOffset;
        public uint SectorCount;
        public int TrackMode;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeviceIoControl(
        SafeFileHandle device,
        uint ioControlCode,
        void* inBuffer,
        int inBufferSize,
        void* outBuffer,
        int outBufferSize,
        out int bytesReturned,
        IntPtr overlapped);
}
