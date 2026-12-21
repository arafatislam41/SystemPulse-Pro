using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Services;

public interface IDriverInventoryService
{
    Task<IReadOnlyList<InstalledDriverDevice>> EnumerateDevicesAsync(
        bool includeHiddenDevices = false,
        CancellationToken cancellationToken = default);
}

public interface IDriverIndexProvider
{
    string ProviderName { get; }
    Task<DriverIndexMetadata> GetMetadataAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DriverIndexEntry>> LoadEntriesAsync(CancellationToken cancellationToken = default);
    Task<DriverIndexMetadata> RefreshIndexAsync(
        bool allowPeerToPeerOptIn = false,
        IProgress<DriverDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default);
    Task<DriverIndexMetadata> ImportLocalDriverPacksAsync(string folderPath, CancellationToken cancellationToken = default);
}

public interface IDriverDownloadService
{
    Task<(bool Success, string? StagedPath, string Message)> DownloadOrStagePackageAsync(
        DriverIndexEntry entry,
        string cacheDirectory,
        bool userApprovedDownload,
        bool allowPeerToPeerOptIn,
        IProgress<DriverDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default);

    long GetCacheSizeBytes(string cacheDirectory);
    void ClearCache(string cacheDirectory);
}

public interface IDriverSignatureVerifier
{
    DriverSignatureVerificationResult VerifyStagedPackage(string stagedDirectory, string infRelativePath);
}

public interface IDriverBackupService
{
    Task<(bool Success, DriverBackupRecord? Record, string Message)> BackupDriverAsync(
        InstalledDriverDevice device,
        string backupRootDirectory,
        CancellationToken cancellationToken = default);

    Task<bool> VerifyBackupIntegrityAsync(DriverBackupRecord backup, CancellationToken cancellationToken = default);
    Task<bool> DeleteBackupAsync(DriverBackupRecord backup, CancellationToken cancellationToken = default);
}

public interface IDriverInstallationService
{
    Task<DriverInstallHistoryRecord> InstallDriverAsync(
        DriverInstallRequest request,
        CancellationToken cancellationToken = default);
}

public interface IDriverRollbackService
{
    Task<DriverInstallHistoryRecord> RestoreBackupAsync(
        DriverBackupRecord backup,
        bool userExplicitlyConfirmed,
        CancellationToken cancellationToken = default);
}

public interface IDriverHistoryService
{
    Task RecordDeviceVersionsAsync(IReadOnlyList<InstalledDriverDevice> devices, string source, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DriverVersionHistoryRecord>> GetVersionHistoryAsync(string deviceInstanceId, CancellationToken cancellationToken = default);
    Task RecordInstallHistoryAsync(DriverInstallHistoryRecord record, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DriverInstallHistoryRecord>> GetInstallHistoryAsync(int limit = 200, CancellationToken cancellationToken = default);
    Task SaveBackupRecordAsync(DriverBackupRecord backup, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DriverBackupRecord>> GetBackupRecordsAsync(CancellationToken cancellationToken = default);
    Task DeleteBackupRecordAsync(string backupId, CancellationToken cancellationToken = default);
    Task IgnoreVersionAsync(string deviceInstanceId, string version, CancellationToken cancellationToken = default);
    Task<HashSet<string>> GetIgnoredKeysAsync(CancellationToken cancellationToken = default);
    Task<int> ReconcilePendingRestartsAsync(IReadOnlyList<InstalledDriverDevice> liveDevices, CancellationToken cancellationToken = default) => Task.FromResult(0);
}
