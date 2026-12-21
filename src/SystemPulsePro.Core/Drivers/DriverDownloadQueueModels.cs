using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Drivers;

public enum DriverQueueItemState
{
    Queued,
    Connecting,
    WaitingForPeers,
    Downloading,
    Paused,
    Verifying,
    Extracting,
    BackingUp,
    ReadyToInstall,
    Installing,
    VerifyingInstallation,
    Installed,
    Completed,
    AlreadyCurrent,
    Skipped,
    RestartRequired,
    Failed,
    Cancelled
}

public sealed record DriverUniquePackGroup(
    string PackageIdentityKey,
    string DriverPackName,
    string CatalogRevision,
    long ExpectedSizeBytes,
    bool IsAlreadyCached,
    string? CachedFilePath,
    IReadOnlyList<DriverEvaluationResult> Drivers);

public sealed record DriverBatchTransferPlan(
    int SelectedDriverCount,
    int UniquePackageCount,
    int CachedPackageCount,
    long TotalUniqueDownloadBytes,
    long EstimatedRequiredTempDiskBytes,
    bool HasSufficientDiskSpace,
    long AvailableDiskBytes,
    bool IncludesDisplayDriver,
    bool IncludesNetworkDriver,
    bool IncludesManualReviewDrivers,
    bool IncludesHighRiskDrivers,
    IReadOnlyList<DriverUniquePackGroup> UniquePackages);

/// <summary>
/// Deduplicates shared SDI DriverPacks (e.g., AMD PSP, AMD SMBUS, AMD GPIO referencing DP_Chipset)
/// by verified package identity (CatalogRevision + PackName + ExpectedSizeBytes), detects already-cached
/// archives, calculates dynamic unique download + temporary extraction/backup disk space requirements.
/// Never hardcodes device names, counts, or sizes.
/// </summary>
public static class DriverPackDeduplicator
{
    public static string BuildPackageIdentityKey(string catalogRevision, string driverPackName, long expectedSizeBytes)
    {
        string rev = string.IsNullOrWhiteSpace(catalogRevision) ? "UnknownRev" : catalogRevision.Trim();
        string file = Path.GetFileName(driverPackName ?? string.Empty).Trim();
        return $"{rev}::{file}::{Math.Max(0, expectedSizeBytes)}".ToUpperInvariant();
    }

    public static DriverBatchTransferPlan BuildBatchPlan(
        IReadOnlyList<DriverEvaluationResult> selectedDrivers,
        string catalogRevision,
        string driverPacksCacheDir,
        long? availableDiskBytesOverride = null)
    {
        ArgumentNullException.ThrowIfNull(selectedDrivers);

        var eligible = selectedDrivers.Where(d => d.AvailablePackage is not null).ToList();
        var groups = new Dictionary<string, (string PackName, long Size, List<DriverEvaluationResult> Items)>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in eligible)
        {
            var pkg = item.AvailablePackage!;
            string packFile = Path.GetFileName(string.IsNullOrWhiteSpace(pkg.DriverPackName) ? pkg.PackageId : pkg.DriverPackName);
            long size = pkg.FullDriverPackBytes > 0 ? pkg.FullDriverPackBytes : Math.Max(0, pkg.RequiredDownloadBytes);
            string key = BuildPackageIdentityKey(catalogRevision, packFile, size);

            if (!groups.TryGetValue(key, out var g))
            {
                g = (packFile, size, []);
                groups[key] = g;
            }
            g.Items.Add(item);
        }

        var uniquePacks = new List<DriverUniquePackGroup>(groups.Count);
        long totalUniqueDownloadBytes = 0;
        long totalArchiveBytes = 0;
        int cachedCount = 0;

        foreach (var kv in groups)
        {
            string? cachedPath = null;
            bool isCached = false;
            if (!string.IsNullOrWhiteSpace(driverPacksCacheDir))
            {
                string candidate = Path.Combine(driverPacksCacheDir, kv.Value.PackName);
                if (File.Exists(candidate))
                {
                    long actualLen = new FileInfo(candidate).Length;
                    bool sizeOk = kv.Value.Size <= 0 || actualLen == kv.Value.Size;
                    bool hasValidHeader = HasValidSevenZipMagicHeader(candidate);
                    bool hasVerifiedSidecar = File.Exists(candidate + ".verified.json");
                    // Never trust preallocated sparse zero-filled files: require valid 7z magic header (or verified sidecar)
                    if (sizeOk && (hasValidHeader || hasVerifiedSidecar))
                    {
                        isCached = true;
                        cachedPath = candidate;
                        cachedCount++;
                    }
                }
            }

            if (!isCached)
                totalUniqueDownloadBytes += kv.Value.Size;
            totalArchiveBytes += kv.Value.Size;

            uniquePacks.Add(new DriverUniquePackGroup(
                PackageIdentityKey: kv.Key,
                DriverPackName: kv.Value.PackName,
                CatalogRevision: catalogRevision,
                ExpectedSizeBytes: kv.Value.Size,
                IsAlreadyCached: isCached,
                CachedFilePath: cachedPath,
                Drivers: kv.Value.Items));
        }

        // Required temp storage: uncached archive download + extraction buffer (1.5x largest pack or 256 MiB min) + backup headroom (64 MiB/driver)
        long largestPack = uniquePacks.Count > 0 ? uniquePacks.Max(p => p.ExpectedSizeBytes) : 0;
        long extractionHeadroom = Math.Max(256L * 1024 * 1024, (long)(largestPack * 1.5));
        long backupHeadroom = Math.Max(64L * 1024 * 1024, eligible.Count * 64L * 1024 * 1024);
        long requiredTempBytes = totalUniqueDownloadBytes + extractionHeadroom + backupHeadroom;

        long freeBytes = availableDiskBytesOverride ?? GetAvailableDiskSpace(driverPacksCacheDir);
        bool sufficientDisk = freeBytes < 0 || freeBytes >= requiredTempBytes;

        return new DriverBatchTransferPlan(
            SelectedDriverCount: eligible.Count,
            UniquePackageCount: uniquePacks.Count,
            CachedPackageCount: cachedCount,
            TotalUniqueDownloadBytes: totalUniqueDownloadBytes,
            EstimatedRequiredTempDiskBytes: requiredTempBytes,
            HasSufficientDiskSpace: sufficientDisk,
            AvailableDiskBytes: freeBytes,
            IncludesDisplayDriver: eligible.Any(d => d.Device.Category == DriverDeviceCategory.Graphics),
            IncludesNetworkDriver: eligible.Any(d => d.Device.Category is DriverDeviceCategory.Network or DriverDeviceCategory.WiFi),
            IncludesManualReviewDrivers: eligible.Any(d => d.Status == DriverStatus.ReviewRequired),
            IncludesHighRiskDrivers: eligible.Any(d => d.IsHighRisk),
            UniquePackages: uniquePacks);
    }

    private static bool HasValidSevenZipMagicHeader(string filePath)
    {
        try
        {
            byte[] sig = new byte[6];
            using var fs = File.OpenRead(filePath);
            if (fs.Read(sig, 0, 6) != 6) return false;
            return sig[0] == 0x37 && sig[1] == 0x7A && sig[2] == 0xBC && sig[3] == 0xAF && sig[4] == 0x27 && sig[5] == 0x1C;
        }
        catch
        {
            return false;
        }
    }

    private static long GetAvailableDiskSpace(string path)
    {
        try
        {
            string root = Path.GetPathRoot(Path.GetFullPath(string.IsNullOrWhiteSpace(path) ? AppContext.BaseDirectory : path)) ?? "C:\\";
            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.AvailableFreeSpace : -1;
        }
        catch
        {
            return -1;
        }
    }
}
