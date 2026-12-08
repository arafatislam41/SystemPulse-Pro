using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;

namespace SystemPulsePro.Setup;

public partial class SetupWindow : Window
{
    private SetupActionMode _mode;
    private readonly string _targetDir;
    private bool _completed;

    public SetupWindow(SetupActionMode requestedMode, string? customDir)
    {
        InitializeComponent();

        var existing = InstallerEngine.DetectExistingInstallation(customDir);
        _targetDir = customDir
                     ?? existing.InstalledPath
                     ?? InstallerEngine.DefaultInstallDir;

        if (requestedMode == SetupActionMode.Uninstall)
        {
            ConfigureUninstallUi();
            return;
        }

        InstallDirBox.Text = _targetDir;

        if (requestedMode == SetupActionMode.Repair)
        {
            _mode = SetupActionMode.Repair;
            HeaderTitle.Text = $"Repair SystemPulse Pro v{InstallerEngine.AppVersion}";
            ExistingInstallBanner.Visibility = Visibility.Visible;
            ExistingInstallText.Text = $"Repair mode: re-extracts intact v{InstallerEngine.AppVersion} binaries & Smartmontools while preserving your settings and telemetry history.";
            ActionBtn.Content = "Repair Now";
            SwitchUninstallBtn.Visibility = Visibility.Visible;
        }
        else if (existing.IsInstalled)
        {
            bool sameVersion = string.Equals(existing.InstalledVersion, InstallerEngine.AppVersion, StringComparison.OrdinalIgnoreCase);
            _mode = sameVersion ? SetupActionMode.Repair : SetupActionMode.Upgrade;
            HeaderTitle.Text = sameVersion
                ? $"Maintain SystemPulse Pro v{InstallerEngine.AppVersion}"
                : $"Upgrade SystemPulse Pro to v{InstallerEngine.AppVersion}";
            ExistingInstallBanner.Visibility = Visibility.Visible;
            ExistingInstallText.Text = sameVersion
                ? $"SystemPulse Pro v{existing.InstalledVersion} is already installed at {existing.InstalledPath}. You can Repair binaries or Uninstall cleanly."
                : $"Existing SystemPulse Pro v{existing.InstalledVersion} detected. Upgrading preserves your settings and SQLite telemetry history.";
            ActionBtn.Content = sameVersion ? $"Repair v{InstallerEngine.AppVersion}" : $"Upgrade to v{InstallerEngine.AppVersion}";
            SwitchUninstallBtn.Visibility = Visibility.Visible;
            if (!sameVersion)
                RepairBtn.Visibility = Visibility.Visible;
        }
        else
        {
            _mode = SetupActionMode.CleanInstall;
            HeaderTitle.Text = $"Install SystemPulse Pro v{InstallerEngine.AppVersion}";
            ActionBtn.Content = "Install";
        }
    }

    private void ConfigureUninstallUi()
    {
        _mode = SetupActionMode.Uninstall;
        Title = "Uninstall SystemPulse Pro";
        HeaderTitle.Text = "Uninstall SystemPulse Pro";
        HeaderSubtitle.Text = $"Cleanly remove SystemPulse Pro, shortcuts, and Windows Apps & Features registration ({InstallerEngine.Copyright}).";
        ExistingInstallBanner.Visibility = Visibility.Collapsed;
        InstallPanel.Visibility = Visibility.Collapsed;
        UninstallPanel.Visibility = Visibility.Visible;
        RepairBtn.Visibility = Visibility.Collapsed;
        SwitchUninstallBtn.Visibility = Visibility.Collapsed;
        UninstallPathText.Text = $"Installation directory to remove:\n{_targetDir}";
        ActionBtn.Content = "Uninstall";
        ActionBtn.Background = new SolidColorBrush(Color.FromRgb(220, 38, 38));
    }

    private void OnSwitchUninstallClick(object sender, RoutedEventArgs e) => ConfigureUninstallUi();

    private async void OnRepairClick(object sender, RoutedEventArgs e)
    {
        _mode = SetupActionMode.Repair;
        await ExecuteActionAsync();
    }

    private async void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (_completed)
        {
            Close();
            return;
        }

        await ExecuteActionAsync();
    }

    private async Task ExecuteActionAsync()
    {
        ActionBtn.IsEnabled = false;
        CancelBtn.IsEnabled = false;
        RepairBtn.IsEnabled = false;
        SwitchUninstallBtn.IsEnabled = false;

        var progress = new Progress<(double Percent, string Status)>(p =>
        {
            SetupProgress.Value = p.Percent;
            StatusText.Text = p.Status;
        });

        try
        {
            if (_mode == SetupActionMode.Uninstall)
            {
                await InstallerEngine.UninstallAsync(_targetDir, RemoveDataCheck.IsChecked == true, unregisterKey: true, progress);
            }
            else
            {
                var dir = InstallDirBox.Text.Trim();
                await InstallerEngine.InstallOrRepairAsync(
                    dir,
                    _mode,
                    StartMenuCheck.IsChecked == true,
                    DesktopCheck.IsChecked == true,
                    registerUninstallKey: true,
                    progress);

                if (LaunchCheck.IsChecked == true)
                {
                    var exe = Path.Combine(dir, "SystemPulsePro.exe");
                    if (File.Exists(exe))
                        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = dir });
                }
            }

            _completed = true;
            ActionBtn.Content = "Finish";
            ActionBtn.IsEnabled = true;
            CancelBtn.IsEnabled = true;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Error: {ex.Message}";
            ActionBtn.IsEnabled = true;
            CancelBtn.IsEnabled = true;
            RepairBtn.IsEnabled = true;
            SwitchUninstallBtn.IsEnabled = true;
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
