using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace CdWave.Player;

/// <summary>
/// Una sola finestra: se il programma è già aperto, un secondo avvio (CD inserito, doppio click
/// su un file) passa il percorso alla prima istanza tramite una named pipe e termina.
/// </summary>
internal static class SingleInstance
{
    private const string MutexName = @"Local\AAP.SingleInstance";
    private static readonly string PipeName = $"AAP.SingleInstance.{Process.GetCurrentProcess().SessionId}";

    private static Mutex? mutex;
    private static CancellationTokenSource? listening;

    public static bool TryBecomePrimary()
    {
        mutex = new Mutex(initiallyOwned: true, MutexName, out bool created);
        if (created)
            return true;
        mutex.Dispose();
        mutex = null;
        return false;
    }

    /// <summary>Manda il percorso (o niente: solo "vieni in primo piano") alla prima istanza.</summary>
    public static void SendToPrimary(string? argument)
    {
        try
        {
            // La prima istanza è in background: le permettiamo di portarsi in primo piano.
            AllowSetForegroundWindow(-1 /* ASFW_ANY */);
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(3000);
            using var writer = new StreamWriter(client);
            writer.WriteLine(argument ?? "");
        }
        catch (Exception)
        {
            // prima istanza bloccata o in chiusura: pazienza
        }
    }

    public static void Listen(Action<string?> onMessage)
    {
        listening = new CancellationTokenSource();
        var token = listening.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(token);
                    using var reader = new StreamReader(server);
                    string? line = await reader.ReadLineAsync(token);
                    onMessage(string.IsNullOrWhiteSpace(line) ? null : line);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception)
                {
                    await Task.Delay(200, CancellationToken.None); // client caduto a metà: si riparte
                }
            }
        });
    }

    public static void Stop()
    {
        listening?.Cancel();
        if (mutex is not null)
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
            mutex = null;
        }
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
