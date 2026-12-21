using SystemPulsePro.Core.Updates;

namespace SystemPulsePro.Core.Models;

public sealed record HardwareInfoEntry(string Category, string Property, string Value);

public sealed record KeyValueRow(string Property, string Value, string? Detail = null);

public sealed record HardwareInventory
{
    public DateTime CollectedAtUtc { get; init; } = DateTime.UtcNow;
    public string ComputerName { get; init; } = Environment.MachineName;
    public string Manufacturer { get; init; } = "N/A";
    public string Model { get; init; } = "N/A";
    public string OsName { get; init; } = "N/A";
    public string OsVersion { get; init; } = Environment.OSVersion.VersionString;
    public string OsBuild { get; init; } = "N/A";
    public string OsArchitecture { get; init; } = Environment.Is64BitOperatingSystem ? "64-bit (x64)" : "32-bit";
    public string MotherboardManufacturer { get; init; } = "N/A";
    public string MotherboardProduct { get; init; } = "N/A";
    public string MotherboardVersion { get; init; } = "N/A";
    public string BiosVendor { get; init; } = "N/A";
    public string BiosVersion { get; init; } = "N/A";
    public string BiosReleaseDate { get; init; } = "N/A";
    public SystemFormFactor FormFactor { get; init; } = SystemFormFactor.Unknown;
    public FirmwareBootMode FirmwareBootMode { get; init; } = FirmwareBootMode.Unknown;
    public ComputerAgeAndUsageInfo ComputerAge { get; init; } = new();
    public IReadOnlyList<HardwareInfoEntry> AllEntries { get; init; } = [];
    public IReadOnlyList<MemoryModuleInfo> MemoryModules { get; init; } = [];
    public IReadOnlyList<DiskPartitionLayout> DiskPartitionLayouts { get; init; } = [];
}

public enum BenchmarkPreset
{
    QuickSafe,
    Standard,
    ThoroughReadOnly,
    CrystalDiskMarkDefault,
    CrystalDiskMarkNvme,
    CrystalDiskMarkRealWorld
}

public enum BenchmarkTestDataPattern
{
    Random,
    AllZeroFill
}

public enum BenchmarkWorkloadScope
{
    AllProfileWorkloads,
    Seq1MOnly,
    Seq128KOnly,
    Rnd4KOnly,
    CustomSingle
}

public sealed record BenchmarkRequest
{
    public string TargetDriveRoot { get; init; } = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
    public string? CustomDirectory { get; init; }
    public int TestFileSizeMb { get; init; } = 256;
    public int DurationSecondsPerPhase { get; init; } = 5;
    public int PassCount { get; init; } = 1;
    public int IntervalSeconds { get; init; }
    public bool IncludeWarmupPass { get; init; }
    public BenchmarkTestDataPattern TestDataPattern { get; init; } = BenchmarkTestDataPattern.Random;
    public bool UseDecimalMegabytes { get; init; } = true;
    public BenchmarkWorkloadScope WorkloadScope { get; init; } = BenchmarkWorkloadScope.AllProfileWorkloads;
    public int? CustomBlockSizeKb { get; init; }
    public int? CustomQueueDepth { get; init; }
    public int? CustomThreads { get; init; }
    public bool? CustomIsRandom { get; init; }
    public bool ReadOnlyMode { get; init; }
    /// <summary>
    /// Optional path to an existing readable file (>= 32 MB) for strictly zero-write Read-Only benchmarking.
    /// SystemPulse Pro never modifies, truncates, or deletes this file.
    /// </summary>
    public string? ExistingReadOnlyFilePath { get; init; }
    /// <summary>
    /// Must be explicitly set to true after user disclosure and consent before Read-Only Mode is allowed
    /// to create and write a one-time temporary scratch file. Defaults to false for strict zero-write safety.
    /// </summary>
    public bool AllowReadOnlyScratchFileCreation { get; init; }
    public BenchmarkPreset Preset { get; init; } = BenchmarkPreset.QuickSafe;
    public StorageDriveInfo? TargetPhysicalDrive { get; init; }
    public bool AllowUnhealthyDriveOverride { get; init; }
}

public sealed record BenchmarkPhaseResult(
    string PhaseName,
    string AccessPattern,
    int BlockSizeKb,
    int QueueDepth,
    int Threads,
    double ThroughputMbPerSec,
    double Iops,
    double? AverageLatencyMs,
    double? P50LatencyMs,
    double? P99LatencyMs,
    string EngineUsed);

public sealed record BenchmarkProgress(
    string CurrentPhase,
    double PercentComplete,
    string StatusMessage);

public sealed record BenchmarkRunResult
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public DateTime ExecutedAtUtc { get; init; } = DateTime.UtcNow;
    public string TargetDrive { get; init; } = string.Empty;
    public string DriveModel { get; init; } = "Unknown Drive";
    public string EngineUsed { get; init; } = "Unknown";
    public int TestFileSizeMb { get; init; }
    public int DurationSecondsPerPhase { get; init; }
    public bool ReadOnlyMode { get; init; }
    public double? SequentialReadMbPerSec { get; init; }
    public double? SequentialWriteMbPerSec { get; init; }
    public double? Random4KReadMbPerSec { get; init; }
    public double? Random4KWriteMbPerSec { get; init; }
    public double? Random4KReadIops { get; init; }
    public double? Random4KWriteIops { get; init; }
    public double? Random4KReadLatencyMs { get; init; }
    public double? Random4KWriteLatencyMs { get; init; }
    public IReadOnlyList<BenchmarkPhaseResult> Phases { get; init; } = [];
    public string? Notes { get; init; }
    public bool Succeeded { get; init; }
    public string? ErrorMessage { get; init; }
}

public enum AlertMetricType
{
    CpuTemperatureC,
    CpuLoadPercent,
    GpuTemperatureC,
    GpuLoadPercent,
    RamUsagePercent,
    StorageTemperatureC,
    StorageWearUsedPercent,
    BatteryWearPercent,
    PowerWatts,
    MotherboardTemperatureC,
    VrmTemperatureC
}

public sealed class AlertRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public AlertMetricType Metric { get; set; }
    public double WarningThreshold { get; set; }
    public double CriticalThreshold { get; set; }
    public bool IsEnabled { get; set; } = true;
    public int CooldownSeconds { get; set; } = 60;
    public string Unit { get; set; } = string.Empty;
}

public sealed record AlertEvent(
    long Id,
    DateTime TimestampUtc,
    string RuleId,
    string RuleName,
    AlertMetricType Metric,
    AlertSeverity Severity,
    string ComponentName,
    double MeasuredValue,
    double ThresholdValue,
    string Unit,
    string Message,
    bool IsAcknowledged);

public sealed record TelemetryHistorySample(
    long Id,
    DateTime TimestampUtc,
    double? CpuLoadPercent,
    double? CpuTempC,
    double? CpuPowerWatts,
    double? GpuLoadPercent,
    double? GpuTempC,
    double? GpuPowerWatts,
    double? RamUsagePercent,
    double? MaxStorageTempC,
    double? SystemPowerWatts,
    bool IsSystemPowerEstimated,
    int? HealthScore);

public enum TrayIconDisplayMode
{
    AppLogo,
    CpuTemperature,
    GpuTemperature,
    CpuUtilization,
    RamUtilization
}

public sealed class AppSettings
{
    public AppThemeMode Theme { get; set; } = AppThemeMode.Dark;
    public TemperatureUnit TemperatureUnit { get; set; } = TemperatureUnit.Celsius;
    public StorageUnitStandard StorageUnitStandard { get; set; } = StorageUnitStandard.BinaryIec;
    public bool MaskSerialNumbersInUi { get; set; } = true;
    public int PollingIntervalMs { get; set; } = 2000;
    public int SmartRefreshIntervalSeconds { get; set; } = 300;
    public bool AvoidWakingIdleHdds { get; set; } = true;
    public int HistoryRetentionDays { get; set; } = 14;
    public bool EnableHistoryLogging { get; set; } = true;
    public bool EnableAlerts { get; set; } = true;
    public bool EnableEstimatedPowerFallback { get; set; } = true;
    public HardwareAccessMode PreferredAccessMode { get; set; } = HardwareAccessMode.Standard;
    public bool SuppressAdvancedAccessPrompt { get; set; }
    public string ElectricityCurrencyCode { get; set; } = "BDT";
    public string ElectricityCurrencySymbol { get; set; } = "৳";
    public double ElectricityTariffPerKwh { get; set; } = 8.95;
    public string? LastSelectedModuleKey { get; set; }
    public List<string> ExpandedNavigationGroups { get; set; } = ["hardware", "storage"];
    public Dictionary<string, int> SelectedModuleTabs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, bool> ExpandedSections { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public int MaxHistoryRows { get; set; } = 500_000;
    public string LanguageCode { get; set; } = "en";
    public bool RedactSensitiveIdentifiersInExports { get; set; } = true;
    public string DeveloperEmail { get; set; } = AppIdentity.DeveloperEmail;
    public string DeveloperWebsite { get; set; } = string.Empty;
    public string DeveloperGitHub { get; set; } = string.Empty;
    public string DeveloperSocialLinks { get; set; } = string.Empty;
    public string? SmartCtlExecutablePath { get; set; }
    public string? DiskSpdExecutablePath { get; set; }
    public string DefaultExportDirectory { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SystemPulseProReports");
    public bool AutomaticUpdateChecksEnabled { get; set; } = true;
    public UpdateCheckFrequency UpdateCheckFrequency { get; set; } = UpdateCheckFrequency.Daily;
    public UpdateChannel UpdateChannel { get; set; } = AppIdentity.Version.Contains('-', StringComparison.Ordinal)
        ? UpdateChannel.Beta
        : UpdateChannel.Stable;
    public DateTime? UpdateReminderSnoozedUntilUtc { get; set; }
    public bool AutomaticDownloadEnabled { get; set; }
    public DateTime? LastUpdateCheckUtc { get; set; }
    public string? SkippedUpdateVersion { get; set; }
    public SavedWindowPlacement? MainWindowPlacement { get; set; }
    // v1.2.3 Native System Tray & Startup preferences
    public bool CloseToSystemTray { get; set; } = true;
    public bool MinimizeToSystemTray { get; set; }
    public bool StartWithWindows { get; set; }
    public bool StartMinimizedToTray { get; set; }
    public bool ShowBackgroundNotifications { get; set; } = true;
    public bool HasShownBackgroundTrayNotice { get; set; }
    public int BackgroundRefreshIntervalMs { get; set; } = 5000;
    public TrayIconDisplayMode TrayIconDisplayMode { get; set; } = TrayIconDisplayMode.AppLogo;
    public bool RestorePreviousPageOnStartup { get; set; } = true;
    public List<AlertRule> AlertRules { get; set; } = CreateDefaultAlertRules();

    public DeveloperProfile GetDeveloperProfile() => new(
        DeveloperName: AppIdentity.DeveloperName,
        Country: AppIdentity.DeveloperCountry,
        Email: string.IsNullOrWhiteSpace(DeveloperEmail) ? AppIdentity.DeveloperEmail : DeveloperEmail.Trim(),
        University: AppIdentity.DeveloperUniversity,
        AcademicDepartment: AppIdentity.DeveloperAcademicDepartment,
        AcademicStatus: AppIdentity.DeveloperAcademicStatus,
        Description: AppIdentity.DeveloperDescription,
        AffiliationNotice: AppIdentity.InstitutionalAffiliationNotice,
        Website: DeveloperWebsite ?? string.Empty,
        GitHub: DeveloperGitHub ?? string.Empty,
        SocialLinks: DeveloperSocialLinks ?? string.Empty);

    public static List<AlertRule> CreateDefaultAlertRules() =>
    [
        new AlertRule { Id = "cpu-temp", Name = "CPU Package Temperature", Metric = AlertMetricType.CpuTemperatureC, WarningThreshold = 80, CriticalThreshold = 92, CooldownSeconds = 60, Unit = "°C" },
        new AlertRule { Id = "cpu-load", Name = "Sustained CPU Load", Metric = AlertMetricType.CpuLoadPercent, WarningThreshold = 90, CriticalThreshold = 98, CooldownSeconds = 60, Unit = "%" },
        new AlertRule { Id = "gpu-temp", Name = "GPU Core Temperature", Metric = AlertMetricType.GpuTemperatureC, WarningThreshold = 82, CriticalThreshold = 92, CooldownSeconds = 60, Unit = "°C" },
        new AlertRule { Id = "ram-usage", Name = "Memory Pressure", Metric = AlertMetricType.RamUsagePercent, WarningThreshold = 85, CriticalThreshold = 95, CooldownSeconds = 60, Unit = "%" },
        new AlertRule { Id = "disk-temp", Name = "Storage Drive Temperature", Metric = AlertMetricType.StorageTemperatureC, WarningThreshold = 55, CriticalThreshold = 68, CooldownSeconds = 120, Unit = "°C" },
        new AlertRule { Id = "ssd-wear", Name = "SSD Wear Level Used", Metric = AlertMetricType.StorageWearUsedPercent, WarningThreshold = 80, CriticalThreshold = 92, CooldownSeconds = 3600, Unit = "%" },
        new AlertRule { Id = "bat-wear", Name = "Battery Wear Level", Metric = AlertMetricType.BatteryWearPercent, WarningThreshold = 35, CriticalThreshold = 55, CooldownSeconds = 3600, Unit = "%" }
    ];
}

public sealed record EnvironmentDiagnosticStatus(
    bool IsAdministrator,
    bool IsPawnIoInstalled,
    bool IsSmartCtlAvailable,
    string? SmartCtlPath,
    bool IsDiskSpdAvailable,
    string? DiskSpdPath,
    string DatabasePath,
    string SettingsPath,
    string? SmartCtlVersion = null,
    bool IsSmartCtlBundled = false,
    string? PawnIoStatusDetail = null,
    string SecurityPostureSummary = "Windows security intact (Secure Boot, Memory Integrity, and Defender unmodified)",
    PawnIoDiagnosticInfo? PawnIoDiagnostics = null,
    string LibreHardwareMonitorVersion = "0.9.6",
    bool IsPortableMode = false,
    bool? IsHvciEnabled = null,
    bool? IsSecureBootEnabled = null);
