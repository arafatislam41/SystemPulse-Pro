using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using SharpCompress.Archives.SevenZip;

namespace SystemPulsePro.Infrastructure.Drivers;

public sealed record SevenZipExtractionProgress(
    double Percent,
    TimeSpan Elapsed,
    TimeSpan? EstimatedRemaining,
    string StatusMessage);

public sealed record SevenZipExtractionResult(
    bool Succeeded,
    string? StagedInfPath,
    int ExtractedFileCount,
    long ExtractedBytes,
    TimeSpan Elapsed,
    long PeakWorkingSetBytes,
    string BackendUsed,
    string Summary);

public sealed record SevenZipMultiInfTarget(
    string TargetKey,
    string InfRelativePath,
    string StagingDirectory);

/// <summary>
/// High-performance, security-hardened native 7-Zip extraction backend using the pinned official
/// Public Domain 7zr.exe (7-Zip Reduced Console, .7z-only, zero unRAR code).
/// Enforces SHA-256 binary pinning, path-traversal blocking, archive-bomb &amp; disk-space limits,
/// reparse-point rejection, real progress/ETA reporting, process-tree cancellation, and single-pass
/// multi-INF extraction for shared solid DriverPacks.
/// </summary>
public static partial class NativeSevenZipExtractor
{
    // Official 7-Zip 26.04 Reduced Console (7zr.exe, 602,624 bytes, Public Domain, https://www.7-zip.org/a/7zr.exe)
    public const string PinnedSevenZrSha256 = "256FECA8E274E5DA655E2A284FABAFD9F554365EB164862089DACD4E8276D282";
    public const long DefaultMaxExtractedBytes = 6L * 1024 * 1024 * 1024; // 6 GiB (NVIDIA DCH packages can reach ~3 GiB)
    public const int DefaultMaxExtractedFiles = 25_000;
    private const long DiskSafetyHeadroomBytes = 256L * 1024 * 1024; // 256 MiB

    private static readonly object _verifyLock = new();
    private static string? _verifiedPath;
    private static DateTime _verifiedWriteUtc;
    private static long _verifiedLength;

    [GeneratedRegex(@"(\d{1,3})%", RegexOptions.Compiled)]
    private static partial Regex PercentRegex();

    public static string? ResolveBundledSevenZrPath()
    {
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "tools", "7zip", "7zr.exe")
        };

        // Dev / test runner fallback: walk up up to 6 parent directories looking for tools/7zip/7zr.exe
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 6 && dir?.Parent is not null; i++)
        {
            dir = dir.Parent;
            candidates.Add(Path.Combine(dir.FullName, "tools", "7zip", "7zr.exe"));
        }

        foreach (var path in candidates)
        {
            if (File.Exists(path))
                return Path.GetFullPath(path);
        }
        return null;
    }

    public static (bool IsTrusted, string? VerifiedPath, string Reason) VerifyPinnedSevenZr(string? overrideBinaryPath = null)
    {
        string? exePath = overrideBinaryPath ?? ResolveBundledSevenZrPath();
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return (false, null, "Bundled 7zr.exe was not found; falling back to managed extractor.");

        var fi = new FileInfo(exePath);
        if ((fi.Attributes & FileAttributes.ReparsePoint) != 0)
            return (false, null, "Rejected 7zr.exe: symbolic link or reparse point detected.");

        lock (_verifyLock)
        {
            if (string.Equals(_verifiedPath, fi.FullName, StringComparison.OrdinalIgnoreCase) &&
                _verifiedWriteUtc == fi.LastWriteTimeUtc &&
                _verifiedLength == fi.Length)
            {
                return (true, fi.FullName, "Verified pinned 7zr.exe (SHA-256 matched).");
            }
        }

        string actualHash;
        using (var fs = File.OpenRead(fi.FullName))
            actualHash = Convert.ToHexString(SHA256.HashData(fs));

        if (!actualHash.Equals(PinnedSevenZrSha256, StringComparison.OrdinalIgnoreCase))
            return (false, null, $"Rejected 7zr.exe: SHA-256 mismatch (expected {PinnedSevenZrSha256[..12]}..., got {actualHash[..12]}...).");

        lock (_verifyLock)
        {
            _verifiedPath = fi.FullName;
            _verifiedWriteUtc = fi.LastWriteTimeUtc;
            _verifiedLength = fi.Length;
        }

        return (true, fi.FullName, "Verified pinned 7zr.exe (SHA-256 matched).");
    }

    public static async Task<SevenZipExtractionResult> ExtractInfFolderAsync(
        string archivePath,
        string infRelativePath,
        string stagingDirectory,
        IProgress<SevenZipExtractionProgress>? progress = null,
        CancellationToken cancellationToken = default,
        string? overrideSevenZrPath = null,
        long maxExtractedBytes = DefaultMaxExtractedBytes)
    {
        var single = new[] { new SevenZipMultiInfTarget("single", infRelativePath, stagingDirectory) };
        var results = await ExtractMultipleInfFoldersAsync(
            archivePath, single, progress, cancellationToken, overrideSevenZrPath, maxExtractedBytes).ConfigureAwait(false);
        return results["single"];
    }

    /// <summary>
    /// Extracts one or more INF driver folders from a shared solid .7z DriverPack in a SINGLE native 7zr.exe pass,
    /// avoiding redundant decompression of multi-gigabyte solid blocks (e.g., AMD GPIO + PSP + SMBUS from DP_Chipset).
    /// </summary>
    public static async Task<Dictionary<string, SevenZipExtractionResult>> ExtractMultipleInfFoldersAsync(
        string archivePath,
        IReadOnlyList<SevenZipMultiInfTarget> targets,
        IProgress<SevenZipExtractionProgress>? progress = null,
        CancellationToken cancellationToken = default,
        string? overrideSevenZrPath = null,
        long maxExtractedBytes = DefaultMaxExtractedBytes)
    {
        var sw = Stopwatch.StartNew();
        var results = new Dictionary<string, SevenZipExtractionResult>(StringComparer.OrdinalIgnoreCase);

        if (targets.Count == 0)
            return results;

        if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
        {
            foreach (var t in targets)
                results[t.TargetKey] = new(false, null, 0, 0, sw.Elapsed, 0, "7zr.exe", $"Driverpack archive not found: {Path.GetFileName(archivePath)}");
            return results;
        }

        if ((File.GetAttributes(archivePath) & FileAttributes.ReparsePoint) != 0)
        {
            foreach (var t in targets)
                results[t.TargetKey] = new(false, null, 0, 0, sw.Elapsed, 0, "7zr.exe", "Rejected archive: symbolic link or reparse point detected.");
            return results;
        }

        var (trusted, sevenZrPath, trustReason) = VerifyPinnedSevenZr(overrideSevenZrPath);
        if (!trusted || string.IsNullOrWhiteSpace(sevenZrPath))
        {
            foreach (var t in targets)
                results[t.TargetKey] = new(false, null, 0, 0, sw.Elapsed, 0, "Unavailable", trustReason);
            return results;
        }

        // 1. Fast in-memory header inspection via SharpCompress: validate path traversal, archive bombs, and disk headroom BEFORE launching 7zr.exe
        var targetPrefixes = new Dictionary<string, (SevenZipMultiInfTarget Target, string NormalizedInf, string Prefix)>(StringComparer.OrdinalIgnoreCase);
        var matchedEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long plannedBytes = 0;
        int plannedFiles = 0;

        try
        {
            foreach (var t in targets)
            {
                string normInf = t.InfRelativePath.Replace('/', '\\').TrimStart('\\');
                if (!IsSafeArchiveRelativePath(normInf))
                {
                    foreach (var x in targets)
                        results[x.TargetKey] = new(false, null, 0, 0, sw.Elapsed, 0, "7zr.exe", $"Blocked unsafe target INF path: {t.InfRelativePath}");
                    return results;
                }
                string folder = Path.GetDirectoryName(normInf)?.Replace('/', '\\') ?? string.Empty;
                string prefix = string.IsNullOrEmpty(folder) ? string.Empty : folder.TrimEnd('\\') + "\\";
                targetPrefixes[t.TargetKey] = (t, normInf, prefix);
            }

            using var archive = SevenZipArchive.OpenArchive(archivePath);
            foreach (var entry in archive.Entries)
            {
                if (entry.IsDirectory || string.IsNullOrWhiteSpace(entry.Key))
                    continue;

                string key = entry.Key.Replace('/', '\\').TrimStart('\\');
                bool needed = false;
                foreach (var tp in targetPrefixes.Values)
                {
                    bool m = string.IsNullOrEmpty(tp.Prefix)
                        ? key.Equals(tp.NormalizedInf, StringComparison.OrdinalIgnoreCase)
                        : key.StartsWith(tp.Prefix, StringComparison.OrdinalIgnoreCase);
                    if (m)
                    {
                        needed = true;
                        break;
                    }
                }
                if (!needed)
                    continue;

                if (!IsSafeArchiveRelativePath(key))
                {
                    foreach (var x in targets)
                        results[x.TargetKey] = new(false, null, 0, 0, sw.Elapsed, 0, "7zr.exe", $"Blocked unsafe archive path traversal entry: {entry.Key}");
                    return results;
                }

                if (matchedEntries.Add(key))
                {
                    plannedFiles++;
                    plannedBytes += Math.Max(0, entry.Size);
                    if (plannedFiles > DefaultMaxExtractedFiles || plannedBytes > maxExtractedBytes)
                    {
                        foreach (var x in targets)
                            results[x.TargetKey] = new(false, null, 0, 0, sw.Elapsed, 0, "7zr.exe",
                                $"Blocked potential archive bomb: selected payload ({plannedFiles:N0} files, {plannedBytes / (1024.0 * 1024.0):F1} MiB) exceeds safety limit.");
                        return results;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            foreach (var x in targets)
                results[x.TargetKey] = new(false, null, 0, 0, sw.Elapsed, 0, "7zr.exe", $"Archive header inspection failed: {ex.Message}");
            return results;
        }

        if (plannedFiles == 0)
        {
            foreach (var t in targets)
                results[t.TargetKey] = new(false, null, 0, 0, sw.Elapsed, 0, "7zr.exe", $"Target INF '{t.InfRelativePath}' was not found inside {Path.GetFileName(archivePath)}.");
            return results;
        }

        // 2. Check free disk space on destination volume before extracting
        string firstStaging = targets[0].StagingDirectory;
        Directory.CreateDirectory(firstStaging);
        string? root = Path.GetPathRoot(Path.GetFullPath(firstStaging));
        if (!string.IsNullOrWhiteSpace(root))
        {
            var di = new DriveInfo(root);
            if (di.IsReady && di.AvailableFreeSpace < plannedBytes + DiskSafetyHeadroomBytes)
            {
                string msg = $"Insufficient disk space on {root}: need {(plannedBytes + DiskSafetyHeadroomBytes) / (1024 * 1024):N0} MiB free, available {di.AvailableFreeSpace / (1024 * 1024):N0} MiB.";
                foreach (var t in targets)
                    results[t.TargetKey] = new(false, null, 0, 0, sw.Elapsed, 0, "7zr.exe", msg);
                return results;
            }
        }

        // 3. Create isolated extraction temp directory + listfile (@listfile) for exact selective extraction
        string parentDir = Path.GetDirectoryName(Path.GetFullPath(firstStaging)) ?? Path.GetTempPath();
        string tempExtractRoot = Path.Combine(parentDir, $".7zr_tmp_{Guid.NewGuid():N}");
        string listFilePath = Path.Combine(parentDir, $".7zr_list_{Guid.NewGuid():N}.txt");
        long peakWorkingSet = 0;

        try
        {
            Directory.CreateDirectory(tempExtractRoot);
            // Write exact normalized archive entry paths in UTF-8 (no BOM) so 7zr.exe extracts ONLY verified safe entries
            var listLines = matchedEntries.Select(e => e.Replace('\\', '/')).ToArray();
            await File.WriteAllLinesAsync(listFilePath, listLines, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);

            var psi = new ProcessStartInfo
            {
                FileName = sevenZrPath,
                Arguments = $"x -y -bsp1 -bso0 -scsUTF-8 \"-o{tempExtractRoot}\" \"{archivePath}\" \"@{listFilePath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                foreach (var t in targets)
                    results[t.TargetKey] = new(false, null, 0, 0, sw.Elapsed, 0, "7zr.exe", "Failed to start native 7zr.exe process.");
                return results;
            }

            var errBuilder = new StringBuilder();
            var stderrTask = Task.Run(async () =>
            {
                string? line;
                while ((line = await proc.StandardError.ReadLineAsync().ConfigureAwait(false)) is not null)
                    errBuilder.AppendLine(line);
            }, CancellationToken.None);

            // Parse live 7zr.exe -bsp1 progress from stdout
            var stdoutTask = Task.Run(async () =>
            {
                char[] buf = new char[256];
                var chunk = new StringBuilder();
                int n;
                while ((n = await proc.StandardOutput.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false)) > 0)
                {
                    chunk.Append(buf, 0, n);
                    string s = chunk.ToString();
                    var matches = PercentRegex().Matches(s);
                    if (matches.Count > 0)
                    {
                        if (int.TryParse(matches[^1].Groups[1].Value, out int pct))
                        {
                            double clamped = Math.Clamp(pct, 0, 100);
                            TimeSpan? eta = clamped >= 2 && clamped < 100
                                ? TimeSpan.FromSeconds(sw.Elapsed.TotalSeconds * (100.0 - clamped) / clamped)
                                : null;
                            progress?.Report(new SevenZipExtractionProgress(
                                clamped, sw.Elapsed, eta,
                                $"Extracting {Path.GetFileName(archivePath)} ({clamped:F0}%)..."));
                        }
                        chunk.Clear();
                    }
                    else if (chunk.Length > 512)
                    {
                        chunk.Remove(0, chunk.Length - 64);
                    }
                }
            }, CancellationToken.None);

            // Sample peak working set while waiting for process completion or cancellation
            using var reg = cancellationToken.Register(() =>
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            });

            while (!proc.HasExited)
            {
                try
                {
                    proc.Refresh();
                    if (proc.PeakWorkingSet64 > peakWorkingSet)
                        peakWorkingSet = proc.PeakWorkingSet64;
                }
                catch { }
                await Task.Delay(50, CancellationToken.None).ConfigureAwait(false);
            }

            await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            if (proc.ExitCode != 0)
            {
                string errText = errBuilder.ToString().Trim();
                foreach (var t in targets)
                    results[t.TargetKey] = new(false, null, 0, 0, sw.Elapsed, peakWorkingSet, "7zr.exe",
                        $"Native 7zr.exe extraction failed (exit {proc.ExitCode}): {(string.IsNullOrEmpty(errText) ? "corrupted or incomplete archive" : errText)}");
                return results;
            }

            // 4. Security check: reject any extracted symlink/reparse point before moving into staging directories
            foreach (var fsEntry in Directory.EnumerateFileSystemEntries(tempExtractRoot, "*", SearchOption.AllDirectories))
            {
                if ((File.GetAttributes(fsEntry) & FileAttributes.ReparsePoint) != 0)
                {
                    foreach (var t in targets)
                        results[t.TargetKey] = new(false, null, 0, 0, sw.Elapsed, peakWorkingSet, "7zr.exe",
                            $"Blocked extracted reparse point / symbolic link: {Path.GetFileName(fsEntry)}");
                    return results;
                }
            }

            // 5. Move each target's extracted files into its clean staging directory (stripping leading archive prefix)
            foreach (var (targetKey, (target, normInf, prefix)) in targetPrefixes)
            {
                Directory.CreateDirectory(target.StagingDirectory);
                string fullStagingRoot = Path.GetFullPath(target.StagingDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                string sourceSubRoot = string.IsNullOrEmpty(prefix)
                    ? tempExtractRoot
                    : Path.Combine(tempExtractRoot, prefix.TrimEnd('\\'));

                int fileCount = 0;
                long totalBytes = 0;
                string? stagedInf = null;

                if (Directory.Exists(sourceSubRoot))
                {
                    foreach (var srcFile in Directory.EnumerateFiles(sourceSubRoot, "*", SearchOption.AllDirectories))
                    {
                        string rel = Path.GetRelativePath(sourceSubRoot, srcFile);
                        string dest = Path.GetFullPath(Path.Combine(target.StagingDirectory, rel));
                        if (!dest.StartsWith(fullStagingRoot, StringComparison.OrdinalIgnoreCase))
                        {
                            results[targetKey] = new(false, null, 0, 0, sw.Elapsed, peakWorkingSet, "7zr.exe", $"Blocked unsafe staged path: {rel}");
                            break;
                        }
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        File.Copy(srcFile, dest, overwrite: true);
                        fileCount++;
                        totalBytes += new FileInfo(dest).Length;

                        if (Path.GetFileName(dest).Equals(Path.GetFileName(normInf), StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(Path.GetDirectoryName(dest), Path.GetFullPath(target.StagingDirectory).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                        {
                            stagedInf = dest;
                        }
                    }
                }

                if (!results.ContainsKey(targetKey))
                {
                    if (stagedInf is null || !File.Exists(stagedInf))
                    {
                        results[targetKey] = new(false, null, fileCount, totalBytes, sw.Elapsed, peakWorkingSet, "7zr.exe",
                            $"Target INF '{target.InfRelativePath}' was not found after extraction.");
                    }
                    else
                    {
                        results[targetKey] = new(true, stagedInf, fileCount, totalBytes, sw.Elapsed, peakWorkingSet, "7zr.exe",
                            $"Extracted {fileCount:N0} file(s) ({totalBytes / (1024.0 * 1024.0):F1} MiB) for {Path.GetFileName(stagedInf)} via native 7zr.exe in {sw.Elapsed.TotalSeconds:F2}s.");
                    }
                }
            }

            progress?.Report(new SevenZipExtractionProgress(100, sw.Elapsed, TimeSpan.Zero, "Extraction complete."));
            return results;
        }
        finally
        {
            try { if (File.Exists(listFilePath)) File.Delete(listFilePath); } catch { }
            try { if (Directory.Exists(tempExtractRoot)) Directory.Delete(tempExtractRoot, recursive: true); } catch { }
        }
    }

    /// <summary>
    /// Runs native 7zr.exe archive integrity test (`7zr.exe t`) to cryptographically verify all 7-Zip CRC32 streams
    /// across the entire archive, including bytes falling inside shared torrent boundary pieces.
    /// </summary>
    public static async Task<(bool Passed, TimeSpan Elapsed, string Summary)> TestArchiveIntegrityAsync(
        string archivePath,
        CancellationToken cancellationToken = default,
        string? overrideSevenZrPath = null)
    {
        var sw = Stopwatch.StartNew();
        if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
            return (false, sw.Elapsed, "Archive file does not exist.");

        var (trusted, sevenZrPath, reason) = VerifyPinnedSevenZr(overrideSevenZrPath);
        if (!trusted || string.IsNullOrWhiteSpace(sevenZrPath))
            return (false, sw.Elapsed, reason);

        var psi = new ProcessStartInfo
        {
            FileName = sevenZrPath,
            Arguments = $"t -y \"{archivePath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using var proc = Process.Start(psi);
        if (proc is null)
            return (false, sw.Elapsed, "Failed to launch 7zr.exe for archive integrity test.");

        using var reg = cancellationToken.Register(() =>
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        });

        var outTask = proc.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var errTask = proc.StandardError.ReadToEndAsync(CancellationToken.None);
        await proc.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        string stdout = await outTask.ConfigureAwait(false);
        string stderr = await errTask.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        bool ok = proc.ExitCode == 0 && stdout.Contains("Everything is Ok", StringComparison.OrdinalIgnoreCase);
        return ok
            ? (true, sw.Elapsed, $"Full 7-Zip CRC32 integrity test passed in {sw.Elapsed.TotalSeconds:F2}s.")
            : (false, sw.Elapsed, $"7-Zip CRC32 integrity test FAILED (exit {proc.ExitCode}): {(string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : stderr.Trim())}");
    }

    public static bool IsSafeArchiveRelativePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (Path.IsPathRooted(path)) return false;
        if (path.Contains(':') || path.StartsWith("\\\\", StringComparison.Ordinal)) return false;
        string[] segments = path.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length > 0 && segments.All(s => s != ".." && s != ".");
    }
}
