using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CdWave.Player;

/// <summary>
/// Il tempo di riproduzione, "0:12.345 / 3:20.000". Due punti, punto e durata li disegna WPF; le cifre che scorrono le mostra
/// il compositore di Windows (come la barra, vedi <see cref="CompositorLayer"/>), che ne cambia una serie a ogni fotogramma
/// secondo un programma preparato in anticipo. Senza compositore disegna tutto WPF.
/// </summary>
public sealed class TimeCounter : FrameworkElement
{
    private const double FontSize = 16;
    private const double ScheduleSeconds = 3; // cifre preparate in anticipo; si rinnovano a metà
    private const int Blank = 10;             // nella striscia, dopo le cifre 0–9

    private static readonly Typeface Font = new("Consolas");

    private PlayheadMotion motion = PlayheadMotion.Still(0);
    private int sampleRate = 1;
    private long totalFrames = -1;
    private string pattern = ""; // es. "0:00.000": uno zero per ogni cifra che scorre
    private string total = "";

    private CompositorLayer? layer;
    private (int X, int Y, double Scale, string Pattern) placed;
    private PlayheadMotion? scheduled;
    private long scheduleRenewal;
    private bool followingFrames;
    private string drawnTime = "";

    public TimeCounter()
    {
        // Come le cifre del compositore, che non possono avere i bordi colorati di ClearType.
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
        LayoutUpdated += (_, _) =>
        {
            if (layer is not null && Host is { } host && placed != Placement())
                host.UseLayer(Place);
        };
    }

    /// <summary>La forma d'onda che possiede il livello del compositore.</summary>
    public WaveformView? Host { get; set; }

    /// <summary>Da chiamare quando cambia qualcosa e comunque spesso (timer). <paramref name="rate"/> 0 = nessun brano.</summary>
    public void Show(PlayheadMotion newMotion, int rate, long frames)
    {
        motion = newMotion;
        if (rate != sampleRate || frames != totalFrames)
        {
            sampleRate = rate;
            totalFrames = frames;
            pattern = rate == 0 ? "" : PatternFor(frames / (double)rate);
            total = rate == 0 ? "" : " / " + Format(Milliseconds(frames / (double)rate)).TrimStart();
            InvalidateMeasure();
            InvalidateVisual();
        }

        var available = pattern.Length > 0 ? Host?.ReadyLayer : null;
        if (available != layer)
        {
            layer = available;
            placed = default;
            InvalidateVisual(); // le cifre passano dall'uno all'altro
        }

        FollowFrames(layer is null && pattern.Length > 0 && motion.IsMoving);
        if (layer is null)
        {
            RedrawIfChanged();
            return;
        }

        if (placed != Placement())
            Host!.UseLayer(Place);
        if (layer is not null && (motion != scheduled || (motion.IsMoving && Stopwatch.GetTimestamp() > scheduleRenewal)))
            Host!.UseLayer(Schedule);
    }

    // ================================================================ cifre del compositore

    private void Place(CompositorLayer target)
    {
        if (target != layer || !IsConnected)
            return;
        var place = Placement();
        if (place.Scale != placed.Scale || place.Pattern != placed.Pattern)
        {
            double advance = Text("0").WidthIncludingTrailingWhitespace;
            int width = (int)Math.Ceiling(advance * place.Scale), height = (int)Math.Ceiling(Text("0").Height * place.Scale);
            var cells = Enumerable.Range(0, pattern.Length).Where(i => pattern[i] == '0').Select(i => (int)Math.Round(i * advance * place.Scale)).ToList();
            target.SetCounterCells(cells, width, height, DigitStrip(width, height, place.Scale), Blank + 1);
        }

        target.PlaceCounter(place.X, place.Y);
        placed = place;
        Schedule(target);
    }

    private bool IsConnected => PresentationSource.FromVisual(this) is not null;

    private (int X, int Y, double Scale, string Pattern) Placement()
    {
        if (PresentationSource.FromVisual(this)?.RootVisual is not { } root)
            return placed;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var origin = TransformToAncestor(root).Transform(new Point());
        return ((int)Math.Round(origin.X * scale), (int)Math.Round(origin.Y * scale), scale, pattern);
    }

    /// <summary>Le cifre una sotto l'altra (e in fondo uno spazio vuoto): il compositore fa scorrere la striscia dietro ogni casella.</summary>
    private uint[] DigitStrip(int width, int height, double scale)
    {
        var visual = new DrawingVisual();
        TextOptions.SetTextRenderingMode(visual, TextRenderingMode.Grayscale);
        using (var dc = visual.RenderOpen())
        {
            for (int digit = 0; digit < Blank; digit++)
                dc.DrawText(Text(digit.ToString(CultureInfo.InvariantCulture)), new Point(0, digit * height / scale));
        }

        var bitmap = new RenderTargetBitmap(width, height * (Blank + 1), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var pixels = new uint[width * height * (Blank + 1)];
        bitmap.CopyPixels(pixels, width * 4, 0);
        return pixels;
    }

    /// <summary>
    /// Prepara le cifre dei prossimi secondi, una serie per fotogramma. A 60 fotogrammi al secondo il tempo avanza di 16,67 ms
    /// ogni volta e i millesimi girerebbero sempre sulle stesse tre cifre, come se fossero bloccati: mentre scorre, il valore
    /// mostrato è quindi spostato a caso di qualche millesimo (al massimo un quarto di passo). Da fermo è esatto.
    /// </summary>
    private void Schedule(CompositorLayer target)
    {
        scheduled = motion;
        if (!motion.IsMoving)
        {
            target.SetCounterDigits(0, 0, [Digits(motion.At(Stopwatch.GetTimestamp()) / sampleRate)]);
            return;
        }

        var (frameTime, frameSeconds) = target.NextFrame();
        double perFrame = frameSeconds * Stopwatch.Frequency;
        var rows = new List<int[]>();
        double previous = motion.At(frameTime) / sampleRate;
        for (int i = 0; i * frameSeconds < ScheduleSeconds; i++)
        {
            double time = motion.At(frameTime + (long)(i * perFrame)) / sampleRate;
            double next = motion.At(frameTime + (long)((i + 1) * perFrame)) / sampleRate;
            double spread = Math.Max(0, Math.Min(time - previous, next - time)) * 0.48; // zero dove si ferma o ricomincia
            rows.Add(Digits(time + (Random.Shared.NextDouble() - 0.5) * spread));
            previous = time;
        }

        // Ogni serie vale da mezzo fotogramma prima a mezzo dopo, così l'istante in cui Windows la guarda non è mai sul confine.
        target.SetCounterDigits(frameTime - (long)(perFrame / 2), frameSeconds, rows);
        scheduleRenewal = Stopwatch.GetTimestamp() + (long)(ScheduleSeconds / 2 * Stopwatch.Frequency);
    }

    private int[] Digits(double seconds) =>
        Format(Milliseconds(seconds)).Where((_, i) => pattern[i] == '0').Select(c => c == ' ' ? Blank : c - '0').ToArray();

    // ================================================================ testo

    /// <summary>La forma dipende dalla durata del brano: così, passando i 10 minuti, le cifre non si spostano.</summary>
    private static string PatternFor(double totalSeconds) => totalSeconds switch
    {
        >= 36000 => "00:00:00.000",
        >= 3600 => "0:00:00.000",
        >= 600 => "00:00.000",
        _ => "0:00.000",
    };

    private static long Milliseconds(double seconds) => (long)Math.Floor(Math.Max(0, seconds) * 1000 + 1e-6);

    /// <summary>Il tempo nella forma del brano; le prime cifre, se non servono, sono spazi.</summary>
    private string Format(long milliseconds)
    {
        long minutes = milliseconds / 60000;
        string text = pattern.Length > 9
            ? $"{minutes / 60}:{minutes % 60:00}:{milliseconds / 1000 % 60:00}.{milliseconds % 1000:000}"
            : $"{minutes}:{milliseconds / 1000 % 60:00}.{milliseconds % 1000:000}";
        return text.Length > pattern.Length ? text[^pattern.Length..] : text.PadLeft(pattern.Length);
    }

    private FormattedText Text(string text) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Font, FontSize,
        TextElement.GetForeground(this), VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override Size MeasureOverride(Size availableSize)
    {
        var text = Text(pattern + total);
        return new Size(text.WidthIncludingTrailingWhitespace, text.Height);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (pattern.Length == 0)
            return;
        drawnTime = layer is null ? Format(Milliseconds(motion.At(Stopwatch.GetTimestamp()) / sampleRate)) : pattern.Replace('0', ' ');
        dc.DrawText(Text(drawnTime + total), new Point());
    }

    // ================================================================ riserva con WPF

    private void RedrawIfChanged()
    {
        if (pattern.Length > 0 && Format(Milliseconds(motion.At(Stopwatch.GetTimestamp()) / sampleRate)) != drawnTime)
            InvalidateVisual();
    }

    private void FollowFrames(bool on)
    {
        if (on == followingFrames)
            return;
        followingFrames = on;
        if (on)
            CompositionTarget.Rendering += OnFrame;
        else
            CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e) => RedrawIfChanged();
}
