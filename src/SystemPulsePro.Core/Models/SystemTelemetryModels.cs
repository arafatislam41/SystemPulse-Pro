namespace SystemPulsePro.Core.Models;

public sealed record PowerRailReading(
    string Component,
    string SensorName,
    double? Watts,
    DataProvenance Provenance,
    string Source,
    bool IsSubRail = false);

public sealed record PowerMetrics
{
    public double? CpuPackageWatts { get; init; }
    public DataProvenance CpuPowerProvenance { get; init; } = DataProvenance.Unavailable;
    public double? GpuTotalWatts { get; init; }
    public DataProvenance GpuPowerProvenance { get; init; } = DataProvenance.Unavailable;
    public double? DramWatts { get; init; }
    public DataProvenance DramPowerProvenance { get; init; } = DataProvenance.Unavailable;
    public double? MotherboardWatts { get; init; }
    public double? StorageWatts { get; init; }
    public double? BatteryDischargeWatts { get; init; }
    public double? BatteryChargeWatts { get; init; }
    public DataProvenance BatteryPowerProvenance { get; init; } = DataProvenance.Unavailable;
    public double? PsuMeasuredWatts { get; init; }
    public DataProvenance PsuPowerProvenance { get; init; } = DataProvenance.Unavailable;

    /// <summary>
    /// Direct total wall / PSU / DC system power measurement ONLY when an actual PSU telemetry sensor or discharging battery sensor exists.
    /// Strictly null (Unavailable / N/A) otherwise — never populated from component sums or estimates.
    /// </summary>
    public double? WallPowerWatts { get; init; }
    public DataProvenance WallPowerProvenance { get; init; } = DataProvenance.Unavailable;
    public string WallPowerNote { get; init; } = "No PSU wall power meter or DC battery discharge sensor available.";

    /// <summary>
    /// Sum of ONLY non-overlapping directly measured component hardware rails (never includes sub-rails, double-counted iGPU, or estimates).
    /// </summary>
    public double? MeasuredComponentSumWatts { get; init; }
    public string MeasuredComponentSummary { get; init; } = "No hardware power rails exposed.";

    /// <summary>
    /// Explicitly estimated total system draw ONLY when CPU package power is actually measured.
    /// Always paired with EstimationMethodology and displayed with an ESTIMATED badge.
    /// </summary>
    public double? EstimatedSystemWatts { get; init; }
    public DataProvenance SystemTotalProvenance { get; init; } = DataProvenance.Unavailable;
    public bool IsEstimateIncomplete { get; init; }
    public string EstimationMethodology { get; init; } = "No power sensors available for measurement or estimation.";

    // Session Min / Max / Avg & Idle vs Load statistics
    public SensorStatValue? MeasuredPowerStats { get; init; }
    public SensorStatValue? EstimatedPowerStats { get; init; }
    public SensorStatValue? WallPowerStats { get; init; }
    public double? IdlePowerBaselineWatts { get; init; }
    public double? LoadPowerAverageWatts { get; init; }

    // Timestamp-aware energy integration (Wh / kWh) & configurable electricity tariff cost
    public double SessionMeasuredWh { get; init; }
    public double SessionEstimatedWh { get; init; }
    public double SessionWallWh { get; init; }
    public double ActiveSessionWh { get; init; }
    public DataProvenance SessionEnergyProvenance { get; init; } = DataProvenance.Unavailable;
    public TimeSpan SessionEnergyDuration { get; init; }
    public double TariffRatePerKwh { get; init; } = 8.95;
    public string CurrencyCode { get; init; } = "BDT";
    public string CurrencySymbol { get; init; } = "৳";
    public double? EstimatedSessionCost { get; init; }
    public double? EstimatedHourlyCost { get; init; }
    public double? EstimatedDailyCost { get; init; }
    public double? EstimatedMonthlyCost { get; init; }

    public string? ActivePowerPlan { get; init; }
    public bool? IsOnAcPower { get; init; }
    public IReadOnlyList<PowerRailReading> Rails { get; init; } = [];
}

public sealed record DailyEnergySummary(
    string DateLocal,
    double MeasuredWh,
    double EstimatedWh,
    double WallWh,
    double PeakWatts,
    double AverageWatts,
    int SampleCount)
{
    public double PrimaryWh => WallWh > 0 ? WallWh : (EstimatedWh > 0 ? EstimatedWh : MeasuredWh);
    public double PrimaryKwh => PrimaryWh / 1000.0;
    public string ProvenanceLabel => WallWh > 0 ? "Wall Measured" : (EstimatedWh > 0 ? "Estimated" : "Measured Component");
}

public sealed record TemperatureSensorReading(
    string HardwareName,
    string Category,
    string SensorName,
    double? CurrentC,
    double? MinC,
    double? MaxC,
    HealthState State,
    double? AvgC = null,
    string Source = "LibreHardwareMonitor",
    string Reliability = "Direct Sensor",
    string Role = "General",
    DateTime? LastUpdatedUtc = null,
    bool IsStale = false);

public sealed record FanSensorReading(
    string HardwareName,
    string SensorName,
    double? Rpm,
    double? ControlPercent,
    HealthState State,
    double? MinRpm = null,
    double? MaxRpm = null,
    double? AvgRpm = null,
    string Source = "LibreHardwareMonitor",
    string Reliability = "Tachometer",
    string Role = "System Fan",
    DateTime? LastUpdatedUtc = null,
    bool IsStale = false);

public sealed record VoltageSensorReading(
    string HardwareName,
    string SensorName,
    string Role,
    double? CurrentV,
    double? MinV,
    double? MaxV,
    double? AvgV,
    string Source,
    string Reliability,
    HealthState State,
    DateTime? LastUpdatedUtc = null,
    bool IsStale = false);

public sealed record MotherboardMetrics
{
    public string BoardName { get; init; } = "Unknown Motherboard";
    public string? SuperIoChipName { get; init; }
    public bool IsSuperIoDetected { get; init; }
    public string DataSource { get; init; } = "WMI / LibreHardwareMonitor";
    public double? MotherboardTempC { get; init; }
    public double? VrmTempC { get; init; }
    public double? ChipsetTempC { get; init; }
    public double? CpuFanRpm { get; init; }
    public double? CpuOptFanRpm { get; init; }
    public double? AioPumpRpm { get; init; }
    public double? Rail12V { get; init; }
    public double? Rail5V { get; init; }
    public double? Rail33V { get; init; }
    public double? VcoreV { get; init; }
    public double? VsocV { get; init; }
    public IReadOnlyList<TemperatureSensorReading> Temperatures { get; init; } = [];
    public IReadOnlyList<FanSensorReading> Fans { get; init; } = [];
    public IReadOnlyList<VoltageSensorReading> Voltages { get; init; } = [];
    public string? SensorNotes { get; init; }
}

public sealed record ThermalFanMetrics
{
    public IReadOnlyList<TemperatureSensorReading> Temperatures { get; init; } = [];
    public IReadOnlyList<FanSensorReading> Fans { get; init; } = [];
    public double? MaxSystemTemperatureC { get; init; }
    public double? AverageCpuGpuTemperatureC { get; init; }
    public int ActiveFanCount { get; init; }
    public string ThermalStatusSummary { get; init; } = "No temperature sensors detected";
}

public sealed record BatteryMetrics
{
    public bool HasBattery { get; init; }
    public bool IsUpsDevice { get; init; }
    public PowerBackupSourceKind PowerBackupKind { get; init; } = PowerBackupSourceKind.None;
    public string Name { get; init; } = "No Battery Detected";
    public string Manufacturer { get; init; } = "N/A";
    public string Chemistry { get; init; } = "N/A";
    public string StatusText { get; init; } = "N/A";
    public bool? IsAcConnected { get; init; }
    public double? ChargePercent { get; init; }
    public double? DesignCapacityMwh { get; init; }
    public double? FullChargeCapacityMwh { get; init; }
    public double? RemainingCapacityMwh { get; init; }
    public double? WearLevelPercent { get; init; }
    public double? HealthPercent { get; init; }
    public double? VoltageV { get; init; }
    public double? ChargeRateWatts { get; init; }
    public double? DischargeRateWatts { get; init; }
    public TimeSpan? EstimatedRuntimeRemaining { get; init; }
    public int? CycleCount { get; init; }
    public double? TemperatureC { get; init; }
    public HealthState HealthState { get; init; } = HealthState.Unknown;
    public string? Notes { get; init; }
}

public sealed record NetworkAdapterMetric(
    string Name,
    double? UploadKbps,
    double? DownloadKbps,
    long? LinkSpeedMbps,
    bool IsUp);

public sealed record HealthDiagnosticItem(
    string Component,
    HealthState Severity,
    string Title,
    string Detail);

public sealed record SystemHealthSummary
{
    public int? OverallScore { get; init; }
    public HealthState OverallState { get; init; } = HealthState.Unknown;
    public HealthState CpuState { get; init; } = HealthState.Unknown;
    public HealthState GpuState { get; init; } = HealthState.Unknown;
    public HealthState MemoryState { get; init; } = HealthState.Unknown;
    public HealthState StorageState { get; init; } = HealthState.Unknown;
    public HealthState ThermalState { get; init; } = HealthState.Unknown;
    public HealthState BatteryState { get; init; } = HealthState.Unknown;
    public string Headline { get; init; } = "Collecting hardware telemetry...";
    public IReadOnlyList<HealthDiagnosticItem> Diagnostics { get; init; } = [];
}

public sealed record HardwareSnapshot
{
    public DateTime TimestampUtc { get; init; } = DateTime.UtcNow;
    public CpuMetrics Cpu { get; init; } = new();
    public IReadOnlyList<GpuMetrics> Gpus { get; init; } = [];
    public RamMetrics Ram { get; init; } = new();
    public IReadOnlyList<StorageDriveInfo> StorageDrives { get; init; } = [];
    public PowerMetrics Power { get; init; } = new();
    public ThermalFanMetrics ThermalsAndFans { get; init; } = new();
    public MotherboardMetrics Motherboard { get; init; } = new();
    public BatteryMetrics Battery { get; init; } = new();
    public IReadOnlyList<NetworkAdapterMetric> NetworkAdapters { get; init; } = [];
    public SystemHealthSummary Health { get; init; } = new();
    public ComputerAgeAndUsageInfo ComputerAge { get; init; } = new();
    public FirmwareBootMode FirmwareBootMode { get; init; } = FirmwareBootMode.Unknown;
    public bool IsElevated { get; init; }
    public bool IsPawnIoInstalled { get; init; }
    public PawnIoDiagnosticInfo? PawnIoStatus { get; init; }
    public string LibreHardwareMonitorVersion { get; init; } = "0.9.6";
    public HardwareAccessMode ActiveAccessMode { get; init; } = HardwareAccessMode.Standard;
    public DateTime? LastSuccessfulPollUtc { get; init; }
    public bool IsSnapshotStale { get; init; }
    public string SensorBackendStatus { get; init; } = "Initializing";
    public int ActiveSensorCount { get; init; }
    public IReadOnlyList<string> MissingSensorHints { get; init; } = [];
    public IReadOnlyList<SensorDiagnosticEntry> SensorDiagnostics { get; init; } = [];
    public SmartCtlProbeDiagnostics? SmartCtlStatus { get; init; }
}
