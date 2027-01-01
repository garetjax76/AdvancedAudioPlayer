using System.IO;
using CdWave.Core.Localization;
using CdWave.Player.Shell;

namespace CdWave.Player;

/// <summary>
/// Descrizione breve del formato di un brano per l'intestazione, es. "FLAC · 24 bit", "MP3 · 320 kbps", "CD audio · 16 bit".
/// Per i formati senza perdita conta la risoluzione, per quelli compressi il bitrate.
/// </summary>
public static class AudioFormatLabel
{
    public static string Cd => L.T("cd.audio") + " · 16 bit";

    /// <summary>Legge le proprietà del file: può accedere al disco, chiamarla in background.</summary>
    public static string ForFile(string path)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        string name = extension switch
        {
            ".wav" => "WAV",
            ".flac" => "FLAC",
            ".aif" or ".aiff" => "AIFF",
            ".mp3" => "MP3",
            ".m4a" => "M4A (AAC)",
            ".aac" => "AAC",
            ".wma" => "WMA",
            _ => extension.TrimStart('.').ToUpperInvariant(),
        };
        bool lossless = extension is ".wav" or ".flac" or ".aif" or ".aiff";

        var (bitsPerSecond, bitsPerSample) = ShellInfo.GetAudioFormat(path);
        if (lossless)
        {
            int? bits = extension == ".flac" ? FlacInfo.ReadBitsPerSample(path) ?? (int?)bitsPerSample : (int?)bitsPerSample;
            return bits is { } b ? $"{name} · {b} bit" : name;
        }

        return bitsPerSecond is { } bps ? $"{name} · {Math.Round(bps / 1000.0):0} kbps" : name;
    }
}
