using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using Microsoft.Win32;

namespace SystemPulsePro.Setup;

public enum SetupActionMode
{
    CleanInstall,
    Upgrade,
    Repair,
    Uninstall
}

public sealed record ExistingInstallInfo(bool IsInstalled, string? InstalledPath, string? InstalledVersion);

public static class InstallerEngine
{
    public const string AppName = "SystemPulse Pro";
    public const string AppVersion = "1.4.1-beta";
    public const string InstallManifestFileName = ".systempulsepro-install-manifest.json";
    public const string Publisher = "Md. Arafat Islam";
    public const string DeveloperEmail = "iamarafatislam41@gmail.com";
    public const string DeveloperCountry = "Bangladesh";
    public const string DeveloperUniversity = "United International University (UIU)";
    public const string DeveloperAcademicDepartment = "Computer Science and Engineering (CSE)";
    public const string DeveloperAcademicStatus = "Student";
    public const string DeveloperDescription = "Developed by Md. Arafat Islam, a Computer Science and Engineering student at United International University, Bangladesh.";
    public const string ProductCategory = "Hardware Monitoring, Diagnostics & Performance Analysis";
    public const string Copyright = "© 2026 Md. Arafat Islam";
    public const string UninstallRegKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\SystemPulsePro";
    private const string PayloadResourceName = "SystemPulsePro.Payload.zip";

    public static string DefaultInstallDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "SystemPulsePro");

    public static string StartMenuShortcutPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "SystemPulse Pro.lnk");

    public static string DesktopShortcutPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "SystemPulse Pro.lnk");

    public static ExistingInstallInfo DetectExistingInstallation(string? candidateDir = null)
    {
        var regPath = GetInstalledLocationFromRegistry();
        var regVer = GetInstalledVersionFromRegistry();
        var checkDir = !string.IsNullOrWhiteSpace(candidateDir) ? candidateDir : (regPath ?? DefaultInstallDir);

        var exePath = Path.Combine(checkDir, "SystemPulsePro.exe");
        if (File.Exists(exePath))
        {
            string? fileVer = regVer;
            try
            {
                var fvi = FileVersionInfo.GetVersionInfo(exePath);
                if (!string.IsNullOrWhiteSpace(fvi.ProductVersion))
                    fileVer = fvi.ProductVersion.Split('+')[0];
                else if (!string.IsNullOrWhiteSpace(fvi.FileVersion))
                    fileVer = fvi.FileVersion;
            }
            catch { }

            return new ExistingInstallInfo(true, checkDir, fileVer ?? "Unknown");
        }

        if (!string.IsNullOrWhiteSpace(regPath) && File.Exists(Path.Combine(regPath, "SystemPulsePro.exe")))
            return new ExistingInstallInfo(true, regPath, regVer ?? "Unknown");

        return new ExistingInstallInfo(false, null, null);
    }

    public static async Task InstallOrRepairAsync(
        string installDir,
        SetupActionMode mode,
        bool createStartMenuShortcut,
        bool createDesktopShortcut,
        bool registerUninstallKey,
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(installDir))
            throw new ArgumentException("Installation directory cannot be empty.");

        string fullInstallDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installDir));
        ValidateSafeTargetDirectory(fullInstallDir, isUninstall: false);

        string verb = mode switch
        {
            SetupActionMode.Upgrade => "Upgrading",
            SetupActionMode.Repair => "Repairing",
            _ => "Installing"
        };

        progress?.Report((3, "Stopping any running SystemPulse Pro instances in target directory..."));
        StopRunningAppInstances(fullInstallDir);

        progress?.Report((6, $"Staging payload safely ({verb})..."));

        // Transactional Stage -> Verify -> Backup -> Swap -> Auto-Rollback on failure
        // Preserves %LOCALAPPDATA%\SystemPulsePro settings and SQLite telemetry history unconditionally.
        await Task.Run(() =>
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResourceName)
                ?? throw new InvalidOperationException("Embedded installation payload not found. Rebuild installer with packaged payload.");

            DeployArchiveTransactional(
                stream,
                fullInstallDir,
                verb,
                Environment.ProcessPath,
                progress,
                beforeCommitHook: null,
                ct);
        }, ct);

        var appExePath = Path.Combine(fullInstallDir, "SystemPulsePro.exe");

        // Copy self as standalone Maintenance/Uninstaller inside install directory
        progress?.Report((86, "Installing maintenance & uninstaller utility..."));
        var selfExe = Environment.ProcessPath;
        var uninstallerPath = Path.Combine(fullInstallDir, "Uninstall-SystemPulsePro.exe");
        if (!string.IsNullOrWhiteSpace(selfExe) && File.Exists(selfExe) &&
            !Path.GetFullPath(selfExe).Equals(Path.GetFullPath(uninstallerPath), StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(selfExe, uninstallerPath, overwrite: true);
        }

        // Create Start Menu & Desktop shortcuts
        progress?.Report((92, "Updating shortcuts..."));
        const string shortcutDesc = "SystemPulse Pro — Hardware Monitoring, Diagnostics & Performance Analysis (by Md. Arafat Islam)";
        if (createStartMenuShortcut)
            TryCreateShortcut(StartMenuShortcutPath, appExePath, fullInstallDir, shortcutDesc);
        if (createDesktopShortcut)
            TryCreateShortcut(DesktopShortcutPath, appExePath, fullInstallDir, shortcutDesc);

        // Register in Windows Add/Remove Programs (HKCU — per-user, zero admin required)
        if (registerUninstallKey)
        {
            progress?.Report((96, "Registering entry in Windows Apps & Features..."));
            long totalKb = CalculateDirectorySizeKb(fullInstallDir);
            using var key = Registry.CurrentUser.CreateSubKey(UninstallRegKeyPath);
            key.SetValue("DisplayName", AppName);
            key.SetValue("DisplayVersion", AppVersion);
            key.SetValue("Publisher", Publisher);
            key.SetValue("Contact", DeveloperEmail);
            key.SetValue("Comments", $"{ProductCategory} — {DeveloperDescription}");
            key.SetValue("DisplayIcon", $"{appExePath},0");
            key.SetValue("InstallLocation", fullInstallDir);
            key.SetValue("UninstallString", $"\"{uninstallerPath}\" --uninstall");
            key.SetValue("QuietUninstallString", $"\"{uninstallerPath}\" --uninstall --silent");
            key.SetValue("ModifyPath", $"\"{uninstallerPath}\" --repair");
            key.SetValue("EstimatedSize", (int)Math.Clamp(totalKb, 1, int.MaxValue), RegistryValueKind.DWord);
            key.SetValue("NoModify", 0, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 0, RegistryValueKind.DWord);
        }

        string doneMsg = mode switch
        {
            SetupActionMode.Upgrade => $"SystemPulse Pro upgraded to v{AppVersion} cleanly (settings & history preserved).",
            SetupActionMode.Repair => $"SystemPulse Pro v{AppVersion} repaired successfully (settings & history preserved).",
            _ => $"SystemPulse Pro v{AppVersion} installed successfully."
        };
        progress?.Report((100, doneMsg));
    }

    /// <summary>
    /// Extracts a ZIP payload into an isolated staging directory with canonical Zip-Slip defense,
    /// verifies critical executables and license notices before touching the existing install,
    /// backs up any prior installation, and automatically rolls back if commit fails.
    /// </summary>
    public static void DeployArchiveTransactional(
        Stream zipStream,
        string installDir,
        string verb = "Installing",
        string? selfExePath = null,
        IProgress<(double Percent, string Status)>? progress = null,
        Action<string>? beforeCommitHook = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(installDir))
            throw new ArgumentException("Installation directory cannot be empty.", nameof(installDir));

        string fullInstallDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installDir));
        ValidateSafeTargetDirectory(fullInstallDir, isUninstall: false);
        string parentDir = Path.GetDirectoryName(fullInstallDir)!;

        // Protect user data: refuse to overwrite or wipe a non-empty folder that does not belong to SystemPulse Pro.
        if (Directory.Exists(fullInstallDir) &&
            Directory.EnumerateFileSystemEntries(fullInstallDir).Any() &&
            !IsRecognizedSystemPulseDirectory(fullInstallDir))
        {
            throw new InvalidOperationException(
                $"Refusing to install into non-empty folder '{fullInstallDir}' because it contains existing unrelated files. " +
                $"Choose an empty folder or a dedicated subfolder such as '{Path.Combine(fullInstallDir, "SystemPulsePro")}'.");
        }

        Directory.CreateDirectory(parentDir);

        string stagingDir = Path.Combine(parentDir, $".spp_stage_{Guid.NewGuid():N}");
        string backupDir = Path.Combine(parentDir, $".spp_backup_{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(stagingDir);

            // 1. Extract into isolated staging directory with strict canonical Zip-Slip check
            using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true))
            {
                ExtractArchiveSafely(archive, stagingDir, verb, progress, ct);
            }

            // 2. Verify required binaries and license notices inside staging BEFORE touching installDir
            progress?.Report((78, "Verifying staged binaries, Smartmontools & license notices..."));
            VerifyRequiredFiles(stagingDir);

            // Ensure portable.mode is never present in standard installed edition
            var stagedPortableMarker = Path.Combine(stagingDir, "portable.mode");
            if (File.Exists(stagedPortableMarker))
                File.Delete(stagedPortableMarker);

            // Record exact installed file manifest so uninstall never touches unrelated user files or follows junctions
            WriteInstallManifest(stagingDir);

            // 3. Determine whether current setup executable runs from inside installDir (in-place Repair via Uninstall-SystemPulsePro.exe)
            string fullInstallPrefix = fullInstallDir + Path.DirectorySeparatorChar;
            bool selfInsideInstallDir = !string.IsNullOrWhiteSpace(selfExePath) &&
                                        Path.GetFullPath(selfExePath).StartsWith(fullInstallPrefix, StringComparison.OrdinalIgnoreCase);

            bool hasExistingInstall = Directory.Exists(fullInstallDir) &&
                                      Directory.EnumerateFileSystemEntries(fullInstallDir).Any();

            progress?.Report((82, hasExistingInstall ? "Backing up existing installation & committing update..." : "Committing installation..."));

            if (!selfInsideInstallDir)
            {
                // Atomic same-volume directory swap with full automatic rollback
                bool movedExistingToBackup = false;
                try
                {
                    if (Directory.Exists(fullInstallDir))
                    {
                        if (hasExistingInstall)
                        {
                            Directory.Move(fullInstallDir, backupDir);
                            movedExistingToBackup = true;
                        }
                        else
                        {
                            Directory.Delete(fullInstallDir, recursive: false);
                        }
                    }

                    beforeCommitHook?.Invoke(stagingDir);
                    Directory.Move(stagingDir, fullInstallDir);
                }
                catch
                {
                    // Automatic rollback: restore previous installation intact
                    if (movedExistingToBackup)
                    {
                        if (Directory.Exists(fullInstallDir))
                            TryDeleteDirectory(fullInstallDir);

                        if (Directory.Exists(backupDir) && !Directory.Exists(fullInstallDir))
                        {
                            try { Directory.Move(backupDir, fullInstallDir); } catch { }
                        }
                    }
                    throw;
                }
            }
            else
            {
                // In-place transactional repair when invoked directly from installDir\Uninstall-SystemPulsePro.exe
                string fullSelfExe = Path.GetFullPath(selfExePath!);
                var addedFiles = new List<string>();
                Directory.CreateDirectory(backupDir);

                try
                {
                    // Back up all existing files except locked running executable
                    foreach (var existingFile in Directory.GetFiles(fullInstallDir, "*", SearchOption.AllDirectories))
                    {
                        if (Path.GetFullPath(existingFile).Equals(fullSelfExe, StringComparison.OrdinalIgnoreCase))
                            continue;
                        string rel = Path.GetRelativePath(fullInstallDir, existingFile);
                        string bakTarget = Path.Combine(backupDir, rel);
                        var bakParent = Path.GetDirectoryName(bakTarget);
                        if (!string.IsNullOrWhiteSpace(bakParent)) Directory.CreateDirectory(bakParent);
                        File.Copy(existingFile, bakTarget, overwrite: true);
                    }

                    beforeCommitHook?.Invoke(stagingDir);

                    foreach (var stagedFile in Directory.GetFiles(stagingDir, "*", SearchOption.AllDirectories))
                    {
                        string rel = Path.GetRelativePath(stagingDir, stagedFile);
                        string destFile = Path.Combine(fullInstallDir, rel);
                        if (Path.GetFullPath(destFile).Equals(fullSelfExe, StringComparison.OrdinalIgnoreCase))
                            continue;

                        bool existedBefore = File.Exists(destFile);
                        var destParent = Path.GetDirectoryName(destFile);
                        if (!string.IsNullOrWhiteSpace(destParent)) Directory.CreateDirectory(destParent);
                        File.Copy(stagedFile, destFile, overwrite: true);
                        if (!existedBefore) addedFiles.Add(destFile);
                    }
                }
                catch
                {
                    // Rollback: remove newly created files and restore every backed-up file
                    foreach (var added in addedFiles) TryDeleteFile(added);
                    if (Directory.Exists(backupDir))
                    {
                        foreach (var bakFile in Directory.GetFiles(backupDir, "*", SearchOption.AllDirectories))
                        {
                            try
                            {
                                string rel = Path.GetRelativePath(backupDir, bakFile);
                                string restorePath = Path.Combine(fullInstallDir, rel);
                                var restoreParent = Path.GetDirectoryName(restorePath);
                                if (!string.IsNullOrWhiteSpace(restoreParent)) Directory.CreateDirectory(restoreParent);
                                File.Copy(bakFile, restorePath, overwrite: true);
                            }
                            catch { }
                        }
                    }
                    throw;
                }
            }
        }
        finally
        {
            TryDeleteDirectory(stagingDir);
            TryDeleteDirectory(backupDir);
        }
    }

    public static void ExtractArchiveSafely(
        ZipArchive archive,
        string targetDir,
        string verb = "Extracting",
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken ct = default)
    {
        string canonicalRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDir));
        string canonicalRootWithSep = canonicalRoot + Path.DirectorySeparatorChar;
        int total = Math.Max(1, archive.Entries.Count);
        int done = 0;

        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();

            if (Path.IsPathRooted(entry.FullName))
                throw new InvalidDataException($"Blocked unsafe rooted archive entry: {entry.FullName}");

            string destPath = Path.GetFullPath(Path.Combine(canonicalRoot, entry.FullName));
            bool isRootDirEntry = string.IsNullOrEmpty(entry.Name) &&
                                  destPath.Equals(canonicalRoot, StringComparison.OrdinalIgnoreCase);

            if (!isRootDirEntry && !destPath.StartsWith(canonicalRootWithSep, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Blocked unsafe Zip-Slip archive entry: {entry.FullName}");

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(destPath);
            }
            else
            {
                var parent = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrWhiteSpace(parent))
                    Directory.CreateDirectory(parent);
                entry.ExtractToFile(destPath, overwrite: true);
            }

            done++;
            if (done % 5 == 0 || done == total)
            {
                double pct = 10.0 + ((double)done / total) * 66.0;
                progress?.Report((pct, $"{verb} application files ({done}/{total})..."));
            }
        }
    }

    public static void VerifyRequiredFiles(string directory)
    {
        var required = new[]
        {
            ("SystemPulsePro.exe", "SystemPulsePro.exe"),
            (Path.Combine("tools", "smartmontools", "smartctl.exe"), @"tools\smartmontools\smartctl.exe"),
            ("LICENSE", "LICENSE"),
            ("THIRD_PARTY_LICENSES.txt", "THIRD_PARTY_LICENSES.txt")
        };

        foreach (var (relPath, displayName) in required)
        {
            var full = Path.Combine(directory, relPath);
            if (!File.Exists(full) || new FileInfo(full).Length == 0)
                throw new IOException($"Payload verification failed: required file '{displayName}' is missing or empty.");
        }
    }

    public static void ValidateSafeTargetDirectory(string fullInstallDir, bool isUninstall)
    {
        if (string.IsNullOrWhiteSpace(Path.GetDirectoryName(fullInstallDir)))
            throw new ArgumentException(isUninstall ? "Refusing to uninstall from a drive root." : "Installation directory cannot be a drive root.");

        var blockedRoots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
        };

        foreach (string root in blockedRoots)
        {
            if (!string.IsNullOrWhiteSpace(root) &&
                fullInstallDir.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Refusing to {(isUninstall ? "uninstall from" : "install directly into")} protected system/user root '{fullInstallDir}'.");
            }
        }
    }

    public static bool IsRecognizedSystemPulseDirectory(string dir) =>
        File.Exists(Path.Combine(dir, InstallManifestFileName)) ||
        File.Exists(Path.Combine(dir, "SystemPulsePro.exe")) ||
        File.Exists(Path.Combine(dir, "Uninstall-SystemPulsePro.exe"));

    private static void WriteInstallManifest(string stagingDir)
    {
        var files = Directory.EnumerateFiles(stagingDir, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        })
        .Select(f => Path.GetRelativePath(stagingDir, f))
        .Append("Uninstall-SystemPulsePro.exe")
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
        .ToList();

        var payload = new InstallManifestRecord(AppName, AppVersion, DateTime.UtcNow, files);
        File.WriteAllText(
            Path.Combine(stagingDir, InstallManifestFileName),
            JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
    }

    private sealed record InstallManifestRecord(string AppName, string Version, DateTime InstalledAtUtc, List<string> Files);

    public static async Task UninstallAsync(
        string installDir,
        bool removeUserData,
        bool unregisterKey,
        IProgress<(double Percent, string Status)>? progress = null)
    {
        if (string.IsNullOrWhiteSpace(installDir))
            throw new ArgumentException("Installation directory cannot be empty.", nameof(installDir));

        string fullInstallDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installDir));
        ValidateSafeTargetDirectory(fullInstallDir, isUninstall: true);

        if (Directory.Exists(fullInstallDir) && !IsRecognizedSystemPulseDirectory(fullInstallDir))
        {
            throw new InvalidOperationException(
                $"Refusing to uninstall from '{fullInstallDir}' because no SystemPulse Pro installation marker or executable was found.");
        }

        progress?.Report((15, "Stopping any running SystemPulse Pro instances in target directory..."));
        StopRunningAppInstances(fullInstallDir);

        progress?.Report((35, "Removing shortcuts..."));
        TryDeleteFile(StartMenuShortcutPath);
        TryDeleteFile(DesktopShortcutPath);

        if (unregisterKey)
        {
            progress?.Report((50, "Removing Windows Apps & Features entry..."));
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallRegKeyPath, throwOnMissingSubKey: false); } catch { }
        }

        if (removeUserData)
        {
            progress?.Report((65, "Removing local telemetry history & settings..."));
            var userDataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemPulsePro");
            TryDeleteDirectory(userDataDir);
        }

        progress?.Report((80, "Removing installed application files..."));
        bool selfInsideInstallDir = false;
        var selfExe = Environment.ProcessPath;
        string fullInstallPrefix = fullInstallDir + Path.DirectorySeparatorChar;
        if (!string.IsNullOrWhiteSpace(selfExe) && Directory.Exists(fullInstallDir))
        {
            selfInsideInstallDir = Path.GetFullPath(selfExe)
                .StartsWith(fullInstallPrefix, StringComparison.OrdinalIgnoreCase);
        }

        await Task.Run(() =>
        {
            if (!Directory.Exists(fullInstallDir)) return;

            // Check if a file manifest exists: if so, delete strictly manifest-owned files (never unrelated user files)
            // and always skip reparse points / NTFS junctions.
            string manifestPath = Path.Combine(fullInstallDir, InstallManifestFileName);
            List<string>? manifestFiles = null;
            if (File.Exists(manifestPath))
            {
                try
                {
                    var manifest = JsonSerializer.Deserialize<InstallManifestRecord>(File.ReadAllText(manifestPath));
                    manifestFiles = manifest?.Files;
                }
                catch { }
            }

            string fullSelfNorm = !string.IsNullOrWhiteSpace(selfExe) ? Path.GetFullPath(selfExe) : string.Empty;

            if (manifestFiles is { Count: > 0 })
            {
                string canonicalRoot = fullInstallDir + Path.DirectorySeparatorChar;
                foreach (string rel in manifestFiles)
                {
                    if (string.IsNullOrWhiteSpace(rel) || Path.IsPathRooted(rel)) continue;
                    string candidate = Path.GetFullPath(Path.Combine(fullInstallDir, rel));
                    if (!candidate.StartsWith(canonicalRoot, StringComparison.OrdinalIgnoreCase)) continue;
                    if (selfInsideInstallDir && candidate.Equals(fullSelfNorm, StringComparison.OrdinalIgnoreCase)) continue;
                    if (File.Exists(candidate) && (File.GetAttributes(candidate) & FileAttributes.ReparsePoint) == 0)
                        TryDeleteFile(candidate);
                }
                TryDeleteFile(manifestPath);
                PruneEmptySubdirectoriesSkippingReparsePoints(fullInstallDir);
            }
            else
            {
                foreach (var file in Directory.EnumerateFiles(fullInstallDir, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                }))
                {
                    if (selfInsideInstallDir &&
                        Path.GetFullPath(file).Equals(fullSelfNorm, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    TryDeleteFile(file);
                }
                PruneEmptySubdirectoriesSkippingReparsePoints(fullInstallDir);
            }

            if (!selfInsideInstallDir)
            {
                TryDeleteDirectoryIfEmpty(fullInstallDir);
            }
            else if (!string.IsNullOrWhiteSpace(selfExe) && File.Exists(selfExe))
            {
                // Avoid unqualified cmd.exe /C string interpolation: spawn a temporary copy of this Setup binary
                // using ProcessStartInfo.ArgumentList to safely remove only the leftover uninstaller exe and empty folder.
                try
                {
                    string tempCleaner = Path.Combine(Path.GetTempPath(), $"spp_clean_{Guid.NewGuid():N}.exe");
                    File.Copy(selfExe, tempCleaner, overwrite: true);
                    var psi = new ProcessStartInfo
                    {
                        FileName = tempCleaner,
                        CreateNoWindow = true,
                        UseShellExecute = false
                    };
                    psi.ArgumentList.Add("--cleanup-self");
                    psi.ArgumentList.Add(Environment.ProcessId.ToString());
                    psi.ArgumentList.Add(fullSelfNorm);
                    psi.ArgumentList.Add(fullInstallDir);
                    Process.Start(psi);
                }
                catch { }
            }
        });

        progress?.Report((100, "SystemPulse Pro has been cleanly uninstalled."));
    }

    public static string? GetInstalledLocationFromRegistry()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallRegKeyPath);
            return key?.GetValue("InstallLocation") as string;
        }
        catch { return null; }
    }

    public static string? GetInstalledVersionFromRegistry()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallRegKeyPath);
            return key?.GetValue("DisplayVersion") as string;
        }
        catch { return null; }
    }

    public static void RunDeferredSelfCleanup(int parentPid, string uninstallerExePath, string installDir)
    {
        try
        {
            if (parentPid > 0)
            {
                try
                {
                    using var p = Process.GetProcessById(parentPid);
                    if (!p.HasExited) p.WaitForExit(10000);
                }
                catch { }
            }
            Thread.Sleep(350);
            if (!string.IsNullOrWhiteSpace(uninstallerExePath) && File.Exists(uninstallerExePath) &&
                (File.GetAttributes(uninstallerExePath) & FileAttributes.ReparsePoint) == 0)
            {
                TryDeleteFile(uninstallerExePath);
            }
            if (!string.IsNullOrWhiteSpace(installDir) && Directory.Exists(installDir))
            {
                PruneEmptySubdirectoriesSkippingReparsePoints(installDir);
                TryDeleteDirectoryIfEmpty(installDir);
            }
        }
        catch { }
    }

    public static void WaitForProcessExitSafe(int pid, int timeoutMs = 15000)
    {
        if (pid <= 0) return;
        try
        {
            using var p = Process.GetProcessById(pid);
            if (!p.HasExited) p.WaitForExit(timeoutMs);
        }
        catch { }
    }

    private static void PruneEmptySubdirectoriesSkippingReparsePoints(string rootDir)
    {
        if (!Directory.Exists(rootDir)) return;
        try
        {
            foreach (string sub in Directory.EnumerateDirectories(rootDir, "*", new EnumerationOptions
            {
                RecurseSubdirectories = false,
                AttributesToSkip = FileAttributes.ReparsePoint
            }))
            {
                PruneEmptySubdirectoriesSkippingReparsePoints(sub);
                TryDeleteDirectoryIfEmpty(sub);
            }
        }
        catch { }
    }

    private static void TryDeleteDirectoryIfEmpty(string dir)
    {
        try
        {
            if (Directory.Exists(dir) &&
                (File.GetAttributes(dir) & FileAttributes.ReparsePoint) == 0 &&
                !Directory.EnumerateFileSystemEntries(dir).Any())
            {
                Directory.Delete(dir, recursive: false);
            }
        }
        catch { }
    }

    private static void StopRunningAppInstances(string targetInstallDirectory)
    {
        if (string.IsNullOrWhiteSpace(targetInstallDirectory))
            return;

        string normalizedTargetRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetInstallDirectory))
            + Path.DirectorySeparatorChar;

        foreach (string procName in new[] { "SystemPulsePro", "SystemPulsePro.Worker", "SystemPulsePro.Updater" })
        {
            foreach (var proc in Process.GetProcessesByName(procName))
            {
                try
                {
                    if (proc.HasExited || proc.Id == Environment.ProcessId)
                        continue;

                    // Strictly scope termination to executables running FROM targetInstallDirectory so
                    // Setup never kills unrelated Portable Edition instances or parallel test workers!
                    string? exePath = proc.MainModule?.FileName;
                    if (string.IsNullOrWhiteSpace(exePath))
                        continue;

                    string fullExe = Path.GetFullPath(exePath);
                    if (!fullExe.StartsWith(normalizedTargetRoot, StringComparison.OrdinalIgnoreCase))
                        continue;

                    proc.CloseMainWindow();
                    if (!proc.WaitForExit(1500))
                        proc.Kill();
                }
                catch { }
                finally { proc.Dispose(); }
            }
        }
    }

    private static void TryCreateShortcut(string lnkPath, string targetExe, string workDir, string description)
    {
        try
        {
            var dir = Path.GetDirectoryName(lnkPath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return;
            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell is null) return;
            dynamic shortcut = shell.CreateShortcut(lnkPath);
            shortcut.TargetPath = targetExe;
            shortcut.WorkingDirectory = workDir;
            shortcut.Description = description;
            shortcut.IconLocation = $"{targetExe},0";
            shortcut.Save();
        }
        catch { }
    }

    private static long CalculateDirectorySizeKb(string dir)
    {
        try
        {
            return Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) / 1024L;
        }
        catch { return 65536; }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }
}
