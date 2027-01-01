using System.IO;
using CdWave.Core.Editing;
using CdWave.Core.Localization;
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

    /// <summary>Quanto spazio occuperà, all'incirca (per i FLAC dipende dalla musica: in media il 60%).</summary>
    public double EstimateBytes(TimeSpan duration, int sampleRate = 44100, int channels = 2) =>
        duration.TotalSeconds * (IsLossy ? BitRate / 8.0
            : sampleRate * (double)channels * BitsPerSample / 8 * (Subtype == AudioSaver.FlacSubtype ? 0.6 : 1));

    public override string ToString() => Label;
}

/// <summary>
/// Salva un brano. WAV e AIFF li scrive NAudio; FLAC, MP3, M4A (AAC) e WMA passano dai
/// codificatori di Windows (Media Foundation): vengono proposti solo quelli presenti su questo PC.
/// Scrive prima in un file temporaneo nella stessa cartella e poi lo rinomina, così si può
/// sovrascrivere anche il file di partenza.
/// </summary>
public static class AudioSaver
{
    /// <summary>MFAudioFormat_FLAC (non presente tra le costanti di NAudio).</summary>
    public static readonly Guid FlacSubtype = new("0000F1AC-0000-0010-8000-00AA00389B71");

    /// <summary>Nel nome del file che si sta ancora scrivendo.</summary>
    public const string TempMark = ".aap-tmp";

    private static readonly Lazy<IReadOnlyList<SaveFormat>> Formats = new(BuildFormats);

    public static IReadOnlyList<SaveFormat> AvailableFormats => Formats.Value;

    /// <summary>I formati per un CD, che è a 16 bit: quelli a 24 e 32 occuperebbero di più senza aggiungere niente.</summary>
    public static IReadOnlyList<SaveFormat> CdFormats { get; } = AvailableFormats.Where(f => f.BitsPerSample == 16).ToList();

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

    /// <summary>Salva la versione montata di un brano.</summary>
    public static void Save(TimelineLayout layout, int sampleRate, int channels, string path, SaveFormat format, Action<string>? writeTags, CancellationToken token) =>
        Save(new LayoutSampleProvider(layout, sampleRate, channels), path, format, writeTags, token);

    /// <param name="writeTags">Chiamata con il file appena scritto: ci mette titolo, artista, album…</param>
    /// <param name="beforeReplace">Chiamata a file scritto, prima di metterlo al suo posto: chiude la sorgente, se è il file che si sta sovrascrivendo.</param>
    public static void Save(ISampleProvider source, string path, SaveFormat format, Action<string>? writeTags, CancellationToken token, Action? beforeReplace = null)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        // L'estensione finale serve a Media Foundation per scegliere il contenitore.
        string temp = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(path)}{TempMark}{format.Extension}");
        try
        {
            source = new CancellableProvider(source, token);
            switch (format.Kind)
            {
                case SaveKind.Wav:
                    WriteWav(source, temp, format.BitsPerSample);
                    break;
                case SaveKind.Aiff:
                    WriteAiff(source, temp, format.BitsPerSample);
                    break;
                default:
                    EncodeWithMediaFoundation(source, temp, format);
                    break;
            }

            token.ThrowIfCancellationRequested();
            writeTags?.Invoke(temp);
            beforeReplace?.Invoke();
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    private static void WriteWav(ISampleProvider source, string temp, int bits)
    {
        IWaveProvider data = bits == 32 ? new SampleToWaveProvider(source) : new PcmProvider(source, bits);
        using var writer = new WaveFileWriter(temp, data.WaveFormat);
        Copy(data, writer);
    }

    private static void WriteAiff(ISampleProvider source, string temp, int bits)
    {
        var data = new PcmProvider(source, bits);
        using var writer = new AiffFileWriter(temp, data.WaveFormat); // converte lui in big-endian
        Copy(data, writer);
    }

    private static void Copy(IWaveProvider data, Stream writer)
    {
        var block = new byte[data.WaveFormat.SampleRate / 4 * data.WaveFormat.BlockAlign];
        int read;
        while ((read = data.Read(block, 0, block.Length)) > 0)
            writer.Write(block, 0, read);
    }

    private static void EncodeWithMediaFoundation(ISampleProvider source, string temp, SaveFormat format)
    {
        MediaFoundationApi.Startup();

        // I codificatori con perdita di Windows accettano solo 44.1 o 48 kHz.
        if (format.IsLossy && source.WaveFormat.SampleRate is not (44100 or 48000))
            source = new WdlResamplingSampleProvider(source, 48000);

        var input = new PcmProvider(source, format.BitsPerSample);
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
                ?? throw new NotSupportedException(L.T("save.encoderRejects", format.Label, wave.SampleRate, wave.Channels, wave.BitsPerSample));
            using var encoder = new MediaFoundationEncoder(mediaType);
            encoder.Encode(temp, input);
        }
    }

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

            AddLossy(formats, "MP3", ".mp3", AudioSubtypes.MFAudioFormat_MP3, 320, 192, 128, 64);
            AddLossy(formats, "M4A (AAC)", ".m4a", AudioSubtypes.MFAudioFormat_AAC, 192, 128, 96);
            AddLossy(formats, "WMA", ".wma", AudioSubtypes.MFAudioFormat_WMAudioV8, 192, 128, 64);
        }
        catch (Exception)
        {
            // Media Foundation assente (es. Windows N senza Media Feature Pack): restano WAV e AIFF
        }

        return formats;
    }

    private static void AddLossy(List<SaveFormat> formats, string name, string extension, Guid subtype, params int[] kilobits)
    {
        if (HasEncoder(subtype))
            formats.AddRange(kilobits.Select(k => new SaveFormat($"{name} {k} kbps", extension, SaveKind.MediaFoundation, 16, subtype, k * 1000)));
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

    private sealed class CancellableProvider(ISampleProvider source, CancellationToken token) : ISampleProvider
    {
        public WaveFormat WaveFormat => source.WaveFormat;

        public int Read(float[] buffer, int offset, int count)
        {
            token.ThrowIfCancellationRequested();
            return source.Read(buffer, offset, count);
        }
    }

    /// <summary>Legge la versione montata dall'inizio alla fine.</summary>
    private sealed class LayoutSampleProvider(TimelineLayout layout, int sampleRate, int channels) : ISampleProvider
    {
        private long position;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);

        public int Read(float[] buffer, int offset, int count)
        {
            int frames = (int)Math.Min(count / channels, layout.Length - position);
            if (frames <= 0)
                return 0;

            int got = layout.Read(position, buffer.AsSpan(offset, frames * channels), channels);
            if (got == 0)
                throw new InvalidOperationException(L.T("save.notLoaded"));
            position += got;
            return got * channels;
        }
    }
}
