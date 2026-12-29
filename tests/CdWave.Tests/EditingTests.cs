using System.Runtime.InteropServices;
using CdWave.Core.Audio;
using CdWave.Core.Editing;
using CdWave.Core.Peaks;
using CdWave.Core.Playback;
using NAudio.Wave;

namespace CdWave.Tests;

/// <summary>Montaggio e lettura del brano. Ogni campione vale il suo numero di frame: si vede subito se qualcosa è fuori posto.</summary>
public class EditingTests
{
    internal static MemoryAudioSource Ramp(int frames) => new(Enumerable.Range(0, frames).Select(i => (float)i).ToArray(), 44100, 1);

    private static float[] ReadAll(TimelineLayout layout)
    {
        var data = new float[layout.Length];
        Assert.Equal(data.Length, layout.Read(0, data, 1));
        return data;
    }

    private static float[] Read(WaveStream stream, int frames)
    {
        var bytes = new byte[frames * 4];
        int read = stream.Read(bytes, 0, bytes.Length);
        return MemoryMarshal.Cast<byte, float>(bytes.AsSpan(0, read)).ToArray();
    }

    [Fact(DisplayName = "Dividere e unire non cambia l'audio")]
    public void Split_and_join_keep_the_audio()
    {
        var layout = TimelineLayout.FromSource(Ramp(1000));
        var split = layout.Split([300, 700]);
        Assert.Equal([300L, 400L, 300L], split.Clips.Select(c => c.Length));
        Assert.Equal(ReadAll(layout), ReadAll(split));
        var joined = split.Join(0, 1000);
        Assert.Single(joined.Clips);
        Assert.Equal(ReadAll(layout), ReadAll(joined));
    }

    [Fact(DisplayName = "Accorciare un troncone lascia silenzio, unire lo conserva")]
    public void Trim_leaves_silence()
    {
        var layout = TimelineLayout.FromSource(Ramp(1000)).Split([500]).TrimClip(1, ClipEdge.Start, 600).Layout;
        var data = ReadAll(layout);
        Assert.Equal(499, data[499]);
        Assert.All(data[500..600], v => Assert.Equal(0, v));
        Assert.Equal(600, data[600]);
        Assert.Equal(data, ReadAll(layout.Join(0, 1000)));
    }

    [Fact(DisplayName = "Spostare il punto di divisione non sposta l'audio")]
    public void Moving_a_split_keeps_the_audio()
    {
        var layout = TimelineLayout.FromSource(Ramp(1000)).Split([500]);
        var (moved, position) = layout.MoveSplit(0, 650);
        Assert.Equal(650, position);
        Assert.Equal([650L, 350L], moved.Clips.Select(c => c.Length));
        Assert.Equal(ReadAll(layout), ReadAll(moved));
    }

    [Fact(DisplayName = "Tagliare e annullare riporta il brano com'era")]
    public void Undo_restores()
    {
        var timeline = new EditTimeline(Ramp(1000));
        var before = ReadAll(timeline.Layout);
        timeline.Delete(200, 400);
        Assert.Equal(800, timeline.FrameCount);
        Assert.Equal(400, ReadAll(timeline.Layout)[200]);
        Assert.True(timeline.Undo());
        Assert.Equal(before, ReadAll(timeline.Layout));
        Assert.False(timeline.IsModified);
    }

    [Fact(DisplayName = "Alt+frecce: ogni divisione una volta, e con uno spazio prima la fine poi l'inizio")]
    public void Clip_edges_in_order()
    {
        var layout = TimelineLayout.FromSource(Ramp(1000)).Split([100, 300, 500]).TrimClip(2, ClipEdge.Start, 400).Layout;
        var forward = new List<long>();
        for (long? at = layout.NextClipEdge(0, +1); at is { } edge; at = layout.NextClipEdge(edge, +1))
            forward.Add(edge);
        Assert.Equal([100L, 300L, 400L, 500L, 1000L], forward);
        var back = new List<long>();
        for (long? at = layout.NextClipEdge(1000, -1); at is { } edge; at = layout.NextClipEdge(edge, -1))
            back.Add(edge);
        Assert.Equal([500L, 400L, 300L, 100L, 0L], back);
    }

    [Fact(DisplayName = "La ripetizione A-B è esatta al campione")]
    public void Loop_is_sample_exact()
    {
        var stream = new TimelineWaveStream(new EditTimeline(Ramp(1000)));
        stream.SetLoop(200, 300);
        stream.Position = 250 * 4;
        var expected = Enumerable.Range(250, 50).Concat(Enumerable.Range(200, 100)).Concat(Enumerable.Range(200, 30)).Select(i => (float)i);
        Assert.Equal(expected, Read(stream, 180));
    }

    [Fact(DisplayName = "Se il CD è in ritardo si sente silenzio e la posizione aspetta")]
    public void Waits_for_missing_data()
    {
        var source = new SlowSource(Ramp(1000)) { Available = 100 };
        var stream = new TimelineWaveStream(new EditTimeline(source));
        var data = Read(stream, 150);
        Assert.Equal(150, data.Length);
        Assert.Equal(99, data[99]);
        Assert.All(data[100..], v => Assert.Equal(0, v));
        Assert.True(stream.IsBuffering);
        Assert.Equal(100 * 4, stream.Position);
        source.Available = 1000;
        Assert.Equal(100, Read(stream, 10)[0]);
        Assert.False(stream.IsBuffering);
    }

    [Theory(DisplayName = "A 1x l'audio passa identico; alle altre velocità cambia solo la durata")]
    [InlineData(1.0)]
    [InlineData(0.5)]
    [InlineData(2.0)]
    public void Time_stretch_length(double speed)
    {
        const int frames = 44100 * 4;
        var tone = Enumerable.Range(0, frames).Select(i => (float)(0.5 * Math.Sin(i * 0.05))).ToArray();
        var stream = new TimelineWaveStream(new EditTimeline(new MemoryAudioSource(tone, 44100, 1)));
        var stretch = new TimeStretchSampleProvider(stream.ToSampleProvider()) { Speed = speed };
        var output = new List<float>();
        var buffer = new float[4096];
        for (int read; (read = stretch.Read(buffer, 0, buffer.Length)) > 0;)
            output.AddRange(buffer.Take(read));

        if (speed == 1)
            Assert.Equal(tone, output);
        else
            Assert.InRange(output.Count / (frames / speed), 0.97, 1.03);
        Assert.InRange(output.Max(), 0.45f, 0.56f);
    }

    /// <summary>Una sorgente ancora in lettura: dà solo i primi <see cref="Available"/> frame.</summary>
    internal sealed class SlowSource(MemoryAudioSource inner) : IAudioSource
    {
        public long Available { get; set; }

        public int SampleRate => inner.SampleRate;

        public int Channels => inner.Channels;

        public long FrameCount => inner.FrameCount;

        public PeakData Peaks => inner.Peaks;

        public bool IsFullyLoaded => Available >= FrameCount;

        public double LoadProgress => Available / (double)FrameCount;

        public Exception? Error => null;

        public int Read(long frame, Span<float> destination)
        {
            int frames = (int)Math.Clamp(Available - frame, 0, destination.Length / Channels);
            return inner.Read(frame, destination[..(frames * Channels)]);
        }

        public void Prioritize(long frame)
        {
        }

        public bool IsRangeLoaded(long frame, long count) => frame + count <= Available;

        public void Dispose()
        {
        }
    }
}
