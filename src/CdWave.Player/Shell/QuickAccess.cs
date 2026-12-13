using System.IO;

namespace CdWave.Player.Shell;

/// <summary>Le cartelle di "Accesso rapido" (aggiunte e frequenti), lette dalla shell come fa Esplora risorse.</summary>
public static class QuickAccess
{
    private const string Namespace = "shell:::{679f85cb-0220-4080-b29b-5540cc05aab6}";

    /// <summary>
    /// Usa l'oggetto COM Shell.Application su un thread STA dedicato (lo richiede la shell);
    /// le cartelle irraggiungibili (es. di rete) vengono scartate.
    /// </summary>
    public static Task<List<string>> GetFoldersAsync()
    {
        var completion = new TaskCompletionSource<List<string>>();
        var thread = new Thread(() =>
        {
            var result = new List<string>();
            try
            {
                if (Type.GetTypeFromProgID("Shell.Application") is { } type)
                {
                    dynamic shell = Activator.CreateInstance(type)!;
                    object? folderObject = shell.NameSpace(Namespace);
                    if (folderObject is not null)
                    {
                        dynamic folder = folderObject;
                        dynamic items = folder.Items();
                        int count = items.Count;
                        for (int i = 0; i < count; i++)
                        {
                            try
                            {
                                dynamic item = items.Item(i);
                                if (!(bool)item.IsFolder)
                                    continue;
                                string path = item.Path;
                                if (Path.IsPathFullyQualified(path) && Directory.Exists(path))
                                    result.Add(path);
                            }
                            catch (Exception)
                            {
                                // elemento non leggibile: salta
                            }
                        }
                    }
                }
            }
            catch (Exception)
            {
                // shell non disponibile: Accesso rapido resta vuoto
            }

            completion.TrySetResult(result);
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return completion.Task;
    }
}
