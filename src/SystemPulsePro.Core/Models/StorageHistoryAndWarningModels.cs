namespace SystemPulsePro.Core.Models;

public sealed record StorageHealthSnapshotRecord
{
    public long Id { get; init; }
    public string DriveUid { get; init; } = string.Empty;
    public string DisplayModel { get; init; } = "Unknown Drive";
    public string InterfaceBus { get; init; } = "Unknown";
    public StorageMediaKind MediaKind { get; init; } = StorageMediaKind.Unknown;
    public DateTime CapturedUtc { get; init; } = DateTime.UtcNow;
    public HealthState HealthState { get; init; } = HealthState.Unknown;
    public double? TemperatureC { get; init; }
    public long? PowerOnHours { get; init; }
    public long? PowerCycleCount { get; init; }
    public double? WearLevelUsedPercent { get; init; }
    public double? HealthRemainingPercent { get; init; }
    public long? TotalBytesWritten { get; init; }
    public long? TotalBytesRead { get; init; }
    public long? ReallocatedSectors { get; init; }
    public long? PendingSectors { get; init; }
    public long? UncorrectableSectors { get; init; }
    public long? InterfaceCrcErrors { get; init; }
    public long? UnsafeShutdowns { get; init; }
    public long? MediaErrors { get; init; }
    public double? AvailableSparePercent { get; init; }
    public double? AvailableSpareThresholdPercent { get; init; }
    public int? NvmeCriticalWarningFlags { get; init; }
    public long? StartStopCount { get; init; }
    public long? LoadUnloadCycleCount { get; init; }
    public string SmartSource { get; init; } = string.Empty;
}

public sealed record TrackedStorageDriveSummary(
    string DriveUid,
    string DisplayModel,
    string InterfaceBus,
    StorageMediaKind MediaKind,
    DateTime FirstSeenUtc,
    DateTime LastSeenUtc,
    int SnapshotCount,
    HealthState LatestHealthState)
{
    public override string ToString() => DisplayModel;
}

public sealed record StorageAttributeComparisonRow(
    string AttributeName,
    string PreviousValue,
    string CurrentValue,
    string DeltaDisplay,
    EarlyWarningSeverity Status,
    string LastChangedDisplay);

public enum EarlyWarningSeverity
{
    Normal = 0,
    Information = 1,
    Attention = 2,
    Warning = 3,
    Critical = 4,
    Unavailable = 5
}

public enum HardwareWarningCategory
{
    MediaDegradation,
    CableOrInterface,
    PowerInterruption,
    Thermal,
    EnduranceWear,
    CpuGpuThrottling,
    GpuDriverReset,
    MemoryHardwareError,
    BatteryDegradation,
    CoverageIncomplete
}

public sealed record HardwareEarlyWarning
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string DedupKey { get; init; } = string.Empty;
    public EarlyWarningSeverity Severity { get; init; } = EarlyWarningSeverity.Normal;
    public HardwareWarningCategory Category { get; init; } = HardwareWarningCategory.CoverageIncomplete;
    public string ComponentName { get; init; } = string.Empty;
    public string WhatHappened { get; init; } = string.Empty;
    public string Evidence { get; init; } = string.Empty;
    public DateTime DetectedUtc { get; init; } = DateTime.UtcNow;
    public string PreviousValue { get; init; } = "N/A";
    public string CurrentValue { get; init; } = "N/A";
    public string Confidence { get; init; } = "Confirmed";
    public string RecommendedAction { get; init; } = string.Empty;
    public bool IsAcknowledged { get; init; }
    public DateTime? SnoozedUntilUtc { get; init; }
}
