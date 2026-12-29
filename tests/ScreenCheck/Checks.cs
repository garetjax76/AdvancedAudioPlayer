using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using CdWave.Player;

namespace ScreenCheck;

/// <summary>Le prove, una dopo l'altra sulla stessa finestra. I limiti sono larghi rispetto a quanto misurato, ma sotto ai difetti già visti.</summary>
internal sealed class Checks(MainWindow window, string dataFolder, bool useWpf, IReadOnlyList<string> only)
{
    private const int Rate = 44100;
    private const int Pauses = 10;

    private readonly Random random = new(7); // le pause cadono in momenti diversi rispetto ai fotogrammi, ma sempre gli stessi
    private int failed, done;

    public async Task<int> RunAsync()
    {
        var area = SystemParameters.WorkArea;
        window.Left = area.Left;
        window.Top = area.Top;
        window.Topmost = true;
        await Task.Delay(800);
        if (useWpf)
            window.WaveView.DisableCompositor();

        window.StartSource(new FakeCdSource(120, speed: 1e6));
        await Task.Delay(500);
        window.Pause();
        var digits = await DigitReader.LearnAsync(window);
        if (digits is null)
        {
            Console.WriteLine("Il tempo non si legge: schermo spento, o un'altra finestra sopra quella di prova.");
            return 2;
        }

        Report("Disegno", window.WaveView.ReadyLayer is not null || useWpf, useWpf ? "WPF (richiesto)" : "compositore di Windows");
        foreach (var (key, run) in new (string, Func<Task>)[]
                 {
                     ("barra", () => SmoothBar("Barra fluida, vista di 10 s", 10)),
                     ("barra", () => SmoothBar("Barra fluida, vista di 2 s", 2)),
                     ("barra", () => SmoothBar("Barra fluida a velocità 0,5x", 2, speed: 0.5)),
                     ("conteggio", () => Counter(digits)),
                     ("pausa", PauseBar),
                     ("pausa", () => PauseNumber(digits)),
                     ("ab", () => Loop(digits)),
                     ("cpu", Cpu),
                     ("cd", ReadingCd),
                     ("cd", LateCd),
                     ("suono", Sound),
                 })
        {
            if (only.Count == 0 || only.Contains(key))
                await run();
        }

        Console.WriteLine();
        Console.WriteLine(failed == 0 ? $"Tutto bene: {done} prove su {done}." : $"NON VA: {failed} prove fallite su {done}.");
        return failed == 0 ? 0 : 1;
    }

    // ================================================================ prove

    private async Task SmoothBar(string name, double viewSeconds, double speed = 1)
    {
        View(20, viewSeconds);
        window.player.Speed = speed;
        window.Play();
        await Task.Delay(1300); // il primo secondo serve a riprendere l'audio
        var bar = ReadBar();
        await Task.Delay(4000);
        ReportSmooth(name, bar.Stop(), speed);
        window.Pause();
        window.player.Speed = 1;
    }

    private void ReportSmooth(string name, List<Reading> readings, double speed = 1)
    {
        var steps = Steps(readings, PixelsPerSecond * speed);
        double still = steps.Count(s => s < 0.3) / (double)Math.Max(1, steps.Count), jumps = steps.Count(s => s > 1.8) / (double)Math.Max(1, steps.Count);
        int back = steps.Count(s => s < -0.1);
        Report(name, steps.Count > 100 && still <= 0.02 && jumps <= 0.03 && back == 0,
            $"ferma nel {still:P1} dei fotogrammi, salti {jumps:P1}, indietro {back}");
    }

    private async Task Counter(DigitReader digits)
    {
        View(20, 10);
        window.Play();
        await Task.Delay(1300);
        var reader = digits.Start();
        await Task.Delay(4000);
        var values = reader.Stop().Select(r => (int)r.Value).ToList();
        window.Pause();

        double still = Pairs(values).Count(p => p.Next == p.Previous) / (double)values.Count;
        int back = Pairs(values).Count(p => p.Next < p.Previous);
        double rarest = Enumerable.Range(0, 10).Min(d => values.Count(v => v % 10 == d)) / (double)values.Count;
        Report("Conteggio fluido", still <= 0.03 && back == 0 && rarest >= 0.03,
            $"fermo nel {still:P1} dei fotogrammi, indietro {back}, cifra dei millesimi più rara {rarest:P0}");
    }

    private async Task PauseBar()
    {
        double worstBack = 0, slowest = 0, worstStart = 0;
        for (int i = 0; i < Pauses; i++)
        {
            View(20, 1);
            await Task.Delay(100);
            var reader = ReadBar();
            window.Play();
            await Task.Delay(400 + random.Next(100));
            long click = Stopwatch.GetTimestamp();
            window.Pause();
            await Task.Delay(200);
            var readings = reader.Stop().Where(r => !double.IsNaN(r.Value)).ToList();
            double end = readings[^1].Value;
            worstBack = Math.Max(worstBack, readings.Max(r => r.Value) - end);
            slowest = Math.Max(slowest, LastChange(readings, click));
            worstStart = Math.Max(worstStart, Steps(readings, PixelsPerSecond).Max());
        }

        Report("Pausa: la barra", worstBack <= 0.6 && slowest <= 70,
            $"indietro al massimo {worstBack:0.0} px, ferma entro {slowest:0} ms ({Pauses} pause, vista di 1 s)");
        Report("Ripresa: la barra", worstStart <= 2.5, $"passo più lungo {worstStart:0.0} fotogrammi");
    }

    private async Task PauseNumber(DigitReader digits)
    {
        double worstBack = 0, slowest = 0;
        int different = 0;
        View(20, 10);
        for (int i = 0; i < Pauses; i++)
        {
            var reader = digits.Start();
            window.Play();
            await Task.Delay(400 + random.Next(100));
            long click = Stopwatch.GetTimestamp();
            window.Pause();
            await Task.Delay(200);
            var readings = reader.Stop();
            double end = readings[^1].Value;
            worstBack = Math.Max(worstBack, readings.Max(r => r.Value) - end);
            slowest = Math.Max(slowest, LastChange(readings, click));
            if (end != Math.Floor(window.WaveView.PlayFrame * 1000.0 / Rate + 1e-6) % 60000)
                different++;
        }

        Report("Pausa: il numero", worstBack == 0 && slowest <= 70 && different == 0,
            $"indietro al massimo {worstBack:0} ms, fermo entro {slowest:0} ms, diverso dalla barra {different} volte");
    }

    private async Task Loop(DigitReader digits)
    {
        window.WaveView.SetSelection(Rate * 31L, Rate * 32L);
        window.ToggleAb();
        window.MovePlayheadTo(Rate * 31L);
        window.Play();
        await Task.Delay(1200);
        var reader = digits.Start();
        await Task.Delay(4000);
        var values = reader.Stop().Select(r => (int)r.Value).ToList();
        window.Pause();
        window.ToggleAb();
        window.WaveView.ClearSelection();

        int restarts = Pairs(values).Count(p => p.Next < p.Previous - 500);
        int odd = Pairs(values).Count(p => p.Next >= p.Previous - 500 && (p.Next < p.Previous || p.Next > p.Previous + 80));
        Report("Ripetizione A-B", values.Min() >= 31000 && values.Max() < 32000 && restarts is >= 3 and <= 5 && odd <= 1,
            $"da {values.Min() / 1000.0:0.000} a {values.Max() / 1000.0:0.000} s (zona 31–32), {restarts} ritorni in 4 s, passi anomali {odd}");
    }

    private async Task Cpu()
    {
        View(20, 120);
        window.Play();
        await Task.Delay(1000);
        var process = Process.GetCurrentProcess();
        var before = process.TotalProcessorTime;
        var clock = Stopwatch.StartNew();
        await Task.Delay(4000);
        process.Refresh();
        double core = (process.TotalProcessorTime - before) / clock.Elapsed;
        window.Pause();
        Report("CPU in ascolto", core <= 0.5, $"{core:P0} di un core ({core / Environment.ProcessorCount:P1} del PC)");
    }

    /// <summary>Un CD letto in fretta mentre si ascolta: la forma d'onda si riempie e la barra deve restare fluida.</summary>
    private async Task ReadingCd()
    {
        window.UnloadCurrent();
        window.StartSource(new FakeCdSource(240, speed: 20));
        await Task.Delay(300);
        window.WaveView.ZoomBy(10 / 240.0);
        await Task.Delay(1300);
        var bar = ReadBar();
        await Task.Delay(4000);
        ReportSmooth("Barra fluida mentre si legge un CD (simulato)", bar.Stop());
        window.Pause();
    }

    /// <summary>Un CD più lento dell'ascolto: la barra si ferma ad aspettare, ma non deve mai tornare indietro.</summary>
    private async Task LateCd()
    {
        window.UnloadCurrent();
        window.StartSource(new FakeCdSource(60, speed: 0.6));
        await Task.Delay(200);
        window.WaveView.ZoomBy(8 / 60.0);
        await Task.Delay(300);
        var reader = ReadBar();
        await Task.Delay(4000);
        var readings = reader.Stop().Where(r => !double.IsNaN(r.Value)).ToList();
        window.Pause();
        double back = readings.Zip(readings.Skip(1), (a, b) => a.Value - b.Value).DefaultIfEmpty(0).Max();
        double moved = (readings[^1].Value - readings[0].Value) / PixelsPerSecond;
        Report("CD in ritardo (simulato)", back <= 0.6 && moved is > 1.5 and < 3.5, $"indietro al massimo {back:0.0} px; in 4 s ha fatto {moved:0.0} s");
        window.UnloadCurrent();
    }

    /// <summary>Barra e suono insieme: la barra passa su una nota quando la si sente, e alla pausa la nota tace.</summary>
    private async Task Sound()
    {
        SoundListener listener;
        try
        {
            listener = new SoundListener();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  –  Suono: non provato, nessuna uscita audio ({ex.Message})");
            return;
        }

        using (listener)
        {
            string file = Path.Combine(dataFolder, "nota.wav");
            const double toneStart = 3;
            SoundListener.WriteFile(file, 20, toneStart);
            window.player.Muted = true;
            window.Load(AudioRef.FromFile(file), null);
            await Task.Delay(300);
            window.Pause();
            window.player.Muted = false;
            View(toneStart, 4, position: toneStart - 1.6);
            await Task.Delay(200);

            var reader = ReadBar();
            long start = Stopwatch.GetTimestamp();
            window.Play();
            await Task.Delay(2300);
            double toneX = window.WaveView.FrameToX((long)(toneStart * Rate)) * Scale;
            var crossing = reader.Stop().FirstOrDefault(r => r.Value >= toneX);
            double? heard = listener.HeardAfter(start);
            double delay = heard is { } ms ? (crossing.Time - start) * 1000.0 / Stopwatch.Frequency - ms : double.NaN;
            string offset = heard is null ? "la nota non si sente" : $"la barra arriva {delay:+0;-0;0} ms rispetto al suono";

            double slowest = 0, silence = 0;
            for (int i = 0; i < 5; i++)
            {
                long click = Stopwatch.GetTimestamp();
                window.Pause();
                await Task.Delay(300);
                slowest = Math.Max(slowest, listener.HeardAfter(click, last: true) ?? 0);
                long resume = Stopwatch.GetTimestamp();
                window.Play();
                await Task.Delay(300 + random.Next(100));
                silence = Math.Max(silence, listener.HeardAfter(resume) ?? 1000);
            }

            window.Pause();
            window.player.Muted = true;
            if (listener.OtherSounds > 0.02)
            {
                Console.WriteLine("  –   Suono: non provato, il PC sta suonando anche altro");
                return;
            }

            Report("Barra e suono insieme", Math.Abs(delay) <= 70, offset);
            Report("Pausa: il suono", slowest <= 80 && silence <= 150, $"tace entro {slowest:0} ms, alla ripresa si sente entro {silence:0} ms");
        }
    }

    // ================================================================ strumenti

    private double Scale => VisualTreeHelper.GetDpi(window.WaveView).DpiScaleX;

    private double PixelsPerSecond => (window.WaveView.FrameToX(Rate) - window.WaveView.FrameToX(0)) * Scale;

    /// <summary>Mostra <paramref name="viewSeconds"/> secondi e mette la barra vicino all'inizio della vista.</summary>
    private void View(double at, double viewSeconds, double? position = null)
    {
        var view = window.WaveView;
        double total = window.timeline!.FrameCount / (double)Rate;
        view.ClearSelection();
        view.ZoomToFit();
        window.MovePlayheadTo((long)(at * Rate));
        view.UpdateLayout();
        if (viewSeconds < total)
            view.ZoomBy(viewSeconds / total);
        window.MovePlayheadTo((long)((position ?? at) * Rate));
        view.UpdateLayout();
    }

    /// <summary>Legge la barra su una riga appena sotto l'intestazione delle clip, dove la forma d'onda non arriva.</summary>
    private unsafe ScreenReader ReadBar()
    {
        var view = window.WaveView;
        var origin = view.PointToScreen(new Point(0, view.ActualHeight * 0.13));
        return new ScreenReader(new Int32Rect((int)origin.X, (int)origin.Y, (int)(view.ActualWidth * Scale), 1), ScreenReader.FindPlayhead);
    }

    /// <summary>
    /// I passi della barra tra una lettura e l'altra, in "passi giusti" (1 = quello che doveva fare in quel tempo). Esclude i cambi
    /// di pagina della vista e le letture arrivate in ritardo.
    /// </summary>
    private static List<double> Steps(List<Reading> readings, double pixelsPerSecond)
    {
        var steps = new List<double>();
        for (int i = 1; i < readings.Count; i++)
        {
            double seconds = (readings[i].Time - readings[i - 1].Time) / (double)Stopwatch.Frequency, moved = readings[i].Value - readings[i - 1].Value;
            if (double.IsNaN(moved) || seconds > 0.021 || moved < -40)
                continue;
            steps.Add(moved / (pixelsPerSecond / 60));
        }

        return steps;
    }

    private static double LastChange(List<Reading> readings, long after) =>
        readings.Zip(readings.Skip(1)).Where(p => p.Second.Time > after && Math.Abs(p.Second.Value - p.First.Value) > 0.3)
            .Select(p => (p.Second.Time - after) * 1000.0 / Stopwatch.Frequency).DefaultIfEmpty(0).Max();

    private static IEnumerable<(int Previous, int Next)> Pairs(List<int> values) => values.Zip(values.Skip(1));

    private void Report(string name, bool ok, string detail)
    {
        done++;
        if (!ok)
            failed++;
        Console.WriteLine($"  {(ok ? "ok" : "NO")}  {name}: {detail}");
    }
}
