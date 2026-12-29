using System.Runtime.InteropServices;

namespace CdWave.Player;

/// <summary>
/// Forma d'onda, linee, barra e tempo di riproduzione affidati al compositore di Windows (DirectComposition), sopra la finestra WPF.
/// <para>
/// WPF ricalcola le animazioni nel programma e su alcuni PC ne porta sullo schermo solo una parte: anche una linea sola va a
/// scatti. Qui invece si consegna a Windows la corsa della barra ("da qui, a questa velocità") ed è lui a muoverla a ogni
/// fotogramma, senza che il programma faccia niente.
/// </para>
/// Coordinate in pixel dello schermo. Le chiamate COM passano dalle vtable, nell'ordine di dcomp.h e d3d11.h.
/// Ogni errore è un'eccezione: chi la usa torna al disegno WPF.
/// </summary>
internal sealed unsafe class CompositorLayer : IDisposable
{
    private const uint PixelFormat = 87;        // DXGI_FORMAT_B8G8R8A8_UNORM
    private const int PremultipliedAlpha = 1;

    private readonly List<IntPtr> owned = new();
    private readonly List<IntPtr> lineVisuals = new();
    private readonly Dictionary<uint, IntPtr> lineSurfaces = new();
    private readonly List<IntPtr> counterItems = new();
    private readonly List<IntPtr> counterStrips = new();
    private readonly IntPtr context, device, target, window, counter, root, rootClip;
    private readonly IntPtr unplayed, unplayedClip, played, playedClip, lowerLines, playhead, upperLines;
    private IntPtr unplayedSurface, playedSurface;
    private int width, height, lineWidth = 1;
    private uint playheadColor;
    private int counterCellHeight;
    private bool visible;

    public CompositorLayer(IntPtr windowHandle)
    {
        try
        {
            const uint bgraSupport = 0x20;
            int result = D3D11CreateDevice(0, 1, 0, bgraSupport, 0, 0, 7, out var d3d, out _, out var d3dContext);
            if (result < 0) // niente scheda grafica (es. desktop remoto): disegno via software
                Check(D3D11CreateDevice(0, 5, 0, bgraSupport, 0, 0, 7, out d3d, out _, out d3dContext));
            Own(d3d);
            context = Own(d3dContext);

            var dxgiId = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            IntPtr dxgi;
            Check(((delegate* unmanaged<IntPtr, Guid*, IntPtr*, int>)Method(d3d, 0))(d3d, &dxgiId, &dxgi));
            Own(dxgi);
            Check(DCompositionCreateDevice(dxgi, new Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3"), out device));
            Own(device);

            IntPtr created;
            Check(((delegate* unmanaged<IntPtr, IntPtr, int, IntPtr*, int>)Method(device, 6))(device, windowHandle, 1, &created));
            target = Own(created);

            window = CreateVisual();
            counter = CreateVisual();
            root = CreateVisual();
            AddChild(window, root, 0);
            AddChild(window, counter, root);
            rootClip = CreateClip(root);
            unplayed = CreateVisual();
            unplayedClip = CreateClip(unplayed);
            played = CreateVisual();
            playedClip = CreateClip(played);
            lowerLines = CreateVisual();
            playhead = CreateVisual();
            upperLines = CreateVisual();

            // Dal fondo: da suonare, già suonato, cursore e selezione, barra, divisioni.
            IntPtr below = 0;
            foreach (var visual in new[] { unplayed, played, lowerLines, playhead, upperLines })
            {
                AddChild(root, visual, below);
                below = visual;
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Posizione nella finestra; tutto resta dentro una cornice con gli angoli arrotondati che parte da <paramref name="top"/>.</summary>
    public void Place(int x, int y, int newWidth, int newHeight, int top, float cornerRadius, int newLineWidth)
    {
        SetFloat(root, 4, x); // SetOffsetX
        SetFloat(root, 6, y); // SetOffsetY
        if (newWidth == width && newHeight == height && newLineWidth == lineWidth)
            return;

        width = newWidth;
        height = newHeight;
        lineWidth = newLineWidth;
        SetFloat(rootClip, 4, 0);
        SetFloat(rootClip, 6, top);
        SetFloat(rootClip, 8, width);
        SetFloat(rootClip, 10, height);
        for (int radius = 12; radius <= 26; radius += 2)
            SetFloat(rootClip, radius, cornerRadius);

        // Il bordo mobile dei due colori lo mette SetPlayhead; l'altro è lontanissimo, così il ritaglio non si rovescia mai
        // quando la barra è fuori dalla vista.
        const float farAway = 1e7f;
        foreach (var clip in new[] { unplayedClip, playedClip })
        {
            SetFloat(clip, 4, -farAway);
            SetFloat(clip, 6, 0);
            SetFloat(clip, 8, farAway);
            SetFloat(clip, 10, height);
        }

        Release(ref unplayedSurface);
        Release(ref playedSurface);
        unplayedSurface = CreateSurface(width, height);
        playedSurface = CreateSurface(width, height);
        SetContent(unplayed, unplayedSurface);
        SetContent(played, playedSurface);

        foreach (var surface in lineSurfaces.Values)
            Marshal.Release(surface);
        lineSurfaces.Clear();
        playheadColor = 0;
    }

    /// <summary>Le due immagini della forma d'onda (width × height pixel, BGRA premoltiplicato).</summary>
    public void SetWave(uint[] unplayedPixels, uint[] playedPixels)
    {
        Upload(unplayedSurface, unplayedPixels, width, height);
        Upload(playedSurface, playedPixels, width, height);
    }

    /// <summary>Linee verticali ferme: <paramref name="lower"/> sotto la barra (cursore, selezione), <paramref name="upper"/> sopra (divisioni).</summary>
    public void SetLines(IEnumerable<(double X, uint Color)> lower, IEnumerable<(double X, uint Color)> upper)
    {
        Check(((delegate* unmanaged<IntPtr, int>)Method(lowerLines, 18))(lowerLines)); // RemoveAllVisuals
        Check(((delegate* unmanaged<IntPtr, int>)Method(upperLines, 18))(upperLines));
        foreach (var visual in lineVisuals)
            Marshal.Release(visual);
        lineVisuals.Clear();

        foreach (var (parent, lines) in new[] { (lowerLines, lower), (upperLines, upper) })
        {
            IntPtr below = 0;
            foreach (var (x, color) in lines)
            {
                IntPtr visual;
                Check(((delegate* unmanaged<IntPtr, IntPtr*, int>)Method(device, 7))(device, &visual));
                lineVisuals.Add(visual);
                SetContent(visual, LineSurface(color));
                SetFloat(visual, 4, (float)x);
                AddChild(parent, visual, below);
                below = visual;
            }
        }
    }

    /// <summary>
    /// Barra di riproduzione e confine tra i due colori. Ogni tratto: da <c>Time</c> secondi dopo <paramref name="origin"/>
    /// la barra parte da <c>X</c> e avanza di <c>Speed</c> pixel al secondo, fino a <paramref name="end"/>.
    /// </summary>
    public void SetPlayhead(uint color, long origin, IReadOnlyList<(double Time, double X, double Speed)> steps, double end)
    {
        if (color != playheadColor)
        {
            SetContent(playhead, LineSurface(color));
            playheadColor = color;
        }

        if (steps.Count == 1 && steps[0].Speed == 0)
        {
            float x = (float)steps[0].X;
            SetFloat(playhead, 4, x);
            SetFloat(unplayedClip, 4, x);             // SetLeft
            SetFloat(playedClip, 8, x + lineWidth);   // SetRight
            return;
        }

        IntPtr line = CreateAnimation(origin, steps, end, 0), edge = CreateAnimation(origin, steps, end, lineWidth);
        try
        {
            SetAnimation(playhead, 3, line);
            SetAnimation(unplayedClip, 3, line);
            SetAnimation(playedClip, 7, edge);
        }
        finally
        {
            Marshal.Release(line);
            Marshal.Release(edge);
        }
    }

    // ---------------------------------------------------------------- tempo di riproduzione

    public void PlaceCounter(int x, int y)
    {
        SetFloat(counter, 4, x);
        SetFloat(counter, 6, y);
    }

    /// <summary>
    /// Le caselle delle cifre, a partire dalle posizioni <paramref name="cells"/>. Dietro ognuna c'è la stessa striscia di
    /// <paramref name="rows"/> disegni uno sotto l'altro (BGRA premoltiplicato): spostandola in verticale cambia la cifra.
    /// </summary>
    public void SetCounterCells(IReadOnlyList<int> cells, int cellWidth, int cellHeight, uint[] strip, int rows)
    {
        Check(((delegate* unmanaged<IntPtr, int>)Method(counter, 18))(counter)); // RemoveAllVisuals
        ReleaseCounter();
        counterCellHeight = cellHeight;
        IntPtr surface = CreateSurface(cellWidth, cellHeight * rows);
        counterItems.Add(surface);
        Upload(surface, strip, cellWidth, cellHeight * rows);

        IntPtr below = 0;
        foreach (int x in cells)
        {
            IntPtr cell, clip, content;
            Check(((delegate* unmanaged<IntPtr, IntPtr*, int>)Method(device, 7))(device, &cell));
            counterItems.Add(cell);
            Check(((delegate* unmanaged<IntPtr, IntPtr*, int>)Method(device, 24))(device, &clip));
            counterItems.Add(clip);
            Check(((delegate* unmanaged<IntPtr, IntPtr*, int>)Method(device, 7))(device, &content));
            counterItems.Add(content);
            counterStrips.Add(content);

            SetFloat(clip, 4, 0);
            SetFloat(clip, 6, 0);
            SetFloat(clip, 8, cellWidth);
            SetFloat(clip, 10, cellHeight);
            Check(((delegate* unmanaged<IntPtr, IntPtr, int>)Method(cell, 13))(cell, clip));
            SetFloat(cell, 4, x);
            SetContent(content, surface);
            AddChild(cell, content, 0);
            AddChild(counter, cell, below);
            below = cell;
        }
    }

    /// <summary>
    /// Le cifre da mostrare, una serie (una riga della striscia per casella) ogni <paramref name="seconds"/> a partire da
    /// <paramref name="origin"/>; l'ultima resta. Con una serie sola le cifre stanno ferme.
    /// </summary>
    public void SetCounterDigits(long origin, double seconds, IReadOnlyList<int[]> series)
    {
        for (int cell = 0; cell < counterStrips.Count; cell++)
        {
            int current = series[0][cell];
            if (series.All(s => s[cell] == current))
            {
                SetFloat(counterStrips[cell], 6, -current * counterCellHeight);
                continue;
            }

            IntPtr animation = CreateAnimation(origin);
            try
            {
                for (int i = 0; i < series.Count; i++)
                {
                    if (i > 0 && series[i][cell] == current)
                        continue;
                    current = series[i][cell];
                    AddStep(animation, i * seconds, -current * counterCellHeight, 0);
                }

                EndAnimation(animation, series.Count * seconds, -current * counterCellHeight);
                SetAnimation(counterStrips[cell], 5, animation); // SetOffsetY
            }
            finally
            {
                Marshal.Release(animation);
            }
        }

        Commit();
    }

    /// <summary>Quando Windows comporrà il prossimo fotogramma e quanto dura ognuno (al massimo 75 al secondo: oltre, uno sì e uno no).</summary>
    public (long Time, double Seconds) NextFrame()
    {
        FrameStatistics statistics;
        Check(((delegate* unmanaged<IntPtr, FrameStatistics*, int>)Method(device, 5))(device, &statistics));
        double rate = statistics.RateDenominator == 0 ? 60 : statistics.RateNumerator / (double)statistics.RateDenominator;
        if (rate is < 20 or > 1000)
            rate = 60;
        return (statistics.NextFrameTime, Math.Ceiling(rate / 75) / rate);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameStatistics
    {
        public long LastFrameTime;
        public uint RateNumerator, RateDenominator;
        public long CurrentTime, TimeFrequency, NextFrameTime;
    }

    private void ReleaseCounter()
    {
        foreach (var item in counterItems)
            Marshal.Release(item);
        counterItems.Clear();
        counterStrips.Clear();
    }

    public void Show(bool show)
    {
        if (show == visible)
            return;
        visible = show;
        Check(((delegate* unmanaged<IntPtr, IntPtr, int>)Method(target, 3))(target, show ? window : 0)); // SetRoot
    }

    /// <summary>Consegna le modifiche a Windows, tutte insieme.</summary>
    public void Commit() => Check(((delegate* unmanaged<IntPtr, int>)Method(device, 3))(device));

    /// <summary>False se la scheda grafica è stata reimpostata (driver aggiornato, sospensione): il livello va ricreato.</summary>
    public bool IsValid
    {
        get
        {
            int valid;
            return ((delegate* unmanaged<IntPtr, int*, int>)Method(device, 26))(device, &valid) >= 0 && valid != 0;
        }
    }

    public void Dispose()
    {
        foreach (var visual in lineVisuals)
            Marshal.Release(visual);
        lineVisuals.Clear();
        foreach (var surface in lineSurfaces.Values)
            Marshal.Release(surface);
        lineSurfaces.Clear();
        ReleaseCounter();
        Release(ref unplayedSurface);
        Release(ref playedSurface);
        if (visible && target != 0)
        {
            ((delegate* unmanaged<IntPtr, IntPtr, int>)Method(target, 3))(target, 0);
            ((delegate* unmanaged<IntPtr, int>)Method(device, 3))(device);
            visible = false;
        }

        for (int i = owned.Count - 1; i >= 0; i--)
            Marshal.Release(owned[i]);
        owned.Clear();
    }

    // ================================================================ mattoni

    private IntPtr CreateVisual()
    {
        IntPtr visual;
        Check(((delegate* unmanaged<IntPtr, IntPtr*, int>)Method(device, 7))(device, &visual));
        return Own(visual);
    }

    private IntPtr CreateClip(IntPtr visual)
    {
        IntPtr clip;
        Check(((delegate* unmanaged<IntPtr, IntPtr*, int>)Method(device, 24))(device, &clip));
        Own(clip);
        Check(((delegate* unmanaged<IntPtr, IntPtr, int>)Method(visual, 13))(visual, clip));
        return clip;
    }

    private IntPtr CreateSurface(int surfaceWidth, int surfaceHeight)
    {
        IntPtr surface;
        Check(((delegate* unmanaged<IntPtr, uint, uint, uint, int, IntPtr*, int>)Method(device, 8))(
            device, (uint)surfaceWidth, (uint)surfaceHeight, PixelFormat, PremultipliedAlpha, &surface));
        return surface;
    }

    private IntPtr LineSurface(uint color)
    {
        if (lineSurfaces.TryGetValue(color, out var surface))
            return surface;
        surface = CreateSurface(lineWidth, height);
        lineSurfaces[color] = surface;
        var pixels = new uint[lineWidth * height];
        Array.Fill(pixels, color);
        Upload(surface, pixels, lineWidth, height);
        return surface;
    }

    private void Upload(IntPtr surface, uint[] pixels, int pixelWidth, int pixelHeight)
    {
        var textureId = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        IntPtr texture;
        int* offset = stackalloc int[2];
        Check(((delegate* unmanaged<IntPtr, void*, Guid*, IntPtr*, int*, int>)Method(surface, 3))(surface, null, &textureId, &texture, offset)); // BeginDraw
        try
        {
            var box = stackalloc uint[6]; // left, top, front, right, bottom, back
            box[0] = (uint)offset[0];
            box[1] = (uint)offset[1];
            box[2] = 0;
            box[3] = (uint)(offset[0] + pixelWidth);
            box[4] = (uint)(offset[1] + pixelHeight);
            box[5] = 1;
            fixed (uint* data = pixels)
            {
                ((delegate* unmanaged<IntPtr, IntPtr, uint, uint*, void*, uint, uint, void>)Method(context, 48))( // UpdateSubresource
                    context, texture, 0, box, data, (uint)pixelWidth * 4, 0);
            }
        }
        finally
        {
            Marshal.Release(texture);
            Check(((delegate* unmanaged<IntPtr, int>)Method(surface, 4))(surface)); // EndDraw
        }
    }

    private IntPtr CreateAnimation(long origin, IReadOnlyList<(double Time, double X, double Speed)> steps, double end, double shift)
    {
        IntPtr animation = CreateAnimation(origin);
        foreach (var (time, x, speed) in steps)
            AddStep(animation, time, x + shift, speed);
        var last = steps[^1];
        EndAnimation(animation, end, last.X + (end - last.Time) * last.Speed + shift);
        return animation;
    }

    private IntPtr CreateAnimation(long origin)
    {
        IntPtr animation;
        Check(((delegate* unmanaged<IntPtr, IntPtr*, int>)Method(device, 25))(device, &animation));
        Check(((delegate* unmanaged<IntPtr, long, int>)Method(animation, 4))(animation, origin)); // SetAbsoluteBeginTime
        return animation;
    }

    private static void AddStep(IntPtr animation, double time, double value, double speed) =>
        Check(((delegate* unmanaged<IntPtr, double, float, float, float, float, int>)Method(animation, 5))(animation, time, (float)value, (float)speed, 0, 0)); // AddCubic

    private static void EndAnimation(IntPtr animation, double time, double value) =>
        Check(((delegate* unmanaged<IntPtr, double, float, int>)Method(animation, 8))(animation, time, (float)value)); // End

    private static void AddChild(IntPtr parent, IntPtr child, IntPtr below) =>
        Check(((delegate* unmanaged<IntPtr, IntPtr, int, IntPtr, int>)Method(parent, 16))(parent, child, 1, below));

    private static void SetContent(IntPtr visual, IntPtr surface) =>
        Check(((delegate* unmanaged<IntPtr, IntPtr, int>)Method(visual, 15))(visual, surface));

    private static void SetFloat(IntPtr item, int method, float value) =>
        Check(((delegate* unmanaged<IntPtr, float, int>)Method(item, method))(item, value));

    private static void SetAnimation(IntPtr item, int method, IntPtr animation) =>
        Check(((delegate* unmanaged<IntPtr, IntPtr, int>)Method(item, method))(item, animation));

    private static void* Method(IntPtr item, int index) => (*(void***)item)[index];

    private IntPtr Own(IntPtr item)
    {
        owned.Add(item);
        return item;
    }

    private static void Release(ref IntPtr item)
    {
        if (item != 0)
            Marshal.Release(item);
        item = 0;
    }

    private static void Check(int result) => Marshal.ThrowExceptionForHR(result);

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels, uint levelCount,
        uint sdkVersion, out IntPtr device, out int level, out IntPtr context);

    [DllImport("dcomp.dll")]
    private static extern int DCompositionCreateDevice(IntPtr dxgiDevice, in Guid id, out IntPtr device);
}
