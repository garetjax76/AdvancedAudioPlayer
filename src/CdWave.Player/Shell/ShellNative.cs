using System.Runtime.InteropServices;

namespace CdWave.Player.Shell;

/// <summary>P/Invoke verso la shell di Windows (shell32, shlwapi, ole32, user32).</summary>
internal static class ShellNative
{
    public const uint SHGFI_SMALLICON = 0x00000001;
    public const uint SHGFI_PIDL = 0x00000008;
    public const uint SHGFI_USEFILEATTRIBUTES = 0x00000010;
    public const uint SHGFI_ICON = 0x00000100;
    public const uint SHGFI_DISPLAYNAME = 0x00000200;
    public const uint SHGFI_TYPENAME = 0x00000400;

    public const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
    public const uint FILE_ATTRIBUTE_NORMAL = 0x80;

    public const uint SEE_MASK_INVOKEIDLIST = 0x0000000C;
    public const int SW_SHOW = 5;

    public const ushort VT_UI4 = 19;
    public const ushort VT_LPWSTR = 31;
    public const ushort VT_UI8 = 21;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SHELLEXECUTEINFO
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public string? lpVerb;
        public string? lpFile;
        public string? lpParameters;
        public string? lpDirectory;
        public int nShow;
        public IntPtr hInstApp;
        public IntPtr lpIDList;
        public string? lpClass;
        public IntPtr hkeyClass;
        public uint dwHotKey;
        public IntPtr hIcon;
        public IntPtr hProcess;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    /// <summary>Solo i campi che servono: il tipo e il valore a 64 bit (24 byte su x64).</summary>
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    public struct PROPVARIANT
    {
        [FieldOffset(0)]
        public ushort vt;

        [FieldOffset(8)]
        public ulong uhVal;
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPropertyStore
    {
        void GetCount(out uint count);

        void GetAt(uint index, out PROPERTYKEY key);

        void GetValue(ref PROPERTYKEY key, out PROPVARIANT value);

        void SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);

        void Commit();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr SHGetFileInfo(string path, uint fileAttributes, ref SHFILEINFO info, uint infoSize, uint flags);

    [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW", CharSet = CharSet.Unicode)]
    public static extern IntPtr SHGetFileInfoPidl(IntPtr pidl, uint fileAttributes, ref SHFILEINFO info, uint infoSize, uint flags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern int SHParseDisplayName(string name, IntPtr bindingContext, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);

    [DllImport("shell32.dll")]
    public static extern int SHGetKnownFolderPath(ref Guid folderId, uint flags, IntPtr token, out IntPtr path);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr ILCreateFromPathW(string path);

    [DllImport("shell32.dll")]
    public static extern void ILFree(IntPtr pidl);

    [DllImport("shell32.dll")]
    public static extern int SHOpenFolderAndSelectItems(IntPtr folder, uint count, IntPtr items, uint flags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    public static extern void SHGetPropertyStoreFromParsingName(string path, IntPtr bindContext, int flags, ref Guid iid,
        out IPropertyStore store);

    [DllImport("ole32.dll")]
    public static extern void CoTaskMemFree(IntPtr memory);

    [DllImport("ole32.dll")]
    public static extern int PropVariantClear(ref PROPVARIANT value);

    /// <summary>Porta un valore al tipo che la proprietà si aspetta (es. da testo a numero o a elenco di testi).</summary>
    [DllImport("propsys.dll")]
    public static extern int PSCoerceToCanonicalValue(ref PROPERTYKEY key, ref PROPVARIANT value);

    /// <summary>Converte qualsiasi PROPVARIANT (anche vettori di stringhe, uniti con "; ") in testo.</summary>
    [DllImport("propsys.dll", CharSet = CharSet.Unicode)]
    public static extern int PropVariantToStringAlloc(ref PROPVARIANT value, out IntPtr text);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyIcon(IntPtr icon);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    public static extern int StrCmpLogicalW(string a, string b);
}
