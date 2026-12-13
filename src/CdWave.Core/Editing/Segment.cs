using CdWave.Core.Audio;

namespace CdWave.Core.Editing;

/// <summary>Un pezzo di una sorgente: i frame [Start, Start + Length) di <see cref="Source"/>.</summary>
public readonly record struct Segment(IAudioSource Source, long Start, long Length);
