using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemPulsePro.App.Services;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.App.ViewModels;

public sealed record DriveDisplayRow(
    StorageDriveInfo Raw,
    string CapacityDisplay,
    string CapacityDualDisplay,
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
    string CrystalHealthDisplay,
    string TransferModeDisplay,
    string StandardVersionDisplay,
    string FeaturesDisplay,
    string SerialDisplay,
    bool HasSmartWarnings,
    double EnduranceBarValue,
    bool HasEnduranceValue,
    double TemperatureBarValue,
    bool HasTemperatureValue,
    string LiveReadRateDisplay,
    string LiveWriteRateDisplay)
{
    public static DriveDisplayRow FromDrive(
        StorageDriveInfo d,
        TemperatureUnit unit,
        StorageUnitStandard storageUnits = StorageUnitStandard.BinaryIec,
        bool maskSerial = true)
    {
        var layout = d.PartitionLayout;
        bool isHdd = d.MediaKind == StorageMediaKind.Hdd;
        double? endurancePct = isHdd ? null : d.HealthRemainingPercent;
        double tempBarPct = d.TemperatureC.HasValue
            ? Math.Clamp((d.TemperatureC.Value / 85.0) * 100.0, 0, 100)
            : 0;
        return new DriveDisplayRow(
            d,
            MetricFormatter.FormatStorageBytes(d.CapacityBytes, storageUnits),
            MetricFormatter.FormatCapacityDual(d.CapacityBytes, storageUnits),
            MetricFormatter.FormatTemperature(d.TemperatureC, unit),
            MetricFormatter.FormatNullable(endurancePct, "%", "F0"),
            isHdd ? "N/A" : MetricFormatter.FormatNullable(d.WearLevelUsedPercent, "% used", "F0"),
            d.PowerOnFormatted,
            MetricFormatter.FormatInt(d.PowerCycleCount),
            d.EstimatedLifetimeUsage,
            MetricFormatter.FormatDataVolume(d.TotalBytesWritten, storageUnits),
            MetricFormatter.FormatDataVolume(d.TotalBytesRead, storageUnits),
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
            layout is not null ? MetricFormatter.FormatStorageBytes(layout.AllocatedBytes, storageUnits) : "N/A",
            layout is not null ? MetricFormatter.FormatStorageBytes(layout.UnallocatedBytes, storageUnits) : "N/A",
            layout is not null ? layout.PartitionCount.ToString() : "N/A",
            layout?.SectorSizeDisplay ?? "N/A",
            layout?.BootModeDisplay ?? "Unknown",
            d.CrystalHealthLabel,
            d.TransferModeDisplay,
            d.StandardVersion,
            d.SupportedFeatures,
            MetricFormatter.MaskSerialNumber(d.SerialNumber, maskSerial),
            d.SmartWarnings.Count > 0,
            Math.Clamp(endurancePct ?? 0, 0, 100),
            endurancePct.HasValue,
            tempBarPct,
            d.TemperatureC.HasValue,
            MetricFormatter.FormatNullable(d.ReadRateMbPerSec, "MB/s"),
            MetricFormatter.FormatNullable(d.WriteRateMbPerSec, "MB/s"));
    }

    public IReadOnlyList<KeyValueRow> BuildSpecificationRows()
    {
        var d = Raw;
        var rows = new List<KeyValueRow>
        {
            new("Manufacturer", d.Manufacturer, "Hardware vendor"),
            new("Model", d.Model, d.MediaKindLabel),
            new("Firmware Revision", d.FirmwareVersion, "Controller firmware"),
            new("Serial Number", SerialDisplay, "Privacy-masked by default; use Reveal Serial to view full ID"),
            new("Physical Capacity", CapacityDualDisplay, "Exact IEC binary (GiB/TiB) and SI decimal (GB/TB)"),
            new("CrystalDiskInfo Health", CrystalHealthDisplay, $"Overall SMART: {SmartStatusDisplay} · Health: {d.HealthState}"),
            new("Transfer Mode (Current | Max)", TransferModeDisplay, $"Bus: {d.InterfaceBus}"),
            new("Interface Standard", StandardVersionDisplay, $"Vendor Schema: {d.VendorSchema}"),
            new("Supported Features", FeaturesDisplay, "Detected controller capabilities"),
            new("Power-On Time", PowerOnDisplay, $"Power Cycles: {PowerCyclesDisplay}"),
            new("Total Data Written", WrittenDisplay, "Cumulative host writes (IEC TiB & SI TB)"),
            new("Total Data Read", ReadDisplay, "Cumulative host reads (IEC TiB & SI TB)"),
            new("Wear & Lifetime Summary", EstimatedLifetimeDisplay, $"Controller Wear: {WearDisplay} · Endurance Left: {HealthDisplay}"),
            new("Unsafe Shutdowns", UnsafeShutdownsDisplay, $"Media / Integrity Errors: {MediaErrorsDisplay}"),
            new("Sector Integrity", $"Realloc: {ReallocatedDisplay} · Pending: {PendingDisplay} · Uncorr: {UncorrectableDisplay}", "SMART 0x05 / 0xC5 / 0xC6")
        };

        if (d.AvailableSparePercent.HasValue || d.AvailableSpareThresholdPercent.HasValue)
        {
            rows.Add(new("NVMe Available Spare",
                MetricFormatter.FormatNullable(d.AvailableSparePercent, "%", "F0"),
                $"Threshold: {MetricFormatter.FormatNullable(d.AvailableSpareThresholdPercent, "%", "F0")}"));
        }
        if (d.HostReadCommands.HasValue || d.HostWriteCommands.HasValue)
        {
            rows.Add(new("NVMe Host Commands",
                $"Read: {MetricFormatter.FormatInt(d.HostReadCommands)} · Write: {MetricFormatter.FormatInt(d.HostWriteCommands)}",
                "NVMe SMART Log 0x02"));
        }
        if (d.ControllerBusyMinutes.HasValue)
            rows.Add(new("Controller Busy Time", $"{d.ControllerBusyMinutes:N0} min", "Cumulative active I/O time"));
        if (d.WarningCompositeTempMinutes.HasValue || d.CriticalCompositeTempMinutes.HasValue)
        {
            rows.Add(new("Thermal Limit Duration",
                $"Warning: {MetricFormatter.FormatInt(d.WarningCompositeTempMinutes, "min")} · Critical: {MetricFormatter.FormatInt(d.CriticalCompositeTempMinutes, "min")}",
                "Time spent above composite thermal thresholds"));
        }
        if (d.StartStopCount.HasValue || d.LoadUnloadCycleCount.HasValue || d.RotationRateRpm.HasValue)
        {
            rows.Add(new("Mechanical Counters",
                $"Start/Stop: {StartStopDisplay} · Load/Unload: {LoadUnloadDisplay}",
                d.RotationRateRpm.HasValue ? $"Spindle Speed: {d.RotationRateRpm:N0} RPM" : "Mechanical ATA counters"));
        }

        rows.Add(new("SMART Telemetry Source", d.SmartSource, d.DiagnosticNotes ?? "Read-only diagnostics"));
        return rows;
    }
}

public sealed partial class SsdNvmeViewModel : ModuleViewModelBase
{
    private readonly TelemetryCoordinator _coordinator;
    private readonly UiStateService? _uiState;
    private IReadOnlyList<SmartAttribute> _allSelectedAttributes = [];

    public override string ModuleKey => "ssd";
    public override string Title => "SSD & NVMe";
    public override string Subtitle => "Endurance, SMART diagnostics, temperature, and partition layout";

    [ObservableProperty] private DriveDisplayRow? _selectedDrive;
    [ObservableProperty] private bool _hasDrives;
    [ObservableProperty] private string _emptyHint = "No NVMe or SATA SSDs detected yet. Click Refresh SMART or install Smartmontools for detailed telemetry.";
    [ObservableProperty] private string _smartSearchQuery = string.Empty;
    [ObservableProperty] private bool _isSerialRevealed;
    [ObservableProperty] private string _actionFeedback = string.Empty;

    public ObservableCollection<DriveDisplayRow> Drives { get; } = [];
    public ObservableCollection<KeyValueRow> SelectedSpecifications { get; } = [];
    public ObservableCollection<SmartAttribute> SelectedSmartAttributes { get; } = [];
    public ObservableCollection<string> SelectedSmartWarnings { get; } = [];
    public ObservableCollection<DiskPartitionInfo> SelectedPartitions { get; } = [];

    public SsdNvmeViewModel(TelemetryCoordinator coordinator, UiStateService? uiState = null)
    {
        _coordinator = coordinator;
        _uiState = uiState;
        AttachUiState(uiState, defaultTab: 0);
        _isSerialRevealed = !(uiState?.MaskSerialNumbersInUi ?? true);
        if (uiState is not null)
            uiState.DisplayPreferencesChanged += (_, _) => ReapplyFromLatest();
    }

    partial void OnSmartSearchQueryChanged(string value) => ApplySmartFilter();

    partial void OnSelectedDriveChanged(DriveDisplayRow? value)
    {
        if (value is null)
        {
            _allSelectedAttributes = [];
            SelectedSpecifications.Clear();
            SelectedSmartAttributes.Clear();
            SelectedSmartWarnings.Clear();
            SelectedPartitions.Clear();
            return;
        }

        _allSelectedAttributes = value.Raw.SmartAttributes;
        SyncCollection(SelectedSpecifications, value.BuildSpecificationRows());
        SyncCollection(SelectedSmartWarnings, value.Raw.SmartWarnings);
        SyncCollection(SelectedPartitions, value.Raw.PartitionLayout?.Partitions ?? []);
        ApplySmartFilter();
    }

    [RelayCommand]
    private Task RefreshSmartAsync() => _coordinator.ForceRefreshAsync(includeSmart: true);

    [RelayCommand]
    private void ToggleSerialReveal()
    {
        IsSerialRevealed = !IsSerialRevealed;
        ReapplyFromLatest();
    }

    [RelayCommand]
    private void CopySerial()
    {
        if (SelectedDrive is null) return;
        string val = IsSerialRevealed ? SelectedDrive.Raw.SerialNumber : SelectedDrive.SerialDisplay;
        if (UiStateService.TryCopyText(val))
            ActionFeedback = IsSerialRevealed ? "Copied serial number to clipboard." : "Copied masked serial to clipboard (reveal first for raw serial).";
    }

    [RelayCommand]
    private void CopySpecificationsTable()
    {
        if (UiStateService.TryCopyText(UiStateService.BuildKeyValueTsv(SelectedSpecifications)))
            ActionFeedback = $"Copied {SelectedSpecifications.Count} specification rows (TSV).";
    }

    [RelayCommand]
    private void CopySmartTable()
    {
        var tsv = UiStateService.BuildTsv(
            SelectedSmartAttributes,
            ("ID", a => a.IdHex),
            ("Attribute", a => a.Name),
            ("Value", a => a.CurrentValue?.ToString() ?? "N/A"),
            ("Worst", a => a.WorstValue?.ToString() ?? "N/A"),
            ("Threshold", a => a.Threshold?.ToString() ?? "N/A"),
            ("Raw", a => a.RawDisplay),
            ("Status", a => a.Status.ToString()));
        if (UiStateService.TryCopyText(tsv))
            ActionFeedback = $"Copied {SelectedSmartAttributes.Count} SMART attribute rows (TSV).";
    }

    private void ApplySmartFilter()
    {
        var q = SmartSearchQuery?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(q))
        {
            SyncCollection(SelectedSmartAttributes, _allSelectedAttributes);
            return;
        }

        var filtered = _allSelectedAttributes
            .Where(a => a.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                     || a.IdHex.Contains(q, StringComparison.OrdinalIgnoreCase)
                     || a.RawDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                     || a.Status.ToString().Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToList();
        SyncCollection(SelectedSmartAttributes, filtered);
    }

    private void ReapplyFromLatest()
    {
        var settings = new AppSettings
        {
            TemperatureUnit = TempUnit,
            StorageUnitStandard = _uiState?.StorageUnitStandard ?? StorageUnits,
            MaskSerialNumbersInUi = !IsSerialRevealed
        };
        OnSnapshotUpdated(_coordinator.LatestSnapshot, _coordinator.LiveBuffer, settings);
    }

    protected override void OnSnapshotUpdated(HardwareSnapshot snapshot, LiveTelemetryRingBuffer buffer, AppSettings settings)
    {
        bool mask = !IsSerialRevealed && settings.MaskSerialNumbersInUi;
        var ssds = snapshot.StorageDrives
            .Where(d => d.MediaKind is StorageMediaKind.NvmeSsd or StorageMediaKind.SataSsd ||
                        (d.MediaKind == StorageMediaKind.Unknown && d.RotationRateRpm is null))
            .Select(d => DriveDisplayRow.FromDrive(d, settings.TemperatureUnit, settings.StorageUnitStandard, mask))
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
    private readonly UiStateService? _uiState;
    private IReadOnlyList<SmartAttribute> _allSelectedAttributes = [];

    public override string ModuleKey => "hdd";
    public override string Title => "HDD & SMART";
    public override string Subtitle => "Sector integrity, lifetime counters, SMART attributes, and partition layout";

    [ObservableProperty] private DriveDisplayRow? _selectedDrive;
    [ObservableProperty] private bool _showAllDrivesInSmartInspector = true;
    [ObservableProperty] private bool _hasHdds;
    [ObservableProperty] private string _hddCountSummary = "Checking storage drives...";
    [ObservableProperty] private string _smartSearchQuery = string.Empty;
    [ObservableProperty] private bool _isSerialRevealed;
    [ObservableProperty] private string _actionFeedback = string.Empty;

    public ObservableCollection<DriveDisplayRow> Drives { get; } = [];
    public ObservableCollection<KeyValueRow> SelectedSpecifications { get; } = [];
    public ObservableCollection<SmartAttribute> SelectedSmartAttributes { get; } = [];
    public ObservableCollection<string> SelectedSmartWarnings { get; } = [];
    public ObservableCollection<DiskPartitionInfo> SelectedPartitions { get; } = [];

    public HddSmartViewModel(TelemetryCoordinator coordinator, UiStateService? uiState = null)
    {
        _coordinator = coordinator;
        _uiState = uiState;
        AttachUiState(uiState, defaultTab: 0);
        _isSerialRevealed = !(uiState?.MaskSerialNumbersInUi ?? true);
        if (uiState is not null)
            uiState.DisplayPreferencesChanged += (_, _) => ReapplyFromLatest();
    }

    partial void OnSmartSearchQueryChanged(string value) => ApplySmartFilter();

    partial void OnSelectedDriveChanged(DriveDisplayRow? value)
    {
        if (value is null)
        {
            _allSelectedAttributes = [];
            SelectedSpecifications.Clear();
            SelectedSmartAttributes.Clear();
            SelectedSmartWarnings.Clear();
            SelectedPartitions.Clear();
            return;
        }

        _allSelectedAttributes = value.Raw.SmartAttributes;
        SyncCollection(SelectedSpecifications, value.BuildSpecificationRows());
        SyncCollection(SelectedSmartWarnings, value.Raw.SmartWarnings);
        SyncCollection(SelectedPartitions, value.Raw.PartitionLayout?.Partitions ?? []);
        ApplySmartFilter();
    }

    partial void OnShowAllDrivesInSmartInspectorChanged(bool value) => ReapplyFromLatest();

    [RelayCommand]
    private Task RefreshSmartAsync() => _coordinator.ForceRefreshAsync(includeSmart: true);

    [RelayCommand]
    private void ToggleSerialReveal()
    {
        IsSerialRevealed = !IsSerialRevealed;
        ReapplyFromLatest();
    }

    [RelayCommand]
    private void CopySerial()
    {
        if (SelectedDrive is null) return;
        string val = IsSerialRevealed ? SelectedDrive.Raw.SerialNumber : SelectedDrive.SerialDisplay;
        if (UiStateService.TryCopyText(val))
            ActionFeedback = IsSerialRevealed ? "Copied serial number to clipboard." : "Copied masked serial to clipboard (reveal first for raw serial).";
    }

    [RelayCommand]
    private void CopySpecificationsTable()
    {
        if (UiStateService.TryCopyText(UiStateService.BuildKeyValueTsv(SelectedSpecifications)))
            ActionFeedback = $"Copied {SelectedSpecifications.Count} specification rows (TSV).";
    }

    [RelayCommand]
    private void CopySmartTable()
    {
        var tsv = UiStateService.BuildTsv(
            SelectedSmartAttributes,
            ("ID", a => a.IdHex),
            ("Attribute", a => a.Name),
            ("Current", a => a.CurrentValue?.ToString() ?? "N/A"),
            ("Worst", a => a.WorstValue?.ToString() ?? "N/A"),
            ("Threshold", a => a.Threshold?.ToString() ?? "N/A"),
            ("Raw Data", a => a.RawDisplay),
            ("Health", a => a.Status.ToString()));
        if (UiStateService.TryCopyText(tsv))
            ActionFeedback = $"Copied {SelectedSmartAttributes.Count} SMART attribute rows (TSV).";
    }

    private void ApplySmartFilter()
    {
        var q = SmartSearchQuery?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(q))
        {
            SyncCollection(SelectedSmartAttributes, _allSelectedAttributes);
            return;
        }

        var filtered = _allSelectedAttributes
            .Where(a => a.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                     || a.IdHex.Contains(q, StringComparison.OrdinalIgnoreCase)
                     || a.RawDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                     || a.Status.ToString().Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToList();
        SyncCollection(SelectedSmartAttributes, filtered);
    }

    private void ReapplyFromLatest()
    {
        var settings = new AppSettings
        {
            TemperatureUnit = TempUnit,
            StorageUnitStandard = _uiState?.StorageUnitStandard ?? StorageUnits,
            MaskSerialNumbersInUi = !IsSerialRevealed
        };
        OnSnapshotUpdated(_coordinator.LatestSnapshot, _coordinator.LiveBuffer, settings);
    }

    protected override void OnSnapshotUpdated(HardwareSnapshot snapshot, LiveTelemetryRingBuffer buffer, AppSettings settings)
    {
        bool mask = !IsSerialRevealed && settings.MaskSerialNumbersInUi;
        int hddCount = snapshot.StorageDrives.Count(d => d.MediaKind == StorageMediaKind.Hdd);
        HasHdds = hddCount > 0;
        HddCountSummary = hddCount > 0
            ? $"{hddCount} mechanical HDD(s) detected ({snapshot.StorageDrives.Count} total physical drive(s))."
            : $"No spinning mechanical HDDs detected on this machine ({snapshot.StorageDrives.Count} SSD/storage drive(s) available in SMART inspector).";

        var list = (ShowAllDrivesInSmartInspector
                ? snapshot.StorageDrives
                : snapshot.StorageDrives.Where(d => d.MediaKind == StorageMediaKind.Hdd))
            .Select(d => DriveDisplayRow.FromDrive(d, settings.TemperatureUnit, settings.StorageUnitStandard, mask))
            .ToList();

        var prevId = SelectedDrive?.Raw.DeviceId;
        SyncCollection(Drives, list);

        var nextSelected = Drives.FirstOrDefault(x => x.Raw.DeviceId == prevId) ?? Drives.FirstOrDefault();
        if (!Equals(SelectedDrive, nextSelected))
            SelectedDrive = nextSelected;
    }
}
