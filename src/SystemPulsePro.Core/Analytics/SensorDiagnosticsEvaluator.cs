using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Analytics;

public sealed record SensorDiagnosticContext(
    bool IsElevated,
    bool IsPawnIoInstalled,
    bool LhmOpened,
    string? LhmFailureReason,
    bool CpuGhostZeroDetected,
    bool HasMotherboardOrSuperIoSensors,
    bool IsDiskSpdAvailable,
    string? DiskSpdPath,
    SmartCtlProbeDiagnostics SmartCtlDiagnostics,
    PawnIoDiagnosticInfo? PawnIoDiagnostics = null,
    DateTime? SnapshotUtc = null,
    bool IsSnapshotStale = false,
    bool IsTemporarilySuspended = false,
    string LibreHardwareMonitorVersion = "0.9.6",
    bool NvmlLoaded = false,
    Func<string, DateTime?>? LastSuccessLookup = null,
    Func<string, bool>? IsStaleLookup = null);

public static class SensorDiagnosticsEvaluator
{
    public static IReadOnlyList<SensorDiagnosticEntry> Evaluate(
        HardwareSnapshot snapshot,
        SensorDiagnosticContext ctx,
        TemperatureUnit tempUnit = TemperatureUnit.Celsius)
    {
        var list = new List<SensorDiagnosticEntry>(20);
        var nowUtc = ctx.SnapshotUtc ?? snapshot.TimestampUtc;
        DateTime? LastOk(string key) => ctx.LastSuccessLookup?.Invoke(key);
        bool IsStale(string key) => ctx.IsSnapshotStale || (ctx.IsStaleLookup?.Invoke(key) ?? false);

        var pawnState = ctx.PawnIoDiagnostics?.State ?? (ctx.IsPawnIoInstalled
            ? (ctx.IsElevated ? PawnIoDriverState.RunningAccessible : PawnIoDriverState.RunningInsufficientPermissions)
            : PawnIoDriverState.NotInstalled);

        // 1. CPU Utilization
        if (snapshot.Cpu.TotalLoadPercent.HasValue && !IsStale("cpu/load"))
        {
            list.Add(new(
                "CPU",
                "CPU Total Utilization",
                $"{snapshot.Cpu.TotalLoadPercent.Value:F1}%",
                SensorAvailabilityReason.Available,
                "Live reading from LibreHardwareMonitor / Win32 GetSystemTimes.",
                "No action needed.",
                null,
                "Win32 / LHM",
                LastOk("cpu/load") ?? nowUtc));
        }
        else if (IsStale("cpu/load"))
        {
            list.Add(new(
                "CPU",
                "CPU Total Utilization",
                "N/A (Stale)",
                SensorAvailabilityReason.StaleReading,
                "CPU utilization has not refreshed within the expected polling window.",
                "Click Refresh Now or resume monitoring if paused.",
                null,
                "Win32 / LHM",
                LastOk("cpu/load"),
                IsStale: true));
        }
        else
        {
            list.Add(new(
                "CPU",
                "CPU Total Utilization",
                "N/A",
                ctx.IsTemporarilySuspended ? SensorAvailabilityReason.TemporarilyUnavailable : SensorAvailabilityReason.SensorReadFailure,
                ctx.IsTemporarilySuspended
                    ? "Telemetry is temporarily paused across sleep/resume."
                    : "CPU utilization delta could not be sampled on the initial tick.",
                "Wait for the next polling tick or click Refresh Now.",
                null,
                "Win32 / LHM",
                LastOk("cpu/load")));
        }

        // 2. CPU Package Temperature (Tctl/Tdie)
        if (snapshot.Cpu.PackageTemperatureC.HasValue && !IsStale("cpu/temp"))
        {
            string ccdNote = snapshot.Cpu.CcdTemperatures.Count > 0
                ? $" · {snapshot.Cpu.CcdTemperatures.Count} CCD sensor(s)"
                : string.Empty;
            list.Add(new(
                "CPU",
                "CPU Package Temperature",
                MetricFormatter.FormatTemperature(snapshot.Cpu.PackageTemperatureC, tempUnit),
                SensorAvailabilityReason.Available,
                $"Measured directly from CPU thermal MSR / AMD SMU Tctl/Tdie register{ccdNote}.",
                "No action needed.",
                null,
                $"LHM {ctx.LibreHardwareMonitorVersion} + PawnIO",
                LastOk("cpu/temp") ?? nowUtc));
        }
        else
        {
            list.Add(ClassifyKernelSensor(
                "CPU",
                "CPU Package Temperature",
                "CPU thermal MSR / AMD SMU Tctl/Tdie sensor",
                "cpu/temp",
                pawnState,
                ctx,
                LastOk("cpu/temp"),
                IsStale("cpu/temp")));
        }

        // 3. CPU Package Power (RAPL / SMU) & PPT/TDC/EDC
        if (snapshot.Cpu.PackagePowerWatts.HasValue && !IsStale("cpu/power"))
        {
            string pptNote = snapshot.Cpu.PptWatts.HasValue ? $" · PPT {snapshot.Cpu.PptWatts:F1} W" : string.Empty;
            list.Add(new(
                "CPU",
                "CPU Package Power (RAPL/SMU)",
                $"{snapshot.Cpu.PackagePowerWatts.Value:F1} W",
                SensorAvailabilityReason.Available,
                $"Measured directly from hardware CPU package energy counter{pptNote}.",
                "No action needed.",
                null,
                $"LHM {ctx.LibreHardwareMonitorVersion} + PawnIO",
                LastOk("cpu/power") ?? nowUtc));
        }
        else
        {
            list.Add(ClassifyKernelSensor(
                "CPU",
                "CPU Package Power (RAPL/SMU)",
                "CPU RAPL / AMD SMU package power register",
                "cpu/power",
                pawnState,
                ctx,
                LastOk("cpu/power"),
                IsStale("cpu/power")));
        }

        // 4. CPU Per-Core Clocks, Effective Clocks & Voltages/VID
        if (snapshot.Cpu.CoreClockAverageMhz.HasValue && !IsStale("cpu/clock"))
        {
            string effNote = snapshot.Cpu.EffectiveClockAverageMhz.HasValue
                ? $" (Eff: {snapshot.Cpu.EffectiveClockAverageMhz:F0} MHz)"
                : string.Empty;
            list.Add(new(
                "CPU",
                "CPU Per-Core Clocks & Voltage/VID",
                $"{snapshot.Cpu.CoreClockAverageMhz.Value:F0} MHz{effNote}",
                SensorAvailabilityReason.Available,
                "Live per-core frequency and voltage/VID telemetry active.",
                "No action needed.",
                null,
                $"LHM {ctx.LibreHardwareMonitorVersion} + PawnIO",
                LastOk("cpu/clock") ?? nowUtc));
        }
        else
        {
            list.Add(ClassifyKernelSensor(
                "CPU",
                "CPU Per-Core Clocks & Voltage/VID",
                "Per-core APERF/MPERF clock & SVI2/VID voltage registers",
                "cpu/clock",
                pawnState,
                ctx,
                LastOk("cpu/clock"),
                IsStale("cpu/clock")));
        }

        // 5. AMD PPT / TDC / EDC Telemetry
        bool isAmdCpu = snapshot.Cpu.Vendor.Contains("AMD", StringComparison.OrdinalIgnoreCase) ||
                        snapshot.Cpu.Name.Contains("Ryzen", StringComparison.OrdinalIgnoreCase);
        if (snapshot.Cpu.PptWatts.HasValue || snapshot.Cpu.TdcAmps.HasValue || snapshot.Cpu.EdcAmps.HasValue)
        {
            list.Add(new(
                "CPU",
                "CPU PPT / TDC / EDC Telemetry",
                $"PPT {MetricFormatter.FormatNullable(snapshot.Cpu.PptWatts, "W")} · TDC {MetricFormatter.FormatNullable(snapshot.Cpu.TdcAmps, "A")} · EDC {MetricFormatter.FormatNullable(snapshot.Cpu.EdcAmps, "A")}",
                SensorAvailabilityReason.Available,
                "Direct AMD SMU power/current telemetry (distinct from TDP and wall power).",
                "No action needed.",
                null,
                $"LHM {ctx.LibreHardwareMonitorVersion} (AMD SMU)",
                nowUtc));
        }
        else if (isAmdCpu)
        {
            list.Add(ClassifyKernelSensor(
                "CPU",
                "CPU PPT / TDC / EDC Telemetry",
                "AMD SMU PPT/TDC/EDC limit and current counters",
                "cpu/ppt",
                pawnState,
                ctx,
                LastOk("cpu/ppt"),
                IsStale("cpu/ppt")));
        }

        // 6. GPU Telemetry (Temp, Power, Power Limit, PCIe, Throttling)
        var primaryGpu = snapshot.Gpus.FirstOrDefault();
        if (primaryGpu is null)
        {
            list.Add(new(
                "GPU",
                "GPU Thermal, Power & PCIe Telemetry",
                "N/A",
                SensorAvailabilityReason.UnsupportedHardware,
                "No hardware GPU sensor device was enumerated.",
                "Ensure official NVIDIA, AMD, or Intel display drivers are installed.",
                null,
                "Display Driver API"));
        }
        else if (primaryGpu.TemperatureC.HasValue || primaryGpu.PowerWatts.HasValue)
        {
            var limitStr = primaryGpu.PowerLimitWatts.HasValue ? $" / {primaryGpu.PowerLimitWatts:F0} W cap" : string.Empty;
            var pcieStr = !string.IsNullOrWhiteSpace(primaryGpu.PcieLinkDisplay) ? $" · {primaryGpu.PcieLinkDisplay}" : string.Empty;
            var valStr = $"{MetricFormatter.FormatTemperature(primaryGpu.TemperatureC, tempUnit)} · {MetricFormatter.FormatNullable(primaryGpu.PowerWatts, "W")}{limitStr}{pcieStr}";
            list.Add(new(
                "GPU",
                $"GPU Telemetry ({primaryGpu.Name})",
                valStr,
                SensorAvailabilityReason.Available,
                $"Measured via {primaryGpu.TelemetrySource} (works without Administrator elevation).",
                "No action needed.",
                null,
                primaryGpu.TelemetrySource,
                LastOk("gpu/temp") ?? nowUtc));
        }
        else
        {
            list.Add(new(
                "GPU",
                $"GPU Telemetry ({primaryGpu.Name})",
                "N/A",
                SensorAvailabilityReason.UnsupportedHardware,
                "GPU detected via Windows WMI, but vendor thermal/power API sensors are not exposed by this adapter or driver.",
                "Update GPU drivers to the official vendor release (NVIDIA GeForce / AMD Adrenalin / Intel Graphics).",
                null,
                "Windows WMI"));
        }

        // 7. GPU VRAM Temperature
        if (primaryGpu is not null)
        {
            if (primaryGpu.MemoryTemperatureC.HasValue)
            {
                list.Add(new(
                    "GPU",
                    "GPU VRAM Temperature",
                    MetricFormatter.FormatTemperature(primaryGpu.MemoryTemperatureC, tempUnit),
                    SensorAvailabilityReason.Available,
                    "Direct VRAM memory junction thermal diode reading.",
                    "No action needed.",
                    null,
                    primaryGpu.TelemetrySource,
                    nowUtc));
            }
            else
            {
                list.Add(new(
                    "GPU",
                    "GPU VRAM Temperature",
                    "N/A",
                    SensorAvailabilityReason.UnsupportedHardware,
                    $"{primaryGpu.Name} does not include an exposed GDDR memory junction temperature sensor (normal on Maxwell/Pascal/older GPUs).",
                    "Hardware limitation — never fabricated on unsupported GPUs.",
                    null,
                    primaryGpu.TelemetrySource));
            }
        }

        // 8. GPU Fan Tachometer
        if (primaryGpu is not null)
        {
            if (primaryGpu.FanSpeedRpm.HasValue || primaryGpu.FanDutyPercent.HasValue)
            {
                list.Add(new(
                    "GPU",
                    "GPU Fan Tachometer / Duty",
                    $"{MetricFormatter.FormatNullable(primaryGpu.FanSpeedRpm, "RPM", "F0")} ({MetricFormatter.FormatNullable(primaryGpu.FanDutyPercent, "%", "F0")})",
                    SensorAvailabilityReason.Available,
                    "Live GPU cooling telemetry active.",
                    "No action needed.",
                    null,
                    primaryGpu.TelemetrySource,
                    nowUtc));
            }
            else
            {
                list.Add(new(
                    "GPU",
                    "GPU Fan Tachometer / Duty",
                    "N/A",
                    SensorAvailabilityReason.UnsupportedHardware,
                    primaryGpu.IsIntegrated
                        ? "Integrated GPUs share the system/CPU cooler and have no dedicated GPU fan tachometer."
                        : "Discrete GPU driver did not expose a fan tachometer (passive/0-RPM fan or unsupported sensor).",
                    "No action needed if GPU cooling is shared or fanless.",
                    null,
                    primaryGpu.TelemetrySource));
            }
        }

        // 9. Motherboard SuperIO Temperatures, Case/CPU Fans & Voltage Rails
        bool hasSuperIo = ctx.HasMotherboardOrSuperIoSensors || snapshot.Motherboard.IsSuperIoDetected;
        if (hasSuperIo && (snapshot.Motherboard.Temperatures.Count > 0 || snapshot.Motherboard.Fans.Count > 0 || snapshot.Motherboard.Voltages.Count > 0))
        {
            var chipLabel = string.IsNullOrWhiteSpace(snapshot.Motherboard.SuperIoChipName)
                ? "SuperIO"
                : snapshot.Motherboard.SuperIoChipName;
            list.Add(new(
                "Motherboard",
                $"Motherboard SuperIO ({chipLabel}) Temps, Fans & Voltages",
                $"{snapshot.Motherboard.Temperatures.Count} temp · {snapshot.Motherboard.Fans.Count} fan · {snapshot.Motherboard.Voltages.Count} volt",
                SensorAvailabilityReason.Available,
                $"Read-only SuperIO/LPC hardware monitoring active via {snapshot.Motherboard.DataSource}.",
                "No action needed.",
                null,
                snapshot.Motherboard.DataSource,
                LastOk("mb/superio") ?? nowUtc));
        }
        else
        {
            list.Add(ClassifyKernelSensor(
                "Motherboard",
                "Motherboard SuperIO Temps & Case/CPU Fans",
                "Motherboard SuperIO/EC LPC sensors (CPU_FAN, CHA_FAN, VRM/Chipset temps, +12V/+5V/+3.3V rails)",
                "mb/superio",
                pawnState,
                ctx,
                LastOk("mb/superio"),
                IsStale("mb/superio")));
        }

        // 10. System RAM & SMBIOS DIMM Inventory
        if (snapshot.Ram.TotalPhysicalGb > 0)
        {
            list.Add(new(
                "Memory (RAM)",
                "Physical RAM & Commit Usage",
                $"{snapshot.Ram.UsedPhysicalGb:F1} / {snapshot.Ram.TotalPhysicalGb:F1} GB ({snapshot.Ram.UsagePercent:F1}%)",
                SensorAvailabilityReason.Available,
                "Live reading via Win32 GlobalMemoryStatusEx (no Administrator privileges required).",
                "No action needed.",
                null,
                "Win32 GlobalMemoryStatusEx",
                nowUtc));
        }
        else
        {
            list.Add(new(
                "Memory (RAM)",
                "Physical RAM & Commit Usage",
                "N/A",
                SensorAvailabilityReason.SensorReadFailure,
                "Win32 GlobalMemoryStatusEx returned zero physical memory.",
                "Restart the application and verify Windows system memory APIs are accessible.",
                null,
                "Win32 GlobalMemoryStatusEx"));
        }

        // 11. RAM DIMM Temperature & DRAM Power
        if (snapshot.Ram.TemperatureC.HasValue || snapshot.Power.DramWatts.HasValue)
        {
            var ramExtra = snapshot.Ram.TemperatureC.HasValue
                ? MetricFormatter.FormatTemperature(snapshot.Ram.TemperatureC, tempUnit)
                : $"{snapshot.Power.DramWatts:F1} W";
            list.Add(new(
                "Memory (RAM)",
                "DIMM Thermal / DRAM Power Sensors",
                ramExtra,
                SensorAvailabilityReason.Available,
                "SMBus DIMM thermal diode or CPU DRAM RAPL counter is active.",
                "No action needed.",
                null,
                $"LHM {ctx.LibreHardwareMonitorVersion}",
                nowUtc));
        }
        else if (pawnState == PawnIoDriverState.BlockedOrIncompatible)
        {
            list.Add(new(
                "Memory (RAM)",
                "DIMM Thermal / DRAM Power Sensors",
                "N/A",
                SensorAvailabilityReason.DriverBlocked,
                "PawnIO driver is blocked or incompatible; SMBus SPD thermal sensors cannot be probed.",
                "Verify official signed PawnIO 2.2.0 installation without disabling Windows security protections.",
                "pawnio",
                "SMBus / PawnIO"));
        }
        else if (!ctx.IsElevated)
        {
            list.Add(new(
                "Memory (RAM)",
                "DIMM Thermal / DRAM Power Sensors",
                "N/A",
                SensorAvailabilityReason.InsufficientPermissions,
                "Reading SMBus SPD thermal sensors or DRAM RAPL rails requires Administrator elevation and PawnIO (and physical DIMMs with thermal diodes).",
                "Run in Advanced Mode (Administrator + PawnIO). Note: Most consumer DDR4 DIMMs omit onboard SPD thermal diodes.",
                "elevate",
                "SMBus / PawnIO"));
        }
        else if (!ctx.IsPawnIoInstalled)
        {
            list.Add(new(
                "Memory (RAM)",
                "DIMM Thermal / DRAM Power Sensors",
                "N/A",
                SensorAvailabilityReason.MissingDependency,
                "SMBus / DRAM RAPL access requires the signed PawnIO driver (and physical DIMMs with SPD thermal sensors).",
                "Install the optional signed PawnIO driver (Secure Boot & Memory Integrity compatible).",
                "pawnio",
                "SMBus / PawnIO"));
        }
        else
        {
            list.Add(new(
                "Memory (RAM)",
                "DIMM Thermal / DRAM Power Sensors",
                "N/A",
                SensorAvailabilityReason.UnsupportedHardware,
                "Installed DDR4 modules or chipset SMBus do not expose hardware DIMM temperature or DRAM power sensors.",
                "Hardware limitation — standard consumer DDR4 DIMMs typically omit SPD thermal sensors.",
                null,
                $"LHM {ctx.LibreHardwareMonitorVersion}"));
        }

        // 12. Storage SMART Diagnostics (NVMe & SATA)
        var smart = ctx.SmartCtlDiagnostics;
        int totalDrives = snapshot.StorageDrives.Count;
        int smartctlDrives = snapshot.StorageDrives.Count(d => d.SmartSource.Contains("smartctl", StringComparison.OrdinalIgnoreCase));
        int attrDrives = snapshot.StorageDrives.Count(d => d.SmartAttributes.Count > 0);

        if (smartctlDrives > 0 && smartctlDrives >= totalDrives)
        {
            list.Add(new(
                "Storage (SMART)",
                "Full SMART Diagnostics (NVMe & SATA)",
                $"{smartctlDrives}/{totalDrives} drive(s) via {smart.VersionString ?? "smartctl"}",
                SensorAvailabilityReason.Available,
                $"Full NVMe health log & ATA SMART attributes verified via {(smart.IsBundled ? "bundled" : "external")} smartctl.exe.",
                "No action needed.",
                null,
                smart.VersionString ?? "smartctl",
                smart.LastProbeUtc ?? nowUtc));
        }
        else if (!smart.IsInstalled)
        {
            list.Add(new(
                "Storage (SMART)",
                "Full SMART Diagnostics (NVMe & SATA)",
                totalDrives > 0 ? $"{attrDrives}/{totalDrives} basic WMI" : "N/A",
                SensorAvailabilityReason.MissingDependency,
                "smartctl.exe (Smartmontools) was not found in tools\\smartmontools\\, Program Files, or PATH.",
                "Configure smartctl.exe path in Settings / Sensor Diagnostics or reinstall SystemPulse Pro with bundled Smartmontools 7.5.",
                "smartctl",
                "Windows Storage API"));
        }
        else if (smart.PermissionDenied)
        {
            list.Add(new(
                "Storage (SMART)",
                "Full SMART Diagnostics (NVMe & SATA)",
                $"{smartctlDrives}/{totalDrives} drives",
                SensorAvailabilityReason.InsufficientPermissions,
                "smartctl.exe reported Access Denied / Permission Denied when issuing SMART pass-through IOCTLs.",
                "Restart SystemPulse Pro as Administrator to grant raw storage IOCTL access.",
                "elevate",
                smart.VersionString ?? "smartctl",
                smart.LastProbeUtc));
        }
        else if (smartctlDrives > 0)
        {
            var reason = smart.StandbySkippedCount > 0
                ? $"{smartctlDrives}/{totalDrives} drives queried via smartctl; {smart.StandbySkippedCount} idle HDD(s) intentionally skipped in standby mode."
                : $"{smartctlDrives}/{totalDrives} drives queried via smartctl; remaining drive(s) may be behind a USB/RAID bridge without SMART pass-through.";
            list.Add(new(
                "Storage (SMART)",
                "Full SMART Diagnostics (NVMe & SATA)",
                $"{smartctlDrives}/{totalDrives} via smartctl",
                smart.StandbySkippedCount > 0 ? SensorAvailabilityReason.TemporarilyUnavailable : SensorAvailabilityReason.Available,
                reason,
                smart.StandbySkippedCount > 0
                    ? "Click Refresh Now (or disable Avoid Waking Idle HDDs in Settings) to force a manual SMART probe."
                    : "For USB enclosures or RAID controllers, SMART pass-through depends on bridge firmware.",
                null,
                smart.VersionString ?? "smartctl",
                smart.LastProbeUtc ?? nowUtc));
        }
        else
        {
            list.Add(new(
                "Storage (SMART)",
                "Full SMART Diagnostics (NVMe & SATA)",
                "N/A",
                ctx.IsElevated ? SensorAvailabilityReason.SensorReadFailure : SensorAvailabilityReason.InsufficientPermissions,
                $"smartctl.exe ({smart.VersionString ?? "detected"}) returned 0 SMART drives: {smart.LastStatusSummary}",
                ctx.IsElevated
                    ? "Use 'Test smartctl Now' below to inspect controller pass-through errors."
                    : "Restart SystemPulse Pro as Administrator or test smartctl.exe below.",
                ctx.IsElevated ? "smartctl" : "elevate",
                smart.VersionString ?? "smartctl",
                smart.LastProbeUtc));
        }

        // 13. Wall / Total PSU Power
        if (snapshot.Power.WallPowerWatts.HasValue)
        {
            list.Add(new(
                "Power",
                "Total Wall / PSU System Power",
                $"{snapshot.Power.WallPowerWatts.Value:F1} W",
                SensorAvailabilityReason.Available,
                snapshot.Power.WallPowerNote,
                "No action needed.",
                null,
                "PSU / ACPI Battery",
                nowUtc));
        }
        else
        {
            list.Add(new(
                "Power",
                "Total Wall / PSU System Power",
                "N/A",
                SensorAvailabilityReason.UnsupportedHardware,
                "No digital PSU power telemetry (SMBus/USB) or active ACPI battery discharge meter is present on this hardware.",
                "Expected on standard ATX desktop PSUs. Wall draw requires a digital PSU or an external wall wattmeter.",
                null,
                "Hardware PSU / ACPI"));
        }

        // 14. Internal ACPI Battery
        if (snapshot.Battery.HasBattery)
        {
            list.Add(new(
                "Battery",
                "Internal ACPI Battery Health",
                $"{MetricFormatter.FormatNullable(snapshot.Battery.ChargePercent, "%", "F0")} · Health {MetricFormatter.FormatNullable(snapshot.Battery.HealthPercent, "%", "F1")}",
                SensorAvailabilityReason.Available,
                "ACPI battery telemetry active via Win32 & WMI.",
                "No action needed.",
                null,
                "Win32 / ACPI WMI",
                nowUtc));
        }
        else
        {
            list.Add(new(
                "Battery",
                "Internal ACPI Battery Health",
                "N/A",
                SensorAvailabilityReason.UnsupportedHardware,
                "No internal ACPI battery detected — standard behavior for desktop AC workstations.",
                "No action needed on desktop PCs.",
                null,
                "Win32 / ACPI"));
        }

        // 15. DiskSpd Companion Benchmark Engine
        if (ctx.IsDiskSpdAvailable)
        {
            list.Add(new(
                "Benchmark",
                "Microsoft DiskSpd Engine (Optional)",
                "Installed",
                SensorAvailabilityReason.Available,
                $"Official Microsoft DiskSpd detected at {ctx.DiskSpdPath}.",
                "No action needed.",
                null,
                "Microsoft DiskSpd",
                nowUtc));
        }
        else
        {
            list.Add(new(
                "Benchmark",
                "Microsoft DiskSpd Engine (Optional)",
                "Built-in Direct I/O Fallback",
                SensorAvailabilityReason.MissingDependency,
                "Optional diskspd.exe is not installed. Safe non-destructive benchmarking uses the built-in .NET Async Direct I/O engine instead.",
                "Optionally download Microsoft DiskSpd (MIT license) and set its path in Settings for multi-queue P50/P99 latency profiling.",
                "diskspd",
                "Built-in Direct I/O"));
        }

        return list;
    }

    private static SensorDiagnosticEntry ClassifyKernelSensor(
        string domain,
        string metricName,
        string sensorTechnicalName,
        string statKey,
        PawnIoDriverState pawnState,
        SensorDiagnosticContext ctx,
        DateTime? lastSuccessUtc,
        bool isStale)
    {
        string source = $"LHM {ctx.LibreHardwareMonitorVersion} + PawnIO";

        if (ctx.IsTemporarilySuspended)
        {
            return new SensorDiagnosticEntry(
                domain, metricName, "N/A",
                SensorAvailabilityReason.TemporarilyUnavailable,
                "Hardware polling is paused during system sleep/resume transition.",
                "Wait a moment for telemetry to re-initialize automatically.",
                null, source, lastSuccessUtc);
        }

        if (isStale && lastSuccessUtc.HasValue)
        {
            return new SensorDiagnosticEntry(
                domain, metricName, "N/A (Stale)",
                SensorAvailabilityReason.StaleReading,
                $"{sensorTechnicalName} stopped returning fresh samples after {lastSuccessUtc.Value.ToLocalTime():HH:mm:ss}.",
                "Click Refresh Now or re-open hardware handles from Sensor Diagnostics.",
                null, source, lastSuccessUtc, IsStale: true);
        }

        if (pawnState == PawnIoDriverState.BlockedOrIncompatible)
        {
            return new SensorDiagnosticEntry(
                domain, metricName, "N/A",
                SensorAvailabilityReason.DriverBlocked,
                $"PawnIO kernel driver appears blocked or incompatible ({ctx.PawnIoDiagnostics?.Detail ?? "Win32 driver error"}). {sensorTechnicalName} cannot be queried.",
                "Reinstall the official Microsoft-signed PawnIO 2.2.0 driver. Never disable Secure Boot or Memory Integrity.",
                "pawnio", source, lastSuccessUtc);
        }

        if (!ctx.LhmOpened)
        {
            return new SensorDiagnosticEntry(
                domain, metricName, "N/A",
                ctx.IsElevated ? SensorAvailabilityReason.SensorReadFailure : SensorAvailabilityReason.InsufficientPermissions,
                $"LibreHardwareMonitor {ctx.LibreHardwareMonitorVersion} failed to initialize ({ctx.LhmFailureReason ?? "restricted environment"}).",
                "Run SystemPulse Pro outside restricted sandboxes and with Administrator + PawnIO for kernel hardware access.",
                "elevate", source, lastSuccessUtc);
        }

        if (pawnState == PawnIoDriverState.InstalledStopped)
        {
            return new SensorDiagnosticEntry(
                domain, metricName, "N/A",
                ctx.IsElevated ? SensorAvailabilityReason.TemporarilyUnavailable : SensorAvailabilityReason.InsufficientPermissions,
                $"Signed PawnIO driver is installed, but its kernel service is currently stopped. {sensorTechnicalName} requires a running PawnIO service.",
                "Restart SystemPulse Pro as Administrator (or start the PawnIO service / reboot Windows).",
                "elevate", source, lastSuccessUtc);
        }

        if (!ctx.IsElevated && !ctx.IsPawnIoInstalled)
        {
            return new SensorDiagnosticEntry(
                domain, metricName, "N/A",
                SensorAvailabilityReason.InsufficientPermissions,
                $"{sensorTechnicalName} requires both Administrator elevation and the signed PawnIO driver. {(ctx.CpuGhostZeroDetected && domain == "CPU" ? "Unreadable register returned invalid zero/VID0 value (filtered to N/A)." : string.Empty)}".Trim(),
                "Open the Hardware Access Panel and select 'Enable Advanced Mode' to approve signed PawnIO setup (Secure Boot & HVCI remain enabled).",
                "pawnio", source, lastSuccessUtc);
        }

        if (!ctx.IsElevated && ctx.IsPawnIoInstalled)
        {
            return new SensorDiagnosticEntry(
                domain, metricName, "N/A",
                SensorAvailabilityReason.InsufficientPermissions,
                $"PawnIO is installed, but {sensorTechnicalName} requires Administrator elevation to open the kernel driver handle.",
                "Open the Hardware Access Panel and click 'Enable Advanced Mode' to elevate via Windows UAC.",
                "elevate", source, lastSuccessUtc);
        }

        if (ctx.IsElevated && !ctx.IsPawnIoInstalled)
        {
            return new SensorDiagnosticEntry(
                domain, metricName, "N/A",
                SensorAvailabilityReason.MissingDependency,
                $"Running as Administrator, but LibreHardwareMonitor {ctx.LibreHardwareMonitorVersion} requires the signed PawnIO driver (instead of vulnerable WinRing0) for {sensorTechnicalName}.",
                "Open the Hardware Access Panel and select 'Enable Advanced Mode' to approve official signed PawnIO setup (Secure Boot & Memory Integrity remain fully enabled).",
                "pawnio", source, lastSuccessUtc);
        }

        if (ctx.CpuGhostZeroDetected && domain == "CPU")
        {
            return new SensorDiagnosticEntry(
                domain, metricName, "N/A",
                SensorAvailabilityReason.SensorReadFailure,
                $"{sensorTechnicalName} returned an invalid 0.0 / VID0 register value despite Admin + PawnIO and was filtered to N/A.",
                "Check PawnIO service status (`sc query PawnIO`) and ensure BIOS/hypervisor permits MSR/SMU reads.",
                "pawnio", source, lastSuccessUtc);
        }

        return new SensorDiagnosticEntry(
            domain, metricName, "N/A",
            SensorAvailabilityReason.UnsupportedHardware,
            $"{sensorTechnicalName} is not exposed by this hardware/firmware even with Administrator + PawnIO.",
            "Hardware or firmware limitation — note that elevation and PawnIO do not guarantee every board exposes all sensors.",
            null, source, lastSuccessUtc);
    }
}
