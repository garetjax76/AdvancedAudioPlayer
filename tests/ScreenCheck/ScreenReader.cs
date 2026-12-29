using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;

namespace ScreenCheck;

/// <summary>Una lettura: quando (<see cref="Stopwatch.GetTimestamp"/>) e cosa si vedeva (NaN = niente di riconoscibile).</summary>
public readonly record struct Reading(long Time, double Value);

/// <summary>
/// Legge un pezzo di schermo a ogni fotogramma, da un thread suo. Conta quello che si vede davvero: WPF può dichiarare 60
/// fotogrammi al secondo e portarne sullo schermo la metà.
/// </summary>
public sealed class ScreenReader
{
    /// <summary>Trasforma i pixel (BGRA, righe dall'alto) in un numero.</summary>
    public unsafe delegate double Decoder(byte* pixels, int width, int height);

    private readonly List<Reading> readings = new();
    private readonly Thread thread;
    private volatile bool stop;

    public ScreenReader(Int32Rect area, Decoder decode)
    {
        thread = new Thread(() => Run(area, decode)) { IsBackground = true, Priority = ThreadPriority.Highest };
        thread.Start();
    }

    public List<Reading> Stop()
    {
        stop = true;
        thread.Join();
        return readings;
    }

    /// <summary>Una sola immagine (in grigio), dopo che lo schermo si è aggiornato.</summary>
    public static async Task<byte[]> OnceAsync(Int32Rect area)
    {
        byte[] last = [];
        var reader = StartGray(area, image => last = image);
        await Task.Delay(60);
        reader.Stop();
        return last;
    }

    private static unsafe ScreenReader StartGray(Int32Rect area, Action<byte[]> show) => new(area, (pixels, width, height) =>
    {
        show(Gray(pixels, width, height));
        return 0;
    });

    /// <summary>La barra di riproduzione (azzurra, #38C8FF): il suo centro in pixel, su una riga dove non c'è altro di azzurro.</summary>
    public static unsafe double FindPlayhead(byte* pixels, int width, int height)
    {
        double weight = 0, sum = 0;
        for (int i = 0; i < width; i++)
        {
            int blue = pixels[i * 4], green = pixels[i * 4 + 1], red = pixels[i * 4 + 2];
            int strength = blue - red - 60;
            if (strength > 0 && green > red + 30)
            {
                weight += strength;
                sum += strength * i;
            }
        }

        return weight > 40 ? sum / weight : double.NaN;
    }

    public static unsafe byte[] Gray(byte* pixels, int width, int height)
    {
        var gray = new byte[width * height];
        for (int i = 0; i < gray.Length; i++)
            gray[i] = (byte)((pixels[i * 4] + 2 * pixels[i * 4 + 1] + pixels[i * 4 + 2]) / 4);
        return gray;
    }

    private unsafe void Run(Int32Rect area, Decoder decode)
    {
        IntPtr screen = GetDC(0), memory = CreateCompatibleDC(screen);
        var info = new BitmapInfo { Size = 40, Width = area.Width, Height = -area.Height, Planes = 1, BitCount = 32 };
        IntPtr bitmap = CreateDIBSection(memory, ref info, 0, out var bits, 0, 0);
        SelectObject(memory, bitmap);
        while (!stop)
        {
            // La copia dallo schermo aspetta la composizione: il ciclo va da solo al ritmo dei fotogrammi.
            BitBlt(memory, 0, 0, area.Width, area.Height, screen, area.X, area.Y, 0x00CC0020);
            GdiFlush();
            long time = Stopwatch.GetTimestamp();
            readings.Add(new Reading(time, decode((byte*)bits, area.Width, area.Height)));
        }

        DeleteDC(memory);
        DeleteObject(bitmap);
        ReleaseDC(0, screen);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, ImageSize, XPixels, YPixels, Used, Important;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr target, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, uint operation);

    [DllImport("gdi32.dll")]
    private static extern bool GdiFlush();

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr item);
}
