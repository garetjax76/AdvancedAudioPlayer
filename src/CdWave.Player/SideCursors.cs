using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CdWave.Player;

/// <summary>
/// Puntatori con una freccia sola, per la riga di una divisione: la freccia dice quale dei due tronconi si ridimensiona.
/// Windows ha solo la freccia doppia, quindi si disegnano qui (in più dimensioni, per gli schermi ad alta densità).
/// </summary>
internal static class SideCursors
{
    private static readonly int[] Sizes = [32, 48, 64, 96];

    public static Cursor Left { get; } = Create(-1);

    public static Cursor Right { get; } = Create(+1);

    private static Cursor Create(int direction)
    {
        try
        {
            return new Cursor(BuildCur(direction), scaleWithDpi: true);
        }
        catch (Exception)
        {
            return Cursors.SizeWE; // puntatore non creato: resta la freccia doppia
        }
    }

    /// <summary>File .cur in memoria: un'immagine a 32 bit per dimensione, con il punto attivo al centro (la base della freccia).</summary>
    private static MemoryStream BuildCur(int direction)
    {
        var images = Sizes.Select(size => Dib(Draw(direction, size), size)).ToArray();
        var stream = new MemoryStream();
        var writer = new BinaryWriter(stream);
        writer.Write((ushort)0);
        writer.Write((ushort)2); // cursore
        writer.Write((ushort)images.Length);
        int offset = 6 + 16 * images.Length;
        for (int i = 0; i < images.Length; i++)
        {
            writer.Write((byte)Sizes[i]);
            writer.Write((byte)Sizes[i]);
            writer.Write((ushort)0);
            writer.Write((ushort)(Sizes[i] / 2));
            writer.Write((ushort)(Sizes[i] / 2));
            writer.Write(images[i].Length);
            writer.Write(offset);
            offset += images[i].Length;
        }

        foreach (byte[] image in images)
            writer.Write(image);
        writer.Flush();
        stream.Position = 0;
        return stream;
    }

    /// <summary>Freccia bianca con il contorno nero, come quelle di Windows. Pixel BGRA dall'alto in basso.</summary>
    private static byte[] Draw(int direction, int size)
    {
        Point At(double x, double y) => new(16 + direction * x, 16 + y);

        var arrow = new StreamGeometry();
        using (var ctx = arrow.Open())
        {
            ctx.BeginFigure(At(0, -1.5), isFilled: true, isClosed: true);
            ctx.PolyLineTo([At(6, -1.5), At(6, -5.5), At(12, 0), At(6, 5.5), At(6, 1.5), At(0, 1.5)], isStroked: true, isSmoothJoin: false);
        }

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(size / 32.0, size / 32.0));
            dc.DrawGeometry(Brushes.White, new Pen(Brushes.Black, 1), arrow);
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var pixels = new byte[size * size * 4];
        new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, size * 4, 0);
        return pixels;
    }

    /// <summary>Bitmap come la vogliono i file .cur: righe dal basso in alto, seguite dalla maschera (vuota: basta la trasparenza).</summary>
    private static byte[] Dib(byte[] pixels, int size)
    {
        var stream = new MemoryStream();
        var writer = new BinaryWriter(stream);
        writer.Write(40);
        writer.Write(size);
        writer.Write(size * 2); // immagine + maschera
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(new byte[24]);
        for (int y = size - 1; y >= 0; y--)
            writer.Write(pixels, y * size * 4, size * 4);
        writer.Write(new byte[(size + 31) / 32 * 4 * size]);
        writer.Flush();
        return stream.ToArray();
    }
}
