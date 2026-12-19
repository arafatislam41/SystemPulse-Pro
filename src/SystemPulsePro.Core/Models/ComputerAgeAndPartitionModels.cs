namespace SystemPulsePro.Core.Models;

public enum FirmwareBootMode
{
    Unknown,
    Uefi,
    LegacyBios
}

public enum AgeConfidenceLevel
{
    Unavailable,
    Low,
    Medium,
    High
}

public enum PartitionStyle
{
    Unknown,
    Gpt,
    Mbr,
    Raw
}

public enum PartitionRole
{
    Unknown,
    EfiSystem,
    Recovery,
    MicrosoftReserved,
    SystemBoot,
    BasicData,
    LinuxFilesystem,
    LinuxSwap,
    Other,
    Unallocated
}

public sealed record HardwareManufactureDateInfo(
    string Component,
    string DeviceName,
    DateTime? ManufactureDateUtc,
    string DisplayDate,
    string Source);

public sealed record BootShutdownEvent(
    DateTime TimestampUtc,
    string EventType,
    int EventId,
    string Source,
    string Summary);

public sealed record AgeEvidenceItem(
    string Source,
    DateTime? ObservedDateUtc,
    string DisplayValue,
    string Caveat);

public sealed record ComputerAgeAndUsageInfo
{
    public string EstimatedAgeDisplay { get; init; } = "N/A";
    public double? EstimatedAgeYears { get; init; }
    public AgeConfidenceLevel Confidence { get; init; } = AgeConfidenceLevel.Unavailable;
    public string ConfidenceLabel => Confidence.ToString().ToUpperInvariant();
    public string EvidenceSourceSummary { get; init; } = "Insufficient system date artifacts available.";
    public string CaveatDisclaimer { get; init; } =
        "Estimated from system/hardware metadata. BIOS release dates and Windows installation dates reflect firmware updates or OS installs, NOT the exact computer purchase date.";

    public FirmwareBootMode FirmwareBootMode { get; init; } = FirmwareBootMode.Unknown;
    public string FirmwareBootModeLabel => FirmwareBootMode switch
    {
        FirmwareBootMode.Uefi => "UEFI",
        FirmwareBootMode.LegacyBios => "Legacy BIOS",
        _ => "Unknown (N/A)"
    };

    public DateTime? BiosReleaseDateUtc { get; init; }
    public DateTime? WindowsInstallDateUtc { get; init; }
    public DateTime? LastBootTimeUtc { get; init; }
    public TimeSpan CurrentUptime { get; init; }

    public int? RecordedBootCount { get; init; }
    public int? RecordedCleanShutdownCount { get; init; }
    public int? RecordedUnexpectedShutdownCount { get; init; }
    public DateTime? EarliestEventLogDateUtc { get; init; }
    public string EventLogStatusNote { get; init; } = "Checking Windows System Event Log...";

    public IReadOnlyList<AgeEvidenceItem> EvidenceItems { get; init; } = [];
    public IReadOnlyList<HardwareManufactureDateInfo> HardwareManufactureDates { get; init; } = [];
    public IReadOnlyList<BootShutdownEvent> RecentBootShutdownEvents { get; init; } = [];

    public string BiosReleaseDateDisplay => BiosReleaseDateUtc.HasValue
        ? BiosReleaseDateUtc.Value.ToString("yyyy-MM-dd")
        : "N/A";

    public string WindowsInstallDateDisplay => WindowsInstallDateUtc.HasValue
        ? WindowsInstallDateUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
        : "N/A";

    public string LastBootTimeDisplay => LastBootTimeUtc.HasValue
        ? LastBootTimeUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
        : "N/A";

    public string CurrentUptimeDisplay =>
        $"{(int)CurrentUptime.TotalDays}d {CurrentUptime.Hours:D2}h {CurrentUptime.Minutes:D2}m";
}

public sealed record DiskPartitionInfo
{
    public int? PartitionNumber { get; init; }
    public long OffsetBytes { get; init; }
    public long SizeBytes { get; init; }
    public string? DriveLetter { get; init; }
    public string VolumeLabel { get; init; } = string.Empty;
    public string FileSystem { get; init; } = "N/A";
    public PartitionRole Role { get; init; } = PartitionRole.Unknown;
    public string? GptTypeGuid { get; init; }
    public int? MbrType { get; init; }
    public bool IsBoot { get; init; }
    public bool IsSystem { get; init; }
    public bool IsActive { get; init; }
    public bool IsHidden { get; init; }
    public bool IsEfi { get; init; }
    public bool IsRecovery { get; init; }
    public double PercentOfDisk { get; init; }

    public string DisplayTitle => Role == PartitionRole.Unallocated
        ? "Unallocated"
        : !string.IsNullOrWhiteSpace(DriveLetter)
            ? $"{DriveLetter} {(string.IsNullOrWhiteSpace(VolumeLabel) ? "" : $"({VolumeLabel})")}".Trim()
            : RoleLabel;

    public string RoleLabel => Role switch
    {
        PartitionRole.EfiSystem => "EFI System",
        PartitionRole.Recovery => "Recovery",
        PartitionRole.MicrosoftReserved => "MSR",
        PartitionRole.SystemBoot => "System / Boot",
        PartitionRole.BasicData => "Basic Data",
        PartitionRole.LinuxFilesystem => "Linux Filesystem",
        PartitionRole.LinuxSwap => "Linux Swap",
        PartitionRole.Unallocated => "Unallocated",
        PartitionRole.Other => "Other",
        _ => "Unknown"
    };

    public string FlagsDisplay
    {
        get
        {
            var flags = new List<string>();
            if (IsEfi) flags.Add("EFI");
            if (IsSystem) flags.Add("System");
            if (IsBoot) flags.Add("Boot");
            if (IsRecovery) flags.Add("Recovery");
            if (IsActive) flags.Add("Active");
            if (IsHidden) flags.Add("Hidden");
            if (Role == PartitionRole.MicrosoftReserved) flags.Add("MSR");
            if (Role == PartitionRole.Unallocated) flags.Add("Unallocated");
            return flags.Count > 0 ? string.Join(", ", flags) : "Standard";
        }
    }

    public string SizeDisplay => MetricFormatter.FormatBinaryBytes(SizeBytes);
    public string OffsetDisplay => MetricFormatter.FormatBinaryBytes(OffsetBytes);
}

public sealed record DiskPartitionLayout
{
    public int DiskIndex { get; init; }
    public PartitionStyle PartitionStyle { get; init; } = PartitionStyle.Unknown;
    public long? CapacityBytes { get; init; }
    public long? AllocatedBytes { get; init; }
    public long? UnallocatedBytes { get; init; }
    public int PartitionCount { get; init; }
    public int? LogicalSectorSizeBytes { get; init; }
    public int? PhysicalSectorSizeBytes { get; init; }
    public FirmwareBootMode FirmwareBootMode { get; init; } = FirmwareBootMode.Unknown;
    public IReadOnlyList<DiskPartitionInfo> Partitions { get; init; } = [];
    public string? DiagnosticNotes { get; init; }

    public string PartitionStyleLabel => PartitionStyle switch
    {
        PartitionStyle.Gpt => "GPT",
        PartitionStyle.Mbr => "MBR",
        PartitionStyle.Raw => "RAW",
        _ => "Unknown"
    };

    public string CapacityDisplay => MetricFormatter.FormatBinaryBytes(CapacityBytes);
    public string AllocatedDisplay => MetricFormatter.FormatBinaryBytes(AllocatedBytes);
    public string UnallocatedDisplay => MetricFormatter.FormatBinaryBytes(UnallocatedBytes);

    public string SectorSizeDisplay => (LogicalSectorSizeBytes, PhysicalSectorSizeBytes) switch
    {
        (int log, int phy) when log == phy => $"{log:N0} B (Native)",
        (int log, int phy) => $"{log:N0} B logical / {phy:N0} B physical",
        (int log, null) => $"{log:N0} B logical / N/A physical",
        (null, int phy) => $"N/A logical / {phy:N0} B physical",
        _ => "N/A"
    };

    public string BootModeDisplay => FirmwareBootMode switch
    {
        FirmwareBootMode.Uefi => "UEFI",
        FirmwareBootMode.LegacyBios => "Legacy BIOS",
        _ => "Unknown"
    };
}
