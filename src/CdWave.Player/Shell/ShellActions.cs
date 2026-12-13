using System.Diagnostics;
using System.Runtime.InteropServices;
using static CdWave.Player.Shell.ShellNative;

namespace CdWave.Player.Shell;

/// <summary>Azioni del menu contestuale che passano dalla shell di Windows.</summary>
public static class ShellActions
{
    /// <summary>Apre la cartella in Esplora risorse e seleziona l'elemento (riusa una finestra già aperta).</summary>
    public static void ShowInExplorer(string path)
    {
        IntPtr pidl = ILCreateFromPathW(path);
        if (pidl == IntPtr.Zero)
        {
            Process.Start("explorer.exe", $"/select,\"{path}\"");
            return;
        }

        try
        {
            Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(pidl, 0, IntPtr.Zero, 0));
        }
        finally
        {
            ILFree(pidl);
        }
    }

    /// <summary>Apre una cartella in Esplora risorse, o un file con l'app predefinita.</summary>
    public static void Open(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    /// <summary>La finestra "Proprietà" di Esplora risorse.</summary>
    public static void ShowProperties(string path)
    {
        var info = new SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
            fMask = SEE_MASK_INVOKEIDLIST,
            lpVerb = "properties",
            lpFile = path,
            nShow = SW_SHOW,
        };
        ShellExecuteEx(ref info);
    }
}
