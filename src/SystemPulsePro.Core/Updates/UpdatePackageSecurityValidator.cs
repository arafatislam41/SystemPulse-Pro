using System.IO.Compression;
using System.Security.Cryptography;

namespace SystemPulsePro.Core.Updates;

/// <summary>
/// Enforces staging-path safety (ancestor reparse-point / symlink rejection),
/// partial-download execution rejection, open-handle SHA-256 verification (anti-TOCTOU),
/// and canonical Zip-Slip archive extraction protection.
/// </summary>
public static class UpdatePackageSecurityValidator
{
    public static bool IsSafePathWithoutReparsePoints(string path, out string reason)
    {
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            reason = "Path is empty.";
            return false;
        }

        if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            reason = "UNC or device paths are rejected for update staging.";
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex)
        {
            reason = $"Invalid path syntax: {ex.Message}";
            return false;
        }

        if (fullPath.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
        {
            reason = "Partially downloaded (.part) files may never be verified for execution or launched.";
            return false;
        }

        // Walk every existing ancestor from target up to volume root to reject NTFS junctions/symlinks.
        string? current = fullPath;
        while (!string.IsNullOrWhiteSpace(current))
        {
            if (File.Exists(current) || Directory.Exists(current))
            {
                try
                {
                    var attrs = File.GetAttributes(current);
                    if ((attrs & FileAttributes.ReparsePoint) != 0)
                    {
                        reason = $"Reparse point / symbolic link detected in update staging chain: '{current}'.";
                        return false;
                    }
                }
                catch (Exception ex)
                {
                    reason = $"Could not inspect filesystem attributes for '{current}': {ex.Message}";
                    return false;
                }
            }

            string? parent = Path.GetDirectoryName(current);
            if (string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                break;
            current = parent;
        }

        return true;
    }

    /// <summary>
    /// Computes SHA-256 directly on an already-open stream locked with FileShare.Read
    /// so no concurrent writer can modify the file between verification and subsequent use.
    /// </summary>
    public static string ComputeSha256FromLockedStream(FileStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        stream.Position = 0;
        byte[] hash = SHA256.HashData(stream);
        stream.Position = 0;
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>
    /// Extracts a portable update ZIP archive into a clean staging directory with strict
    /// Zip-Slip, rooted-path, sibling-prefix, and reparse-point defenses.
    /// </summary>
    public static IReadOnlyList<string> ExtractPortableArchiveSafely(
        string zipPath,
        string destinationDirectory,
        long maxTotalUncompressedBytes = 512L * 1024 * 1024,
        CancellationToken ct = default)
    {
        if (!IsSafePathWithoutReparsePoints(zipPath, out string zipErr))
            throw new InvalidOperationException(zipErr);
        if (!IsSafePathWithoutReparsePoints(destinationDirectory, out string destErr))
            throw new InvalidOperationException(destErr);

        Directory.CreateDirectory(destinationDirectory);
        string canonicalRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationDirectory));
        string canonicalRootWithSep = canonicalRoot + Path.DirectorySeparatorChar;
        var extractedRelativePaths = new List<string>();
        long totalUncompressed = 0;

        using var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(entry.FullName))
                continue;

            if (Path.IsPathRooted(entry.FullName) ||
                entry.FullName.StartsWith("/", StringComparison.Ordinal) ||
                entry.FullName.StartsWith("\\", StringComparison.Ordinal) ||
                entry.FullName.Contains(':', StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Blocked unsafe rooted or drive-qualified archive entry: '{entry.FullName}'.");
            }

            string destPath = Path.GetFullPath(Path.Combine(canonicalRoot, entry.FullName));
            bool isRootDirEntry = string.IsNullOrEmpty(entry.Name) &&
                                  destPath.Equals(canonicalRoot, StringComparison.OrdinalIgnoreCase);

            if (!isRootDirEntry && !destPath.StartsWith(canonicalRootWithSep, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Blocked unsafe archive traversal entry: '{entry.FullName}'.");
            }

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(destPath);
                continue;
            }

            totalUncompressed += Math.Max(0, entry.Length);
            if (totalUncompressed > maxTotalUncompressedBytes)
                throw new InvalidDataException("Portable update archive exceeds maximum allowed uncompressed size (zip-bomb protection).");

            string? parentDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
            {
                Directory.CreateDirectory(parentDir);
                if (!IsSafePathWithoutReparsePoints(parentDir, out string parentErr))
                    throw new InvalidOperationException(parentErr);
            }

            using (var entryStream = entry.Open())
            using (var outStream = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                byte[] buffer = new byte[81920];
                long writtenForEntry = 0;
                int read;
                while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    writtenForEntry += read;
                    if (writtenForEntry > maxTotalUncompressedBytes)
                        throw new InvalidDataException($"Archive entry '{entry.FullName}' exceeds maximum allowed uncompressed size.");
                    outStream.Write(buffer, 0, read);
                }
            }

            extractedRelativePaths.Add(Path.GetRelativePath(canonicalRoot, destPath));
        }

        return extractedRelativePaths;
    }
}
