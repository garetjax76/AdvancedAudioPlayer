namespace CdWave.Core.Cd;

/// <summary>Una traccia della TOC del CD.</summary>
/// <param name="Number">Numero di traccia (1-99).</param>
/// <param name="StartLba">Primo settore della traccia (LBA, 0 = 00:02:00 MSF).</param>
/// <param name="SectorCount">Lunghezza in settori (75 settori = 1 secondo).</param>
/// <param name="IsAudio">False per le tracce dati (CD-ROM, CD Extra).</param>
public sealed record CdTrack(int Number, int StartLba, int SectorCount, bool IsAudio)
{
    /// <summary>Un settore audio: 588 frame stereo da 16 bit = 2352 byte.</summary>
    public const int BytesPerSector = 2352;
    public const int FramesPerSector = 588;
    public const int SectorsPerSecond = 75;

    public long ByteLength => (long)SectorCount * BytesPerSector;
    public long FrameCount => (long)SectorCount * FramesPerSector;
    public TimeSpan Duration => TimeSpan.FromSeconds(SectorCount / (double)SectorsPerSecond);
}
