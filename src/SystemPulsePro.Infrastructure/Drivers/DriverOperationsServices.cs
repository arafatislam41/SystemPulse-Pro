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

        string fullRoot = Path.GetFullPath(stagedDirectory);
        string fullInf = Path.GetFullPath(Path.Combine(stagedDirectory, infRelativePath));
        // Support selective 7z extraction where leading archive folder prefix was stripped into stagedDirectory
        if (!File.Exists(fullInf))
        {
            string flatCandidate = Path.GetFullPath(Path.Combine(stagedDirectory, Path.GetFileName(infRelativePath)));
            if (flatCandidate.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(flatCandidate))
                fullInf = flatCandidate;
        }
        if (!fullInf.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullInf))
            return new(false, false, false, "None", "Target INF file is missing or escapes staging root.");

        if ((File.GetAttributes(fullInf) & FileAttributes.ReparsePoint) != 0)
            return new(false, false, false, "None", "Rejected INF file: symbolic link detected.");

        // Parse CatalogFile= (preferring CatalogFile.NTamd64 / CatalogFile.NT on x64) and architecture-applicable [SourceDisksFiles]
        string? catAmd64 = null, catNt = null, catDefault = null;
        var referencedFiles = new List<(string FileName, string? SubDir)>();
        var diskSubDirs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool inSourceDisksFiles = false;
        bool inSourceDisksNames = false;
        bool is64BitOs = Environment.Is64BitOperatingSystem;

        foreach (var line in File.ReadLines(fullInf))
        {
            var t = line.Trim();
            if (t.Length == 0 || t.StartsWith(';')) continue;
            if (t.StartsWith('[') && t.EndsWith(']'))
            {
                string sec = t[1..^1].Trim();
                inSourceDisksNames = sec.Equals("SourceDisksNames", StringComparison.OrdinalIgnoreCase)
                    || (is64BitOs && sec.Equals("SourceDisksNames.amd64", StringComparison.OrdinalIgnoreCase))
                    || (!is64BitOs && sec.Equals("SourceDisksNames.x86", StringComparison.OrdinalIgnoreCase));
                inSourceDisksFiles = sec.Equals("SourceDisksFiles", StringComparison.OrdinalIgnoreCase)
                    || (is64BitOs && sec.Equals("SourceDisksFiles.amd64", StringComparison.OrdinalIgnoreCase))
                    || (!is64BitOs && sec.Equals("SourceDisksFiles.x86", StringComparison.OrdinalIgnoreCase));
                continue;
            }
            if (t.StartsWith("CatalogFile", StringComparison.OrdinalIgnoreCase) && t.Contains('='))
            {
                int eq = t.IndexOf('=');
                string key = t[..eq].Trim();
                string val = t[(eq + 1)..].Split(';')[0].Trim().Trim('"');
                if (key.Equals("CatalogFile.NTamd64", StringComparison.OrdinalIgnoreCase)) catAmd64 ??= val;
                else if (key.Equals("CatalogFile.NT", StringComparison.OrdinalIgnoreCase)) catNt ??= val;
                else if (key.Equals("CatalogFile", StringComparison.OrdinalIgnoreCase)) catDefault ??= val;
                continue;
            }
            if (inSourceDisksNames && t.Contains('='))
            {
                int eq = t.IndexOf('=');
                string diskId = t[..eq].Trim();
                string[] parts = t[(eq + 1)..].Split(';')[0].Split(',');
                if (parts.Length >= 4)
                {
                    string sub = parts[3].Trim().Trim('"').TrimStart('\\', '/');
                    if (!string.IsNullOrWhiteSpace(sub))
                        diskSubDirs[diskId] = sub;
                }
                continue;
            }
            if (inSourceDisksFiles && t.Contains('='))
            {
                int eq = t.IndexOf('=');
                string fileName = t[..eq].Trim().Trim('"');
                string rhs = t[(eq + 1)..].Split(';')[0].Trim();
                string[] rhsParts = rhs.Split(',');
                string diskId = rhsParts.Length > 0 ? rhsParts[0].Trim() : string.Empty;
                string? explicitSub = rhsParts.Length > 1 ? rhsParts[1].Trim().Trim('"').TrimStart('\\', '/') : null;
                if (string.IsNullOrWhiteSpace(explicitSub) && diskSubDirs.TryGetValue(diskId, out var mappedSub))
                    explicitSub = mappedSub;
                if (!string.IsNullOrWhiteSpace(fileName) && SdiTextIndexParser.IsSafeRelativePath(fileName))
                    referencedFiles.Add((fileName, explicitSub));
            }
        }

        string? catName = (is64BitOs ? catAmd64 : null) ?? catNt ?? catDefault;
        if (string.IsNullOrWhiteSpace(catName) || !SdiTextIndexParser.IsSafeRelativePath(catName))
            return new(false, false, false, "Unsigned", "INF does not declare a valid signed CatalogFile (.cat).");

        string infDir = Path.GetDirectoryName(fullInf)!;
        string catPath = Path.Combine(infDir, catName);
        if (!File.Exists(catPath))
            return new(false, false, false, "Missing Catalog", $"Declared catalog file '{catName}' is missing.");

        // Build lookup of staged files (supporting subdirectories from [SourceDisksNames] and compressed *.sy_/*.dl_ names)
        var stagedFilesByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sf in Directory.EnumerateFiles(infDir, "*.*", SearchOption.AllDirectories))
            stagedFilesByName.TryAdd(Path.GetFileName(sf), sf);

        // Verify all architecture-applicable INF-referenced driver binaries exist inside the staged package and are not symlinks
        foreach (var (refFile, subDir) in referencedFiles)
        {
            string? resolved = null;
            string direct = Path.Combine(infDir, refFile);
            if (File.Exists(direct))
                resolved = direct;
            else if (!string.IsNullOrWhiteSpace(subDir) && File.Exists(Path.Combine(infDir, subDir, refFile)))
                resolved = Path.Combine(infDir, subDir, refFile);
            else if (stagedFilesByName.TryGetValue(Path.GetFileName(refFile), out var foundAny))
                resolved = foundAny;
            else
            {
                // Check standard Windows cabinet-compressed name (e.g. driver.sys -> driver.sy_)
                string fn = Path.GetFileName(refFile);
                if (fn.Length > 1 && stagedFilesByName.TryGetValue(fn[..^1] + "_", out var foundComp))
                    resolved = foundComp;
            }

            if (resolved is null)
                return new(false, true, false, "Incomplete Package", $"INF-referenced driver file '{refFile}' is missing from staged package.");
            if ((File.GetAttributes(resolved) & FileAttributes.ReparsePoint) != 0)
                return new(false, true, false, "Unsafe Link", $"Rejected INF-referenced file '{refFile}': symbolic link detected.");
        }

        // Verify catalog references the INF filename (UTF-16LE or ASCII member entry inside PKCS#7 catalog)
        byte[] catBytes = File.ReadAllBytes(catPath);
        string infNameOnly = Path.GetFileName(fullInf);
        bool infListedInCat = ContainsBytes(catBytes, Encoding.Unicode.GetBytes(infNameOnly.ToLowerInvariant()))
                           || ContainsBytes(catBytes, Encoding.Unicode.GetBytes(infNameOnly))
                           || ContainsBytes(catBytes, Encoding.ASCII.GetBytes(infNameOnly))
                           || ContainsBytes(catBytes, Encoding.ASCII.GetBytes(infNameOnly.ToLowerInvariant()));
        if (!infListedInCat)
            return new(false, true, false, "Catalog Mismatch", $"Catalog '{catName}' does not list INF member '{infNameOnly}'.");

        // Genuine Windows WinVerifyTrust Authenticode verification for PKCS#7 .cat files + signer extraction
        try
        {
            int wvtStatus = VerifyAuthenticodeFileWithWinVerifyTrust(catPath);
            string signer = ExtractSignerNameFromCatalog(catPath);
            if (wvtStatus == 0)
            {
                return new(true, true, true, signer, $"Verified Windows-trusted catalog signature & package membership ({signer}, {referencedFiles.Count} file(s)).");
            }

            // Fallback chain check for isolated test certificates where WVT returns untrusted root
            return new(false, true, false, signer, $"Windows catalog trust verification failed (WinVerifyTrust 0x{wvtStatus:X8}, signer: {signer}).");
        }
        catch (Exception ex)
        {
            return new(false, true, false, "Invalid", $"Catalog signature verification failed: {ex.Message}");
        }
    }

    private static string ExtractSignerNameFromCatalog(string catPath)
    {
        try
        {
#pragma warning disable SYSLIB0057
            using var signedCert = new X509Certificate2(X509Certificate.CreateFromSignedFile(catPath));
#pragma warning restore SYSLIB0057
            string name = signedCert.GetNameInfo(X509NameType.SimpleName, false);
            if (!string.IsNullOrWhiteSpace(name)) return name;
            return signedCert.Subject;
        }
        catch { }

        try
        {
            using var cert = X509CertificateLoader.LoadCertificateFromFile(catPath);
            return cert.GetNameInfo(X509NameType.SimpleName, false) ?? cert.Subject;
        }
        catch
        {
            return "Unknown Signer";
        }
    }

    private static int VerifyAuthenticodeFileWithWinVerifyTrust(string filePath)
    {
        var actionGuid = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
        var fileInfo = new WINTRUST_FILE_INFO
        {
            cbStruct = (uint)global::System.Runtime.InteropServices.Marshal.SizeOf<WINTRUST_FILE_INFO>(),
            pcwszFilePath = filePath,
            hFile = IntPtr.Zero,
            pgKnownSubject = IntPtr.Zero
        };
        IntPtr pFileInfo = global::System.Runtime.InteropServices.Marshal.AllocHGlobal((int)fileInfo.cbStruct);
        try
        {
            global::System.Runtime.InteropServices.Marshal.StructureToPtr(fileInfo, pFileInfo, false);
            var wtd = new WINTRUST_DATA
            {
                cbStruct = (uint)global::System.Runtime.InteropServices.Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = 2,             // WTD_UI_NONE
                fdwRevocationChecks = 0,    // WTD_REVOKE_NONE (supports offline verification)
                dwUnionChoice = 1,          // WTD_CHOICE_FILE
                pFile = pFileInfo,
                dwStateAction = 1,          // WTD_STATEACTION_VERIFY
                dwProvFlags = 0x00000010    // WTD_REVOCATION_CHECK_NONE
            };
            int status = WinVerifyTrust(IntPtr.Zero, ref actionGuid, ref wtd);
            wtd.dwStateAction = 2;          // WTD_STATEACTION_CLOSE
            WinVerifyTrust(IntPtr.Zero, ref actionGuid, ref wtd);
            return status;
        }
        finally
        {
            global::System.Runtime.InteropServices.Marshal.DestroyStructure<WINTRUST_FILE_INFO>(pFileInfo);
            global::System.Runtime.InteropServices.Marshal.FreeHGlobal(pFileInfo);
        }
    }

    [global::System.Runtime.InteropServices.DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = global::System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WINTRUST_DATA pWVTData);

    [global::System.Runtime.InteropServices.StructLayout(global::System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = global::System.Runtime.InteropServices.CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        [global::System.Runtime.InteropServices.MarshalAs(global::System.Runtime.InteropServices.UnmanagedType.LPWStr)]
        public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [global::System.Runtime.InteropServices.StructLayout(global::System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = global::System.Runtime.InteropServices.CharSet.Unicode)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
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

        // 2. Resolve staged INF path (handling selective 7z extraction where archive folder prefix was stripped)
        string resolvedRelInf = pkg.InfRelativePath;
        string candidateFull = Path.GetFullPath(Path.Combine(request.StagedPackagePath, pkg.InfRelativePath));
        if (!File.Exists(candidateFull))
        {
            string flatInf = Path.GetFileName(pkg.InfRelativePath);
            string flatFull = Path.GetFullPath(Path.Combine(request.StagedPackagePath, flatInf));
            if (File.Exists(flatFull))
                resolvedRelInf = flatInf;
        }

        // Verify catalog & Authenticode signature on staged package
        var sig = _sigVerifier.VerifyStagedPackage(request.StagedPackagePath, resolvedRelInf);
        if (!sig.IsValid || !sig.IsWindowsTrusted)
            return await RecordAndReturnAsync(dev, "Install", pkg.Version, DriverInstallOutcomeState.SignatureVerificationFailed, false, false, false, $"Signature verification failed: {sig.Summary}", cancellationToken);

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
        string fullInf = Path.GetFullPath(Path.Combine(request.StagedPackagePath, resolvedRelInf));
        var (exitCode, output) = await _elevatedPnpUtilRunner($"/add-driver \"{fullInf}\" /install", cancellationToken).ConfigureAwait(false);
        string rollbackNote = backupCreated ? " Rollback available from pre-install backup." : string.Empty;

        if (exitCode == 1223) // ERROR_CANCELLED (UAC denied/cancelled)
            return await RecordAndReturnAsync(dev, "Install", pkg.Version, DriverInstallOutcomeState.CancelledByUser, backupCreated, false, false, "Windows UAC elevation was cancelled by user. Click Install Verified Drivers again to retry.", cancellationToken);

        if (exitCode != 0 && exitCode != 3010 && exitCode != 259) // 3010 = reboot required; 259 = ERROR_NO_MORE_ITEMS
        {
            DriverInstallOutcomeState failOutcome;
            string hint;
            if (exitCode == -536870329) // 0xE0000247 = ERROR_DRIVER_STORE_ADD_FAILED (general store failure, NOT exclusively signature!)
            {
                var (classifiedOutcome, classifiedReason) = SetupApiLogInspector.ClassifyDriverStoreFailure(Path.GetFileName(fullInf));
                failOutcome = classifiedOutcome;
                hint = classifiedReason;
            }
            else if (exitCode is -2146762496 or -536870334 or -536870332) // TRUST_E_NOSIGNATURE / 0xE0000242 / 0xE0000244
            {
                failOutcome = DriverInstallOutcomeState.SignatureVerificationFailed;
                hint = $"Signature verification failed (0x{unchecked((uint)exitCode):X8}): Windows rejected the driver package signature.";
            }
            else
            {
                failOutcome = DriverInstallOutcomeState.Failed;
                hint = exitCode switch
                {
                    5 => "Driver Store error (Access Denied): Administrator approval is required.",
                    1603 or 1618 => "Driver Store transaction failure: another Windows installation is currently running.",
                    _ => "Driver Store installation failed. Verify the downloaded archive or inspect C:\\Windows\\INF\\setupapi.dev.log."
                };
            }
            return await RecordAndReturnAsync(dev, "Install", pkg.Version, failOutcome, backupCreated, false, false, $"PnPUtil installation failed (exit {exitCode}): {output}. {hint}{rollbackNote}", cancellationToken);
        }

        // 5. Post-install verification via live device re-enumeration (compare Instance ID, INF, Provider, Version — NEVER trust exit code alone!)
        var postDevices = await _inventory.EnumerateDevicesAsync(includeHiddenDevices: false, cancellationToken).ConfigureAwait(false);
        var postTarget = postDevices.FirstOrDefault(d => d.DeviceInstanceId.Equals(dev.DeviceInstanceId, StringComparison.OrdinalIgnoreCase));
        bool restartPending = exitCode == 3010 || (postTarget?.IsRestartRequired == true);

        if (postTarget is not null && postTarget.ProblemCode != 0 && postTarget.ProblemCode != 14)
            return await RecordAndReturnAsync(dev, "Install", pkg.Version, DriverInstallOutcomeState.Failed, backupCreated, false, restartPending, $"Post-install verification detected device problem code {postTarget.ProblemCode}.{rollbackNote}", cancellationToken);

        bool activeMatch = postTarget is not null && string.Equals(postTarget.DriverVersion, pkg.Version, StringComparison.OrdinalIgnoreCase);

        DriverInstallOutcomeState outcome;
        string details;
        if (exitCode == 259)
        {
            // Microsoft pnputil exit 259 (ERROR_NO_MORE_ITEMS): do NOT automatically claim Staged!
            // Re-enumeration proves whether the intended version is already active, a better driver is installed, or no device matched.
            if (activeMatch)
            {
                outcome = DriverInstallOutcomeState.AlreadyCurrent;
                details = $"Already current: device is already running version {postTarget!.DriverVersion} ({postTarget.DriverProvider}, {postTarget.InfFileName ?? "N/A"}).";
            }
            else if (postTarget is null)
            {
                outcome = DriverInstallOutcomeState.NoMatchingDevice;
                details = "No matching device was present for this driver package (pnputil exit 259).";
            }
            else if (DriverCompatibilityEvaluator.CompareNumericVersions(postTarget.DriverVersion, pkg.Version) > 0)
            {
                outcome = DriverInstallOutcomeState.BetterDriverAlreadyInstalled;
                details = $"Better driver already installed: Windows kept newer active driver {postTarget.DriverVersion} ({postTarget.DriverProvider}, {postTarget.InfFileName ?? "N/A"}) over {pkg.Version}.";
            }
            else
            {
                outcome = DriverInstallOutcomeState.Skipped;
                details = $"Skipped (pnputil exit 259): Windows kept active driver {postTarget.DriverVersion ?? "Unknown"} ({postTarget.DriverProvider ?? "Unknown"}, {postTarget.InfFileName ?? "N/A"}) because no matching device needed update or the current driver ranked higher.";
            }
        }
        else if (restartPending)
        {
            outcome = DriverInstallOutcomeState.RestartPending;
            details = $"Restart required: driver {pkg.Version} installed; reboot Windows to activate (current active: {postTarget?.DriverVersion ?? "Unknown"}).{rollbackNote}";
        }
        else if (activeMatch)
        {
            outcome = DriverInstallOutcomeState.Active;
            details = $"Installed successfully: verified active driver version {postTarget!.DriverVersion} (Provider: {postTarget.DriverProvider}, INF: {postTarget.InfFileName ?? "N/A"}).{rollbackNote}";
        }
        else
        {
            outcome = DriverInstallOutcomeState.Staged;
            details = $"Staged but not activated: package added to Windows Driver Store, but Windows kept active version {postTarget?.DriverVersion ?? "Unknown"} ({postTarget?.DriverProvider ?? "Unknown"}, INF: {postTarget?.InfFileName ?? "N/A"}).{rollbackNote}";
        }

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

/// <summary>
/// Read-only tail inspector for C:\Windows\INF\setupapi.dev.log used to classify
/// Windows ERROR_DRIVER_STORE_ADD_FAILED (0xE0000247) into specific root causes
/// (signature rejection vs missing INF-referenced file vs corrupt INF vs general Driver Store error)
/// instead of blindly misreporting every 0xE0000247 failure as a signature error.
/// </summary>
public static class SetupApiLogInspector
{
    public const string DefaultSetupApiLogPath = @"C:\Windows\INF\setupapi.dev.log";
    private const int MaxTailBytes = 256 * 1024;

    public static (DriverInstallOutcomeState Outcome, string Reason) ClassifyDriverStoreFailure(
        string infFileName,
        string? setupApiLogPath = null)
    {
        string path = string.IsNullOrWhiteSpace(setupApiLogPath) ? DefaultSetupApiLogPath : setupApiLogPath;
        string? relevantText = ReadTailForInf(path, infFileName);
        return ClassifyLogText(relevantText, infFileName);
    }

    public static (DriverInstallOutcomeState Outcome, string Reason) ClassifyLogText(
        string? logText,
        string infFileName)
    {
        if (string.IsNullOrWhiteSpace(logText))
        {
            return (DriverInstallOutcomeState.Failed,
                "Driver Store addition failed (0xE0000247 / ERROR_DRIVER_STORE_ADD_FAILED). Inspect C:\\Windows\\INF\\setupapi.dev.log for Windows PnP details.");
        }

        // Check signature-specific SetupAPI/Trust error codes first
        if (logText.Contains("0xe0000242", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("0xe0000244", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("0x800b0100", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("0x800b0109", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("0x80096004", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("TRUST_E_", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("signature is invalid", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("hash for the file is not present", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("third-party INF does not contain digital signature", StringComparison.OrdinalIgnoreCase))
        {
            return (DriverInstallOutcomeState.SignatureVerificationFailed,
                $"Signature verification failed (0xE0000247 confirmed by SetupAPI log for {infFileName}): Windows rejected the driver catalog or digital signature.");
        }

        // Check missing file / dependency errors
        if (logText.Contains("0x00000002", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("ERROR_FILE_NOT_FOUND", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("cannot find the file specified", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("Failed to copy file", StringComparison.OrdinalIgnoreCase))
        {
            return (DriverInstallOutcomeState.Failed,
                $"Driver Store addition failed (0xE0000247 for {infFileName}): one or more files referenced by the INF were missing from the staged package.");
        }

        // Check INF syntax / format errors
        if (logText.Contains("0xe0000100", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("0xe0000101", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("ERROR_WRONG_INF_STYLE", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("INF syntax", StringComparison.OrdinalIgnoreCase))
        {
            return (DriverInstallOutcomeState.Failed,
                $"Driver Store addition failed (0xE0000247 for {infFileName}): invalid or unsupported INF syntax.");
        }

        return (DriverInstallOutcomeState.Failed,
            $"Driver Store addition failed (0xE0000247 / ERROR_DRIVER_STORE_ADD_FAILED for {infFileName}). Inspect C:\\Windows\\INF\\setupapi.dev.log for Windows PnP details.");
    }

    private static string? ReadTailForInf(string logPath, string infFileName)
    {
        try
        {
            if (!File.Exists(logPath)) return null;
            using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            long start = Math.Max(0, fs.Length - MaxTailBytes);
            fs.Position = start;
            using var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            string tail = sr.ReadToEnd();
            if (string.IsNullOrWhiteSpace(infFileName))
                return tail;

            int idx = tail.LastIndexOf(infFileName, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                return null; // Don't misattribute an unrelated earlier INF's error!

            int sectionStart = Math.Max(0, idx - 2048);
            int sectionEnd = Math.Min(tail.Length, idx + 8192);
            return tail[sectionStart..sectionEnd];
        }
        catch
        {
            return null;
        }
    }
}
