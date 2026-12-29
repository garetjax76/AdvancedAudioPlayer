using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CdWave.Core.Editing;

namespace CdWave.Player;

/// <summary>
/// Forma d'onda a clip, in stile Audacity.
/// <list type="bullet">
/// <item>Click: cursore + seek, e la selezione sparisce (anche cliccandoci dentro). Trascinamento: nuova selezione (Shift+click la estende).</item>
/// <item>Trascinamento dentro la selezione: sposta la selezione (non l'audio).</item>
/// <item>Barre gialle ai bordi della selezione: trascina = allarga o restringe la selezione.</item>
/// <item>Barra in alto di una clip: trascina = sposta la clip (senza sovrapporla); click = seleziona la clip.</item>
/// <item>Bordi di una clip: trascina = accorcia o riallarga (recuperando l'audio nascosto). Sulla riga di una divisione
/// conta da che parte è il mouse: appena a sinistra si prende la clip di sinistra, appena a destra quella di destra.</item>
/// <item>Strumento mano: trascinando si sposta solo la vista. Ctrl+rotellina: zoom; rotellina: scorre.</item>
/// <item>Vista bloccata sulla selezione: non segue la riproduzione e lo zoom si centra sulla selezione.</item>
/// </list>
/// Durante i trascinamenti delle clip mostra un'anteprima; la modifica vera la applica chi gestisce
/// <see cref="ClipEditRequested"/>. Tutte le posizioni sono in frame del brano montato.
/// </summary>
public sealed class WaveformView : FrameworkElement
{
    private const double DragThreshold = 3;
    private const double HeaderHeight = 15;

    /// <summary>Fascia in cima, sopra la barra delle clip: ci stanno i triangoli dei punti di divisione.</summary>
    private const double MarkerStrip = 11;

    /// <summary>Fine della barra delle clip (sotto c'è la forma d'onda).</summary>
    private const double HeaderBottom = MarkerStrip + HeaderHeight;
    private const double CornerRadius = 12;
    private const double EdgeGrip = 5;
    private const long MinViewLength = 2048;

    /// <summary>Trasparente: si vede il colore del pannello; serve solo perché i click arrivino anche dove non c'è niente.</summary>
    private static readonly Brush BackgroundBrush = Brushes.Transparent;
    private static readonly Brush ClipBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x1C, 0x26, 0x21)));
    private static readonly Pen ClipPen = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromRgb(0x3F, 0x5F, 0x4C))), 1));
    private static readonly Brush HeaderBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x24, 0x53, 0x3A)));
    private static readonly Brush HeaderAltBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x2F, 0x4A, 0x3B)));
    private static readonly Brush HeaderActiveBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x2E, 0x7D, 0x52)));
    private static readonly Brush LabelBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xE8, 0xF5, 0xEC)));
    private static readonly Brush SplitBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0x5C, 0x7A)));
    private static readonly Typeface LabelFont = new("Segoe UI");
    private static readonly Brush WaveBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xE6, 0xEA, 0xEE)));
    private static readonly Brush PlayedBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x2E, 0xCC, 0x71)));
    private static readonly Brush SelectionBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush LoopSelectionBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x50, 0x2E, 0xCC, 0x71)));
    private static readonly Brush CursorBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xC4, 0x2E))); // ambra
    private static readonly Brush PlayheadBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x38, 0xC8, 0xFF))); // azzurro

    private EditTimeline? timeline;
    private bool separateChannels;
    private bool loopEnabled;
    private bool handTool;
    private bool lockToSelection;
    private long viewStart;
    private long viewLength = 1;
    private bool fit = true;
    private PlayheadMotion motion = PlayheadMotion.Still(0);
    private long cursorFrame;
    private long selStart;
    private long selEnd;
    private int hoverClip = -1;

    private DragMode drag;
    private bool dragged;
    private double downX;
    private long downFrame;
    private long anchor;
    private long moveOffset;
    private long panStartView;
    private int dragClip = -1;
    private long grabOffset;
    private TimelineLayout? dragBase;
    private TimelineLayout? preview;

    private StreamGeometry? geometry;
    private (TimelineLayout? Layout, int Peaks, Size Size, long Start, long Length, bool Separate) geometryKey;
    private long geometryBuiltAt;
    private int drawnVersion = -1;

    // Forma d'onda, linee e barra le mostra il compositore di Windows, che muove la barra da solo e senza scatti.
    // Il resto (riquadri delle clip, etichette, triangoli, selezione) è disegnato da WPF, sotto.
    private CompositorLayer? layer;
    private int layerFailures;
    private long layerCheckedAt;
    private (int X, int Y) layerOrigin;
    private (object? Layer, double Scale) waveTarget;
    private RenderTargetBitmap? waveMask;
    private uint[] maskPixels = [], unplayedPixels = [], playedPixels = [];

    // Riserva, se il compositore non è disponibile: tutto con WPF, la barra si sposta a ogni fotogramma del programma.
    // La forma d'onda sta in due livelli già disegnati (verde = già suonato, bianco = da suonare), messi in cache
    // come immagine: si sposta solo il confine tra i due, invece di ridisegnare migliaia di punti.
    private readonly ContainerVisual playedHost = new() { Clip = new RectangleGeometry() };
    private readonly ContainerVisual unplayedHost = new() { Clip = new RectangleGeometry() };
    private readonly DrawingVisual playedWave = new();
    private readonly DrawingVisual unplayedWave = new();
    private readonly DrawingVisual overlay = new();

    // La barra è un livello a sé; sopra ci sono solo le divisioni, che restano sempre visibili.
    private bool followingFrames;
    private readonly ContainerVisual playheadHost = new();
    private readonly DrawingVisual playhead = new() { Transform = new TranslateTransform() };
    private readonly DrawingVisual splits = new();

    public WaveformView()
    {
        // Prende il focus quando ci si clicca: così le frecce vanno all'editor anche se prima
        // la tastiera era nell'albero delle cartelle. Il bordo azzurro mostra che ha il focus.
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;

        playedHost.Children.Add(playedWave);
        unplayedHost.Children.Add(unplayedWave);
        playheadHost.Children.Add(playhead);
        AddVisualChild(unplayedHost);
        AddVisualChild(playedHost);
        AddVisualChild(overlay);
        AddVisualChild(playheadHost);
        AddVisualChild(splits);

        LayoutUpdated += (_, _) => FollowLayout();
        PresentationSource.AddSourceChangedHandler(this, (_, _) => DropLayer()); // finestra chiusa (o cambiata)
    }

    protected override int VisualChildrenCount => 5;

    protected override Visual GetVisualChild(int index) => index switch
    {
        0 => unplayedHost,
        1 => playedHost,
        2 => overlay,
        3 => playheadHost,
        _ => splits,
    };

    private enum DragMode
    {
        None,
        Select,
        MoveSelection,
        ResizeSelection,
        MoveClip,
        TrimStart,
        TrimEnd,
        MoveSplit,
        Pan,
    }

    /// <summary>Click: frame da cui riprodurre (cursore spostato qui).</summary>
    public event Action<long>? SeekRequested;

    /// <summary>Fine di un trascinamento di clip (spostamento o bordo): (versione di partenza, risultato).</summary>
    public event Action<TimelineLayout, TimelineLayout>? ClipEditRequested;

    public EditTimeline? Timeline
    {
        get => timeline;
        set
        {
            timeline = value;
            fit = true;
            viewStart = cursorFrame = selStart = selEnd = 0;
            motion = PlayheadMotion.Still(0);
            drag = DragMode.None;
            preview = null;
            geometry = null;
            InvalidateVisual();
        }
    }

    /// <summary>False (default): una forma d'onda sola anche per i file stereo. True: un riquadro per canale.</summary>
    public bool SeparateChannels
    {
        get => separateChannels;
        set
        {
            separateChannels = value;
            InvalidateVisual();
        }
    }

    /// <summary>A-B attivo: la selezione (la zona che si ripete) diventa verde.</summary>
    public bool LoopEnabled
    {
        get => loopEnabled;
        set
        {
            loopEnabled = value;
            InvalidateVisual();
        }
    }

    /// <summary>Strumento mano: trascinando si sposta la vista, senza toccare cursore e selezione.</summary>
    public bool HandTool
    {
        get => handTool;
        set
        {
            handTool = value;
            Cursor = value ? Cursors.Hand : null;
        }
    }

    /// <summary>La vista resta sulla selezione (non segue la riproduzione) e lo zoom si centra su di essa.</summary>
    public bool LockToSelection
    {
        get => lockToSelection;
        set
        {
            lockToSelection = value;
            if (value)
                ZoomToSelection();
        }
    }

    /// <summary>Il livello del compositore quando è in uso (lo condivide il tempo di riproduzione), altrimenti null.</summary>
    internal CompositorLayer? ReadyLayer => timeline is not null && layer is not null && waveTarget.Layer == layer ? layer : null;

    /// <summary>Usa il livello; se dà errore si torna a WPF come per la forma d'onda.</summary>
    internal void UseLayer(Action<CompositorLayer> action) => WithLayer(action);

    /// <summary>Dove si trova adesso la barra di riproduzione.</summary>
    public long PlayFrame => (long)motion.At(Stopwatch.GetTimestamp());

    /// <summary>
    /// Dove fermare la barra adesso. Windows prepara i fotogrammi in anticipo: quando si preme Pausa quello in arrivo ha già
    /// la barra un po' più avanti, e fermandola al punto di questo istante la si vedrebbe tornare indietro.
    /// </summary>
    public long StopFrame
    {
        get
        {
            long time = Stopwatch.GetTimestamp();
            if (ReadyLayer is not null)
                WithLayer(l => time = Math.Max(time, l.NextFrame().Time));
            return (long)motion.At(time);
        }
    }

    /// <summary>La corsa della barra di riproduzione: si dà una volta, poi si muove da sola.</summary>
    public PlayheadMotion Motion
    {
        get => motion;
        set
        {
            motion = value;
            UpdatePlayhead(); // niente ridisegno: si spostano solo la barra e il confine tra verde e bianco
        }
    }

    /// <summary>Punto di inserimento per "incolla". Si sposta solo con il click del mouse.</summary>
    public long CursorFrame
    {
        get => cursorFrame;
        set
        {
            cursorFrame = Math.Clamp(value, 0, FrameCount);
            InvalidateVisual();
        }
    }

    public long SelectionStart => selStart;

    public long SelectionEnd => selEnd;

    public bool HasSelection => selEnd > selStart;

    private TimelineLayout? CurrentLayout => preview ?? timeline?.Layout;

    private long FrameCount => CurrentLayout?.Length ?? 0;

    private bool IsClipDrag => drag is DragMode.MoveClip or DragMode.TrimStart or DragMode.TrimEnd or DragMode.MoveSplit;

    private bool HoldsView => drag != DragMode.None || handTool || (lockToSelection && HasSelection);

    public void SetSelection(long start, long end)
    {
        selStart = Math.Clamp(Math.Min(start, end), 0, FrameCount);
        selEnd = Math.Clamp(Math.Max(start, end), 0, FrameCount);
        cursorFrame = selStart;
        InvalidateVisual();
    }

    public void ClearSelection()
    {
        selStart = selEnd = 0;
        InvalidateVisual();
    }

    /// <summary>"Tutto": mostra l'intero brano (annulla lo zoom).</summary>
    public void ZoomToFit()
    {
        fit = true;
        InvalidateVisual();
    }

    /// <summary>
    /// Zoom avanti (factor &lt; 1) o indietro (&gt; 1). Il centro è la barra di riproduzione (o la selezione,
    /// se la vista è bloccata su di essa): la vista si posiziona subito lì, senza passare dal brano intero.
    /// </summary>
    public void ZoomBy(double factor)
    {
        if (timeline is null || FrameCount == 0)
            return;
        UpdateView();
        long pivot = lockToSelection && HasSelection ? (selStart + selEnd) / 2 : PlayFrame;
        double relative = lockToSelection && HasSelection
            ? 0.5
            : pivot >= viewStart && pivot <= viewStart + viewLength ? (pivot - viewStart) / (double)viewLength : 0.5;
        ZoomAround(pivot, relative, factor);
    }

    /// <summary>Riempie la vista con la selezione (con un po' di margine).</summary>
    public void ZoomToSelection()
    {
        if (!HasSelection)
            return;
        long margin = (selEnd - selStart) / 20;
        viewStart = selStart - margin;
        viewLength = Math.Max(MinViewLength, selEnd - selStart + 2 * margin);
        fit = viewLength >= FrameCount;
        ClampView();
        InvalidateVisual();
    }

    private void ZoomAround(long pivot, double relative, double factor)
    {
        long total = FrameCount;
        long newLength = Math.Clamp((long)(viewLength * factor), Math.Min(MinViewLength, total), total);
        viewStart = pivot - (long)(relative * newLength);
        viewLength = newLength;
        fit = newLength >= total;
        ClampView();
        InvalidateVisual();
    }

    /// <summary>Durante la riproduzione: se la barra esce dalla vista zoomata, la vista la segue.</summary>
    public void EnsureVisible(long frame)
    {
        if (fit || HoldsView)
            return;
        if (frame >= viewStart && frame < viewStart + viewLength)
            return;
        viewStart = frame - viewLength / 10;
        ClampView();
        InvalidateVisual();
    }

    /// <summary>Da chiamare periodicamente: ridisegna se sono arrivati nuovi picchi o modifiche.</summary>
    public void RefreshIfDirty()
    {
        if (timeline is not null && timeline.Version != drawnVersion)
            InvalidateVisual();

        // Scheda grafica reimpostata (driver aggiornato, sospensione): il livello va rifatto da capo.
        if (layer is not null && Environment.TickCount64 - layerCheckedAt > 1000)
        {
            layerCheckedAt = Environment.TickCount64;
            if (!layer.IsValid)
            {
                DropLayer();
                InvalidateVisual();
            }
        }
    }

    // ================================================================ disegno

    protected override void OnRender(DrawingContext dc)
    {
        var size = RenderSize;
        dc.DrawRectangle(BackgroundBrush, null, new Rect(size));
        if (timeline is null || CurrentLayout is not { } layout || size.Width < 1 || size.Height < 1)
        {
            geometry = null;
            ClearWpfWave();
            overlay.RenderOpen().Close();
            splits.RenderOpen().Close();
            FollowFrames(false);
            WithLayer(l =>
            {
                l.Show(false);
                l.Commit();
            });
            return;
        }

        drawnVersion = timeline.Version;
        UpdateView();
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        EnsureLayer();
        WithLayer(l => PlaceLayer(l, size, scale));
        selStart = Math.Min(selStart, FrameCount);
        selEnd = Math.Min(selEnd, FrameCount);

        // Clip: riquadro con gli angoli ben arrotondati (in alto e in basso) e la barra per trascinarle.
        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        for (int i = 0; i < layout.Clips.Length; i++)
        {
            var clip = layout.Clips[i];
            var rect = SpanRect(clip.Position, clip.End, size);
            if (rect.Right <= 0 || rect.Left >= size.Width)
                continue;
            double radius = Math.Min(CornerRadius, rect.Width / 2);

            // Dove due clip si toccano (divisione) non c'è stacco: il riquadro prosegue oltre la riga e viene tagliato
            // lì, così da quel lato non restano né angoli arrotondati né bordo, solo la riga sottile.
            double left = rect.Left, right = rect.Right;
            double outerLeft = left, outerRight = right;
            if (IsSplit(layout, i - 1))
            {
                left = SnapLineX(FrameToX(clip.Position), size);
                outerLeft = left - CornerRadius - 1;
            }
            if (IsSplit(layout, i))
            {
                right = Math.Max(left, SnapLineX(FrameToX(clip.End), size));
                outerRight = right + CornerRadius + 1;
            }

            dc.PushClip(new RectangleGeometry(new Rect(left, 0, right - left, size.Height)));
            double outerWidth = Math.Max(1, outerRight - outerLeft - 1);
            dc.DrawGeometry(ClipBrush, ClipPen, Rounded(new Rect(outerLeft + 0.5, MarkerStrip + 0.5, outerWidth, Math.Max(1, size.Height - MarkerStrip - 1)), radius, radius));
            bool hovered = i == hoverClip && !(IsClipDrag && dragged);
            var headerBrush = hovered ? HeaderActiveBrush : i % 2 == 0 ? HeaderBrush : HeaderAltBrush;
            dc.DrawGeometry(headerBrush, null, Rounded(new Rect(outerLeft + 0.5, MarkerStrip + 0.5, outerWidth, HeaderHeight), radius, 0));
            if (layout.Clips.Length > 1)
                DrawClipLabel(dc, new Rect(left, MarkerStrip + 0.5, right - left, HeaderHeight), $"{i + 1}  ·  {FormatLength(clip.Length)}", $"{i + 1}", pixelsPerDip);
            dc.Pop();
        }

        if (HasSelection)
        {
            var selection = SpanRect(selStart, selEnd, size);
            dc.DrawRectangle(loopEnabled ? LoopSelectionBrush : SelectionBrush, null, selection);
        }

        (TimelineLayout? Layout, int Peaks, Size Size, long Start, long Length, bool Separate) key = (layout, layout.PeakVersion, size, viewStart, viewLength, separateChannels);
        if (geometry is null || key != geometryKey || waveTarget != (layer, scale))
        {
            // Mentre arriva audio nuovo (lettura del CD, decodifica) la forma d'onda si aggiorna 5 volte al secondo,
            // non a ogni blocco: il resto (zoom, modifiche, dimensioni) si vede subito.
            bool onlyNewPeaks = geometry is not null && waveTarget == (layer, scale) && key with { Peaks = geometryKey.Peaks } == geometryKey;
            if (onlyNewPeaks && Environment.TickCount64 - geometryBuiltAt < 200)
            {
                drawnVersion = -1; // da ridisegnare al prossimo giro del timer
            }
            else
            {
                geometry = BuildGeometry(layout, size);
                geometryKey = key;
                geometryBuiltAt = Environment.TickCount64;
                RenderWave(geometry, size, scale);
            }
        }

        using (var lines = overlay.RenderOpen())
            DrawOverlay(lines, size);
        using (var marks = splits.RenderOpen())
            DrawSplits(marks, layout, size);

        // La barra: una linea ferma in x = 0, che UpdatePlayhead sposta. Dentro la cornice arrotondata come le altre.
        if (layer is null)
        {
            playheadHost.Clip = LinesClip(size);
            using var line = playhead.RenderOpen();
            line.DrawRectangle(PlayheadBrush, null, new Rect(0, MarkerStrip, LineWidth, Math.Max(0, size.Height - MarkerStrip)));
        }

        WithLayer(l =>
        {
            l.SetLines(LayerLines(size, scale, CursorLines()), LayerLines(size, scale, SplitLines(layout)));
            l.Show(true);
        });
        UpdatePlayhead();
    }

    // ================================================================ livello del compositore di Windows

    private void EnsureLayer()
    {
        if (layer is not null || layerFailures >= 3 || PresentationSource.FromVisual(this) is not HwndSource source)
            return;
        try
        {
            layer = new CompositorLayer(source.Handle);
            layerCheckedAt = Environment.TickCount64;
        }
        catch (Exception)
        {
            layerFailures++; // si disegna con WPF
        }
    }

    /// <summary>Se il compositore dà errore si butta il livello e si ridisegna (dopo qualche tentativo, solo con WPF).</summary>
    private void WithLayer(Action<CompositorLayer> action)
    {
        if (layer is null)
            return;
        try
        {
            action(layer);
        }
        catch (Exception)
        {
            layerFailures++;
            DropLayer();
            Dispatcher.InvokeAsync(InvalidateVisual);
        }
    }

    /// <summary>Disegna tutto con WPF, come dove il compositore non c'è (per le prove).</summary>
    internal void DisableCompositor()
    {
        layerFailures = int.MaxValue;
        DropLayer();
        InvalidateVisual();
    }

    private void DropLayer()
    {
        layer?.Dispose();
        layer = null;
    }

    private void PlaceLayer(CompositorLayer target, Size size, double scale)
    {
        layerOrigin = OriginInWindow(scale);
        target.Place(layerOrigin.X, layerOrigin.Y, PixelSize(size.Width, scale), PixelSize(size.Height, scale),
            (int)Math.Round(MarkerStrip * scale), (float)(CornerRadius * scale), (int)Math.Round(LineWidth * scale));
    }

    /// <summary>Il controllo può spostarsi nella finestra senza ridisegnarsi: il livello lo segue.</summary>
    private void FollowLayout()
    {
        if (layer is null || timeline is null || RenderSize.Width < 1 || RenderSize.Height < 1)
            return;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (waveTarget != (layer, scale) || geometryKey.Size != RenderSize || OriginInWindow(scale) == layerOrigin)
            return; // si sta per ridisegnare comunque, oppure non si è mosso
        WithLayer(l =>
        {
            PlaceLayer(l, RenderSize, scale);
            l.Commit();
        });
    }

    private (int X, int Y) OriginInWindow(double scale)
    {
        if (PresentationSource.FromVisual(this)?.RootVisual is not { } root)
            return layerOrigin;
        var origin = TransformToAncestor(root).Transform(new Point());
        return ((int)Math.Round(origin.X * scale), (int)Math.Round(origin.Y * scale));
    }

    private static int PixelSize(double length, double scale) => Math.Max(1, (int)Math.Round(length * scale));

    private IEnumerable<(long Frame, Brush Brush)> CursorLines()
    {
        if (HasSelection)
        {
            yield return (selStart, CursorBrush);
            yield return (selEnd, CursorBrush);
        }

        yield return (cursorFrame, CursorBrush);
    }

    private static IEnumerable<(long Frame, Brush Brush)> SplitLines(TimelineLayout layout) =>
        Enumerable.Range(1, Math.Max(0, layout.Clips.Length - 1)).Where(i => IsSplit(layout, i - 1)).Select(i => (layout.Clips[i].Position, SplitBrush));

    private List<(double X, uint Color)> LayerLines(Size size, double scale, IEnumerable<(long Frame, Brush Brush)> lines) =>
        lines.Select(l => (X: FrameToX(l.Frame), l.Brush))
            .Where(l => l.X >= -0.5 && l.X <= size.Width + 0.5)
            .Select(l => (Math.Round(SnapLineX(l.X, size) * scale), ColorOf(l.Brush)))
            .ToList();

    private static uint ColorOf(Brush brush)
    {
        var color = ((SolidColorBrush)brush).Color;
        return 0xFF000000u | (uint)color.R << 16 | (uint)color.G << 8 | color.B;
    }

    /// <summary>La forma d'onda come immagine, nei due colori, alla risoluzione dello schermo.</summary>
    private void RenderLayerWave(CompositorLayer target, Geometry wave, Size size, double scale)
    {
        int width = PixelSize(size.Width, scale), height = PixelSize(size.Height, scale);
        if (waveMask is null || waveMask.PixelWidth != width || waveMask.PixelHeight != height || waveMask.DpiX != 96 * scale)
        {
            waveMask = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            maskPixels = new uint[width * height];
            unplayedPixels = new uint[width * height];
            playedPixels = new uint[width * height];
        }

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawGeometry(Brushes.White, null, wave);
        waveMask.Clear();
        waveMask.Render(visual);
        waveMask.CopyPixels(maskPixels, width * 4, 0);

        Span<uint> unplayedTint = stackalloc uint[256], playedTint = stackalloc uint[256];
        for (uint alpha = 0; alpha < 256; alpha++)
        {
            unplayedTint[(int)alpha] = Premultiplied(ColorOf(WaveBrush), alpha);
            playedTint[(int)alpha] = Premultiplied(ColorOf(PlayedBrush), alpha);
        }

        for (int i = 0; i < maskPixels.Length; i++)
        {
            int alpha = (int)(maskPixels[i] >> 24);
            unplayedPixels[i] = unplayedTint[alpha];
            playedPixels[i] = playedTint[alpha];
        }

        target.SetWave(unplayedPixels, playedPixels);

        static uint Premultiplied(uint color, uint alpha) =>
            alpha << 24 | ((color >> 16 & 255) * alpha / 255) << 16 | ((color >> 8 & 255) * alpha / 255) << 8 | (color & 255) * alpha / 255;
    }

    private void MoveLayerPlayhead(CompositorLayer target, Size size, double scale)
    {
        double pixelsPerFrame = size.Width * scale / viewLength;
        double last = PixelSize(size.Width, scale) - Math.Round(LineWidth * scale);
        var steps = motion.Steps.Select(s =>
        {
            double x = (s.Frame - viewStart) * pixelsPerFrame;
            if (s.Rate == 0 && x > last && x <= last + 2 * scale)
                x = last; // fine del brano: la linea sta sull'ultimo pixel, non oltre il bordo
            return (s.Time, x, s.Rate * pixelsPerFrame);
        }).ToList();
        target.SetPlayhead(ColorOf(PlayheadBrush), motion.Origin, steps, motion.End);
        target.Commit();
    }

    // ================================================================ riserva con WPF

    /// <summary>Senza compositore la barra si sposta a ogni fotogramma che WPF riesce a disegnare.</summary>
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

    private void OnFrame(object? sender, EventArgs e) => UpdatePlayhead();

    private void ClearWpfWave()
    {
        playedWave.RenderOpen().Close();
        unplayedWave.RenderOpen().Close();
        playhead.RenderOpen().Close();
        waveTarget = default;
    }

    /// <summary>Sposta la barra di riproduzione e il confine tra forma d'onda verde e bianca (economico: nessun ridisegno).</summary>
    private void UpdatePlayhead()
    {
        var size = RenderSize;
        if (timeline is null || size.Width < 1 || size.Height < 1)
            return;

        FollowFrames(layer is null && motion.IsMoving);
        if (layer is not null)
        {
            // Prima del primo disegno (o dopo un errore) il livello è vuoto: ci pensa OnRender.
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            if (waveTarget == (layer, scale))
                WithLayer(l => MoveLayerPlayhead(l, size, scale));
            return;
        }

        double x = FrameToX(PlayFrame);
        double lineX = SnapLineX(x, size);
        ((RectangleGeometry)playedHost.Clip).Rect = new Rect(0, 0, Math.Clamp(lineX, 0, size.Width), size.Height);
        ((RectangleGeometry)unplayedHost.Clip).Rect = new Rect(Math.Clamp(lineX, 0, size.Width), 0, Math.Max(0, size.Width - lineX), size.Height);
        ((TranslateTransform)playhead.Transform).X = lineX;
        playhead.Opacity = x >= -0.5 && x <= size.Width + 0.5 ? 1 : 0;
    }

    /// <summary>Linee larghe un pixel vero dello schermo (con lo zoom di Windows al 125% non diventano sfocate).</summary>
    private double LineWidth
    {
        get
        {
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            return Math.Max(1, Math.Round(scale)) / scale;
        }
    }

    /// <summary>Bordo sinistro della linea in x, allineato ai pixel dello schermo e sempre dentro il controllo.</summary>
    private double SnapLineX(double x, Size size)
    {
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        return Math.Clamp(Math.Floor(x * scale) / scale, 0, Math.Max(0, size.Width - LineWidth));
    }

    private static Geometry LinesClip(Size size) =>
        Rounded(new Rect(0, MarkerStrip, size.Width, Math.Max(1, size.Height - MarkerStrip)), CornerRadius, CornerRadius);

    /// <summary>Ridisegna i due livelli della forma d'onda; restano in cache (alla risoluzione dello schermo) finché non cambia.</summary>
    private void RenderWave(Geometry wave, Size size, double scale)
    {
        if (layer is not null)
        {
            ClearWpfWave();
            WithLayer(l =>
            {
                RenderLayerWave(l, wave, size, scale);
                waveTarget = (l, scale);
            });
            return;
        }

        waveTarget = (null, scale);
        foreach (var (visual, brush) in new[] { (playedWave, PlayedBrush), (unplayedWave, WaveBrush) })
        {
            using (var wdc = visual.RenderOpen())
                wdc.DrawGeometry(brush, null, wave);

            if (visual.CacheMode is not BitmapCache { RenderAtScale: var current } || current != scale)
                visual.CacheMode = new BitmapCache(scale) { SnapsToDevicePixels = true };
        }
    }

    /// <summary>Le linee sopra la forma d'onda (con il compositore ci pensa lui).</summary>
    private void DrawOverlay(DrawingContext dc, Size size)
    {
        if (layer is not null)
            return;

        // Cursore e bordi della selezione (ambra) e barra di riproduzione (azzurra): 1 pixel, sopra la forma d'onda,
        // in colori che non compaiono altrove (forma d'onda bianca/verde, divisioni rosa).
        // Restano dentro la cornice arrotondata delle clip: niente linee nella fascia dei triangoli
        // né fuori dagli angoli, e a fine brano la linea sta sull'ultimo pixel invece che oltre il bordo.
        // (La barra di riproduzione è nel suo livello, sopra a queste.)
        dc.PushClip(LinesClip(size));
        foreach (var (frame, brush) in CursorLines())
            DrawFrameLine(dc, brush, frame, size);
        dc.Pop();
    }

    private void DrawSplits(DrawingContext dc, TimelineLayout layout, Size size)
    {
        // Punti di divisione tra clip attaccate: sopra a tutto (anche al cursore), così si vedono sempre.
        for (int i = 1; i < layout.Clips.Length; i++)
        {
            if (!IsSplit(layout, i - 1))
                continue; // tra clip separate da silenzio il confine si vede già
            double x = FrameToX(layout.Clips[i].Position);
            if (x < -6 || x > size.Width + 6)
                continue;
            if (layer is null)
                DrawFrameLine(dc, SplitBrush, layout.Clips[i].Position, size); // sottile come il cursore
            dc.DrawGeometry(SplitBrush, null, SplitMarker(SnapLineX(x, size) + LineWidth / 2));
        }
    }

    /// <summary>Linea verticale su un frame, solo se è nella parte visibile.</summary>
    private void DrawFrameLine(DrawingContext dc, Brush brush, long frame, Size size)
    {
        double x = FrameToX(frame);
        if (x >= -0.5 && x <= size.Width + 0.5)
            DrawVerticalLine(dc, brush, x, size);
    }

    /// <summary>Linea verticale di 1 pixel, dall'alto delle clip in giù, sempre dentro il controllo.</summary>
    private void DrawVerticalLine(DrawingContext dc, Brush brush, double x, Size size) =>
        dc.DrawRectangle(brush, null, new Rect(SnapLineX(x, size), MarkerStrip, LineWidth, Math.Max(0, size.Height - MarkerStrip)));

    /// <summary>Rettangolo con gli angoli arrotondati: raggio <paramref name="top"/> in alto e <paramref name="bottom"/> in basso (0 = spigolo).</summary>
    private static Geometry Rounded(Rect r, double top, double bottom)
    {
        top = Math.Min(top, Math.Min(r.Width / 2, r.Height / 2));
        bottom = Math.Min(bottom, Math.Min(r.Width / 2, r.Height / 2));
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(r.Left, r.Bottom - bottom), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(r.Left, r.Top + top), true, false);
            if (top > 0)
                ctx.ArcTo(new Point(r.Left + top, r.Top), new Size(top, top), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(r.Right - top, r.Top), true, false);
            if (top > 0)
                ctx.ArcTo(new Point(r.Right, r.Top + top), new Size(top, top), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(r.Right, r.Bottom - bottom), true, false);
            if (bottom > 0)
                ctx.ArcTo(new Point(r.Right - bottom, r.Bottom), new Size(bottom, bottom), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(r.Left + bottom, r.Bottom), true, false);
            if (bottom > 0)
                ctx.ArcTo(new Point(r.Left, r.Bottom - bottom), new Size(bottom, bottom), 0, false, SweepDirection.Clockwise, true, false);
        }

        geometry.Freeze();
        return geometry;
    }
    /// <summary>
    /// Per ogni clip visibile e ogni colonna di pixel prende min/max dei frame che vi ricadono
    /// e costruisce un poligono pieno per riquadro (uno solo, o uno per canale).
    /// </summary>
    private StreamGeometry BuildGeometry(TimelineLayout layout, Size size)
    {
        var result = new StreamGeometry();
        int width = Math.Max(1, (int)size.Width);
        int channels = Math.Clamp(timeline!.Channels, 1, 2);
        int lanes = separateChannels ? channels : 1;
        double top = HeaderBottom + 2;
        double laneHeight = Math.Max(1, size.Height - top - 2) / lanes;

        using (var ctx = result.Open())
        {
            foreach (var clip in layout.Clips)
            {
                double x1 = FrameToX(clip.Position), x2 = FrameToX(clip.End);
                if (x2 <= 0 || x1 >= width)
                    continue;

                int col1 = (int)Math.Max(0, Math.Floor(x1));
                int col2 = (int)Math.Min(width, Math.Ceiling(x2));
                if (col2 <= col1)
                    col2 = Math.Min(width, col1 + 1);
                int columns = col2 - col1;
                if (columns <= 0)
                    continue;

                var upper = new Point[columns];
                var lower = new Point[columns];
                for (int lane = 0; lane < lanes; lane++)
                {
                    double mid = top + laneHeight * (lane + 0.5);
                    double half = laneHeight * 0.45;

                    for (int k = 0; k < columns; k++)
                    {
                        int col = col1 + k;
                        long a = viewStart + (long)((double)col * viewLength / width);
                        long b = viewStart + (long)((double)(col + 1) * viewLength / width);
                        a = Math.Clamp(a, clip.Position, clip.End - 1);
                        b = Math.Clamp(b, a + 1, clip.End);

                        float lo = 0, hi = 0;
                        if (separateChannels)
                        {
                            clip.AccumulateRange(lane, a - clip.Position, b - clip.Position, ref lo, ref hi);
                        }
                        else
                        {
                            for (int ch = 0; ch < channels; ch++)
                                clip.AccumulateRange(ch, a - clip.Position, b - clip.Position, ref lo, ref hi);
                        }

                        double yTop = mid - hi * half;
                        double yBottom = mid - lo * half;
                        if (yBottom - yTop < 1)
                        {
                            double c = (yTop + yBottom) / 2;
                            yTop = c - 0.5;
                            yBottom = c + 0.5;
                        }

                        upper[k] = new Point(col + 0.5, yTop);
                        lower[columns - 1 - k] = new Point(col + 0.5, yBottom);
                    }

                    ctx.BeginFigure(upper[0], isFilled: true, isClosed: true);
                    ctx.PolyLineTo(upper, isStroked: false, isSmoothJoin: false);
                    ctx.PolyLineTo(lower, isStroked: false, isSmoothJoin: false);
                }
            }
        }

        result.Freeze();
        return result;
    }

    private static Geometry SplitMarker(double x)
    {
        var marker = new StreamGeometry();
        using (var ctx = marker.Open())
        {
            // Nella fascia sopra la barra delle clip, con la punta che tocca la barra.
            ctx.BeginFigure(new Point(x - 6.5, 0), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(x + 6.5, 0), isStroked: false, isSmoothJoin: false);
            ctx.LineTo(new Point(x, MarkerStrip), isStroked: false, isSmoothJoin: false);
        }

        marker.Freeze();
        return marker;
    }

    /// <summary>Etichetta nella barra della clip: testo lungo se c'è spazio, altrimenti solo il numero.</summary>
    private static void DrawClipLabel(DrawingContext dc, Rect header, string full, string shortText, double pixelsPerDip)
    {
        foreach (string text in new[] { full, shortText })
        {
            var formatted = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, LabelFont, 10, LabelBrush, pixelsPerDip);
            if (formatted.Width + 14 > header.Width)
                continue;
            dc.PushClip(new RectangleGeometry(header));
            dc.DrawText(formatted, new Point(header.X + 7, header.Y + (HeaderHeight - formatted.Height) / 2));
            dc.Pop();
            return;
        }
    }

    private string FormatLength(long frames)
    {
        var t = TimeSpan.FromSeconds(frames / (double)Math.Max(1, timeline?.SampleRate ?? 1));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss\.fff") : t.ToString(@"m\:ss\.fff");
    }

    private Rect SpanRect(long a, long b, Size size)
    {
        double x1 = Math.Clamp(FrameToX(a), 0, size.Width);
        double x2 = Math.Clamp(FrameToX(b), 0, size.Width);
        return new Rect(x1, 0, Math.Max(1, x2 - x1), size.Height);
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        InvalidateVisual();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        InvalidateVisual();
    }

    // ================================================================ vista e coordinate

    private void UpdateView()
    {
        if (IsClipDrag || drag == DragMode.Pan)
            return; // la vista resta ferma mentre si trascina

        long total = Math.Max(1, FrameCount);
        if (fit)
        {
            viewStart = 0;
            viewLength = total;
            return;
        }

        viewLength = Math.Clamp(viewLength, Math.Min(MinViewLength, total), total);
        ClampView();
    }

    private void ClampView() => viewStart = Math.Clamp(viewStart, 0, Math.Max(0, FrameCount - viewLength));

    internal double FrameToX(long frame) => (frame - viewStart) * ActualWidth / viewLength;

    private long XToFrameRaw(double x) => viewStart + (long)(x / Math.Max(1, ActualWidth) * viewLength);

    private long XToFrame(double x) => Math.Clamp(XToFrameRaw(x), 0, FrameCount);

    /// <summary>La clip <paramref name="left"/> e la successiva sono attaccate (tra loro c'è un punto di divisione)?</summary>
    private static bool IsSplit(TimelineLayout layout, int left) =>
        left >= 0 && left + 1 < layout.Clips.Length && layout.Clips[left].End == layout.Clips[left + 1].Position;

    /// <summary>
    /// Riga di una divisione sotto il mouse: dice quale clip si ridimensiona, secondo il lato della riga disegnata
    /// su cui sta il puntatore. Null se lì non ce n'è, o se la clip da quel lato è troppo stretta per prenderne il bordo.
    /// </summary>
    private (DragMode Mode, int Clip)? SplitEdgeAt(TimelineLayout layout, Point p)
    {
        for (int i = 0; i + 1 < layout.Clips.Length; i++)
        {
            if (!IsSplit(layout, i))
                continue;
            double fromLine = p.X - (SnapLineX(FrameToX(layout.Clips[i].End), RenderSize) + LineWidth / 2);
            if (Math.Abs(fromLine) > EdgeGrip + 0.5)
                continue;
            int side = fromLine > 0 ? i + 1 : i;
            if (IsWide(layout.Clips[side]))
                return (fromLine > 0 ? DragMode.TrimStart : DragMode.TrimEnd, side);
        }

        return null;
    }

    /// <summary>Abbastanza larga sullo schermo da distinguere i bordi dal centro.</summary>
    private bool IsWide(Clip clip) => FrameToX(clip.End) - FrameToX(clip.Position) > EdgeGrip * 3;

    /// <summary>Cosa c'è sotto il mouse: bordo di una clip, la sua barra, o niente.</summary>
    private (DragMode Mode, int Clip) HitTest(Point p)
    {
        if (CurrentLayout is not { } layout)
            return (DragMode.None, -1);

        // Il triangolo di un punto di divisione (clip attaccate): si trascina per spostare il punto.
        if (p.Y <= MarkerStrip + 2)
        {
            for (int i = 1; i < layout.Clips.Length; i++)
            {
                if (IsSplit(layout, i - 1) && Math.Abs(p.X - FrameToX(layout.Clips[i].Position)) <= 8)
                    return (DragMode.MoveSplit, i - 1);
            }
        }

        if (SplitEdgeAt(layout, p) is { } splitEdge)
            return splitEdge;

        for (int i = 0; i < layout.Clips.Length; i++)
        {
            var clip = layout.Clips[i];
            double x1 = FrameToX(clip.Position), x2 = FrameToX(clip.End);
            if (p.X < x1 - 0.5 || p.X > x2 + 0.5)
                continue;

            bool wide = IsWide(clip);
            if (wide && x2 - p.X <= EdgeGrip)
                return (DragMode.TrimEnd, i);
            if (wide && p.X - x1 <= EdgeGrip)
                return (DragMode.TrimStart, i);
            if (p.Y > MarkerStrip && p.Y <= HeaderBottom)
                return (DragMode.MoveClip, i);
        }

        return (DragMode.None, -1);
    }

    /// <summary>
    /// Bordo della selezione sotto il mouse (true = inizio, false = fine), o null. Sulla forma d'onda vince sui bordi
    /// delle clip, che spesso coincidono (click sulla barra = clip selezionata) e si afferrano comunque dalla barra in alto.
    /// Non sulla riga di una divisione, che copre quella gialla: lì si ridimensionano le clip.
    /// </summary>
    private bool? SelectionEdgeAt(Point p, DragMode clipHit)
    {
        if (!HasSelection || (p.Y <= HeaderBottom && clipHit != DragMode.None))
            return null;
        if (CurrentLayout is { } layout && SplitEdgeAt(layout, p) is not null)
            return null;

        double x1 = FrameToX(selStart), x2 = FrameToX(selEnd);
        double inside = Math.Min(EdgeGrip, (x2 - x1) / 4); // selezione stretta: al centro resta posto per spostarla
        if (p.X >= x1 - EdgeGrip && p.X <= x1 + inside)
            return true;
        if (p.X >= x2 - inside && p.X <= x2 + EdgeGrip)
            return false;
        return null;
    }

    // ================================================================ mouse

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (timeline is null)
            return;

        Focus();
        UpdateView();
        var p = e.GetPosition(this);
        downX = p.X;
        downFrame = XToFrame(p.X);
        dragged = false;
        preview = null;

        if (handTool)
        {
            drag = DragMode.Pan;
            panStartView = viewStart;
            if (fit)
                fit = false;
            Cursor = Cursors.ScrollWE;
            CaptureMouse();
            e.Handled = true;
            return;
        }

        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var (hit, index) = HitTest(p);
        var layout = timeline.Layout;

        if (!shift && SelectionEdgeAt(p, hit) is { } atStart)
        {
            drag = DragMode.ResizeSelection;
            anchor = atStart ? selEnd : selStart; // l'altro bordo resta fermo
            downFrame = atStart ? selStart : selEnd;
            grabOffset = XToFrameRaw(p.X) - downFrame;
        }
        else if (hit != DragMode.None)
        {
            var clip = layout.Clips[index];
            if (hit == DragMode.MoveClip && e.ClickCount == 2)
            {
                SetSelection(clip.Position, clip.End); // doppio click sulla barra: seleziona la clip
                return;
            }

            drag = hit;
            dragClip = index;
            dragBase = layout;
            grabOffset = XToFrameRaw(p.X) - (hit is DragMode.TrimEnd or DragMode.MoveSplit ? clip.End : clip.Position);
        }
        else if (!shift && HasSelection && downFrame >= selStart && downFrame <= selEnd)
        {
            drag = DragMode.MoveSelection; // se non si trascina, è un click come gli altri: la selezione sparisce
            moveOffset = downFrame - selStart;
        }
        else if (shift)
        {
            drag = DragMode.Select;
            dragged = true;
            anchor = cursorFrame;
            SetSelection(anchor, downFrame);
            cursorFrame = anchor;
        }
        else
        {
            drag = DragMode.Select;
            anchor = downFrame;
        }

        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (drag == DragMode.None || timeline is null)
        {
            UpdateHover(p);
            return;
        }

        if (!dragged && Math.Abs(p.X - downX) < DragThreshold)
            return;
        dragged = true;

        long raw = XToFrameRaw(p.X);
        switch (drag)
        {
            case DragMode.Pan:
                viewStart = panStartView - (long)((p.X - downX) / Math.Max(1, ActualWidth) * viewLength);
                ClampView();
                InvalidateVisual();
                break;
            case DragMode.Select:
                long frame = XToFrame(p.X);
                SetSelection(anchor, frame);
                cursorFrame = Math.Min(anchor, frame);
                break;
            case DragMode.ResizeSelection:
                SetSelection(anchor, raw - grabOffset); // oltre l'altro bordo la selezione si rovescia
                break;
            case DragMode.MoveSelection:
                // Si sposta solo la selezione (stessa lunghezza), non l'audio.
                long length = selEnd - selStart;
                long start = Math.Clamp(XToFrame(p.X) - moveOffset, 0, Math.Max(0, FrameCount - length));
                selStart = start;
                selEnd = start + length;
                cursorFrame = selStart;
                InvalidateVisual();
                break;
            case DragMode.MoveClip:
                preview = dragBase!.MoveClip(dragClip, raw - grabOffset).Layout;
                InvalidateVisual();
                break;
            case DragMode.TrimStart:
                preview = dragBase!.TrimClip(dragClip, ClipEdge.Start, raw - grabOffset).Layout;
                InvalidateVisual();
                break;
            case DragMode.TrimEnd:
                preview = dragBase!.TrimClip(dragClip, ClipEdge.End, raw - grabOffset).Layout;
                InvalidateVisual();
                break;
            case DragMode.MoveSplit:
                preview = dragBase!.MoveSplit(dragClip, raw - grabOffset).Layout;
                InvalidateVisual();
                break;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (drag == DragMode.None)
            return;

        var mode = drag;
        var result = preview;
        var basedOn = dragBase;
        drag = DragMode.None;
        preview = null;
        dragBase = null;
        ReleaseMouseCapture();

        if (mode == DragMode.Pan)
        {
            Cursor = handTool ? Cursors.Hand : null;
            InvalidateVisual();
            return;
        }

        if (!dragged)
        {
            if (mode == DragMode.MoveClip && basedOn is not null)
            {
                var clip = basedOn.Clips[dragClip]; // click sulla barra: seleziona la clip
                SetSelection(clip.Position, clip.End);
            }
            else
            {
                // Click: il cursore va qui e la selezione sparisce, anche cliccandoci dentro (per spostarla si trascina).
                ClearSelection();
                CursorFrame = downFrame;
                SeekRequested?.Invoke(downFrame);
            }
        }
        else if (mode is DragMode.MoveClip or DragMode.TrimStart or DragMode.TrimEnd or DragMode.MoveSplit
                 && basedOn is not null && result is not null && result != basedOn)
        {
            ClearSelection();
            ClipEditRequested?.Invoke(basedOn, result);
        }

        UpdateHover(e.GetPosition(this));
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (hoverClip != -1)
        {
            hoverClip = -1;
            InvalidateVisual();
        }
    }

    private void UpdateHover(Point p)
    {
        if (handTool)
        {
            Cursor = Cursors.Hand;
            return;
        }

        var (hit, index) = HitTest(p);
        long frame = XToFrame(p.X);
        Cursor = hit switch
        {
            _ when SelectionEdgeAt(p, hit) is not null => Cursors.SizeWE,
            // Su una divisione la freccia indica il troncone che si ridimensiona.
            DragMode.TrimStart when IsSplit(CurrentLayout!, index - 1) => SideCursors.Right,
            DragMode.TrimEnd when IsSplit(CurrentLayout!, index) => SideCursors.Left,
            DragMode.TrimStart or DragMode.TrimEnd or DragMode.MoveSplit => Cursors.SizeWE,
            DragMode.MoveClip => Cursors.SizeAll,
            _ when HasSelection && frame >= selStart && frame <= selEnd => Cursors.ScrollWE,
            _ => Cursors.IBeam,
        };

        // Si accende la barra della clip che si sta per spostare o ridimensionare: sulla riga di una divisione dice quale.
        bool onSelectionEdge = SelectionEdgeAt(p, hit) is not null;
        int hover = !onSelectionEdge && hit is (DragMode.MoveClip or DragMode.TrimStart or DragMode.TrimEnd) ? index : -1;
        if (hover != hoverClip)
        {
            hoverClip = hover;
            InvalidateVisual();
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (timeline is null || FrameCount == 0 || drag != DragMode.None)
            return;

        UpdateView();
        double x = e.GetPosition(this).X;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            ZoomAround(XToFrame(x), x / Math.Max(1, ActualWidth), e.Delta > 0 ? 0.8 : 1.25);
        }
        else
        {
            viewStart -= Math.Sign(e.Delta) * viewLength / 10;
            ClampView();
            InvalidateVisual();
        }

        e.Handled = true;
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
