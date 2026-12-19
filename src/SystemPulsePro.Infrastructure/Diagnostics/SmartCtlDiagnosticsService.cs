using System.Diagnostics;
using System.Management;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Parsers;
using SystemPulsePro.Core.Services;
using SystemPulsePro.Infrastructure.Hardware;

namespace SystemPulsePro.Infrastructure.Diagnostics;

public sealed class SmartCtlDiagnosticsService : ISmartDiagnosticsService
{
    private readonly DiskPartitionService _partitionService;
    private readonly CrystalDiskStorageProbeService _crystalProbe;
    private readonly object _scanCacheLock = new();
    private List<SmartCtlScannedDevice>? _cachedScannedDevices;
    private DateTime _cachedScanUtc = DateTime.MinValue;
    private string? _cachedScanSmartCtlPath;
    private string? _cachedSmartCtlVersion;
    private volatile SmartCtlProbeDiagnostics _lastDiagnostics = new(
        IsInstalled: false,
        IsBundled: false,
        ResolvedPath: null,
        VersionString: null,
        LastProbeUtc: null,
        ScannedDeviceCount: 0,
        ParsedDriveCount: 0,
        PermissionDenied: false,
        StandbySkippedCount: 0,
        LastStatusSummary: "Not yet probed",
        DiagnosticMessages: []);

    public SmartCtlProbeDiagnostics LastDiagnostics => _lastDiagnostics;

    public SmartCtlDiagnosticsService(
        DiskPartitionService? partitionService = null,
        CrystalDiskStorageProbeService? crystalProbe = null)
    {
        _partitionService = partitionService ?? new DiskPartitionService();
        _crystalProbe = crystalProbe ?? new CrystalDiskStorageProbeService();
    }

    // Pinned SHA-256 of the bundled upstream smartmontools 7.4 smartctl.exe binary (AUD-006)
    public const string BundledSmartCtlExpectedSha256Hex = "B5DB94E5082C042BE44994B7A4FA8F7B5C8E713B2AB1C9A560D8F7A7995EA27D";

    public static string BundledSmartCtlExpectedPath =>
        Path.Combine(AppContext.BaseDirectory, "tools", "smartmontools", "smartctl.exe");

    public string? ResolveSmartCtlPath(string? configuredPath)
    {
        bool elevated = IsCurrentProcessElevated();

        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            if (!DiskSpdBenchmarkService.IsSafeTrustedToolExecutable(configuredPath, "smartctl.exe", elevated))
                return null;
            string fullConfigured = Path.GetFullPath(configuredPath.Trim());
            if (IsPathBundled(fullConfigured) && !VerifyFileSha256(fullConfigured, BundledSmartCtlExpectedSha256Hex))
                return null;
            return fullConfigured;
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var candidates = new List<string>
        {
            BundledSmartCtlExpectedPath,
            Path.Combine(AppContext.BaseDirectory, "tools", "smartctl.exe")
        };
        if (!string.IsNullOrWhiteSpace(programFiles))
            candidates.Add(Path.Combine(programFiles, "smartmontools", "bin", "smartctl.exe"));
        if (!string.IsNullOrWhiteSpace(programFilesX86))
            candidates.Add(Path.Combine(programFilesX86, "smartmontools", "bin", "smartctl.exe"));

        // Never probe untrusted %PATH% directories when running elevated (AUD-006)
        if (!elevated)
        {
            var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (var dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                candidates.Add(Path.Combine(dir, "smartctl.exe"));
            }
        }

        foreach (var candidate in candidates)
        {
            if (!DiskSpdBenchmarkService.IsSafeTrustedToolExecutable(candidate, "smartctl.exe", elevated))
                continue;
            string full = Path.GetFullPath(candidate);
            if (IsPathBundled(full) && !VerifyFileSha256(full, BundledSmartCtlExpectedSha256Hex))
                continue;
            return full;
        }

        return null;
    }

    public static bool VerifyFileSha256(string filePath, string expectedSha256Hex)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            string actual = Convert.ToHexString(global::System.Security.Cryptography.SHA256.HashData(fs));
            return string.Equals(actual, expectedSha256Hex, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsCurrentProcessElevated()
    {
        if (!OperatingSystem.IsWindows())
            return false;
        try
        {
            using var identity = global::System.Security.Principal.WindowsIdentity.GetCurrent();
            return new global::System.Security.Principal.WindowsPrincipal(identity)
                .IsInRole(global::System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsPathBundled(string? resolvedPath)
    {
        if (string.IsNullOrWhiteSpace(resolvedPath)) return false;
        try
        {
            var fullResolved = Path.GetFullPath(resolvedPath);
            var fullBase = Path.GetFullPath(AppContext.BaseDirectory);
            return fullResolved.StartsWith(fullBase, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public async Task<SmartCtlDiagnosticTestResult> RunDiagnosticSelfTestAsync(
        string? configuredSmartCtlPath,
        CancellationToken cancellationToken = default)
    {
        var smartCtlPath = ResolveSmartCtlPath(configuredSmartCtlPath);
        if (string.IsNullOrWhiteSpace(smartCtlPath))
        {
            return new SmartCtlDiagnosticTestResult(
                false,
                null,
                null,
                0,
                0,
                false,
                "smartctl.exe not found in bundled tools\\smartmontools\\, configured path, Program Files, or PATH.",
                "Expected bundled path: " + BundledSmartCtlExpectedPath);
        }

        var scanRes = await RunProcessAsync(smartCtlPath, "--scan --json", TimeSpan.FromSeconds(10), cancellationToken);
        var scanMeta = SmartCtlJsonParser.ParseDiagnosticMetadata(scanRes.StdOut);
        var scanned = SmartCtlJsonParser.ParseScanOutput(scanRes.StdOut ?? string.Empty);

        var previewLines = new List<string>
        {
            $"Executable: {smartCtlPath}",
            $"Version: {scanMeta.VersionString ?? "Unknown"}",
            $"Scan Exit Code: {scanRes.ExitCode} · Devices Found: {scanned.Count}"
        };

        int parsedCount = 0;
        bool permDenied = scanMeta.IsPermissionDenied;

        foreach (var dev in scanned)
        {
            var args = string.IsNullOrWhiteSpace(dev.Type) || dev.Type.Equals("auto", StringComparison.OrdinalIgnoreCase)
                ? $"-x --json \"{dev.Name}\""
                : $"-x -d {dev.Type} --json \"{dev.Name}\"";
            var detRes = await RunProcessAsync(smartCtlPath, args, TimeSpan.FromSeconds(12), cancellationToken);
            var detMeta = SmartCtlJsonParser.ParseDiagnosticMetadata(detRes.StdOut);
            if (detMeta.IsPermissionDenied) permDenied = true;

            var parsed = SmartCtlJsonParser.ParseDriveInfo(detRes.StdOut ?? string.Empty, parsedCount, dev.Name);
            if (parsed is not null && !string.Equals(parsed.Model, "Unknown Drive", StringComparison.OrdinalIgnoreCase))
            {
                parsedCount++;
                previewLines.Add(
                    $"  [OK] {dev.Name} ({dev.Protocol}) -> {parsed.Model} | SN: {parsed.SerialNumber} | " +
                    $"Health: {parsed.HealthState} | Temp: {MetricFormatter.FormatTemperature(parsed.TemperatureC)} | " +
                    $"POH: {MetricFormatter.FormatInt(parsed.PowerOnHours, "h")} | Cycles: {MetricFormatter.FormatInt(parsed.PowerCycleCount)} | " +
                    $"Attrs: {parsed.SmartAttributes.Count}");
            }
            else
            {
                var errMsg = detMeta.Messages.Count > 0 ? string.Join("; ", detMeta.Messages) : $"Exit code {detRes.ExitCode}";
                previewLines.Add($"  [FAIL] {dev.Name} ({dev.Protocol}) -> {errMsg}");
            }
        }

        if (scanned.Count == 0 && !string.IsNullOrWhiteSpace(scanRes.StdErr))
            previewLines.Add("stderr: " + scanRes.StdErr.Trim());

        string summary = parsedCount > 0
            ? $"Verified {parsedCount}/{scanned.Count} physical drive(s) via {scanMeta.VersionString ?? "smartctl"}."
            : (permDenied
                ? "smartctl.exe detected, but raw SMART IOCTL access was denied (run as Administrator)."
                : $"smartctl.exe detected ({scanMeta.VersionString ?? "OK"}), but 0 drives returned SMART JSON.");

        return new SmartCtlDiagnosticTestResult(
            parsedCount > 0,
            smartCtlPath,
            scanMeta.VersionString,
            scanned.Count,
            parsedCount,
            permDenied,
            summary,
            string.Join(Environment.NewLine, previewLines));
    }

    public async Task<IReadOnlyList<StorageDriveInfo>> ProbeDrivesAsync(
        string? configuredSmartCtlPath,
        bool avoidWakingIdleHdds = true,
        CancellationToken cancellationToken = default)
    {
        var wmiDrives = await Task.Run(ProbeWindowsStorageDrives, cancellationToken);
        var smartCtlPath = ResolveSmartCtlPath(configuredSmartCtlPath);
        bool isBundled = IsPathBundled(smartCtlPath);

        if (string.IsNullOrWhiteSpace(smartCtlPath))
        {
            var nativeEnriched = EnrichWindowsDrivesWithNativeCrystalProbe(wmiDrives);
            int nativeCount = nativeEnriched.Count(d => d.SmartSource.Contains("Native NVMe", StringComparison.OrdinalIgnoreCase));
            _lastDiagnostics = new SmartCtlProbeDiagnostics(
                false, false, null, null, DateTime.UtcNow, 0, nativeCount, false, 0,
                nativeCount > 0
                    ? $"smartctl.exe not found; queried {nativeCount} NVMe drive(s) via native StorageQuery + Windows Storage API."
                    : "smartctl.exe not found (using Windows WMI Storage fallback).",
                [$"Expected bundled binary at {BundledSmartCtlExpectedPath}"]);
            return nativeEnriched;
        }

        var smartDrives = new List<StorageDriveInfo>();
        var diagMessages = new List<string>();
        string? versionStr = null;
        int scannedCount = 0;
        int standbySkipped = 0;
        bool permDenied = false;

        try
        {
            List<SmartCtlScannedDevice> scanned;
            bool usedCachedScan = false;
            lock (_scanCacheLock)
            {
                if (_cachedScannedDevices is { Count: > 0 } &&
                    string.Equals(_cachedScanSmartCtlPath, smartCtlPath, StringComparison.OrdinalIgnoreCase) &&
                    (DateTime.UtcNow - _cachedScanUtc).TotalMinutes < 10 &&
                    _cachedScannedDevices.Count >= wmiDrives.Count)
                {
                    scanned = new List<SmartCtlScannedDevice>(_cachedScannedDevices);
                    versionStr = _cachedSmartCtlVersion;
                    usedCachedScan = true;
                }
                else
                {
                    scanned = [];
                }
            }

            if (!usedCachedScan)
            {
                var scanRes = await RunProcessAsync(smartCtlPath, "--scan --json", TimeSpan.FromSeconds(10), cancellationToken);
                var scanMeta = SmartCtlJsonParser.ParseDiagnosticMetadata(scanRes.StdOut);
                versionStr = scanMeta.VersionString;
                permDenied |= scanMeta.IsPermissionDenied;
                diagMessages.AddRange(scanMeta.Messages);

                scanned = SmartCtlJsonParser.ParseScanOutput(scanRes.StdOut ?? string.Empty).ToList();
                if (scanned.Count > 0)
                {
                    lock (_scanCacheLock)
                    {
                        _cachedScannedDevices = new List<SmartCtlScannedDevice>(scanned);
                        _cachedScanSmartCtlPath = smartCtlPath;
                        _cachedSmartCtlVersion = versionStr;
                        _cachedScanUtc = DateTime.UtcNow;
                    }
                }
            }
            scannedCount = scanned.Count;

            // If --scan returned empty on Windows despite WMI finding physical disks, probe /dev/pd{idx} directly
            if (scanned.Count == 0 && wmiDrives.Count > 0)
            {
                foreach (var wd in wmiDrives)
                {
                    if (wd.DeviceId.Contains("PhysicalDrive", StringComparison.OrdinalIgnoreCase))
                    {
                        var proto = wd.MediaKind == StorageMediaKind.NvmeSsd ? "NVMe" : "ATA";
                        scanned.Add(new SmartCtlScannedDevice($"/dev/pd{wd.DiskIndex}", "auto", proto));
                    }
                }
            }

            int idx = 0;
            foreach (var dev in scanned)
            {
                cancellationToken.ThrowIfCancellationRequested();
                bool isNvmeDev = dev.Protocol.Equals("NVMe", StringComparison.OrdinalIgnoreCase) ||
                                 dev.Type.Equals("nvme", StringComparison.OrdinalIgnoreCase);
                // Prevent waking idle/standby mechanical HDDs during background SMART polling
                string standbyFlag = (avoidWakingIdleHdds && !isNvmeDev) ? "-n standby " : string.Empty;
                var args = string.IsNullOrWhiteSpace(dev.Type) || dev.Type.Equals("auto", StringComparison.OrdinalIgnoreCase)
                    ? $"{standbyFlag}-x --json \"{dev.Name}\""
                    : $"{standbyFlag}-x -d {dev.Type} --json \"{dev.Name}\"";

                var detailRes = await RunProcessAsync(smartCtlPath, args, TimeSpan.FromSeconds(12), cancellationToken);
                var detMeta = SmartCtlJsonParser.ParseDiagnosticMetadata(detailRes.StdOut);

                // External USB enclosures frequently require explicit -d sat pass-through
                bool needsUsbSatRetry = detMeta.Messages.Any(m =>
                    m.Contains("Unknown USB bridge", StringComparison.OrdinalIgnoreCase) ||
                    m.Contains("specify device type with the -d", StringComparison.OrdinalIgnoreCase));
                if (needsUsbSatRetry && !args.Contains("-d sat", StringComparison.OrdinalIgnoreCase))
                {
                    var satArgs = $"{standbyFlag}-x -d sat --json \"{dev.Name}\"";
                    detailRes = await RunProcessAsync(smartCtlPath, satArgs, TimeSpan.FromSeconds(12), cancellationToken);
                    detMeta = SmartCtlJsonParser.ParseDiagnosticMetadata(detailRes.StdOut);
                }
                versionStr ??= detMeta.VersionString;
                permDenied |= detMeta.IsPermissionDenied;
                diagMessages.AddRange(detMeta.Messages);

                if (detMeta.IsStandbySkipped)
                {
                    standbySkipped++;
                    continue;
                }

                var parsed = SmartCtlJsonParser.ParseDriveInfo(detailRes.StdOut ?? string.Empty, idx, dev.Name);
                if (parsed is not null &&
                    (!string.Equals(parsed.Model, "Unknown Drive", StringComparison.OrdinalIgnoreCase) || parsed.SmartAttributes.Count > 0))
                {
                    smartDrives.Add(parsed);
                    idx++;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            diagMessages.Add($"smartctl invocation failed: {ex.Message}");
        }

        string statusSummary = smartDrives.Count > 0
            ? $"Queried {smartDrives.Count} drive(s) via {versionStr ?? "smartctl"}{(standbySkipped > 0 ? $" ({standbySkipped} skipped in standby)" : string.Empty)}."
            : (permDenied
                ? "smartctl.exe blocked by insufficient permissions (Access Denied)."
                : (standbySkipped > 0
                    ? $"All {standbySkipped} scanned drive(s) are currently in low-power standby."
                    : "smartctl.exe returned no SMART drives (fallback to Windows Storage API)."));

        _lastDiagnostics = new SmartCtlProbeDiagnostics(
            true,
            isBundled,
            smartCtlPath,
            versionStr,
            DateTime.UtcNow,
            scannedCount,
            smartDrives.Count,
            permDenied,
            standbySkipped,
            statusSummary,
            diagMessages.Distinct().Take(12).ToList());

        if (smartDrives.Count == 0)
            return EnrichWindowsDrivesWithNativeCrystalProbe(wmiDrives);

        // Merge Windows volume/drive-letter/partition metadata into smartctl results without dropping unmatched WMI drives
        var merged = MergeSmartWithWindowsDrives(smartDrives, wmiDrives, standbySkipped > 0);
        return merged.Select(d => _crystalProbe.EnrichDriveWithNativeMetadata(d)).ToList();
    }

    private IReadOnlyList<StorageDriveInfo> EnrichWindowsDrivesWithNativeCrystalProbe(IReadOnlyList<StorageDriveInfo> wmiDrives)
    {
        var result = new List<StorageDriveInfo>(wmiDrives.Count);
        foreach (var wd in wmiDrives)
        {
            if (wd.MediaKind == StorageMediaKind.NvmeSsd)
            {
                var nativeNvme = _crystalProbe.TryProbeNvmeDriveNative(wd.DiskIndex, wd.CapacityBytes);
                if (nativeNvme is not null)
                {
                    result.Add(nativeNvme with
                    {
                        DiskIndex = wd.DiskIndex,
                        DeviceId = wd.DeviceId,
                        DriveLetters = wd.DriveLetters,
                        Volumes = wd.Volumes,
                        CapacityBytes = nativeNvme.CapacityBytes ?? wd.CapacityBytes,
                        PartitionLayout = wd.PartitionLayout
                    });
                    continue;
                }
            }

            result.Add(_crystalProbe.EnrichDriveWithNativeMetadata(wd));
        }

        return result;
    }

    private static IReadOnlyList<StorageDriveInfo> MergeSmartWithWindowsDrives(
        IReadOnlyList<StorageDriveInfo> smartDrives,
        IReadOnlyList<StorageDriveInfo> wmiDrives,
        bool hadStandbySkip)
    {
        var merged = new List<StorageDriveInfo>();
        var matchedWmiDiskIndices = new HashSet<int>();

        for (int i = 0; i < smartDrives.Count; i++)
        {
            var sd = smartDrives[i];
            var match = wmiDrives.FirstOrDefault(w =>
                            !matchedWmiDiskIndices.Contains(w.DiskIndex) &&
                            !string.IsNullOrWhiteSpace(sd.SerialNumber) && sd.SerialNumber != "N/A" &&
                            w.SerialNumber.Equals(sd.SerialNumber, StringComparison.OrdinalIgnoreCase))
                        ?? wmiDrives.FirstOrDefault(w =>
                            !matchedWmiDiskIndices.Contains(w.DiskIndex) &&
                            (w.Model.Contains(sd.Model, StringComparison.OrdinalIgnoreCase) ||
                             sd.Model.Contains(w.Model, StringComparison.OrdinalIgnoreCase)))
                        ?? (i < wmiDrives.Count && !matchedWmiDiskIndices.Contains(wmiDrives[i].DiskIndex) ? wmiDrives[i] : null);

            if (match is null)
            {
                merged.Add(sd);
                continue;
            }

            matchedWmiDiskIndices.Add(match.DiskIndex);

            // Preserve accurate Windows MediaKind when non-admin smartctl omits rotation_rate on SATA SSDs
            var resolvedMediaKind = sd.MediaKind;
            if (resolvedMediaKind == StorageMediaKind.Unknown ||
                (resolvedMediaKind == StorageMediaKind.Hdd && !sd.RotationRateRpm.HasValue && match.MediaKind == StorageMediaKind.SataSsd))
            {
                resolvedMediaKind = match.MediaKind;
            }

            merged.Add(sd with
            {
                DiskIndex = match.DiskIndex,
                DeviceId = match.DeviceId,
                Manufacturer = sd.Manufacturer == "N/A" ? match.Manufacturer : sd.Manufacturer,
                DriveLetters = match.DriveLetters,
                Volumes = match.Volumes,
                CapacityBytes = sd.CapacityBytes ?? match.CapacityBytes,
                RotationRateRpm = sd.RotationRateRpm ?? match.RotationRateRpm,
                InterfaceBus = sd.InterfaceBus == "Unknown" ? match.InterfaceBus : sd.InterfaceBus,
                MediaKind = resolvedMediaKind,
                TemperatureC = sd.TemperatureC ?? match.TemperatureC,
                WearLevelUsedPercent = sd.WearLevelUsedPercent ?? match.WearLevelUsedPercent,
                HealthRemainingPercent = sd.HealthRemainingPercent ?? match.HealthRemainingPercent,
                StartStopCount = sd.StartStopCount ?? match.StartStopCount,
                LoadUnloadCycleCount = sd.LoadUnloadCycleCount ?? match.LoadUnloadCycleCount,
                PartitionLayout = match.PartitionLayout
            });
        }

        // Never drop unmatched WMI drives (e.g., HDDs intentionally skipped in standby or USB disks)
        foreach (var w in wmiDrives)
        {
            if (matchedWmiDiskIndices.Contains(w.DiskIndex))
                continue;

            merged.Add(hadStandbySkip && w.MediaKind == StorageMediaKind.Hdd
                ? w with { HealthSummary = "Drive in low-power standby — skipped SMART wake-up (click Refresh Now to probe)." }
                : w);
        }

        return merged.OrderBy(d => d.DiskIndex).ToList();
    }

    private IReadOnlyList<StorageDriveInfo> ProbeWindowsStorageDrives()
    {
        var drives = new Dictionary<int, StorageDriveInfo>();
        var volumesMap = new Dictionary<int, IReadOnlyList<LogicalVolumeInfo>>();
        var partitionLayouts = _partitionService.ProbeAllDiskLayouts();
        var bootMode = Win32NativeApi.GetFirmwareBootMode();

        // 1. Collect volumes by disk index
        try
        {
            using var diskSearcher = new ManagementObjectSearcher("SELECT Index, DeviceID, Manufacturer, Model, SerialNumber, FirmwareRevision, InterfaceType, MediaType, Size FROM Win32_DiskDrive");
            diskSearcher.Options.Timeout = TimeSpan.FromSeconds(5);
            using var diskCollection = diskSearcher.Get();
            foreach (ManagementObject disk in diskCollection)
            {
                using (disk)
                {
                    var idx = WmiHardwareInventoryService.TryGetInt(disk, "Index") ?? drives.Count;
                    var deviceId = WmiHardwareInventoryService.Clean(disk["DeviceID"]) ?? $@"\\.\PhysicalDrive{idx}";
                    var model = WmiHardwareInventoryService.Clean(disk["Model"]) ?? $"Physical Drive {idx}";
                    var rawMan = WmiHardwareInventoryService.Clean(disk["Manufacturer"]);
                    var manufacturer = (!string.IsNullOrWhiteSpace(rawMan) && !rawMan.Contains("Standard disk drives", StringComparison.OrdinalIgnoreCase))
                        ? rawMan
                        : SmartCtlJsonParser.InferManufacturerFromModel(model);
                    var serial = WmiHardwareInventoryService.Clean(disk["SerialNumber"]) ?? "N/A";
                    var fw = WmiHardwareInventoryService.Clean(disk["FirmwareRevision"]) ?? "N/A";
                    var iface = WmiHardwareInventoryService.Clean(disk["InterfaceType"]) ?? "Unknown";
                    var size = WmiHardwareInventoryService.TryGetLong(disk, "Size");

                    var volumes = GetVolumesForDisk(deviceId);
                    volumesMap[idx] = volumes;

                    var mediaKind = SmartCtlJsonParser.ClassifyMediaKind(
                        model.Contains("NVMe", StringComparison.OrdinalIgnoreCase), null, model, iface);

                    partitionLayouts.TryGetValue(idx, out var layout);

                    drives[idx] = new StorageDriveInfo
                    {
                        DiskIndex = idx,
                        DeviceId = deviceId,
                        Manufacturer = manufacturer,
                        Model = model,
                        SerialNumber = serial,
                        FirmwareVersion = fw,
                        InterfaceBus = iface,
                        MediaKind = mediaKind,
                        CapacityBytes = size,
                        DriveLetters = volumes.Select(v => v.DriveLetter).ToList(),
                        Volumes = volumes,
                        PartitionLayout = layout,
                        SmartSource = "Windows WMI (Basic)",
                        HealthState = HealthState.Unknown,
                        HealthSummary = "Install Smartmontools (smartctl) and run as Administrator for complete SMART attributes."
                    };
                }
            }
        }
        catch
        {
            // Fall back to DriveInfo below if WMI fails
        }

        // 2. Enrich from Windows Storage Management API (MSFT_PhysicalDisk + MSFT_StorageReliabilityCounter)
        try
        {
            using var pdSearcher = new ManagementObjectSearcher(
                @"root\Microsoft\Windows\Storage",
                "SELECT DeviceId, Manufacturer, FriendlyName, SerialNumber, FirmwareVersion, BusType, MediaType, HealthStatus, Size, SpindleSpeed FROM MSFT_PhysicalDisk");
            pdSearcher.Options.Timeout = TimeSpan.FromSeconds(5);

            using var pdCollection = pdSearcher.Get();
            foreach (ManagementObject pd in pdCollection)
            {
                using (pd)
                {
                    if (!int.TryParse(WmiHardwareInventoryService.Clean(pd["DeviceId"]), out var idx))
                        continue;

                    var busCode = WmiHardwareInventoryService.TryGetInt(pd, "BusType") ?? 0;
                    var mediaCode = WmiHardwareInventoryService.TryGetInt(pd, "MediaType") ?? 0;
                    var healthCode = WmiHardwareInventoryService.TryGetInt(pd, "HealthStatus");
                    var spindleRaw = WmiHardwareInventoryService.TryGetLong(pd, "SpindleSpeed");
                    int? spindle = spindleRaw is > 0 and < 100_000 ? (int)spindleRaw.Value : null;

                    string bus = DecodeBusType(busCode);
                    StorageMediaKind mediaKind = (busCode, mediaCode) switch
                    {
                        (17, _) => StorageMediaKind.NvmeSsd,
                        (_, 4) => bus == "NVMe" ? StorageMediaKind.NvmeSsd : StorageMediaKind.SataSsd,
                        (_, 3) => StorageMediaKind.Hdd,
                        (7, _) => StorageMediaKind.Removable,
                        _ => StorageMediaKind.Unknown
                    };

                    // Query MSFT_StorageReliabilityCounter via GetReliabilityCounter or association
                    double? tempC = null;
                    double? wear = null;
                    long? powerOnHours = null;
                    long? readErrors = null;
                    long? writeErrors = null;
                    long? startStopCount = null;
                    long? loadUnloadCount = null;
                    var smartAttrs = new List<SmartAttribute>();

                    try
                    {
                        using var relSearcher = new ManagementObjectSearcher(
                            @"root\Microsoft\Windows\Storage",
                            $"SELECT Temperature, Wear, PowerOnHours, ReadErrorsUncorrected, WriteErrorsUncorrected, StartStopCycleCount, LoadUnloadCycleCount FROM MSFT_StorageReliabilityCounter WHERE DeviceId = '{idx}'");
                        relSearcher.Options.Timeout = TimeSpan.FromSeconds(4);
                        using var relCollection = relSearcher.Get();
                        foreach (ManagementObject rel in relCollection)
                        {
                            using (rel)
                            {
                                var t = WmiHardwareInventoryService.TryGetDouble(rel, "Temperature");
                                if (t is > 0 and < 130) tempC = t;
                                var w = WmiHardwareInventoryService.TryGetDouble(rel, "Wear");
                                if (w is >= 0 and <= 255) wear = w;
                                var poh = WmiHardwareInventoryService.TryGetLong(rel, "PowerOnHours");
                                if (poh is > 0) powerOnHours = poh;
                                readErrors = WmiHardwareInventoryService.TryGetLong(rel, "ReadErrorsUncorrected");
                                writeErrors = WmiHardwareInventoryService.TryGetLong(rel, "WriteErrorsUncorrected");
                                var ssc = WmiHardwareInventoryService.TryGetLong(rel, "StartStopCycleCount");
                                if (ssc is > 0) startStopCount = ssc;
                                var luc = WmiHardwareInventoryService.TryGetLong(rel, "LoadUnloadCycleCount");
                                if (luc is > 0) loadUnloadCount = luc;

                                if (tempC.HasValue)
                                    smartAttrs.Add(new(0xC2, "Drive Temperature (Windows Storage API)", null, null, null, (long)tempC.Value, $"{tempC.Value:F0} °C", tempC >= 65 ? HealthState.Warning : HealthState.Healthy));
                                if (wear.HasValue)
                                    smartAttrs.Add(new(0xE7, "Wear Level Used (Windows Storage API)", (int)Math.Clamp(100 - wear.Value, 0, 100), null, null, (long)wear.Value, $"{wear.Value:F0}%", wear >= 80 ? HealthState.Warning : HealthState.Healthy));
                                if (powerOnHours.HasValue)
                                    smartAttrs.Add(new(0x09, "Power-On Hours", null, null, null, powerOnHours, $"{powerOnHours:N0} hrs", HealthState.Healthy));
                                if (startStopCount.HasValue)
                                    smartAttrs.Add(new(0x04, "Start/Stop Cycle Count", null, null, null, startStopCount, startStopCount.Value.ToString("N0"), HealthState.Healthy));
                                if (loadUnloadCount.HasValue)
                                    smartAttrs.Add(new(0xC1, "Load/Unload Cycle Count", null, null, null, loadUnloadCount, loadUnloadCount.Value.ToString("N0"), HealthState.Healthy));
                                if (readErrors.HasValue)
                                    smartAttrs.Add(new(0x01, "Uncorrected Read Errors", null, null, null, readErrors, readErrors.Value.ToString("N0"), readErrors > 0 ? HealthState.Warning : HealthState.Healthy));
                                if (writeErrors.HasValue)
                                    smartAttrs.Add(new(0x02, "Uncorrected Write Errors", null, null, null, writeErrors, writeErrors.Value.ToString("N0"), writeErrors > 0 ? HealthState.Warning : HealthState.Healthy));
                            }
                        }
                    }
                    catch
                    {
                        // Reliability counter requires elevated privileges on some systems
                    }

                    bool? smartPassed = healthCode switch
                    {
                        0 => true,   // Healthy
                        1 => true,   // Warning
                        2 => false,  // Unhealthy
                        _ => null
                    };

                    var mediaErrs = (readErrors ?? 0) + (writeErrors ?? 0);
                    var (state, summary) = SmartCtlJsonParser.EvaluateDriveHealth(
                        smartPassed, null, mediaErrs > 0 ? mediaErrs : null, null, null, null, wear, tempC, mediaKind);

                    if (healthCode == 1 && state == HealthState.Healthy)
                    {
                        state = HealthState.Warning;
                        summary = "Windows Storage Health reports Warning status";
                    }

                    var existing = drives.TryGetValue(idx, out var cur) ? cur : new StorageDriveInfo { DiskIndex = idx, DeviceId = $@"\\.\PhysicalDrive{idx}" };
                    var resolvedModel = WmiHardwareInventoryService.Clean(pd["FriendlyName"]) ?? existing.Model;
                    var pdMan = WmiHardwareInventoryService.Clean(pd["Manufacturer"]);
                    var resolvedMan = !string.IsNullOrWhiteSpace(pdMan)
                        ? pdMan
                        : (existing.Manufacturer != "N/A" ? existing.Manufacturer : SmartCtlJsonParser.InferManufacturerFromModel(resolvedModel));

                    partitionLayouts.TryGetValue(idx, out var layout);
                    var finalAttrs = smartAttrs.Count > 0 ? smartAttrs : existing.SmartAttributes;
                    var smartWarnings = SmartCtlJsonParser.BuildSmartWarnings(
                        smartPassed ?? existing.SmartOverallPassed, null, mediaErrs > 0 ? mediaErrs : existing.MediaErrors,
                        existing.ReallocatedSectors, existing.PendingSectors, existing.UncorrectableSectors,
                        wear ?? existing.WearLevelUsedPercent, tempC ?? existing.TemperatureC,
                        mediaKind != StorageMediaKind.Unknown ? mediaKind : existing.MediaKind, finalAttrs);

                    var resolvedLetters = existing.DriveLetters;
                    var resolvedVolumes = existing.Volumes;
                    if (resolvedLetters.Count == 0 && layout is not null)
                    {
                        var fromParts = layout.Partitions
                            .Where(p => !string.IsNullOrWhiteSpace(p.DriveLetter))
                            .Select(p => p.DriveLetter!)
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToList();
                        if (fromParts.Count > 0)
                            resolvedLetters = fromParts;
                    }

                    var resolvedMediaKind = mediaKind != StorageMediaKind.Unknown ? mediaKind : existing.MediaKind;
                    bool resolvedIsHdd = resolvedMediaKind == StorageMediaKind.Hdd;
                    drives[idx] = existing with
                    {
                        Manufacturer = resolvedMan,
                        Model = resolvedModel,
                        SerialNumber = WmiHardwareInventoryService.Clean(pd["SerialNumber"]) ?? existing.SerialNumber,
                        FirmwareVersion = WmiHardwareInventoryService.Clean(pd["FirmwareVersion"]) ?? existing.FirmwareVersion,
                        InterfaceBus = bus != "Unknown" ? bus : existing.InterfaceBus,
                        MediaKind = resolvedMediaKind,
                        CapacityBytes = WmiHardwareInventoryService.TryGetLong(pd, "Size") ?? existing.CapacityBytes,
                        RotationRateRpm = spindle is > 0 ? spindle : null,
                        DriveLetters = resolvedLetters,
                        Volumes = resolvedVolumes,
                        TemperatureC = tempC ?? existing.TemperatureC,
                        // Never assign WMI ReliabilityCounter Wear=0 -> 100% endurance to mechanical HDDs (AUD-014)
                        WearLevelUsedPercent = resolvedIsHdd ? null : (wear ?? existing.WearLevelUsedPercent),
                        HealthRemainingPercent = resolvedIsHdd ? null : (wear.HasValue ? Math.Clamp(100.0 - wear.Value, 0.0, 100.0) : existing.HealthRemainingPercent),
                        PowerOnHours = powerOnHours ?? existing.PowerOnHours,
                        StartStopCount = startStopCount ?? existing.StartStopCount,
                        LoadUnloadCycleCount = loadUnloadCount ?? existing.LoadUnloadCycleCount,
                        MediaErrors = mediaErrs > 0 ? mediaErrs : existing.MediaErrors,
                        SmartOverallPassed = smartPassed ?? existing.SmartOverallPassed,
                        SmartSource = smartAttrs.Count > 0 ? "Windows Storage Reliability API" : "Windows Storage API (MSFT_PhysicalDisk)",
                        HealthState = state,
                        HealthSummary = summary,
                        SmartWarnings = smartWarnings,
                        SmartAttributes = finalAttrs,
                        PartitionLayout = layout ?? existing.PartitionLayout
                    };
                }
            }
        }
        catch
        {
            // MSFT_PhysicalDisk unavailable in restricted context
        }

        // 3. Final non-WMI fallback: DriveInfo so volumes are visible even when WMI is completely blocked
        if (drives.Count == 0)
        {
            try
            {
                var fixedDrives = DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable).ToList();
                int idx = 0;
                foreach (var di in fixedDrives)
                {
                    var vol = new LogicalVolumeInfo(di.Name.TrimEnd('\\'), string.IsNullOrWhiteSpace(di.VolumeLabel) ? "Local Volume" : di.VolumeLabel, di.DriveFormat, di.TotalSize, di.AvailableFreeSpace);
                    var fallbackLayout = DiskPartitionLayoutBuilder.Build(
                        idx,
                        PartitionStyle.Unknown,
                        di.TotalSize,
                        null,
                        null,
                        bootMode,
                        [new RawPartitionEntry(1, 0, di.TotalSize, vol.DriveLetter, vol.VolumeLabel, vol.FileSystem, null, null, vol.DriveLetter.Equals("C:", StringComparison.OrdinalIgnoreCase), vol.DriveLetter.Equals("C:", StringComparison.OrdinalIgnoreCase), false, false)],
                        "Limited volume view (WMI Storage API unavailable in current security context).");

                    drives[idx] = new StorageDriveInfo
                    {
                        DiskIndex = idx,
                        DeviceId = di.Name,
                        Manufacturer = "N/A",
                        Model = $"Volume {di.Name.TrimEnd('\\')} ({vol.VolumeLabel})",
                        InterfaceBus = "Windows Volume",
                        MediaKind = di.DriveType == DriveType.Removable ? StorageMediaKind.Removable : StorageMediaKind.Unknown,
                        CapacityBytes = di.TotalSize,
                        DriveLetters = [vol.DriveLetter],
                        Volumes = [vol],
                        PartitionLayout = fallbackLayout,
                        SmartSource = "Windows DriveInfo (Limited)",
                        HealthState = HealthState.Unknown,
                        HealthSummary = "Run outside sandbox / as Administrator with smartmontools for SMART diagnostics."
                    };
                    idx++;
                }
            }
            catch
            {
                // Ignore
            }
        }

        return drives.OrderBy(kv => kv.Key).Select(kv => kv.Value).ToList();
    }

    private static List<LogicalVolumeInfo> GetVolumesForDisk(string deviceId)
    {
        var list = new List<LogicalVolumeInfo>();
        try
        {
            var escaped = deviceId.Replace("\\", "\\\\");
            using var partSearcher = new ManagementObjectSearcher(
                $"ASSOCIATORS OF {{Win32_DiskDrive.DeviceID='{escaped}'}} WHERE AssocClass = Win32_DiskDriveToDiskPartition");
            using var partCollection = partSearcher.Get();
            foreach (ManagementObject part in partCollection)
            {
                using (part)
                {
                    var partId = WmiHardwareInventoryService.Clean(part["DeviceID"]);
                    if (string.IsNullOrWhiteSpace(partId)) continue;
                    using var logSearcher = new ManagementObjectSearcher(
                        $"ASSOCIATORS OF {{Win32_DiskPartition.DeviceID='{partId}'}} WHERE AssocClass = Win32_LogicalDiskToPartition");
                    using var logCollection = logSearcher.Get();
                    foreach (ManagementObject logical in logCollection)
                    {
                        using (logical)
                        {
                            var letter = WmiHardwareInventoryService.Clean(logical["DeviceID"]);
                            if (string.IsNullOrWhiteSpace(letter)) continue;
                            list.Add(new LogicalVolumeInfo(
                                letter,
                                WmiHardwareInventoryService.Clean(logical["VolumeName"]) ?? "Local Disk",
                                WmiHardwareInventoryService.Clean(logical["FileSystem"]) ?? "N/A",
                                WmiHardwareInventoryService.TryGetLong(logical, "Size") ?? 0,
                                WmiHardwareInventoryService.TryGetLong(logical, "FreeSpace") ?? 0));
                        }
                    }
                }
            }
        }
        catch { }

        return list;
    }

    private static string DecodeBusType(int code) => code switch
    {
        1 => "SCSI",
        2 => "ATAPI",
        3 => "ATA",
        7 => "USB",
        8 => "RAID",
        10 => "SAS",
        11 => "SATA",
        12 => "SD",
        14 => "Virtual",
        17 => "NVMe",
        _ => "Unknown"
    };

    private sealed record ProcessRunResult(int ExitCode, string? StdOut, string? StdErr);

    private static async Task<ProcessRunResult> RunProcessAsync(string exePath, string arguments, TimeSpan timeout, CancellationToken ct)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };

        if (!process.Start())
            return new ProcessRunResult(-1, null, "Failed to start process");

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linkedCts.CancelAfter(timeout);

        try
        {
            var stdoutTask = process.StandardOutput.ReadToEndAsync(linkedCts.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(linkedCts.Token);
            await process.WaitForExitAsync(linkedCts.Token);
            return new ProcessRunResult(process.ExitCode, await stdoutTask, await stderrTask);
        }
        catch
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            return new ProcessRunResult(-1, null, "Process timed out or was cancelled");
        }
    }
}
