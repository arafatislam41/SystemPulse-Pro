namespace SystemPulsePro.Core.Models;

public enum DriverStatus
{
    UpToDate,
    UpdateAvailable,
    RecommendedUpdate,
    OptionalUpdate,
    MissingDriver,
    Downgraded,
    DriverProblem,
    DisabledDevice,
    Incompatible,
    CurrentDriverNewer,
    Unknown,
    RestartRequired,
    ReviewRequired
}

public enum DriverDeviceCategory
{
    Graphics,
    Audio,
    Network,
    WiFi,
    Bluetooth,
    Chipset,
    StorageControllers,
    Usb,
    Camera,
    KeyboardAndMouse,
    Touchpad,
    Printers,
    SystemDevices,
    OtherDevices
}

public enum DriverMatchTier
{
    None = 0,
    CompatibleId = 1,
    HardwareIdBase = 2,
    HardwareIdSubsystem = 3,
    ExactHardwareId = 4
}

public enum DriverInstallOutcomeState
{
    NotStarted,
    Staged,
    Installed,
    Active,
    AlreadyCurrent,
    BetterDriverAlreadyInstalled,
    NoMatchingDevice,
    Skipped,
    RestartPending,
    CancelledByUser,
    SignatureVerificationFailed,
    BlockedBySecurity,
    Failed
}

public enum DriverIndexCheckSchedule
{
    Never,
    Weekly,
    Monthly
}

public sealed record InstalledDriverDevice
{
    public string DeviceInstanceId { get; init; } = string.Empty;
    public string DeviceName { get; init; } = "Unknown Device";
    public string Manufacturer { get; init; } = "Unknown";
    public string DeviceClass { get; init; } = string.Empty;
    public DriverDeviceCategory Category { get; init; } = DriverDeviceCategory.OtherDevices;
    public string? DriverProvider { get; init; }
    public string? DriverVersion { get; init; }
    public DateTime? DriverDateUtc { get; init; }
    public string? InfFileName { get; init; }
    public string? DriverPackageName { get; init; }
    public string? SignerName { get; init; }
    public bool IsSigned { get; init; }
    public bool IsInboxMicrosoftDriver { get; init; }
    public bool IsPresent { get; init; } = true;
    public bool IsStatusOk { get; init; } = true;
    public bool IsDisabled { get; init; }
    public int ProblemCode { get; init; }
    public string? ProblemDescription { get; init; }
    public bool HasDriverInstalled { get; init; }
    public bool IsRestartRequired { get; init; }
    public IReadOnlyList<string> HardwareIds { get; init; } = [];
    public IReadOnlyList<string> CompatibleIds { get; init; } = [];
    public string Architecture { get; init; } = "x64";
    public bool IsDchDriver { get; init; }
    public bool IsActiveNetworkAdapter { get; init; }
}

public sealed record DriverIndexEntry
{
    public string PackageId { get; init; } = string.Empty;
    public string DriverPackName { get; init; } = string.Empty;
    public string InfRelativePath { get; init; } = string.Empty;
    public string? CatalogFileName { get; init; }
    public string Provider { get; init; } = string.Empty;
    public string DeviceDescription { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public DateTime? ReleaseDateUtc { get; init; }
    public string Architecture { get; init; } = "x64";
    public int MinWindowsMajor { get; init; } = 10;
    public int MinWindowsBuild { get; init; } = 10240;
    public int? MaxWindowsBuild { get; init; }
    public bool IsSignedWhql { get; init; } = true;
    public bool IsDchCompatible { get; init; } = true;
    public bool IsOemSpecific { get; init; }
    public long RequiredDownloadBytes { get; init; }
    public long FullDriverPackBytes { get; init; }
    public string? DownloadUrl { get; init; }
    public string? ExpectedSha256 { get; init; }
    public bool RequiresPeerToPeerTransfer { get; init; }
    public bool RestartLikelyRequired { get; init; }
    public IReadOnlyList<string> HardwareIds { get; init; } = [];
    public IReadOnlyList<string> CompatibleIds { get; init; } = [];
    public string SourceName { get; init; } = "Snappy Driver Installer Index";
}

public sealed record DriverIndexMetadata
{
    public string ProviderName { get; init; } = "Snappy Driver Installer (SDI)";
    public string IndexVersion { get; init; } = "Unavailable";
    public DateTime? LastUpdatedUtc { get; init; }
    public int EntryCount { get; init; }
    public int DriverPackCount { get; init; }
    public bool IsAvailable { get; init; }
    public bool IsOfflineCache { get; init; }
    public string StatusMessage { get; init; } = "No local SDI index loaded.";
}

public sealed record DriverEvaluationResult
{
    public InstalledDriverDevice Device { get; init; } = new();
    public DriverIndexEntry? AvailablePackage { get; init; }
    public DriverStatus Status { get; init; } = DriverStatus.Unknown;
    public DriverMatchTier MatchTier { get; init; } = DriverMatchTier.None;
    public int WindowsRankScore { get; init; } = int.MaxValue;
    public bool IsHighRisk { get; init; }
    public string? HighRiskReason { get; init; }
    public bool IsIgnoredVersion { get; init; }
    public bool RequiresRestart { get; init; }
    public string RecommendationReason { get; init; } = string.Empty;
    public string CompatibilityDetails { get; init; } = string.Empty;
    public string? ConfirmedPreviousNewerVersion { get; init; }
    public bool IsSelectedForInstall { get; set; }
    public DriverSignatureVerificationResult? DownloadedPackageVerification { get; set; }

    // Human-readable UI display properties (never raw enum names)
    public string StatusDisplay => Drivers.DriverDisplayFormatting.FormatStatusLabel(Status);
    public string ActionDisplay => Drivers.DriverDisplayFormatting.FormatActionLabel(Status);
    public string MatchTierDisplay => Drivers.DriverDisplayFormatting.FormatMatchTierLabel(MatchTier);
    public string DownloadSizeDisplay => AvailablePackage is null
        ? "N/A"
        : Drivers.DriverDisplayFormatting.FormatIecBytes(
            AvailablePackage.FullDriverPackBytes > 0 ? AvailablePackage.FullDriverPackBytes : AvailablePackage.RequiredDownloadBytes);
    public string InstalledDateDisplay => Device.DriverDateUtc?.ToString("yyyy-MM-dd") ?? "N/A";
    public string AvailableDateDisplay => AvailablePackage?.ReleaseDateUtc?.ToString("yyyy-MM-dd") ?? "N/A";
    public string InstalledSignatureDisplay => string.IsNullOrWhiteSpace(Device.SignerName)
        ? (Device.IsSigned ? "Signed (publisher unavailable)" : "Unsigned / Unverified")
        : Device.SignerName;
    public string IndexSignatureDisplay => Drivers.DriverDisplayFormatting.FormatIndexReportedSignature(AvailablePackage);
    public string PackageVerificationDisplay => Drivers.DriverDisplayFormatting.FormatDownloadedPackageVerification(DownloadedPackageVerification);
    public bool IsEligibleForBulkSelect =>
        !IsHighRisk && !IsIgnoredVersion &&
        Status is DriverStatus.RecommendedUpdate or DriverStatus.UpdateAvailable or DriverStatus.OptionalUpdate or DriverStatus.MissingDriver or DriverStatus.Downgraded;
}

public sealed record DriverHealthSummary
{
    public bool HasCompletedScan { get; init; }
    public bool IsIndexAvailable { get; init; }
    public bool IsScanIncompleteOrFailed { get; init; }
    public DateTime? LastSuccessfulScanUtc { get; init; }
    public int TotalPresentDevices { get; init; }
    public int UpToDateCount { get; init; }
    public int RecommendedUpdatesCount { get; init; }
    public int OptionalUpdatesCount { get; init; }
    public int ManualReviewCount { get; init; }
    public int CurrentDriverNewerCount { get; init; }
    public int UpdatesAvailableCount { get; init; }
    public int MissingDriversCount { get; init; }
    public int DowngradedCount { get; init; }
    public int DriverProblemsCount { get; init; }
    public int DisabledDevicesCount { get; init; }
    public int UnknownUpdateStatusCount { get; init; }
    public string StatusHeadline { get; init; } = "Not scanned";
    public string CompactDashboardSummary => !HasCompletedScan
        ? "Not scanned"
        : !IsIndexAvailable
            ? $"{TotalPresentDevices} devices · Index unavailable"
            : $"{RecommendedUpdatesCount} Recommended · {OptionalUpdatesCount} Optional · {MissingDriversCount} Missing";
}

public sealed record DriverBackupRecord
{
    public string BackupId { get; init; } = Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
    public string DeviceInstanceId { get; init; } = string.Empty;
    public string DeviceName { get; init; } = string.Empty;
    public string Provider { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string InfFileName { get; init; } = string.Empty;
    public string BackupDirectory { get; init; } = string.Empty;
    public string ManifestSha256 { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public bool IsRestorable { get; init; } = true;
    public string Notes { get; init; } = string.Empty;
}

public sealed record DriverVersionHistoryRecord(
    long Id,
    string DeviceInstanceId,
    string DeviceName,
    string Provider,
    string Version,
    DateTime? DriverDateUtc,
    string InfFileName,
    DateTime ObservedUtc,
    string Source);

public sealed record DriverInstallHistoryRecord
{
    public long Id { get; init; }
    public DateTime TimestampUtc { get; init; } = DateTime.UtcNow;
    public string DeviceInstanceId { get; init; } = string.Empty;
    public string DeviceName { get; init; } = string.Empty;
    public string Action { get; init; } = "Install";
    public string? PreviousVersion { get; init; }
    public string? TargetVersion { get; init; }
    public DriverInstallOutcomeState Outcome { get; init; } = DriverInstallOutcomeState.NotStarted;
    public bool BackupCreated { get; init; }
    public bool RestorePointCreated { get; init; }
    public bool RestartRequired { get; init; }
    public string Details { get; init; } = string.Empty;
}

public sealed record DriverSignatureVerificationResult(
    bool IsValid,
    bool HasCatalogFile,
    bool IsWindowsTrusted,
    string SignerName,
    string Summary);

public sealed record DriverDownloadProgress(
    string PackageId,
    long BytesReceived,
    long TotalBytes,
    double BytesPerSecond,
    TimeSpan? EstimatedRemaining,
    string StatusText);

public sealed record DriverInstallRequest(
    DriverEvaluationResult Evaluation,
    string StagedPackagePath,
    bool CreateBackup,
    bool CreateRestorePoint,
    bool UserExplicitlyConfirmed,
    bool HighRiskExplicitlyConfirmed = false);
