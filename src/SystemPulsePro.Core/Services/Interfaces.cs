using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Services;

public interface IHardwareMonitorService : IDisposable
{
    bool IsInitialized { get; }
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task ReinitializeHardwareAsync(CancellationToken cancellationToken = default);
    Task<HardwareSnapshot> CaptureSnapshotAsync(AppSettings settings, CancellationToken cancellationToken = default);
    Task RefreshSmartDiagnosticsAsync(AppSettings settings, CancellationToken cancellationToken = default);
    void ResetStatistics();
    void HandlePowerModeChanged(bool isSuspended);
}

public interface ISmartDiagnosticsService
{
    SmartCtlProbeDiagnostics LastDiagnostics { get; }
    string? ResolveSmartCtlPath(string? configuredPath);
    Task<IReadOnlyList<StorageDriveInfo>> ProbeDrivesAsync(
        string? configuredSmartCtlPath,
        bool avoidWakingIdleHdds = true,
        CancellationToken cancellationToken = default);
    Task<SmartCtlDiagnosticTestResult> RunDiagnosticSelfTestAsync(
        string? configuredSmartCtlPath,
        CancellationToken cancellationToken = default);
}

public interface IBenchmarkService
{
    string? ResolveDiskSpdPath(string? configuredPath);
    Task<BenchmarkRunResult> RunBenchmarkAsync(
        BenchmarkRequest request,
        string? configuredDiskSpdPath,
        IProgress<BenchmarkProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

public interface IHardwareInventoryService
{
    Task<HardwareInventory> CollectInventoryAsync(CancellationToken cancellationToken = default);
}

public interface IHistoryRepository
{
    string DatabasePath { get; }
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task InsertSampleAsync(TelemetryHistorySample sample, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TelemetryHistorySample>> QuerySamplesAsync(
        DateTime fromUtc,
        DateTime toUtc,
        int maxPoints = 600,
        CancellationToken cancellationToken = default);
    Task<long> InsertAlertEventAsync(AlertEvent alertEvent, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AlertEvent>> GetAlertEventsAsync(int limit = 200, CancellationToken cancellationToken = default);
    Task AcknowledgeAlertAsync(long alertId, CancellationToken cancellationToken = default);
    Task AcknowledgeAllAlertsAsync(CancellationToken cancellationToken = default);
    Task ClearAlertsAsync(CancellationToken cancellationToken = default);
    Task InsertBenchmarkResultAsync(BenchmarkRunResult result, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BenchmarkRunResult>> GetBenchmarkHistoryAsync(int limit = 50, CancellationToken cancellationToken = default);
    Task PruneOldSamplesAsync(int retentionDays, CancellationToken cancellationToken = default);
    Task PruneExcessRowsAsync(int maxRows, CancellationToken cancellationToken = default);
    Task RecordEnergyDeltaAsync(
        DateTime localTimestamp,
        double measuredWhDelta,
        double estimatedWhDelta,
        double wallWhDelta,
        double currentWatts,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailyEnergySummary>> GetDailyEnergyHistoryAsync(int days = 30, CancellationToken cancellationToken = default);
    Task<long> GetDatabaseSizeBytesAsync(CancellationToken cancellationToken = default);
    Task InsertDiagnosticRunAsync(DiagnosticRunRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;
    Task<IReadOnlyList<DiagnosticRunRecord>> GetDiagnosticRunsAsync(DiagnosticToolKind? toolKind = null, int limit = 50, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<DiagnosticRunRecord>>([]);

    // v1.3.0 Storage Health History & Schema Versioning
    Task<int> GetSchemaVersionAsync(CancellationToken cancellationToken = default) => Task.FromResult(1);
    Task InsertStorageHealthSnapshotAsync(StorageHealthSnapshotRecord snapshot, CancellationToken cancellationToken = default) => Task.CompletedTask;
    Task<IReadOnlyList<StorageHealthSnapshotRecord>> GetStorageHealthHistoryAsync(
        string driveUid,
        DateTime fromUtc,
        DateTime toUtc,
        int limit = 500,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<StorageHealthSnapshotRecord>>([]);
    Task<IReadOnlyList<TrackedStorageDriveSummary>> GetTrackedStorageDrivesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<TrackedStorageDriveSummary>>([]);
    Task PruneStorageHealthHistoryAsync(int retentionDays, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

public interface ISettingsService
{
    AppSettings Current { get; }
    string SettingsFilePath { get; }
    event EventHandler<AppSettings>? SettingsChanged;
    Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default);
}

public interface ISystemPrivilegeService
{
    EnvironmentDiagnosticStatus GetDiagnosticStatus(AppSettings settings);
    void InvalidateDiagnosticCache() { }
    PawnIoDiagnosticInfo ProbePawnIoDiagnostics();
    bool TryRelaunchAsAdministrator(string? preserveModuleKey = null);
    ElevationRelaunchOutcome RelaunchAsAdministrator(string? preserveModuleKey = null, string? pendingVerifiedPawnIoPath = null);
    bool TryOpenOfficialUrl(string url);
    bool TryOpenMailto(string mailtoUri);
    bool TryLaunchApprovedInstaller(string installerPath);
    PawnIoCompatibilityCheck CheckPawnIoPlatformCompatibility();
    PawnIoVerificationResult VerifyPawnIoPackage(string installerPath, string? expectedSha256Hex = null);
    Task<PawnIoVerificationResult> DownloadAndVerifyOfficialPawnIoAsync(
        IProgress<PawnIoSetupProgress>? progress = null,
        CancellationToken cancellationToken = default);
    Task<PawnIoInstallResult> LaunchVerifiedPawnIoInstallerAsync(
        string verifiedInstallerPath,
        bool automatedInstall = true,
        string? expectedSha256Hex = null,
        CancellationToken cancellationToken = default);
    Task<PawnIoDiagnosticInfo> WaitForPawnIoAccessibleAsync(
        bool requireDeviceHandle,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);
}

public interface IReportExportService
{
    Task<string> ExportHardwareDiagnosticsReportAsync(
        string filePath,
        HardwareSnapshot snapshot,
        EnvironmentDiagnosticStatus environmentStatus,
        bool redactSensitiveData = true,
        DeveloperProfile? developerProfile = null,
        CancellationToken cancellationToken = default);
    Task<string> ExportCompatibilityReportAsync(
        string filePath,
        SystemCompatibilityReport report,
        bool redactSensitiveData = true,
        DeveloperProfile? developerProfile = null,
        CancellationToken cancellationToken = default);
    Task<string> ExportHtmlReportAsync(
        string filePath,
        HardwareSnapshot snapshot,
        HardwareInventory inventory,
        IReadOnlyList<TelemetryHistorySample> history,
        IReadOnlyList<AlertEvent> alerts,
        IReadOnlyList<BenchmarkRunResult> benchmarks,
        TemperatureUnit temperatureUnit,
        bool redactSensitiveData = true,
        DeveloperProfile? developerProfile = null,
        CancellationToken cancellationToken = default);

    Task<string> ExportSnapshotCsvAsync(
        string filePath,
        HardwareSnapshot snapshot,
        HardwareInventory inventory,
        bool redactSensitiveData = true,
        DeveloperProfile? developerProfile = null,
        CancellationToken cancellationToken = default);

    Task<string> ExportHistoryCsvAsync(
        string filePath,
        IReadOnlyList<TelemetryHistorySample> history,
        CancellationToken cancellationToken = default);

    Task<string> ExportDiagnosticRunHtmlAsync(
        string filePath,
        DiagnosticRunRecord run,
        DiagnosticRunRecord? previousRun = null,
        bool redactSensitiveData = true,
        DeveloperProfile? developerProfile = null,
        CancellationToken cancellationToken = default) => Task.FromResult(filePath);

    Task<string> ExportDiagnosticRunCsvAsync(
        string filePath,
        DiagnosticRunRecord run,
        bool redactSensitiveData = true,
        CancellationToken cancellationToken = default) => Task.FromResult(filePath);

    Task<string> ExportDiagnosticRunJsonAsync(
        string filePath,
        DiagnosticRunRecord run,
        DiagnosticRunRecord? previousRun = null,
        bool redactSensitiveData = true,
        CancellationToken cancellationToken = default) => Task.FromResult(filePath);
}
