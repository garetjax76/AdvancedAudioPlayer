namespace CdWave.Player.Shell;

/// <summary>Ordinamento "naturale" di Esplora risorse: "Traccia 2" prima di "Traccia 10".</summary>
public sealed class LogicalComparer : IComparer<string>
{
    public static readonly LogicalComparer Instance = new();

    public int Compare(string? x, string? y) => ShellNative.StrCmpLogicalW(x ?? "", y ?? "");
}
