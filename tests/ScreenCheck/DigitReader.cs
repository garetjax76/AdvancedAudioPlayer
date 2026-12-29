using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CdWave.Player;

namespace ScreenCheck;

/// <summary>Legge dallo schermo secondi e millesimi ("m:SS.mmm"), confrontandoli con le cifre imparate a barra ferma.</summary>
internal sealed class DigitReader
{
    private static readonly int[] Places = [2, 3, 5, 6, 7]; // posizione delle cifre in "0:00.000"

    private readonly Int32Rect area;
    private readonly int cellWidth;
    private readonly int[] cells;
    private readonly List<byte[]>[] known;

    private DigitReader(Int32Rect area, int cellWidth, int[] cells)
    {
        this.area = area;
        this.cellWidth = cellWidth;
        this.cells = cells;
        known = Places.Select(_ => new List<byte[]>()).ToArray();
    }

    /// <summary>Null se quello che si vede non è il tempo (schermo spento, altra finestra sopra).</summary>
    public static async Task<DigitReader?> LearnAsync(MainWindow window)
    {
        var text = window.TimeText;
        double scale = VisualTreeHelper.GetDpi(text).DpiScaleX;
        var ruler = new TextBlock { FontFamily = new FontFamily("Consolas"), FontSize = 16, Text = "0000000000" };
        ruler.Measure(new Size(1000, 100));
        double advance = ruler.DesiredSize.Width / 10 * scale;
        var origin = text.PointToScreen(new Point());
        var area = new Int32Rect((int)origin.X, (int)origin.Y, (int)Math.Ceiling(advance * 8) + 2, (int)(text.ActualHeight * scale));
        var reader = new DigitReader(area, (int)advance, Places.Select(p => (int)Math.Round(p * advance)).ToArray());

        for (int digit = 0; digit < 10; digit++) // 0:00.000, 0:11.111 … 0:55.555, 0:06.666 …
        {
            window.MovePlayheadTo((long)Math.Ceiling((digit % 6 * 10 + digit * 1.111 + 0.0001) * 44100));
            await Task.Delay(80);
            byte[] image = await ScreenReader.OnceAsync(area);
            for (int place = 0; place < Places.Length; place++)
            {
                if (place > 0 || digit < 6)
                    reader.known[place].Add(reader.Cell(image, place));
            }
        }

        var last = reader.known[^1];
        bool distinct = last.SelectMany((a, i) => last.Skip(i + 1).Select(b => Difference(a, b))).Min() > 200;
        return distinct ? reader : null;
    }

    /// <summary>Valori letti: millisecondi, senza i minuti.</summary>
    public unsafe ScreenReader Start() => new(area, (pixels, width, height) =>
    {
        var image = ScreenReader.Gray(pixels, width, height);
        double value = 0;
        for (int place = 0; place < Places.Length; place++)
        {
            var cell = Cell(image, place);
            value = value * 10 + Enumerable.Range(0, known[place].Count).MinBy(digit => Difference(cell, known[place][digit]));
        }

        return value;
    });

    private byte[] Cell(byte[] image, int place)
    {
        var cell = new byte[cellWidth * area.Height];
        for (int y = 0; y < area.Height; y++)
            Array.Copy(image, y * area.Width + cells[place], cell, y * cellWidth, cellWidth);
        return cell;
    }

    private static int Difference(byte[] a, byte[] b)
    {
        int sum = 0;
        for (int i = 0; i < a.Length; i++)
            sum += Math.Abs(a[i] - b[i]);
        return sum;
    }
}
