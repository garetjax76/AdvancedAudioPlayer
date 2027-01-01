using System.IO;
using System.Windows;
using CdWave.Core.Localization;

namespace CdWave.Player;

public enum ExistingFileChoice
{
    Cancel,

    /// <summary>"Brano (1).mp3": quello che c'era resta com'è.</summary>
    Number,

    Overwrite,
}

/// <summary>Un file con quel nome c'è già: si aggiunge un numero, si sovrascrive o si annulla.</summary>
public partial class ExistingFilesWindow : Window
{
    private const int MaxNames = 4;

    private ExistingFileChoice choice = ExistingFileChoice.Cancel;

    private ExistingFilesWindow(IReadOnlyList<string> existing)
    {
        InitializeComponent();
        if (existing.Count == 1)
        {
            MessageText.Text = L.T("exists.one", Path.GetFileName(existing[0]));
            FilesText.Text = Path.GetDirectoryName(existing[0]);
            NumberButton.Content = L.T("exists.saveAs", Path.GetFileName(TrackNames.Numbered(existing[0], File.Exists)));
            return;
        }

        MessageText.Text = L.N("exists.many", existing.Count);
        FilesText.Text = string.Join("\n", existing.Take(MaxNames).Select(Path.GetFileName))
                         + (existing.Count > MaxNames ? "\n" + L.N("exists.more", existing.Count - MaxNames) : "");
        NumberButton.Content = L.T("exists.number");
        OverwriteButton.Content = L.T("exists.overwriteAll");
    }

    /// <summary>Chiede una volta sola, anche per più file. Da non chiamare se l'elenco è vuoto.</summary>
    public static ExistingFileChoice Ask(Window owner, IReadOnlyList<string> existing)
    {
        var window = new ExistingFilesWindow(existing) { Owner = owner };
        window.ShowDialog();
        return window.choice;
    }

    private void Number_Click(object sender, RoutedEventArgs e) => Choose(ExistingFileChoice.Number);

    private void Overwrite_Click(object sender, RoutedEventArgs e) => Choose(ExistingFileChoice.Overwrite);

    private void Choose(ExistingFileChoice value)
    {
        choice = value;
        Close();
    }
}
