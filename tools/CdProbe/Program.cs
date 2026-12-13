// CdProbe: prova a riga di comando della lettura CD, senza interfaccia.
//   CdProbe            -> prima unità CD trovata
//   CdProbe E          -> unità E:
// Stampa la TOC, legge i primi 10 secondi della prima traccia audio e mostra velocità e picco.

using System.Diagnostics;
using System.Runtime.InteropServices;
using CdWave.Core.Cd;

char? letter = args.Length > 0
    ? char.ToUpperInvariant(args[0][0])
    : DriveInfo.GetDrives().FirstOrDefault(d => d.DriveType == DriveType.CDRom)?.Name[0];

if (letter is null)
{
    Console.Error.WriteLine("Nessuna unità CD trovata.");
    return 1;
}

try
{
    using var drive = CdDrive.Open(letter.Value);
    Console.WriteLine($"Unità {drive.Letter}: — {drive.Tracks.Count} tracce");
    foreach (var t in drive.Tracks)
        Console.WriteLine($"  {t.Number,2}  {(t.IsAudio ? "audio" : "dati ")}  LBA {t.StartLba,7}  {t.SectorCount,7} settori  {t.Duration:m\\:ss}");

    var track = drive.Tracks.FirstOrDefault(t => t.IsAudio);
    if (track is null)
    {
        Console.WriteLine("Nessuna traccia audio.");
        return 0;
    }

    int sectors = Math.Min(track.SectorCount, 10 * CdTrack.SectorsPerSecond);
    var buffer = new byte[CdDrive.MaxSectorsPerRead * CdTrack.BytesPerSector];
    int peak = 0;

    var sw = Stopwatch.StartNew();
    for (int s = 0; s < sectors; s += CdDrive.MaxSectorsPerRead)
    {
        int n = Math.Min(CdDrive.MaxSectorsPerRead, sectors - s);
        drive.ReadSectors(track.StartLba + s, n, buffer);
        foreach (short v in MemoryMarshal.Cast<byte, short>(buffer.AsSpan(0, n * CdTrack.BytesPerSector)))
            peak = Math.Max(peak, Math.Abs((int)v));
    }
    sw.Stop();

    double seconds = sectors / (double)CdTrack.SectorsPerSecond;
    double dbfs = 20 * Math.Log10(Math.Max(1, peak) / 32768.0);
    Console.WriteLine($"Letti {seconds:0.0} s della traccia {track.Number} in {sw.Elapsed.TotalSeconds:0.00} s " +
                      $"({seconds / sw.Elapsed.TotalSeconds:0.0}x, include lo spin-up), picco {dbfs:0.0} dBFS");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Errore: {ex.Message}");
    return 2;
}
