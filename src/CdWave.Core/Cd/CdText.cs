using System.Text;

namespace CdWave.Core.Cd;

/// <summary>Titolo e artista di una traccia (o, con numero 0, dell'album) dal CD-Text.</summary>
public sealed record CdTextEntry(string? Title, string? Performer, string? Songwriter, string? Composer);

/// <summary>
/// Le informazioni CD-Text del disco (non tutti i CD le hanno: molti CD stampati no).
/// Si leggono dal blocco 0, la prima lingua. Il numero di traccia 0 indica l'album.
/// </summary>
public sealed class CdText
{
    private const int PackSize = 18;
    private const byte PackTitle = 0x80;
    private const byte PackPerformer = 0x81;
    private const byte PackSongwriter = 0x82;
    private const byte PackComposer = 0x83;

    private readonly Dictionary<int, CdTextEntry> entries;

    internal CdText(Dictionary<int, CdTextEntry> entries) => this.entries = entries;

    public string? AlbumTitle => Get(0)?.Title;

    public string? AlbumPerformer => Get(0)?.Performer;

    public CdTextEntry? Get(int trackNumber) => entries.GetValueOrDefault(trackNumber);

    public bool IsEmpty => entries.Values.All(e => e.Title is null && e.Performer is null);

    /// <summary>
    /// Decodifica i pacchetti da 18 byte: tipo, numero di traccia, sequenza, blocco/posizione,
    /// 12 byte di testo, CRC. Il testo di un tipo è una sequenza di stringhe terminate da zero,
    /// una per traccia a partire dal numero indicato nel primo pacchetto; TAB = "come la precedente".
    /// </summary>
    public static CdText? Parse(ReadOnlySpan<byte> packs)
    {
        var texts = new Dictionary<byte, Dictionary<int, string>>();
        var streams = new Dictionary<byte, (int Track, List<byte> Bytes, List<int> Starts)>();

        for (int offset = 0; offset + PackSize <= packs.Length; offset += PackSize)
        {
            var pack = packs.Slice(offset, PackSize);
            byte type = pack[0];
            if (type is < 0x80 or > 0x8F)
                continue;
            int block = (pack[3] >> 4) & 0x07;
            bool doubleByte = (pack[3] & 0x80) != 0;
            if (block != 0 || doubleByte)
                continue; // solo la prima lingua, testo a 8 bit

            if (!streams.TryGetValue(type, out var stream))
            {
                stream = (pack[1] & 0x7F, new List<byte>(), new List<int>());
                streams[type] = stream;
            }

            stream.Bytes.AddRange(pack.Slice(4, 12).ToArray());
        }

        foreach (var (type, (firstTrack, bytes, _)) in streams)
        {
            var byTrack = new Dictionary<int, string>();
            int track = firstTrack;
            var current = new List<byte>();
            string? previous = null;
            foreach (byte b in bytes)
            {
                if (b != 0)
                {
                    current.Add(b);
                    continue;
                }

                if (current.Count > 0)
                {
                    string text = current.Count == 1 && current[0] == '\t' && previous is not null
                        ? previous
                        : Decode(current);
                    byTrack[track] = text;
                    previous = text;
                }

                current.Clear();
                track++;
            }

            texts[type] = byTrack;
        }

        if (texts.Count == 0)
            return null;

        var allTracks = texts.Values.SelectMany(t => t.Keys).Distinct();
        var entries = new Dictionary<int, CdTextEntry>();
        foreach (int t in allTracks)
        {
            entries[t] = new CdTextEntry(
                Value(texts, PackTitle, t), Value(texts, PackPerformer, t),
                Value(texts, PackSongwriter, t), Value(texts, PackComposer, t));
        }

        var result = new CdText(entries);
        return result.IsEmpty ? null : result;
    }

    private static string? Value(Dictionary<byte, Dictionary<int, string>> texts, byte type, int track) =>
        texts.TryGetValue(type, out var byTrack) && byTrack.TryGetValue(track, out var text) && !string.IsNullOrWhiteSpace(text)
            ? text.Trim()
            : null;

    /// <summary>Il CD-Text a 8 bit è ISO 8859-1 (Latin-1).</summary>
    private static string Decode(List<byte> bytes) => Encoding.Latin1.GetString(bytes.ToArray());
}
