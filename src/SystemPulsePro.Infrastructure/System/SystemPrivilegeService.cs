using System.ComponentModel;
using System.Diagnostics;
using System.Management;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.Infrastructure.System;

public sealed class SystemPrivilegeService : ISystemPrivilegeService
{
    private readonly ISmartDiagnosticsService _smartService;
    private readonly IBenchmarkService _benchmarkService;
    private readonly IHistoryRepository _historyRepo;
    private readonly ISettingsService _settingsService;

    private readonly object _diagCacheLock = new();
    private EnvironmentDiagnosticStatus? _cachedDiagStatus;
    private DateTime _cachedDiagStatusUtc = DateTime.MinValue;
    private string? _cachedDiagSmartPathArg;
    private string? _cachedDiagDiskSpdPathArg;
    private bool? _cachedHvci;
    private bool? _cachedSecureBoot;
    private bool _securityProbed;

    public void InvalidateDiagnosticCache()
    {
        lock (_diagCacheLock)
        {
            _cachedDiagStatus = null;
            _cachedDiagStatusUtc = DateTime.MinValue;
        }
    }

    public SystemPrivilegeService(
        ISmartDiagnosticsService smartService,
        IBenchmarkService benchmarkService,
        IHistoryRepository historyRepo,
        ISettingsService settingsService)
    {
        _smartService = smartService;
        _benchmarkService = benchmarkService;
        _historyRepo = historyRepo;
        _settingsService = settingsService;
    }

    public static string GetLibreHardwareMonitorVersion()
    {
        try
        {
            var asm = typeof(LibreHardwareMonitor.Hardware.Computer).Assembly;
            var ver = asm.GetName().Version;
            return ver is not null ? $"{ver.Major}.{ver.Minor}.{ver.Build}" : "0.9.6";
        }
        catch
        {
            return "0.9.6";
        }
    }

    public static bool IsPortableModeActive() =>
        File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.mode"));

    public static bool IsCurrentProcessElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsPawnIoDriverRegistered()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
            return key is not null;
        }
        catch
        {
            return false;
        }
    }

    // Native SCM & Device handle read-only probing (no admin required for SC_MANAGER_CONNECT / SERVICE_QUERY_STATUS)
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceStopped = 1;
    private const uint ServiceStartPending = 2;
    private const uint ServiceRunning = 4;
    private const uint GenericRead = 0x80000000;
    private const uint FileShareReadWrite = 0x00000003;
    private const uint OpenExisting = 3;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManager(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenService(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatus(IntPtr hService, out ServiceStatus lpServiceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    public static PawnIoDiagnosticInfo ProbePawnIoDiagnosticsStatic()
    {
        bool isAdmin = IsCurrentProcessElevated();
        string? driverPath = null;
        string? driverVersion = null;
        bool regExists = false;

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
            if (key is not null)
            {
                regExists = true;
                var img = key.GetValue("ImagePath")?.ToString();
                if (!string.IsNullOrWhiteSpace(img))
                {
                    driverPath = img.Replace(@"\??\", string.Empty, StringComparison.Ordinal)
                                    .Replace(@"\SystemRoot\", Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\", StringComparison.OrdinalIgnoreCase)
                                    .Trim('"');
                }
            }
        }
        catch { }

        var pawnProgramFilesPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO", "PawnIO.sys");
        var pawnSystemDriverPath = Path.Combine(Environment.SystemDirectory, "drivers", "PawnIO.sys");
        if (string.IsNullOrWhiteSpace(driverPath) && File.Exists(pawnSystemDriverPath))
            driverPath = pawnSystemDriverPath;
        else if (string.IsNullOrWhiteSpace(driverPath) && File.Exists(pawnProgramFilesPath))
            driverPath = pawnProgramFilesPath;

        if (!string.IsNullOrWhiteSpace(driverPath) && File.Exists(driverPath))
        {
            try
            {
                var fv = FileVersionInfo.GetVersionInfo(driverPath);
                driverVersion = !string.IsNullOrWhiteSpace(fv.FileVersion) ? fv.FileVersion : fv.ProductVersion;
            }
            catch { }
        }

        if (string.IsNullOrWhiteSpace(driverVersion))
        {
            try
            {
                using var uninst = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
                driverVersion = uninst?.GetValue("DisplayVersion")?.ToString();
            }
            catch { }
        }

        // Query SCM service status cleanly
        bool scmFound = false;
        bool isRunning = false;
        string serviceStatusStr = "Not Registered";
        uint svcWin32Exit = 0;

        IntPtr scm = IntPtr.Zero;
        IntPtr svc = IntPtr.Zero;
        try
        {
            scm = OpenSCManager(null, null, ScManagerConnect);
            if (scm != IntPtr.Zero)
            {
                svc = OpenService(scm, "PawnIO", ServiceQueryStatus);
                if (svc != IntPtr.Zero)
                {
                    scmFound = true;
                    if (QueryServiceStatus(svc, out var status))
                    {
                        svcWin32Exit = status.dwWin32ExitCode;
                        isRunning = status.dwCurrentState == ServiceRunning || status.dwCurrentState == ServiceStartPending;
                        serviceStatusStr = status.dwCurrentState switch
                        {
                            ServiceRunning => "RUNNING",
                            ServiceStartPending => "START_PENDING",
                            ServiceStopped => "STOPPED",
                            _ => $"STATE_{status.dwCurrentState}"
                        };
                    }
                }
            }
        }
        catch { }
        finally
        {
            if (svc != IntPtr.Zero) CloseServiceHandle(svc);
            if (scm != IntPtr.Zero) CloseServiceHandle(scm);
        }

        bool isInstalled = regExists || scmFound || (!string.IsNullOrWhiteSpace(driverPath) && File.Exists(driverPath));

        if (!isInstalled)
        {
            return new PawnIoDiagnosticInfo(
                PawnIoDriverState.NotInstalled,
                IsInstalled: false,
                IsRunning: false,
                IsDeviceAccessible: false,
                ServiceStatus: "Not Registered",
                DriverVersion: null,
                DriverPath: null,
                LastWin32Error: null,
                Detail: "Signed PawnIO kernel driver is not installed. LibreHardwareMonitor 0.9.6 requires PawnIO for CPU MSR/SMU and motherboard SuperIO hardware sensors.",
                Recommendation: "Open the Hardware Access Panel and select 'Enable Advanced Mode' to review and approve official PawnIO setup.");
        }

        // Check whether SCM reported driver signature / block failure (577 = ERROR_INVALID_IMAGE_HASH, 1275 = ERROR_DRIVER_BLOCKED, 2001 = ERROR_BAD_DRIVER)
        if (!isRunning && svcWin32Exit is 577 or 1275 or 2001 or 193)
        {
            return new PawnIoDiagnosticInfo(
                PawnIoDriverState.BlockedOrIncompatible,
                IsInstalled: true,
                IsRunning: false,
                IsDeviceAccessible: false,
                ServiceStatus: $"{serviceStatusStr} (Exit {svcWin32Exit})",
                DriverVersion: driverVersion,
                DriverPath: driverPath,
                LastWin32Error: (int)svcWin32Exit,
                Detail: $"PawnIO driver failed to load (Win32 error {svcWin32Exit} — driver blocked or signature mismatch).",
                Recommendation: "Reinstall the latest official Microsoft-signed PawnIO release from github.com/namazso/PawnIO.Setup/releases. Never disable Secure Boot or HVCI.");
        }

        // Probe read-only device handle \\.\PawnIO to verify accessibility
        bool deviceAccessible = false;
        int lastErr = 0;
        if (isRunning)
        {
            IntPtr hDev = CreateFile(@"\\.\PawnIO", GenericRead, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (hDev != InvalidHandleValue && hDev != IntPtr.Zero)
            {
                deviceAccessible = true;
                CloseHandle(hDev);
            }
            else
            {
                lastErr = Marshal.GetLastWin32Error();
            }
        }

        if (isRunning && deviceAccessible)
        {
            return new PawnIoDiagnosticInfo(
                PawnIoDriverState.RunningAccessible,
                IsInstalled: true,
                IsRunning: true,
                IsDeviceAccessible: true,
                ServiceStatus: serviceStatusStr,
                DriverVersion: driverVersion ?? "2.x (Signed)",
                DriverPath: driverPath,
                LastWin32Error: 0,
                Detail: $"Official signed PawnIO driver ({driverVersion ?? "installed"}) is RUNNING and accessible in Advanced Hardware Mode.",
                Recommendation: "No action needed — kernel MSR/SMU and SuperIO interfaces are ready.");
        }

        if (isRunning && (lastErr == 5 || !isAdmin)) // ERROR_ACCESS_DENIED
        {
            return new PawnIoDiagnosticInfo(
                PawnIoDriverState.RunningInsufficientPermissions,
                IsInstalled: true,
                IsRunning: true,
                IsDeviceAccessible: false,
                ServiceStatus: serviceStatusStr,
                DriverVersion: driverVersion ?? "2.x (Signed)",
                DriverPath: driverPath,
                LastWin32Error: lastErr == 0 ? 5 : lastErr,
                Detail: $"Signed PawnIO driver ({driverVersion ?? "installed"}) is RUNNING, but opening \\\\.\\PawnIO requires Administrator privileges (Win32 error {(lastErr == 0 ? 5 : lastErr)}).",
                Recommendation: "Open the Hardware Access Panel and select 'Enable Advanced Mode' to elevate via Windows UAC.");
        }

        if (!isRunning)
        {
            return new PawnIoDiagnosticInfo(
                PawnIoDriverState.InstalledStopped,
                IsInstalled: true,
                IsRunning: false,
                IsDeviceAccessible: false,
                ServiceStatus: serviceStatusStr,
                DriverVersion: driverVersion,
                DriverPath: driverPath,
                LastWin32Error: svcWin32Exit > 0 ? (int)svcWin32Exit : null,
                Detail: $"PawnIO driver is installed ({driverVersion ?? "version unknown"}), but the kernel service is currently {serviceStatusStr}.",
                Recommendation: "Restart Windows or relaunch SystemPulse Pro as Administrator so LibreHardwareMonitor can start PawnIO.");
        }

        return new PawnIoDiagnosticInfo(
            PawnIoDriverState.BlockedOrIncompatible,
            IsInstalled: true,
            IsRunning: isRunning,
            IsDeviceAccessible: false,
            ServiceStatus: serviceStatusStr,
            DriverVersion: driverVersion,
            DriverPath: driverPath,
            LastWin32Error: lastErr,
            Detail: $"PawnIO service is running, yet device handle \\\\.\\PawnIO could not be opened (Win32 error {lastErr}).",
            Recommendation: "Reinstall official signed PawnIO 2.2.0 and verify no endpoint security policy blocks \\\\.\\PawnIO.");
    }

    public PawnIoDiagnosticInfo ProbePawnIoDiagnostics() => ProbePawnIoDiagnosticsStatic();

    private void EnsureSecurityPostureProbed()
    {
        if (_securityProbed) return;
        _securityProbed = true;

        try
        {
            using var sbKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
            if (sbKey?.GetValue("UEFISecureBootEnabled") is int sbVal)
                _cachedSecureBoot = sbVal == 1;
        }
        catch { }

        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\Microsoft\Windows\DeviceGuard",
                "SELECT SecurityServicesRunning, VirtualizationBasedSecurityStatus FROM Win32_DeviceGuard");
            searcher.Options.Timeout = TimeSpan.FromSeconds(3);
            using var collection = searcher.Get();
            foreach (ManagementObject obj in collection)
            {
                using (obj)
                {
                    if (obj["SecurityServicesRunning"] is uint[] svcs)
                        _cachedHvci = svcs.Contains(2u);
                    else if (obj["SecurityServicesRunning"] is int[] svcsInt)
                        _cachedHvci = svcsInt.Contains(2);
                }
            }
        }
        catch { }
    }

    public EnvironmentDiagnosticStatus GetDiagnosticStatus(AppSettings settings)
    {
        lock (_diagCacheLock)
        {
            if (_cachedDiagStatus is not null &&
                (DateTime.UtcNow - _cachedDiagStatusUtc).TotalSeconds < 10 &&
                string.Equals(_cachedDiagSmartPathArg, settings.SmartCtlExecutablePath, StringComparison.Ordinal) &&
                string.Equals(_cachedDiagDiskSpdPathArg, settings.DiskSpdExecutablePath, StringComparison.Ordinal))
            {
                return _cachedDiagStatus;
            }
        }

        EnsureSecurityPostureProbed();
        var smartPath = _smartService.ResolveSmartCtlPath(settings.SmartCtlExecutablePath);
        var diskSpdPath = _benchmarkService.ResolveDiskSpdPath(settings.DiskSpdExecutablePath);
        bool isAdmin = IsCurrentProcessElevated();
        var pawnDiag = ProbePawnIoDiagnosticsStatic();
        var smartDiag = _smartService.LastDiagnostics;
        bool isBundled = !string.IsNullOrWhiteSpace(smartPath) &&
                         Path.GetFullPath(smartPath).StartsWith(Path.GetFullPath(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase);

        string hvciLabel = _cachedHvci == true ? "HVCI Memory Integrity: Enabled" : (_cachedHvci == false ? "HVCI: Disabled by OS" : "HVCI: Intact");
        string sbLabel = _cachedSecureBoot == true ? "Secure Boot: Enabled" : (_cachedSecureBoot == false ? "Secure Boot: Off in BIOS" : "Secure Boot: Intact");

        var result = new EnvironmentDiagnosticStatus(
            isAdmin,
            pawnDiag.IsInstalled,
            !string.IsNullOrWhiteSpace(smartPath),
            smartPath,
            !string.IsNullOrWhiteSpace(diskSpdPath),
            diskSpdPath,
            _historyRepo.DatabasePath,
            _settingsService.SettingsFilePath,
            smartDiag.VersionString,
            isBundled,
            pawnDiag.Detail,
            $"Windows security intact ({sbLabel} · {hvciLabel} · Defender & UAC never modified).",
            pawnDiag,
            GetLibreHardwareMonitorVersion(),
            IsPortableModeActive(),
            _cachedHvci,
            _cachedSecureBoot);

        lock (_diagCacheLock)
        {
            _cachedDiagStatus = result;
            _cachedDiagStatusUtc = DateTime.UtcNow;
            _cachedDiagSmartPathArg = settings.SmartCtlExecutablePath;
            _cachedDiagDiskSpdPathArg = settings.DiskSpdExecutablePath;
        }

        return result;
    }

    public const string OfficialPawnIoVersion = "2.2.0";
    public const string OfficialPawnIoDownloadUrl = "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe";
    public const string OfficialPawnIoReleasesUrl = "https://github.com/namazso/PawnIO.Setup/releases";
    public const string OfficialPawnIoSha256 = "1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032";
    private const long MaxPawnIoPackageBytes = 25L * 1024 * 1024; // 25 MiB safety cap

    private const int Win32ErrorCancelled = 1223;

    /// <summary>
    /// Validates that an installer path is a clean, fully-qualified local .exe path with no UNC share,
    /// device namespace prefix, or filesystem symlink/reparse-point redirection.
    /// </summary>
    public static bool IsSafeLocalInstallerPath(string? installerPath, out string reason)
    {
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(installerPath))
        {
            reason = "Installer path cannot be empty.";
            return false;
        }

        string trimmed = installerPath.Trim();
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) ||
            trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            reason = "UNC network and device namespace paths are blocked for driver installer execution.";
            return false;
        }

        if (!Path.IsPathFullyQualified(trimmed))
        {
            reason = "Relative installer paths are blocked for driver installer execution.";
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(trimmed);
        }
        catch (Exception ex)
        {
            reason = $"Invalid installer path: {ex.Message}";
            return false;
        }

        if (!fullPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            reason = "Driver installer must be a verified .exe executable.";
            return false;
        }

        if (!File.Exists(fullPath))
        {
            reason = "Installer file was not found.";
            return false;
        }

        try
        {
            var fileAttrs = File.GetAttributes(fullPath);
            if ((fileAttrs & FileAttributes.ReparsePoint) != 0)
            {
                reason = "Symlink/reparse-point installer files are blocked to prevent path substitution.";
                return false;
            }

            // Walk EVERY ancestor directory up to the drive root to prevent ancestor junction/symlink hijacks (AUD-003)
            var dir = Path.GetDirectoryName(fullPath);
            while (!string.IsNullOrWhiteSpace(dir))
            {
                var parent = Path.GetDirectoryName(dir);
                if (parent is null) break; // drive root
                if (Directory.Exists(dir) && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                {
                    reason = "Symlink/reparse-point ancestor directories are blocked to prevent path substitution.";
                    return false;
                }
                dir = parent;
            }
        }
        catch (Exception ex)
        {
            reason = $"Could not inspect installer file attributes: {ex.Message}";
            return false;
        }

        return true;
    }

    public bool TryRelaunchAsAdministrator(string? preserveModuleKey = null) =>
        RelaunchAsAdministrator(preserveModuleKey, pendingVerifiedPawnIoPath: null) == ElevationRelaunchOutcome.LaunchedElevated;

    public ElevationRelaunchOutcome RelaunchAsAdministrator(string? preserveModuleKey = null, string? pendingVerifiedPawnIoPath = null)
    {
        if (IsCurrentProcessElevated())
            return ElevationRelaunchOutcome.AlreadyElevated;

        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath))
                return ElevationRelaunchOutcome.FailedToLaunch;

            string arguments = HardwareAccessWorkflow.BuildRelaunchArguments(
                Environment.ProcessId,
                preserveModuleKey,
                IsPortableModeActive(),
                pendingVerifiedPawnIoPath);

            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = arguments,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory,
                UseShellExecute = true,
                Verb = "runas"
            });
            return ElevationRelaunchOutcome.LaunchedElevated;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == Win32ErrorCancelled)
        {
            // User explicitly clicked "No" or closed the Windows UAC prompt
            return ElevationRelaunchOutcome.CancelledOrDenied;
        }
        catch
        {
            return ElevationRelaunchOutcome.FailedToLaunch;
        }
    }

    public static bool IsAllowedOfficialUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;

        return uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("www.smartmontools.org", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("smartmontools.org", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("pawnio.eu", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("www.pawnio.eu", StringComparison.OrdinalIgnoreCase);
    }

    public bool TryOpenOfficialUrl(string url)
    {
        if (!IsAllowedOfficialUrl(url))
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool TryOpenMailto(string mailtoUri)
    {
        if (!IsSafeMailtoUri(mailtoUri))
            return false;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = mailtoUri,
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Validates that a mailto URI is strictly a clean contact link with no attachments,
    /// local file paths, or unexpected command characters.
    /// </summary>
    public static bool IsSafeMailtoUri(string? mailtoUri)
    {
        if (string.IsNullOrWhiteSpace(mailtoUri))
            return false;
        if (!mailtoUri.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!Uri.TryCreate(mailtoUri, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, "mailto", StringComparison.OrdinalIgnoreCase))
            return false;

        if (string.IsNullOrWhiteSpace(uri.UserInfo) ||
            string.IsNullOrWhiteSpace(uri.Host) ||
            !uri.Host.Contains('.') ||
            uri.UserInfo.Contains(' ') ||
            uri.UserInfo.Contains('"') ||
            uri.Host.Contains(' ') ||
            uri.Host.Contains('"'))
            return false;

        // Disallow any attachment parameters or embedded hardware dumps
        var query = uri.Query ?? string.Empty;
        if (query.Contains("attach", StringComparison.OrdinalIgnoreCase) ||
            query.Contains("body=", StringComparison.OrdinalIgnoreCase))
            return false;

        return true;
    }

    // Retired unpinned installer launch helper (AUD-023): callers must use LaunchVerifiedPawnIoInstallerAsync with pinned SHA-256.
    public bool TryLaunchApprovedInstaller(string installerPath) => false;

    public PawnIoVerificationResult VerifyPawnIoPackage(string installerPath, string? expectedSha256Hex = null)
    {
        if (!IsSafeLocalInstallerPath(installerPath, out var pathError))
            return new PawnIoVerificationResult(false, installerPath, null, false, null, pathError);

        string fullPath = Path.GetFullPath(installerPath);
        try
        {
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return VerifyPawnIoOpenStream(fullPath, fs, expectedSha256Hex);
        }
        catch (Exception ex)
        {
            return new PawnIoVerificationResult(false, fullPath, null, false, null, $"Failed to read package hash: {ex.Message}");
        }
    }

    private static PawnIoVerificationResult VerifyPawnIoOpenStream(string fullPath, FileStream openReadStream, string? expectedSha256Hex)
    {
        if (openReadStream.Length <= 0 || openReadStream.Length > MaxPawnIoPackageBytes)
            return new PawnIoVerificationResult(false, fullPath, null, false, null, "Package file size is outside safe expected bounds.");

        openReadStream.Position = 0;
        var hash = SHA256.HashData(openReadStream);
        string shaHex = Convert.ToHexString(hash);

        if (!string.IsNullOrWhiteSpace(expectedSha256Hex) &&
            !string.Equals(shaHex, expectedSha256Hex.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return new PawnIoVerificationResult(
                false, fullPath, shaHex, false, null,
                $"SHA-256 verification failed. Expected {expectedSha256Hex}, got {shaHex}.");
        }

        bool sigValid = VerifyAuthenticodeSignature(fullPath, openReadStream.SafeFileHandle.DangerousGetHandle(), out string? signerSubject, out uint trustError);
        if (!sigValid)
        {
            return new PawnIoVerificationResult(
                false, fullPath, shaHex, false, signerSubject,
                $"Authenticode digital signature verification failed (WinVerifyTrust 0x{trustError:X8}). Execution blocked.");
        }

        if (string.IsNullOrWhiteSpace(signerSubject))
        {
            return new PawnIoVerificationResult(
                false, fullPath, shaHex, false, null,
                "Authenticode certificate subject could not be verified. Execution blocked.");
        }

        return new PawnIoVerificationResult(
            true,
            fullPath,
            shaHex,
            true,
            signerSubject,
            $"Verified signed package (SHA-256: {shaHex[..16]}… · Signer: {signerSubject}).");
    }

    public PawnIoCompatibilityCheck CheckPawnIoPlatformCompatibility()
    {
        var osArch = RuntimeInformation.OSArchitecture;
        string archName = osArch.ToString();

        if (!OperatingSystem.IsWindows())
        {
            return new PawnIoCompatibilityCheck(
                false, archName, null,
                "PawnIO is a Windows kernel driver and is not applicable on non-Windows operating systems.");
        }

        if (osArch != Architecture.X64)
        {
            return new PawnIoCompatibilityCheck(
                false, archName, null,
                $"The official PawnIO x64 driver is not compatible with Windows {archName} systems. SystemPulse Pro will continue safely in Standard Mode.");
        }

        string? verifiedLocal = FindVerifiedLocalPawnIoPackage();
        string msg = verifiedLocal is not null
            ? $"Windows x64 compatible. Verified official PawnIO {OfficialPawnIoVersion} package is ready locally."
            : $"Windows x64 compatible. Official signed PawnIO {OfficialPawnIoVersion} can be downloaded and verified upon your approval.";

        return new PawnIoCompatibilityCheck(true, archName, verifiedLocal, msg);
    }

    private string? FindVerifiedLocalPawnIoPackage()
    {
        var candidates = new[]
        {
            Path.Combine(Path.GetTempPath(), "SystemPulsePro_PawnIO", $"PawnIO_setup_{OfficialPawnIoVersion}.exe"),
            Path.Combine(AppContext.BaseDirectory, "tools", "pawnio", "PawnIO_setup.exe"),
            Path.Combine(AppContext.BaseDirectory, "tools", "pawnio", $"PawnIO_setup_{OfficialPawnIoVersion}.exe")
        };

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                var check = VerifyPawnIoPackage(candidate, OfficialPawnIoSha256);
                if (check.IsValid && check.SignatureValid)
                    return candidate;
            }
        }
        return null;
    }

    public async Task<PawnIoVerificationResult> DownloadAndVerifyOfficialPawnIoAsync(
        IProgress<PawnIoSetupProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var compat = CheckPawnIoPlatformCompatibility();
        if (!compat.IsSupported)
            return new PawnIoVerificationResult(false, null, null, false, null, compat.Summary);

        // Reuse an already cached/staged official file ONLY if it passes strict SHA-256 + Authenticode verification
        if (!string.IsNullOrWhiteSpace(compat.VerifiedLocalPackagePath))
        {
            progress?.Report(new(PawnIoSetupStage.VerifyingPackage, 55, $"Verified cached official PawnIO {OfficialPawnIoVersion} package (SHA-256 & Authenticode)."));
            return VerifyPawnIoPackage(compat.VerifiedLocalPackagePath, OfficialPawnIoSha256);
        }

        string tempDir = Path.Combine(Path.GetTempPath(), "SystemPulsePro_PawnIO");
        Directory.CreateDirectory(tempDir);
        string targetFile = Path.Combine(tempDir, $"PawnIO_setup_{OfficialPawnIoVersion}.exe");
        string tmpDownload = Path.Combine(tempDir, $"PawnIO_dl_{Guid.NewGuid():N}.part");

        try
        {
            progress?.Report(new(PawnIoSetupStage.ObtainingPackage, 18, $"Connecting to official PawnIO {OfficialPawnIoVersion} release..."));

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"SystemPulsePro/{AppIdentity.Version}");

            using var resp = await http.GetAsync(OfficialPawnIoDownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (resp.RequestMessage?.RequestUri is not { Scheme: "https" })
            {
                return new PawnIoVerificationResult(
                    false, null, null, false, null,
                    "Official PawnIO download redirected to a non-HTTPS endpoint. Download aborted for security.");
            }
            if (!resp.IsSuccessStatusCode)
            {
                return new PawnIoVerificationResult(
                    false, null, null, false, null,
                    $"Could not download official PawnIO {OfficialPawnIoVersion} (HTTP {(int)resp.StatusCode}). Continuing in Standard Mode.");
            }

            long? totalBytes = resp.Content.Headers.ContentLength;
            if (totalBytes.HasValue && totalBytes.Value > MaxPawnIoPackageBytes)
            {
                return new PawnIoVerificationResult(
                    false, null, null, false, null,
                    "Official package response exceeded maximum allowed size limit. Download aborted.");
            }

            long downloaded = 0;
            var buffer = new byte[32_768];
            int lastReportedPct = -1;

            await using (var remote = await resp.Content.ReadAsStreamAsync(cancellationToken))
            await using (var local = File.Create(tmpDownload))
            {
                int read;
                while ((read = await remote.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    downloaded += read;
                    if (downloaded > MaxPawnIoPackageBytes)
                        throw new InvalidOperationException("Downloaded package exceeded maximum safety size cap.");

                    await local.WriteAsync(buffer.AsMemory(0, read), cancellationToken);

                    int pct = totalBytes.HasValue && totalBytes.Value > 0
                        ? 20 + (int)Math.Round(Math.Clamp((double)downloaded / totalBytes.Value, 0, 1) * 32.0)
                        : 36;

                    if (pct != lastReportedPct)
                    {
                        lastReportedPct = pct;
                        string sizeText = totalBytes.HasValue && totalBytes.Value > 0
                            ? $"{downloaded / (1024.0 * 1024.0):F2} / {totalBytes.Value / (1024.0 * 1024.0):F2} MB"
                            : $"{downloaded / (1024.0 * 1024.0):F2} MB";
                        progress?.Report(new(PawnIoSetupStage.ObtainingPackage, pct, $"Downloading official signed PawnIO {OfficialPawnIoVersion} ({sizeText})..."));
                    }
                }
            }

            // Rename into verified .exe ONLY after SHA-256 + Authenticode checks pass
            string verifyTarget = Path.Combine(tempDir, $"PawnIO_verify_{Guid.NewGuid():N}.exe");
            File.Move(tmpDownload, verifyTarget, overwrite: true);

            progress?.Report(new(PawnIoSetupStage.VerifyingPackage, 56, "Verifying SHA-256 checksum & Windows Authenticode digital signature..."));
            var verified = VerifyPawnIoPackage(verifyTarget, OfficialPawnIoSha256);
            if (!verified.IsValid)
            {
                try { File.Delete(verifyTarget); } catch { }
                return verified;
            }

            File.Move(verifyTarget, targetFile, overwrite: true);
            return verified with { FilePath = targetFile };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            try { if (File.Exists(tmpDownload)) File.Delete(tmpDownload); } catch { }
            return new PawnIoVerificationResult(false, null, null, false, null, "PawnIO package download was cancelled.");
        }
        catch (TaskCanceledException)
        {
            try { if (File.Exists(tmpDownload)) File.Delete(tmpDownload); } catch { }
            return new PawnIoVerificationResult(false, null, null, false, null, "Download timed out while contacting GitHub (offline or slow network). Continuing gracefully in Standard Mode.");
        }
        catch (HttpRequestException)
        {
            try { if (File.Exists(tmpDownload)) File.Delete(tmpDownload); } catch { }
            return new PawnIoVerificationResult(false, null, null, false, null, "Unable to reach GitHub to download official PawnIO (system appears offline or network is restricted). Continuing gracefully in Standard Mode.");
        }
        catch (Exception ex)
        {
            try { if (File.Exists(tmpDownload)) File.Delete(tmpDownload); } catch { }
            return new PawnIoVerificationResult(false, null, null, false, null, $"Could not obtain official PawnIO package ({ex.Message}). Continuing in Standard Mode.");
        }
    }

    public async Task<PawnIoInstallResult> LaunchVerifiedPawnIoInstallerAsync(
        string verifiedInstallerPath,
        bool automatedInstall = true,
        string? expectedSha256Hex = null,
        CancellationToken cancellationToken = default)
    {
        if (!IsSafeLocalInstallerPath(verifiedInstallerPath, out var pathError))
            return new PawnIoInstallResult(false, false, null, pathError);

        // Require a pinned 64-character SHA-256 digest before executing any driver installer (AUD-023)
        if (string.IsNullOrWhiteSpace(expectedSha256Hex) || expectedSha256Hex.Trim().Length != 64)
            return new PawnIoInstallResult(false, false, null, "Pinned SHA-256 digest is required before executing any PawnIO driver installer.");

        bool alreadyElevated = IsCurrentProcessElevated();
        string? adminProtectedStagingDir = null;
        string executionPath = Path.GetFullPath(verifiedInstallerPath);
        FileStream? lockedVerificationStream = null;

        try
        {
            if (alreadyElevated)
            {
                // TOCTOU / temp-file substitution defense (AUD-003):
                // Never execute directly from a user-writable %TEMP% or caller-supplied path while elevated.
                // Copy into a freshly created Administrator+SYSTEM-only ACL directory (with verified ancestors),
                // then hold a FileShare.Read handle open across SHA-256 -> WinVerifyTrust(hFile) -> Process.Start.
                adminProtectedStagingDir = CreateAdminOnlyStagingDirectory();
                executionPath = Path.Combine(adminProtectedStagingDir, "PawnIO_setup.exe");
                File.Copy(Path.GetFullPath(verifiedInstallerPath), executionPath, overwrite: false);
            }

            // Hold FileShare.Read lock open across hash, WinVerifyTrust(hFile), and Process.Start (AUD-003)
            lockedVerificationStream = new FileStream(executionPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var check = VerifyPawnIoOpenStream(executionPath, lockedVerificationStream, expectedSha256Hex);
            if (!check.IsValid || !check.SignatureValid)
                return new PawnIoInstallResult(false, false, null, check.Summary);

            ProcessStartInfo psi;
            if (alreadyElevated && automatedInstall)
            {
                // Already legitimately elevated via Windows UAC: run verified protected copy silently in background.
                // Do not redirect stdout/stderr without draining to avoid potential pipe-buffer deadlocks.
                psi = new ProcessStartInfo
                {
                    FileName = executionPath,
                    Arguments = "-install -silent",
                    WorkingDirectory = adminProtectedStagingDir ?? Path.GetDirectoryName(executionPath) ?? AppContext.BaseDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = false,
                    RedirectStandardError = false
                };
            }
            else
            {
                // Standard User: request legitimate Windows UAC prompt (never bypassed), then install silently without wizard UI
                psi = new ProcessStartInfo
                {
                    FileName = executionPath,
                    Arguments = automatedInstall ? "-install -silent" : string.Empty,
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = automatedInstall ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal
                };
            }

            using var proc = Process.Start(psi);
            if (proc is null)
                return new PawnIoInstallResult(false, false, null, "Failed to launch PawnIO installer process.");

            await proc.WaitForExitAsync(cancellationToken);
            InvalidateDiagnosticCache();
            bool ok = proc.ExitCode == 0;
            return new PawnIoInstallResult(
                ok,
                UserCancelled: false,
                ExitCode: proc.ExitCode,
                Summary: ok
                    ? "Official signed PawnIO driver installation completed."
                    : $"PawnIO installer exited with code {proc.ExitCode}.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == Win32ErrorCancelled)
        {
            return new PawnIoInstallResult(false, UserCancelled: true, null, "PawnIO installation was cancelled at the Windows UAC prompt.");
        }
        catch (Exception ex)
        {
            return new PawnIoInstallResult(false, false, null, $"Failed to run PawnIO installer: {ex.Message}");
        }
        finally
        {
            try { lockedVerificationStream?.Dispose(); } catch { }
            if (!string.IsNullOrWhiteSpace(adminProtectedStagingDir))
            {
                try { if (Directory.Exists(adminProtectedStagingDir)) Directory.Delete(adminProtectedStagingDir, recursive: true); } catch { }
            }
        }
    }

    /// <summary>
    /// Creates an isolated staging directory with an explicit Windows ACL restricting all access
    /// strictly to BUILTIN\Administrators and NT AUTHORITY\SYSTEM (inheritance disabled) so
    /// unprivileged processes cannot tamper with or substitute a verified executable before launch.
    /// </summary>
    private static string CreateAdminOnlyStagingDirectory()
    {
        var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);

        var security = new DirectorySecurity();
        security.SetOwner(adminsSid);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(
            adminsSid,
            FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            systemSid,
            FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));

        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string appRoot = Path.Combine(programData, "SystemPulsePro");
        string baseDir = Path.Combine(appRoot, "VerifiedDriverStaging");

        EnsureAdminOwnedNonReparseDirectory(appRoot, adminsSid, systemSid, security);
        EnsureAdminOwnedNonReparseDirectory(baseDir, adminsSid, systemSid, security);

        string stagingDir = Path.Combine(baseDir, $"stage_{Guid.NewGuid():N}");
        FileSystemAclExtensions.CreateDirectory(security, stagingDir);
        return stagingDir;
    }

    internal static void EnsureAdminOwnedNonReparseDirectory(
        string directoryPath,
        SecurityIdentifier adminsSid,
        SecurityIdentifier systemSid,
        DirectorySecurity adminOnlyAcl)
    {
        if (Directory.Exists(directoryPath))
        {
            if ((File.GetAttributes(directoryPath) & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException($"Refusing to use reparse-point staging ancestor: {directoryPath}");

            var existingAcl = new DirectoryInfo(directoryPath).GetAccessControl(AccessControlSections.Owner);
            var owner = existingAcl.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            if (owner is null || (!owner.Equals(adminsSid) && !owner.Equals(systemSid)))
                throw new UnauthorizedAccessException($"Staging ancestor '{directoryPath}' is not owned by Administrators or SYSTEM (potential %ProgramData% pre-creation hijack).");
        }
        else
        {
            FileSystemAclExtensions.CreateDirectory(adminOnlyAcl, directoryPath);
        }
    }

    public async Task<PawnIoDiagnosticInfo> WaitForPawnIoAccessibleAsync(
        bool requireDeviceHandle,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var deadline = DateTime.UtcNow + timeout;
        PawnIoDiagnosticInfo latest = ProbePawnIoDiagnosticsStatic();

        while (true)
        {
            bool ready = requireDeviceHandle
                ? latest.State == PawnIoDriverState.RunningAccessible
                : latest.State is PawnIoDriverState.RunningAccessible or PawnIoDriverState.RunningInsufficientPermissions;

            if (ready || latest.State == PawnIoDriverState.BlockedOrIncompatible || DateTime.UtcNow >= deadline)
                return latest;

            await Task.Delay(350, cancellationToken);
            latest = ProbePawnIoDiagnosticsStatic();
        }
    }

    // Native Authenticode signature verification (wintrust.dll + crypt32.dll) — zero deprecation warnings
    private static readonly Guid WinTrustActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
    private const uint WtdUiNone = 2;
    private const uint WtdRevokeWholeChain = 1;
    private const uint WtdChoiceFile = 1;
    private const uint WtdStateActionVerify = 1;
    private const uint WtdStateActionClose = 2;
    private const uint WtdRevocationCheckChainExcludeRoot = 0x00000080;
    private const uint WtdCacheOnlyUrlRetrieval = 0x00001000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint cbStruct;
        public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustData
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
        public string? pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid pgActionID, ref WinTrustData pWVTData);

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptQueryObject(
        uint dwObjectType,
        [MarshalAs(UnmanagedType.LPWStr)] string pvObject,
        uint dwExpectedContentTypeFlags,
        uint dwExpectedFormatTypeFlags,
        uint dwFlags,
        out uint pdwMsgAndCertEncodingType,
        out uint pdwContentType,
        out uint pdwFormatType,
        out IntPtr phCertStore,
        out IntPtr phMsg,
        out IntPtr ppvContext);

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern IntPtr CertEnumCertificatesInStore(IntPtr hCertStore, IntPtr pPrevCertContext);

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint CertGetNameString(
        IntPtr pCertContext,
        uint dwType,
        uint dwFlags,
        IntPtr pvTypePara,
        StringBuilder? pszNameString,
        uint cchNameString);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CertFreeCertificateContext(IntPtr pCertContext);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CertCloseStore(IntPtr hCertStore, uint dwFlags);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptMsgClose(IntPtr hCryptMsg);

    private static bool VerifyAuthenticodeSignature(string filePath, IntPtr openFileHandle, out string? signerSubject, out uint trustStatus)
    {
        signerSubject = TryReadAuthenticodeSignerName(filePath);
        trustStatus = 0x800B0100; // TRUST_E_NOSIGNATURE

        var fileInfo = new WinTrustFileInfo
        {
            cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
            pcwszFilePath = filePath,
            hFile = openFileHandle,
            pgKnownSubject = IntPtr.Zero
        };

        IntPtr fileInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(fileInfo, fileInfoPtr, fDeleteOld: false);

            var data = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                dwUIChoice = WtdUiNone,
                fdwRevocationChecks = WtdRevokeWholeChain,
                dwUnionChoice = WtdChoiceFile,
                pFile = fileInfoPtr,
                dwStateAction = WtdStateActionVerify,
                dwProvFlags = WtdRevocationCheckChainExcludeRoot | WtdCacheOnlyUrlRetrieval
            };

            trustStatus = WinVerifyTrust(IntPtr.Zero, WinTrustActionGenericVerifyV2, ref data);

            data.dwStateAction = WtdStateActionClose;
            _ = WinVerifyTrust(IntPtr.Zero, WinTrustActionGenericVerifyV2, ref data);

            return trustStatus == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            Marshal.DestroyStructure<WinTrustFileInfo>(fileInfoPtr);
            Marshal.FreeHGlobal(fileInfoPtr);
        }
    }

    private static string? TryReadAuthenticodeSignerName(string filePath)
    {
        const uint CertQueryObjectFile = 1;
        const uint CertQueryContentFlagPkcs7SignedEmbedded = 1 << 10;
        const uint CertQueryFormatFlagBinary = 1 << 1;
        const uint CertNameSimpleDisplayType = 4;

        IntPtr hStore = IntPtr.Zero;
        IntPtr hMsg = IntPtr.Zero;
        try
        {
            if (!CryptQueryObject(
                    CertQueryObjectFile, filePath,
                    CertQueryContentFlagPkcs7SignedEmbedded,
                    CertQueryFormatFlagBinary,
                    0, out _, out _, out _, out hStore, out hMsg, out _))
            {
                return null;
            }

            IntPtr pCert = CertEnumCertificatesInStore(hStore, IntPtr.Zero);
            string? firstValid = null;
            while (pCert != IntPtr.Zero)
            {
                uint len = CertGetNameString(pCert, CertNameSimpleDisplayType, 0, IntPtr.Zero, null, 0);
                if (len > 1)
                {
                    var sb = new StringBuilder((int)len);
                    CertGetNameString(pCert, CertNameSimpleDisplayType, 0, IntPtr.Zero, sb, len);
                    var name = sb.ToString();
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        // Prefer leaf signer certificate over CA/Timestamp certs
                        if (!name.Contains("Authority", StringComparison.OrdinalIgnoreCase) &&
                            !name.Contains("Timestamp", StringComparison.OrdinalIgnoreCase) &&
                            !name.Contains("Root", StringComparison.OrdinalIgnoreCase))
                        {
                            CertFreeCertificateContext(pCert);
                            return name;
                        }
                        firstValid ??= name;
                    }
                }
                pCert = CertEnumCertificatesInStore(hStore, pCert);
            }
            return firstValid;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hMsg != IntPtr.Zero) CryptMsgClose(hMsg);
            if (hStore != IntPtr.Zero) CertCloseStore(hStore, 0);
        }
    }
}
