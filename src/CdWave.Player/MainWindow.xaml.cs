using Velopack;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CdWave.Core.Audio;
using CdWave.Core.Cd;
using CdWave.Core.Editing;
using CdWave.Core.Localization;
using CdWave.Player.Browser;
using CdWave.Player.Playlists;
using CdWave.Player.Shell;
using Microsoft.Win32;
using NAudio.Wave;

namespace CdWave.Player;

/// <summary>
/// Menu e barra degli strumenti in alto; a sinistra albero (sopra) e playlist (sotto); a destra il brano aperto
/// con titolo/artista/album, forma d'onda a clip e riproduzione.
/// Si può continuare a sfogliare mentre si modifica: il brano cambia solo selezionando un altro audio.
/// </summary>
public partial class MainWindow : Window
{
    private static readonly Brush AccentText = Frozen(new SolidColorBrush(Color.FromRgb(0x7D, 0xEB, 0xA8)));
    private static readonly Brush DimText = Frozen(new SolidColorBrush(Color.FromRgb(0xAA, 0xAA, 0xAA)));

    private readonly string? startArgument;
    internal readonly AudioPlayer player = new();
    internal readonly CdLibrary cds = new();
    private readonly FolderChanges changes = new();
    private readonly AppSettings settings = AppSettings.Load();
    private readonly DispatcherTimer timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };

    /// <summary>La corsa della barra di riproduzione, tenuta al passo con l'audio.</summary>
    private readonly PlayheadClock playhead = new();
    private (long Start, long End)? activeLoop;

    // Brano aperto
    private AudioRef? loaded;
    private PlaylistItem? playlistItem; // la voce di playlist da cui è stato aperto (null = dall'albero)
    private IAudioSource? source;
    internal EditTimeline? timeline;
    private CancellationTokenSource? itemCts;

    // Appunti interni: audio copiato in memoria, indipendente dal brano da cui viene.
    private MemoryAudioSource? clipboard;

    private bool busy;

    // Dove e come è stato salvato il brano aperto: "Salva" (Ctrl+S) riscrive lì senza chiedere.
    private string? savePath;
    private SaveFormat? saveFormat;

    /// <param name="startArgument">File, cartella o unità CD passati da riga di comando / AutoPlay / "Apri con".</param>
    public MainWindow(string? startArgument = null)
    {
        this.startArgument = startArgument;
        InitializeComponent();

        // Come all'ultima chiusura; mai più grande dello schermo (che nel frattempo può essere cambiato).
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Math.Max(settings.WindowWidth ?? Math.Min(Width, area.Width * 0.95), 640), area.Width);
        Height = Math.Min(Math.Max(settings.WindowHeight ?? Math.Min(Height, area.Height * 0.95), 400), area.Height);
        if (settings.WindowMaximized)
            WindowState = WindowState.Maximized;
        double available = settings.WindowMaximized ? area.Width : Width;
        BrowserColumn.Width = new GridLength(Math.Clamp(settings.BrowserWidth, 260, Math.Max(260, available * 0.5)));
        double share = Math.Clamp(settings.PlaylistShare, 0.25, 0.75);
        BrowserRow.Height = new GridLength(1 - share, GridUnitType.Star);
        PlaylistRow.Height = new GridLength(share, GridUnitType.Star);

        Browser.Cds = cds;
        Playlist.Cds = cds;
        Browser.Changes = changes;
        Playlist.Changes = changes;
        changes.Renamed += (oldPath, newPath) => Dispatcher.InvokeAsync(() => FollowPathAsync(oldPath, newPath), DispatcherPriority.Background);
        ChannelsButton.IsChecked = settings.SeparateChannels;
        WaveView.SeparateChannels = settings.SeparateChannels;
        player.Muted = settings.Muted;
        VolumeSlider.Value = Math.Clamp(settings.Volume, 0, 100);
        UpdateVolumeDisplay();
        Playlist.Repeat = Enum.TryParse<RepeatMode>(settings.Repeat, out var repeat) ? repeat : RepeatMode.Off;
        Playlist.Items.CollectionChanged += (_, _) => Dispatcher.InvokeAsync(JoinPlaylist);
        BuildLanguageMenu();

        Browser.AudioSelected += audio => Open(audio, null);
        Browser.AudioActivated += audio =>
        {
            if (audio.Key.Equals(loaded?.Key, StringComparison.OrdinalIgnoreCase))
                PlayFrom(WaveView.HasSelection ? WaveView.SelectionStart : 0);
            else
                Open(audio, null);
        };
        Browser.AddToPlaylist += audio => Playlist.Add(audio);
        Browser.RipRequested += RipCd;
        Playlist.PlayRequested += item => _ = PlayPlaylistItemAsync(item);
        Playlist.RipRequested += () => _ = RipFirstCdAsync();
        Playlist.ConvertRequested += chosen => _ = ConvertAsync(chosen);

        WaveView.SeekRequested += frame => player.SeekFrame(frame);
        player.Seeked += frame =>
        {
            playhead.Jump(frame);
            WaveView.Motion = playhead.Motion;
            ShowTime();
        };
        TimeText.Host = WaveView;
        WaveView.ClipEditRequested += OnClipEditRequested;
        player.TrackEnded += OnTrackEnded;

        timer.Tick += (_, _) => Tick();
        timer.Start();
        // Accanto al tempo solo errori ed esiti (salvataggio, aggiornamenti), mai spiegazioni: spariscono da soli.
        var statusClear = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        statusClear.Tick += (_, _) =>
        {
            statusClear.Stop();
            StatusText.Text = "";
        };
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock))
            .AddValueChanged(StatusText, (_, _) =>
            {
                statusClear.Stop();
                if (!string.IsNullOrEmpty(StatusText.Text))
                    statusClear.Start();
            });

        Activated += (_, _) => Browser.RefreshUnwatched();
        Loaded += async (_, _) =>
        {
            await RestoreQueueAsync();
            OpenStartLocation();
            _ = CheckForUpdatesAsync(silent: true);
        };
        Closing += (_, e) =>
        {
            e.Cancel = !ConfirmClose();
            if (!e.Cancel)
                RememberWindowSize(); // in Closed la finestra non c'è già più
        };
        Closed += (_, _) =>
        {
            timer.Stop();
            SaveState();
            ForgetQueue();
            UnloadCurrent();
            player.Dispose();
            Browser.Dispose();
            changes.Dispose();
            cds.Dispose();
        };
    }

    private void RememberWindowSize()
    {
        var size = WindowState == WindowState.Normal ? new Size(ActualWidth, ActualHeight) : RestoreBounds.Size;
        if (size is { IsEmpty: false, Width: > 0, Height: > 0 })
        {
            settings.WindowWidth = size.Width;
            settings.WindowHeight = size.Height;
        }

        if (WindowState != WindowState.Minimized)
            settings.WindowMaximized = WindowState == WindowState.Maximized;
    }

    /// <summary>Impostazioni su disco (alla chiusura e prima di installare un aggiornamento).</summary>
    private void SaveState()
    {
        settings.LastFolder = Browser.CurrentFolder;
        settings.BrowserWidth = BrowserColumn.ActualWidth;
        double leftHeight = BrowserRow.ActualHeight + PlaylistRow.ActualHeight;
        if (leftHeight > 0)
            settings.PlaylistShare = PlaylistRow.ActualHeight / leftHeight;
        settings.SeparateChannels = WaveView.SeparateChannels;
        settings.Volume = VolumeSlider.Value;
        settings.Muted = player.Muted;
        settings.Repeat = Playlist.Repeat.ToString();
        settings.Save();
    }

    // ================================================================ avvio, riga di comando, AutoPlay

    private async void OpenStartLocation()
    {
        if (!string.IsNullOrWhiteSpace(startArgument))
        {
            OpenArgument(startArgument);
            return;
        }

        string? last = settings.LastFolder;
        bool exists = last is not null && await Task.Run(() => Directory.Exists(last));
        if (exists)
            await Browser.RevealAsync(last);
    }

    /// <summary>Chiamato quando un secondo avvio (CD inserito, doppio click su un file) passa qui il suo argomento.</summary>
    public void OpenFromShell(string? argument)
    {
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Topmost = true; // porta davvero in primo piano
        Topmost = false;
        if (!string.IsNullOrWhiteSpace(argument))
            OpenArgument(argument);
    }

    internal void OpenArgument(string argument)
    {
        string path = argument.Trim().Trim('"');
        if (BrowserView.IsCdRoot(path))
            _ = PlayCdFromAutoPlayAsync(path[0]); // AutoPlay di un CD audio: tracce in playlist e via con la prima
        else if (M3u.IsPlaylist(path))
            _ = OpenPlaylistAsync(path);
        else
            Browser.OpenPath(path);
    }

    private async Task PlayCdFromAutoPlayAsync(char letter)
    {
        int before = Playlist.Items.Count;
        await Playlist.AddCdAsync(letter);
        if (Playlist.Items.Count > before)
            await PlayPlaylistItemAsync(Playlist.Items[before]);
    }

    // ================================================================ playlist

    /// <summary>Apre una playlist (doppio click in Esplora risorse, trascinata, File → Apri): prende il posto della coda e parte.</summary>
    private async Task OpenPlaylistAsync(string path)
    {
        List<PlaylistItem> items;
        try
        {
            items = await Task.Run(() => M3u.Load(path));
        }
        catch (Exception ex)
        {
            StatusText.Text = L.T("playlist.unreadable", ex.Message);
            return;
        }

        if (!ConfirmDiscard())
            return;
        UnloadCurrent();
        Playlist.Replace(items);
        if ((items.FirstOrDefault(i => i.IsCd || File.Exists(i.FilePath)) ?? items.FirstOrDefault()) is { } first)
            await PlayPlaylistItemAsync(first);
    }

    /// <summary>
    /// La coda è cambiata mentre si ascolta un brano che non ne fa parte (aperto dall'albero): se ora c'è, prende il suo posto
    /// e alla fine si passa al successivo. L'ascolto non si interrompe.
    /// </summary>
    private void JoinPlaylist()
    {
        if (loaded is not { } audio || (playlistItem is not null && Playlist.Items.Contains(playlistItem)))
            return;
        if (Playlist.Find(audio.Key) is { } item)
        {
            playlistItem = item;
            Playlist.SetCurrent(item);
        }
        else if (Playlist.Items.Count == 0 && playlistItem is not null)
        {
            playlistItem.Number = 0; // coda svuotata: quella nuova si comincerà dall'inizio
        }
    }

    /// <summary>La coda lasciata da <see cref="KeepQueue"/>, una volta sola.</summary>
    private async Task RestoreQueueAsync()
    {
        string path = AppSettings.PlaylistPath;
        try
        {
            if (File.Exists(path))
                Playlist.Insert(await Task.Run(() => M3u.Load(path)), 0);
        }
        catch (Exception)
        {
            // illeggibile: si parte vuoti
        }

        ForgetQueue();
    }

    /// <summary>Prima di riavviarsi per un aggiornamento: la coda si ritrova. Chiudendo il programma, invece, si svuota.</summary>
    private void KeepQueue()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(AppSettings.PlaylistPath)!);
            Playlist.SaveTo(AppSettings.PlaylistPath);
        }
        catch (Exception)
        {
        }
    }

    private static void ForgetQueue()
    {
        try
        {
            File.Delete(AppSettings.PlaylistPath);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>Un file o una cartella ha cambiato nome o posto: coda e brano aperto lo seguono.</summary>
    private async Task FollowPathAsync(string oldPath, string newPath)
    {
        bool Uses(string? path) => path is not null && PathChange.Apply(path, oldPath, newPath) is { } moved && AudioFiles.IsSupported(moved);
        if (!Uses(loaded?.FilePath) && !Uses(savePath) && !Playlist.Items.Any(i => Uses(i.FilePath)))
            return;
        await Task.Delay(300); // chi salva rinominando rimette subito un file al posto di quello vecchio
        if (!await Task.Run(() => PathChange.Happened(oldPath, newPath)))
            return;

        Playlist.MovePaths(oldPath, newPath);
        if (savePath is not null)
            savePath = PathChange.Apply(savePath, oldPath, newPath) ?? savePath;
        if (loaded is { FilePath: { } file } audio && PathChange.Apply(file, oldPath, newPath) is { } now)
        {
            loaded = AudioRef.FromFile(now);
            TitleText.ToolTip = now;
            if (TitleText.Text == audio.Title)
                TitleText.Text = loaded.Title;
        }
    }

    private async Task PlayPlaylistItemAsync(PlaylistItem item)
    {
        AudioRef? audio = null;
        if (item.IsCd)
        {
            var drive = cds.TryGetOpenDrive(item.CdLetter!.Value) ?? await Task.Run(() => cds.GetDrive(item.CdLetter!.Value));
            if (drive?.Tracks.FirstOrDefault(t => t.Number == item.CdTrack) is { IsAudio: true } track)
                audio = AudioRef.FromCd(drive, track);
            else
                StatusText.Text = L.T("status.trackUnavailable", item.CdTrack, item.CdLetter);
        }
        else if (File.Exists(item.FilePath))
        {
            audio = AudioRef.FromFile(item.FilePath!);
        }
        else
        {
            StatusText.Text = L.T("status.fileNotFound", item.FilePath);
        }

        if (audio is not null)
            Open(audio, item);
    }

    /// <summary>Fine del brano: ripeti (brano), prossimo della playlist (con ripeti playlist si ricomincia), oppure ci si ferma.</summary>
    private void OnTrackEnded()
    {
        if (playlistItem is null || Playlist.Repeat == RepeatMode.One)
            return; // "ripeti brano" usa un loop continuo: qui non si arriva
        if (Playlist.Adjacent(playlistItem, +1, wrap: Playlist.Repeat == RepeatMode.All) is { } next)
            _ = PlayPlaylistItemAsync(next);
    }

    private async Task RipFirstCdAsync()
    {
        foreach (char letter in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.CDRom).Select(d => d.Name[0]))
        {
            if (await Browser.OpenCdAsync(letter) is { } drive)
            {
                RipCd(drive);
                return;
            }
        }

        MessageBox.Show(this, L.T("cd.none"), AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>Sceglie tracce, formato e cartella, poi salva.</summary>
    internal void RipCd(CdDrive drive)
    {
        var window = SaveTracksWindow.ForCd(drive, settings.RipFormat);
        window.Owner = this;
        if (window.ShowDialog() != true)
            return;
        settings.RipFormat = window.Format.Label;
        StartSaving(L.T("rip.progress"), SaveTracksWindow.CdTitle(drive), window);
    }

    /// <summary>Converte i brani della coda. La finestra li mostra tutti, con la spunta su <paramref name="chosen"/>.</summary>
    private async Task ConvertAsync(IReadOnlyList<PlaylistItem> chosen)
    {
        var drives = new Dictionary<char, CdDrive?>();
        foreach (char letter in Playlist.Items.Where(i => i.IsCd).Select(i => i.CdLetter!.Value).Distinct())
            drives[letter] = await Task.Run(() => cds.GetDrive(letter));

        var jobs = Playlist.Items.Select(item =>
        {
            var job = TrackJob.FromPlaylist(item, item.IsCd ? drives.GetValueOrDefault(item.CdLetter!.Value) : null);
            job.IsChecked = chosen.Contains(item);
            return job;
        }).ToList();
        var window = SaveTracksWindow.ForPlaylist(jobs, settings.ConvertFormat);
        window.Owner = this;
        if (window.ShowDialog() != true)
            return;
        settings.ConvertFormat = window.Format.Label;
        StartSaving(L.T("convert.progress"), L.N("convert.to", window.Targets.Count, window.Format.Label), window);
    }

    private void StartSaving(string title, string header, SaveTracksWindow choice)
    {
        var folders = choice.Targets.Select(t => Path.GetDirectoryName(t.Path)!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        SaveProgressWindow.Start(this, title, header, cds, choice.Targets, choice.Format).Finished += async () =>
        {
            foreach (string folder in folders)
                await Browser.RefreshFolderAsync(folder);
        };
    }

    /// <summary>Tracce da precaricare: le prossime CD della playlist, poi le successive dello stesso disco.</summary>
    private IEnumerable<(CdDrive, CdTrack)> PreloadCandidates()
    {
        if (playlistItem is not null)
        {
            int start = Playlist.Items.IndexOf(playlistItem);
            foreach (var item in Playlist.Items.Skip(start + 1).Where(i => i.IsCd))
            {
                if (cds.TryGetOpenDrive(item.CdLetter!.Value) is { } drive
                    && drive.Tracks.FirstOrDefault(t => t.Number == item.CdTrack) is { IsAudio: true } track)
                    yield return (drive, track);
            }
        }

        if (loaded is { Drive: { } disc, Track: { } current })
        {
            var tracks = disc.Tracks.Where(t => t.IsAudio).ToList();
            int index = tracks.FindIndex(t => t.Number == current.Number);
            foreach (var track in tracks.Skip(index + 1).Concat(tracks.Take(Math.Max(0, index))))
                yield return (disc, track);
        }
    }

    // ================================================================ apertura del brano

    /// <summary>Apre un brano (dall'albero o dalla playlist), chiedendo conferma se ci sono modifiche da salvare.</summary>
    private void Open(AudioRef audio, PlaylistItem? fromPlaylist)
    {
        if (audio.Key.Equals(loaded?.Key, StringComparison.OrdinalIgnoreCase) && fromPlaylist == playlistItem)
            return;

        if (!ConfirmDiscard())
        {
            Browser.RestoreSelection(loaded?.Key);
            return;
        }

        Load(audio, fromPlaylist);
    }

    internal void Load(AudioRef audio, PlaylistItem? fromPlaylist)
    {
        UnloadCurrent();
        try
        {
            StartSource(audio.IsCd
                ? new CdAudioSource(cds.Acquire(audio.Drive!, audio.Track!), ownsCache: false)
                : OpenFile(audio.FilePath!));
            loaded = audio;
            playlistItem = fromPlaylist ?? Playlist.Find(audio.Key);
            Playlist.SetCurrent(playlistItem);
            ShowHeader(audio, audio.IsCd ? MusicTags.FromCdText(audio.Drive!, audio.Track!) : null);
            if (!audio.IsCd)
                _ = LoadTagsAsync(audio);
        }
        catch (Exception ex)
        {
            UnloadCurrent();
            StatusText.Text = L.T("status.cannotOpen", audio.Title, ex.Message);
        }
    }

    /// <summary>Mostra e fa suonare una sorgente (nelle prove, anche una finta traccia CD in lettura).</summary>
    internal void StartSource(IAudioSource audio)
    {
        source = audio;
        timeline = new EditTimeline(source);
        itemCts = new CancellationTokenSource();
        WaveView.Timeline = timeline;
        player.Open(new TimelineWaveStream(timeline));
        playhead.Jump(0);
        UpdateLoop();
        EmptyHint.Visibility = Visibility.Collapsed;
    }

    private static IAudioSource OpenFile(string path)
    {
        var reader = new AudioFileReader(path);
        try
        {
            long frames = reader.Length / reader.WaveFormat.BlockAlign;

            // Per i FLAC la durata dichiarata da Windows può essere sbagliata: vale quella dell'intestazione.
            if (Path.GetExtension(path).Equals(".flac", StringComparison.OrdinalIgnoreCase)
                && FlacInfo.TryReadTotalFrames(path, out long exact, out int rate)
                && rate == reader.WaveFormat.SampleRate)
                frames = exact;

            return new DecodingAudioSource(reader, frames, reader);
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    internal void UnloadCurrent()
    {
        itemCts?.Cancel();
        itemCts = null;
        player.Close();
        WaveView.Timeline = null;
        timeline = null;
        if (source is CdAudioSource cd)
            cds.Release(cd.Cache);
        source?.Dispose();
        source = null;
        loaded = null;
        playlistItem = null;
        Playlist.SetCurrent(null);
        savePath = null;
        saveFormat = null;
        TitleText.Text = L.T("main.noTrack");
        TitleText.ToolTip = null;
        TagsPanel.Visibility = Visibility.Collapsed;
        InfoText.Text = "";
        FormatText.Text = "";
        EmptyHint.Visibility = Visibility.Visible;
    }

    private bool ConfirmDiscard()
    {
        if (timeline is not { IsModified: true })
            return true;

        return MessageBox.Show(this,
                   L.T("main.discardQuestion"),
                   AppInfo.Name, MessageBoxButton.OKCancel, MessageBoxImage.Warning)
               == MessageBoxResult.OK;
    }

    /// <summary>Chiudere la finestra perderebbe le modifiche al brano, o interromperebbe un salvataggio di gruppo?</summary>
    private bool ConfirmClose() =>
        ConfirmDiscard()
        && (!OwnedWindows.OfType<SaveProgressWindow>().Any(w => w.IsRunning)
            || MessageBox.Show(this, L.T("save.stopQuestion"), AppInfo.Name, MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK);

    // ---------------------------------------------------------------- intestazione: titolo, artista, album

    private async Task LoadTagsAsync(AudioRef audio)
    {
        var (tags, format) = await Task.Run(() => (ShellInfo.GetMusicTags(audio.FilePath!), AudioFormatLabel.ForFile(audio.FilePath!)));
        if (loaded?.Key == audio.Key)
            ShowHeader(audio, tags, format);
    }

    /// <summary>
    /// Titolo e, sotto, artista/album/traccia/genere; a destra il formato e, sotto, frequenza, canali e durata.
    /// <paramref name="format"/> arriva dopo per i file (va letto dal disco); per i CD è sempre lo stesso.
    /// </summary>
    private void ShowHeader(AudioRef audio, MusicTags? tags, string? format = null)
    {
        TitleText.Text = tags?.Title ?? audio.Title;
        TitleText.ToolTip = audio.IsCd ? $"{L.T("cd.audioDrive", audio.Drive!.Letter)} · {L.T("cd.track", audio.Track!.Number)}" : audio.FilePath;
        ArtistText.Text = tags?.Artist ?? tags?.AlbumArtist ?? "";
        AlbumText.Text = tags?.Album is { } album ? album + (tags.Year is { } year ? $" ({year})" : "") : "";
        TrackText.Text = tags?.TrackNumber ?? "";
        GenreText.Text = tags?.Genre ?? "";
        ArtistTag.Visibility = ArtistText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        AlbumTag.Visibility = AlbumText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        TrackTag.Visibility = TrackText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        GenreTag.Visibility = GenreText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        TagsPanel.Visibility = tags is null || tags.IsEmpty ? Visibility.Collapsed : Visibility.Visible;

        FormatText.Text = audio.IsCd ? AudioFormatLabel.Cd : format ?? FormatText.Text;
        if (source is null)
            return;
        // Niente percorso (è nel tooltip del titolo): solo i dati tecnici; per i CD anche unità e traccia.
        string cd = audio.IsCd ? $"CD {audio.Drive!.Letter}: · {L.T("cd.track", audio.Track!.Number)}  ·  " : "";
        InfoText.Text = $"{cd}{source.SampleRate / 1000.0:0.#} kHz  ·  {(source.Channels == 1 ? L.T("main.mono") : source.Channels == 2 ? L.T("main.stereo") : $"{source.Channels} ch")}  ·  {FormatFrames(source.FrameCount, source.SampleRate)}";
    }
    // ================================================================ riproduzione

    internal void Play()
    {
        if (timeline is null)
        {
            // Niente di aperto: la voce selezionata della playlist, o la prima.
            if (Playlist.Items.Count > 0)
                _ = PlayPlaylistItemAsync(Playlist.Items[0]);
            return;
        }

        if (AbRange() is var (start, end))
        {
            long frame = player.PlayFrame;
            if (frame < start || frame >= end)
                player.SeekFrame(start); // A-B: si parte dalla zona che si ripete
        }
        else if (player.IsAtEnd)
        {
            player.SeekFrame(0);
        }

        UpdateLoop();
        player.Play();
    }

    /// <summary>Pausa: la barra di riproduzione resta lì, il cursore no (si sposta solo con il mouse).</summary>
    internal void Pause()
    {
        player.Pause(WaveView.StopFrame);
        ShowTime(); // subito, non al prossimo giro del timer
    }

    private void TogglePlay()
    {
        if (player.IsPlaying)
            Pause();
        else
            Play();
    }

    /// <summary>Stop: ferma e riporta all'inizio la barra di riproduzione (il cursore resta dov'è).</summary>
    internal void Stop()
    {
        Pause();
        MovePlayheadTo(0);
    }

    private void PlayFrom(long frame)
    {
        player.SeekFrame(frame);
        player.Play();
    }

    /// <summary>"Torna all'inizio": barra a 0 e riproduzione.</summary>
    private void ToStart()
    {
        if (timeline is null)
            return;
        MovePlayheadTo(0);
        UpdateLoop();
        player.Play();
    }

    /// <summary>"Vai alla fine": barra alla fine del brano (se stava suonando, il brano finisce lì).</summary>
    private void ToEnd()
    {
        if (timeline is { } tl)
            MovePlayheadTo(tl.FrameCount);
    }

    private void Previous() => Skip(-1);

    private void Next() => Skip(+1);

    /// <summary>Brano precedente/successivo: nella playlist se il brano viene da lì, altrimenti nella stessa cartella dell'albero.</summary>
    private void Skip(int direction)
    {
        if (playlistItem is not null)
        {
            if (Playlist.Adjacent(playlistItem, direction, wrap: Playlist.Repeat == RepeatMode.All) is { } item)
                _ = PlayPlaylistItemAsync(item);
            return;
        }

        if (loaded is null && Playlist.Items.Count > 0)
        {
            _ = PlayPlaylistItemAsync(direction > 0 ? Playlist.Items[0] : Playlist.Items[^1]);
            return;
        }

        Browser.SelectAdjacentAudio(loaded?.Key, direction);
    }

    /// <summary>Sposta la barra di riproduzione (non il cursore, che si sposta solo con il mouse).</summary>
    internal void MovePlayheadTo(long frame)
    {
        if (timeline is not { } tl)
            return;
        frame = Math.Clamp(frame, 0, tl.FrameCount);
        player.SeekFrame(frame);
        WaveView.EnsureVisible(frame);
    }

    /// <summary>Passo da tastiera: 1 s, 10 ms (Ctrl) o 1 campione (Ctrl+Shift), dal punto che si sta sentendo.</summary>
    private void Step(int direction, bool ctrl, bool shift)
    {
        if (timeline is not { } tl)
            return;
        long step = ctrl && shift ? 1 : ctrl ? Math.Max(1, tl.SampleRate / 100) : tl.SampleRate;
        MovePlayheadTo(WaveView.PlayFrame + direction * step);
    }

    /// <summary>
    /// Alt+frecce: alla fine o all'inizio di clip precedente/successivo (una divisione è un punto solo).
    /// La fine del brano è esclusa: c'è il tasto Fine, e mentre suona farebbe partire il brano dopo.
    /// </summary>
    private void JumpToClipEdge(int direction)
    {
        if (timeline is not { } tl)
            return;

        var layout = tl.Layout;
        long frame = WaveView.PlayFrame;
        if (player.IsPlaying && direction > 0)
            frame += tl.SampleRate / 50; // subito dopo un salto la posizione letta può essere appena prima del punto
        var target = layout.NextClipEdge(frame, direction);

        // Mentre suona la barra ha già superato il punto appena raggiunto: entro un secondo si va a quello prima.
        if (player.IsPlaying && direction < 0 && target is { } near && frame - near < tl.SampleRate)
            target = layout.NextClipEdge(near, direction) ?? near;

        if (target is { } edge && edge < layout.Length)
            MovePlayheadTo(edge);
    }

    // ---------------------------------------------------------------- A-B e ripeti brano

    /// <summary>La zona da ripetere con A-B: la selezione (null se A-B è spento o non c'è selezione).</summary>
    private (long Start, long End)? AbRange() =>
        AbButton.IsChecked == true && WaveView.HasSelection ? (WaveView.SelectionStart, WaveView.SelectionEnd) : null;

    /// <summary>A-B ha la precedenza; altrimenti "ripeti brano" ripete tutto il brano senza pause.</summary>
    private void UpdateLoop()
    {
        WaveView.LoopEnabled = AbButton.IsChecked == true;
        activeLoop = AbRange() ?? (Playlist.Repeat == RepeatMode.One && timeline is { } tl ? (0, tl.FrameCount) : null);
        player.SetLoop(activeLoop?.Start, activeLoop?.End);
    }

    internal void ToggleAb()
    {
        AbButton.IsChecked = AbButton.IsChecked != true;
        UpdateLoop();
    }

    // ---------------------------------------------------------------- timer

    private void Tick()
    {
        UpdateLoop(); // la selezione può cambiare mentre suona
        var tl = timeline;
        bool buffering = player.Stream is { IsBuffering: true };
        if (tl is not null && playhead.Update(player.PlayFrame, player.IsPlaying && !buffering, tl.SampleRate * player.Speed, activeLoop, tl.FrameCount, () => WaveView.StopFrame))
            WaveView.Motion = playhead.Motion;
        long frame = WaveView.PlayFrame;
        if (player.IsPlaying)
            WaveView.EnsureVisible(frame);
        WaveView.RefreshIfDirty();
        cds.Pump(PreloadCandidates());

        ShowTime();
        UpdateSelectionTimes(tl);
        PlayButton.Opacity = player.IsPlaying ? 1 : 0.75;
        PauseButton.Opacity = player.IsPlaying ? 0.75 : 1;

        string cdMemory = cds.CompleteCount > 0 ? " · " + L.N("load.cdTracks", cds.CompleteCount) : "";
        LoadText.Text = source switch
        {
            { Error: { } error } => L.T("load.error", error.Message),
            CdAudioSource { IsFullyLoaded: true } cd => (cd.Cache.FailedChunks > 0 ? L.N("load.cdBadBlocks", cd.Cache.FailedChunks) : L.T("load.cdDone")) + cdMemory,
            CdAudioSource cd => L.T("load.cdReading", cd.LoadProgress) + (buffering ? " · " + L.T("load.buffering") : "") + cdMemory,
            DecodingAudioSource { WasTruncated: true } => L.T("load.truncated"),
            { IsFullyLoaded: false } s => L.T("load.decoding", s.LoadProgress),
            _ => cdMemory.TrimStart(' ', '·'),
        };

    }

    private void ShowTime() =>
        TimeText.Show(WaveView.Motion, timeline?.SampleRate ?? 0, timeline?.FrameCount ?? 0);

    /// <summary>Inizio, fine e durata della selezione accanto al tempo di riproduzione.</summary>
    private void UpdateSelectionTimes(EditTimeline? tl)
    {
        bool has = tl is not null && WaveView.HasSelection;
        SelStartText.Text = has ? FormatFrames(WaveView.SelectionStart, tl!.SampleRate) : "–";
        SelEndText.Text = has ? FormatFrames(WaveView.SelectionEnd, tl!.SampleRate) : "–";
        SelLengthText.Text = has ? FormatFrames(WaveView.SelectionEnd - WaveView.SelectionStart, tl!.SampleRate) : "–";
    }

    // ================================================================ modifiche

    private async Task CopyAsync(bool cut)
    {
        if (timeline is not { } tl || itemCts is not { } cts || !WaveView.HasSelection || busy)
            return;

        long start = WaveView.SelectionStart, end = WaveView.SelectionEnd;
        busy = true;
        try
        {
            if (!tl.Layout.IsRangeLoaded(start, end))
                await tl.Layout.WaitUntilLoadedAsync(start, end, cts.Token);

            if (tl != timeline)
                return;

            clipboard = tl.Render(start, end);
            if (cut)
            {
                tl.Delete(start, end);
                AfterEdit(start, start);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
        finally
        {
            busy = false;
        }
    }

    private void DeleteSelection()
    {
        if (timeline is not { } tl || !WaveView.HasSelection || busy)
            return;
        long start = WaveView.SelectionStart;
        tl.Delete(start, WaveView.SelectionEnd);
        AfterEdit(start, start);
    }

    private void Paste()
    {
        if (timeline is not { } tl || clipboard is not { } clip || busy)
            return;

        if (!tl.IsCompatible(clip))
        {
            StatusText.Text = L.T("status.differentFormat", clip.SampleRate, clip.Channels, tl.SampleRate, tl.Channels);
            return;
        }

        Segment[] segments = [new Segment(clip, 0, clip.FrameCount)];
        long at;
        if (WaveView.HasSelection)
        {
            at = WaveView.SelectionStart;
            tl.Replace(at, WaveView.SelectionEnd, segments);
        }
        else
        {
            at = WaveView.CursorFrame;
            tl.Insert(at, segments);
        }

        AfterEdit(at, at + clip.FrameCount);
    }

    /// <summary>"Dividi": ai bordi della selezione, altrimenti nel punto che si sta sentendo.</summary>
    private void Split()
    {
        if (timeline is not { } tl || busy)
            return;

        long[] points = WaveView.HasSelection
            ? [WaveView.SelectionStart, WaveView.SelectionEnd]
            : [WaveView.PlayFrame];

        tl.Split(points);
        WaveView.RefreshIfDirty();
    }

    private void Join()
    {
        if (timeline is not { } tl || busy)
            return;

        if (WaveView.HasSelection)
            tl.Join(WaveView.SelectionStart, WaveView.SelectionEnd);
        else
            tl.Join(0, tl.FrameCount);
        WaveView.RefreshIfDirty();
    }

    private void OnClipEditRequested(TimelineLayout basedOn, TimelineLayout next)
    {
        if (timeline is { } tl && !busy && tl.Commit(basedOn, next))
            WaveView.RefreshIfDirty();
    }

    private void Undo()
    {
        if (timeline is { } tl && !busy && tl.Undo())
            AfterEdit(0, 0);
    }

    private void Redo()
    {
        if (timeline is { } tl && !busy && tl.Redo())
            AfterEdit(0, 0);
    }

    private void SelectAll()
    {
        if (timeline is { } tl)
            WaveView.SetSelection(0, tl.FrameCount);
    }

    private void AfterEdit(long start, long end)
    {
        if (end > start)
        {
            WaveView.SetSelection(start, end);
        }
        else
        {
            WaveView.ClearSelection();
            WaveView.CursorFrame = start;
        }

        WaveView.RefreshIfDirty();
    }

    /// <summary>Il menu a discesa "Modifica" della barra: ogni voce con la sua icona e la scorciatoia.</summary>
    private void ShowEditMenu()
    {
        bool hasSelection = timeline is not null && WaveView.HasSelection;
        var menu = new ContextMenu { PlacementTarget = EditButton, Placement = PlacementMode.Bottom };
        menu.Items.Add(EditItem(L.T("edit.cut"), "", "Ctrl+X", hasSelection, () => _ = CopyAsync(cut: true)));
        menu.Items.Add(EditItem(L.T("edit.copy"), "", "Ctrl+C", hasSelection, () => _ = CopyAsync(cut: false)));
        menu.Items.Add(EditItem(L.T("edit.paste"), "", "Ctrl+V", timeline is not null && clipboard is not null, Paste));
        menu.Items.Add(EditItem(L.T("edit.delete"), "", L.T("key.delete"), hasSelection, DeleteSelection));
        menu.IsOpen = true;
    }

    private static MenuItem EditItem(string header, string glyph, string gesture, bool enabled, Action action)
    {
        var item = new MenuItem
        {
            Header = header,
            InputGestureText = gesture,
            IsEnabled = enabled,
            Icon = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 14, Foreground = Brushes.Black },
        };
        item.Click += (_, _) => action();
        return item;
    }

    // ================================================================ salvataggio

    private async Task SaveAsync(bool chooseFile)
    {
        if (timeline is not { } tl || itemCts is not { } cts || loaded is not { } audio || busy)
            return;

        string? path = savePath;
        SaveFormat? format = saveFormat;
        if (chooseFile || path is null || format is null)
        {
            var formats = AudioSaver.AvailableFormats;
            var preferred = format ?? AudioSaver.DefaultFor(audio.IsCd ? null : Path.GetExtension(audio.FilePath), audio.IsCd);
            string original = audio.IsCd
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), TrackNames.ForCdTrack(audio.Drive!, audio.Track!))
                : audio.FilePath!;
            var dialog = new SaveFileDialog
            {
                Title = L.T("save.asTitle"),
                Filter = string.Join("|", formats.Select(f => f.Filter)),
                FilterIndex = Math.Max(0, formats.ToList().IndexOf(preferred)) + 1,
                DefaultExt = preferred.Extension,
                AddExtension = true,
                OverwritePrompt = false, // lo chiediamo noi: si può anche aggiungere un numero
            };
            path ??= audio.IsCd ? original + preferred.Extension : original; // stesso nome e stessa cartella dell'originale
            var choice = ExistingFileChoice.Cancel;
            while (choice == ExistingFileChoice.Cancel)
            {
                dialog.InitialDirectory = Path.GetDirectoryName(path) ?? "";
                dialog.FileName = Path.GetFileNameWithoutExtension(path);
                if (dialog.ShowDialog(this) != true)
                    return;

                format = formats[Math.Clamp(dialog.FilterIndex - 1, 0, formats.Count - 1)];
                path = dialog.FileName;
                if (AudioSaver.ForExtension(Path.GetExtension(path), format) is { } typed)
                    format = typed;
                else
                    path += format.Extension; // "Brano 2.5" non ha estensione: il punto fa parte del nome
                choice = File.Exists(path) ? ExistingFilesWindow.Ask(this, [path]) : ExistingFileChoice.Overwrite;
            }

            if (choice == ExistingFileChoice.Number)
                path = TrackNames.Numbered(path, File.Exists);
        }

        var layout = tl.Layout;
        busy = true;
        try
        {
            if (!layout.IsRangeLoaded(0, layout.Length))
                await layout.WaitUntilLoadedAsync(0, layout.Length, cts.Token);

            while (source is { IsFullyLoaded: false })
                await Task.Delay(20, cts.Token); // il file di partenza torna libero: può essere quello da sovrascrivere

            string target = path;
            var chosen = format!;
            Action<string>? writeTags = !audio.IsCd ? temp => ShellInfo.CopyMusicTags(audio.FilePath!, temp)
                : MusicTags.FromCdText(audio.Drive!, audio.Track!) is { } tags ? temp => ShellInfo.SetMusicTags(temp, tags)
                : null;
            await Task.Run(() => AudioSaver.Save(layout, tl.SampleRate, tl.Channels, target, chosen, writeTags, cts.Token));
            tl.MarkSaved(layout);
            savePath = path;
            saveFormat = format;
            StatusText.Text = L.T("status.saved", Path.GetFileName(path));
            if (Path.GetDirectoryName(path) is { } folder)
                _ = Browser.RefreshFolderAsync(folder);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusText.Text = L.T("status.saveFailed", ex.Message);
        }
        finally
        {
            busy = false;
        }
    }

    // ================================================================ velocità e volume

    private void SpeedSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        double speed = Math.Round(SpeedSlider.Value / 0.05) * 0.05;
        player.Speed = speed;
        if (SpeedText is null)
            return; // durante InitializeComponent
        SpeedText.Text = $"{speed.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}x";
        SpeedText.Foreground = Math.Abs(speed - 1) < 0.001 ? DimText : AccentText;
    }

    private void ChangeSpeed(double delta) => SpeedSlider.Value = Math.Clamp(Math.Round((SpeedSlider.Value + delta) / 0.05) * 0.05, 0.25, 2);

    private void SpeedReset(object sender, MouseButtonEventArgs e)
    {
        SpeedSlider.Value = 1;
        e.Handled = true;
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        player.Volume = VolumeSlider.Value / 100;
        if (VolumeSlider.Value > 0 && player.Muted)
            player.Muted = false;
        UpdateVolumeDisplay();
    }

    private void ChangeVolume(double delta) => VolumeSlider.Value = Math.Clamp(VolumeSlider.Value + delta, 0, 100);

    private void ToggleMute()
    {
        player.Muted = !player.Muted;
        UpdateVolumeDisplay();
    }

    private void UpdateVolumeDisplay()
    {
        if (VolumeText is null || MuteButton is null)
            return;
        bool silent = player.Muted || VolumeSlider.Value == 0;
        MuteButton.Content = silent ? "" : "";
        VolumeText.Text = player.Muted ? L.T("main.muted") : $"{VolumeSlider.Value:0}%";
    }

    // ================================================================ eventi: barra degli strumenti e menu

    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = L.T("main.openTitle"), Filter = AudioFiles.DialogFilter };
        if (dialog.ShowDialog(this) == true)
            OpenArgument(dialog.FileName);
    }

    private void Save_Click(object sender, RoutedEventArgs e) => _ = SaveAsync(chooseFile: false);

    private void SaveAs_Click(object sender, RoutedEventArgs e) => _ = SaveAsync(chooseFile: true);

    private void RipCd_Click(object sender, RoutedEventArgs e) => _ = RipFirstCdAsync();

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private void EditButton_Click(object sender, RoutedEventArgs e) => ShowEditMenu();

    private void EditMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        bool hasSelection = timeline is not null && WaveView.HasSelection;
        MenuUndo.IsEnabled = timeline?.CanUndo == true;
        MenuRedo.IsEnabled = timeline?.CanRedo == true;
        MenuCut.IsEnabled = MenuCopy.IsEnabled = MenuDelete.IsEnabled = hasSelection;
        MenuPaste.IsEnabled = timeline is not null && clipboard is not null;
    }

    private void ViewMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        MenuLock.IsChecked = LockButton.IsChecked == true;
        MenuHand.IsChecked = HandButton.IsChecked == true;
        MenuChannels.IsChecked = ChannelsButton.IsChecked == true;
    }

    private void PlayMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        MenuAb.IsChecked = AbButton.IsChecked == true;
        MenuMute.IsChecked = player.Muted;
    }

    private void PlaylistMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        MenuRepeatOff.IsChecked = Playlist.Repeat == RepeatMode.Off;
        MenuRepeatOne.IsChecked = Playlist.Repeat == RepeatMode.One;
        MenuRepeatAll.IsChecked = Playlist.Repeat == RepeatMode.All;
    }

    private void Cut_Click(object sender, RoutedEventArgs e) => _ = CopyAsync(cut: true);

    private void Copy_Click(object sender, RoutedEventArgs e) => _ = CopyAsync(cut: false);

    private void Paste_Click(object sender, RoutedEventArgs e) => Paste();

    private void Delete_Click(object sender, RoutedEventArgs e) => DeleteSelection();

    private void Split_Click(object sender, RoutedEventArgs e) => Split();

    private void Join_Click(object sender, RoutedEventArgs e) => Join();

    private void Undo_Click(object sender, RoutedEventArgs e) => Undo();

    private void Redo_Click(object sender, RoutedEventArgs e) => Redo();

    private void SelectAll_Click(object sender, RoutedEventArgs e) => SelectAll();

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => WaveView.ZoomBy(0.5);

    private void ZoomOut_Click(object sender, RoutedEventArgs e) => WaveView.ZoomBy(2);

    private void ZoomSelection_Click(object sender, RoutedEventArgs e) => WaveView.ZoomToSelection();

    private void Fit_Click(object sender, RoutedEventArgs e) => WaveView.ZoomToFit();

    private void LockButton_Click(object sender, RoutedEventArgs e) => SetLock(LockButton.IsChecked == true);

    private void MenuLock_Click(object sender, RoutedEventArgs e) => SetLock(MenuLock.IsChecked);

    private void SetLock(bool on)
    {
        LockButton.IsChecked = on;
        WaveView.LockToSelection = on;
    }

    private void HandButton_Click(object sender, RoutedEventArgs e) => SetHand(HandButton.IsChecked == true);

    private void MenuHand_Click(object sender, RoutedEventArgs e) => SetHand(MenuHand.IsChecked);

    private void SetHand(bool on)
    {
        HandButton.IsChecked = on;
        WaveView.HandTool = on;
    }

    private void ChannelsButton_Click(object sender, RoutedEventArgs e) => WaveView.SeparateChannels = ChannelsButton.IsChecked == true;

    private void MenuChannels_Click(object sender, RoutedEventArgs e)
    {
        ChannelsButton.IsChecked = MenuChannels.IsChecked;
        WaveView.SeparateChannels = MenuChannels.IsChecked;
    }

    private void PlayPause_Click(object sender, RoutedEventArgs e) => TogglePlay();

    private void Play_Click(object sender, RoutedEventArgs e) => Play();

    private void Pause_Click(object sender, RoutedEventArgs e) => Pause();

    private void Stop_Click(object sender, RoutedEventArgs e) => Stop();

    private void Previous_Click(object sender, RoutedEventArgs e) => Previous();

    private void ToStart_Click(object sender, RoutedEventArgs e) => ToStart();

    private void ToEnd_Click(object sender, RoutedEventArgs e) => ToEnd();

    private void Next_Click(object sender, RoutedEventArgs e) => Next();

    private void AbButton_Click(object sender, RoutedEventArgs e)
    {
        AbButton.IsChecked = AbButton.IsChecked != true; // ToggleAb lo ri-inverte
        ToggleAb();
    }

    private void MenuAb_Click(object sender, RoutedEventArgs e) => ToggleAb();

    private void SpeedNormal_Click(object sender, RoutedEventArgs e) => SpeedSlider.Value = 1;

    private void SpeedUp_Click(object sender, RoutedEventArgs e) => ChangeSpeed(+0.05);

    private void SpeedDown_Click(object sender, RoutedEventArgs e) => ChangeSpeed(-0.05);

    private void Mute_Click(object sender, RoutedEventArgs e) => ToggleMute();

    private void MenuMute_Click(object sender, RoutedEventArgs e) => ToggleMute();

    private void PlaylistPlayAll_Click(object sender, RoutedEventArgs e) => Playlist.PlayAll();

    private void PlaylistAddFiles_Click(object sender, RoutedEventArgs e) => Playlist.AddFilesDialog();

    private void PlaylistAddFolder_Click(object sender, RoutedEventArgs e) => Playlist.AddFolderDialog();

    private void PlaylistAddCd_Click(object sender, RoutedEventArgs e) => _ = Playlist.AddCdAsync();

    private void PlaylistLoad_Click(object sender, RoutedEventArgs e) => Playlist.LoadDialog();

    private void PlaylistSave_Click(object sender, RoutedEventArgs e) => Playlist.SaveDialog();

    private void PlaylistConvert_Click(object sender, RoutedEventArgs e) => Playlist.RequestConversion();

    private void PlaylistClear_Click(object sender, RoutedEventArgs e) => Playlist.ClearAll();

    private void RepeatOff_Click(object sender, RoutedEventArgs e) => Playlist.Repeat = RepeatMode.Off;

    private void RepeatOne_Click(object sender, RoutedEventArgs e) => Playlist.Repeat = RepeatMode.One;

    private void RepeatAll_Click(object sender, RoutedEventArgs e) => Playlist.Repeat = RepeatMode.All;

    private void WindowsIntegration_Click(object sender, RoutedEventArgs e) =>
        new WindowsIntegrationWindow { Owner = this }.ShowDialog();

    private void About_Click(object sender, RoutedEventArgs e) =>
        MessageBox.Show(this,
            $"{AppInfo.Name}\n{L.T("about.version", AppUpdater.CurrentVersion)}" +
            (AppUpdater.IsInstalled ? "" : $" ({L.T("about.notInstalled")})") +
            $"\n\n{L.T("app.description")}\n{AppUpdater.RepositoryUrl}\n\n{L.T("about.credits")}",
            L.T("about.title"), MessageBoxButton.OK, MessageBoxImage.Information);

    // ---------------------------------------------------------------- lingua

    /// <summary>Strumenti → Lingua: quella di Windows, poi tutte quelle che hanno un file in languages/.</summary>
    /// <summary>Le lingue del programma e quelle della cartella, rilette ogni volta che il menu si apre: chi traduce vede subito il suo file.</summary>
    private void BuildLanguageMenu()
    {
        int old = LanguageMenu.Items.Count; // le voci vecchie si tolgono alla fine: un menu che resta vuoto si chiude
        AddLanguage(L.T("menu.languageAuto"), null);
        LanguageMenu.Items.Add(new Separator());
        foreach (var language in L.Available)
            AddLanguage(language.Name, language.Code);

        LanguageMenu.Items.Add(new Separator());
        foreach (var problem in L.Problems)
        {
            string file = Path.GetFileName(problem.File);
            string text = problem.Line > 0 ? L.T("language.badLine", file, problem.Line)
                : problem.Keys.Count > 0 ? L.N("language.toFix", problem.Keys.Count, file)
                : L.T("language.badName", file);
            var item = new MenuItem { Header = text.Replace("_", "__") };
            if (problem.Keys.Count > 0)
                item.ToolTip = string.Join('\n', problem.Keys.Take(20)) + (problem.Keys.Count > 20 ? "\n…" : "");
            item.Click += (_, _) => ShellActions.ShowInExplorer(problem.File);
            LanguageMenu.Items.Add(item);
        }

        var folder = new MenuItem { Header = L.T("menu.languageFolder") };
        folder.Click += (_, _) => OpenLanguagesFolder();
        LanguageMenu.Items.Add(folder);
        for (; old > 0; old--)
            LanguageMenu.Items.RemoveAt(0);

        void AddLanguage(string name, string? code)
        {
            var item = new MenuItem { Header = name.Replace("_", "__"), IsCheckable = true, IsChecked = settings.Language == code };
            item.Click += (_, _) =>
            {
                item.IsChecked = settings.Language == code; // il segno si sposta con la finestra nuova
                ChangeLanguage(code);
            };
            LanguageMenu.Items.Add(item);
        }
    }

    private void LanguageMenu_Opened(object sender, RoutedEventArgs e)
    {
        L.ReadFolder(AppSettings.LanguagesFolder);
        BuildLanguageMenu();
    }

    /// <summary>Apre la cartella delle lingue, con dentro il modello da tradurre: i testi inglesi di questa versione.</summary>
    private void OpenLanguagesFolder()
    {
        try
        {
            ShellActions.ShowInExplorer(WriteLanguageTemplate());
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    internal static string WriteLanguageTemplate()
    {
        Directory.CreateDirectory(AppSettings.LanguagesFolder);
        string path = Path.Combine(AppSettings.LanguagesFolder, "_template.json");
        File.WriteAllText(path, $"""
            // Save a copy of this file as fr.json, de.json, pt-BR.json... and translate the texts on the right.
            // AAP reads it every time you open Tools > Language.
            // Guide: {AppUpdater.RepositoryUrl}/blob/main/languages/README.md
            {LanguageFiles.Template}
            """);
        return path;
    }

    /// <summary>Riapre la finestra nella nuova lingua, allo stesso posto, con la stessa coda e lo stesso file aperto.</summary>
    internal void ChangeLanguage(string? code)
    {
        if (settings.Language == code && !L.WouldChange(code))
            return;
        if (!ConfirmClose())
            return;

        foreach (var saving in OwnedWindows.OfType<SaveProgressWindow>().ToList())
            saving.Close(); // si interrompe: lo ha appena confermato
        settings.Language = code;
        RememberWindowSize();
        SaveState();
        L.Use(code);

        var items = Playlist.Items.ToList();
        var audio = loaded is { IsCd: false } file ? file : null; // un CD va riletto: si riapre dalla coda
        var item = playlistItem;
        long frame = player.PlayFrame;
        bool playing = player.IsPlaying;
        UnloadCurrent();
        Playlist.Items.Clear();

        var next = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = RestoreBounds.Left, Top = RestoreBounds.Top };
        Application.Current.MainWindow = next;
        next.Playlist.Replace(items);
        next.Show();
        Close();
        if (audio is null)
            return;
        next.Load(audio, item is not null && items.Contains(item) ? item : null);
        next.player.SeekFrame(frame);
        if (!playing)
            next.Pause();
    }

    private void ReleaseNotes_Click(object sender, RoutedEventArgs e) => new ReleaseNotesWindow { Owner = this }.ShowDialog();

    private void ProjectPage_Click(object sender, RoutedEventArgs e) => ShellActions.Open(AppUpdater.RepositoryUrl);

    // ================================================================ aggiornamenti (Velopack + release di GitHub)

    private UpdateInfo? pendingUpdate;
    private bool updating;

    private void CheckUpdates_Click(object sender, RoutedEventArgs e) => _ = CheckForUpdatesAsync(silent: false);

    /// <summary>
    /// Cerca una versione più nuova su GitHub. In silenzio (all'avvio) mostra solo il pulsante verde se c'è;
    /// su richiesta dice anche se è già aggiornato o se non si può controllare.
    /// </summary>
    private async Task CheckForUpdatesAsync(bool silent)
    {
        if (!AppUpdater.IsInstalled)
        {
            if (!silent)
                MessageBox.Show(this, L.T("update.notInstalled", AppUpdater.RepositoryUrl + "/releases"),
                    L.T("update.title"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            var update = await AppUpdater.CheckAsync();
            pendingUpdate = update;
            if (update is null)
            {
                UpdateButton.Visibility = Visibility.Collapsed;
                if (!silent)
                    StatusText.Text = L.T("update.upToDate", AppUpdater.CurrentVersion);
                return;
            }

            string version = update.TargetFullRelease.Version.ToString();
            UpdateText.Text = L.T("update.button", version);
            UpdateButton.ToolTip = L.T("update.tip", version, AppUpdater.CurrentVersion);
            UpdateButton.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            if (!silent)
                StatusText.Text = L.T("update.checkFailed", ex.Message);
        }
    }

    private async void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (pendingUpdate is not { } update || updating || !ConfirmClose())
            return;

        updating = true;
        UpdateButton.IsEnabled = false;
        try
        {
            await AppUpdater.DownloadAsync(update, percent => Dispatcher.InvokeAsync(() =>
            {
                UpdateText.Text = L.T("update.downloading", percent);
            }));

            RememberWindowSize();
            SaveState();
            KeepQueue();
            Pause();
            AppUpdater.ApplyAndRestart(update); // chiude il programma e lo riapre aggiornato
        }
        catch (Exception ex)
        {
            ForgetQueue();
            updating = false;
            UpdateButton.IsEnabled = true;
            UpdateText.Text = L.T("update.button", update.TargetFullRelease.Version);
            StatusText.Text = L.T("update.failed", ex.Message);
        }
    }

    // ================================================================ trascinamento e tastiera

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (e.Handled)
            return; // la playlist gestisce da sé
        e.Effects = !Browser.IsDragSource && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Handled || Browser.IsDragSource)
            return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths)
            OpenArgument(paths[0]);
    }

    /// <summary>"&lt;" e "&gt;" come su YouTube (il carattere, non il tasto: funziona con ogni layout di tastiera).</summary>
    private void Window_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox)
            return;
        if (e.Text == ">")
            ChangeSpeed(+0.05);
        else if (e.Text == "<")
            ChangeSpeed(-0.05);
        else
            return;
        e.Handled = true;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Tasti multimediali: sempre, anche mentre si scrive.
        switch (e.Key)
        {
            case Key.MediaPlayPause:
                TogglePlay();
                e.Handled = true;
                return;
            case Key.MediaStop:
                Stop();
                e.Handled = true;
                return;
            case Key.MediaNextTrack:
                Next();
                e.Handled = true;
                return;
            case Key.MediaPreviousTrack:
                Previous();
                e.Handled = true;
                return;
        }

        if (Keyboard.FocusedElement is TextBox)
            return; // barra degli indirizzi: si sta scrivendo

        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

        // Nell'albero ←/→ aprono e chiudono i rami (come in Esplora risorse); basta un click sulla forma d'onda
        // per riportare le frecce all'editor. Ctrl+frecce vanno sempre all'editor.
        bool treeFocused = Browser.IsTreeFocused;

        switch (e.Key)
        {
            case Key.System when !ctrl && e.SystemKey is (Key.Left or Key.Right):
                JumpToClipEdge(e.SystemKey == Key.Left ? -1 : +1);
                break;
            case Key.Space when shift:
                if (AbButton.IsChecked != true)
                    ToggleAb();
                Play();
                break;
            case Key.Space:
                TogglePlay();
                break;
            case Key.Left when ctrl || !treeFocused:
                Step(-1, ctrl, shift);
                break;
            case Key.Right when ctrl || !treeFocused:
                Step(+1, ctrl, shift);
                break;
            case Key.Home when !treeFocused && !Playlist.HasFocus:
                ToStart();
                break;
            case Key.End when !treeFocused && !Playlist.HasFocus:
                ToEnd();
                break;
            case Key.Up when ctrl:
                ChangeVolume(+5);
                break;
            case Key.Down when ctrl:
                ChangeVolume(-5);
                break;
            case Key.M when ctrl:
                ToggleMute();
                break;
            case Key.H when !ctrl:
                SetHand(HandButton.IsChecked != true);
                break;
            case Key.Delete when Playlist.HasFocus:
                return; // la playlist toglie i brani selezionati
            case Key.Delete:
                DeleteSelection();
                break;
            case Key.Escape:
                WaveView.ClearSelection();
                break;
            case Key.O when ctrl:
                OpenFile_Click(this, e);
                break;
            case Key.I when ctrl:
                Split();
                break;
            case Key.J when ctrl:
                Join();
                break;
            case Key.D1 or Key.NumPad1 when ctrl:
                WaveView.ZoomBy(0.5);
                break;
            case Key.D3 or Key.NumPad3 when ctrl:
                WaveView.ZoomBy(2);
                break;
            case Key.E when ctrl:
                WaveView.ZoomToSelection();
                break;
            case Key.D0 or Key.NumPad0 when ctrl:
                WaveView.ZoomToFit();
                break;
            case Key.X when ctrl:
                _ = CopyAsync(cut: true);
                break;
            case Key.C when ctrl:
                _ = CopyAsync(cut: false);
                break;
            case Key.V when ctrl:
                Paste();
                break;
            case Key.Z when ctrl && shift:
            case Key.Y when ctrl:
                Redo();
                break;
            case Key.Z when ctrl:
                Undo();
                break;
            case Key.A when ctrl && !Playlist.HasFocus:
                SelectAll();
                break;
            case Key.S when ctrl:
                _ = SaveAsync(chooseFile: shift);
                break;
            case Key.R when ctrl:
                ToggleAb();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    // ================================================================ formattazione

    private static string FormatFrames(long frames, int sampleRate)
    {
        var t = TimeSpan.FromSeconds(frames / (double)sampleRate);
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss\.fff") : t.ToString(@"m\:ss\.fff");
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
