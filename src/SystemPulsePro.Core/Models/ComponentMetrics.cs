namespace SystemPulsePro.Core.Models;

public sealed record CpuCoreMetric(
    int CoreIndex,
    string Name,
    double? LoadPercent,
    double? ClockMhz,
    double? TemperatureC,
    double? VoltageV,
    double? EffectiveClockMhz = null,
    double? RequestedVidV = null);

public sealed record CpuMetrics
{
    public string Name { get; init; } = "Unknown Processor";
    public string Vendor { get; init; } = "N/A";
    public int? PhysicalCores { get; init; }
    public int? LogicalProcessors { get; init; }
    public double? TotalLoadPercent { get; init; }
    public double? PackageTemperatureC { get; init; }
    public IReadOnlyList<NamedSensorStat> CcdTemperatures { get; init; } = [];
    public double? PackagePowerWatts { get; init; }
    public double? CorePowerWatts { get; init; }
    public double? SocPowerWatts { get; init; }
    public DataProvenance PowerProvenance { get; init; } = DataProvenance.Unavailable;
    public double? CoreClockAverageMhz { get; init; }
    public double? EffectiveClockAverageMhz { get; init; }
    public double? BoostClockMaxMhz { get; init; }
    public double? MaxClockMhz { get; init; }
    public double? BusSpeedMhz { get; init; }
    public double? CoreVoltageV { get; init; }
    public double? SocVoltageV { get; init; }
    public double? CoreVidAverageV { get; init; }

    // AMD PPT / TDC / EDC telemetry & limits (strictly distinct from Package Power, TDP, and Wall Power)
    public double? PptWatts { get; init; }
    public double? PptLimitWatts { get; init; }
    public double? PptPercent { get; init; }
    public double? TdcAmps { get; init; }
    public double? TdcLimitAmps { get; init; }
    public double? TdcPercent { get; init; }
    public double? EdcAmps { get; init; }
    public double? EdcLimitAmps { get; init; }
    public double? EdcPercent { get; init; }

    // Thermal throttling & TjMax headroom
    public bool? IsThermalThrottling { get; init; }
    public double? ThermalLimitDistanceC { get; init; }
    public string ThermalThrottlingDisplay => IsThermalThrottling switch
    {
        true => "ACTIVE (Throttling)",
        false => ThermalLimitDistanceC.HasValue ? $"No ({ThermalLimitDistanceC.Value:F1} °C headroom)" : "No",
        null => "N/A"
    };

    // Session Min / Max / Avg statistics
    public SensorStatValue? LoadStats { get; init; }
    public SensorStatValue? PackageTempStats { get; init; }
    public SensorStatValue? PackagePowerStats { get; init; }
    public SensorStatValue? ClockStats { get; init; }
    public SensorStatValue? VoltageStats { get; init; }
    public IReadOnlyList<NamedSensorStat> AdvancedSensors { get; init; } = [];

    public int? ProcessCount { get; init; }
    public int? ThreadCount { get; init; }
    public TimeSpan Uptime { get; init; }
    public string? Architecture { get; init; }
    public string? L2CacheKb { get; init; }
    public string? L3CacheKb { get; init; }
    public IReadOnlyList<CpuCoreMetric> Cores { get; init; } = [];
    public string? SensorNotes { get; init; }
}

public sealed record GpuMetrics
{
    public int Index { get; init; }
    public string Name { get; init; } = "Unknown GPU";
    public string Vendor { get; init; } = "N/A";
    public string? DriverVersion { get; init; }
    public bool IsIntegrated { get; init; }
    public double? CoreLoadPercent { get; init; }
    public double? MemoryControllerLoadPercent { get; init; }
    public double? VideoEngineLoadPercent { get; init; }
    public double? TemperatureC { get; init; }
    public double? HotSpotTemperatureC { get; init; }
    public double? MemoryTemperatureC { get; init; }
    public double? CoreClockMhz { get; init; }
    public double? MemoryClockMhz { get; init; }
    public double? PowerWatts { get; init; }
    public double? PowerLimitWatts { get; init; }
    public DataProvenance PowerProvenance { get; init; } = DataProvenance.Unavailable;
    public double? FanSpeedRpm { get; init; }
    public double? FanDutyPercent { get; init; }
    public double? VramUsedMb { get; init; }
    public double? VramTotalMb { get; init; }
    public double? VramLoadPercent { get; init; }
    public double? CoreVoltageV { get; init; }
    public int? PcieLinkGenCurrent { get; init; }
    public int? PcieLinkGenMax { get; init; }
    public int? PcieLinkWidthCurrent { get; init; }
    public int? PcieLinkWidthMax { get; init; }
    public string? PcieLinkDisplay { get; init; }
    public bool? IsThermalThrottling { get; init; }
    public bool? IsPowerThrottling { get; init; }
    public string? ThrottleReasonSummary { get; init; }
    public SensorStatValue? TempStats { get; init; }
    public SensorStatValue? HotSpotStats { get; init; }
    public SensorStatValue? PowerStats { get; init; }
    public SensorStatValue? LoadStats { get; init; }
    public string TelemetrySource { get; init; } = "LibreHardwareMonitor";
    public string? SensorNotes { get; init; }
}

public sealed record MemoryModuleInfo(
    string DeviceLocator,
    string Manufacturer,
    string PartNumber,
    long CapacityBytes,
    int? SpeedMhz,
    int? ConfiguredSpeedMhz,
    string MemoryType,
    string FormFactor);

public sealed record RamMetrics
{
    public double TotalPhysicalGb { get; init; }
    public double UsedPhysicalGb { get; init; }
    public double AvailablePhysicalGb { get; init; }
    public double UsagePercent { get; init; }
    public double? CommitTotalGb { get; init; }
    public double? CommitUsedGb { get; init; }
    public double? PageFileTotalGb { get; init; }
    public double? PageFileUsedGb { get; init; }
    public double? MemoryClockMhz { get; init; }
    public double? TemperatureC { get; init; }
    public IReadOnlyList<MemoryModuleInfo> Modules { get; init; } = [];
}

public sealed record LogicalVolumeInfo(
    string DriveLetter,
    string VolumeLabel,
    string FileSystem,
    long TotalBytes,
    long FreeBytes)
{
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
    public double UsedPercent => TotalBytes > 0 ? (double)UsedBytes / TotalBytes * 100.0 : 0;
}

public sealed record SmartAttribute(
    int Id,
    string Name,
    int? CurrentValue,
    int? WorstValue,
    int? Threshold,
    long? RawValue,
    string RawDisplay,
    HealthState Status,
    string? WhenFailed = null)
{
    public string IdHex => $"0x{Id:X2}";
}

public sealed record StorageDriveInfo
{
    public int DiskIndex { get; init; }
    public string DeviceId { get; init; } = string.Empty;
    public string SmartCtlDevicePath { get; init; } = string.Empty;
    public string Manufacturer { get; init; } = "N/A";
    public string Model { get; init; } = "Unknown Drive";
    public string SerialNumber { get; init; } = "N/A";
    public string FirmwareVersion { get; init; } = "N/A";
    public string InterfaceBus { get; init; } = "Unknown";
    public StorageMediaKind MediaKind { get; init; } = StorageMediaKind.Unknown;
    public long? CapacityBytes { get; init; }
    public int? RotationRateRpm { get; init; }
    public IReadOnlyList<string> DriveLetters { get; init; } = [];
    public IReadOnlyList<LogicalVolumeInfo> Volumes { get; init; } = [];

    // Health, Lifetime & SMART metrics (nullable -> N/A when unsupported)
    public double? TemperatureC { get; init; }
    public IReadOnlyList<double> AdditionalTemperaturesC { get; init; } = [];
    public double? WearLevelUsedPercent { get; init; }
    public double? HealthRemainingPercent { get; init; }
    public double? AvailableSparePercent { get; init; }
    public double? AvailableSpareThresholdPercent { get; init; }
    public long? PowerOnHours { get; init; }
    public long? PowerCycleCount { get; init; }
    public long? UnsafeShutdowns { get; init; }
    public long? StartStopCount { get; init; }
    public long? LoadUnloadCycleCount { get; init; }
    public long? TotalBytesWritten { get; init; }
    public long? TotalBytesRead { get; init; }
    public long? MediaErrors { get; init; }
    public long? ErrorLogEntries { get; init; }
    public long? ReallocatedSectors { get; init; }
    public long? PendingSectors { get; init; }
    public long? UncorrectableSectors { get; init; }
    public int? CriticalWarningFlags { get; init; }
    public bool? SmartOverallPassed { get; init; }

    // Live activity
    public double? ReadRateMbPerSec { get; init; }
    public double? WriteRateMbPerSec { get; init; }
    public double? ActivityPercent { get; init; }

    // Upstream CrystalDiskInfo-equivalent storage classification, transfer mode & SMART evaluation
    public CrystalDiskHealthStatus CrystalHealthStatus { get; init; } = CrystalDiskHealthStatus.Unknown;
    public string CrystalHealthLabel { get; init; } = "Unknown";
    public CrystalDiskSsdVendor VendorSchema { get; init; } = CrystalDiskSsdVendor.Unknown;
    public string CurrentTransferMode { get; init; } = "N/A";
    public string MaxTransferMode { get; init; } = "N/A";
    public string StandardVersion { get; init; } = "N/A";
    public string SupportedFeatures { get; init; } = "N/A";
    public long? HostReadCommands { get; init; }
    public long? HostWriteCommands { get; init; }
    public long? ControllerBusyMinutes { get; init; }
    public long? WarningCompositeTempMinutes { get; init; }
    public long? CriticalCompositeTempMinutes { get; init; }

    public string SmartSource { get; init; } = "Unavailable";
    public string? DiagnosticNotes { get; init; }
    public HealthState HealthState { get; init; } = HealthState.Unknown;
    public string HealthSummary { get; init; } = "No SMART data available";
    public IReadOnlyList<string> SmartWarnings { get; init; } = [];
    public IReadOnlyList<SmartAttribute> SmartAttributes { get; init; } = [];

    // Read-only disk partition layout
    public DiskPartitionLayout? PartitionLayout { get; init; }

    public string TransferModeDisplay =>
        (!string.IsNullOrWhiteSpace(CurrentTransferMode) && CurrentTransferMode != "N/A") ||
        (!string.IsNullOrWhiteSpace(MaxTransferMode) && MaxTransferMode != "N/A")
            ? $"{(string.IsNullOrWhiteSpace(CurrentTransferMode) || CurrentTransferMode == "N/A" ? "----" : CurrentTransferMode)} | {(string.IsNullOrWhiteSpace(MaxTransferMode) || MaxTransferMode == "N/A" ? "----" : MaxTransferMode)}"
            : "N/A";

    public double? PowerOnDays => PowerOnHours.HasValue ? Math.Round(PowerOnHours.Value / 24.0, 1) : null;
    public double? PowerOnYears => PowerOnHours.HasValue ? Math.Round(PowerOnHours.Value / 8760.0, 2) : null;
    public string PowerOnFormatted => Analytics.ComputerAgeEstimator.FormatPowerOnTime(PowerOnHours);
    public string EstimatedLifetimeUsage => Analytics.ComputerAgeEstimator.EstimateDriveLifetimeUsage(this);
    public string TotalDataWrittenDisplay => Analytics.ComputerAgeEstimator.FormatDataVolumeGbTb(TotalBytesWritten);
    public string TotalDataReadDisplay => Analytics.ComputerAgeEstimator.FormatDataVolumeGbTb(TotalBytesRead);
    public string PartitionStyleDisplay => PartitionLayout?.PartitionStyleLabel ?? "Unknown";

    public string DriveLettersDisplay => DriveLetters.Count > 0 ? string.Join(", ", DriveLetters) : "Unmounted";
    public string MediaKindLabel => MediaKind switch
    {
        StorageMediaKind.NvmeSsd => "NVMe SSD",
        StorageMediaKind.SataSsd => "SATA SSD",
        StorageMediaKind.Hdd => "HDD",
        StorageMediaKind.Removable => "Removable",
        _ => "Storage"
    };
}
