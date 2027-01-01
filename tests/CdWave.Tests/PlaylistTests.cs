using System.Text;
using CdWave.Player;
using CdWave.Player.Playlists;

namespace CdWave.Tests;

/// <summary>Playlist M3U: lettura, scrittura e passaggio da un PC all'altro; percorsi che cambiano.</summary>
public sealed class PlaylistTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("aap-prove-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private static string? First(string line, string playlistFolder, params string[] existing) =>
        M3u.Parse(line, playlistFolder, p => existing.Contains(p, StringComparer.OrdinalIgnoreCase), @"C:\Users\elisa", ['E']).FirstOrDefault()?.FilePath;

    [Theory(DisplayName = "Playlist portata su un altro PC: i brani si ritrovano")]
    [InlineData(@"C:\Users\carlo\Music\Coro\1.mp3", @"D:\da Carlo\Coro\1.mp3")] // cartella dei brani accanto alla playlist
    [InlineData(@"C:\Users\carlo\Music\Coro\1.mp3", @"D:\da Carlo\1.mp3")] // brani e playlist tutti insieme
    [InlineData(@"C:\Users\carlo\Music\Coro\1.mp3", @"C:\Users\elisa\Music\Coro\1.mp3")] // stessa cartella Musica, altro utente
    [InlineData(@"F:\Coro\1.mp3", @"D:\Coro\1.mp3")] // chiavetta con un'altra lettera
    [InlineData(@"Coro\1.mp3", @"D:\da Carlo\Coro\1.mp3")]
    public void Found_on_another_pc(string line, string expected) => Assert.Equal(expected, First(line, @"D:\da Carlo", expected));

    [Fact(DisplayName = "Se il file è dove dice la playlist, non si cerca altrove; se non c'è da nessuna parte, resta il percorso scritto")]
    public void Original_path_first()
    {
        Assert.Equal(@"C:\a\1.mp3", First(@"C:\a\1.mp3", @"D:\p", @"C:\a\1.mp3", @"D:\p\1.mp3"));
        Assert.Equal(@"C:\a\1.mp3", First(@"C:\a\1.mp3", @"D:\p"));
    }

    [Fact(DisplayName = "Tracce CD: se qui il lettore ha un'altra lettera si usa la sua; le radio su Internet si saltano")]
    public void Cd_and_urls()
    {
        var items = M3u.Parse("#EXTM3U\n#EXTINF:125,Coro – Uno\ncdda://D:/3\nhttp://radio.example/stream\nfile:///C:/Musica/Due%20tre.mp3\n", @"C:\p", _ => true, "", ['E']);
        Assert.Equal(2, items.Count);
        Assert.Equal(('E', 3, "Coro – Uno", TimeSpan.FromSeconds(125)), (items[0].CdLetter, items[0].CdTrack, items[0].Title, items[0].Duration));
        Assert.Equal(@"C:\Musica\Due tre.mp3", items[1].FilePath);
    }

    [Fact(DisplayName = "Salvata e riletta è la stessa; le .m3u vecchie, non UTF-8, conservano gli accenti")]
    public void Round_trip()
    {
        string song = Path.Combine(folder, "Perché no.mp3"), list = Path.Combine(folder, "lista.m3u8");
        File.WriteAllText(song, "");
        M3u.Save(list, [PlaylistItem.ForFile(song, "Perché no", TimeSpan.FromSeconds(61)), PlaylistItem.ForCd('E', 2, "Due")]);
        var loaded = M3u.Load(list);
        Assert.Equal([song, null], loaded.Select(i => i.FilePath));
        Assert.Equal(["Perché no", "Due"], loaded.Select(i => i.Title));

        string old = Path.Combine(folder, "vecchia.m3u");
        File.WriteAllBytes(old, CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetBytes("Perché no.mp3\r\n"));
        Assert.Equal(song, Assert.Single(M3u.Load(old)).FilePath);
    }

    [Theory(DisplayName = "Percorsi che cambiano nome")]
    [InlineData(@"C:\m\Coro\1.mp3", @"C:\m\Coro", @"C:\m\Cori", @"C:\m\Cori\1.mp3")]
    [InlineData(@"C:\m\Coro\1.mp3", @"C:\M\coro\1.MP3", @"C:\m\Coro\uno.mp3", @"C:\m\Coro\uno.mp3")]
    [InlineData(@"C:\m\Coro 2\1.mp3", @"C:\m\Coro", @"C:\m\Cori", null)] // il nome inizia uguale, ma è un'altra cartella
    public void Path_changes(string path, string oldPath, string newPath, string? expected) =>
        Assert.Equal(expected, PathChange.Apply(path, oldPath, newPath));

    [Fact(DisplayName = "Un cambio di nome vale solo se è successo davvero e non è finito nel Cestino")]
    public void Path_change_happened()
    {
        string now = Path.Combine(folder, "ora.mp3"), before = Path.Combine(folder, "prima.mp3");
        File.WriteAllText(now, "");
        Assert.True(PathChange.Happened(before, now));
        Assert.True(PathChange.Happened(Path.Combine(folder, "ORA.mp3"), now)); // solo maiuscole
        File.WriteAllText(before, ""); // un programma ha rimesso subito un file al suo posto
        Assert.False(PathChange.Happened(before, now));
    }

    [Fact(DisplayName = "Un brano rinominato cambia titolo solo se il titolo era il nome del file")]
    public void Item_follows_the_file()
    {
        var plain = PlaylistItem.ForFile(@"C:\m\Uno.mp3");
        var tagged = PlaylistItem.ForFile(@"C:\m\Uno.mp3", "Coro – Alba");
        plain.MoveTo(@"C:\m\Due.mp3");
        tagged.MoveTo(@"C:\m\Due.mp3");
        Assert.Equal(("Due", "Coro – Alba", @"C:\m\Due.mp3"), (plain.Title, tagged.Title, tagged.FilePath));
    }
}
