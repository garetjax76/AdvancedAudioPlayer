namespace CdWave.Player;

/// <summary>Come si scrive il tempo di riproduzione e quale valore si mostra a ogni fotogramma (vedi <see cref="TimeCounter"/>).</summary>
internal static class TimeDigits
{
    /// <summary>
    /// "0:00.000", con uno zero per ogni cifra che scorre. La forma dipende dalla durata del brano: così, passando i 10 minuti,
    /// le cifre non si spostano.
    /// </summary>
    public static string PatternFor(double totalSeconds) => totalSeconds switch
    {
        >= 36000 => "00:00:00.000",
        >= 3600 => "0:00:00.000",
        >= 600 => "00:00.000",
        _ => "0:00.000",
    };

    /// <summary>Il tempo nella forma del brano; le prime cifre, se non servono, sono spazi.</summary>
    public static string Format(double seconds, string pattern)
    {
        long milliseconds = (long)Math.Floor(Math.Max(0, seconds) * 1000 + 1e-6);
        long minutes = milliseconds / 60000;
        string text = pattern.Length > 9
            ? $"{minutes / 60}:{minutes % 60:00}:{milliseconds / 1000 % 60:00}.{milliseconds % 1000:000}"
            : $"{minutes}:{milliseconds / 1000 % 60:00}.{milliseconds % 1000:000}";
        return text.Length > pattern.Length ? text[^pattern.Length..] : text.PadLeft(pattern.Length);
    }

    /// <summary>
    /// I valori da mostrare nei prossimi fotogrammi, dal primo (<paramref name="firstFrameTime"/>) in poi. A 60 fotogrammi al
    /// secondo il tempo avanza di 16,67 ms ogni volta e i millesimi girerebbero sempre sulle stesse tre cifre, come se fossero
    /// bloccati: mentre scorre, il valore è quindi indietro, a caso, di qualche millesimo (al massimo mezzo passo). Mai avanti,
    /// altrimenti alla pausa si vedrebbe il numero tornare indietro. Dove la corsa si ferma o ricomincia è esatto.
    /// </summary>
    public static List<double> Upcoming(PlayheadMotion motion, long firstFrameTime, double ticksPerFrame, int count, Random random)
    {
        var values = new List<double>(count);
        double previous = motion.At(firstFrameTime);
        for (int i = 0; i < count; i++)
        {
            double value = motion.At(firstFrameTime + (long)(i * ticksPerFrame));
            double next = motion.At(firstFrameTime + (long)((i + 1) * ticksPerFrame));
            double spread = Math.Max(0, Math.Min(value - previous, next - value)) * 0.48;
            values.Add(value - random.NextDouble() * spread);
            previous = value;
        }

        return values;
    }
}
