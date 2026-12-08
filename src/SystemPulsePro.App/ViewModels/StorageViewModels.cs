using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemPulsePro.App.Services;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.App.ViewModels;

public sealed record DriveDisplayRow(
    StorageDriveInfo Raw,
    string CapacityDisplay,
    string TemperatureDisplay,
    string HealthDisplay,
    string WearDisplay,
    string PowerOnDisplay,
    string PowerCyclesDisplay,
    string EstimatedLifetimeDisplay,
    string WrittenDisplay,
    string ReadDisplay,
    string UnsafeShutdownsDisplay,
    string StartStopDisplay,
    string LoadUnloadDisplay,
    string ReallocatedDisplay,
    string PendingDisplay,
    string UncorrectableDisplay,
    string MediaErrorsDisplay,
    string ReadWriteRateDisplay,
    string SmartStatusDisplay,
    string PartitionStyleDisplay,
    string AllocatedDisplay,
    string UnallocatedDisplay,
    string PartitionCountDisplay,
    string SectorSizeDisplay,
    string BootModeDisplay,
    bool HasSmartWarnings)
{
    public static DriveDisplayRow FromDrive(StorageDriveInfo d, TemperatureUnit unit)
    {
        var layout = d.PartitionLayout;
        return new DriveDisplayRow(
            d,
            MetricFormatter.FormatBytes(d.CapacityBytes),
            MetricFormatter.FormatTemperature(d.TemperatureC, unit),
            MetricFormatter.FormatNullable(d.HealthRemainingPercent, "%", "F0"),
            MetricFormatter.FormatNullable(d.WearLevelUsedPercent, "% used", "F0"),
            d.PowerOnFormatted,
            MetricFormatter.FormatInt(d.PowerCycleCount),
            d.EstimatedLifetimeUsage,
            d.TotalDataWrittenDisplay,
            d.TotalDataReadDisplay,
            MetricFormatter.FormatInt(d.UnsafeShutdowns),
            MetricFormatter.FormatInt(d.StartStopCount),
            MetricFormatter.FormatInt(d.LoadUnloadCycleCount),
            MetricFormatter.FormatInt(d.ReallocatedSectors),
            MetricFormatter.FormatInt(d.PendingSectors),
            MetricFormatter.FormatInt(d.UncorrectableSectors),
            MetricFormatter.FormatInt(d.MediaErrors),
            d.ReadRateMbPerSec.HasValue || d.WriteRateMbPerSec.HasValue
                ? $"R {MetricFormatter.FormatNullable(d.ReadRateMbPerSec, "MB/s")} / W {MetricFormatter.FormatNullable(d.WriteRateMbPerSec, "MB/s")}"
                : "N/A",
            d.SmartOverallPassed switch { true => "PASSED", false => "FAILED", null => "Unknown" },
            layout?.PartitionStyleLabel ?? "Unknown",
            layout?.AllocatedDisplay ?? "N/A",
            layout?.UnallocatedDisplay ?? "N/A",
            layout is not null ? layout.PartitionCount.ToString() : "N/A",
            layout?.SectorSizeDisplay ?? "N/A",
            layout?.BootModeDisplay ?? "Unknown",
            d.SmartWarnings.Count > 0);
    }
}

public sealed partial class SsdNvmeViewModel : ModuleViewModelBase
{
    private readonly TelemetryCoordinator _coordinator;

    public override string ModuleKey => "ssd";
    public override string Title => "SSD & NVMe Health Monitoring";
    public override string Subtitle => "Solid-state lifetime endurance, SMART diagnostics, thermal state, and read-only partition layout";

    [ObservableProperty] private DriveDisplayRow? _selectedDrive;
    [ObservableProperty] private bool _hasDrives;
    [ObservableProperty] private string _emptyHint = "No NVMe or SATA SSDs detected yet. Click Refresh SMART or install Smartmontools for detailed telemetry.";

    public ObservableCollection<DriveDisplayRow> Drives { get; } = [];
    public ObservableCollection<SmartAttribute> SelectedSmartAttributes { get; } = [];
    public ObservableCollection<string> SelectedSmartWarnings { get; } = [];
    public ObservableCollection<DiskPartitionInfo> SelectedPartitions { get; } = [];

    public SsdNvmeViewModel(TelemetryCoordinator coordinator)
    {
        _coordinator = coordinator;
    }

    partial void OnSelectedDriveChanged(DriveDisplayRow? value)
    {
        if (value is null)
        {
            SelectedSmartAttributes.Clear();
            SelectedSmartWarnings.Clear();
            SelectedPartitions.Clear();
            return;
        }

        SyncCollection(SelectedSmartAttributes, value.Raw.SmartAttributes);
        SyncCollection(SelectedSmartWarnings, value.Raw.SmartWarnings);
        SyncCollection(SelectedPartitions, value.Raw.PartitionLayout?.Partitions ?? []);
    }

    [RelayCommand]
    private Task RefreshSmartAsync() => _coordinator.ForceRefreshAsync(includeSmart: true);

    protected override void OnSnapshotUpdated(HardwareSnapshot snapshot, LiveTelemetryRingBuffer buffer, AppSettings settings)
    {
        var ssds = snapshot.StorageDrives
            .Where(d => d.MediaKind is StorageMediaKind.NvmeSsd or StorageMediaKind.SataSsd ||
                        (d.MediaKind == StorageMediaKind.Unknown && d.RotationRateRpm is null))
            .Select(d => DriveDisplayRow.FromDrive(d, settings.TemperatureUnit))
            .ToList();

        var previousId = SelectedDrive?.Raw.DeviceId;
        SyncCollection(Drives, ssds);

        HasDrives = Drives.Count > 0;
        var nextSelected = Drives.FirstOrDefault(x => x.Raw.DeviceId == previousId) ?? Drives.FirstOrDefault();
        if (!Equals(SelectedDrive, nextSelected))
            SelectedDrive = nextSelected;
    }
}

public sealed partial class HddSmartViewModel : ModuleViewModelBase
{
    private readonly TelemetryCoordinator _coordinator;

    public override string ModuleKey => "hdd";
    public override string Title => "HDD Health & SMART Diagnostics";
    public override string Subtitle => "Hard disk lifetime counters, sector integrity, SMART attribute inspector, and read-only partition map";

    [ObservableProperty] private DriveDisplayRow? _selectedDrive;
    [ObservableProperty] private bool _showAllDrivesInSmartInspector = true;
    [ObservableProperty] private bool _hasHdds;
    [ObservableProperty] private string _hddCountSummary = "Checking storage drives...";

    public ObservableCollection<DriveDisplayRow> Drives { get; } = [];
    public ObservableCollection<SmartAttribute> SelectedSmartAttributes { get; } = [];
    public ObservableCollection<string> SelectedSmartWarnings { get; } = [];
    public ObservableCollection<DiskPartitionInfo> SelectedPartitions { get; } = [];

    public HddSmartViewModel(TelemetryCoordinator coordinator)
    {
        _coordinator = coordinator;
    }

    partial void OnSelectedDriveChanged(DriveDisplayRow? value)
    {
        if (value is null)
        {
            SelectedSmartAttributes.Clear();
            SelectedSmartWarnings.Clear();
            SelectedPartitions.Clear();
            return;
        }

        SyncCollection(SelectedSmartAttributes, value.Raw.SmartAttributes);
        SyncCollection(SelectedSmartWarnings, value.Raw.SmartWarnings);
        SyncCollection(SelectedPartitions, value.Raw.PartitionLayout?.Partitions ?? []);
    }

    partial void OnShowAllDrivesInSmartInspectorChanged(bool value)
    {
        OnSnapshotUpdated(_coordinator.LatestSnapshot, _coordinator.LiveBuffer, new AppSettings { TemperatureUnit = TempUnit });
    }

    [RelayCommand]
    private Task RefreshSmartAsync() => _coordinator.ForceRefreshAsync(includeSmart: true);

    protected override void OnSnapshotUpdated(HardwareSnapshot snapshot, LiveTelemetryRingBuffer buffer, AppSettings settings)
    {
        int hddCount = snapshot.StorageDrives.Count(d => d.MediaKind == StorageMediaKind.Hdd);
        HasHdds = hddCount > 0;
        HddCountSummary = hddCount > 0
            ? $"{hddCount} mechanical HDD(s) detected ({snapshot.StorageDrives.Count} total physical drive(s))."
            : $"No spinning mechanical HDDs detected on this machine ({snapshot.StorageDrives.Count} SSD/storage drive(s) available in SMART inspector).";

        var list = (ShowAllDrivesInSmartInspector
                ? snapshot.StorageDrives
                : snapshot.StorageDrives.Where(d => d.MediaKind == StorageMediaKind.Hdd))
            .Select(d => DriveDisplayRow.FromDrive(d, settings.TemperatureUnit))
            .ToList();

        var prevId = SelectedDrive?.Raw.DeviceId;
        SyncCollection(Drives, list);

        var nextSelected = Drives.FirstOrDefault(x => x.Raw.DeviceId == prevId) ?? Drives.FirstOrDefault();
        if (!Equals(SelectedDrive, nextSelected))
            SelectedDrive = nextSelected;
    }
}
