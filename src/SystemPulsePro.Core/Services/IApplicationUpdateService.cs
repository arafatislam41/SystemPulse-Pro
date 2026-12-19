using SystemPulsePro.Core.Updates;

namespace SystemPulsePro.Core.Services;

public interface IAuthenticodeVerifier
{
    AuthenticodeVerificationResult VerifyExecutableSignature(
        string filePath,
        string? expectedPublisherSubject = null,
        string? expectedThumbprint = null);

    CodeSigningStatusInfo InspectApplicationSigningStatus(string executablePath);
}

public interface IApplicationUpdateService
{
    UpdateSecurityPolicy Policy { get; }
    bool IsPortableMode { get; }
    UpdateCheckResult? LatestCheckResult { get; }
    string? StagedPackagePath { get; }
    PackageVerificationResult? LatestPackageVerification { get; }

    CodeSigningStatusInfo GetCurrentApplicationSigningStatus();

    bool ShouldPerformAutomaticStartupCheck(DateTime? lastCheckedUtc, UpdateCheckFrequency frequency, bool automaticChecksEnabled, DateTime nowUtc);

    Task<UpdateCheckResult> CheckForUpdatesAsync(
        UpdateChannel channel,
        CancellationToken ct = default);

    Task<UpdateDownloadResult> DownloadAndVerifyUpdateAsync(
        UpdateCheckResult checkResult,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default);

    void PauseActiveDownload();

    Task<UpdateInstallResult> PrepareAndInstallUpdateAsync(
        UpdateCheckResult checkResult,
        string verifiedStagedPackagePath,
        bool userApprovedInstall,
        bool authorizeStandardModeRelaunch,
        bool userApprovedInterruptingActiveDiagnostic = false,
        Func<Task>? prepareForShutdownAsync = null,
        CancellationToken ct = default);

    PendingUpdateJournal? TryReadPendingRecoveryJournal();
    Task<string?> RecoverInterruptedUpdateIfPresentAsync(CancellationToken ct = default);
}
