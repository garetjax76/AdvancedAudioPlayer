using CdWave.Player.Shell;
using Microsoft.Win32;

namespace CdWave.Tests;

/// <summary>"Apri con" e App predefinite, in una chiave di prova: il registro vero non si tocca.</summary>
public sealed class ShellIntegrationTests : IDisposable
{
    private const string TestKey = @"Software\AAP.Prove";

    public ShellIntegrationTests() => ShellIntegration.Root = Registry.CurrentUser.CreateSubKey(TestKey);

    public void Dispose()
    {
        ShellIntegration.Root.Dispose();
        ShellIntegration.Root = Registry.CurrentUser;
        Registry.CurrentUser.DeleteSubKeyTree(TestKey, throwOnMissingSubKey: false);
    }

    private static object? Value(string key, string name)
    {
        using var opened = ShellIntegration.Root.OpenSubKey(key);
        return opened?.GetValue(name);
    }

    [Fact(DisplayName = "Le playlist si aprono con AAP come i file audio, e togliendo la registrazione non resta niente")]
    public void Playlists_are_registered()
    {
        ShellIntegration.Register();
        foreach (string extension in new[] { ".m3u8", ".m3u" })
        {
            Assert.NotNull(Value($@"Software\Classes\{extension}\OpenWithProgids", "AAP.Playlist"));
            Assert.Equal("AAP.Playlist", Value(@"Software\AAP\Capabilities\FileAssociations", extension));
        }

        Assert.Equal("AAP.AudioFile", Value(@"Software\AAP\Capabilities\FileAssociations", ".mp3"));
        Assert.EndsWith("\"%1\"", (string)Value(@"Software\Classes\AAP.Playlist\shell\open\command", "")!);

        ShellIntegration.Unregister();
        Assert.False(ShellIntegration.IsRegistered);
        Assert.Null(Value(@"Software\Classes\.m3u8\OpenWithProgids", "AAP.Playlist"));
        Assert.Null(Value(@"Software\Classes\AAP.Playlist\shell\open\command", ""));
    }

    [Fact(DisplayName = "Chi era già registrato riceve le playlist da solo; chi non lo era resta com'è")]
    public void Old_registration_is_completed()
    {
        ShellIntegration.RefreshRegistration();
        Assert.False(ShellIntegration.IsRegistered);

        ShellIntegration.Register();
        ShellIntegration.Root.DeleteSubKeyTree(@"Software\Classes\AAP.Playlist"); // com'era con la 1.2.3
        using (var app = ShellIntegration.Root.OpenSubKey(@"Software\AAP", writable: true))
            app!.DeleteValue("Registration");
        ShellIntegration.RefreshRegistration();
        Assert.NotNull(Value(@"Software\Classes\AAP.Playlist\shell\open\command", ""));
    }
}
