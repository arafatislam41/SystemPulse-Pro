using System.Diagnostics;
using System.Net.NetworkInformation;
using LibreHardwareMonitor.Hardware;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;
using SystemPulsePro.Infrastructure.System;

namespace SystemPulsePro.Infrastructure.Hardware;

public sealed class LibreHardwareMonitorService : IHardwareMonitorService
{
    private readonly WmiHardwareInventoryService _wmiService;
    private readonly ISmartDiagnosticsService _smartService;
    private readonly ComputerAgeAndUsageService _ageService;
    private readonly IBenchmarkService? _benchmarkService;
    private readonly CpuLoadDeltaTracker _cpuDeltaTracker = new();
    private readonly SensorStatsTracker _statsTracker = new();
    private readonly PowerEnergyIntegrator _energyIntegrator = new(maxValidGapSeconds: 30.0);
    private readonly NvmlNativeApi _nvml = new();
    private readonly SemaphoreSlim _pollGate = new(1, 1);
    private readonly object _syncLock = new();

    private Computer? _computer;
    private WmiCachedMetadata _wmiMeta = new();
    private IReadOnlyList<StorageDriveInfo> _cachedSmartDrives = [];
    private DateTime _lastSmartRefreshUtc = DateTime.MinValue;
    private DateTime _lastLhmStorageUpdateUtc = DateTime.MinValue;
    private DateTime _lastLhmSlowHardwareUpdateUtc = DateTime.MinValue;
    private DateTime _lastEnvCheckUtc = DateTime.MinValue;
    private DateTime _lastNetworkFallbackUtc = DateTime.MinValue;
    private DateTime _lastAgeBuiltUtc = DateTime.MinValue;
    private DateTime _lastAgeSmartStampUtc = DateTime.MinValue;
    private DateTime _lastWmiBatteryUtc = DateTime.MinValue;
    private (double? VoltageV, double? RemainingMwh, double? ChargeW, double? DischargeW, bool? Charging, bool? Discharging) _cachedWmiBattery;
    private IReadOnlyList<NetworkAdapterMetric> _cachedFallbackNetwork = [];
    private ComputerAgeAndUsageInfo? _cachedComputerAge;
    private DateTime? _lastSuccessfulPollUtc;
    private readonly bool _cachedIsElevated = SystemPrivilegeService.IsCurrentProcessElevated();
    private PawnIoDiagnosticInfo _cachedPawnIo = SystemPrivilegeService.ProbePawnIoDiagnosticsStatic();
    private readonly string _lhmVersion = SystemPrivilegeService.GetLibreHardwareMonitorVersion();
    private string? _cachedPowerPlan;
    private string? _lastConfiguredDiskSpd;
    private string? _cachedDiskSpdPath;
    private bool _lhmOpened;
    private string? _lhmFailureReason;
    private volatile bool _isSuspended;
    private string _backendStatus = "Not Initialized";
    private bool _disposed;

    public bool IsInitialized { get; private set; }

    public (double MeasuredWhDelta, double EstimatedWhDelta, double WallWhDelta, double ActiveWatts) LastEnergyDelta { get; private set; }

    public LibreHardwareMonitorService(
        WmiHardwareInventoryService wmiService,
        ISmartDiagnosticsService smartService,
        ComputerAgeAndUsageService? ageService = null,
        IBenchmarkService? benchmarkService = null)
    {
        _wmiService = wmiService;
        _smartService = smartService;
        _ageService = ageService ?? new ComputerAgeAndUsageService();
        _benchmarkService = benchmarkService;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (IsInitialized) return;

        _cpuDeltaTracker.SampleTotalCpuLoadPercent();
        _nvml.TryInitialize();

        var wmiTask = _wmiService.CollectMetadataAsync(cancellationToken);
        var lhmTask = Task.Run(InitializeLibreHardwareMonitor, cancellationToken);

        await Task.WhenAll(wmiTask, lhmTask);
        _wmiMeta = await wmiTask;

        IsInitialized = true;
    }

    /// <summary>
    /// Safely closes and re-opens LibreHardwareMonitor handles and NVML after a driver installation
    /// (such as newly installed PawnIO) so newly unlocked CPU MSR/SMU and SuperIO sensors activate live.
    /// </summary>
    public async Task ReinitializeHardwareAsync(CancellationToken cancellationToken = default)
    {
        await _pollGate.WaitAsync(cancellationToken);
        try
        {
            await Task.Run(() =>
            {
                InitializeLibreHardwareMonitor();
                _nvml.TryInitialize();
            }, cancellationToken);
        }
        finally
        {
            _pollGate.Release();
        }
    }

    private void InitializeLibreHardwareMonitor()
    {
        lock (_syncLock)
        {
            try
            {
                try { _computer?.Close(); } catch { }
                _computer = new Computer
                {
                    IsCpuEnabled = true,
                    IsGpuEnabled = true,
                    IsMemoryEnabled = true,
                    IsMotherboardEnabled = true,
                    IsStorageEnabled = true,
                    IsBatteryEnabled = true,
                    IsNetworkEnabled = true,
                    IsPsuEnabled = true,
                    IsControllerEnabled = true
                };

                _computer.Open();
                _lhmOpened = true;
                _lhmFailureReason = null;
                RefreshEnvironmentStateLocked();
            }
            catch (Exception ex)
            {
                _lhmOpened = false;
                _lhmFailureReason = ex.GetType().Name;
                _backendStatus = $"Win32/WMI Fallback (LibreHardwareMonitor restricted: {ex.GetType().Name})";
            }
        }
    }

    private void RefreshEnvironmentStateLocked()
    {
        _cachedPawnIo = SystemPrivilegeService.ProbePawnIoDiagnosticsStatic();
        _cachedPowerPlan = Win32NativeApi.TryGetActivePowerPlanName();
        _lastEnvCheckUtc = DateTime.UtcNow;

        _backendStatus = (_cachedIsElevated, _cachedPawnIo.State) switch
        {
            (true, PawnIoDriverState.RunningAccessible) => $"LibreHardwareMonitor {_lhmVersion} + PawnIO (Advanced Mode)",
            (true, PawnIoDriverState.BlockedOrIncompatible) => $"LibreHardwareMonitor {_lhmVersion} (Admin — PawnIO Blocked)",
            (true, _) => $"LibreHardwareMonitor {_lhmVersion} (Admin — PawnIO not active)",
            (false, PawnIoDriverState.RunningInsufficientPermissions) => $"LibreHardwareMonitor {_lhmVersion} (Standard Mode — Elevate for PawnIO)",
            _ => $"LibreHardwareMonitor {_lhmVersion} + Win32/WMI (Standard Mode)"
        };
    }

    public void ResetStatistics()
    {
        _statsTracker.Reset();
        _energyIntegrator.Reset();
        LastEnergyDelta = (0, 0, 0, 0);
    }

    public void HandlePowerModeChanged(bool isSuspended)
    {
        _isSuspended = isSuspended;
        _energyIntegrator.HandleSleepOrResume();

        if (isSuspended)
        {
            _statsTracker.MarkAllPreSuspendStale(DateTime.UtcNow.AddMinutes(-5));
        }
        else
        {
            // On resume: reset CPU delta baseline, refresh env & safely reopen LHM hardware handles
            _cpuDeltaTracker.SampleTotalCpuLoadPercent();
            Task.Run(() =>
            {
                try
                {
                    InitializeLibreHardwareMonitor();
                    _nvml.TryInitialize();
                }
                catch { }
            });
        }
    }

    public async Task RefreshSmartDiagnosticsAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        await RefreshSmartDiagnosticsAsync(settings, forceWakeDisks: true, cancellationToken);
    }

    private async Task RefreshSmartDiagnosticsAsync(AppSettings settings, bool forceWakeDisks, CancellationToken cancellationToken)
    {
        try
        {
            bool avoidWake = !forceWakeDisks && settings.AvoidWakingIdleHdds;
            var drives = await _smartService.ProbeDrivesAsync(settings.SmartCtlExecutablePath, avoidWake, cancellationToken);
            lock (_syncLock)
            {
                _cachedSmartDrives = drives;
                _lastSmartRefreshUtc = DateTime.UtcNow;
                _lastLhmStorageUpdateUtc = DateTime.MinValue;
            }
        }
        catch
        {
            // Keep previously cached drives if refresh fails transiently
        }
    }

    public async Task<HardwareSnapshot> CaptureSnapshotAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        if (!IsInitialized)
            await InitializeAsync(cancellationToken);

        // Non-overlapping polling gate prevents concurrent LHM/WMI/SMART collisions
        await _pollGate.WaitAsync(cancellationToken);
        try
        {
            int smartCadence = Math.Max(60, settings.SmartRefreshIntervalSeconds);
            if (!_isSuspended &&
                ((DateTime.UtcNow - _lastSmartRefreshUtc).TotalSeconds >= smartCadence ||
                 _cachedSmartDrives.Count == 0))
            {
                await RefreshSmartDiagnosticsAsync(settings, forceWakeDisks: false, cancellationToken);
            }

            return await Task.Run(() => CaptureSnapshotCore(settings), cancellationToken);
        }
        finally
        {
            _pollGate.Release();
        }
    }

    private HardwareSnapshot CaptureSnapshotCore(AppSettings settings)
    {
        var now = DateTime.UtcNow;
        var staleThreshold = TimeSpan.FromMilliseconds(Math.Max(15_000, settings.PollingIntervalMs * 4));

        lock (_syncLock)
        {
            if ((now - _lastEnvCheckUtc).TotalSeconds >= 30 || _lastEnvCheckUtc == DateTime.MinValue)
                RefreshEnvironmentStateLocked();
        }

        if (!string.IsNullOrWhiteSpace(settings.DiskSpdExecutablePath) || _lastConfiguredDiskSpd is not null || _cachedDiskSpdPath is null)
        {
            if (!string.Equals(_lastConfiguredDiskSpd, settings.DiskSpdExecutablePath, StringComparison.Ordinal) || _lastEnvCheckUtc == now)
            {
                _lastConfiguredDiskSpd = settings.DiskSpdExecutablePath;
                _cachedDiskSpdPath = _benchmarkService?.ResolveDiskSpdPath(settings.DiskSpdExecutablePath);
            }
        }

        bool isElevated = _cachedIsElevated;
        var pawnDiag = _cachedPawnIo;
        bool isPawnIo = pawnDiag.IsInstalled;
        var activeMode = (isElevated && pawnDiag.State == PawnIoDriverState.RunningAccessible)
            ? HardwareAccessMode.Advanced
            : HardwareAccessMode.Standard;

        var missingHints = new List<string>();
        int activeSensorCount = 0;
        bool cpuGhostZeroDetected = false;
        bool hasMotherboardSensors = false;

        var temps = new List<TemperatureSensorReading>();
        var fans = new List<FanSensorReading>();
        var powerRails = new List<PowerRailReading>();
        var gpus = new List<GpuMetrics>();
        var netMetrics = new List<NetworkAdapterMetric>();
        var lhmStorageSensors = new List<(string Name, double? TempC, double? ReadMb, double? WriteMb, double? ActivityPct, double? RemainingLifePct, double? DataWrittenGb, double? DataReadGb)>();

        CpuMetrics? cpuFromLhm = null;
        MotherboardMetrics? mbFromLhm = null;
        double? dramPowerW = null;
        double? mbPowerW = null;
        double? storagePowerW = null;
        double? psuPowerW = null;
        double? ramTempC = null;
        double? ramClockMhz = null;
        double? lhmBatVoltage = null, lhmBatChargeRateW = null, lhmBatDischargeRateW = null, lhmBatLevel = null, lhmBatTemp = null;
        double? lhmBatDesignMwh = null, lhmBatFullMwh = null, lhmBatRemainMwh = null;
        string? lhmBatName = null;

        if (!_isSuspended)
        {
            lock (_syncLock)
            {
                if (_lhmOpened && _computer is not null)
                {
                    try
                    {
                        int storageMinCadenceSec = settings.AvoidWakingIdleHdds
                            ? Math.Max(60, settings.SmartRefreshIntervalSeconds)
                            : 30;
                        bool updateStorageNow = (now - _lastLhmStorageUpdateUtc).TotalSeconds >= storageMinCadenceSec;
                        bool updateSlowHwNow = (now - _lastLhmSlowHardwareUpdateUtc).TotalSeconds >= 5.0 || _lastLhmSlowHardwareUpdateUtc == DateTime.MinValue;
                        var hddModels = settings.AvoidWakingIdleHdds
                            ? _cachedSmartDrives
                                .Where(d => d.MediaKind == StorageMediaKind.Hdd && !string.IsNullOrWhiteSpace(d.Model))
                                .Select(d => d.Model)
                                .ToList()
                            : null;
                        _computer.Accept(new UpdateVisitor(updateStorageNow, updateSlowHwNow, hddModels));
                        if (updateStorageNow)
                            _lastLhmStorageUpdateUtc = now;
                        if (updateSlowHwNow)
                            _lastLhmSlowHardwareUpdateUtc = now;

                        foreach (var hw in _computer.Hardware)
                        {
                            CollectSensorsFromHardware(
                                hw,
                                now,
                                ref activeSensorCount,
                                ref cpuGhostZeroDetected,
                                ref hasMotherboardSensors,
                                temps,
                                fans,
                                powerRails,
                                gpus,
                                netMetrics,
                                lhmStorageSensors,
                                ref cpuFromLhm,
                                ref mbFromLhm,
                                ref dramPowerW,
                                ref mbPowerW,
                                ref storagePowerW,
                                ref psuPowerW,
                                ref ramTempC,
                                ref ramClockMhz,
                                ref lhmBatName,
                                ref lhmBatVoltage,
                                ref lhmBatChargeRateW,
                                ref lhmBatDischargeRateW,
                                ref lhmBatLevel,
                                ref lhmBatTemp,
                                ref lhmBatDesignMwh,
                                ref lhmBatFullMwh,
                                ref lhmBatRemainMwh);
                        }
                    }
                    catch
                    {
                        // Continue gracefully with Win32/WMI/NVML telemetry
                    }
                }
            }
        }

        // 1. CPU finalization (merge LHM + Win32 delta + WMI metadata + O(1) GetPerformanceInfo + stats)
        double? fallbackCpuLoad = _cpuDeltaTracker.SampleTotalCpuLoadPercent();
        var perfInfo = Win32NativeApi.TryGetPerformanceInfo();
        int? procCount = perfInfo.HasValue ? (int)perfInfo.Value.ProcessCount : null;
        int? threadCount = perfInfo.HasValue ? (int)perfInfo.Value.ThreadCount : null;
        var uptime = TimeSpan.FromMilliseconds(Win32NativeApi.GetTickCount64());

        var totalLoad = cpuFromLhm?.TotalLoadPercent ?? fallbackCpuLoad;
        var cpuLoadStat = totalLoad.HasValue ? _statsTracker.Record("cpu/load", totalLoad.Value, now) : _statsTracker.GetCurrentOrStale("cpu/load", now, staleThreshold);
        var cpuTempStat = cpuFromLhm?.PackageTemperatureC is double ct ? _statsTracker.Record("cpu/temp", ct, now) : _statsTracker.GetCurrentOrStale("cpu/temp", now, staleThreshold);
        var cpuPowerStat = cpuFromLhm?.PackagePowerWatts is double cp ? _statsTracker.Record("cpu/power", cp, now) : _statsTracker.GetCurrentOrStale("cpu/power", now, staleThreshold);
        var cpuClkStat = cpuFromLhm?.CoreClockAverageMhz is double cc ? _statsTracker.Record("cpu/clock", cc, now) : _statsTracker.GetCurrentOrStale("cpu/clock", now, staleThreshold);
        var cpuVoltStat = cpuFromLhm?.CoreVoltageV is double cv ? _statsTracker.Record("cpu/voltage", cv, now) : _statsTracker.GetCurrentOrStale("cpu/voltage", now, staleThreshold);
        if (cpuFromLhm?.PptWatts is double pptVal) _statsTracker.Record("cpu/ppt", pptVal, now);

        var cpu = (cpuFromLhm ?? new CpuMetrics()) with
        {
            Name = cpuFromLhm is not null && !string.IsNullOrWhiteSpace(cpuFromLhm.Name) && cpuFromLhm.Name != "Unknown Processor"
                ? cpuFromLhm.Name
                : _wmiMeta.CpuName,
            Vendor = _wmiMeta.CpuVendor,
            PhysicalCores = _wmiMeta.PhysicalCores,
            LogicalProcessors = _wmiMeta.LogicalProcessors ?? Environment.ProcessorCount,
            TotalLoadPercent = totalLoad,
            MaxClockMhz = _wmiMeta.MaxClockMhz,
            L2CacheKb = _wmiMeta.L2CacheKb,
            L3CacheKb = _wmiMeta.L3CacheKb,
            Architecture = _wmiMeta.Architecture,
            ProcessCount = procCount is > 0 ? procCount : null,
            ThreadCount = threadCount is > 0 ? threadCount : null,
            Uptime = uptime,
            LoadStats = cpuLoadStat,
            PackageTempStats = cpuTempStat,
            PackagePowerStats = cpuPowerStat,
            ClockStats = cpuClkStat,
            VoltageStats = cpuVoltStat,
            SensorNotes = cpuFromLhm?.PackageTemperatureC is null
                ? (pawnDiag.State == PawnIoDriverState.BlockedOrIncompatible
                    ? $"Driver Blocked: {pawnDiag.Detail}"
                    : (!isElevated
                        ? "Insufficient Permissions: CPU temperature (Tctl/Tdie), clocks, voltages, and RAPL/SMU power require Administrator mode + signed PawnIO driver."
                        : (!isPawnIo
                            ? "Missing Dependency: Install the optional signed PawnIO 2.2.0 driver (Secure Boot & HVCI safe) to unlock CPU thermal, clock, and power registers."
                            : "Sensor unavailable or unreadable on this processor/hypervisor (see Sensor Diagnostics).")))
                : null
        };

        if (!cpu.PackageTemperatureC.HasValue)
            missingHints.Add("CPU package temperature is unavailable (requires Advanced Mode: Admin + signed PawnIO driver).");

        // 2. GPU finalization (enrich driver version + native NVML power limit, PCIe Gen/Width, throttling, and Min/Max/Avg stats)
        var nvmlExtras = _nvml.IsAvailable ? _nvml.QueryAllGpus() : [];

        if (gpus.Count == 0 && _wmiMeta.GpuDriversByName.Count > 0)
        {
            int gIdx = 0;
            foreach (var kv in _wmiMeta.GpuDriversByName)
            {
                _wmiMeta.GpuVramMbByName.TryGetValue(kv.Key, out var vramMb);
                gpus.Add(new GpuMetrics
                {
                    Index = gIdx++,
                    Name = kv.Key,
                    Vendor = DetectVendor(kv.Key),
                    DriverVersion = kv.Value,
                    IsIntegrated = IsIntegratedGpuName(kv.Key),
                    VramTotalMb = vramMb > 0 ? vramMb : null,
                    TelemetrySource = "Windows WMI",
                    SensorNotes = "GPU detected via Windows WMI; live thermal/clock telemetry not exposed by vendor API."
                });
            }
        }
        else
        {
            for (int i = 0; i < gpus.Count; i++)
            {
                var g = gpus[i];
                var drv = _wmiMeta.GpuDriversByName.FirstOrDefault(kv =>
                    kv.Key.Contains(g.Name, StringComparison.OrdinalIgnoreCase) ||
                    g.Name.Contains(kv.Key, StringComparison.OrdinalIgnoreCase)).Value;

                var nvmlMatch = nvmlExtras.FirstOrDefault(n =>
                    n.Name.Contains(g.Name, StringComparison.OrdinalIgnoreCase) ||
                    g.Name.Contains(n.Name, StringComparison.OrdinalIgnoreCase));
                if (nvmlMatch is null && g.Vendor == "NVIDIA" && i < nvmlExtras.Count)
                    nvmlMatch = nvmlExtras[i];

                string? pcieDisplay = null;
                if (nvmlMatch is not null && nvmlMatch.PcieGenCurrent.HasValue && nvmlMatch.PcieWidthCurrent.HasValue)
                {
                    pcieDisplay = nvmlMatch.PcieGenMax.HasValue && nvmlMatch.PcieWidthMax.HasValue
                        ? $"PCIe Gen {nvmlMatch.PcieGenCurrent} x{nvmlMatch.PcieWidthCurrent} (Max Gen {nvmlMatch.PcieGenMax} x{nvmlMatch.PcieWidthMax})"
                        : $"PCIe Gen {nvmlMatch.PcieGenCurrent} x{nvmlMatch.PcieWidthCurrent}";
                }

                var gTempStat = g.TemperatureC is double gt ? _statsTracker.Record($"gpu/{i}/temp", gt, now) : _statsTracker.GetCurrentOrStale($"gpu/{i}/temp", now, staleThreshold);
                if (i == 0 && g.TemperatureC.HasValue) _statsTracker.Record("gpu/temp", g.TemperatureC.Value, now);
                var gHotStat = g.HotSpotTemperatureC is double gh ? _statsTracker.Record($"gpu/{i}/hotspot", gh, now) : _statsTracker.GetCurrentOrStale($"gpu/{i}/hotspot", now, staleThreshold);
                var gPwrStat = g.PowerWatts is double gp ? _statsTracker.Record($"gpu/{i}/power", gp, now) : _statsTracker.GetCurrentOrStale($"gpu/{i}/power", now, staleThreshold);
                var gLoadStat = g.CoreLoadPercent is double gl ? _statsTracker.Record($"gpu/{i}/load", gl, now) : _statsTracker.GetCurrentOrStale($"gpu/{i}/load", now, staleThreshold);

                gpus[i] = g with
                {
                    DriverVersion = !string.IsNullOrWhiteSpace(drv) ? drv : g.DriverVersion,
                    PowerLimitWatts = nvmlMatch?.PowerLimitWatts ?? g.PowerLimitWatts,
                    PcieLinkGenCurrent = nvmlMatch?.PcieGenCurrent,
                    PcieLinkGenMax = nvmlMatch?.PcieGenMax,
                    PcieLinkWidthCurrent = nvmlMatch?.PcieWidthCurrent,
                    PcieLinkWidthMax = nvmlMatch?.PcieWidthMax,
                    PcieLinkDisplay = pcieDisplay,
                    IsThermalThrottling = nvmlMatch?.IsThermalThrottling,
                    IsPowerThrottling = nvmlMatch?.IsPowerThrottling,
                    ThrottleReasonSummary = nvmlMatch?.ThrottleSummary ?? "N/A",
                    TempStats = gTempStat,
                    HotSpotStats = gHotStat,
                    PowerStats = gPwrStat,
                    LoadStats = gLoadStat,
                    TelemetrySource = nvmlMatch is not null ? $"LHM {_lhmVersion} + NVML (nvml.dll)" : $"LHM {_lhmVersion} ({g.Vendor})"
                };
            }
        }

        // 3. RAM finalization via GlobalMemoryStatusEx (always real, zero admin required)
        var memStatus = Win32NativeApi.TryGetMemoryStatus();
        double totalPhysGb = memStatus.HasValue ? Math.Round(memStatus.Value.ullTotalPhys / (1024.0 * 1024.0 * 1024.0), 2) : 0;
        double availPhysGb = memStatus.HasValue ? Math.Round(memStatus.Value.ullAvailPhys / (1024.0 * 1024.0 * 1024.0), 2) : 0;
        double usedPhysGb = Math.Max(0, Math.Round(totalPhysGb - availPhysGb, 2));
        double memUsagePct = totalPhysGb > 0 ? Math.Round((usedPhysGb / totalPhysGb) * 100.0, 1) : 0;
        double? commitTotalGb = memStatus.HasValue ? Math.Round(memStatus.Value.ullTotalPageFile / (1024.0 * 1024.0 * 1024.0), 2) : null;
        double? commitAvailGb = memStatus.HasValue ? Math.Round(memStatus.Value.ullAvailPageFile / (1024.0 * 1024.0 * 1024.0), 2) : null;
        double? commitUsedGb = commitTotalGb.HasValue && commitAvailGb.HasValue ? Math.Max(0, Math.Round(commitTotalGb.Value - commitAvailGb.Value, 2)) : null;

        var ram = new RamMetrics
        {
            TotalPhysicalGb = totalPhysGb,
            UsedPhysicalGb = usedPhysGb,
            AvailablePhysicalGb = availPhysGb,
            UsagePercent = memUsagePct,
            CommitTotalGb = commitTotalGb,
            CommitUsedGb = commitUsedGb,
            PageFileTotalGb = commitTotalGb.HasValue ? Math.Max(0, Math.Round(commitTotalGb.Value - totalPhysGb, 2)) : null,
            MemoryClockMhz = ramClockMhz ?? _wmiMeta.MemoryModules.FirstOrDefault()?.ConfiguredSpeedMhz ?? _wmiMeta.MemoryModules.FirstOrDefault()?.SpeedMhz,
            TemperatureC = ramTempC,
            Modules = _wmiMeta.MemoryModules
        };

        // 4. Storage merge (cached SMART/WMI drives + live LHM storage sensors)
        var storageDrives = MergeStorageWithLiveSensors(_cachedSmartDrives, lhmStorageSensors);

        // Merge verified SMART storage drive temperatures into system thermal list when LHM didn't expose them
        foreach (var drive in storageDrives)
        {
            if (drive.TemperatureC is not (> 0.5 and < 125))
                continue;

            bool alreadyPresent = temps.Any(t =>
                t.Category.Equals("Storage", StringComparison.OrdinalIgnoreCase) &&
                (t.HardwareName.Contains(drive.Model, StringComparison.OrdinalIgnoreCase) ||
                 drive.Model.Contains(t.HardwareName, StringComparison.OrdinalIgnoreCase)));

            if (!alreadyPresent)
            {
                double tv = drive.TemperatureC.Value;
                var stStat = _statsTracker.Record($"smart/storage/{drive.DiskIndex}", tv, now);
                bool isSsd = drive.MediaKind is StorageMediaKind.NvmeSsd or StorageMediaKind.SataSsd;
                var st = tv >= (isSsd ? 75 : 58) ? HealthState.Critical : tv >= (isSsd ? 62 : 48) ? HealthState.Warning : HealthState.Healthy;
                temps.Add(new TemperatureSensorReading(
                    drive.Model, "Storage", "Drive Temperature (SMART)",
                    Math.Round(tv, 1),
                    Math.Round(stStat.Min ?? tv, 1),
                    Math.Round(stStat.Max ?? tv, 1),
                    st,
                    Math.Round(stStat.Average ?? tv, 1),
                    drive.SmartSource,
                    "Direct SMART Diode",
                    "Storage",
                    now));
            }
        }

        // 5. Motherboard finalization
        var motherboard = mbFromLhm ?? new MotherboardMetrics
        {
            BoardName = "Motherboard",
            IsSuperIoDetected = false,
            DataSource = "WMI / LibreHardwareMonitor",
            SensorNotes = !isElevated
                ? "SuperIO motherboard sensors require Administrator elevation + signed PawnIO driver."
                : (!isPawnIo ? "Install signed PawnIO 2.2.0 driver to read motherboard SuperIO sensors." : "No SuperIO/EC sensors responded on this board.")
        };
        if (motherboard.IsSuperIoDetected && (motherboard.Temperatures.Count > 0 || motherboard.Fans.Count > 0 || motherboard.Voltages.Count > 0))
            _statsTracker.Record("mb/superio", motherboard.Temperatures.Count + motherboard.Fans.Count + motherboard.Voltages.Count, now);

        // 6. Battery finalization
        var battery = BuildBatteryMetrics(
            lhmBatName, lhmBatVoltage, lhmBatChargeRateW, lhmBatDischargeRateW,
            lhmBatLevel, lhmBatTemp, lhmBatDesignMwh, lhmBatFullMwh, lhmBatRemainMwh);

        // 7. Power telemetry + Timestamp-Aware Energy Integration & Tariff Cost
        var basePower = BuildPowerMetrics(
            cpu, gpus, dramPowerW, mbPowerW, storagePowerW, psuPowerW, battery, ram, storageDrives, powerRails, settings, _cachedPowerPlan);

        var energySnap = _energyIntegrator.RecordSample(
            now,
            basePower.MeasuredComponentSumWatts,
            basePower.EstimatedSystemWatts,
            basePower.WallPowerWatts,
            cpu.TotalLoadPercent,
            gpus.FirstOrDefault()?.CoreLoadPercent,
            settings.ElectricityTariffPerKwh);

        double activeWattsForHistory = basePower.WallPowerWatts ?? basePower.EstimatedSystemWatts ?? basePower.MeasuredComponentSumWatts ?? 0;
        LastEnergyDelta = (energySnap.DeltaMeasuredWh, energySnap.DeltaEstimatedWh, energySnap.DeltaWallWh, activeWattsForHistory);

        var measPwrStat = basePower.MeasuredComponentSumWatts is double mp ? _statsTracker.Record("power/measured", mp, now) : _statsTracker.GetCurrentOrStale("power/measured", now, staleThreshold);
        var estPwrStat = basePower.EstimatedSystemWatts is double ep ? _statsTracker.Record("power/estimated", ep, now) : _statsTracker.GetCurrentOrStale("power/estimated", now, staleThreshold);
        var wallPwrStat = basePower.WallPowerWatts is double wp ? _statsTracker.Record("power/wall", wp, now) : _statsTracker.GetCurrentOrStale("power/wall", now, staleThreshold);

        var power = basePower with
        {
            MeasuredPowerStats = measPwrStat,
            EstimatedPowerStats = estPwrStat,
            WallPowerStats = wallPwrStat,
            IdlePowerBaselineWatts = energySnap.IdlePowerBaselineWatts,
            LoadPowerAverageWatts = energySnap.LoadPowerAverageWatts,
            SessionMeasuredWh = energySnap.SessionMeasuredWh,
            SessionEstimatedWh = energySnap.SessionEstimatedWh,
            SessionWallWh = energySnap.SessionWallWh,
            ActiveSessionWh = energySnap.ActiveSessionWh,
            SessionEnergyProvenance = energySnap.ActiveProvenance,
            SessionEnergyDuration = energySnap.ActiveDuration,
            TariffRatePerKwh = settings.ElectricityTariffPerKwh,
            CurrencyCode = settings.ElectricityCurrencyCode,
            CurrencySymbol = settings.ElectricityCurrencySymbol,
            EstimatedSessionCost = energySnap.EstimatedSessionCost,
            EstimatedHourlyCost = energySnap.EstimatedHourlyCost,
            EstimatedDailyCost = energySnap.EstimatedDailyCost,
            EstimatedMonthlyCost = energySnap.EstimatedMonthlyCost
        };

        // 8. Thermals & Fans summary
        var validTemps = temps.Where(t => t.CurrentC.HasValue).ToList();
        double? maxSysTemp = validTemps.Count > 0 ? validTemps.Max(t => t.CurrentC!.Value) : null;
        var cpuGpuTemps = new List<double>();
        if (cpu.PackageTemperatureC.HasValue) cpuGpuTemps.Add(cpu.PackageTemperatureC.Value);
        cpuGpuTemps.AddRange(gpus.Where(g => g.TemperatureC.HasValue).Select(g => g.TemperatureC!.Value));

        var thermalsAndFans = new ThermalFanMetrics
        {
            Temperatures = temps,
            Fans = fans,
            MaxSystemTemperatureC = maxSysTemp,
            AverageCpuGpuTemperatureC = cpuGpuTemps.Count > 0 ? Math.Round(cpuGpuTemps.Average(), 1) : null,
            ActiveFanCount = fans.Count(f => f.Rpm is > 0),
            ThermalStatusSummary = maxSysTemp switch
            {
                null => "No thermal sensors available in current privilege mode.",
                >= 90 => $"Critical thermal peak detected ({maxSysTemp:F1} °C).",
                >= 78 => $"Elevated thermal load ({maxSysTemp:F1} °C max).",
                _ => $"Thermals nominal ({maxSysTemp:F1} °C peak across {validTemps.Count} sensor(s))."
            }
        };

        if (fans.Count == 0)
            missingHints.Add("No motherboard/GPU fan tachometers reported (requires Advanced Mode: Admin + PawnIO).");

        // 9. Network fallback (cached for 15s to avoid per-second Win32 IP Helper allocations)
        if (netMetrics.Count == 0)
        {
            if ((now - _lastNetworkFallbackUtc).TotalSeconds >= 15.0 || _lastNetworkFallbackUtc == DateTime.MinValue)
            {
                _cachedFallbackNetwork = ReadOperationalNetworkAdapters().ToList();
                _lastNetworkFallbackUtc = now;
            }
            netMetrics.AddRange(_cachedFallbackNetwork);
        }

        // 10. Computer age, boot mode & usage history (recomputed only when SMART refreshes or every 60s)
        if (_cachedComputerAge is null ||
            _lastAgeSmartStampUtc != _lastSmartRefreshUtc ||
            (now - _lastAgeBuiltUtc).TotalSeconds >= 60.0)
        {
            _cachedComputerAge = _ageService.BuildCurrentInfo(storageDrives);
            _lastAgeBuiltUtc = now;
            _lastAgeSmartStampUtc = _lastSmartRefreshUtc;
        }
        var computerAge = _cachedComputerAge;

        if (!_isSuspended)
            _lastSuccessfulPollUtc = now;

        bool snapshotStale = _lastSuccessfulPollUtc.HasValue && (now - _lastSuccessfulPollUtc.Value) > staleThreshold;
        var smartStatus = _smartService.LastDiagnostics;

        var preliminary = new HardwareSnapshot
        {
            TimestampUtc = now,
            Cpu = cpu,
            Gpus = gpus,
            Ram = ram,
            StorageDrives = storageDrives,
            Power = power,
            ThermalsAndFans = thermalsAndFans,
            Motherboard = motherboard,
            Battery = battery,
            NetworkAdapters = netMetrics,
            ComputerAge = computerAge,
            FirmwareBootMode = computerAge.FirmwareBootMode,
            IsElevated = isElevated,
            IsPawnIoInstalled = isPawnIo,
            PawnIoStatus = pawnDiag,
            LibreHardwareMonitorVersion = _lhmVersion,
            ActiveAccessMode = activeMode,
            LastSuccessfulPollUtc = _lastSuccessfulPollUtc,
            IsSnapshotStale = snapshotStale,
            SensorBackendStatus = _backendStatus,
            ActiveSensorCount = activeSensorCount,
            MissingSensorHints = missingHints,
            SmartCtlStatus = smartStatus
        };

        var diagCtx = new SensorDiagnosticContext(
            isElevated,
            isPawnIo,
            _lhmOpened,
            _lhmFailureReason,
            cpuGhostZeroDetected,
            hasMotherboardSensors,
            !string.IsNullOrWhiteSpace(_cachedDiskSpdPath),
            _cachedDiskSpdPath,
            smartStatus,
            pawnDiag,
            now,
            snapshotStale,
            _isSuspended,
            _lhmVersion,
            _nvml.IsAvailable,
            k => _statsTracker.GetLastUpdatedUtc(k),
            k => _statsTracker.WasPreviouslySeenAndStale(k, now, staleThreshold));

        var sensorDiagnostics = SensorDiagnosticsEvaluator.Evaluate(preliminary, diagCtx, settings.TemperatureUnit);
        var health = HealthScoreCalculator.Evaluate(preliminary);
        return preliminary with
        {
            Health = health,
            SensorDiagnostics = sensorDiagnostics
        };
    }

    private void CollectSensorsFromHardware(
        IHardware hw,
        DateTime now,
        ref int activeSensorCount,
        ref bool cpuGhostZeroDetected,
        ref bool hasMotherboardSensors,
        List<TemperatureSensorReading> temps,
        List<FanSensorReading> fans,
        List<PowerRailReading> powerRails,
        List<GpuMetrics> gpus,
        List<NetworkAdapterMetric> netMetrics,
        List<(string Name, double? TempC, double? ReadMb, double? WriteMb, double? ActivityPct, double? RemainingLifePct, double? DataWrittenGb, double? DataReadGb)> storageList,
        ref CpuMetrics? cpuMetrics,
        ref MotherboardMetrics? mbMetrics,
        ref double? dramPowerW,
        ref double? mbPowerW,
        ref double? storagePowerW,
        ref double? psuPowerW,
        ref double? ramTempC,
        ref double? ramClockMhz,
        ref string? batName,
        ref double? batVoltage,
        ref double? batChargeRateW,
        ref double? batDischargeRateW,
        ref double? batLevel,
        ref double? batTemp,
        ref double? batDesignMwh,
        ref double? batFullMwh,
        ref double? batRemainMwh)
    {
        var allSensors = new List<ISensor>(hw.Sensors);
        foreach (var sub in hw.SubHardware)
            allSensors.AddRange(sub.Sensors);

        foreach (var s in allSensors)
        {
            if (s.Value.HasValue && !float.IsNaN(s.Value.Value) && !float.IsInfinity(s.Value.Value))
                activeSensorCount++;
        }

        // Collect Motherboard/SuperIO first so its categorized temps/fans/voltages are enriched cleanly
        if (hw.HardwareType is HardwareType.Motherboard or HardwareType.SuperIO)
        {
            mbMetrics = ParseMotherboardHardware(hw, now, temps, fans, powerRails, ref mbPowerW, ref hasMotherboardSensors);
            return;
        }

        var fanSensorsOnHw = allSensors.Where(x => x.SensorType == SensorType.Fan).ToList();
        var controlSensorsOnHw = allSensors.Where(x => x.SensorType == SensorType.Control).ToList();

        foreach (var s in allSensors)
        {
            if (!TryValid(s.Value, out var val)) continue;

            if (s.SensorType == SensorType.Temperature && val is > 0.5 and < 150 && !IsNonLiveTemperatureSensor(s.Name))
            {
                var st = _statsTracker.Record($"{hw.Identifier}/{s.Identifier}", val, now);
                var state = val >= 90 ? HealthState.Critical : val >= 78 ? HealthState.Warning : HealthState.Healthy;
                temps.Add(new TemperatureSensorReading(
                    hw.Name, hw.HardwareType.ToString(), s.Name,
                    Math.Round(val, 1),
                    Math.Round(st.Min ?? val, 1),
                    Math.Round(st.Max ?? val, 1),
                    state,
                    Math.Round(st.Average ?? val, 1),
                    $"LHM {_lhmVersion}",
                    "Direct Sensor",
                    hw.HardwareType.ToString(),
                    now));
            }
            else if (s.SensorType == SensorType.Fan && val >= 0)
            {
                var matchingControl = controlSensorsOnHw.FirstOrDefault(c =>
                                          c.Name.Equals(s.Name, StringComparison.OrdinalIgnoreCase) ||
                                          c.Name.Contains(s.Name, StringComparison.OrdinalIgnoreCase) ||
                                          s.Name.Contains(c.Name, StringComparison.OrdinalIgnoreCase) ||
                                          c.Index == s.Index)
                                      ?? (fanSensorsOnHw.Count == 1 && controlSensorsOnHw.Count == 1 ? controlSensorsOnHw[0] : null);
                double? duty = matchingControl is not null && TryValid(matchingControl.Value, out var dv) ? Math.Round(dv, 0) : null;
                var fst = _statsTracker.Record($"fan/{hw.Identifier}/{s.Identifier}", val, now);
                fans.Add(new FanSensorReading(
                    hw.Name, s.Name, Math.Round(val, 0), duty, HealthState.Healthy,
                    Math.Round(fst.Min ?? val, 0), Math.Round(fst.Max ?? val, 0), Math.Round(fst.Average ?? val, 0),
                    $"LHM {_lhmVersion}", "Tachometer",
                    hw.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel ? "GPU Fan" : "System Fan",
                    now));
            }
        }

        switch (hw.HardwareType)
        {
            case HardwareType.Cpu:
                cpuMetrics = ParseCpuHardware(hw, allSensors, now, powerRails, ref cpuGhostZeroDetected);
                break;

            case HardwareType.GpuNvidia:
            case HardwareType.GpuAmd:
            case HardwareType.GpuIntel:
                gpus.Add(ParseGpuHardware(hw, allSensors, gpus.Count, powerRails));
                break;

            case HardwareType.Memory:
                foreach (var s in allSensors)
                {
                    if (!TryValid(s.Value, out var v)) continue;
                    if (s.SensorType == SensorType.Temperature && v is > 0 and < 120 && !IsNonLiveTemperatureSensor(s.Name))
                        ramTempC ??= Math.Round(v, 1);
                    else if (s.SensorType == SensorType.Clock && v > 100)
                        ramClockMhz ??= Math.Round(v, 0);
                    else if (s.SensorType == SensorType.Power && v > 0.05)
                    {
                        dramPowerW = Math.Round(v, 2);
                        powerRails.Add(new("Memory (DRAM)", s.Name, dramPowerW, DataProvenance.Measured, $"LHM {_lhmVersion} (DRAM)"));
                    }
                }
                break;

            case HardwareType.Storage:
                double? stTemp = null, stRead = null, stWrite = null, stAct = null, stLife = null, stWrittenGb = null, stReadGb = null;
                foreach (var s in allSensors)
                {
                    if (!TryValid(s.Value, out var v)) continue;
                    if (s.SensorType == SensorType.Temperature && v is > 0 and < 125 && !IsNonLiveTemperatureSensor(s.Name))
                        stTemp ??= Math.Round(v, 1);
                    else if (s.SensorType == SensorType.Throughput)
                    {
                        if (s.Name.Contains("Read", StringComparison.OrdinalIgnoreCase))
                            stRead = Math.Round(v / (1024.0 * 1024.0), 2);
                        else if (s.Name.Contains("Write", StringComparison.OrdinalIgnoreCase))
                            stWrite = Math.Round(v / (1024.0 * 1024.0), 2);
                    }
                    else if (s.SensorType == SensorType.Load && s.Name.Contains("Activity", StringComparison.OrdinalIgnoreCase))
                        stAct = Math.Round(v, 1);
                    else if (s.SensorType == SensorType.Level &&
                             (s.Name.Contains("Life", StringComparison.OrdinalIgnoreCase) || s.Name.Contains("Health", StringComparison.OrdinalIgnoreCase)))
                        stLife = Math.Round(v, 1);
                    else if (s.SensorType == SensorType.Data)
                    {
                        if (s.Name.Contains("Written", StringComparison.OrdinalIgnoreCase))
                            stWrittenGb = v;
                        else if (s.Name.Contains("Read", StringComparison.OrdinalIgnoreCase))
                            stReadGb = v;
                    }
                    else if (s.SensorType == SensorType.Power && v > 0.05)
                    {
                        storagePowerW = (storagePowerW ?? 0) + Math.Round(v, 2);
                        powerRails.Add(new($"Storage ({hw.Name})", s.Name, Math.Round(v, 2), DataProvenance.Measured, $"LHM {_lhmVersion} (Storage)"));
                    }
                }
                storageList.Add((hw.Name, stTemp, stRead, stWrite, stAct, stLife, stWrittenGb, stReadGb));
                break;

            case HardwareType.Battery:
                batName ??= hw.Name;
                foreach (var s in allSensors)
                {
                    if (!TryValid(s.Value, out var v)) continue;
                    if (s.SensorType == SensorType.Voltage && v > 0) batVoltage = Math.Round(v, 2);
                    else if (s.SensorType == SensorType.Level && s.Name.Contains("Charge", StringComparison.OrdinalIgnoreCase)) batLevel = Math.Round(v, 1);
                    else if (s.SensorType == SensorType.Temperature && v is > 0 and < 100) batTemp = Math.Round(v, 1);
                    else if (s.SensorType == SensorType.Power)
                    {
                        if (s.Name.Contains("Charge", StringComparison.OrdinalIgnoreCase) && !s.Name.Contains("Discharge", StringComparison.OrdinalIgnoreCase) && v > 0)
                            batChargeRateW = Math.Round(v, 2);
                        else if (s.Name.Contains("Discharge", StringComparison.OrdinalIgnoreCase) && v > 0)
                            batDischargeRateW = Math.Round(v, 2);
                    }
                    else if (s.SensorType == SensorType.Energy)
                    {
                        if (s.Name.Contains("Design", StringComparison.OrdinalIgnoreCase)) batDesignMwh = Math.Round(v, 0);
                        else if (s.Name.Contains("Fully", StringComparison.OrdinalIgnoreCase)) batFullMwh = Math.Round(v, 0);
                        else if (s.Name.Contains("Remaining", StringComparison.OrdinalIgnoreCase)) batRemainMwh = Math.Round(v, 0);
                    }
                }
                break;

            case HardwareType.Psu:
                foreach (var s in allSensors)
                {
                    if (s.SensorType == SensorType.Power && TryValid(s.Value, out var v) && v > 0.05)
                    {
                        powerRails.Add(new("PSU", s.Name, Math.Round(v, 2), DataProvenance.Measured, $"LHM {_lhmVersion} (PSU)"));
                        if (s.Name.Contains("Total", StringComparison.OrdinalIgnoreCase) || s.Name.Contains("Input", StringComparison.OrdinalIgnoreCase))
                            psuPowerW = Math.Round(v, 2);
                    }
                }
                break;

            case HardwareType.Network:
                double? upKbps = null, downKbps = null;
                foreach (var s in allSensors)
                {
                    if (s.SensorType == SensorType.Throughput && TryValid(s.Value, out var v))
                    {
                        if (s.Name.Contains("Upload", StringComparison.OrdinalIgnoreCase))
                            upKbps = Math.Round(v / 1024.0, 1);
                        else if (s.Name.Contains("Download", StringComparison.OrdinalIgnoreCase))
                            downKbps = Math.Round(v / 1024.0, 1);
                    }
                }
                netMetrics.Add(new NetworkAdapterMetric(hw.Name, upKbps, downKbps, null, true));
                break;
        }
    }

    private MotherboardMetrics ParseMotherboardHardware(
        IHardware hw,
        DateTime now,
        List<TemperatureSensorReading> globalTemps,
        List<FanSensorReading> globalFans,
        List<PowerRailReading> powerRails,
        ref double? mbPowerW,
        ref bool hasMotherboardSensors)
    {
        var mbTemps = new List<TemperatureSensorReading>();
        var mbFans = new List<FanSensorReading>();
        var mbVoltages = new List<VoltageSensorReading>();

        string? superIoChip = hw.SubHardware.FirstOrDefault()?.Name;
        string dataSource = string.IsNullOrWhiteSpace(superIoChip)
            ? $"LHM {_lhmVersion} (Motherboard)"
            : $"LHM {_lhmVersion} · SuperIO ({superIoChip})";

        double? boardTemp = null, vrmTemp = null, chipsetTemp = null;
        double? cpuFanRpm = null, cpuOptRpm = null, aioPumpRpm = null;
        double? rail12V = null, rail5V = null, rail33V = null, vcoreV = null, vsocV = null;

        var hardwareNodes = new List<IHardware> { hw };
        hardwareNodes.AddRange(hw.SubHardware);

        foreach (var node in hardwareNodes)
        {
            var nodeLabel = node == hw ? hw.Name : $"{hw.Name} ({node.Name})";
            var fanList = node.Sensors.Where(s => s.SensorType == SensorType.Fan).ToList();
            var ctrlList = node.Sensors.Where(s => s.SensorType == SensorType.Control).ToList();
            var tempList = node.Sensors.Where(s => s.SensorType == SensorType.Temperature).ToList();
            bool isGenericUnmappedSuperIo =
                (tempList.Count > 0 && tempList.All(t => t.Name.StartsWith("Temperature #", StringComparison.OrdinalIgnoreCase))) &&
                (fanList.Count == 0 || fanList.All(f => f.Name.StartsWith("Fan #", StringComparison.OrdinalIgnoreCase)));

            foreach (var s in node.Sensors)
            {
                if (!TryValid(s.Value, out var v)) continue;

                if (s.SensorType == SensorType.Temperature)
                {
                    if (IsNonLiveTemperatureSensor(s.Name)) continue;
                    // Reject known open-circuit SuperIO phantom thermistors (<= 1.0 C, >= 125 C, or exact 127 C)
                    if (v is <= 1.0 or >= 125.0) continue;

                    hasMotherboardSensors = true;
                    string role = ClassifyMotherboardTempRole(s.Name);
                    string reliability = role == "Board Probe" ? "Unlabeled SuperIO Probe" : "Direct SuperIO/EC Sensor";
                    var st = _statsTracker.Record($"mb/temp/{node.Identifier}/{s.Identifier}", v, now);
                    var state = v >= 95 ? HealthState.Critical : v >= 80 ? HealthState.Warning : HealthState.Healthy;

                    var reading = new TemperatureSensorReading(
                        nodeLabel, "Motherboard", s.Name,
                        Math.Round(v, 1),
                        Math.Round(st.Min ?? v, 1),
                        Math.Round(st.Max ?? v, 1),
                        state,
                        Math.Round(st.Average ?? v, 1),
                        dataSource,
                        reliability,
                        role,
                        now);

                    mbTemps.Add(reading);
                    globalTemps.Add(reading);

                    if (role == "Motherboard") boardTemp ??= Math.Round(v, 1);
                    else if (role == "VRM / MOS") vrmTemp ??= Math.Round(v, 1);
                    else if (role == "Chipset") chipsetTemp ??= Math.Round(v, 1);
                }
                else if (s.SensorType == SensorType.Fan)
                {
                    // Ignore impossible tachometer overflow spikes (> 20,000 RPM)
                    if (v is < 0 or > 20_000) continue;

                    hasMotherboardSensors = true;
                    string role = ClassifyFanRole(s.Name);
                    var matchingCtrl = ctrlList.FirstOrDefault(c =>
                        c.Name.Equals(s.Name, StringComparison.OrdinalIgnoreCase) ||
                        c.Name.Replace("Control", "", StringComparison.OrdinalIgnoreCase).Trim()
                            .Equals(s.Name.Replace("Fan", "", StringComparison.OrdinalIgnoreCase).Trim(), StringComparison.OrdinalIgnoreCase) ||
                        c.Index == s.Index);

                    double? duty = matchingCtrl is not null && TryValid(matchingCtrl.Value, out var dv) ? Math.Round(dv, 0) : null;
                    var fst = _statsTracker.Record($"mb/fan/{node.Identifier}/{s.Identifier}", v, now);
                    var reading = new FanSensorReading(
                        nodeLabel, s.Name, Math.Round(v, 0), duty, HealthState.Healthy,
                        Math.Round(fst.Min ?? v, 0), Math.Round(fst.Max ?? v, 0), Math.Round(fst.Average ?? v, 0),
                        dataSource, "Direct SuperIO Tachometer", role, now);

                    mbFans.Add(reading);
                    globalFans.Add(reading);

                    if (role == "CPU Fan" && v > 0) cpuFanRpm ??= Math.Round(v, 0);
                    else if (role == "CPU OPT" && v > 0) cpuOptRpm ??= Math.Round(v, 0);
                    else if (role == "AIO Pump" && v > 0) aioPumpRpm ??= Math.Round(v, 0);
                }
                else if (s.SensorType == SensorType.Voltage)
                {
                    if (v is <= 0.01 or > 25.0) continue;

                    hasMotherboardSensors = true;
                    string role = ClassifyVoltageRole(s.Name);
                    string reliability = role == "CPU Vcore" && isGenericUnmappedSuperIo
                        ? "Unscaled SuperIO ADC (See CPU SVI2)"
                        : role.StartsWith("+", StringComparison.Ordinal) || role is "CPU Vcore" or "CPU SoC" or "CMOS Battery" or "Standby Rail"
                            ? "SuperIO ADC (Board Scaled)"
                            : "Raw SuperIO ADC Pin";

                    var vst = _statsTracker.Record($"mb/volt/{node.Identifier}/{s.Identifier}", v, now);
                    var state = EvaluateVoltageHealth(role, v);

                    mbVoltages.Add(new VoltageSensorReading(
                        nodeLabel, s.Name, role,
                        Math.Round(v, 3),
                        Math.Round(vst.Min ?? v, 3),
                        Math.Round(vst.Max ?? v, 3),
                        Math.Round(vst.Average ?? v, 3),
                        dataSource, reliability, state, now));

                    if (role == "+12V Rail") rail12V ??= Math.Round(v, 3);
                    else if (role == "+5V Rail") rail5V ??= Math.Round(v, 3);
                    else if (role == "+3.3V Rail")
                    {
                        if (s.Name.Contains("3.3V", StringComparison.OrdinalIgnoreCase) || s.Name.Equals("3VCC", StringComparison.OrdinalIgnoreCase))
                            rail33V = Math.Round(v, 3);
                        else
                            rail33V ??= Math.Round(v, 3);
                    }
                    else if (role == "CPU Vcore") vcoreV ??= Math.Round(v, 3);
                    else if (role == "CPU SoC") vsocV ??= Math.Round(v, 3);
                }
                else if (s.SensorType == SensorType.Power && v > 0.05)
                {
                    mbPowerW = (mbPowerW ?? 0) + Math.Round(v, 2);
                    powerRails.Add(new("Motherboard", s.Name, Math.Round(v, 2), DataProvenance.Measured, dataSource));
                }
            }
        }

        // Fall back to first named temperature only if no explicit "Motherboard" / "SYSTIN" label existed
        if (!boardTemp.HasValue && mbTemps.Count > 0)
            boardTemp = mbTemps.FirstOrDefault(t => t.SensorName.Contains("Temperature #1", StringComparison.OrdinalIgnoreCase))?.CurrentC;

        return new MotherboardMetrics
        {
            BoardName = string.IsNullOrWhiteSpace(hw.Name) ? "Motherboard" : hw.Name,
            SuperIoChipName = superIoChip,
            IsSuperIoDetected = !string.IsNullOrWhiteSpace(superIoChip) || mbTemps.Count > 0 || mbFans.Count > 0 || mbVoltages.Count > 0,
            DataSource = dataSource,
            MotherboardTempC = boardTemp,
            VrmTempC = vrmTemp,
            ChipsetTempC = chipsetTemp,
            CpuFanRpm = cpuFanRpm,
            CpuOptFanRpm = cpuOptRpm,
            AioPumpRpm = aioPumpRpm,
            Rail12V = rail12V,
            Rail5V = rail5V,
            Rail33V = rail33V,
            VcoreV = vcoreV,
            VsocV = vsocV,
            Temperatures = mbTemps,
            Fans = mbFans,
            Voltages = mbVoltages,
            SensorNotes = hasMotherboardSensors
                ? $"Read-only SuperIO telemetry active via {dataSource}. Unlabeled probes reflect raw board inputs."
                : "SuperIO motherboard sensors require Advanced Mode (Administrator + signed PawnIO driver)."
        };
    }

    private CpuMetrics ParseCpuHardware(IHardware hw, List<ISensor> sensors, DateTime now, List<PowerRailReading> powerRails, ref bool cpuGhostZeroDetected)
    {
        double? totalLoad = null, pkgTemp = null, pkgPower = null, corePower = null, socPower = null;
        double perCorePowerSum = 0;
        int perCorePowerCount = 0;
        double? busMhz = null, coreVoltage = null, socVoltage = null, coreVidAvg = null;
        double? pptWatts = null, pptLimit = null, pptPct = null;
        double? tdcAmps = null, tdcLimit = null, tdcPct = null;
        double? edcAmps = null, edcLimit = null, edcPct = null;
        double? thermalLimitDist = null;
        bool? isThermalThrottling = null;

        var coreLoads = new Dictionary<int, double>();
        var coreClocks = new Dictionary<int, double>();
        var coreEffectiveClocks = new Dictionary<int, double>();
        var coreTemps = new Dictionary<int, double>();
        var coreActualVolts = new Dictionary<int, double>();
        var coreVids = new Dictionary<int, double>();
        var ccdTemps = new List<NamedSensorStat>();
        var coreThreadLoads = new Dictionary<int, List<double>>();
        var advancedSensors = new List<NamedSensorStat>();

        foreach (var s in sensors)
        {
            if (!TryValid(s.Value, out var v)) continue;
            string n = s.Name;

            if (s.SensorType == SensorType.Load)
            {
                if (n.Equals("CPU Total", StringComparison.OrdinalIgnoreCase))
                    totalLoad = Math.Round(v, 1);
                else if (n.Contains("PPT", StringComparison.OrdinalIgnoreCase))
                    pptPct = Math.Round(v, 1);
                else if (n.Contains("TDC", StringComparison.OrdinalIgnoreCase))
                    tdcPct = Math.Round(v, 1);
                else if (n.Contains("EDC", StringComparison.OrdinalIgnoreCase))
                    edcPct = Math.Round(v, 1);
                else if (TryParseCoreNumber(n, out var cIdx))
                {
                    // Aggregate SMT/HT sibling threads per physical core (AUD-012) rather than overwriting Thread #1 with Thread #2
                    if (!coreThreadLoads.TryGetValue(cIdx, out var threadList))
                    {
                        threadList = [];
                        coreThreadLoads[cIdx] = threadList;
                    }
                    threadList.Add(Math.Round(v, 1));
                    coreLoads[cIdx] = threadList.Max();
                }
            }
            else if (s.SensorType == SensorType.Temperature)
            {
                // Evaluate Distance to TjMax BEFORE the ghost-zero filter (AUD-011): 0.0 °C distance means active hardware PROCHOT
                if ((n.Contains("Distance to TjMax", StringComparison.OrdinalIgnoreCase) ||
                     n.Contains("Thermal Limit", StringComparison.OrdinalIgnoreCase)) &&
                    v >= 0 && v < 140)
                {
                    thermalLimitDist = Math.Round(v, 1);
                    if (v <= 0.5) isThermalThrottling = true;
                }
                else if (v <= 0.5)
                {
                    cpuGhostZeroDetected = true;
                }
                else if (v < 140)
                {
                    if (n.Contains("CCD", StringComparison.OrdinalIgnoreCase))
                    {
                        var st = _statsTracker.Record($"cpu/ccd/{n}", v, now);
                        ccdTemps.Add(new NamedSensorStat(n, "CCD Thermal", Math.Round(v, 1), st.Min, st.Max, st.Average, "°C", $"LHM {_lhmVersion} (AMD SMU)", "Direct SMU Diode", now));
                    }
                    else if (n.Contains("Package", StringComparison.OrdinalIgnoreCase) ||
                             n.Contains("Tctl", StringComparison.OrdinalIgnoreCase) ||
                             n.Contains("Tdie", StringComparison.OrdinalIgnoreCase) ||
                             n.Contains("Core Average", StringComparison.OrdinalIgnoreCase))
                    {
                        pkgTemp ??= Math.Round(v, 1);
                    }
                    else if (TryParseCoreNumber(n, out var cIdx))
                    {
                        coreTemps[cIdx] = Math.Round(v, 1);
                    }
                }
            }
            else if (s.SensorType == SensorType.Clock && v > 50)
            {
                if (n.Contains("Bus", StringComparison.OrdinalIgnoreCase))
                    busMhz = Math.Round(v, 1);
                else if (n.Contains("Effective", StringComparison.OrdinalIgnoreCase) && TryParseCoreNumber(n, out var effIdx))
                    coreEffectiveClocks[effIdx] = Math.Round(v, 0);
                else if (TryParseCoreNumber(n, out var cIdx))
                    coreClocks[cIdx] = Math.Round(v, 0);
            }
            else if (s.SensorType == SensorType.Power)
            {
                if (v <= 0.05)
                {
                    cpuGhostZeroDetected = true;
                    continue;
                }

                bool isPptLimit = n.Contains("PPT", StringComparison.OrdinalIgnoreCase) && n.Contains("Limit", StringComparison.OrdinalIgnoreCase);
                bool isPptCur = n.Contains("PPT", StringComparison.OrdinalIgnoreCase) && !isPptLimit;
                bool isSoc = n.Contains("SoC", StringComparison.OrdinalIgnoreCase);
                bool isCoresSum = n.Equals("CPU Cores", StringComparison.OrdinalIgnoreCase) || n.Equals("Cores", StringComparison.OrdinalIgnoreCase);
                bool isPrimaryPkg = n.Equals("Package", StringComparison.OrdinalIgnoreCase) ||
                                    n.Equals("CPU Package", StringComparison.OrdinalIgnoreCase) ||
                                    n.Contains("Package", StringComparison.OrdinalIgnoreCase);

                if (isPptLimit)
                {
                    pptLimit = Math.Round(v, 1);
                }
                else if (isPptCur)
                {
                    pptWatts = Math.Round(v, 2);
                }
                else
                {
                    powerRails.Add(new(
                        "CPU",
                        isPrimaryPkg ? n : $"{n} (Sub-rail)",
                        Math.Round(v, 2),
                        DataProvenance.Measured,
                        $"LHM {_lhmVersion} (CPU RAPL/SMU)",
                        IsSubRail: !isPrimaryPkg));

                    if (isPrimaryPkg)
                        pkgPower = Math.Round(v, 2);
                    else if (isSoc)
                        socPower = Math.Round(v, 2);
                    else if (isCoresSum)
                    {
                        corePower = Math.Round(v, 2);
                        pkgPower ??= Math.Round(v, 2);
                    }
                    else if (TryParseCoreNumber(n, out _))
                    {
                        perCorePowerSum += v;
                        perCorePowerCount++;
                    }
                }
            }
            else if (s.SensorType == SensorType.Current && v >= 0)
            {
                if (n.Contains("TDC", StringComparison.OrdinalIgnoreCase))
                {
                    if (n.Contains("Limit", StringComparison.OrdinalIgnoreCase)) tdcLimit = Math.Round(v, 1);
                    else tdcAmps = Math.Round(v, 1);
                }
                else if (n.Contains("EDC", StringComparison.OrdinalIgnoreCase))
                {
                    if (n.Contains("Limit", StringComparison.OrdinalIgnoreCase)) edcLimit = Math.Round(v, 1);
                    else edcAmps = Math.Round(v, 1);
                }
            }
            else if (s.SensorType == SensorType.Voltage && v is > 0.1 and < 3.0)
            {
                // Strictly separate Requested VID vs Actual Measured Voltage (SVI2 TFN / Vcore / SoC)!
                bool isVid = n.Contains("VID", StringComparison.OrdinalIgnoreCase);
                bool isSoc = n.Contains("SoC", StringComparison.OrdinalIgnoreCase);

                if (isVid)
                {
                    if (TryParseCoreNumber(n, out var vIdx))
                        coreVids[vIdx] = Math.Round(v, 3);
                    else
                        coreVidAvg ??= Math.Round(v, 3);
                }
                else if (isSoc)
                {
                    socVoltage ??= Math.Round(v, 3);
                }
                else if (n.Contains("SVI2", StringComparison.OrdinalIgnoreCase) ||
                         (n.Contains("Core", StringComparison.OrdinalIgnoreCase) && !TryParseCoreNumber(n, out _)) ||
                         n.Contains("Vcore", StringComparison.OrdinalIgnoreCase))
                {
                    coreVoltage ??= Math.Round(v, 3);
                }
                else if (TryParseCoreNumber(n, out var cIdx))
                {
                    // Per-core voltage sensor on AMD Zen is typically requested VID unless explicitly labeled SVI2
                    coreVids[cIdx] = Math.Round(v, 3);
                }
            }

            // Record every non-ghost CPU sensor in AdvancedSensors table with Current/Min/Max/Avg
            if (IsMeaningfulAdvancedCpuSensor(s.SensorType, v))
            {
                string unit = UnitForSensorType(s.SensorType);
                var st = _statsTracker.Record($"cpu/raw/{s.SensorType}/{n}", v, now);
                advancedSensors.Add(new NamedSensorStat(
                    n, s.SensorType.ToString(),
                    Math.Round(v, s.SensorType == SensorType.Voltage ? 3 : 1),
                    st.Min, st.Max, st.Average, unit,
                    $"LHM {_lhmVersion}", "CPU MSR / SMU", now));
            }
        }

        if (!corePower.HasValue && perCorePowerCount > 0)
            corePower = Math.Round(perCorePowerSum, 2);

        if (!pkgTemp.HasValue && ccdTemps.Count > 0)
            pkgTemp = ccdTemps.Max(c => c.Current);
        if (!pkgTemp.HasValue && coreTemps.Count > 0)
            pkgTemp = Math.Round(coreTemps.Values.Max(), 1);

        // Do NOT synthesize hardware IsThermalThrottling from pkgTemp >= 95.0 (AUD-011):
        // ThermalThrottlingDetectorService distinguishes confirmed hardware PROCHOT/Distance-to-TjMax
        // from telemetry-inferred SuspectedTelemetry separately.

        // Compute PPT/TDC/EDC percentages when both current and limit exist
        if (!pptPct.HasValue && pptWatts.HasValue && pptLimit is > 0)
            pptPct = Math.Round(pptWatts.Value / pptLimit.Value * 100.0, 1);
        if (!tdcPct.HasValue && tdcAmps.HasValue && tdcLimit is > 0)
            tdcPct = Math.Round(tdcAmps.Value / tdcLimit.Value * 100.0, 1);
        if (!edcPct.HasValue && edcAmps.HasValue && edcLimit is > 0)
            edcPct = Math.Round(edcAmps.Value / edcLimit.Value * 100.0, 1);

        double? avgClock = coreClocks.Count > 0 ? Math.Round(coreClocks.Values.Average(), 0) : null;
        double? avgEffClock = coreEffectiveClocks.Count > 0 ? Math.Round(coreEffectiveClocks.Values.Average(), 0) : null;
        double? boostMax = coreClocks.Count > 0 ? Math.Round(coreClocks.Values.Max(), 0) : null;

        // Documented AMD SVI2 VID=0 ghost register filter:
        // On AMD Zen 2/3/4, SVI2 VID formula is 1.550 - 0.00625 * VID. Reading 0x00 from an inaccessible MSR yields 1.550 V exactly.
        bool isAmdProcessor = hw.Name.Contains("AMD", StringComparison.OrdinalIgnoreCase) ||
                              hw.Name.Contains("Ryzen", StringComparison.OrdinalIgnoreCase) ||
                              hw.Name.Contains("EPYC", StringComparison.OrdinalIgnoreCase) ||
                              hw.Name.Contains("Threadripper", StringComparison.OrdinalIgnoreCase);
        bool allVidZeroGhost = coreVids.Count > 0 && coreVids.Values.All(v => Math.Abs(v - 1.550) < 0.002);
        bool singleVidZeroGhost = (coreVoltage.HasValue && Math.Abs(coreVoltage.Value - 1.550) < 0.002) ||
                                  (socVoltage.HasValue && Math.Abs(socVoltage.Value - 1.550) < 0.002) ||
                                  (coreVidAvg.HasValue && Math.Abs(coreVidAvg.Value - 1.550) < 0.002);
        if (isAmdProcessor && cpuGhostZeroDetected && !pkgTemp.HasValue && !pkgPower.HasValue && !avgClock.HasValue && (allVidZeroGhost || singleVidZeroGhost))
        {
            coreVids.Clear();
            coreActualVolts.Clear();
            coreVoltage = null;
            socVoltage = null;
            coreVidAvg = null;
            advancedSensors.RemoveAll(a => a.Category == "Voltage" && a.Current.HasValue && Math.Abs(a.Current.Value - 1.550) < 0.002);
        }

        if (!coreVidAvg.HasValue && coreVids.Count > 0)
            coreVidAvg = Math.Round(coreVids.Values.Average(), 3);

        var coreIndices = coreLoads.Keys
            .Union(coreClocks.Keys)
            .Union(coreEffectiveClocks.Keys)
            .Union(coreTemps.Keys)
            .Union(coreVids.Keys)
            .OrderBy(x => x)
            .ToList();

        var cores = coreIndices.Select(idx => new CpuCoreMetric(
            idx,
            $"Core #{idx}",
            coreLoads.TryGetValue(idx, out var ld) ? ld : null,
            coreClocks.TryGetValue(idx, out var ck) ? ck : null,
            coreTemps.TryGetValue(idx, out var tp) ? tp : null,
            coreActualVolts.TryGetValue(idx, out var vl) ? vl : null,
            coreEffectiveClocks.TryGetValue(idx, out var ec) ? ec : null,
            coreVids.TryGetValue(idx, out var vd) ? vd : null)).ToList();

        return new CpuMetrics
        {
            Name = hw.Name,
            TotalLoadPercent = totalLoad,
            PackageTemperatureC = pkgTemp,
            CcdTemperatures = ccdTemps,
            PackagePowerWatts = pkgPower,
            CorePowerWatts = corePower,
            SocPowerWatts = socPower,
            PowerProvenance = pkgPower.HasValue ? DataProvenance.Measured : DataProvenance.Unavailable,
            CoreClockAverageMhz = avgClock,
            EffectiveClockAverageMhz = avgEffClock,
            BoostClockMaxMhz = boostMax,
            BusSpeedMhz = busMhz,
            CoreVoltageV = coreVoltage,
            SocVoltageV = socVoltage,
            CoreVidAverageV = coreVidAvg,
            PptWatts = pptWatts,
            PptLimitWatts = pptLimit,
            PptPercent = pptPct,
            TdcAmps = tdcAmps,
            TdcLimitAmps = tdcLimit,
            TdcPercent = tdcPct,
            EdcAmps = edcAmps,
            EdcLimitAmps = edcLimit,
            EdcPercent = edcPct,
            IsThermalThrottling = isThermalThrottling,
            ThermalLimitDistanceC = thermalLimitDist,
            AdvancedSensors = advancedSensors,
            Cores = cores
        };
    }

    private GpuMetrics ParseGpuHardware(IHardware hw, List<ISensor> sensors, int index, List<PowerRailReading> powerRails)
    {
        double? coreLoad = null, memCtrlLoad = null, videoLoad = null;
        double? temp = null, hotspot = null, memTemp = null;
        double? coreClk = null, memClk = null, powerW = null;
        double? fanRpm = null, fanDuty = null;
        double? vramUsed = null, vramTotal = null, vramLoad = null, voltage = null;

        foreach (var s in sensors)
        {
            if (!TryValid(s.Value, out var v)) continue;

            switch (s.SensorType)
            {
                case SensorType.Load:
                    if (s.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase) || s.Name.Contains("D3D 3D", StringComparison.OrdinalIgnoreCase))
                        coreLoad ??= Math.Round(v, 1);
                    else if (s.Name.Contains("Memory Controller", StringComparison.OrdinalIgnoreCase))
                        memCtrlLoad = Math.Round(v, 1);
                    else if (s.Name.Contains("Video", StringComparison.OrdinalIgnoreCase))
                        videoLoad = Math.Round(v, 1);
                    else if (s.Name.Equals("GPU Memory", StringComparison.OrdinalIgnoreCase))
                        vramLoad = Math.Round(v, 1);
                    break;

                case SensorType.Temperature when v is > 0.5 and < 140:
                    if (s.Name.Contains("Hot Spot", StringComparison.OrdinalIgnoreCase))
                        hotspot = Math.Round(v, 1);
                    else if (s.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase))
                        memTemp = Math.Round(v, 1);
                    else if (s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase) || !temp.HasValue)
                        temp = Math.Round(v, 1);
                    break;

                case SensorType.Clock when v > 0:
                    if (s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase))
                        coreClk = Math.Round(v, 0);
                    else if (s.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase))
                        memClk = Math.Round(v, 0);
                    break;

                case SensorType.Power when v > 0.05:
                    bool isPrimaryGpuRail = s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) ||
                                            s.Name.Contains("Total", StringComparison.OrdinalIgnoreCase) ||
                                            s.Name.Contains("Board", StringComparison.OrdinalIgnoreCase) ||
                                            s.Name.Equals("GPU Power", StringComparison.OrdinalIgnoreCase);
                    if (isPrimaryGpuRail || !powerW.HasValue)
                        powerW = Math.Round(v, 2);
                    powerRails.Add(new(
                        $"GPU ({hw.Name})",
                        isPrimaryGpuRail ? s.Name : $"{s.Name} (Sub-rail)",
                        Math.Round(v, 2),
                        DataProvenance.Measured,
                        $"LHM {_lhmVersion} (GPU)",
                        IsSubRail: !isPrimaryGpuRail));
                    break;

                case SensorType.Fan when v >= 0:
                    fanRpm ??= Math.Round(v, 0);
                    break;

                case SensorType.Control when v >= 0:
                    fanDuty ??= Math.Round(v, 0);
                    break;

                case SensorType.SmallData when v >= 0:
                    if (!s.Name.Contains("Shared", StringComparison.OrdinalIgnoreCase))
                    {
                        if (s.Name.Contains("Memory Used", StringComparison.OrdinalIgnoreCase) || s.Name.Contains("D3D Dedicated Memory Used", StringComparison.OrdinalIgnoreCase))
                            vramUsed ??= Math.Round(v, 0);
                        else if (s.Name.Contains("Memory Total", StringComparison.OrdinalIgnoreCase))
                            vramTotal ??= Math.Round(v, 0);
                    }
                    break;

                case SensorType.Voltage when v > 0.05:
                    voltage ??= Math.Round(v, 3);
                    break;
            }
        }

        if (!vramLoad.HasValue && vramUsed.HasValue && vramTotal is > 0)
            vramLoad = Math.Round(vramUsed.Value / vramTotal.Value * 100.0, 1);

        return new GpuMetrics
        {
            Index = index,
            Name = hw.Name,
            Vendor = hw.HardwareType switch
            {
                HardwareType.GpuNvidia => "NVIDIA",
                HardwareType.GpuAmd => "AMD",
                HardwareType.GpuIntel => "Intel",
                _ => DetectVendor(hw.Name)
            },
            IsIntegrated = IsIntegratedGpuName(hw.Name),
            CoreLoadPercent = coreLoad,
            MemoryControllerLoadPercent = memCtrlLoad,
            VideoEngineLoadPercent = videoLoad,
            TemperatureC = temp,
            HotSpotTemperatureC = hotspot,
            MemoryTemperatureC = memTemp,
            CoreClockMhz = coreClk,
            MemoryClockMhz = memClk,
            PowerWatts = powerW,
            PowerProvenance = powerW.HasValue ? DataProvenance.Measured : DataProvenance.Unavailable,
            FanSpeedRpm = fanRpm,
            FanDutyPercent = fanDuty,
            VramUsedMb = vramUsed,
            VramTotalMb = vramTotal,
            VramLoadPercent = vramLoad,
            CoreVoltageV = voltage
        };
    }

    private static IReadOnlyList<StorageDriveInfo> MergeStorageWithLiveSensors(
        IReadOnlyList<StorageDriveInfo> smartDrives,
        List<(string Name, double? TempC, double? ReadMb, double? WriteMb, double? ActivityPct, double? RemainingLifePct, double? DataWrittenGb, double? DataReadGb)> liveSensors)
    {
        if (smartDrives.Count == 0 && liveSensors.Count > 0)
        {
            return liveSensors.Select((s, i) => new StorageDriveInfo
            {
                DiskIndex = i,
                DeviceId = $@"\\.\PhysicalDrive{i}",
                Manufacturer = Core.Parsers.SmartCtlJsonParser.InferManufacturerFromModel(s.Name),
                Model = s.Name,
                TemperatureC = s.TempC,
                ReadRateMbPerSec = s.ReadMb,
                WriteRateMbPerSec = s.WriteMb,
                ActivityPercent = s.ActivityPct,
                HealthRemainingPercent = s.RemainingLifePct,
                WearLevelUsedPercent = s.RemainingLifePct.HasValue ? Math.Clamp(100 - s.RemainingLifePct.Value, 0, 100) : null,
                TotalBytesWritten = s.DataWrittenGb.HasValue ? (long)(s.DataWrittenGb.Value * 1024 * 1024 * 1024) : null,
                TotalBytesRead = s.DataReadGb.HasValue ? (long)(s.DataReadGb.Value * 1024 * 1024 * 1024) : null,
                SmartSource = "LibreHardwareMonitor",
                HealthState = s.TempC is >= 70 ? HealthState.Warning : HealthState.Healthy,
                HealthSummary = "Monitored via LibreHardwareMonitor storage sensors"
            }).ToList();
        }

        var result = new List<StorageDriveInfo>(smartDrives.Count);
        for (int i = 0; i < smartDrives.Count; i++)
        {
            var d = smartDrives[i];
            var match = liveSensors.FirstOrDefault(l =>
                l.Name.Contains(d.Model, StringComparison.OrdinalIgnoreCase) ||
                d.Model.Contains(l.Name, StringComparison.OrdinalIgnoreCase));

            if (string.IsNullOrEmpty(match.Name) && i < liveSensors.Count)
                match = liveSensors[i];

            if (string.IsNullOrEmpty(match.Name))
            {
                result.Add(d);
                continue;
            }

            double? healthRem = d.HealthRemainingPercent ?? match.RemainingLifePct;
            double? wearUsed = d.WearLevelUsedPercent ?? (healthRem.HasValue ? Math.Clamp(100 - healthRem.Value, 0, 100) : null);

            result.Add(d with
            {
                TemperatureC = d.TemperatureC ?? match.TempC,
                ReadRateMbPerSec = match.ReadMb ?? d.ReadRateMbPerSec,
                WriteRateMbPerSec = match.WriteMb ?? d.WriteRateMbPerSec,
                ActivityPercent = match.ActivityPct ?? d.ActivityPercent,
                HealthRemainingPercent = healthRem,
                WearLevelUsedPercent = wearUsed,
                TotalBytesWritten = d.TotalBytesWritten ?? (match.DataWrittenGb.HasValue ? (long)(match.DataWrittenGb.Value * 1024 * 1024 * 1024) : null),
                TotalBytesRead = d.TotalBytesRead ?? (match.DataReadGb.HasValue ? (long)(match.DataReadGb.Value * 1024 * 1024 * 1024) : null)
            });
        }

        return result;
    }

    private BatteryMetrics BuildBatteryMetrics(
        string? lhmName,
        double? lhmVoltage,
        double? lhmChargeRateW,
        double? lhmDischargeRateW,
        double? lhmLevel,
        double? lhmTemp,
        double? lhmDesignMwh,
        double? lhmFullMwh,
        double? lhmRemainMwh)
    {
        var winPower = Win32NativeApi.TryGetPowerStatus();
        bool noSystemBatteryFlag = winPower.HasValue && (winPower.Value.BatteryFlag & 128) != 0;
        bool? acConnected = winPower.HasValue && winPower.Value.ACLineStatus != 255 ? winPower.Value.ACLineStatus == 1 : null;

        bool isUps = _wmiMeta.HasExternalUps ||
                     WmiHardwareInventoryService.IsUpsIndicator(lhmName) ||
                     WmiHardwareInventoryService.IsUpsIndicator(_wmiMeta.BatteryName);
        bool hasBattery = (!noSystemBatteryFlag &&
                          (lhmName is not null || _wmiMeta.BatteryName is not null ||
                           (winPower.HasValue && winPower.Value.BatteryLifePercent <= 100))) || isUps;

        if (!hasBattery)
        {
            return new BatteryMetrics
            {
                HasBattery = false,
                IsUpsDevice = false,
                PowerBackupKind = PowerBackupSourceKind.None,
                Name = "No Internal Battery or UPS Detected",
                StatusText = acConnected == true ? "AC Power (Desktop)" : "No Battery / UPS",
                IsAcConnected = acConnected,
                HealthState = HealthState.Unknown,
                Notes = "This system does not report an internal ACPI battery or connected USB/HID UPS (normal for AC desktop workstations)."
            };
        }

        if ((DateTime.UtcNow - _lastWmiBatteryUtc).TotalSeconds >= 5.0 || _lastWmiBatteryUtc == DateTime.MinValue)
        {
            _cachedWmiBattery = WmiHardwareInventoryService.QueryLiveWmiBatteryStatus();
            _lastWmiBatteryUtc = DateTime.UtcNow;
        }
        var (wmiVolt, wmiRem, wmiChargeW, wmiDischargeW, wmiCharging, wmiDischarging) = _cachedWmiBattery;

        double? chargePct = lhmLevel ?? (winPower.HasValue && winPower.Value.BatteryLifePercent <= 100 ? winPower.Value.BatteryLifePercent : null);
        double? designCap = lhmDesignMwh ?? _wmiMeta.BatteryDesignCapacityMwh;
        double? fullCap = lhmFullMwh ?? _wmiMeta.BatteryFullChargeCapacityMwh;
        double? remCap = lhmRemainMwh ?? wmiRem;
        double? healthPct = (designCap is > 0 && fullCap is > 0) ? Math.Clamp(Math.Round(fullCap.Value / designCap.Value * 100.0, 1), 0, 100) : null;
        double? wearPct = healthPct.HasValue ? Math.Round(100.0 - healthPct.Value, 1) : null;
        double? chargeW = lhmChargeRateW ?? wmiChargeW;
        double? dischargeW = lhmDischargeRateW ?? wmiDischargeW;

        TimeSpan? estRuntime = null;
        if (winPower.HasValue && winPower.Value.BatteryLifeTime > 0)
            estRuntime = TimeSpan.FromSeconds(winPower.Value.BatteryLifeTime);
        else if (remCap is > 0 && dischargeW is > 0.5)
            estRuntime = TimeSpan.FromHours((remCap.Value / 1000.0) / dischargeW.Value);

        string status = (wmiCharging, wmiDischarging, acConnected, chargePct) switch
        {
            (true, _, _, _) => "Charging",
            (_, true, _, _) => "Discharging",
            (_, _, true, >= 99) => "Fully Charged (AC)",
            (_, _, true, _) => "Plugged In",
            (_, _, false, _) => "On Battery",
            _ => "Active"
        };

        var state = wearPct switch
        {
            >= 55 => HealthState.Critical,
            >= 35 => HealthState.Warning,
            not null => HealthState.Healthy,
            _ => HealthState.Unknown
        };

        return new BatteryMetrics
        {
            HasBattery = true,
            IsUpsDevice = isUps,
            PowerBackupKind = isUps ? PowerBackupSourceKind.ExternalUps : PowerBackupSourceKind.InternalBattery,
            Name = lhmName ?? _wmiMeta.UpsName ?? _wmiMeta.BatteryName ?? (isUps ? "External UPS Device" : "Internal Battery"),
            Manufacturer = _wmiMeta.BatteryManufacturer ?? "N/A",
            Chemistry = _wmiMeta.BatteryChemistry ?? "N/A",
            StatusText = status,
            IsAcConnected = acConnected,
            ChargePercent = chargePct,
            DesignCapacityMwh = designCap,
            FullChargeCapacityMwh = fullCap,
            RemainingCapacityMwh = remCap,
            WearLevelPercent = wearPct,
            HealthPercent = healthPct,
            VoltageV = lhmVoltage ?? wmiVolt,
            ChargeRateWatts = chargeW,
            DischargeRateWatts = dischargeW,
            EstimatedRuntimeRemaining = estRuntime,
            CycleCount = _wmiMeta.BatteryCycleCount,
            TemperatureC = lhmTemp,
            HealthState = state
        };
    }

    public static PowerMetrics BuildPowerMetrics(
        CpuMetrics cpu,
        IReadOnlyList<GpuMetrics> gpus,
        double? dramW,
        double? psuW,
        BatteryMetrics battery,
        RamMetrics ram,
        IReadOnlyList<StorageDriveInfo> drives,
        List<PowerRailReading> rails,
        AppSettings settings,
        string? activePowerPlanOverride = null) =>
        BuildPowerMetrics(cpu, gpus, dramW, null, null, psuW, battery, ram, drives, rails, settings, activePowerPlanOverride);

    public static PowerMetrics BuildPowerMetrics(
        CpuMetrics cpu,
        IReadOnlyList<GpuMetrics> gpus,
        double? dramW,
        double? motherboardW,
        double? storageW,
        double? psuW,
        BatteryMetrics battery,
        RamMetrics ram,
        IReadOnlyList<StorageDriveInfo> drives,
        List<PowerRailReading> rails,
        AppSettings settings,
        string? activePowerPlanOverride = null)
    {
        var dedupedRails = rails
            .GroupBy(r => (r.Component, r.SensorName))
            .Select(g => g.First())
            .ToList();

        var discreteGpusWithPower = gpus.Where(g => !g.IsIntegrated && g.PowerWatts is > 0.05).ToList();
        var integratedGpusWithPower = gpus.Where(g => g.IsIntegrated && g.PowerWatts is > 0.05).ToList();
        var allGpusWithPower = gpus.Where(g => g.PowerWatts is > 0.05).ToList();

        double? gpuTotalW = allGpusWithPower.Count > 0 ? Math.Round(allGpusWithPower.Sum(g => g.PowerWatts!.Value), 2) : null;
        double? nonOverlappingGpuW = cpu.PackagePowerWatts is > 0.05
            ? (discreteGpusWithPower.Count > 0 ? Math.Round(discreteGpusWithPower.Sum(g => g.PowerWatts!.Value), 2) : null)
            : gpuTotalW;

        var measuredParts = new List<string>();
        double measuredSum = 0;
        if (cpu.PackagePowerWatts is > 0.05)
        {
            measuredSum += cpu.PackagePowerWatts.Value;
            measuredParts.Add($"CPU {cpu.PackagePowerWatts.Value:F1}W");
        }
        if (nonOverlappingGpuW is > 0.05)
        {
            measuredSum += nonOverlappingGpuW.Value;
            measuredParts.Add($"GPU {nonOverlappingGpuW.Value:F1}W");
        }
        if (dramW is > 0.05)
        {
            measuredSum += dramW.Value;
            measuredParts.Add($"DRAM {dramW.Value:F1}W");
        }
        if (motherboardW is > 0.05)
        {
            measuredSum += motherboardW.Value;
            measuredParts.Add($"Board {motherboardW.Value:F1}W");
        }
        if (storageW is > 0.05)
        {
            measuredSum += storageW.Value;
            measuredParts.Add($"Storage {storageW.Value:F1}W");
        }

        double? measuredComponentSum = measuredParts.Count > 0 ? Math.Round(measuredSum, 2) : null;
        string igpuOverlapNote = (cpu.PackagePowerWatts is > 0.05 && integratedGpusWithPower.Count > 0)
            ? " (iGPU excluded from sum because it is included inside CPU Package RAPL)"
            : string.Empty;
        string measuredSummary = measuredParts.Count > 0
            ? $"Measured rails: {string.Join(" + ", measuredParts)}{igpuOverlapNote}."
            : "No non-overlapping hardware component power rails exposed (CPU RAPL requires Admin + PawnIO).";

        if (battery.DischargeRateWatts is > 0.05)
            dedupedRails.Add(new("Battery (DC System Draw)", "Discharge Rate", battery.DischargeRateWatts, DataProvenance.Measured, "ACPI Battery Controller"));
        if (battery.ChargeRateWatts is > 0.05)
            dedupedRails.Add(new("Battery (Charging)", "Charge Rate", battery.ChargeRateWatts, DataProvenance.Measured, "ACPI Battery Controller"));

        // 1. Direct Wall / Total System Power (STRICTLY PSU sensor or DC battery discharge — never fabricated!)
        double? wallPowerW = null;
        DataProvenance wallProv = DataProvenance.Unavailable;
        string wallNote;
        if (psuW is > 0.05)
        {
            wallPowerW = psuW;
            wallProv = DataProvenance.Measured;
            wallNote = "Directly measured from hardware PSU telemetry sensor.";
        }
        else if (battery.HasBattery && battery.IsAcConnected == false && battery.DischargeRateWatts is > 0.05)
        {
            wallPowerW = battery.DischargeRateWatts;
            wallProv = DataProvenance.Measured;
            wallNote = "Directly measured total DC system draw from ACPI battery controller.";
        }
        else
        {
            wallNote = "Unavailable — no hardware PSU power meter or active DC battery discharge rail detected.";
        }

        // 2. Estimated System Power — ONLY computed when CPU package power is actually measured
        double? estSystemW = null;
        DataProvenance sysProv;
        bool isIncomplete = false;
        string methodology;

        if (wallPowerW.HasValue)
        {
            sysProv = DataProvenance.Measured;
            methodology = wallNote;
        }
        else if (cpu.PackagePowerWatts is > 0.05 && measuredComponentSum.HasValue && settings.EnableEstimatedPowerFallback)
        {
            int dimmCount = Math.Max(1, ram.Modules.Count);
            int ssdCount = drives.Count(d => d.MediaKind is StorageMediaKind.NvmeSsd or StorageMediaKind.SataSsd);
            int hddCount = drives.Count(d => d.MediaKind == StorageMediaKind.Hdd);
            double dramEst = dramW is > 0.05 ? 0 : dimmCount * 3.0;
            double storageEst = storageW is > 0.05 ? 0 : (ssdCount * 3.5) + (hddCount * 6.5);
            double boardEst = motherboardW is > 0.05 ? 0 : (battery.HasBattery ? 6.0 : 18.0);
            double overhead = Math.Round(dramEst + storageEst + boardEst, 1);

            estSystemW = Math.Round(measuredComponentSum.Value + overhead, 1);
            sysProv = DataProvenance.Estimated;
            methodology = $"ESTIMATED (not wall AC): Measured rails ({measuredComponentSum.Value:F1} W) + platform baseline ({boardEst:F0}W board/VRM + {dramEst:F0}W RAM + {storageEst:F1}W storage).";
            if (overhead > 0)
                dedupedRails.Add(new("System Platform Overhead", "Board / VRM / Storage / Unmetered RAM", overhead, DataProvenance.Estimated, "Transparent Platform Baseline Model"));
        }
        else if (measuredComponentSum.HasValue)
        {
            sysProv = DataProvenance.Measured;
            isIncomplete = cpu.PackagePowerWatts is null;
            methodology = cpu.PackagePowerWatts is null
                ? $"INCOMPLETE — Partial hardware telemetry ({measuredSummary}) — total system power cannot be estimated without measured CPU package power (run as Admin + PawnIO)."
                : $"{measuredSummary} System total estimation is disabled in Settings.";
        }
        else
        {
            sysProv = DataProvenance.Unavailable;
            isIncomplete = true;
            methodology = "No direct hardware power rails exposed (CPU RAPL / motherboard power sensors typically require Administrator + PawnIO driver).";
        }

        return new PowerMetrics
        {
            CpuPackageWatts = cpu.PackagePowerWatts,
            CpuPowerProvenance = cpu.PackagePowerWatts is > 0.05 ? DataProvenance.Measured : DataProvenance.Unavailable,
            GpuTotalWatts = gpuTotalW,
            GpuPowerProvenance = gpuTotalW is > 0.05 ? DataProvenance.Measured : DataProvenance.Unavailable,
            DramWatts = dramW is > 0.05 ? dramW : null,
            DramPowerProvenance = dramW is > 0.05 ? DataProvenance.Measured : DataProvenance.Unavailable,
            MotherboardWatts = motherboardW is > 0.05 ? motherboardW : null,
            StorageWatts = storageW is > 0.05 ? storageW : null,
            BatteryDischargeWatts = battery.DischargeRateWatts,
            BatteryChargeWatts = battery.ChargeRateWatts,
            BatteryPowerProvenance = (battery.DischargeRateWatts is > 0.05 || battery.ChargeRateWatts is > 0.05) ? DataProvenance.Measured : DataProvenance.Unavailable,
            PsuMeasuredWatts = psuW is > 0.05 ? psuW : null,
            PsuPowerProvenance = psuW is > 0.05 ? DataProvenance.Measured : DataProvenance.Unavailable,
            WallPowerWatts = wallPowerW,
            WallPowerProvenance = wallProv,
            WallPowerNote = wallNote,
            MeasuredComponentSumWatts = measuredComponentSum,
            MeasuredComponentSummary = measuredSummary,
            EstimatedSystemWatts = estSystemW,
            SystemTotalProvenance = sysProv,
            IsEstimateIncomplete = isIncomplete,
            EstimationMethodology = methodology,
            ActivePowerPlan = activePowerPlanOverride ?? Win32NativeApi.TryGetActivePowerPlanName(),
            IsOnAcPower = battery.IsAcConnected,
            Rails = dedupedRails
        };
    }

    private static string ClassifyMotherboardTempRole(string name)
    {
        if (name.Contains("VRM", StringComparison.OrdinalIgnoreCase) || name.Contains("MOS", StringComparison.OrdinalIgnoreCase))
            return "VRM / MOS";
        if (name.Contains("Chipset", StringComparison.OrdinalIgnoreCase) || name.Contains("PCH", StringComparison.OrdinalIgnoreCase))
            return "Chipset";
        if (name.Contains("Motherboard", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Mainboard", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("System", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("SYSTIN", StringComparison.OrdinalIgnoreCase))
            return "Motherboard";
        if (name.Contains("CPU", StringComparison.OrdinalIgnoreCase))
            return "CPU Socket";
        return "Board Probe";
    }

    private static string ClassifyFanRole(string name)
    {
        if (name.Contains("OPT", StringComparison.OrdinalIgnoreCase)) return "CPU OPT";
        if (name.Contains("AIO", StringComparison.OrdinalIgnoreCase) || name.Contains("Pump", StringComparison.OrdinalIgnoreCase)) return "AIO Pump";
        if (name.Contains("CPU", StringComparison.OrdinalIgnoreCase)) return "CPU Fan";
        if (name.Contains("Chassis", StringComparison.OrdinalIgnoreCase) || name.Contains("CHA", StringComparison.OrdinalIgnoreCase) || name.Contains("System", StringComparison.OrdinalIgnoreCase))
            return "Chassis Fan";
        return "System Fan";
    }

    /// <summary>
    /// Identifies static firmware thermal thresholds, limits, and headroom deltas that LHM emits
    /// as SensorType.Temperature (e.g. NVMe Warning/Critical Temperature, DIMM Thermal Sensor High Limit,
    /// CPU Distance to TjMax) so they never pollute live system temperature lists or peak temperature.
    /// </summary>
    public static bool IsNonLiveTemperatureSensor(string? sensorName)
    {
        if (string.IsNullOrWhiteSpace(sensorName)) return false;
        return sensorName.Contains("Warning Temperature", StringComparison.OrdinalIgnoreCase) ||
               sensorName.Contains("Critical Temperature", StringComparison.OrdinalIgnoreCase) ||
               sensorName.Contains("Distance to TjMax", StringComparison.OrdinalIgnoreCase) ||
               sensorName.Contains("Thermal Limit", StringComparison.OrdinalIgnoreCase) ||
               sensorName.Contains("High Limit", StringComparison.OrdinalIgnoreCase) ||
               sensorName.Contains("Low Limit", StringComparison.OrdinalIgnoreCase) ||
               sensorName.Contains("Critical Limit", StringComparison.OrdinalIgnoreCase) ||
               sensorName.Contains("Threshold", StringComparison.OrdinalIgnoreCase) ||
               sensorName.Equals("TjMax", StringComparison.OrdinalIgnoreCase) ||
               sensorName.Contains("TjMax -", StringComparison.OrdinalIgnoreCase) ||
               sensorName.Contains("Temperature offset", StringComparison.OrdinalIgnoreCase) ||
               sensorName.Contains("Temperature Sensor Resolution", StringComparison.OrdinalIgnoreCase) ||
               sensorName.Contains("Temperature slope", StringComparison.OrdinalIgnoreCase);
    }

    public static string ClassifyVoltageRole(string name)
    {
        if (name.Contains("12V", StringComparison.OrdinalIgnoreCase)) return "+12V Rail";
        if (name.Contains("5V", StringComparison.OrdinalIgnoreCase) && !name.Contains("SB", StringComparison.OrdinalIgnoreCase) && !name.Contains("Standby", StringComparison.OrdinalIgnoreCase)) return "+5V Rail";
        if (name.Contains("3.3V", StringComparison.OrdinalIgnoreCase) || name.Equals("3VCC", StringComparison.OrdinalIgnoreCase) || name.Equals("AVCC", StringComparison.OrdinalIgnoreCase))
            return "+3.3V Rail";
        if (name.Contains("VCore", StringComparison.OrdinalIgnoreCase) || name.Equals("CPU VCore", StringComparison.OrdinalIgnoreCase)) return "CPU Vcore";
        if (name.Contains("SoC", StringComparison.OrdinalIgnoreCase)) return "CPU SoC";
        if (name.Contains("VBAT", StringComparison.OrdinalIgnoreCase) || name.Contains("Battery", StringComparison.OrdinalIgnoreCase)) return "CMOS Battery";
        if (name.Contains("3VSB", StringComparison.OrdinalIgnoreCase) || name.Contains("5VSB", StringComparison.OrdinalIgnoreCase) || name.Contains("Standby", StringComparison.OrdinalIgnoreCase)) return "Standby Rail";
        return "Board Rail";
    }

    private static HealthState EvaluateVoltageHealth(string role, double volts)
    {
        double? nominal = role switch
        {
            "+12V Rail" => 12.0,
            "+5V Rail" => 5.0,
            "+3.3V Rail" => 3.3,
            _ => null
        };
        if (!nominal.HasValue) return HealthState.Healthy;
        double dev = Math.Abs(volts - nominal.Value) / nominal.Value;
        return dev > 0.10 ? HealthState.Critical : dev > 0.05 ? HealthState.Warning : HealthState.Healthy;
    }

    private static bool IsMeaningfulAdvancedCpuSensor(SensorType type, double value) => type switch
    {
        SensorType.Temperature => value is > 0.5 and < 140,
        SensorType.Power => value > 0.05,
        SensorType.Clock => value > 50,
        SensorType.Voltage => value is > 0.1 and < 3.0,
        SensorType.Current => value >= 0,
        SensorType.Load => value >= 0,
        _ => false
    };

    private static string UnitForSensorType(SensorType type) => type switch
    {
        SensorType.Temperature => "°C",
        SensorType.Power => "W",
        SensorType.Clock => "MHz",
        SensorType.Voltage => "V",
        SensorType.Current => "A",
        SensorType.Load => "%",
        SensorType.Fan => "RPM",
        _ => string.Empty
    };

    private static IEnumerable<NetworkAdapterMetric> ReadOperationalNetworkAdapters()
    {
        var list = new List<NetworkAdapterMetric>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;
                if (nic.OperationalStatus != OperationalStatus.Up)
                    continue;
                long? mbps = nic.Speed is > 0 and < 1_000_000_000_000 ? nic.Speed / 1_000_000 : null;
                list.Add(new NetworkAdapterMetric(nic.Name, null, null, mbps, true));
            }
        }
        catch { }

        return list;
    }

    private static bool TryValid(float? v, out double result)
    {
        if (v.HasValue && !float.IsNaN(v.Value) && !float.IsInfinity(v.Value))
        {
            result = v.Value;
            return true;
        }

        result = 0;
        return false;
    }

    private static bool TryParseCoreNumber(string sensorName, out int coreIdx)
    {
        coreIdx = 0;
        var hashIdx = sensorName.IndexOf('#');
        if (hashIdx < 0 || hashIdx + 1 >= sensorName.Length) return false;
        int end = hashIdx + 1;
        while (end < sensorName.Length && char.IsDigit(sensorName[end])) end++;
        return end > hashIdx + 1 && int.TryParse(sensorName[(hashIdx + 1)..end], out coreIdx);
    }

    private static string DetectVendor(string name)
    {
        if (name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || name.Contains("GeForce", StringComparison.OrdinalIgnoreCase) || name.Contains("RTX", StringComparison.OrdinalIgnoreCase))
            return "NVIDIA";
        if (name.Contains("AMD", StringComparison.OrdinalIgnoreCase) || name.Contains("Radeon", StringComparison.OrdinalIgnoreCase))
            return "AMD";
        if (name.Contains("Intel", StringComparison.OrdinalIgnoreCase))
            return "Intel";
        return "GPU";
    }

    private static bool IsIntegratedGpuName(string name) =>
        name.Contains("Intel", StringComparison.OrdinalIgnoreCase) && !name.Contains("Arc A", StringComparison.OrdinalIgnoreCase) && !name.Contains("Arc B", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Radeon(TM) Graphics", StringComparison.OrdinalIgnoreCase)
        || name.Contains("UHD", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Iris", StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_syncLock)
        {
            try { _computer?.Close(); } catch { }
            _computer = null;
            _lhmOpened = false;
        }
        try { _nvml.Dispose(); } catch { }
        try { _pollGate.Dispose(); } catch { }
    }

    private sealed class UpdateVisitor : IVisitor
    {
        private readonly bool _includeStorage;
        private readonly bool _includeSlowHardware;
        private readonly IReadOnlyList<string>? _skipHddModels;

        public UpdateVisitor(bool includeStorage, bool includeSlowHardware = true, IReadOnlyList<string>? skipHddModels = null)
        {
            _includeStorage = includeStorage;
            _includeSlowHardware = includeSlowHardware;
            _skipHddModels = skipHddModels;
        }

        public void VisitComputer(IComputer computer) => computer.Traverse(this);
        public void VisitHardware(IHardware hardware)
        {
            // Throttle slow-changing Network & Memory LHM hardware enumerations (Win32 GlobalMemoryStatusEx provides instant 1Hz RAM usage)
            if (!_includeSlowHardware && hardware.HardwareType is HardwareType.Network or HardwareType.Memory)
                return;

            if (hardware.HardwareType == HardwareType.Storage)
            {
                if (!_includeStorage)
                    return;

                // Protect idle/standby mechanical HDDs from background LHM ATA/SCSI SMART wake-ups
                // (smartctl -n standby handles HDD SMART polling safely without spinning up parked platters).
                if (_skipHddModels is { Count: > 0 } &&
                    _skipHddModels.Any(m =>
                        hardware.Name.Contains(m, StringComparison.OrdinalIgnoreCase) ||
                        m.Contains(hardware.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    return;
                }
            }

            try
            {
                hardware.Update();
                foreach (var sub in hardware.SubHardware)
                {
                    try { sub.Update(); } catch { }
                }
            }
            catch
            {
                // Isolate disconnected/transient hardware errors so remaining sensors keep updating
            }
        }
        public void VisitSensor(ISensor sensor) { }
        public void VisitParameter(IParameter parameter) { }
    }
}
