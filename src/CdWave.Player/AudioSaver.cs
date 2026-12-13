using System.IO;
using CdWave.Core.Editing;
using NAudio.MediaFoundation;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace CdWave.Player;

public enum SaveKind
{
    Wav,
    Aiff,
    MediaFoundation,
}

/// <summary>Un formato in cui si può salvare. <see cref="Subtype"/> e <see cref="BitRate"/> servono solo ai formati Media Foundation.</summary>
public sealed record SaveFormat(string Label, string Extension, SaveKind Kind, int BitsPerSample, Guid Subtype = default, int BitRate = 0)
{
    public string Filter => $"{Label}|*{Extension}";

    public bool IsLossy => Kind == SaveKind.MediaFoundation && Subtype != AudioSaver.FlacSubtype;
}

/// <summary>
/// Salva il brano montato. WAV e AIFF li scrive NAudio; FLAC, MP3, M4A (AAC) e WMA passano dai
/// codificatori di Windows (Media Foundation): vengono proposti solo quelli presenti su questo PC.
/// Scrive prima in un file temporaneo nella stessa cartella e poi lo rinomina, così si può
/// sovrascrivere anche il file di partenza.
/// </summary>
public static class AudioSaver
{
    /// <summary>MFAudioFormat_FLAC (non presente tra le costanti di NAudio).</summary>
    public static readonly Guid FlacSubtype = new("0000F1AC-0000-0010-8000-00AA00389B71");

    private static readonly Lazy<IReadOnlyList<SaveFormat>> Formats = new(BuildFormats);

    public static IReadOnlyList<SaveFormat> AvailableFormats => Formats.Value;

    /// <summary>Formato proposto: quello del file di partenza se lo sappiamo scrivere, altrimenti WAV.</summary>
    public static SaveFormat DefaultFor(string? sourceExtension, bool fromCd)
    {
        var formats = AvailableFormats;
        if (!fromCd && sourceExtension is not null)
        {
            string ext = sourceExtension.Equals(".aif", StringComparison.OrdinalIgnoreCase) ? ".aiff" : sourceExtension;
            var sameType = formats.Where(f => f.Extension.Equals(ext, StringComparison.OrdinalIgnoreCase)).ToList();
            if (sameType.Count > 0)
                return sameType.FirstOrDefault(f => f.BitsPerSample == 24) ?? sameType[0];
        }

        return formats.First(f => f.Kind == SaveKind.Wav && f.BitsPerSample == (fromCd ? 16 : 24));
    }

    /// <summary>Il formato che corrisponde all'estensione scritta dall'utente (se diversa da quella del filtro scelto).</summary>
    public static SaveFormat? ForExtension(string extension, SaveFormat preferred)
    {
        if (extension.Equals(".aif", StringComparison.OrdinalIgnoreCase))
            extension = ".aiff";
        if (preferred.Extension.Equals(extension, StringComparison.OrdinalIgnoreCase))
            return preferred;
        var sameType = AvailableFormats.Where(f => f.Extension.Equals(extension, StringComparison.OrdinalIgnoreCase)).ToList();
        return sameType.FirstOrDefault(f => f.BitsPerSample == preferred.BitsPerSample) ?? sameType.FirstOrDefault();
    }

    public static void Save(TimelineLayout layout, int sampleRate, int channels, string path, SaveFormat format, CancellationToken token)
    {
        if (format.Kind == SaveKind.Wav)
        {
            WavExporter.Export(layout, sampleRate, channels, path, format.BitsPerSample, token); // ha già il suo file temporaneo
            return;
        }

        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        // L'estensione finale serve a Media Foundation per scegliere il contenitore.
        string temp = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(path)}.aap-tmp{format.Extension}");
        try
        {
            ISampleProvider source = new LayoutSampleProvider(layout, sampleRate, channels, token);
            if (format.Kind == SaveKind.Aiff)
            {
                var pcm = ToPcm(source, format.BitsPerSample);
                using var writer = new AiffFileWriter(temp, pcm.WaveFormat); // converte lui in big-endian
                var block = new byte[pcm.WaveFormat.AverageBytesPerSecond / 4 / pcm.WaveFormat.BlockAlign * pcm.WaveFormat.BlockAlign];
                int read;
                while ((read = pcm.Read(block, 0, block.Length)) > 0)
                    writer.Write(block, 0, read);
            }
            else
            {
                EncodeWithMediaFoundation(source, temp, format);
            }

            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    private static void EncodeWithMediaFoundation(ISampleProvider source, string temp, SaveFormat format)
    {
        MediaFoundationApi.Startup();

        // I codificatori con perdita di Windows accettano solo 44.1 o 48 kHz.
        if (format.IsLossy && source.WaveFormat.SampleRate is not (44100 or 48000))
            source = new WdlResamplingSampleProvider(source, 48000);

        var input = ToPcm(source, format.BitsPerSample);
        if (format.Subtype == AudioSubtypes.MFAudioFormat_MP3)
        {
            MediaFoundationEncoder.EncodeToMp3(input, temp, format.BitRate);
        }
        else if (format.Subtype == AudioSubtypes.MFAudioFormat_AAC)
        {
            MediaFoundationEncoder.EncodeToAac(input, temp, format.BitRate);
        }
        else if (format.Subtype == AudioSubtypes.MFAudioFormat_WMAudioV8)
        {
            MediaFoundationEncoder.EncodeToWma(input, temp, format.BitRate);
        }
        else
        {
            // FLAC: tipo di uscita con stessa frequenza, canali e bit dell'ingresso.
            var wave = input.WaveFormat;
            var mediaType = MediaFoundationEncoder.GetOutputMediaTypes(format.Subtype)
                .FirstOrDefault(m => m.SampleRate == wave.SampleRate && m.ChannelCount == wave.Channels && m.BitsPerSample == wave.BitsPerSample)
                ?? throw new NotSupportedException(
                    $"Il codificatore {format.Label} di Windows non accetta {wave.SampleRate} Hz / {wave.Channels} canali / {wave.BitsPerSample} bit.");
            using var encoder = new MediaFoundationEncoder(mediaType);
            encoder.Encode(temp, input);
        }
    }

    private static IWaveProvider ToPcm(ISampleProvider source, int bits) =>
        bits == 24 ? new SampleToWaveProvider24(source) : new SampleToWaveProvider16(source);

    private static IReadOnlyList<SaveFormat> BuildFormats()
    {
        var formats = new List<SaveFormat>
        {
            new("WAV 16 bit", ".wav", SaveKind.Wav, 16),
            new("WAV 24 bit", ".wav", SaveKind.Wav, 24),
            new("WAV 32 bit float", ".wav", SaveKind.Wav, 32),
            new("AIFF 16 bit", ".aiff", SaveKind.Aiff, 16),
            new("AIFF 24 bit", ".aiff", SaveKind.Aiff, 24),
        };

        try
        {
            MediaFoundationApi.Startup();
            if (HasEncoder(FlacSubtype))
            {
                formats.Add(new SaveFormat("FLAC 16 bit", ".flac", SaveKind.MediaFoundation, 16, FlacSubtype));
                formats.Add(new SaveFormat("FLAC 24 bit", ".flac", SaveKind.MediaFoundation, 24, FlacSubtype));
            }

            if (HasEncoder(AudioSubtypes.MFAudioFormat_MP3))
                formats.Add(new SaveFormat("MP3 320 kbps", ".mp3", SaveKind.MediaFoundation, 16, AudioSubtypes.MFAudioFormat_MP3, 320000));
            if (HasEncoder(AudioSubtypes.MFAudioFormat_AAC))
                formats.Add(new SaveFormat("M4A (AAC) 192 kbps", ".m4a", SaveKind.MediaFoundation, 16, AudioSubtypes.MFAudioFormat_AAC, 192000));
            if (HasEncoder(AudioSubtypes.MFAudioFormat_WMAudioV8))
                formats.Add(new SaveFormat("WMA 192 kbps", ".wma", SaveKind.MediaFoundation, 16, AudioSubtypes.MFAudioFormat_WMAudioV8, 192000));
        }
        catch (Exception)
        {
            // Media Foundation assente (es. Windows N senza Media Feature Pack): restano WAV e AIFF
        }

        return formats;
    }

    private static bool HasEncoder(Guid subtype)
    {
        try
        {
            return MediaFoundationEncoder.GetOutputMediaTypes(subtype).Length > 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>Legge la versione montata dall'inizio alla fine, limitando i valori a ±1.</summary>
    private sealed class LayoutSampleProvider(TimelineLayout layout, int sampleRate, int channels, CancellationToken token) : ISampleProvider
    {
        private long position;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);

        public int Read(float[] buffer, int offset, int count)
        {
            token.ThrowIfCancellationRequested();
            int frames = (int)Math.Min(count / channels, layout.Length - position);
            if (frames <= 0)
                return 0;

            var span = buffer.AsSpan(offset, frames * channels);
            int got = layout.Read(position, span, channels);
            if (got == 0)
                throw new InvalidOperationException("Dati audio non ancora disponibili.");

            for (int i = 0; i < got * channels; i++)
                span[i] = Math.Clamp(span[i], -1f, 1f);
            position += got;
            return got * channels;
        }
    }
}
