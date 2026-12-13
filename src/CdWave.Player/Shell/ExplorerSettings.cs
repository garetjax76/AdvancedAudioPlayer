using System.IO;
using Microsoft.Win32;

namespace CdWave.Player.Shell;

/// <summary>Le opzioni di visualizzazione di Esplora risorse dell'utente (lette una volta all'avvio).</summary>
public static class ExplorerSettings
{
    static ExplorerSettings()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
        ShowHidden = key?.GetValue("Hidden") as int? == 1;
        ShowProtectedSystemFiles = key?.GetValue("ShowSuperHidden") as int? == 1;
        HideFileExtensions = (key?.GetValue("HideFileExt") as int? ?? 1) == 1;
    }

    /// <summary>"Elementi nascosti" attivo.</summary>
    public static bool ShowHidden { get; }

    /// <summary>"Nascondi file protetti di sistema" disattivato.</summary>
    public static bool ShowProtectedSystemFiles { get; }

    /// <summary>"Estensioni nomi file" disattivato (il default di Windows).</summary>
    public static bool HideFileExtensions { get; }

    public static bool IsVisible(FileSystemInfo info)
    {
        var attributes = info.Attributes;
        bool hidden = attributes.HasFlag(FileAttributes.Hidden);
        bool system = attributes.HasFlag(FileAttributes.System);
        if (hidden && system && !ShowProtectedSystemFiles)
            return false;
        return !hidden || ShowHidden;
    }
}
