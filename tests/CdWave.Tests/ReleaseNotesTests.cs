using CdWave.Player;

namespace CdWave.Tests;

/// <summary>Le novità mostrate nel programma (menu ? → Novità).</summary>
public class ReleaseNotesTests
{
    [Fact(DisplayName = "La versione attuale ha le sue note, e sono le prime della lista")]
    public void Current_version_has_notes()
    {
        var version = typeof(ReleaseNotes).Assembly.GetName().Version!;
        Assert.Equal(new Version(version.Major, version.Minor, version.Build), ReleaseNotes.LoadAll()[0].Version);
    }

    [Fact(DisplayName = "Ogni versione ha un titolo e almeno una voce")]
    public void Every_version_is_readable() => Assert.All(ReleaseNotes.LoadAll(), notes =>
    {
        Assert.NotEmpty(notes.Title);
        Assert.NotEmpty(notes.Items);
        Assert.All(notes.Items, item => Assert.Equal(0, item.Split("**").Length % 2 - 1)); // grassetti chiusi
    });
}
