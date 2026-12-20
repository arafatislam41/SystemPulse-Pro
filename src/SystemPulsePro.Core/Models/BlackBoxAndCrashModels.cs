namespace SystemPulsePro.Core.Models;

public sealed record BlackBoxFrame
{
    public DateTime TimestampUtc { get; init; } = DateTime.UtcNow;
    public double? CpuLoadPct { get; init; }
    public double? CpuTempC { get; init; }
    public double? CpuClockMhz { get; init; }
    public double? CpuPowerW { get; init; }
    public double? GpuLoadPct { get; init; }
    public double? GpuTempC { get; init; }
    public double? GpuClockMhz { get; init; }
    public double? GpuPowerW { get; init; }
    public double? GpuVramUsedMb { get; init; }
    public double? RamUsedPct { get; init; }
    public double? RamAvailableGb { get; init; }
    public double? MaxDriveTempC { get; init; }
    public double? PrimaryFanRpm { get; init; }
    public bool ThermalThrottling { get; init; }
    public string? ActiveWorkload { get; init; }
}

public enum IncidentConfidence
{
    InsufficientEvidence = 0,
    Possible = 1,
    Probable = 2,
    Confirmed = 3
}

public sealed record CrashIncidentRecord
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public DateTime OccurredUtc { get; init; } = DateTime.UtcNow;
    public string ProviderName { get; init; } = string.Empty;
    public string ChannelName { get; init; } = "System";
    public int EventId { get; init; }
    public string IncidentKind { get; init; } = "System Event";
    public string Summary { get; init; } = string.Empty;
    public string ConfirmedEvidence { get; init; } = string.Empty;
    public string PossibleContributingFactors { get; init; } = string.Empty;
    public IncidentConfidence Confidence { get; init; } = IncidentConfidence.InsufficientEvidence;
    public string? BugCheckCode { get; init; }
    public string? MinidumpMetadata { get; init; }
    public string RecommendedSteps { get; init; } = string.Empty;
    public IReadOnlyList<BlackBoxFrame> PreIncidentFrames { get; init; } = [];
}
