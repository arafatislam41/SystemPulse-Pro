using System.Diagnostics;
using System.Text.Json;
using SystemPulsePro.Core.Updates;

namespace SystemPulsePro.Updater;

public sealed record PortableSwapResult(
    bool Succeeded,
    bool RolledBack,
    string Message);

/// <summary>
/// Performs transactional Portable Mode updates:
/// - Preserves portable.mode and .\data\ unconditionally
/// - Backs up previous application files into a recoverable directory before replacing
/// - Automatically restores the previous working version if any file operation or verification fails
/// - Never converts Portable Mode into an installed application
/// </summary>
public static class PortableUpdateApplier
{
    public static PortableSwapResult ApplyStagedPortableUpdate(
        string targetDirectory,
        string stagedDirectory,
        string backupDirectory,
        string? journalPath = null,
        Action<string>? beforeCommitHook = null)
    {
        if (!UpdatePackageSecurityValidator.IsSafePathWithoutReparsePoints(targetDirectory, out string tErr))
            return new PortableSwapResult(false, false, tErr);
        if (!UpdatePackageSecurityValidator.IsSafePathWithoutReparsePoints(stagedDirectory, out string sErr))
            return new PortableSwapResult(false, false, sErr);
        if (!UpdatePackageSecurityValidator.IsSafePathWithoutReparsePoints(backupDirectory, out string bErr))
            return new PortableSwapResult(false, false, bErr);

        string fullTarget = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDirectory));
        string fullStaged = Path.TrimEndingDirectorySeparator(Path.GetFullPath(stagedDirectory));
        string fullBackup = Path.TrimEndingDirectorySeparator(Path.GetFullPath(backupDirectory));

        if (!Directory.Exists(fullTarget))
            return new PortableSwapResult(false, false, "Target portable directory does not exist.");
        if (!File.Exists(Path.Combine(fullStaged, "SystemPulsePro.exe")))
            return new PortableSwapResult(false, false, "Staged update is missing SystemPulsePro.exe.");

        Directory.CreateDirectory(fullBackup);
        var addedFiles = new List<string>();
        var backedUpFiles = new List<string>();

        try
        {
            // 1. Back up existing portable binaries (strictly preserving .\data\ and portable.mode in place!)
            foreach (string existingFile in Directory.EnumerateFiles(fullTarget, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            }))
            {
                string rel = Path.GetRelativePath(fullTarget, existingFile);
                if (IsPreservedPortablePath(rel))
                    continue;

                string backupFile = Path.Combine(fullBackup, rel);
                string? parent = Path.GetDirectoryName(backupFile);
                if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
                File.Copy(existingFile, backupFile, overwrite: true);
                backedUpFiles.Add(rel);
            }

            // Optional fault-injection hook for automated rollback testing.
            beforeCommitHook?.Invoke(fullTarget);

            // 2. Copy verified staged files over target (skipping .\data\ so user config/history is untouched).
            foreach (string stagedFile in Directory.EnumerateFiles(fullStaged, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            }))
            {
                string rel = Path.GetRelativePath(fullStaged, stagedFile);
                if (rel.StartsWith("data" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                    rel.Equals("data", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string destFile = Path.Combine(fullTarget, rel);
                bool existed = File.Exists(destFile);
                string? parent = Path.GetDirectoryName(destFile);
                if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
                File.Copy(stagedFile, destFile, overwrite: true);
                if (!existed) addedFiles.Add(destFile);
            }

            // 3. Guarantee portable.mode marker remains intact (never convert Portable -> Installed).
            string portableMarker = Path.Combine(fullTarget, "portable.mode");
            if (!File.Exists(portableMarker))
                File.WriteAllText(portableMarker, "Portable Mode enabled — settings and SQLite history remain inside .\\data\\.");

            // 4. Verify post-swap integrity.
            string newExe = Path.Combine(fullTarget, "SystemPulsePro.exe");
            if (!File.Exists(newExe) || new FileInfo(newExe).Length == 0)
                throw new IOException("Post-update verification failed: SystemPulsePro.exe is missing or empty.");

            UpdateJournalStatus(journalPath, "Completed");
            return new PortableSwapResult(true, false, "Portable update applied and verified successfully.");
        }
        catch (Exception ex)
        {
            // Automatic rollback: remove newly introduced files and restore every backed-up file.
            foreach (string added in addedFiles)
            {
                try { if (File.Exists(added)) File.Delete(added); } catch { }
            }

            bool restoredAll = true;
            foreach (string rel in backedUpFiles)
            {
                try
                {
                    string src = Path.Combine(fullBackup, rel);
                    string dst = Path.Combine(fullTarget, rel);
                    string? parent = Path.GetDirectoryName(dst);
                    if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
                    if (File.Exists(src))
                        File.Copy(src, dst, overwrite: true);
                }
                catch
                {
                    restoredAll = false;
                }
            }

            UpdateJournalStatus(journalPath, "RolledBack");
            return new PortableSwapResult(
                Succeeded: false,
                RolledBack: restoredAll,
                Message: $"Portable update failed ({ex.Message}) and previous version was {(restoredAll ? "restored" : "partially restored")}.");
        }
    }

    private static bool IsPreservedPortablePath(string relativePath)
    {
        if (relativePath.Equals("portable.mode", StringComparison.OrdinalIgnoreCase))
            return true;
        if (relativePath.Equals("data", StringComparison.OrdinalIgnoreCase) ||
            relativePath.StartsWith("data" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            relativePath.StartsWith("data/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return false;
    }

    private static void UpdateJournalStatus(string? journalPath, string newStatus)
    {
        if (string.IsNullOrWhiteSpace(journalPath) || !File.Exists(journalPath))
            return;
        try
        {
            var journal = JsonSerializer.Deserialize<PendingUpdateJournal>(File.ReadAllText(journalPath));
            if (journal is null) return;
            var updated = journal with { Status = newStatus };
            File.WriteAllText(journalPath, JsonSerializer.Serialize(updated, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public static void WaitForProcessExitSafe(int pid, int timeoutMs = 15000)
    {
        if (pid <= 0) return;
        try
        {
            using var proc = Process.GetProcessById(pid);
            if (!proc.HasExited)
                proc.WaitForExit(timeoutMs);
        }
        catch { }
    }
}
