using System.Runtime.InteropServices;
using CdWave.Player;
using CdWave.Player.Shell;
using NAudio.Wave;

namespace CdWave.Tests;

/// <summary>Nomi dei file e salvataggio nei vari formati.</summary>
public sealed class SavingTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("aap-prove-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private static Func<string, bool> Existing(params string[] files) => p => files.Contains(p, StringComparer.OrdinalIgnoreCase);

    [Theory(DisplayName = "Nome già usato: il primo numero libero tra parentesi")]
    [InlineData(@"C:\m\Brano.mp3", @"C:\m\Brano (1).mp3", @"C:\m\Brano.mp3")]
    [InlineData(@"C:\m\Brano.mp3", @"C:\m\Brano (2).mp3", @"C:\m\Brano.mp3", @"C:\m\Brano (1).mp3")]
    [InlineData(@"C:\m\Brano (1).mp3", @"C:\m\Brano (2).mp3", @"C:\m\Brano.mp3", @"C:\m\Brano (1).mp3")] // la serie continua
    [InlineData(@"C:\m\Suite (1888).mp3", @"C:\m\Suite (1888) (1).mp3", @"C:\m\Suite (1888).mp3")] // qui il numero è del titolo
    public void Numbered_names(string wanted, string expected, params string[] existing) =>
        Assert.Equal(expected, TrackNames.Numbered(wanted, Existing(existing)));

    [Fact(DisplayName = "Più brani insieme: due con lo stesso nome non si sovrascrivono mai tra loro")]
    public void Batch_never_overwrites_itself()
    {
        string[] wanted = [@"C:\m\Intro.mp3", @"C:\m\Intro.mp3", @"C:\m\Valzer.mp3"];
        Assert.Equal([@"C:\m\Intro.mp3", @"C:\m\Intro (1).mp3", @"C:\m\Valzer.mp3"], TrackNames.Plan(wanted, overwrite: true, Existing(wanted)));
        Assert.Equal([@"C:\m\Intro (1).mp3", @"C:\m\Intro (2).mp3", @"C:\m\Valzer (1).mp3"], TrackNames.Plan(wanted, overwrite: false, Existing(wanted)));
    }

    [Fact(DisplayName = "WAV a 16 bit: copia identica, campione per campione")]
    public void Sixteen_bit_copy_is_exact()
    {
        var original = Enumerable.Range(short.MinValue, 65536).Select(i => (short)i).ToArray(); // tutti i valori possibili
        string path = Path.Combine(folder, "copia.wav");
        AudioSaver.Save(new Samples(original.Select(s => s / 32768f).ToArray()), path, Format("WAV 16 bit"), null, CancellationToken.None);

        using var reader = new WaveFileReader(path);
        var bytes = new byte[reader.Length];
        reader.ReadExactly(bytes);
        Assert.Equal(original, MemoryMarshal.Cast<byte, short>(bytes).ToArray());
    }

    [Fact(DisplayName = "WAV a 24 bit: copia identica anche da un file a 24 bit")]
    public void Twenty_four_bit_copy_is_exact()
    {
        int[] original = [-8388608, -8388607, -1, 0, 1, 2, 1234567, 8388606, 8388607, 42];
        string path = Path.Combine(folder, "copia.wav");
        AudioSaver.Save(new Samples(original.Select(s => s / 8388608f).ToArray()), path, Format("WAV 24 bit"), null, CancellationToken.None);

        using var reader = new WaveFileReader(path);
        var bytes = new byte[reader.Length];
        reader.ReadExactly(bytes);
        Assert.Equal(original, bytes.Chunk(3).Select(b => (b[0] | (b[1] << 8) | (b[2] << 16)) << 8 >> 8));
    }

    [Fact(DisplayName = "Un salvataggio che non riesce lascia intatto il file che c'era")]
    public void Failure_keeps_the_old_file()
    {
        string path = Path.Combine(folder, "brano.wav");
        File.WriteAllText(path, "originale");
        Assert.Throws<IOException>(() => AudioSaver.Save(new Samples(new float[200000], failAfter: 100000), path, Format("WAV 16 bit"), null, CancellationToken.None));
        Assert.Equal("originale", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(folder)); // nessun file temporaneo dimenticato
    }

    [Fact(DisplayName = "MP3, M4A, WMA e FLAC: durata giusta, e titolo, artista e album al loro posto")]
    public void Encoders_keep_tags()
    {
        var tags = new MusicTags("Brindisi – prova", "Coro dell'Accademia", "Traviata", "Orchestra", "1853", "7", "Opera");
        foreach (var format in AudioSaver.AvailableFormats.Where(f => f.Kind == SaveKind.MediaFoundation)) // quelli presenti su questo PC
        {
            string path = Path.Combine(folder, "prova" + format.Extension);
            AudioSaver.Save(Tone(seconds: 3), path, format, temp => ShellInfo.SetMusicTags(temp, tags), CancellationToken.None);
            Assert.Equal(tags, ShellInfo.GetMusicTags(path));
            using var reader = new AudioFileReader(path);
            Assert.InRange(reader.TotalTime.TotalSeconds, 2.9, 3.3);
        }
    }

    [Fact(DisplayName = "Convertendo un file, i suoi tag passano in quello nuovo")]
    public void Conversion_copies_tags()
    {
        var formats = AudioSaver.AvailableFormats.Where(f => f.Kind == SaveKind.MediaFoundation).DistinctBy(f => f.Extension).ToList();
        var tags = new MusicTags("Titolo", "Artista", "Album", "Artista album", "2026", "3", "Folk");
        foreach (var from in formats)
        {
            string source = Path.Combine(folder, "da" + from.Extension);
            AudioSaver.Save(Tone(1), source, from, temp => ShellInfo.SetMusicTags(temp, tags), CancellationToken.None);
            foreach (var to in formats)
            {
                string target = Path.Combine(folder, "a" + to.Extension);
                AudioSaver.Save(Tone(1), target, to, temp => ShellInfo.CopyMusicTags(source, temp), CancellationToken.None);
                Assert.Equal(tags, ShellInfo.GetMusicTags(target));
            }
        }
    }

    private static SaveFormat Format(string label) => AudioSaver.AvailableFormats.Single(f => f.Label == label);

    private static Samples Tone(int seconds) =>
        new(Enumerable.Range(0, seconds * 88200).Select(i => 0.3f * MathF.Sin(i / 2 * 0.0627f)).ToArray());

    private sealed class Samples(float[] data, int failAfter = int.MaxValue) : ISampleProvider
    {
        private int position;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2);

        public int Read(float[] buffer, int offset, int count)
        {
            if (position >= failAfter)
                throw new IOException("disco pieno");
            int n = Math.Min(count, data.Length - position);
            Array.Copy(data, position, buffer, offset, n);
            position += n;
            return n;
        }
    }
}
