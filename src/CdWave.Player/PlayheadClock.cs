using System.Diagnostics;

namespace CdWave.Player;

/// <summary>Un tratto di corsa della barra: da <paramref name="Time"/> secondi in poi parte da <paramref name="Frame"/> e avanza di <paramref name="Rate"/> frame al secondo.</summary>
public readonly record struct PlayheadStep(double Time, double Frame, double Rate);

/// <summary>
/// La corsa della barra di riproduzione nei prossimi secondi, tratto per tratto (comprese le ripetizioni A-B).
/// Chi la disegna la conosce in anticipo e non deve chiedere la posizione a ogni fotogramma.
/// </summary>
public sealed class PlayheadMotion(long origin, IReadOnlyList<PlayheadStep> steps, double end)
{
    /// <summary>Istante di partenza (<see cref="Stopwatch.GetTimestamp"/>).</summary>
    public long Origin { get; } = origin;

    public IReadOnlyList<PlayheadStep> Steps { get; } = steps;

    /// <summary>Secondi dopo i quali la barra si ferma (se la corsa non viene rinnovata prima).</summary>
    public double End { get; } = end;

    public bool IsMoving => Steps[^1].Rate > 0;

    public static PlayheadMotion Still(double frame) => new(Stopwatch.GetTimestamp(), [new PlayheadStep(0, frame, 0)], 0);

    public double At(long timestamp)
    {
        double time = Math.Clamp((timestamp - Origin) / (double)Stopwatch.Frequency, 0, Math.Max(0, End));
        var step = Steps[0];
        foreach (var next in Steps)
        {
            if (next.Time > time)
                break;
            step = next;
        }

        return step.Frame + (time - step.Time) * step.Rate;
    }
}

/// <summary>
/// Tiene la barra al passo con l'audio. La posizione che dà la scheda audio è giusta in media ma balla di qualche decina
/// di ms: qui serve solo a correggere, piano, una corsa a velocità costante. Un salto vero (seek, altro brano) è immediato.
/// </summary>
/// <param name="clock">L'orologio (nelle prove se ne usa uno finto); null = quello di sistema.</param>
public sealed class PlayheadClock(TimeProvider? clock = null)
{
    private const double Horizon = 20;            // secondi di corsa preparati in anticipo
    private const int MaxSteps = 60;
    private const double ShortestLoop = 0.05;     // ripetizioni più corte: la barra resta ferma all'inizio
    private const double JumpSeconds = 0.15;      // scarto oltre il quale la corsa è sbagliata, non solo imprecisa
    private const double ToleranceSeconds = 0.01;
    private const double CatchUpSeconds = 1;      // un ritardo si recupera in questo tempo, con la velocità appena ritoccata

    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private bool running;
    private double heldFrame;       // da ferma: dove sta la barra…
    private long heldMeasured;      // …e cosa dice intanto la scheda audio (quando cambia, il suono è partito)
    private double rate;
    private (long Start, long End)? loop;
    private long length;
    private double averageError;
    private int samples;
    private int misses;
    private long settledAt;

    public PlayheadMotion Motion { get; private set; } = PlayheadMotion.Still(0);

    /// <summary>La riproduzione è stata spostata: la barra va lì e riparte quando si sente l'audio nuovo.</summary>
    public void Jump(long frame)
    {
        heldMeasured = frame;
        Hold(frame);
    }

    private void Hold(double frame)
    {
        running = false;
        heldFrame = frame;
        Motion = Still(frame);
    }

    private PlayheadMotion Still(double frame) => new(clock.GetTimestamp(), [new PlayheadStep(0, frame, 0)], 0);

    /// <summary>Da chiamare spesso (timer). True se la corsa è cambiata e va ridisegnata.</summary>
    /// <param name="measured">Posizione secondo la scheda audio.</param>
    /// <param name="framesPerSecond">Velocità di riproduzione in frame al secondo.</param>
    /// <param name="stopFrame">Dove fermare la barra senza che si veda tornare indietro (<see cref="WaveformView.StopFrame"/>).</param>
    public bool Update(long measured, bool playing, double framesPerSecond, (long Start, long End)? activeLoop, long totalFrames, Func<long> stopFrame)
    {
        long now = clock.GetTimestamp();
        if (!playing)
        {
            // Ferma: resta esattamente dov'è. Conta la scheda audio solo se è altrove, o se il brano è finito.
            double here = running ? stopFrame() : heldFrame;
            bool elsewhere = Math.Abs(measured - here) > JumpSeconds * framesPerSecond || measured >= totalFrames;
            bool moved = running || (elsewhere && measured != heldFrame);
            heldMeasured = measured;
            if (moved)
                Hold(elsewhere ? measured : here);
            return moved;
        }

        bool changed = framesPerSecond != rate || activeLoop != loop || totalFrames != length;
        rate = framesPerSecond;
        loop = activeLoop;
        length = totalFrames;

        if (!running)
        {
            if (measured == heldMeasured)
                return false; // l'audio nuovo non si sente ancora
            // Parte da dove la barra è ferma, senza saltare: il poco che l'audio ha già fatto si recupera strada facendo.
            double ahead = measured - heldFrame;
            if (Math.Abs(ahead) > JumpSeconds * rate)
                Start(measured, 0, now);
            else
                Start(heldFrame, ahead, now);
            return true;
        }

        double position = Motion.At(now);
        double error = measured - position;
        if (loop is var (start, end) && Math.Abs(error) > (end - start) / 2.0 && position >= start && position <= end && measured >= start && measured <= end)
            error -= Math.Sign(error) * (end - start); // uno dei due ha già ricominciato la ripetizione, l'altro no

        if (Math.Abs(error) > JumpSeconds * rate)
        {
            if (++misses < 3)
                return false; // una lettura sbagliata capita: conta solo se insiste
            Start(measured, 0, now);
            return true;
        }

        misses = 0;
        samples++;
        averageError += (error - averageError) * Math.Max(0.1, 1.0 / samples);
        bool settled = samples >= 10 && now >= settledAt;
        double correction = settled && Math.Abs(averageError) > ToleranceSeconds * rate ? averageError : 0;
        bool runningOut = (now - Motion.Origin) / (double)Stopwatch.Frequency > Motion.End / 2;
        if (!changed && !runningOut && correction == 0)
            return false;

        Motion = Plan(position, correction, now);
        if (correction != 0)
        {
            averageError = 0;
            samples = 0;
            settledAt = now + (long)(CatchUpSeconds * Stopwatch.Frequency);
        }

        return true;
    }

    private void Start(double frame, double correction, long now)
    {
        running = true;
        averageError = 0;
        samples = 0;
        misses = 0;
        settledAt = correction == 0 ? now : now + (long)(CatchUpSeconds * Stopwatch.Frequency);
        Motion = Plan(frame, correction, now);
    }

    private PlayheadMotion Plan(double frame, double correction, long now)
    {
        double from = 0, limit = length;
        bool repeats = false;
        if (loop is var (start, end) && end > start)
        {
            if (end - start < ShortestLoop * rate)
                return Still(start);
            from = start;
            limit = Math.Min(end, length);
            repeats = true;
        }

        var steps = new List<PlayheadStep>();
        double time = 0;
        double catchUpEnd = correction != 0 ? CatchUpSeconds : 0;
        while (time < Horizon && steps.Count < MaxSteps)
        {
            if (frame >= limit)
            {
                if (!repeats)
                    break;
                frame = from;
            }

            double speed = time < catchUpEnd ? rate + correction / CatchUpSeconds : rate;
            steps.Add(new PlayheadStep(time, frame, speed));
            double duration = Math.Min((limit - frame) / speed, time < catchUpEnd ? catchUpEnd - time : Horizon - time);
            duration = Math.Max(duration, 1e-4);
            time += duration;
            frame += duration * speed;
            if (limit - frame < 1e-3)
                frame = limit;
        }

        return steps.Count == 0 ? Still(limit) : new PlayheadMotion(now, steps, time);
    }
}
