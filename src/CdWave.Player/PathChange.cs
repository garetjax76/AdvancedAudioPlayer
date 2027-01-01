using System.IO;

namespace CdWave.Player;

/// <summary>Cosa diventa un percorso quando un file o una cartella che lo contiene cambia nome o posto.</summary>
public static class PathChange
{
    /// <returns>Il percorso nuovo, o null se la modifica non lo riguarda.</returns>
    public static string? Apply(string path, string oldPath, string newPath)
    {
        oldPath = oldPath.TrimEnd('\\');
        if (path.Equals(oldPath, StringComparison.OrdinalIgnoreCase))
            return newPath;
        return path.Length > oldPath.Length && path[oldPath.Length] == '\\' && path.StartsWith(oldPath, StringComparison.OrdinalIgnoreCase)
            ? newPath.TrimEnd('\\') + path[oldPath.Length..]
            : null;
    }

    /// <summary>
    /// È successo davvero, ed è ancora così? Lo stesso cambio può essere segnalato due volte, e molti programmi salvano
    /// rinominando per un attimo il file originale e mettendone uno nuovo al suo posto. Finire nel Cestino non conta.
    /// </summary>
    public static bool Happened(string oldPath, string newPath) =>
        !newPath.Contains(@"\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase) && Path.Exists(newPath)
        && (oldPath.Equals(newPath, StringComparison.OrdinalIgnoreCase) || !Path.Exists(oldPath));
}
