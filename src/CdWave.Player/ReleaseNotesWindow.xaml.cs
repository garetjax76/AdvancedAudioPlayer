using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using CdWave.Core.Localization;

namespace CdWave.Player;

/// <summary>Menu ? → Novità: cosa è cambiato nell'ultima versione e, più sotto, nelle precedenti.</summary>
public partial class ReleaseNotesWindow : Window
{
    private static readonly Brush VersionBrush = new SolidColorBrush(Color.FromRgb(0x7D, 0xEB, 0xA8));
    private static readonly Brush TextBrush = new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8));
    private static readonly Brush StrongBrush = Brushes.White;
    private static readonly Brush LineBrush = new SolidColorBrush(Color.FromRgb(0x44, 0x44, 0x44));

    public ReleaseNotesWindow()
    {
        InitializeComponent();
        bool latest = true;
        foreach (var notes in ReleaseNotes.LoadAll())
        {
            AddVersion(notes, latest);
            latest = false;
        }
    }

    private void AddVersion(ReleaseNotes notes, bool latest)
    {
        if (!latest)
            NotesPanel.Children.Add(new Border { Height = 1, Background = LineBrush, Margin = new Thickness(0, 8, 0, 14) });

        NotesPanel.Children.Add(new TextBlock { Text = L.T("about.version", notes.Version), Foreground = VersionBrush, FontWeight = FontWeights.SemiBold });
        NotesPanel.Children.Add(new TextBlock
        {
            Text = notes.Title,
            FontSize = latest ? 18 : 14,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 8),
        });

        foreach (string item in notes.Items)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
            var bullet = new TextBlock { Text = "•", Foreground = VersionBrush, Width = 14 };
            DockPanel.SetDock(bullet, Dock.Left);
            row.Children.Add(bullet);
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = TextBrush };
            AddFormatted(text.Inlines, item);
            row.Children.Add(text);
            NotesPanel.Children.Add(row);
        }
    }

    /// <summary>Il poco Markdown usato nelle note: **grassetto** e `nome di file`.</summary>
    private static void AddFormatted(InlineCollection inlines, string text)
    {
        foreach (string part in Regex.Split(text, @"(\*\*.+?\*\*|`.+?`)"))
        {
            if (part.Length > 4 && part.StartsWith("**", StringComparison.Ordinal) && part.EndsWith("**", StringComparison.Ordinal))
                inlines.Add(new Run(part[2..^2]) { FontWeight = FontWeights.SemiBold, Foreground = StrongBrush });
            else if (part.Length > 2 && part[0] == '`' && part[^1] == '`')
                inlines.Add(new Run(part[1..^1]) { FontFamily = new FontFamily("Consolas") });
            else if (part.Length > 0)
                inlines.Add(new Run(part));
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
