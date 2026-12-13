// IconGen: disegna l'icona di AAP (orso polare con grandi cuffie verdi) e crea il file .ico.
//   dotnet run --project tools/IconGen -- <file.ico> [anteprima.png]
// Il disegno è vettoriale (coordinate su una tela 256×256) e viene reso a tutte le dimensioni di Windows.

using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class Program
{
    private static readonly int[] Sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256];

    [STAThread]
    private static int Main(string[] args)
    {
        string icoPath = args.Length > 0 ? args[0] : "aap.ico";
        string? previewPath = args.Length > 1 ? args[1] : null;

        var pngs = Sizes.Select(size => (size, png: EncodePng(Render(size)))).ToList();
        WriteIco(icoPath, pngs);
        Console.WriteLine($"Icona scritta: {Path.GetFullPath(icoPath)} ({pngs.Count} dimensioni)");

        if (previewPath is not null)
        {
            File.WriteAllBytes(previewPath, EncodePng(RenderPreview()));
            Console.WriteLine($"Anteprima: {Path.GetFullPath(previewPath)}");
        }

        return 0;
    }

    // ------------------------------------------------------------------ disegno (tela 256×256)

    private static void Draw(DrawingContext dc)
    {
        var white = Brush("#FFFFFF");
        var outline = new Pen(Brush("#8A99A8"), 5); // senza sfondo il contorno deve reggere anche su fondi chiari
        var green = Brush("#2ECC71");
        var greenDark = Brush("#1E8E4E");
        var greenLight = Brush("#7DEBA8");

        // Niente sfondo: solo l'orso con le cuffie, su trasparente.

        // Archetto delle cuffie (dietro la testa)
        var bandPen = new Pen(green, 17) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawGeometry(null, bandPen, Arc(new Point(128, 124), 90, 196, 344));
        dc.DrawGeometry(null, new Pen(greenLight, 4.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
            Arc(new Point(128, 124), 95, 222, 318));

        // Orecchie
        foreach (double x in new[] { 80.0, 176.0 })
        {
            dc.DrawEllipse(white, outline, new Point(x, 78), 26, 26);
            dc.DrawEllipse(Brush("#DCE4EC"), null, new Point(x, 80), 13, 13);
        }

        // Testa
        dc.DrawEllipse(white, outline, new Point(128, 146), 80, 74);

        // Muso, naso, bocca
        dc.DrawEllipse(Brush("#EEF2F5"), null, new Point(128, 174), 38, 28);
        var nose = Geometry.Parse("M 114,160 Q 128,152 142,160 Q 142,172 128,176 Q 114,172 114,160 Z");
        dc.DrawGeometry(Brush("#1B1B1F"), null, nose);
        dc.DrawEllipse(Brush("#6B6B75"), null, new Point(123, 161), 4, 2.5);
        var mouthPen = new Pen(Brush("#1B1B1F"), 3.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawGeometry(null, mouthPen, Geometry.Parse("M 128,176 L 128,184 M 128,184 Q 120,192 112,186 M 128,184 Q 136,192 144,186"));

        // Occhi
        foreach (double x in new[] { 101.0, 155.0 })
        {
            dc.DrawEllipse(Brush("#1B1B1F"), null, new Point(x, 136), 8.5, 9.5);
            dc.DrawEllipse(white, null, new Point(x + 2.5, 133), 2.8, 2.8);
        }

        // Padiglioni delle cuffie sui lati della testa, all'altezza degli occhi
        foreach (bool left in new[] { true, false })
        {
            double cx = left ? 52 : 204;
            var cup = new Rect(cx - 24, 92, 48, 68);
            dc.DrawRoundedRectangle(greenDark, null, new Rect(cup.X + (left ? 11 : -3), cup.Y + 5, 40, 58), 16, 16); // cuscinetto
            dc.DrawRoundedRectangle(green, new Pen(greenDark, 3.5), cup, 21, 21);
            dc.DrawRoundedRectangle(greenLight, null, new Rect(cup.X + 10, cup.Y + 10, 10, 30), 5, 5);       // riflesso
        }
    }

    private static Geometry Arc(Point center, double radius, double fromDegrees, double toDegrees)
    {
        Point At(double degrees)
        {
            double r = degrees * Math.PI / 180;
            return new Point(center.X + radius * Math.Cos(r), center.Y + radius * Math.Sin(r));
        }

        var figure = new PathFigure { StartPoint = At(fromDegrees), IsClosed = false };
        figure.Segments.Add(new ArcSegment(At(toDegrees), new Size(radius, radius), 0,
            isLargeArc: toDegrees - fromDegrees > 180, SweepDirection.Clockwise, isStroked: true));
        return new PathGeometry([figure]);
    }

    private static SolidColorBrush Brush(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }

    // ------------------------------------------------------------------ resa e file

    private static BitmapSource Render(int size)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(size / 256.0, size / 256.0));
            Draw(dc);
            dc.Pop();
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>Tutte le dimensioni affiancate, su fondo chiaro e scuro (per controllare la leggibilità).</summary>
    private static BitmapSource RenderPreview()
    {
        int width = Sizes.Sum() + Sizes.Length * 16 + 16, height = 2 * (256 + 32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brush("#F3F3F3"), null, new Rect(0, 0, width, height / 2));
            dc.DrawRectangle(Brush("#202020"), null, new Rect(0, height / 2, width, height / 2));
            foreach (int row in new[] { 0, 1 })
            {
                double x = 16;
                foreach (int size in Sizes)
                {
                    dc.DrawImage(Render(size), new Rect(x, row * (256 + 32) + 16 + (256 - size), size, size));
                    x += size + 16;
                }
            }
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }

    private static byte[] EncodePng(BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>File .ico con un'immagine PNG per dimensione (supportato da Windows Vista in poi).</summary>
    private static void WriteIco(string path, List<(int Size, byte[] Png)> images)
    {
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write((short)0);              // riservato
        writer.Write((short)1);              // tipo: icona
        writer.Write((short)images.Count);
        int offset = 6 + 16 * images.Count;
        foreach (var (size, png) in images)
        {
            writer.Write((byte)(size >= 256 ? 0 : size)); // 0 = 256
            writer.Write((byte)(size >= 256 ? 0 : size));
            writer.Write((byte)0);           // colori in palette
            writer.Write((byte)0);           // riservato
            writer.Write((short)1);          // piani
            writer.Write((short)32);         // bit per pixel
            writer.Write(png.Length);
            writer.Write(offset);
            offset += png.Length;
        }

        foreach (var (_, png) in images)
            writer.Write(png);
    }
}
