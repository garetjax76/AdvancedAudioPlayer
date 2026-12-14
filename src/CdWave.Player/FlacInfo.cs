using System.IO;

namespace CdWave.Player;

/// <summary>
/// Legge la durata esatta di un FLAC dall'intestazione (blocco STREAMINFO).
/// Serve perché il lettore FLAC di Windows (Media Foundation) a volte stima una durata più corta
/// del vero, per esempio con lunghi tratti di silenzio che si comprimono moltissimo.
/// </summary>
public static class FlacInfo
{
    public static bool TryReadTotalFrames(string path, out long frames, out int sampleRate) =>
        TryReadStreamInfo(path, out frames, out sampleRate, out _) && frames > 0;

    /// <summary>Bit per campione dichiarati nello STREAMINFO (es. 16 o 24).</summary>
    public static int? ReadBitsPerSample(string path) =>
        TryReadStreamInfo(path, out _, out _, out int bits) && bits > 0 ? bits : null;

    private static bool TryReadStreamInfo(string path, out long frames, out int sampleRate, out int bitsPerSample)
    {
        frames = 0;
        sampleRate = 0;
        bitsPerSample = 0;
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[42]; // "fLaC" + intestazione del blocco (4) + STREAMINFO (34)
            if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length)
                return false;
            if (header[0] != 'f' || header[1] != 'L' || header[2] != 'a' || header[3] != 'C' || (header[4] & 0x7F) != 0)
                return false; // non è un FLAC nativo, o il primo blocco non è STREAMINFO

            var info = header[8..];
            sampleRate = (info[10] << 12) | (info[11] << 4) | (info[12] >> 4);
            bitsPerSample = (((info[12] & 0x01) << 4) | (info[13] >> 4)) + 1;
            frames = ((long)(info[13] & 0x0F) << 32) | ((long)info[14] << 24) | ((long)info[15] << 16) | ((long)info[16] << 8) | info[17];
            return sampleRate > 0; // frames = 0 vuol dire "sconosciuto" secondo le specifiche
        }
        catch (Exception)
        {
            return false;
        }
    }
}
