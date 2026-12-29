using System.Runtime.InteropServices;
using CdWave.Core.Audio;
using CdWave.Core.Editing;
using CdWave.Core.Playback;
using CdWave.Player;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace CdWave.Tests;

/// <summary>
/// Il punto che si sta sentendo, confrontato con i campioni usciti davvero: nel brano di prova ogni campione vale il suo
/// numero di frame, quindi quello che il dispositivo riceve dice da solo dove si è.
/// </summary>
public class HeardPositionTests
{
    private sealed class Chain
    {
        private readonly TimeStretchSampleProvider stretch;
        private readonly Random random = new(1);

        public Chain(IAudioSource source, double speed = 1)
        {
            Stream = new TimelineWaveStream(new EditTimeline(source));
            stretch = new TimeStretchSampleProvider(Stream.ToSampleProvider()) { Speed = speed };
            Heard = new HeardPosition(new SampleToWaveProvider(stretch), Stream, stretch);
        }

        public TimelineWaveStream Stream { get; }

        public HeardPosition Heard { get; }

        /// <summary>Tutto quello che il dispositivo ha ricevuto.</summary>
        public List<float> Output { get; } = new();

        /// <summary>Il dispositivo chiede audio, a pezzi irregolari, per <paramref name="frames"/> frame in tutto.</summary>
        public void Pull(int frames)
        {
            while (frames > 0)
            {
                int wanted = Math.Min(frames, random.Next(200, 2000));
                var bytes = new byte[wanted * 4];
                int read = Heard.Read(bytes, 0, bytes.Length) / 4;
                Output.AddRange(MemoryMarshal.Cast<byte, float>(bytes.AsSpan(0, read * 4)).ToArray());
                frames -= wanted;
            }
        }

        public void Seek(long frame)
        {
            Stream.Position = frame * 4;
            stretch.Reset();
            Heard.Seek(frame);
        }
    }

    [Fact(DisplayName = "In ascolto è esatto al campione")]
    public void Exact_while_playing()
    {
        var chain = new Chain(EditingTests.Ramp(100_000));
        chain.Pull(50_000);
        for (int played = 0; played < 50_000; played += 37)
            Assert.Equal(chain.Output[played], chain.Heard.FrameAt(played), 0.01);
    }

    [Fact(DisplayName = "Nella ripetizione A-B è esatto anche a cavallo del ritorno")]
    public void Exact_across_loops()
    {
        var chain = new Chain(EditingTests.Ramp(100_000));
        chain.Stream.SetLoop(20_000, 27_000);
        chain.Pull(80_000);
        Assert.Equal(26_999, chain.Output[26_999]);
        Assert.Equal(20_000, chain.Output[27_000]);
        for (int played = 0; played < 80_000; played += 37)
            Assert.Equal(chain.Output[played], chain.Heard.FrameAt(played), 0.01);
    }

    [Fact(DisplayName = "Mentre si aspetta il CD resta sul punto in attesa, senza tornare indietro")]
    public void Holds_while_waiting_for_the_disc()
    {
        var source = new EditingTests.SlowSource(EditingTests.Ramp(100_000)) { Available = 10_000 };
        var chain = new Chain(source);
        for (int i = 1; i <= 12; i++)
        {
            chain.Pull(9_000); // chiede più in fretta di quanto arrivi
            source.Available += 5_000;
        }

        double last = 0;
        int waiting = 0;
        for (int played = 1; played < chain.Output.Count; played++)
        {
            double frame = chain.Heard.FrameAt(played);
            Assert.True(frame >= last, $"da {last} a {frame}");
            if (chain.Output[played] != 0)
                Assert.Equal(chain.Output[played], frame, 0.01);
            else
                waiting++;
            last = frame;
        }

        Assert.True(waiting > 20_000);
    }

    [Fact(DisplayName = "Dopo un clic vale subito il punto scelto, anche mentre esce l'audio vecchio")]
    public void Seek_shows_the_chosen_point_at_once()
    {
        var chain = new Chain(EditingTests.Ramp(100_000));
        chain.Pull(30_000);
        chain.Seek(70_000);
        for (int played = 26_000; played < 30_000; played += 100) // la coda di prima
            Assert.Equal(70_000, chain.Heard.FrameAt(played));
        chain.Pull(10_000);
        for (int played = 30_000; played < 40_000; played += 37)
            Assert.Equal(chain.Output[played], chain.Heard.FrameAt(played), 0.01);
        Assert.Equal(70_000, chain.Output[30_000]);
    }

    [Theory(DisplayName = "Alle altre velocità segue l'audio, con uno scarto di pochi millesimi")]
    [InlineData(0.5)]
    [InlineData(1.5)]
    [InlineData(2)]
    public void Follows_other_speeds(double speed)
    {
        var chain = new Chain(EditingTests.Ramp(400_000), speed);
        chain.Pull(120_000);
        for (int played = 5_000; played < 119_000; played += 100) // ±12 ms: la finestra che combacia meglio non è mai quella esatta
            Assert.InRange(chain.Heard.FrameAt(played) - played * speed, -1200, 1200);
    }
}
