using System.IO;
using CdWave.Core.Cd;
using NAudio.Wave;

namespace CdWave.Player;

/// <summary>
/// Salva le tracce audio di un CD come WAV (44.1 kHz, 16 bit, stereo): copia esatta dei dati del disco.
/// Legge tramite <see cref="CdLibrary"/>: le tracce già in memoria si salvano subito, e la traccia che si
/// sta ascoltando ha comunque la precedenza sul lettore.
/// </summary>
public static class CdRipper
{
    public sealed record Progress(int TrackIndex, int TrackCount, CdTrack Track, double TrackProgress, string FileName);

    public sealed record Result(IReadOnlyList<string> Files, int TracksWithErrors);

    /// <summary>Cartella proposta: Musica\Album (dal CD-Text) oppure Musica\CD audio data.</summary>
    public static string SuggestFolder(CdDrive drive)
    {
        string music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        string name = drive.CdText is { } text && (text.AlbumTitle ?? text.AlbumPerformer) is not null
            ? string.Join(" - ", new[] { text.AlbumPerformer, text.AlbumTitle }.Where(s => !string.IsNullOrWhiteSpace(s)))
            : $"CD audio {DateTime.Now:yyyy-MM-dd HH.mm}";
        return Path.Combine(music, SafeFileName(name));
    }

    /// <summary>"01 - Titolo.wav" se c'è il CD-Text, altrimenti "Traccia 01.wav".</summary>
    public static string FileNameFor(CdDrive drive, CdTrack track)
    {
        string? title = drive.CdText?.Get(track.Number)?.Title;
        return SafeFileName(title is null ? $"Traccia {track.Number:00}" : $"{track.Number:00} - {title}") + ".wav";
    }

    /// <summary>Va chiamata dal thread della UI (usa <see cref="CdLibrary"/>); il disco si legge in background.</summary>
    public static async Task<Result> RipAsync(CdLibrary library, CdDrive drive, IReadOnlyList<CdTrack> tracks, string folder,
        IProgress<Progress> progress, CancellationToken token)
    {
        Directory.CreateDirectory(folder);
        var files = new List<string>();
        int withErrors = 0;

        for (int i = 0; i < tracks.Count; i++)
        {
            var track = tracks[i];
            string fileName = FileNameFor(drive, track);
            var cache = library.Request(drive, track);
            try
            {
                while (!cache.IsComplete && cache.Error is null)
                {
                    progress.Report(new Progress(i, tracks.Count, track, cache.Progress, fileName));
                    await Task.Delay(150, token);
                }

                if (cache.Error is { } error)
                    throw new IOException($"Traccia {track.Number}: {error.Message}", error);

                progress.Report(new Progress(i, tracks.Count, track, 1, fileName));
                string path = Path.Combine(folder, fileName);
                await Task.Run(() => WriteWav(cache, path, token), token);
                files.Add(path);
                if (cache.FailedChunks > 0)
                    withErrors++;
            }
            finally
            {
                library.Unpin(drive, track);
            }
        }

        return new Result(files, withErrors);
    }

    private static void WriteWav(CdTrackCache cache, string path, CancellationToken token)
    {
        string temp = path + ".tmp";
        try
        {
            using (var writer = new WaveFileWriter(temp, new WaveFormat(44100, 16, 2)))
            {
                for (int chunk = 0; chunk < cache.ChunkCount; chunk++)
                {
                    token.ThrowIfCancellationRequested();
                    var bytes = cache.GetChunk(chunk);
                    writer.Write(bytes.ToArray(), 0, bytes.Length);
                }
            }

            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception)
            {
            }

            throw;
        }
    }

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return clean.Length == 0 ? "CD audio" : clean;
    }
}
