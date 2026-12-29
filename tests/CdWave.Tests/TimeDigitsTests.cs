using System.Diagnostics;
using CdWave.Player;

namespace CdWave.Tests;

/// <summary>Il conteggio del tempo: come si scrive e cosa mostra a ogni fotogramma.</summary>
public class TimeDigitsTests
{
    private const double Rate = 44100;

    private static PlayheadMotion Moving(double from, double speed, double seconds) =>
        new(0, [new PlayheadStep(0, from, Rate * speed)], seconds);

    [Theory(DisplayName = "La forma dipende dalla durata e le cifre restano allineate")]
    [InlineData(60, 17.777, "0:17.777")]
    [InlineData(60, 0, "0:00.000")]
    [InlineData(725, 4.321, " 0:04.321")]
    [InlineData(725, 599.999, " 9:59.999")]
    [InlineData(725, 600, "10:00.000")]
    [InlineData(4210, 64.5, "0:01:04.500")]
    [InlineData(4210, 3723.004, "1:02:03.004")]
    public void Formats_by_track_length(double total, double seconds, string expected) =>
        Assert.Equal(expected, TimeDigits.Format(seconds, TimeDigits.PatternFor(total)));

    [Theory(DisplayName = "Mentre scorre cresce sempre e non supera mai il tempo vero")]
    [InlineData(60, 1)]
    [InlineData(60, 2)]
    [InlineData(60, 0.25)]
    [InlineData(144 / 2.0, 1)]
    [InlineData(50, 1)]
    public void Never_ahead_and_always_growing(double framesPerSecond, double speed)
    {
        var motion = Moving(441_000, speed, 20);
        double ticks = Stopwatch.Frequency / framesPerSecond;
        var values = TimeDigits.Upcoming(motion, 0, ticks, 600, new Random(1));
        for (int i = 0; i < values.Count; i++)
        {
            double exact = motion.At((long)(i * ticks));
            Assert.InRange(values[i], exact - Rate * speed / framesPerSecond * 0.5, exact);
            if (i > 0)
                Assert.True(values[i] > values[i - 1]);
        }
    }

    [Theory(DisplayName = "I millesimi scorrono su tutte le cifre, senza bloccarsi su due o tre")]
    [InlineData(1)]
    [InlineData(2)]
    public void Thousandths_use_every_digit(double speed)
    {
        var values = TimeDigits.Upcoming(Moving(0, speed, 30), 0, Stopwatch.Frequency / 60.0, 1200, new Random(1));
        var last = values.Select(v => (int)(v / Rate * 1000) % 10).ToList();
        for (int digit = 0; digit < 10; digit++)
            Assert.InRange(last.Count(d => d == digit) / (double)last.Count, 0.05, 0.16);
        int alternating = Enumerable.Range(3, last.Count - 3).Count(i => last[i] == last[i - 2] && last[i - 1] == last[i - 3]);
        Assert.InRange(alternating / (double)last.Count, 0, 0.05);
    }

    [Fact(DisplayName = "Dove la corsa finisce il numero è esatto e resta lì")]
    public void Exact_where_the_motion_ends()
    {
        var values = TimeDigits.Upcoming(Moving(0, 1, 0.5), 0, Stopwatch.Frequency / 60.0, 60, new Random(1));
        Assert.All(values.Skip(31), v => Assert.Equal(Rate * 0.5, v, 0.01));
    }
}
