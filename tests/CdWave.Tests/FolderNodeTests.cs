using CdWave.Player;
using CdWave.Player.Browser;

namespace CdWave.Tests;

/// <summary>L'albero delle cartelle quando i file cambiano: si aggiorna senza perdere selezione e rami aperti.</summary>
public sealed class FolderNodeTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("aap-prove-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private string Make(string relative)
    {
        string path = Path.Combine(folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        return path;
    }

    private static IEnumerable<string> Names(FolderNode node) => node.Children.Select(c => Path.GetFileName(c.Path)!);

    [Fact(DisplayName = "File aggiunti e tolti: gli altri nodi restano gli stessi, nell'ordine giusto")]
    public async Task Reload_keeps_nodes()
    {
        Make("Brano 2.mp3");
        string removed = Make("Brano 3.mp3");
        Make(@"Coro\Alba.mp3");
        var root = FolderNode.ForFolder(folder, "prova", null);
        await root.EnsureChildrenAsync();
        var (choir, second) = (root.Children[0], root.Children[1]);
        choir.IsExpanded = true;
        await choir.EnsureChildrenAsync();

        Make("Brano 1.mp3");
        Make("Brano 10.mp3");
        Make("Nuovo" + AudioSaver.TempMark + ".mp3"); // uno che si sta ancora scrivendo non si mostra
        File.Delete(removed);
        await root.ReloadAsync();

        Assert.Equal(["Coro", "Brano 1.mp3", "Brano 2.mp3", "Brano 10.mp3"], Names(root));
        Assert.Same(choir, root.Children[0]);
        Assert.Same(second, root.Children[2]);
        Assert.Equal(["Alba.mp3"], Names(choir));
    }

    [Fact(DisplayName = "Cartella rinominata: stesso nodo, stesso ramo aperto, percorsi nuovi e ordine nuovo")]
    public async Task Rename_keeps_the_branch()
    {
        Make(@"Alba\1.mp3");
        Make(@"Bosco\1.mp3");
        var root = FolderNode.ForFolder(folder, "prova", null);
        await root.EnsureChildrenAsync();
        var node = root.Children[0];
        node.IsExpanded = true;
        await node.EnsureChildrenAsync();
        var song = node.Children[0];

        Directory.Move(Path.Combine(folder, "Alba"), Path.Combine(folder, "Zefiro"));
        node.MoveTo(Path.Combine(folder, "Zefiro"));
        await root.ReloadAsync();

        Assert.Equal(["Bosco", "Zefiro"], Names(root));
        Assert.Same(node, root.Children[1]);
        Assert.Equal("Zefiro", node.Name);
        Assert.True(node.IsExpanded);
        Assert.Same(song, node.Children[0]);
        Assert.Equal(Path.Combine(folder, @"Zefiro\1.mp3"), song.Path);
        Make(@"Zefiro\2.mp3");
        await node.ReloadAsync(); // si rilegge dal percorso nuovo
        Assert.Equal(["1.mp3", "2.mp3"], Names(node));
    }

    [Fact(DisplayName = "Una cartella vuota che si riempie si può aprire; se si svuota la freccia sparisce")]
    public async Task Arrow_follows_content()
    {
        Directory.CreateDirectory(Path.Combine(folder, "Coro"));
        Make("x.mp3");
        var root = FolderNode.ForFolder(folder, "prova", null);
        await root.EnsureChildrenAsync();
        var node = root.Children[0];
        Assert.Empty(node.Children);

        string song = Make(@"Coro\1.mp3");
        await root.ReloadAsync();
        Assert.Same(node, root.Children[0]);
        await node.EnsureChildrenAsync();
        Assert.Equal(["1.mp3"], Names(node));

        File.Delete(song);
        await node.ReloadAsync();
        Assert.Empty(node.Children);
    }
}
