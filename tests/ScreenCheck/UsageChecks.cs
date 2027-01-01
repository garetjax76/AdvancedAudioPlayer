using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CdWave.Core.Cd;
using CdWave.Core.Localization;
using CdWave.Player;
using CdWave.Player.Browser;
using CdWave.Player.Shell;
using NAudio.Wave;

namespace ScreenCheck;

/// <summary>
/// Un giro d'uso nel programma vero: coda, playlist aperte da fuori, cartelle che cambiano, salvataggi, conversione, rip di un CD
/// (finto) e cambio di lingua. I pulsanti li preme l'accessibilità di Windows, anche nella finestra di sistema "Salva con nome".
/// </summary>
internal sealed class UsageChecks(MainWindow window, string? photos)
{
    /// <summary>Accanto al programma di prova: la cartella Temp è nascosta, e l'albero non la mostra.</summary>
    private readonly string music = Path.Combine(AppContext.BaseDirectory, $"musica-{Environment.ProcessId}");
    private MainWindow window = window;
    private int failed, done;

    public async Task<int> RunAsync()
    {
        try
        {
            return await RunAllAsync();
        }
        finally
        {
            Directory.Delete(music, recursive: true);
        }
    }

    private async Task<int> RunAllAsync()
    {
        window.player.Muted = true;
        foreach (var (name, run) in new (string, Func<Task>)[]
                 {
                     ("Brano in ascolto aggiunto alla coda", JoinsQueue),
                     ("Cartelle che cambiano", FoldersChange),
                     ("Playlist aperta da fuori", PlaylistFromOutside),
                     ("Salva con nome", SaveAs),
                     ("Conversione di gruppo", Convert),
                     ("Rip di un CD", Rip),
                     ("Cambio di lingua", Language),
                     ("Lingua da un file", LanguageFile),
                     ("Coda alla chiusura", ClosingForgetsQueue),
                 })
        {
            try
            {
                await run();
            }
            catch (Exception ex)
            {
                Report(name, false, $"interrotta: {ex.Message} {ex.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains(nameof(UsageChecks)))?.Trim()}");
                foreach (var dialog in Application.Current.Windows.OfType<Window>().Where(w => w is not MainWindow).ToList())
                    dialog.Close();
            }
        }

        Console.WriteLine(failed == 0 ? $"Uso: tutto bene, {done} prove su {done}." : $"Uso: NON VA, {failed} prove fallite su {done}.");
        return failed == 0 ? 0 : 1;
    }

    // ================================================================ prove

    private async Task JoinsQueue()
    {
        string folder = Songs("Coda", 3, seconds: 2);
        window.Browser.OpenPath(Path.Combine(folder, "Brano 1.wav"));
        await Until(() => window.player.IsPlaying);
        await Task.Delay(300);
        long before = window.player.PlayFrame;
        await window.Playlist.AddPathsAsync([folder]);
        await Until(() => window.Playlist.Current is not null);
        Report("Il brano in ascolto prende il suo posto nella coda", window.Playlist.Current?.Title == "Brano 1" && window.player.PlayFrame >= before,
            $"in evidenza {window.Playlist.Current?.Title}, l'ascolto continua");
        await Until(() => window.Playlist.Current?.Title != "Brano 1", 4000);
        Report("Alla fine parte il successivo", window.Playlist.Current?.Title == "Brano 2" && window.player.IsPlaying, $"suona {window.Playlist.Current?.Title}");

        window.Playlist.Items.Remove(window.Playlist.Current!);
        await Until(() => window.Playlist.Current is not null, 4000);
        Report("Tolto dalla coda mentre suona: poi si prosegue da lì", window.Playlist.Current?.Title == "Brano 3", $"suona {window.Playlist.Current?.Title}");
    }

    private async Task FoldersChange()
    {
        string folder = Songs("Coro", 3, seconds: 20);
        await window.Browser.RevealAsync(Path.Combine(folder, "Brano 2.wav")); // apre la cartella
        window.Playlist.Replace([]);
        await window.Playlist.AddPathsAsync([folder]);
        window.Playlist.PlayAll();
        await Until(() => window.player.IsPlaying);

        File.Copy(Path.Combine(folder, "Brano 1.wav"), Path.Combine(folder, "Nuovo.wav"));
        File.Delete(Path.Combine(folder, "Brano 3.wav"));
        var clock = Stopwatch.StartNew();
        await Until(() => Shown(folder).SequenceEqual(["Brano 1.wav", "Brano 2.wav", "Nuovo.wav"]), 5000);
        Report("File creati e cancellati fuori dal programma", Shown(folder).Contains("Nuovo.wav") && !Shown(folder).Contains("Brano 3.wav"),
            $"nell'albero dopo {clock.ElapsedMilliseconds} ms: {string.Join(", ", Shown(folder))}");

        string renamed = Path.Combine(music, "Coro nuovo");
        Directory.Move(folder, renamed); // riesce solo se AAP non tiene occupata la cartella
        clock.Restart();
        await Until(() => window.Playlist.Items[0].FilePath!.StartsWith(renamed + "\\") && Shown(renamed).Count == 3, 5000);
        Report("Cartella rinominata mentre suona", window.Playlist.Items[1].FilePath == Path.Combine(renamed, "Brano 2.wav")
                                                   && Shown(renamed).Count == 3 && Shown(folder).Count == 0 && window.player.IsPlaying,
            $"albero e coda la seguono dopo {clock.ElapsedMilliseconds} ms, l'ascolto continua");
        window.UnloadCurrent();
    }

    private async Task PlaylistFromOutside()
    {
        string folder = Songs("Da fuori", 2, seconds: 20);
        string list = Path.Combine(folder, "scaletta.m3u8");
        File.WriteAllText(list, "#EXTM3U\nX:\\altro pc\\Brano 2.wav\nBrano 1.wav\n");
        window.OpenArgument(list);
        await Until(() => window.player.IsPlaying && window.Playlist.Items.Count == 2);
        Report("Playlist aperta da fuori", window.Playlist.Items.Select(i => i.Title).SequenceEqual(["Brano 2", "Brano 1"]) && window.Playlist.Current == window.Playlist.Items[0],
            $"{window.Playlist.Items.Count} brani, suona {window.Playlist.Current?.Title} (scritta su un altro PC)");
    }

    private async Task SaveAs()
    {
        string folder = Songs("Salva", 1, seconds: 2), original = Path.Combine(folder, "Brano 1.wav");
        byte[] before = File.ReadAllBytes(original);
        window.UnloadCurrent();
        window.OpenArgument(original);
        await Until(() => window.player.IsPlaying);
        window.Pause();

        await Press(window, "toolbar.saveAs");
        var dialog = await SystemDialog();
        string proposed = await FileName(dialog);
        Report("«Salva con nome» propone il nome originale", proposed is "Brano 1" or "Brano 1.wav", $"«{proposed}»");
        await Press(dialog, id: "1");
        var question = await Dialog<ExistingFilesWindow>();
        Photo(question, "esiste-gia");
        await Press(question, id: "NumberButton");
        string numbered = Path.Combine(folder, "Brano 1 (1).wav");
        await Until(() => File.Exists(numbered), 5000);
        Report("File già esistente: con un numero", File.Exists(numbered) && File.ReadAllBytes(original).SequenceEqual(before), "salvato «Brano 1 (1).wav», l'originale è intatto");

        window.UnloadCurrent();
        window.OpenArgument(original);
        await Until(() => window.player.IsPlaying);
        window.Pause();
        window.timeline!.Delete(0, 44100);
        await Press(window, "toolbar.saveAs");
        dialog = await SystemDialog();
        await Press(dialog, id: "1");
        question = await Dialog<ExistingFilesWindow>();
        await Press(question, id: "OverwriteButton");
        await Until(() => new FileInfo(original).Length < before.Length * 0.6, 5000);
        using (var saved = new WaveFileReader(original))
            Report("File già esistente: sovrascrive l'originale aperto", Math.Abs(saved.TotalTime.TotalSeconds - 1) < 0.01, $"da 2 s a {saved.TotalTime.TotalSeconds:0.00} s");
        window.UnloadCurrent();
    }

    private async Task Convert()
    {
        string folder = Songs("Converti", 4, seconds: 2);
        ShellInfo.SetMusicTags(Path.Combine(folder, "Brano 1.wav"), new MusicTags("Alba", "Coro", null, null, null, null, null));
        window.Playlist.Replace([]);
        await window.Playlist.AddPathsAsync([folder]);

        async Task<SaveProgressWindow> Run(Func<ExistingFilesWindow, string>? answer)
        {
            await Press(window, "playlist.convertTip");
            var choice = await Dialog<SaveTracksWindow>();
            choice.FormatBox.SelectedItem = choice.FormatBox.Items.Cast<SaveFormat>().First(f => f.Extension == ".flac");
            await Toggle(choice, index: 2); // tre brani su quattro
            await Task.Delay(200);
            Photo(choice, "converti");
            await Press(choice, id: "SaveButton");
            if (answer is not null)
            {
                var question = await Dialog<ExistingFilesWindow>();
                Photo(question, "esistono-gia");
                await Press(question, id: answer(question));
            }

            var progress = await Dialog<SaveProgressWindow>();
            await Until(() => !progress.IsRunning, 15000);
            await Task.Delay(100);
            Photo(progress, "conversione-finita");
            progress.Close();
            return progress;
        }

        List<string> Converted() => Directory.GetFiles(folder, "*.flac").Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal).ToList();
        var result = await Run(null);
        Report("Tre brani su quattro in FLAC", Converted().SequenceEqual(["Brano 1.flac", "Brano 2.flac", "Brano 4.flac"]) && result.Result?.Failed.Count == 0,
            string.Join(", ", Converted()));
        bool same = Samples(Path.Combine(folder, "Brano 2.wav")).SequenceEqual(Samples(Path.Combine(folder, "Brano 2.flac")));
        Report("FLAC identico all'originale", same, same ? "campione per campione" : "i campioni sono diversi");

        await Run(_ => "OverwriteButton");
        bool overwritten = Converted().Count == 3;
        await Run(_ => "NumberButton");
        Report("Di nuovo: sovrascrive, poi aggiunge un numero", overwritten && Converted().Count == 6 && Converted().Contains("Brano 1 (1).flac"), string.Join(", ", Converted()));
        await Until(() => Shown(folder).Count == 10 || Shown(folder).Count == 0, 3000);
    }

    private async Task Rip()
    {
        var drive = FakeDrive();
        string target = Path.Combine(music, "Rip");
        Directory.CreateDirectory(target);
        _ = window.Dispatcher.InvokeAsync(() => window.RipCd(drive), DispatcherPriority.Background);
        var choice = await Dialog<SaveTracksWindow>();
        choice.UseFolder(target);
        Photo(choice, "rippa");
        bool suggested = choice.NewFolderName.Text.Contains("Canti di prova");
        choice.NewFolderName.Text = "Cartella: nuova";
        choice.FormatBox.SelectedItem = choice.FormatBox.Items.Cast<SaveFormat>().First(f => f.Extension == ".flac");
        await Toggle(choice, index: 0);
        await Task.Delay(100);
        await Press(choice, id: "SaveButton");
        var progress = await Dialog<SaveProgressWindow>();
        await Until(() => !progress.IsRunning, 15000);
        progress.Close();

        var files = Directory.GetFiles(target, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList();
        Report("Rip in FLAC in una cartella nuova", suggested && files.Count == 2 && Path.GetFileName(files[0]) == "02 - Due.flac",
            string.Join(", ", files.Select(f => Path.GetRelativePath(target, f))));
        var expected = new byte[drive.Tracks[1].ByteLength];
        FillSectors(drive.Tracks[1].StartLba, drive.Tracks[1].SectorCount, expected);
        bool same = MemoryMarshal.Cast<byte, short>(expected).ToArray().Select(s => s / 32768f).SequenceEqual(Samples(files[0]));
        var tags = ShellInfo.GetMusicTags(files[0]);
        Report("Traccia identica al disco, con titolo e artista", same && tags is { Title: "Due", Artist: "Coro Due", Album: "Canti di prova" },
            $"{(same ? "campione per campione" : "campioni diversi")}; «{tags?.Title}» di {tags?.Artist}, {tags?.Album}");
    }

    private async Task Language()
    {
        string folder = Songs("Lingua", 2, seconds: 20);
        window.Playlist.Replace([]);
        await window.Playlist.AddPathsAsync([folder]);
        window.Playlist.PlayAll();
        await Until(() => window.player.IsPlaying);
        await Task.Delay(500);
        Photo(window, "italiano");
        var old = window;
        long position = window.player.PlayFrame;
        _ = window.Dispatcher.InvokeAsync(() => old.ChangeLanguage("en"), DispatcherPriority.Background);
        await Until(() => Application.Current.MainWindow != old && Application.Current.MainWindow is MainWindow { player.IsPlaying: true });
        window = (MainWindow)Application.Current.MainWindow;
        window.player.Muted = true;
        await Task.Delay(900);
        Photo(window, "inglese");
        IntPtr handle = Handle(window);
        string[] menus = await Task.Run(() => Root(handle).FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem))
            .Cast<AutomationElement>().Select(m => m.Current.Name).ToArray());
        Report("Cambio di lingua senza riavviare", menus.Contains("Playback") && !old.IsVisible && Application.Current.Windows.OfType<MainWindow>().Count() == 1,
            string.Join(" ", menus));
        Report("Coda e brano restano", window.Playlist.Items.Count == 2 && window.Playlist.Current?.Title == "Brano 1" && window.player.PlayFrame >= position,
            $"{window.Playlist.Items.Count} brani, {window.Playlist.Current?.Title} riprende da {position / 44100.0:0.0} s");

        _ = window.Dispatcher.InvokeAsync(window.Playlist.RequestConversion, DispatcherPriority.Background);
        var choice = await Dialog<SaveTracksWindow>();
        Photo(choice, "converti-inglese");
        choice.Close();
    }

    private async Task LanguageFile()
    {
        string template = MainWindow.WriteLanguageTemplate();
        string french = Path.Combine(AppSettings.LanguagesFolder, "fr.json");
        string Translate(string file) => File.ReadAllText(template).Replace("\"English\"", "\"Français\"").Replace("\"_File\"", $"\"{file}\"");
        File.WriteAllText(french, Translate("_Fichier"));
        File.WriteAllText(Path.Combine(AppSettings.LanguagesFolder, "de.json"), "{\n  \"menu.file\": \"_Datei\n}");

        var items = await OpenLanguageMenu();
        Report("Una lingua nuova compare senza riavviare", items.Contains("Français") && items.Any(i => i.StartsWith("de.json") && i.Contains('2')), string.Join(" | ", items));

        foreach (string file in new[] { "_Fichier", "_Dossier" }) // la seconda volta: stessa lingua, file corretto
        {
            File.WriteAllText(french, Translate(file));
            await OpenLanguageMenu();
            var old = window;
            var item = window.LanguageMenu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Français"));
            ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(item).GetPattern(PatternInterface.Invoke)).Invoke();
            await Until(() => Application.Current.MainWindow != old && Application.Current.MainWindow is MainWindow { IsLoaded: true });
            window = (MainWindow)Application.Current.MainWindow;
            window.player.Muted = true;
            await Task.Delay(500);
            string? shown = ((MenuItem)((Menu)((MenuItem)window.LanguageMenu.Parent).Parent).Items[0]).Header as string;
            Report(file == "_Fichier" ? "La lingua del file si usa" : "Un file corretto si rilegge scegliendolo di nuovo", shown == file, $"primo menu: {shown}");
        }

        Photo(window, "francese");
        window.ChangeLanguage("it");
        window = (MainWindow)Application.Current.MainWindow;
        window.player.Muted = true;
        await Task.Delay(500);
    }

    /// <summary>Apre Strumenti → Lingua come con il mouse e legge le voci.</summary>
    private async Task<string[]> OpenLanguageMenu()
    {
        window.Activate();
        var language = window.LanguageMenu;
        ((MenuItem)language.Parent).IsSubmenuOpen = true;
        await Task.Delay(300);
        language.IsSubmenuOpen = true;
        await Task.Delay(300);
        return language.Items.OfType<MenuItem>().Select(i => i.Header.ToString()!).ToArray();
    }

    private async Task ClosingForgetsQueue()
    {
        var old = window;
        window = new MainWindow();
        Application.Current.MainWindow = window;
        old.Close();
        bool left = File.Exists(AppSettings.PlaylistPath);
        window.Show();
        await Task.Delay(700);
        Report("Chiudendo la coda si svuota", !left && window.Playlist.Items.Count == 0, $"alla riapertura {window.Playlist.Items.Count} brani");
    }

    // ================================================================ strumenti

    /// <summary>Una cartella di brani diversi, a 16 bit.</summary>
    private string Songs(string name, int count, int seconds)
    {
        string folder = Path.Combine(music, name);
        Directory.CreateDirectory(folder);
        for (int n = 1; n <= count; n++)
        {
            using var writer = new WaveFileWriter(Path.Combine(folder, $"Brano {n}.wav"), new WaveFormat(44100, 16, 2));
            var samples = new short[seconds * 44100 * 2];
            for (int i = 0; i < samples.Length; i++)
                samples[i] = (short)(9000 * Math.Sin(i / 2 * 0.02 * n) + i % 7);
            writer.Write(MemoryMarshal.AsBytes(samples.AsSpan()));
        }

        return folder;
    }

    private static CdDrive FakeDrive()
    {
        var text = new CdText(new Dictionary<int, CdTextEntry>
        {
            [0] = new("Canti di prova", "Coro", null, null),
            [1] = new("Uno", "Coro Uno", null, null),
            [2] = new("Due", "Coro Due", null, null),
            [3] = new("Tre", "Coro Tre", null, null),
        });
        return new CdDrive('Q', [new CdTrack(1, 0, 300, true), new CdTrack(2, 300, 310, true), new CdTrack(3, 610, 305, true)], text, (lba, count, destination) =>
        {
            Thread.Sleep(5);
            FillSectors(lba, count, destination);
        });
    }

    private static void FillSectors(int lba, int count, Span<byte> destination)
    {
        var samples = MemoryMarshal.Cast<byte, short>(destination[..(count * CdTrack.BytesPerSector)]);
        for (int i = 0; i < samples.Length; i++)
            samples[i] = (short)((lba * 1176L + i) * 7919 % 20011 - 10005);
    }

    private static List<float> Samples(string path)
    {
        using var reader = new AudioFileReader(path);
        var all = new List<float>();
        var buffer = new float[88200];
        for (int n; (n = reader.Read(buffer, 0, buffer.Length)) > 0;)
            all.AddRange(buffer.AsSpan(0, n));
        return all;
    }

    /// <summary>I file mostrati nell'albero dentro questa cartella (vuoto se la cartella non c'è).</summary>
    private List<string> Shown(string folder)
    {
        var stack = new Stack<FolderNode>(window.Browser.FolderTree.Items.Cast<FolderNode>());
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node.IsLoaded && string.Equals(node.Path, folder, StringComparison.OrdinalIgnoreCase))
                return node.Children.Where(c => c.IsAudio).Select(c => Path.GetFileName(c.Path)!).ToList();
            foreach (var child in node.Children)
                stack.Push(child);
        }

        return [];
    }

    private static async Task Until(Func<bool> condition, int milliseconds = 8000)
    {
        for (var clock = Stopwatch.StartNew(); !condition() && clock.ElapsedMilliseconds < milliseconds;)
            await Task.Delay(20);
    }

    private static async Task<T> Dialog<T>() where T : Window
    {
        await Until(() => Application.Current.Windows.OfType<T>().Any(w => w.IsLoaded));
        var dialog = Application.Current.Windows.OfType<T>().FirstOrDefault() ?? throw new TimeoutException($"{typeof(T).Name} non si è aperta");
        await Task.Delay(250);
        return dialog;
    }

    private static async Task<AutomationElement> SystemDialog()
    {
        IntPtr found = IntPtr.Zero;
        await Until(() => (found = FindSystemDialog()) != IntPtr.Zero);
        if (found == IntPtr.Zero)
            throw new TimeoutException("la finestra di sistema non si è aperta");
        await Task.Delay(700);
        return await Task.Run(() => AutomationElement.FromHandle(found));
    }

    private static IntPtr FindSystemDialog()
    {
        IntPtr result = IntPtr.Zero;
        EnumWindows((handle, _) =>
        {
            GetWindowThreadProcessId(handle, out int process);
            var name = new StringBuilder(64);
            GetClassNameW(handle, name, 64);
            if (process == Environment.ProcessId && name.ToString() == "#32770" && IsWindowVisible(handle))
                result = handle;
            return result == IntPtr.Zero;
        }, IntPtr.Zero);
        return result;
    }

    private static Task<string> FileName(AutomationElement dialog) => Task.Run(() =>
    {
        var box = dialog.FindFirst(TreeScope.Descendants, new AndCondition(new PropertyCondition(AutomationElement.AutomationIdProperty, "1001"),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)));
        return box is null ? "(casella non trovata)" : ((ValuePattern)box.GetCurrentPattern(ValuePattern.Pattern)).Current.Value;
    });

    private static AutomationElement Root(IntPtr handle) => AutomationElement.FromHandle(handle);

    private static IntPtr Handle(Window window) => new WindowInteropHelper(window).Handle;

    private static Task Press(Window window, string? textKey = null, string? id = null)
    {
        IntPtr handle = Handle(window);
        return Press(() => Root(handle), textKey, id);
    }

    private static Task Press(AutomationElement dialog, string id) => Press(() => dialog, null, id);

    /// <summary>
    /// Preme un pulsante: per nome del controllo, o per la chiave del suo testo o del suo suggerimento.
    /// L'accessibilità va usata da un altro thread, mentre le finestre continuano a rispondere.
    /// </summary>
    private static Task Press(Func<AutomationElement> root, string? textKey, string? id)
    {
        string? text = textKey is null ? null : L.T(textKey);
        return Task.Run(() =>
        {
            var buttons = root().FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)).Cast<AutomationElement>();
            var button = buttons.FirstOrDefault(b => id is not null ? b.Current.AutomationId == id : b.Current.Name == text || b.Current.HelpText == text)
                         ?? throw new InvalidOperationException($"pulsante non trovato: {id ?? text}");
            ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        });
    }

    /// <summary>Cambia la spunta di una riga.</summary>
    private static Task Toggle(Window window, int index)
    {
        IntPtr handle = Handle(window);
        return Task.Run(() =>
        {
            var row = Root(handle).FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem))[index];
            var box = row.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox));
            ((TogglePattern)box.GetCurrentPattern(TogglePattern.Pattern)).Toggle();
        });
    }

    /// <summary>Un'immagine della finestra, per controllarla a occhio (opzione --foto=cartella).</summary>
    private void Photo(Window shown, string name)
    {
        if (photos is null || shown.Content is not FrameworkElement content)
            return;
        var size = new Size(shown.ActualWidth, shown.ActualHeight);
        var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(shown);
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        Directory.CreateDirectory(photos);
        using var file = File.Create(Path.Combine(photos, name + ".png"));
        encoder.Save(file);
    }

    private void Report(string name, bool ok, string detail)
    {
        done++;
        if (!ok)
            failed++;
        Console.WriteLine($"  {(ok ? "ok" : "NO")}  {name}: {detail}");
    }

    private delegate bool WindowCallback(IntPtr handle, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(WindowCallback callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern int GetWindowThreadProcessId(IntPtr handle, out int process);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr handle, StringBuilder name, int length);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr handle);
}
