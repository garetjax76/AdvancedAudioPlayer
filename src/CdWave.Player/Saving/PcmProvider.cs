using NAudio.Wave;

namespace CdWave.Player;

/// <summary>
/// Da float a PCM 16 o 24 bit, arrotondando al valore più vicino: l'audio nato a 16 (o 24) bit torna identico,
/// campione per campione. Così un CD salvato in WAV, AIFF o FLAC è una copia esatta del disco.
/// </summary>
public sealed class PcmProvider : IWaveProvider
{
    private readonly ISampleProvider source;
    private readonly int bytesPerSample;
    private float[] samples = [];

    public PcmProvider(ISampleProvider source, int bits)
    {
        if (bits is not (16 or 24))
            throw new ArgumentOutOfRangeException(nameof(bits));
        this.source = source;
        bytesPerSample = bits / 8;
        WaveFormat = new WaveFormat(source.WaveFormat.SampleRate, bits, source.WaveFormat.Channels);
    }

    public WaveFormat WaveFormat { get; }

    public int Read(byte[] buffer, int offset, int count)
    {
        int wanted = count / WaveFormat.BlockAlign * WaveFormat.Channels;
        if (samples.Length < wanted)
            samples = new float[wanted];
        int read = source.Read(samples, 0, wanted);
        var output = buffer.AsSpan(offset, read * bytesPerSample);
        if (bytesPerSample == 2)
        {
            for (int i = 0; i < read; i++)
                BitConverter.TryWriteBytes(output[(i * 2)..], (short)Scale(samples[i], 32768f));
        }
        else
        {
            for (int i = 0, at = 0; i < read; i++, at += 3)
            {
                int value = Scale(samples[i], 8388608f);
                output[at] = (byte)value;
                output[at + 1] = (byte)(value >> 8);
                output[at + 2] = (byte)(value >> 16);
            }
        }

        return output.Length;
    }

    private static int Scale(float sample, float full) => (int)Math.Clamp(MathF.Round(sample * full), -full, full - 1);
}
