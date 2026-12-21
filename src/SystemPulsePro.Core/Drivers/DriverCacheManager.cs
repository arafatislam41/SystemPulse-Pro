namespace SystemPulsePro.Core.Drivers;

public sealed record DriverCacheAuditReport(
    int VerifiedPackageCount,
    long VerifiedPackageBytes,
    int IncompleteDownloadCount,
    long IncompleteDownloadBytes,
    int DuplicateFileCount,
    long DuplicateFileBytes,
    int TemporaryFileCount,
    long TemporaryFileBytes,
    long ReclaimableBytes,
    IReadOnlyList<string> DuplicateFilePaths,
    IReadOnlyList<string> TemporaryPaths)
{
    public string VerifiedDisplay => $"{VerifiedPackageCount} ({DriverDisplayFormatting.FormatIecBytes(VerifiedPackageBytes)})";
    public string IncompleteDisplay => $"{IncompleteDownloadCount} ({DriverDisplayFormatting.FormatIecBytes(IncompleteDownloadBytes)})";
    public string DuplicateDisplay => $"{DuplicateFileCount} ({DriverDisplayFormatting.FormatIecBytes(DuplicateFileBytes)})";
    public string TemporaryDisplay => $"{TemporaryFileCount} ({DriverDisplayFormatting.FormatIecBytes(TemporaryFileBytes)})";
    public string ReclaimableDisplay => DriverDisplayFormatting.FormatIecBytes(ReclaimableBytes);
}

/// <summary>
/// Audits and safely cleans DriverCache directories without ever deleting driver backups or active transfers.
/// Distinguishes verified packs, incomplete downloads, duplicate SDI/Drivers copies, and temporary staging folders.
/// </summary>
public static class DriverCacheManager
{
    public static DriverCacheAuditReport InspectCache(string cacheRoot, byte[]? officialTorrentBytes = null)
    {
        if (string.IsNullOrWhiteSpace(cacheRoot) || !Directory.Exists(cacheRoot))
            return new(0, 0, 0, 0, 0, 0, 0, 0, 0, [], []);

        string driversDir = Path.Combine(cacheRoot, "drivers");
        string sdiLegacyDir = Path.Combine(cacheRoot, "SDI");
        string[] tempDirs =
        [
            Path.Combine(cacheRoot, "staging"),
            Path.Combine(cacheRoot, ".dl_tmp"),
            Path.Combine(cacheRoot, ".mt-cache"),
            Path.Combine(cacheRoot, "downloads")
        ];

        var verifiedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int verifiedCount = 0; long verifiedBytes = 0;
        int incompleteCount = 0; long incompleteBytes = 0;
        var dupPaths = new List<string>(); long dupBytes = 0;
        var tempPaths = new List<string>(); int tempFiles = 0; long tempBytes = 0;

        if (Directory.Exists(driversDir))
        {
            foreach (var f in Directory.EnumerateFiles(driversDir, "DP_*.7z", SearchOption.TopDirectoryOnly))
            {
                long sz = SafeLength(f);
                bool valid = officialTorrentBytes is not null
                    ? SdiTorrentPieceVerifier.VerifyFileAgainstTorrent(f, officialTorrentBytes).IsVerified
                    : HasSevenZipMagic(f);

                if (valid)
                {
                    verifiedCount++;
                    verifiedBytes += sz;
                    verifiedNames.Add(Path.GetFileName(f));
                }
                else
                {
                    incompleteCount++;
                    incompleteBytes += sz;
                }
            }
        }

        // Detect duplicate or boundary-neighbor files left in DriverCache\SDI\Drivers\
        if (Directory.Exists(sdiLegacyDir))
        {
            foreach (var f in Directory.EnumerateFiles(sdiLegacyDir, "DP_*.7z", SearchOption.AllDirectories))
            {
                long sz = SafeLength(f);
                if (verifiedNames.Contains(Path.GetFileName(f)))
                {
                    dupPaths.Add(f);
                    dupBytes += sz;
                }
                else
                {
                    incompleteCount++;
                    incompleteBytes += sz;
                }
            }
        }

        foreach (var td in tempDirs)
        {
            if (!Directory.Exists(td)) continue;
            tempPaths.Add(td);
            foreach (var f in Directory.EnumerateFiles(td, "*.*", SearchOption.AllDirectories))
            {
                tempFiles++;
                tempBytes += SafeLength(f);
            }
        }

        long reclaimable = dupBytes + tempBytes + incompleteBytes;
        return new DriverCacheAuditReport(
            verifiedCount, verifiedBytes,
            incompleteCount, incompleteBytes,
            dupPaths.Count, dupBytes,
            tempFiles, tempBytes,
            reclaimable,
            dupPaths, tempPaths);
    }

    public static (int DeletedFiles, long ReclaimedBytes) CleanTemporaryFiles(string cacheRoot, bool isTransferActive)
    {
        if (isTransferActive || string.IsNullOrWhiteSpace(cacheRoot) || !Directory.Exists(cacheRoot))
            return (0, 0);

        int count = 0;
        long bytes = 0;
        string[] tempDirs =
        [
            Path.Combine(cacheRoot, "staging"),
            Path.Combine(cacheRoot, ".dl_tmp"),
            Path.Combine(cacheRoot, ".mt-cache"),
            Path.Combine(cacheRoot, "downloads")
        ];
        foreach (var td in tempDirs)
        {
            if (!Directory.Exists(td)) continue;
            foreach (var f in Directory.EnumerateFiles(td, "*.*", SearchOption.AllDirectories))
            {
                long sz = SafeLength(f);
                try { File.Delete(f); count++; bytes += sz; } catch { }
            }
            try { Directory.Delete(td, recursive: true); } catch { }
        }
        return (count, bytes);
    }

    public static (int DeletedFiles, long ReclaimedBytes) RemoveVerifiedDuplicates(string cacheRoot, bool isTransferActive, byte[]? officialTorrentBytes = null)
    {
        if (isTransferActive || string.IsNullOrWhiteSpace(cacheRoot))
            return (0, 0);

        var audit = InspectCache(cacheRoot, officialTorrentBytes);
        int count = 0;
        long bytes = 0;
        foreach (var dup in audit.DuplicateFilePaths)
        {
            long sz = SafeLength(dup);
            try { File.Delete(dup); count++; bytes += sz; } catch { }
        }
        return (count, bytes);
    }

    public static (int DeletedFiles, long ReclaimedBytes) ClearDownloadCache(string cacheRoot, bool isTransferActive)
    {
        if (isTransferActive || string.IsNullOrWhiteSpace(cacheRoot) || !Directory.Exists(cacheRoot))
            return (0, 0);

        var (tempCount, tempBytes) = CleanTemporaryFiles(cacheRoot, isTransferActive);
        int count = tempCount;
        long bytes = tempBytes;

        // Clear drivers\ and SDI\Drivers\ ONLY — NEVER touch DriverBackups or indexes\SDI!
        string[] packDirs = [Path.Combine(cacheRoot, "drivers"), Path.Combine(cacheRoot, "SDI")];
        foreach (var pd in packDirs)
        {
            if (!Directory.Exists(pd)) continue;
            foreach (var f in Directory.EnumerateFiles(pd, "*.*", SearchOption.AllDirectories))
            {
                long sz = SafeLength(f);
                try { File.Delete(f); count++; bytes += sz; } catch { }
            }
        }
        return (count, bytes);
    }

    private static long SafeLength(string path)
    {
        try { return new FileInfo(path).Length; } catch { return 0; }
    }

    private static bool HasSevenZipMagic(string path)
    {
        try
        {
            byte[] sig = new byte[6];
            using var fs = File.OpenRead(path);
            return fs.Read(sig, 0, 6) == 6
                && sig[0] == 0x37 && sig[1] == 0x7A && sig[2] == 0xBC && sig[3] == 0xAF && sig[4] == 0x27 && sig[5] == 0x1C;
        }
        catch { return false; }
    }
}
