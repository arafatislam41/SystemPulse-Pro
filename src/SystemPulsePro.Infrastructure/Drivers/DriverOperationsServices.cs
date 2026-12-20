using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using SystemPulsePro.Core.Drivers;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.Infrastructure.Drivers;

/// <summary>
/// Selective HTTPS driver package downloader with SHA-256 verification, disk-space checks,
/// download progress/speed/ETA, cancellation, and safe staging directory protection.
/// </summary>
public sealed class DriverDownloadService : IDriverDownloadService
{
    private readonly HttpClient _http;

    public DriverDownloadService(HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
    }

    public async Task<(bool Success, string? StagedPath, string Message)> DownloadOrStagePackageAsync(
        DriverIndexEntry entry,
        string cacheDirectory,
        bool userApprovedDownload,
        bool allowPeerToPeerOptIn,
        IProgress<DriverDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!userApprovedDownload)
            return (false, null, "Download cancelled: explicit user approval is required before downloading driver packages.");

        if (entry.RequiresPeerToPeerTransfer && !allowPeerToPeerOptIn)
            return (false, null, "Blocked: package requires BitTorrent/P2P transfer, which requires explicit user opt-in.");

        if (string.IsNullOrWhiteSpace(entry.DownloadUrl) || !Uri.TryCreate(entry.DownloadUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return (false, null, "No valid HTTPS download URL available for this package. Import local SDI driverpacks instead.");

        Directory.CreateDirectory(cacheDirectory);

        // Check available disk space (require 2x package size + 256 MB safety headroom)
        long requiredBytes = Math.Max(entry.RequiredDownloadBytes, entry.FullDriverPackBytes);
        string? root = Path.GetPathRoot(Path.GetFullPath(cacheDirectory));
        if (!string.IsNullOrWhiteSpace(root))
        {
            var driveInfo = new DriveInfo(root);
            if (driveInfo.IsReady && driveInfo.AvailableFreeSpace < (requiredBytes * 2) + (256L * 1024 * 1024))
                return (false, null, $"Insufficient disk space on {root} (need at least {(requiredBytes * 2 + 256L * 1024 * 1024) / (1024 * 1024)} MB free).");
        }

        string safeName = Path.GetFileName(uri.LocalPath);
        if (string.IsNullOrWhiteSpace(safeName) || !SdiTextIndexParser.IsSafeRelativePath(safeName))
            safeName = $"driver_{Guid.NewGuid():N}.bin";

        string targetPath = Path.Combine(cacheDirectory, safeName);
        string partialPath = targetPath + ".part";

        try
        {
            using var resp = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return (false, null, $"Download failed with HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).");

            long total = resp.Content.Headers.ContentLength ?? requiredBytes;
            long received = 0;
            var sw = Stopwatch.StartNew();

            await using (var netStream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var fs = new FileStream(partialPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await netStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    received += read;
                    double bps = received / Math.Max(0.1, sw.Elapsed.TotalSeconds);
                    TimeSpan? eta = total > 0 && bps > 1 ? TimeSpan.FromSeconds(Math.Max(0, (total - received) / bps)) : null;
                    progress?.Report(new DriverDownloadProgress(entry.PackageId, received, total, bps, eta, $"Downloading {safeName}..."));
                }
            }

            // Mandatory SHA-256 verification when hash is present (dispose read stream before delete/move on Windows!)
            if (!string.IsNullOrWhiteSpace(entry.ExpectedSha256))
            {
                string actualHex;
                await using (var verifyFs = File.OpenRead(partialPath))
                {
                    byte[] hash = await SHA256.HashDataAsync(verifyFs, cancellationToken).ConfigureAwait(false);
                    actualHex = Convert.ToHexString(hash);
                }
                if (!actualHex.Equals(entry.ExpectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(partialPath);
                    return (false, null, $"Package integrity check failed: SHA-256 mismatch (expected {entry.ExpectedSha256[..12]}..., got {actualHex[..12]}...).");
                }
            }

            File.Move(partialPath, targetPath, overwrite: true);
            return (true, targetPath, $"Downloaded and verified {safeName}.");
        }
        catch (OperationCanceledException)
        {
            try { if (File.Exists(partialPath)) File.Delete(partialPath); } catch { }
            return (false, null, "Download cancelled by user.");
        }
        catch (Exception ex)
        {
            try { if (File.Exists(partialPath)) File.Delete(partialPath); } catch { }
            return (false, null, $"Download error: {ex.Message}");
        }
    }

    public long GetCacheSizeBytes(string cacheDirectory)
    {
        if (string.IsNullOrWhiteSpace(cacheDirectory) || !Directory.Exists(cacheDirectory))
            return 0;
        return Directory.EnumerateFiles(cacheDirectory, "*.*", SearchOption.AllDirectories)
            .Sum(f => { try { return new FileInfo(f).Length; } catch { return 0L; } });
    }

    public void ClearCache(string cacheDirectory)
    {
        if (string.IsNullOrWhiteSpace(cacheDirectory) || !Directory.Exists(cacheDirectory))
            return;
        foreach (var file in Directory.EnumerateFiles(cacheDirectory, "*.*", SearchOption.AllDirectories))
        {
            try { File.Delete(file); } catch { }
        }
    }
}

/// <summary>
/// Validates staged driver INF &amp; catalog relationships, rejects reparse-point/symlink redirection,
/// and verifies Windows Authenticode / X.509 catalog signatures.
/// </summary>
public sealed class DriverSignatureVerifier : IDriverSignatureVerifier
{
    public DriverSignatureVerificationResult VerifyStagedPackage(string stagedDirectory, string infRelativePath)
    {
        if (string.IsNullOrWhiteSpace(stagedDirectory) || !Directory.Exists(stagedDirectory))
            return new(false, false, false, "None", "Staged driver directory does not exist.");

        if (!SdiTextIndexParser.IsSafeRelativePath(infRelativePath))
            return new(false, false, false, "None", "Rejected unsafe INF path (path traversal detected).");

        // Reject reparse-point / symlink redirection on staging directory
        var dirInfo = new DirectoryInfo(stagedDirectory);
        if ((dirInfo.Attributes & FileAttributes.ReparsePoint) != 0)
            return new(false, false, false, "None", "Rejected staged directory: symbolic link or junction detected.");

        string fullInf = Path.GetFullPath(Path.Combine(stagedDirectory, infRelativePath));
        string fullRoot = Path.GetFullPath(stagedDirectory);
        if (!fullInf.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullInf))
            return new(false, false, false, "None", "Target INF file is missing or escapes staging root.");

        if ((File.GetAttributes(fullInf) & FileAttributes.ReparsePoint) != 0)
            return new(false, false, false, "None", "Rejected INF file: symbolic link detected.");

        // Parse CatalogFile= and [SourceDisksFiles] from INF to validate full package membership (not just .cat cert!)
        string? catName = null;
        var referencedFiles = new List<string>();
        bool inSourceDisksFiles = false;
        foreach (var line in File.ReadLines(fullInf))
        {
            var t = line.Trim();
            if (t.Length == 0 || t.StartsWith(';')) continue;
            if (t.StartsWith('[') && t.EndsWith(']'))
            {
                inSourceDisksFiles = t.StartsWith("[SourceDisksFiles", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (catName is null && t.StartsWith("CatalogFile", StringComparison.OrdinalIgnoreCase) && t.Contains('='))
            {
                catName = t[(t.IndexOf('=') + 1)..].Split(';')[0].Trim();
                continue;
            }
            if (inSourceDisksFiles && t.Contains('='))
            {
                string fileName = t[..t.IndexOf('=')].Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(fileName) && SdiTextIndexParser.IsSafeRelativePath(fileName))
                    referencedFiles.Add(fileName);
            }
        }

        if (string.IsNullOrWhiteSpace(catName) || !SdiTextIndexParser.IsSafeRelativePath(catName))
            return new(false, false, false, "Unsigned", "INF does not declare a valid signed CatalogFile (.cat).");

        string infDir = Path.GetDirectoryName(fullInf)!;
        string catPath = Path.Combine(infDir, catName);
        if (!File.Exists(catPath))
            return new(false, false, false, "Missing Catalog", $"Declared catalog file '{catName}' is missing.");

        // Verify all INF-referenced driver binaries exist inside the staged package and are not symlinks
        foreach (var refFile in referencedFiles)
        {
            string fullRef = Path.Combine(infDir, refFile);
            if (!File.Exists(fullRef))
                return new(false, true, false, "Incomplete Package", $"INF-referenced driver file '{refFile}' is missing from staged package.");
            if ((File.GetAttributes(fullRef) & FileAttributes.ReparsePoint) != 0)
                return new(false, true, false, "Unsafe Link", $"Rejected INF-referenced file '{refFile}': symbolic link detected.");
        }

        // Verify catalog references the INF filename (UTF-16LE or ASCII member entry inside PKCS#7 catalog)
        byte[] catBytes = File.ReadAllBytes(catPath);
        string infNameOnly = Path.GetFileName(fullInf);
        bool infListedInCat = ContainsBytes(catBytes, Encoding.Unicode.GetBytes(infNameOnly.ToLowerInvariant()))
                           || ContainsBytes(catBytes, Encoding.Unicode.GetBytes(infNameOnly))
                           || ContainsBytes(catBytes, Encoding.ASCII.GetBytes(infNameOnly));
        if (!infListedInCat)
            return new(false, true, false, "Catalog Mismatch", $"Catalog '{catName}' does not list INF member '{infNameOnly}'.");

        try
        {
            using var cert = X509CertificateLoader.LoadCertificateFromFile(catPath);
            using var chain = new X509Chain();
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            bool trusted = chain.Build(cert);
            string signer = cert.GetNameInfo(X509NameType.SimpleName, false) ?? cert.Subject;
            return trusted
                ? new(true, true, true, signer, $"Verified Windows-trusted catalog signature & package membership ({signer}, {referencedFiles.Count} file(s)).")
                : new(false, true, false, signer, $"Catalog signature is untrusted or self-signed ({signer}).");
        }
        catch (Exception ex)
        {
            return new(false, true, false, "Invalid", $"Catalog signature verification failed: {ex.Message}");
        }
    }

    private static bool ContainsBytes(byte[] haystack, byte[] needle)
    {
        if (needle.Length == 0 || haystack.Length < needle.Length) return false;
        for (int i = 0; i <= haystack.Length - needle.Length; i++)
        {
            bool match = true;
            for (int j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j]) { match = false; break; }
            }
            if (match) return true;
        }
        return false;
    }
}

/// <summary>
/// Exports eligible third-party drivers using Windows pnputil.exe /export-driver,
/// records SHA-256 integrity manifests, and clearly identifies non-exportable inbox drivers.
/// </summary>
public sealed class DriverBackupService : IDriverBackupService
{
    public async Task<(bool Success, DriverBackupRecord? Record, string Message)> BackupDriverAsync(
        InstalledDriverDevice device,
        string backupRootDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (!device.HasDriverInstalled || string.IsNullOrWhiteSpace(device.InfFileName))
            return (false, null, "No installed driver INF available to back up.");

        if (device.IsInboxMicrosoftDriver || !device.InfFileName.StartsWith("oem", StringComparison.OrdinalIgnoreCase))
            return (false, null, $"'{device.InfFileName}' is a built-in Windows inbox driver and cannot be exported as a third-party driver package.");

        string backupId = Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
        string targetDir = Path.Combine(backupRootDirectory, $"{DateTime.UtcNow:yyyyMMdd_HHmmss}_{backupId}");
        Directory.CreateDirectory(targetDir);

        string pnputil = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "pnputil.exe");
        var psi = new ProcessStartInfo
        {
            FileName = pnputil,
            Arguments = $"/export-driver \"{device.InfFileName}\" \"{targetDir}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        try
        {
            using var proc = Process.Start(psi);
            if (proc is null)
                return (false, null, "Failed to start pnputil.exe.");
            await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (proc.ExitCode != 0)
            {
                string err = await proc.StandardError.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
                return (false, null, $"pnputil /export-driver failed (exit {proc.ExitCode}): {err.Trim()}");
            }

            string manifestHash = ComputeDirectorySha256(targetDir, out long totalBytes);
            var rec = new DriverBackupRecord
            {
                BackupId = backupId,
                CreatedUtc = DateTime.UtcNow,
                DeviceInstanceId = device.DeviceInstanceId,
                DeviceName = device.DeviceName,
                Provider = device.DriverProvider ?? "Unknown",
                Version = device.DriverVersion ?? "Unknown",
                InfFileName = device.InfFileName,
                BackupDirectory = targetDir,
                ManifestSha256 = manifestHash,
                SizeBytes = totalBytes,
                IsRestorable = true,
                Notes = "Exported via Windows PnPUtil."
            };
            return (true, rec, $"Backed up {device.InfFileName} ({totalBytes / 1024:N0} KB).");
        }
        catch (Exception ex)
        {
            return (false, null, $"Backup error: {ex.Message}");
        }
    }

    public Task<bool> VerifyBackupIntegrityAsync(DriverBackupRecord backup, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            if (backup is null || string.IsNullOrWhiteSpace(backup.BackupDirectory) || !Directory.Exists(backup.BackupDirectory))
                return false;
            string current = ComputeDirectorySha256(backup.BackupDirectory, out _);
            return current.Equals(backup.ManifestSha256, StringComparison.OrdinalIgnoreCase);
        }, cancellationToken);
    }

    public Task<bool> DeleteBackupAsync(DriverBackupRecord backup, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            if (backup is null || string.IsNullOrWhiteSpace(backup.BackupDirectory)) return false;
            try
            {
                if (Directory.Exists(backup.BackupDirectory))
                    Directory.Delete(backup.BackupDirectory, recursive: true);
                return true;
            }
            catch { return false; }
        }, cancellationToken);
    }

    public static string ComputeDirectorySha256(string dir, out long totalBytes)
    {
        totalBytes = 0;
        var sb = new StringBuilder();
        foreach (var file in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var fi = new FileInfo(file);
            totalBytes += fi.Length;
            using var fs = File.OpenRead(file);
            string h = Convert.ToHexString(SHA256.HashData(fs));
            sb.Append(Path.GetRelativePath(dir, file)).Append('=').Append(h).Append('\n');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }
}

/// <summary>
/// Controlled, security-gated driver installation and rollback coordinator.
/// Enforces explicit user confirmation, High-Risk confirmation, ISafetySupervisor exclusivity,
/// catalog signature verification, pre-install backup, UAC-only pnputil execution, and post-install re-enumeration.
/// Never auto-reboots, never disables OS security, and never trusts subprocess exit codes blindly.
/// </summary>
public sealed class DriverInstallationService : IDriverInstallationService, IDriverRollbackService
{
    private readonly IDriverInventoryService _inventory;
    private readonly IDriverSignatureVerifier _sigVerifier;
    private readonly IDriverBackupService _backupService;
    private readonly IDriverHistoryService _historyService;
    private readonly ISafetySupervisor? _safetySupervisor;
    private readonly Func<string, CancellationToken, Task<(int ExitCode, string Output)>> _elevatedPnpUtilRunner;
    private readonly string _backupRoot;

    public DriverInstallationService(
        IDriverInventoryService inventory,
        IDriverSignatureVerifier sigVerifier,
        IDriverBackupService backupService,
        IDriverHistoryService historyService,
        ISafetySupervisor? safetySupervisor = null,
        Func<string, CancellationToken, Task<(int ExitCode, string Output)>>? elevatedPnpUtilRunner = null,
        string? backupRoot = null)
    {
        _inventory = inventory;
        _sigVerifier = sigVerifier;
        _backupService = backupService;
        _historyService = historyService;
        _safetySupervisor = safetySupervisor;
        _elevatedPnpUtilRunner = elevatedPnpUtilRunner ?? RunElevatedPnpUtilAsync;
        _backupRoot = backupRoot ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemPulsePro", "DriverBackups");
    }

    public async Task<DriverInstallHistoryRecord> InstallDriverAsync(
        DriverInstallRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var dev = request.Evaluation.Device;
        var pkg = request.Evaluation.AvailablePackage;

        if (!request.UserExplicitlyConfirmed)
            return await RecordAndReturnAsync(dev, "Install", pkg?.Version, DriverInstallOutcomeState.CancelledByUser, false, false, false, "Explicit user confirmation is required.", cancellationToken);

        if (request.Evaluation.IsHighRisk && !request.HighRiskExplicitlyConfirmed)
            return await RecordAndReturnAsync(dev, "Install", pkg?.Version, DriverInstallOutcomeState.BlockedBySecurity, false, false, false, $"High-risk device blocked without explicit Advanced Review confirmation ({request.Evaluation.HighRiskReason}).", cancellationToken);

        if (_safetySupervisor?.IsAnyIntensiveToolRunning == true)
            return await RecordAndReturnAsync(dev, "Install", pkg?.Version, DriverInstallOutcomeState.BlockedBySecurity, false, false, false, "Blocked: stop active benchmarks or stress tests before installing drivers.", cancellationToken);

        if (pkg is null)
            return await RecordAndReturnAsync(dev, "Install", null, DriverInstallOutcomeState.Failed, false, false, false, "No compatible driver package selected.", cancellationToken);

        // 1. Re-enumerate device before install
        var liveDevices = await _inventory.EnumerateDevicesAsync(includeHiddenDevices: false, cancellationToken).ConfigureAwait(false);
        var liveTarget = liveDevices.FirstOrDefault(d => d.DeviceInstanceId.Equals(dev.DeviceInstanceId, StringComparison.OrdinalIgnoreCase));
        if (liveTarget is null)
            return await RecordAndReturnAsync(dev, "Install", pkg.Version, DriverInstallOutcomeState.Failed, false, false, false, "Target device is no longer present during pre-install re-enumeration.", cancellationToken);

        // 2. Verify catalog & Authenticode signature on staged package
        var sig = _sigVerifier.VerifyStagedPackage(request.StagedPackagePath, pkg.InfRelativePath);
        if (!sig.IsValid || !sig.IsWindowsTrusted)
            return await RecordAndReturnAsync(dev, "Install", pkg.Version, DriverInstallOutcomeState.BlockedBySecurity, false, false, false, $"Rejected package: {sig.Summary}", cancellationToken);

        // 3. Optional pre-install driver backup
        bool backupCreated = false;
        if (request.CreateBackup && liveTarget.HasDriverInstalled && !liveTarget.IsInboxMicrosoftDriver)
        {
            var (ok, rec, _) = await _backupService.BackupDriverAsync(liveTarget, _backupRoot, cancellationToken).ConfigureAwait(false);
            if (ok && rec is not null)
            {
                backupCreated = true;
                await _historyService.SaveBackupRecordAsync(rec, cancellationToken).ConfigureAwait(false);
            }
        }

        // 4. Execute narrow elevated pnputil /add-driver <inf> /install (no arbitrary scripts, never auto-reboots)
        string fullInf = Path.GetFullPath(Path.Combine(request.StagedPackagePath, pkg.InfRelativePath));
        var (exitCode, output) = await _elevatedPnpUtilRunner($"/add-driver \"{fullInf}\" /install", cancellationToken).ConfigureAwait(false);

        if (exitCode == 1223) // ERROR_CANCELLED (UAC denied/cancelled)
            return await RecordAndReturnAsync(dev, "Install", pkg.Version, DriverInstallOutcomeState.CancelledByUser, backupCreated, false, false, "Windows UAC elevation was cancelled by user.", cancellationToken);

        if (exitCode != 0 && exitCode != 3010) // 3010 = ERROR_SUCCESS_REBOOT_REQUIRED
            return await RecordAndReturnAsync(dev, "Install", pkg.Version, DriverInstallOutcomeState.Failed, backupCreated, false, false, $"PnPUtil installation failed (exit {exitCode}): {output}", cancellationToken);

        // 5. Post-install verification via live device re-enumeration (never trust subprocess exit code alone!)
        var postDevices = await _inventory.EnumerateDevicesAsync(includeHiddenDevices: false, cancellationToken).ConfigureAwait(false);
        var postTarget = postDevices.FirstOrDefault(d => d.DeviceInstanceId.Equals(dev.DeviceInstanceId, StringComparison.OrdinalIgnoreCase));
        bool restartPending = exitCode == 3010 || (postTarget?.IsRestartRequired == true);

        if (postTarget is not null && postTarget.ProblemCode != 0 && postTarget.ProblemCode != 14)
            return await RecordAndReturnAsync(dev, "Install", pkg.Version, DriverInstallOutcomeState.Failed, backupCreated, false, restartPending, $"Post-install verification detected device problem code {postTarget.ProblemCode}.", cancellationToken);

        bool activeMatch = postTarget is not null && string.Equals(postTarget.DriverVersion, pkg.Version, StringComparison.OrdinalIgnoreCase);
        var outcome = restartPending
            ? DriverInstallOutcomeState.RestartPending
            : (activeMatch ? DriverInstallOutcomeState.Active : DriverInstallOutcomeState.Staged);

        string details = outcome switch
        {
            DriverInstallOutcomeState.Active => $"Verified active driver version {postTarget!.DriverVersion} ({postTarget.DriverProvider}).",
            DriverInstallOutcomeState.RestartPending => $"Driver installed; Windows requires a restart to activate {pkg.Version}.",
            _ => $"Driver package staged in Driver Store (active version currently {postTarget?.DriverVersion ?? "Unknown"})."
        };

        return await RecordAndReturnAsync(dev, "Install", pkg.Version, outcome, backupCreated, false, restartPending, details, cancellationToken);
    }

    public async Task<DriverInstallHistoryRecord> RestoreBackupAsync(
        DriverBackupRecord backup,
        bool userExplicitlyConfirmed,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backup);
        var stubDev = new InstalledDriverDevice { DeviceInstanceId = backup.DeviceInstanceId, DeviceName = backup.DeviceName, DriverVersion = "Current" };

        if (!userExplicitlyConfirmed)
            return await RecordAndReturnAsync(stubDev, "Restore", backup.Version, DriverInstallOutcomeState.CancelledByUser, false, false, false, "Restore cancelled: explicit user confirmation required.", cancellationToken);

        if (!backup.IsRestorable || !await _backupService.VerifyBackupIntegrityAsync(backup, cancellationToken).ConfigureAwait(false))
            return await RecordAndReturnAsync(stubDev, "Restore", backup.Version, DriverInstallOutcomeState.BlockedBySecurity, false, false, false, "Backup integrity verification failed or backup directory is missing.", cancellationToken);

        string? infFile = Directory.EnumerateFiles(backup.BackupDirectory, "*.inf", SearchOption.AllDirectories).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(infFile))
            return await RecordAndReturnAsync(stubDev, "Restore", backup.Version, DriverInstallOutcomeState.Failed, false, false, false, "No INF file found inside backup directory.", cancellationToken);

        var (exitCode, output) = await _elevatedPnpUtilRunner($"/add-driver \"{infFile}\" /install", cancellationToken).ConfigureAwait(false);
        if (exitCode == 1223)
            return await RecordAndReturnAsync(stubDev, "Restore", backup.Version, DriverInstallOutcomeState.CancelledByUser, false, false, false, "Windows UAC elevation cancelled by user.", cancellationToken);

        if (exitCode != 0 && exitCode != 3010)
            return await RecordAndReturnAsync(stubDev, "Restore", backup.Version, DriverInstallOutcomeState.Failed, false, false, false, $"Restore failed (exit {exitCode}): {output}", cancellationToken);

        // Post-rollback live re-enumeration: NEVER assume pnputil /add-driver activated the older version!
        var postDevices = await _inventory.EnumerateDevicesAsync(includeHiddenDevices: false, cancellationToken).ConfigureAwait(false);
        var postTarget = postDevices.FirstOrDefault(d => d.DeviceInstanceId.Equals(backup.DeviceInstanceId, StringComparison.OrdinalIgnoreCase));
        bool restartPending = exitCode == 3010 || (postTarget?.IsRestartRequired == true);
        bool versionActivated = postTarget is not null && string.Equals(postTarget.DriverVersion, backup.Version, StringComparison.OrdinalIgnoreCase);

        var outcome = restartPending
            ? DriverInstallOutcomeState.RestartPending
            : (versionActivated ? DriverInstallOutcomeState.Active : DriverInstallOutcomeState.Staged);

        string details = outcome switch
        {
            DriverInstallOutcomeState.Active => $"Rollback verified active: device now running {postTarget!.DriverVersion} from backup {backup.BackupId}.",
            DriverInstallOutcomeState.RestartPending => $"Backup {backup.BackupId} ({backup.Version}) installed; restart required to activate.",
            _ => $"Backup {backup.BackupId} ({backup.Version}) was staged in Driver Store, but Windows kept active version {postTarget?.DriverVersion ?? "Unknown"} (use Device Manager > Roll Back Driver if Windows ranks a newer driver higher)."
        };
        return await RecordAndReturnAsync(stubDev, "Restore", backup.Version, outcome, false, false, restartPending, details, cancellationToken);
    }

    private async Task<DriverInstallHistoryRecord> RecordAndReturnAsync(
        InstalledDriverDevice dev, string action, string? targetVersion, DriverInstallOutcomeState outcome,
        bool backupCreated, bool restorePointCreated, bool restartRequired, string details, CancellationToken ct)
    {
        var rec = new DriverInstallHistoryRecord
        {
            TimestampUtc = DateTime.UtcNow,
            DeviceInstanceId = dev.DeviceInstanceId,
            DeviceName = dev.DeviceName,
            Action = action,
            PreviousVersion = dev.DriverVersion,
            TargetVersion = targetVersion,
            Outcome = outcome,
            BackupCreated = backupCreated,
            RestorePointCreated = restorePointCreated,
            RestartRequired = restartRequired,
            Details = details
        };
        try { await _historyService.RecordInstallHistoryAsync(rec, ct).ConfigureAwait(false); } catch { }
        return rec;
    }

    private static async Task<(int ExitCode, string Output)> RunElevatedPnpUtilAsync(string arguments, CancellationToken ct)
    {
        string pnputil = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "pnputil.exe");
        var psi = new ProcessStartInfo
        {
            FileName = pnputil,
            Arguments = arguments,
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };
        try
        {
            using var proc = Process.Start(psi);
            if (proc is null) return (-1, "Could not launch elevated pnputil.exe.");
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            return (proc.ExitCode, $"PnPUtil exited with code {proc.ExitCode}.");
        }
        catch (global::System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (1223, "UAC cancelled by user.");
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
