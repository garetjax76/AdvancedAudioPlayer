using CdWave.Core.Peaks;

namespace CdWave.Core.Audio;

/// <summary>
/// Audio ad accesso casuale, in float interleaved, che può caricarsi progressivamente
/// (file in decodifica, traccia CD in lettura). È la "materia prima" a cui puntano i segmenti
/// della <see cref="Editing.EditTimeline"/>: non viene mai modificata.
/// </summary>
public interface IAudioSource : IDisposable
{
    int SampleRate { get; }

    int Channels { get; }

    long FrameCount { get; }

    /// <summary>Picchi per la forma d'onda, riempiti man mano che i dati arrivano.</summary>
    PeakData Peaks { get; }

    bool IsFullyLoaded { get; }

    double LoadProgress { get; }

    /// <summary>Errore non recuperabile del caricamento, se c'è stato.</summary>
    Exception? Error { get; }

    /// <summary>
    /// Copia i frame a partire da <paramref name="frame"/> in <paramref name="destination"/> (interleaved).
    /// Si ferma al primo dato non ancora disponibile o alla fine. Ritorna i frame copiati.
    /// </summary>
    int Read(long frame, Span<float> destination);

    /// <summary>Chiede di caricare per prima la zona che parte da <paramref name="frame"/>.</summary>
    void Prioritize(long frame);

    bool IsRangeLoaded(long frame, long count);
}
