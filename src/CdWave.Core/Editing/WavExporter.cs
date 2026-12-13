using NAudio.Wave;

namespace CdWave.Core.Editing;

public static class WavExporter
{
    private const int BlockFrames = 16384;

    /// <summary>
    /// Scrive la layout in un WAV (16 o 24 bit PCM, oppure 32 bit float).
    /// Scrive prima in un file temporaneo e poi lo rinomina: si può sovrascrivere anche il file
    /// di partenza, perché a decodifica finita non è più aperto.
    /// I dati devono essere già tutti caricati (vedi <see cref="TimelineLayout.WaitUntilLoadedAsync"/>).
    /// </summary>
    public static void Export(TimelineLayout layout, int sampleRate, int channels, string path, int bitsPerSample,
        CancellationToken token)
    {
        var format = bitsPerSample == 32
            ? WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels)
            : new WaveFormat(sampleRate, bitsPerSample, channels);

        string temp = path + ".tmp";
        try
        {
            using (var writer = new WaveFileWriter(temp, format))
            {
                var buffer = new float[BlockFrames * channels];
                for (long position = 0; position < layout.Length;)
                {
                    token.ThrowIfCancellationRequested();
                    int wanted = (int)Math.Min(BlockFrames, layout.Length - position);
                    int got = layout.Read(position, buffer.AsSpan(0, wanted * channels), channels);
                    if (got == 0)
                        throw new InvalidOperationException("Dati audio non ancora disponibili.");

                    int samples = got * channels;
                    if (bitsPerSample != 32)
                    {
                        // NAudio non limita i valori: oltre ±1 l'intero andrebbe in overflow.
                        for (int i = 0; i < samples; i++)
                            buffer[i] = Math.Clamp(buffer[i], -1f, 1f);
                    }

                    writer.WriteSamples(buffer, 0, samples);
                    position += got;
                }
            }

            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }
}
