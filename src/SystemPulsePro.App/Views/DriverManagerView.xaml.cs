using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SystemPulsePro.App.ViewModels;
using SystemPulsePro.Core.Drivers;
using SystemPulsePro.Core.Models;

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
            await Vm.ImportLocalDriverPacksAsync(dlg.FolderName);
    }

    private async void OnDownloadSelectedClick(object sender, RoutedEventArgs e)
    {
        await RunBatchActionAsync(prepareForInstall: false);
    }

    private async void OnDownloadAndInstallClick(object sender, RoutedEventArgs e)
    {
        await RunBatchActionAsync(prepareForInstall: true);
    }

    private async Task RunBatchActionAsync(bool prepareForInstall)
    {
        if (Vm is null) return;
        var selected = Vm.GetAllSelectedDrivers();
        if (selected.Count == 0)
        {
            MessageBox.Show("Select one or more driver updates first.", "Driver Manager", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var plan = Vm.BuildBatchPlanForSelection(selected);
        var sb = new StringBuilder();
        sb.AppendLine(prepareForInstall
            ? $"Review summary for Download & Install ({plan.SelectedDriverCount} driver(s)):"
            : $"Review summary for Download Only ({plan.SelectedDriverCount} driver(s)):");
        sb.AppendLine();
        sb.AppendLine($"• Selected drivers: {plan.SelectedDriverCount}");
        sb.AppendLine($"• Unique DriverPacks: {plan.UniquePackageCount} ({plan.CachedPackageCount} already cached)");
        sb.AppendLine($"• Total unique download: {DriverDisplayFormatting.FormatIecBytes(plan.TotalUniqueDownloadBytes)}");
        sb.AppendLine($"• Required temporary disk space: {DriverDisplayFormatting.FormatIecBytes(plan.EstimatedRequiredTempDiskBytes)}");
        if (plan.AvailableDiskBytes >= 0)
            sb.AppendLine($"• Available disk space: {DriverDisplayFormatting.FormatIecBytes(plan.AvailableDiskBytes)}");

        if (!plan.HasSufficientDiskSpace)
        {
            MessageBox.Show(sb.ToString() + "\n\nInsufficient free disk space to safely download and stage the selected packages.",
                "Insufficient Disk Space", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        sb.AppendLine();
        sb.AppendLine("Selected devices:");
        foreach (var d in selected.Take(12))
            sb.AppendLine($"  - {d.Device.DeviceName}: {d.Device.DriverVersion ?? "None"} → {d.AvailablePackage?.Version ?? "N/A"} [{d.StatusDisplay}]");
        if (selected.Count > 12)
            sb.AppendLine($"  ... and {selected.Count - 12} more");

        if (plan.IncludesManualReviewDrivers)
            sb.AppendLine("\n• MANUAL REVIEW WARNING: Selection includes review-required candidate(s) (OEM-specific, older-dated, or Compatible-ID-only).");
        if (plan.IncludesHighRiskDrivers)
            sb.AppendLine("• HIGH-RISK WARNING: Selection includes a critical chipset/storage/security component.");
        if (prepareForInstall && plan.IncludesDisplayDriver)
            sb.AppendLine("• Display driver updates may briefly blank or flicker your screen during installation.");
        if (prepareForInstall && plan.IncludesNetworkDriver)
            sb.AppendLine("• Network driver updates may temporarily disconnect active network connections.");

        sb.AppendLine();
        sb.AppendLine(prepareForInstall
            ? "Packages will be downloaded and signature-verified first. You will review the verified packages in the Ready to Install panel before any driver is installed."
            : "Packages will be downloaded and verified only. No drivers will be installed.");
        sb.AppendLine("Peer-to-peer SDI transfers may expose your public IP and temporarily upload pieces while active; seeding stops immediately on completion.");

        var confirm = MessageBox.Show(
            sb.ToString(),
            prepareForInstall ? "Confirm Download & Install Review" : "Confirm Download Selected",
            MessageBoxButton.YesNo,
            plan.IncludesHighRiskDrivers || plan.IncludesManualReviewDrivers ? MessageBoxImage.Warning : MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        await Vm.StartBatchDownloadAsync(selected, prepareForInstall, userExplicitlyConsentedP2p: true);
    }

    private void OnRowActionClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not FrameworkElement fe || fe.DataContext is not DriverEvaluationResult item)
            return;

        Vm.SelectedDriver = item;
        if (item.Status == DriverStatus.ReviewRequired)
        {
            Vm.IsTechnicalDetailsExpanded = true;
            return;
        }

        item.IsSelectedForInstall = true;
        Vm.IsTechnicalDetailsExpanded = true;
    }

    private async void OnInstallVerifiedClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null || Vm.ReadyToInstallItems.Count == 0) return;
        bool hasHighRisk = Vm.ReadyToInstallItems.Any(i => i.Evaluation.IsHighRisk);
        var confirm = MessageBox.Show(
            $"Install {Vm.ReadyToInstallItems.Count} signature-verified driver package(s)?\n\nA backup of eligible third-party drivers will be attempted before installation and Windows UAC approval will be requested. The PC will not reboot automatically.",
            "Confirm Verified Driver Installation",
            MessageBoxButton.YesNo,
            hasHighRisk ? MessageBoxImage.Warning : MessageBoxImage.Question);
        if (confirm == MessageBoxResult.Yes)
            await Vm.InstallVerifiedDriversAsync(highRiskConfirmed: hasHighRisk);
    }

    private void OnCopyDeviceInfoClick(object sender, RoutedEventArgs e)
    {
        if (Vm?.SelectedDriver is null) return;
        var d = Vm.SelectedDriver;
        string text = $"{d.Device.DeviceName}\r\nInstalled: {d.Device.DriverVersion ?? "None"} ({d.InstalledDateDisplay})\r\nAvailable: {d.AvailablePackage?.Version ?? "N/A"} ({d.AvailableDateDisplay})\r\nStatus: {d.StatusDisplay}\r\nReason: {d.RecommendationReason}";
        Clipboard.SetText(text);
    }

    private void OnCopyHwidsClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        Clipboard.SetText(Vm.SelectedHardwareIdsText);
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

    private void OnCleanTempCacheClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        var c = MessageBox.Show($"Remove temporary staging files ({Vm.CacheAudit.TemporaryDisplay})?\n\nDriver backups and verified DriverPacks will NOT be deleted.",
            "Clean Temporary Files", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (c == MessageBoxResult.Yes) Vm.ExecuteCleanTemporaryFiles();
    }

    private void OnRemoveDuplicateCacheClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        var c = MessageBox.Show($"Remove duplicate DriverPack copies ({Vm.CacheAudit.DuplicateDisplay})?\n\nVerified primary archives and driver backups will NOT be deleted.",
            "Remove Verified Duplicates", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (c == MessageBoxResult.Yes) Vm.ExecuteRemoveVerifiedDuplicates();
    }

    private void OnClearDownloadCacheClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        var c = MessageBox.Show($"Clear all downloaded DriverPacks and temporary files ({Vm.CacheSizeDisplay})?\n\nDriver backups and offline SDI indexes will NOT be deleted.",
            "Clear Download Cache", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (c == MessageBoxResult.Yes) Vm.ExecuteClearAllDownloadCache();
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
