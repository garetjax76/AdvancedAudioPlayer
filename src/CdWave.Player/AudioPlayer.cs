using CdWave.Core.Editing;
using CdWave.Core.Playback;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace CdWave.Player;

/// <summary>
/// Riproduzione via WASAPI condiviso. Catena: brano montato → velocità (time-stretch) → volume → uscita.
/// <list type="bullet">
/// <item>Segue il dispositivo audio predefinito di Windows: se cambia (cuffie, altoparlanti…) passa subito al nuovo,
/// riprendendo dal punto che si stava sentendo.</item>
/// <item><see cref="PlayFrame"/> è il punto che si sta <i>sentendo</i>: la posizione di lettura meno l'audio già preparato
/// ma non ancora uscito dalla scheda (time-stretch e buffer del dispositivo).</item>
/// </list>
/// Va usato dal thread della UI.
/// </summary>
public sealed class AudioPlayer : IDisposable
{
    private const int LatencyMs = 80;

    private readonly SynchronizationContext? uiContext = SynchronizationContext.Current;
    private readonly DefaultDeviceWatcher? deviceWatcher;
    private WasapiOut? output;
    private TimeStretchSampleProvider? speedStage;
    private VolumeSampleProvider? volumeStage;
    private CountingWaveProvider? outputStage;
    private long deliveredAtOutputStart;
    private long seekAnchorFrame = -1;
    private long seekAnchorDelivered;
    private (long Start, long End)? loop;

    /// <summary>Il brano è arrivato alla fine e l'uscita si è fermata: la barra resta alla fine.</summary>
    private bool endedAtEnd;
    private double volume = 0.8;
    private double speed = 1.0;
    private bool muted;

    public AudioPlayer()
    {
        try
        {
            deviceWatcher = new DefaultDeviceWatcher(() => uiContext?.Post(_ => _ = OnDefaultDeviceChangedAsync(), null));
        }
        catch (Exception)
        {
            // notifiche non disponibili: si resta sul dispositivo iniziale
        }
    }

    /// <summary>Il brano è arrivato alla fine (non per Stop o cambio brano).</summary>
    public event Action? TrackEnded;

    /// <summary>La riproduzione è stata spostata a questo frame.</summary>
    public event Action<long>? Seeked;

    public WaveStream? Stream { get; private set; }

    public double Volume
    {
        get => volume;
        set
        {
            volume = Math.Clamp(value, 0, 1);
            ApplyVolume();
        }
    }

    public bool Muted
    {
        get => muted;
        set
        {
            muted = value;
            ApplyVolume();
        }
    }

    /// <summary>Velocità 0.25–2x senza cambiare intonazione. Vale anche per i brani successivi.</summary>
    public double Speed
    {
        get => speed;
        set
        {
            speed = Math.Clamp(value, TimeStretchSampleProvider.MinSpeed, TimeStretchSampleProvider.MaxSpeed);
            if (speedStage is not null)
                speedStage.Speed = speed;
        }
    }

    public bool IsPlaying => output?.PlaybackState == PlaybackState.Playing;

    public bool IsAtEnd => Stream is { } s && s.Position >= s.Length;

    /// <summary>Frame del brano che si sta sentendo in questo momento.</summary>
    public long PlayFrame
    {
        get
        {
            if (Stream is not { } s || speedStage is null || outputStage is null)
                return 0;
            if (endedAtEnd)
                return s.Length / s.WaveFormat.BlockAlign;

            long played = DevicePlayedFrames();
            if (seekAnchorFrame >= 0)
            {
                // Dopo un seek il dispositivo suona ancora l'audio vecchio già in coda: si mostra il punto scelto.
                if (deliveredAtOutputStart + played < seekAnchorDelivered)
                    return seekAnchorFrame;
                seekAnchorFrame = -1;
            }

            long readFrame = s.Position / s.WaveFormat.BlockAlign;
            long queued = Math.Max(0, outputStage.FramesDelivered - deliveredAtOutputStart - played);
            long frame = readFrame - speedStage.SourceLookahead - (long)(queued * speedStage.Speed);

            // In loop la lettura può essere già ripartita dall'inizio mentre si sente ancora la fine.
            if (loop is var (start, end) && frame < start && readFrame >= start)
                frame += end - start;
            return Math.Clamp(frame, 0, Math.Max(0, s.Length / s.WaveFormat.BlockAlign));
        }
    }

    /// <summary>Apre un nuovo stream e lo fa partire.</summary>
    public void Open(WaveStream stream)
    {
        Close();
        Stream = stream;
        speedStage = new TimeStretchSampleProvider(stream.ToSampleProvider()) { Speed = speed };
        volumeStage = new VolumeSampleProvider(speedStage);
        ApplyVolume();
        outputStage = new CountingWaveProvider(new SampleToWaveProvider(volumeStage));
        CreateOutput();
        output!.Play();
    }

    /// <summary>Chiude uscita e stream.</summary>
    public void Close()
    {
        DisposeOutput();
        speedStage = null;
        volumeStage = null;
        outputStage = null;
        loop = null;
        seekAnchorFrame = -1;
        endedAtEnd = false;
        Stream?.Dispose();
        Stream = null;
    }

    public void Play()
    {
        if (output is null || outputStage is null || output.PlaybackState == PlaybackState.Playing)
            return;

        // Dopo la fine del brano l'uscita è ferma: Windows ha svuotato la coda e azzerato il contatore del dispositivo.
        // Il conteggio riparte da qui, altrimenti la barra resterebbe ferma per tutta la durata del brano.
        // (Dalla pausa invece coda e contatore restano: non si tocca niente.)
        if (output.PlaybackState == PlaybackState.Stopped)
            deliveredAtOutputStart = outputStage.FramesDelivered;
        endedAtEnd = false;
        SilenceQueue(false);
        output.Play();
    }

    /// <summary>
    /// Pausa immediata. Il dispositivo ha già in coda un decimo di secondo di audio e lo suonerebbe fino in fondo:
    /// lo si zittisce, e la riproduzione torna a <paramref name="heardFrame"/> (il punto che si stava sentendo),
    /// da cui riparte.
    /// </summary>
    public void Pause(long heardFrame)
    {
        if (output?.PlaybackState != PlaybackState.Playing)
            return;
        SilenceQueue(true);
        output.Pause();
        SeekFrame(heardFrame);
    }

    /// <summary>Volume di questo solo flusso audio (non quello del programma): ha effetto anche sull'audio già in coda.</summary>
    private void SilenceQueue(bool silent)
    {
        try
        {
            if (output?.AudioStreamVolume is not { } volume)
                return;
            for (int channel = 0; channel < volume.ChannelCount; channel++)
                volume.SetChannelVolume(channel, silent ? 0 : 1);
        }
        catch (Exception)
        {
            // il dispositivo non lo permette: la coda si sente fino in fondo
        }
    }

    public void SeekFrame(long frame)
    {
        if (Stream is not { } s || outputStage is null)
            return;
        long bytes = Math.Clamp(frame * s.WaveFormat.BlockAlign, 0, s.Length);
        bytes -= bytes % s.WaveFormat.BlockAlign;
        s.Position = bytes;
        endedAtEnd = false;
        speedStage?.Reset(); // l'audio già preso dal time-stretch è della posizione vecchia
        seekAnchorFrame = bytes / s.WaveFormat.BlockAlign;
        seekAnchorDelivered = outputStage.FramesDelivered;
        Seeked?.Invoke(seekAnchorFrame);
    }

    /// <summary>Ripete [start, end) (A-B, oppure tutto il brano con "ripeti brano"); null = niente loop.</summary>
    public void SetLoop(long? start, long? end)
    {
        loop = start is { } s && end is { } e && e > s ? (s, e) : null;
        if (Stream is TimelineWaveStream stream)
            stream.SetLoop(start, end);
    }

    // ------------------------------------------------------------------ uscita audio

    private void CreateOutput()
    {
        output = new WasapiOut(AudioClientShareMode.Shared, true, LatencyMs); // dispositivo predefinito, event sync
        output.PlaybackStopped += OnPlaybackStopped;
        output.Init(outputStage);
        deliveredAtOutputStart = outputStage!.FramesDelivered;
    }

    private void DisposeOutput()
    {
        if (output is null)
            return;
        output.PlaybackStopped -= OnPlaybackStopped;
        output.Stop();
        output.Dispose();
        output = null;
    }

    private long DevicePlayedFrames()
    {
        try
        {
            if (output is null || outputStage is null)
                return 0;
            double seconds = output.GetPosition() / (double)output.OutputWaveFormat.AverageBytesPerSecond;
            return (long)(seconds * outputStage.WaveFormat.SampleRate);
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        if (!ReferenceEquals(sender, output))
            return;
        if (e.Exception is not null)
        {
            ReopenOutput(); // dispositivo scollegato: si passa a quello nuovo
            return;
        }

        endedAtEnd = true;
        TrackEnded?.Invoke();
    }

    private async Task OnDefaultDeviceChangedAsync()
    {
        await Task.Delay(300); // Windows manda più notifiche di fila e il dispositivo nuovo deve essere pronto
        if (outputStage is null)
            return;
        ReopenOutput();
    }

    /// <summary>Ricrea l'uscita sul dispositivo predefinito attuale, ripartendo dal punto che si stava sentendo.</summary>
    public void ReopenOutput()
    {
        if (outputStage is null)
            return;
        bool wasPlaying = IsPlaying;
        long frame = PlayFrame;
        try
        {
            DisposeOutput();
            SeekFrame(frame);
            CreateOutput();
            if (wasPlaying)
                output!.Play();
        }
        catch (Exception)
        {
            // nessun dispositivo disponibile in questo momento
        }
    }

    private void ApplyVolume()
    {
        if (volumeStage is not null)
            volumeStage.Volume = muted ? 0f : (float)(volume * volume);
    }

    public void Dispose()
    {
        Close();
        deviceWatcher?.Dispose();
    }

    /// <summary>Conta i frame consegnati al dispositivo (per sapere quanti sono ancora in coda).</summary>
    private sealed class CountingWaveProvider(IWaveProvider source) : IWaveProvider
    {
        private long bytes;

        public WaveFormat WaveFormat => source.WaveFormat;

        public long FramesDelivered => Interlocked.Read(ref bytes) / WaveFormat.BlockAlign;

        public int Read(byte[] buffer, int offset, int count)
        {
            int n = source.Read(buffer, offset, count);
            Interlocked.Add(ref bytes, n);
            return n;
        }
    }

    /// <summary>Notifiche di Windows sul cambio del dispositivo audio predefinito.</summary>
    private sealed class DefaultDeviceWatcher : IMMNotificationClient, IDisposable
    {
        private readonly MMDeviceEnumerator enumerator = new();
        private readonly Action onChanged;

        public DefaultDeviceWatcher(Action onChanged)
        {
            this.onChanged = onChanged;
            enumerator.RegisterEndpointNotificationCallback(this);
        }

        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            if (flow == DataFlow.Render && role == Role.Multimedia)
                onChanged();
        }

        public void OnDeviceStateChanged(string deviceId, DeviceState newState)
        {
        }

        public void OnDeviceAdded(string pwstrDeviceId)
        {
        }

        public void OnDeviceRemoved(string deviceId)
        {
        }

        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
        {
        }

        public void Dispose()
        {
            try
            {
                enumerator.UnregisterEndpointNotificationCallback(this);
            }
            catch (Exception)
            {
            }

            enumerator.Dispose();
        }
    }
}
