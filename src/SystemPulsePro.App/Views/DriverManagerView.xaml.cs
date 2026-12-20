using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SystemPulsePro.App.ViewModels;

namespace SystemPulsePro.App.Views;

public partial class DriverManagerView : UserControl
{
    public DriverManagerView()
    {
        InitializeComponent();
    }

    private DriverManagerViewModel? Vm => DataContext as DriverManagerViewModel;

    private async void OnImportPacksClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Select SDI Index or DriverPack Folder" };
        if (dlg.ShowDialog() == true && Vm is not null)
        {
            await Vm.ImportLocalDriverPacksAsync(dlg.FolderName);
        }
    }

    private async void OnInstallSelectedClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        var selected = Vm.AvailableUpdatesList.Where(x => x.IsSelectedForInstall).ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show("Select one or more compatible driver updates first.", "Driver Manager", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        bool hasHighRisk = selected.Any(x => x.IsHighRisk);
        bool hasGpu = selected.Any(x => x.Device.Category == Core.Models.DriverDeviceCategory.Graphics);
        bool hasActiveNet = selected.Any(x => x.Device.IsActiveNetworkAdapter);

        string warnings = string.Empty;
        if (hasHighRisk) warnings += "\n• WARNING: Selection includes a high-risk boot/chipset/security driver.";
        if (hasGpu) warnings += "\n• Graphics driver installation may briefly blank or flicker your display.";
        if (hasActiveNet) warnings += "\n• Active network adapter driver update may temporarily disconnect your network.";

        var confirm = MessageBox.Show(
            $"Install {selected.Count} selected driver package(s) sequentially?\n\nA backup of eligible third-party drivers will be attempted before installation. Windows UAC approval will be requested.{warnings}",
            "Confirm Driver Installation",
            MessageBoxButton.YesNo,
            hasHighRisk ? MessageBoxImage.Warning : MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        foreach (var item in selected)
        {
            await Vm.ExecuteInstallForDriverAsync(item, createBackup: true, userConfirmed: true, highRiskConfirmed: hasHighRisk);
        }
    }

    private async void OnRestoreBackupClick(object sender, RoutedEventArgs e)
    {
        if (Vm?.SelectedBackup is null) return;
        var confirm = MessageBox.Show(
            $"Restore backed-up driver '{Vm.SelectedBackup.DeviceName}' ({Vm.SelectedBackup.Version})?\n\nWindows UAC approval will be requested.",
            "Confirm Driver Restore",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm == MessageBoxResult.Yes)
            await Vm.RestoreSelectedBackupCommand.ExecuteAsync(null);
    }

    private async void OnDeleteBackupClick(object sender, RoutedEventArgs e)
    {
        if (Vm?.SelectedBackup is null) return;
        var confirm = MessageBox.Show(
            $"Permanently delete backup {Vm.SelectedBackup.BackupId} for '{Vm.SelectedBackup.DeviceName}'?",
            "Confirm Delete Backup",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm == MessageBoxResult.Yes)
            await Vm.DeleteSelectedBackupCommand.ExecuteAsync(null);
    }
}
