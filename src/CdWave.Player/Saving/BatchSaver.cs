using System.IO;
using System.Runtime.InteropServices;
using CdWave.Core.Cd;
using CdWave.Core.Localization;
using CdWave.Player.Shell;
using NAudio.Wave;

namespace CdWave.Player;

/// <summary>
/// Salva più brani uno dopo l'altro nello stesso formato: le tracce di un CD (rip) o i brani della playlist (conversione).
/// Le tracce CD si leggono tramite <see cref="CdLibrary"/>: quelle già in memoria si salvano subito, e la traccia che si
/// sta ascoltando ha comunque la precedenza sul lettore. Se un brano non riesce si va avanti con gli altri.
/// </summary>
public static class BatchSaver
{
    /// <summary>Quanto pesa la lettura del disco nell'avanzamento di una traccia CD: il resto è la scrittura.</summary>
    private const double ReadingShare = 0.9;

    public sealed record Progress(int Index, int Count, string FileName, double Fraction);

    /// <param name="WithErrors">Tracce CD salvate, ma con settori illeggibili sostituiti da silenzio.</param>
    public sealed record Result(IReadOnlyList<string> Files, IReadOnlyList<(string Name, string Error)> Failed, int WithErrors);

    /// <summary>Va chiamata dal thread della UI (usa <see cref="CdLibrary"/>); legge e scrive in background.</summary>
    public static async Task<Result> RunAsync(CdLibrary library, IReadOnlyList<(TrackJob Job, string Path)> items, SaveFormat format,
        IProgress<Progress> progress, CancellationToken token)
    {
        var files = new List<string>();
        var failed = new List<(string, string)>();
        int withErrors = 0;

        for (int i = 0; i < items.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var (job, path) = items[i];
            int index = i;
            string fileName = Path.GetFileName(path);
            void Report(double fraction) => progress.Report(new Progress(index, items.Count, fileName, fraction));
            Report(0);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (job.IsCd)
                    withErrors += await SaveCdTrackAsync(library, job, path, format, Report, token) ? 1 : 0;
                else
                    await Task.Run(() => SaveFile(job.SourcePath!, path, format, Report, token), token);
                files.Add(path);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                failed.Add((fileName, ex.Message));
            }
        }

        return new Result(files, failed, withErrors);
    }

    private static void SaveFile(string source, string path, SaveFormat format, Action<double> report, CancellationToken token)
    {
        using var reader = new AudioFileReader(source);
        double total = Math.Max(1, reader.Length / (double)reader.WaveFormat.BlockAlign * reader.WaveFormat.Channels);
        AudioSaver.Save(new MeteredProvider(reader, samples => report(Math.Min(1, samples / total))), path, format,
            temp => ShellInfo.CopyMusicTags(source, temp), token,
            beforeReplace: reader.Dispose); // si può convertire un file sovrascrivendolo
    }

    /// <returns>True se la traccia aveva settori illeggibili.</returns>
    private static async Task<bool> SaveCdTrackAsync(CdLibrary library, TrackJob job, string path, SaveFormat format, Action<double> report, CancellationToken token)
    {
        var cache = library.Request(job.Drive!, job.Track!);
        try
        {
            while (!cache.IsComplete && cache.Error is null)
            {
                report(cache.Progress * ReadingShare);
                await Task.Delay(150, token);
            }

            if (cache.Error is { } error)
                throw new IOException(error.Message, error);
            if (cache.FailedChunks >= cache.ChunkCount)
                throw new IOException(L.T("cd.unreadable")); // disco tolto: meglio nessun file che un file muto

            var tags = MusicTags.FromCdText(job.Drive!, job.Track!);
            double total = Math.Max(1, job.Track!.FrameCount * 2);
            await Task.Run(() => AudioSaver.Save(
                new MeteredProvider(new CdCacheProvider(cache), samples => report(ReadingShare + (1 - ReadingShare) * Math.Min(1, samples / total))),
                path, format, tags is null ? null : temp => ShellInfo.SetMusicTags(temp, tags), token), token);
            return cache.FailedChunks > 0;
        }
        finally
        {
            library.Unpin(job.Drive!, job.Track!);
        }
    }

    /// <summary>Una traccia già tutta in memoria, dall'inizio alla fine.</summary>
    public sealed class CdCacheProvider(CdTrackCache cache) : ISampleProvider
    {
        private byte[] bytes = [];
        private long position;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2);

        public int Read(float[] buffer, int offset, int count)
        {
            if (bytes.Length < count * 2)
                bytes = new byte[count * 2];
            int read = cache.ReadAvailable(position, bytes.AsSpan(0, count * 2));
            position += read;
            var samples = MemoryMarshal.Cast<byte, short>(bytes.AsSpan(0, read));
            for (int i = 0; i < samples.Length; i++)
                buffer[offset + i] = samples[i] / 32768f;
            return samples.Length;
        }
    }

    private sealed class MeteredProvider(ISampleProvider source, Action<double> samplesRead) : ISampleProvider
    {
        private double total;
        private double reported;

        public WaveFormat WaveFormat => source.WaveFormat;

        public int Read(float[] buffer, int offset, int count)
        {
            int read = source.Read(buffer, offset, count);
            total += read;
            if (total - reported >= WaveFormat.SampleRate * WaveFormat.Channels * 2.0 || read == 0) // ogni 2 secondi di musica
            {
                reported = total;
                samplesRead(total);
            }

            return read;
        }
    }
}
