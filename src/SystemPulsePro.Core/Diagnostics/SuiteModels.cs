using System.Text.Json.Serialization;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Diagnostics;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DiagnosticToolKind
{
    CpuBenchmark,
    MemoryBenchmark,
    GpuBenchmark,
    CpuStressTest,
    GpuStressTest,
    RamTester,
    VramTester,
    DiskBenchmark,
    ThermalThrottlingDetector,
    BottleneckAnalyzer,
    HardwareTopologyExplorer
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DiagnosticRunState
{
    Idle,
    PreCheck,
    Running,
    Stopping,
    Completed,
    Cancelled,
    AbortedBySafety,
    Failed
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StressProfileKind
{
    Quick,
    Standard,
    Custom
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CpuWorkloadKind
{
    Integer,
    FloatingPoint,
    SimdSse2,
    SimdAvx2Fma,
    Mixed
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GpuWorkloadKind
{
    DirectCompute,
    Direct3DRender,
    Combined
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MemoryTestPattern
{
    AllPatterns,
    WalkingOnes,
    WalkingZeros,
    Alternating,
    AddressDependent,
    SeededRandom,
    MovingInversions
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ThrottlingProvenance
{
    None,
    ConfirmedHardware,
    SuspectedTelemetry
}

[Flags]
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ThrottlingReasonFlags
{
    None = 0,
    CpuThermal = 1 << 0,
    CpuPowerLimit = 1 << 1,
    CpuCurrentLimit = 1 << 2,
    GpuThermal = 1 << 3,
    GpuPowerLimit = 1 << 4,
    GpuClockOrVoltageLimit = 1 << 5
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BottleneckClassification
{
    InsufficientEvidence,
    Balanced,
    CpuLimited,
    GpuLimited,
    RamCapacityLimited,
    VramCapacityLimited,
    StorageIoLimited,
    ThermalLimited,
    PowerLimited,
    MixedLimitation
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BottleneckConfidence
{
    Low,
    Moderate,
    High
}

public sealed record SafetyPolicyConfig
{
    public double MaxCpuTempC { get; init; } = 90.0;
    public double MaxGpuTempC { get; init; } = 85.0;
    public double MaxVramTempC { get; init; } = 95.0;
    public int MaxDurationSeconds { get; init; } = 600;
    public int MinReservedSystemRamMb { get; init; } = 2048;
    public double MinReservedSystemRamFraction { get; init; } = 0.25;
    public int MinReservedVramMb { get; init; } = 512;
    public double MaxVramAllocationFraction { get; init; } = 0.70;
    public bool AllowConservativeFallbackWithoutCpuTemp { get; init; } = false;
    public int ConservativeFallbackMaxSeconds { get; init; } = 30;
    public int ConservativeFallbackMaxIntensityPercent { get; init; } = 50;
    public bool AbortOnCalculationError { get; init; } = true;
    public bool AbortOnWheaError { get; init; } = true;
    public bool AbortOnGpuDeviceLost { get; init; } = true;
    public int WatchdogTimeoutSeconds { get; init; } = 20;
}

public sealed record SafetyPreCheckContext
{
    public DiagnosticToolKind Tool { get; init; }
    public int RequestedDurationSeconds { get; init; }
    public int RequestedIntensityPercent { get; init; } = 100;
    public long RequestedRamAllocationMb { get; init; }
    public long RequestedVramAllocationMb { get; init; }
    public long TotalSystemRamMb { get; init; }
    public long AvailableSystemRamMb { get; init; }
    public long DedicatedGpuVramMb { get; init; }
    public bool HasSupportedGpuAdapter { get; init; } = true;
    public double? CurrentCpuTempC { get; init; }
    public double? CurrentGpuTempC { get; init; }
    public double? CurrentVramTempC { get; init; }
    public bool IsTelemetryStaleOrPaused { get; init; }
    public bool IsAnotherIntensiveTestRunning { get; init; }
    public DiagnosticToolKind? ActiveOtherTool { get; init; }
}

public sealed record SafetyPreCheckResult
{
    public bool IsAllowed { get; init; }
    public bool RequiresConservativeConsent { get; init; }
    public string? HardBlockReason { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public int EffectiveMaxDurationSeconds { get; init; }
    public int EffectiveMaxIntensityPercent { get; init; }
    public long SafeRamAllocationLimitMb { get; init; }
    public long SafeVramAllocationLimitMb { get; init; }
    public bool CpuThermalSensorAvailable { get; init; }
    public bool GpuThermalSensorAvailable { get; init; }
}

public sealed record SafetyLiveTelemetry
{
    public DiagnosticToolKind Tool { get; init; }
    public double ElapsedSeconds { get; init; }
    public int EffectiveMaxDurationSeconds { get; init; }
    public double? CpuTempC { get; init; }
    public double? GpuTempC { get; init; }
    public double? VramTempC { get; init; }
    public long CalculationErrors { get; init; }
    public int WheaErrorsDelta { get; init; }
    public bool GpuDeviceLost { get; init; }
    public double SecondsSinceLastWorkerHeartbeat { get; init; }
    public bool IsTelemetryStaleOrPaused { get; init; }
    public double TelemetryStaleSeconds { get; init; }
}

public sealed record SafetyEvaluationDecision
{
    public bool ShouldAbort { get; init; }
    public string? AbortReason { get; init; }
    public string? WarningMessage { get; init; }
    public bool IsThermalLimitExceeded { get; init; }
    public bool IsDeviceLost { get; init; }
    public bool IsWheaErrorDetected { get; init; }
    public bool IsCalculationErrorAbort { get; init; }
    public bool IsWatchdogExpired { get; init; }
    public bool IsDurationExceeded { get; init; }
}

public sealed record DiagnosticMetricItem(
    string Name,
    string Value,
    string Unit,
    string Category = "Primary",
    string? ComparisonDelta = null);

public sealed record DiagnosticProgressUpdate(
    DiagnosticToolKind Tool,
    double PercentComplete,
    string Stage,
    string StatusMessage,
    long IterationsCompleted = 0,
    long ErrorsDetected = 0,
    double? LivePrimaryValue = null,
    string? LivePrimaryUnit = null,
    double? LiveSecondaryValue = null,
    string? LiveSecondaryUnit = null);

public sealed record DiagnosticRunRecord
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public DiagnosticToolKind ToolKind { get; init; }
    public string ToolDisplayName { get; init; } = string.Empty;
    public string EngineName { get; init; } = string.Empty;
    public string EngineVersion { get; init; } = AppIdentity.Version;
    public string UpstreamAttribution { get; init; } = string.Empty;
    public DateTime ExecutedAtUtc { get; init; } = DateTime.UtcNow;
    public double DurationSeconds { get; init; }
    public DiagnosticRunState FinalState { get; init; } = DiagnosticRunState.Completed;
    public string CompletionReason { get; init; } = "Completed normally";
    public string HardwareSummary { get; init; } = string.Empty;
    public string ParametersSummary { get; init; } = string.Empty;
    public string PrimaryScoreLabel { get; init; } = string.Empty;
    public double? PrimaryScoreValue { get; init; }
    public string PrimaryScoreUnit { get; init; } = string.Empty;
    public double? MaxCpuTempC { get; init; }
    public double? MaxGpuTempC { get; init; }
    public long ErrorsDetected { get; init; }
    public int ThrottlingEventsDetected { get; init; }
    public int WheaEventsDetected { get; init; }
    public bool DeviceResetDetected { get; init; }
    public IReadOnlyList<DiagnosticMetricItem> Metrics { get; init; } = [];
    public IReadOnlyList<string> ErrorSamples { get; init; } = [];
    public string Notes { get; init; } = string.Empty;

    public string ExecutedAtDisplay => ExecutedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    public string PrimaryScoreDisplay => PrimaryScoreValue.HasValue
        ? $"{PrimaryScoreValue.Value:F2} {PrimaryScoreUnit}".Trim()
        : "N/A";
}

// ---------- GPU Adapter Discovery ----------

public sealed record GpuAdapterDescriptor
{
    public int AdapterIndex { get; init; }
    public string Name { get; init; } = "Unknown GPU";
    public uint VendorId { get; init; }
    public uint DeviceId { get; init; }
    public string VendorName { get; init; } = "Unknown";
    public long DedicatedVideoMemoryBytes { get; init; }
    public long SharedSystemMemoryBytes { get; init; }
    public bool IsSoftwareAdapter { get; init; }
    public bool IsIntegrated { get; init; }
    public string Direct3DFeatureLevel { get; init; } = "Unknown";
    public bool SupportsDirectCompute5 { get; init; }
    public bool SupportsOpenCl { get; init; }
    public bool SupportsVulkan { get; init; }

    public long DedicatedVideoMemoryMb => DedicatedVideoMemoryBytes / (1024 * 1024);
    public long SharedSystemMemoryMb => SharedSystemMemoryBytes / (1024 * 1024);
    public string DisplayLabel => $"{Name} ({DedicatedVideoMemoryMb:N0} MiB VRAM · {(IsIntegrated ? "Integrated" : "Dedicated")})";
    public override string ToString() => DisplayLabel;
}

// ---------- Phase A Models: Hardware Topology, Thermal Throttling & Bottleneck Analyzer ----------

public sealed record HardwareTopologyNode
{
    public string Id { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Summary { get; init; } = string.Empty;
    public string IconGlyph { get; init; } = "\uE950";
    public IReadOnlyList<KeyValueRow> Properties { get; init; } = [];
    public IReadOnlyList<HardwareTopologyNode> Children { get; init; } = [];
}

public sealed record HardwareTopologySnapshot
{
    public DateTime CapturedAtUtc { get; init; } = DateTime.UtcNow;
    public string UpstreamAttribution { get; init; } = "Win32 topology discovery adapted from open-mpi/hwloc (BSD-3-Clause, commit 560beb3)";
    public string CpuName { get; init; } = "Unknown CPU";
    public int PackageCount { get; init; }
    public int PhysicalCoreCount { get; init; }
    public int LogicalProcessorCount { get; init; }
    public int PerformanceCoreCount { get; init; }
    public int EfficiencyCoreCount { get; init; }
    public bool HasHybridCores { get; init; }
    public bool SmtEnabled { get; init; }
    public int NumaNodeCount { get; init; }
    public int ProcessorGroupCount { get; init; }
    public IReadOnlyList<string> InstructionSets { get; init; } = [];
    public string CacheSummary { get; init; } = "N/A";
    public string MemorySummary { get; init; } = "N/A";
    public int PcieDeviceCount { get; init; }
    public int UsbDeviceCount { get; init; }
    public IReadOnlyList<HardwareTopologyNode> RootNodes { get; init; } = [];
}

public sealed record ThrottlingEventRecord(
    DateTime TimestampUtc,
    string Component,
    ThrottlingReasonFlags Reason,
    ThrottlingProvenance Provenance,
    double DurationSeconds,
    double? TemperatureC,
    double? EffectiveClockMhz,
    double? ReportedClockMhz,
    double? LoadPercent,
    double? PowerWatts,
    string Detail)
{
    public string TimeDisplay => TimestampUtc.ToLocalTime().ToString("HH:mm:ss");
    public string ProvenanceLabel => Provenance switch
    {
        ThrottlingProvenance.ConfirmedHardware => "Confirmed (Hardware Indicator)",
        ThrottlingProvenance.SuspectedTelemetry => "Suspected (Telemetry Inferred)",
        _ => "Normal"
    };
}

public sealed record ThrottlingStatusSnapshot
{
    public DateTime CapturedAtUtc { get; init; } = DateTime.UtcNow;
    public bool CpuThermalThrottling { get; init; }
    public bool CpuPowerThrottling { get; init; }
    public bool CpuCurrentThrottling { get; init; }
    public bool GpuThermalThrottling { get; init; }
    public bool GpuPowerThrottling { get; init; }
    public ThrottlingProvenance CpuProvenance { get; init; } = ThrottlingProvenance.None;
    public ThrottlingProvenance GpuProvenance { get; init; } = ThrottlingProvenance.None;
    public double? CpuTempC { get; init; }
    public double? CpuThermalLimitC { get; init; }
    public double? CpuHeadroomC { get; init; }
    public double? CpuReportedClockMhz { get; init; }
    public double? CpuEffectiveClockMhz { get; init; }
    public double? CpuClockRatioPercent { get; init; }
    public double? CpuLoadPercent { get; init; }
    public double? CpuPowerWatts { get; init; }
    public double? GpuTempC { get; init; }
    public double? GpuThermalLimitC { get; init; }
    public double? GpuHeadroomC { get; init; }
    public double? GpuClockMhz { get; init; }
    public double? GpuLoadPercent { get; init; }
    public double? GpuPowerWatts { get; init; }
    public bool IsIdleProtected { get; init; }
    public bool AnyThrottlingActive =>
        CpuThermalThrottling || CpuPowerThrottling || CpuCurrentThrottling || GpuThermalThrottling || GpuPowerThrottling;
    public int TotalEventsRecorded { get; init; }
    public string StatusSummary { get; init; } = "No throttling detected";
    public string TechnicalExplanation { get; init; } = string.Empty;
    public IReadOnlyList<ThrottlingEventRecord> RecentEvents { get; init; } = [];
}

public sealed record BottleneckEvidenceItem(
    string Subsystem,
    string MetricName,
    string ObservedValue,
    double SaturationScore,
    string ContributionNote);

public sealed record BottleneckAnalysisResult
{
    public DateTime CapturedAtUtc { get; init; } = DateTime.UtcNow;
    public double ObservationWindowSeconds { get; init; }
    public int SampleCount { get; init; }
    public BottleneckClassification Classification { get; init; } = BottleneckClassification.InsufficientEvidence;
    public string ClassificationLabel { get; init; } = "Insufficient Evidence";
    public BottleneckConfidence Confidence { get; init; } = BottleneckConfidence.Low;
    public string Summary { get; init; } = "Collecting active workload telemetry...";
    public string DetailedExplanation { get; init; } = string.Empty;
    public double? CpuAveragePercent { get; init; }
    public double? CpuMaxCorePercent { get; init; }
    public double? GpuLoadPercent { get; init; }
    public double? VramPressurePercent { get; init; }
    public double? RamPressurePercent { get; init; }
    public double? StorageQueueDepth { get; init; }
    public double? StorageAvgLatencyMs { get; init; }
    public double? StorageThroughputMbPerSec { get; init; }
    public bool ThermalThrottlingObserved { get; init; }
    public bool PowerThrottlingObserved { get; init; }
    public IReadOnlyList<BottleneckEvidenceItem> EvidenceItems { get; init; } = [];
}

// ---------- Phase B/C/D Worker Requests & JSON IPC Protocol ----------

public sealed record CpuBenchmarkRequest
{
    public int ThreadCount { get; init; } = Environment.ProcessorCount;
    public bool RunSingleCore { get; init; } = true;
    public bool RunMultiCore { get; init; } = true;
    public bool IncludeSimd { get; init; } = true;
    public bool IncludeCompression { get; init; } = true;
    public bool IncludeCryptography { get; init; } = true;
    public int WorkloadDurationSeconds { get; init; } = 3;
}

public sealed record MemoryBenchmarkRequest
{
    public int WorkingSetMb { get; init; } = 256;
    public int ThreadCount { get; init; } = Environment.ProcessorCount;
    public bool RunCacheSweep { get; init; } = true;
    public bool RunRandomLatency { get; init; } = true;
    public bool PinNumaNode { get; init; } = false;
    public int NumaNodeIndex { get; init; } = 0;
}

public sealed record GpuBenchmarkRequest
{
    public int AdapterIndex { get; init; } = 0;
    public bool RunDirect3DRender { get; init; } = true;
    public bool RunDirectCompute { get; init; } = true;
    public bool RunVramBandwidth { get; init; } = true;
    public int RenderResolutionWidth { get; init; } = 1920;
    public int RenderResolutionHeight { get; init; } = 1080;
    public int DurationSecondsPerStage { get; init; } = 5;
}

public sealed record CpuStressRequest
{
    public StressProfileKind Profile { get; init; } = StressProfileKind.Quick;
    public CpuWorkloadKind Workload { get; init; } = CpuWorkloadKind.Mixed;
    public int ThreadCount { get; init; } = Environment.ProcessorCount;
    public ulong CoreAffinityMask { get; init; } = 0; // 0 = all available logical processors
    public int IntensityPercent { get; init; } = 85;
    public int DurationSeconds { get; init; } = 60;
    public bool InjectSimulatedErrorForTest { get; init; } = false;
}

public sealed record GpuStressRequest
{
    public int AdapterIndex { get; init; } = 0;
    public StressProfileKind Profile { get; init; } = StressProfileKind.Quick;
    public GpuWorkloadKind Workload { get; init; } = GpuWorkloadKind.Combined;
    public int IntensityPercent { get; init; } = 85;
    public int DurationSeconds { get; init; } = 60;
    public bool InjectSimulatedErrorForTest { get; init; } = false;
}

public sealed record RamTestRequest
{
    public long AllocationMb { get; init; } = 1024;
    public int ThreadCount { get; init; } = Math.Max(1, Environment.ProcessorCount / 2);
    public int DurationSeconds { get; init; } = 60;
    public int MaxPasses { get; init; } = 2;
    public MemoryTestPattern Pattern { get; init; } = MemoryTestPattern.AllPatterns;
    public uint DeterministicSeed { get; init; } = 0x51A7F3C9;
    public bool InjectSimulatedErrorForTest { get; init; } = false;
}

public sealed record VramTestRequest
{
    public int AdapterIndex { get; init; } = 0;
    public long AllocationMb { get; init; } = 512;
    public int DurationSeconds { get; init; } = 45;
    public int MaxPasses { get; init; } = 2;
    public MemoryTestPattern Pattern { get; init; } = MemoryTestPattern.AllPatterns;
    public uint DeterministicSeed { get; init; } = 0x51A7F3C9;
    public bool InjectSimulatedErrorForTest { get; init; } = false;
}

public sealed record DiagnosticWorkerCommand
{
    public string CommandType { get; init; } = string.Empty; // DiscoverGpus | CpuBenchmark | MemoryBenchmark | GpuBenchmark | CpuStressTest | GpuStressTest | RamTester | VramTester
    public int ParentProcessId { get; init; }
    public CpuBenchmarkRequest? CpuBenchmark { get; init; }
    public MemoryBenchmarkRequest? MemoryBenchmark { get; init; }
    public GpuBenchmarkRequest? GpuBenchmark { get; init; }
    public CpuStressRequest? CpuStress { get; init; }
    public GpuStressRequest? GpuStress { get; init; }
    public RamTestRequest? RamTest { get; init; }
    public VramTestRequest? VramTest { get; init; }
}

public sealed record DiagnosticWorkerEvent
{
    public string EventType { get; init; } = string.Empty; // Heartbeat | Progress | Completed | Error | GpuAdapters
    public DateTime TimestampUtc { get; init; } = DateTime.UtcNow;
    public DiagnosticProgressUpdate? Progress { get; init; }
    public DiagnosticRunRecord? Result { get; init; }
    public IReadOnlyList<GpuAdapterDescriptor>? GpuAdapters { get; init; }
    public string? ErrorMessage { get; init; }
    public bool DeviceLost { get; init; }
}
