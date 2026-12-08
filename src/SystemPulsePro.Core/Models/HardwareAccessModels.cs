namespace SystemPulsePro.Core.Models;

/// <summary>
/// Persistent header permission & hardware access indicator states.
/// </summary>
public enum PermissionStatusKind
{
    StandardMode,
    AdvancedModeActive,
    AdministratorAccessRequired,
    OptionalDriverMissing,
    PartialHardwareAccess,
    DriverBlockedOrUnavailable
}

/// <summary>
/// Live, dynamically detected availability state for each capability item shown in the
/// Advanced Hardware Access panel.
/// </summary>
public enum CapabilityAccessState
{
    Available,
    PartialAvailable,
    RequiresAdmin,
    RequiresDriver,
    RequiresAdminAndDriver,
    DriverBlocked,
    HardwareDependent
}

public sealed record HardwareCapabilityItem(
    string Key,
    string TitleKey,
    bool IsAdvancedGroup,
    CapabilityAccessState State,
    string StatusBadgeKey,
    string DetailText);

public sealed record HardwareAccessEvaluation(
    PermissionStatusKind StatusKind,
    string StatusTitleKey,
    string StatusTooltipKey,
    string DynamicSummaryLine,
    bool IsAdministrator,
    PawnIoDriverState PawnIoState,
    bool IsAdvancedModeActiveAndFunctioning,
    int ActiveCapabilityCount,
    int RestrictedCapabilityCount,
    int HardwareDependentCount,
    IReadOnlyList<HardwareCapabilityItem> AdvancedAccessCapabilities,
    IReadOnlyList<HardwareCapabilityItem> StandardAccessCapabilities);

public enum ElevationRelaunchOutcome
{
    LaunchedElevated,
    CancelledOrDenied,
    AlreadyElevated,
    FailedToLaunch
}

public sealed record PawnIoVerificationResult(
    bool IsValid,
    string? FilePath,
    string? Sha256Hex,
    bool SignatureValid,
    string? SignerSubject,
    string Summary);

public sealed record PawnIoInstallResult(
    bool Succeeded,
    bool UserCancelled,
    int? ExitCode,
    string Summary);

public enum PawnIoSetupStage
{
    Idle,
    CheckingCompatibility,
    AwaitingUserApproval,
    ObtainingPackage,
    VerifyingPackage,
    InstallingDriver,
    VerifyingDriverAccess,
    ActivatingAdvancedMode,
    Completed,
    CancelledOrDenied,
    Failed
}

public sealed record PawnIoSetupProgress(
    PawnIoSetupStage Stage,
    double Percent,
    string Message);

public sealed record PawnIoCompatibilityCheck(
    bool IsSupported,
    string OsArchitecture,
    string? VerifiedLocalPackagePath,
    string Summary);

public sealed record PawnIoIntegratedSetupOutcome(
    bool Succeeded,
    bool RequiresElevatedHandoff,
    bool UserCancelledOrDenied,
    string? VerifiedPackagePath,
    PawnIoDriverState ResultingDriverState,
    string Summary);
