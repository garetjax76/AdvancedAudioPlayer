using System.Windows;
using CdWave.Core.Localization;
using CdWave.Player.Shell;

namespace CdWave.Player;

public partial class WindowsIntegrationWindow : Window
{
    public WindowsIntegrationWindow()
    {
        InitializeComponent();
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        bool registered = ShellIntegration.IsRegistered;
        StatusText.Text = registered ? "✔ " + L.T("windows.registered") : L.T("windows.notRegistered");
        PathText.Text = ShellIntegration.ExecutablePath;
        WarningText.Visibility = ShellIntegration.IsRunningFromBuildFolder ? Visibility.Visible : Visibility.Collapsed;
        RegisterButton.Content = registered ? L.T("windows.registerAgain") : L.T("windows.register");
        UnregisterButton.IsEnabled = registered;
    }

    private void Register_Click(object sender, RoutedEventArgs e) => Run(ShellIntegration.Register);

    private void Unregister_Click(object sender, RoutedEventArgs e) => Run(ShellIntegration.Unregister);

    private void AutoPlay_Click(object sender, RoutedEventArgs e) => Run(ShellIntegration.OpenAutoPlaySettings);

    private void DefaultApps_Click(object sender, RoutedEventArgs e) => Run(ShellIntegration.OpenDefaultAppsSettings);

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Run(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        UpdateStatus();
    }
}
