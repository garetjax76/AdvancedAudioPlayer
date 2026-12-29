using System.Diagnostics;
using CdWave.Player;

namespace CdWave.Tests;

/// <summary>La barra di riproduzione contro una scheda audio finta, che come quelle vere dà posizioni sbagliate di qualche decina di ms.</summary>
public class PlayheadClockTests
{
    private const double Rate = 44100;
    private const long Length = 44100 * 60;

    private sealed class ManualClock : TimeProvider
    {
        public double Seconds { get; set; }

        public override long TimestampFrequency => Stopwatch.Frequency;

        public override long GetTimestamp() => (long)(Seconds * Stopwatch.Frequency);
    }

    private sealed class Bench
    {
        private readonly Random random = new(1);

        public Bench() => Playhead = new PlayheadClock(Time);

        public ManualClock Time { get; } = new();

        public PlayheadClock Playhead { get; }

        public double Speed { get; set; } = 1;

        public (long Start, long End)? Loop { get; set; }

        public double Shown => Playhead.Motion.At(Time.GetTimestamp());

        /// <summary>Fa passare un giro del timer. <paramref name="heard"/>: frame che si sente davvero.</summary>
        public bool Tick(double heard, bool playing = true, double noiseMs = 25)
        {
            Time.Seconds += 0.048;
            double noise = (random.NextDouble() * 2 - 1) * noiseMs / 1000 * Rate;
            return Update((long)(heard + noise), playing);
        }

        public bool Update(long measured, bool playing) =>
            Playhead.Update(measured, playing, Rate * Speed, Loop, Length, () => (long)Shown);
    }

    private static Bench Playing(double seconds, double noiseMs = 25)
    {
        var bench = new Bench();
        bench.Playhead.Jump(0);
        double from = bench.Time.Seconds;
        while (bench.Time.Seconds - from < seconds)
            bench.Tick((bench.Time.Seconds + 0.048 - from) * Rate, noiseMs: noiseMs);
        return bench;
    }

    [Fact(DisplayName = "In ascolto la barra segue l'audio, non torna mai indietro e non fa salti")]
    public void Follows_noisy_device_smoothly()
    {
        var bench = new Bench();
        bench.Playhead.Jump(0);
        double last = 0;
        for (int tick = 1; tick < 1200; tick++)
        {
            var before = bench.Playhead.Motion;
            double heard = tick * 0.048 * Rate;
            bench.Tick(heard);
            for (int back = 12; back >= 0; back--) // com'è stata sullo schermo tra un giro e l'altro
            {
                double shown = before.At((long)((bench.Time.Seconds - back * 0.004) * Stopwatch.Frequency));
                Assert.True(shown >= last - 0.5, $"indietro di {last - shown:0} frame dopo {bench.Time.Seconds:0.0} s");
                Assert.True(shown - last < 0.010 * Rate, $"salto di {(shown - last) / Rate * 1000:0} ms");
                last = shown;
            }

            Assert.InRange(bench.Shown - last, -1, 1); // cambiando corsa la barra resta nello stesso punto
            if (bench.Time.Seconds > 2)
                Assert.InRange((bench.Shown - heard) / Rate, -0.025, 0.025);
        }
    }

    [Fact(DisplayName = "Alla pausa la barra resta esattamente dov'è, qualunque cosa dica la scheda audio")]
    public void Pause_freezes_the_playhead()
    {
        var bench = Playing(3);
        double stop = Math.Floor(bench.Shown);
        Assert.True(bench.Update((long)stop + 1200, playing: false));
        Assert.Equal(stop, bench.Shown);
        for (int i = 0; i < 20; i++) // la coda che finisce di suonare
        {
            Assert.False(bench.Tick(stop + i * 200, playing: false));
            Assert.Equal(stop, bench.Shown);
        }
    }

    [Fact(DisplayName = "Alla ripresa parte da dov'era ferma e recupera senza saltare")]
    public void Resumes_from_where_it_stopped()
    {
        var bench = Playing(3);
        bench.Playhead.Jump(100_000);
        Assert.False(bench.Update(100_000, playing: true)); // il suono non è ancora partito: ferma
        bench.Time.Seconds += 0.05;
        Assert.True(bench.Update(100_000 + 1800, playing: true));
        Assert.Equal(100_000, bench.Shown, 0.001);

        double last = bench.Shown;
        for (int i = 1; i <= 30; i++)
        {
            bench.Tick(100_000 + 1800 + i * 0.048 * Rate, noiseMs: 0);
            Assert.InRange(bench.Shown - last, 0.047 * Rate, 0.052 * Rate);
            last = bench.Shown;
        }

        Assert.InRange((last - (100_000 + 1800 + 30 * 0.048 * Rate)) / Rate, -0.011, 0.011);
    }

    [Fact(DisplayName = "Una lettura sbagliata si ignora; tre di fila sono un salto vero")]
    public void Ignores_a_stray_reading()
    {
        var bench = Playing(3, noiseMs: 0);
        double heard = bench.Shown;
        Assert.False(bench.Tick(heard + 5 * Rate, noiseMs: 0));
        Assert.False(bench.Tick(heard + 5 * Rate, noiseMs: 0));
        Assert.True(bench.Tick(heard + 5 * Rate, noiseMs: 0));
        Assert.Equal(heard + 5 * Rate, bench.Shown, 2.0);
    }

    [Fact(DisplayName = "Nella ripetizione A-B la barra ricomincia da sola e resta nella zona")]
    public void Loops_without_leaving_the_range()
    {
        var bench = Playing(1, noiseMs: 0);
        const long start = 44100 * 10, end = start + 30000;
        bench.Loop = (start, end);
        bench.Playhead.Jump(start);
        double from = bench.Time.Seconds;
        int restarts = 0;
        double last = start;
        for (int i = 0; i < 200; i++)
        {
            double heard = start + (bench.Time.Seconds + 0.048 - from) * Rate % (end - start);
            bench.Tick(heard, noiseMs: 10);
            Assert.InRange(bench.Shown, start, end);
            if (bench.Shown < last)
                restarts++;
            last = bench.Shown;
        }

        Assert.InRange(restarts, 13, 15); // 9,6 s in giri da 0,68 s
    }

    [Fact(DisplayName = "Alla fine del brano la barra si ferma sull'ultimo punto")]
    public void Stops_at_the_end()
    {
        var bench = new Bench();
        bench.Playhead.Jump(Length - 22050);
        bench.Tick(Length - 21000, noiseMs: 0);
        bench.Time.Seconds += 5;
        Assert.Equal(Length, bench.Shown, 1.0);
        bench.Update(Length, playing: false);
        Assert.Equal(Length, bench.Shown);
    }

    [Fact(DisplayName = "Cambiando velocità la barra non si sposta, cambia solo passo")]
    public void Speed_change_is_continuous()
    {
        var bench = Playing(3, noiseMs: 0);
        double at = bench.Shown;
        bench.Speed = 2;
        Assert.True(bench.Update((long)at, playing: true));
        Assert.Equal(at, bench.Shown, 1.0);
        bench.Time.Seconds += 0.5;
        Assert.Equal(at + Rate, bench.Shown, 50.0);
    }
}
