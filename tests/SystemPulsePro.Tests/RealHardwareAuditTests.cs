using SystemPulsePro.Core.Models;
using SystemPulsePro.Infrastructure.Diagnostics;
using SystemPulsePro.Infrastructure.Hardware;
using SystemPulsePro.Infrastructure.System;
using Xunit;
using Xunit.Abstractions;

namespace SystemPulsePro.Tests;

[Trait("Category", "PhysicalHardware")]
public sealed class RealHardwareAuditTests
{
    private readonly ITestOutputHelper _out;

    public RealHardwareAuditTests(ITestOutputHelper output)
    {
        _out = output;
    }

    [Fact]
    public async Task LiveHostAudit_InspectsAllRealHardwareModulesAndValidatesInvariants()
    {
        var ageSvc = new ComputerAgeAndUsageService();
        var partSvc = new DiskPartitionService();
        var wmiSvc = new WmiHardwareInventoryService(ageSvc, partSvc);
        var smartSvc = new SmartCtlDiagnosticsService(partSvc);
        using var monitor = new LibreHardwareMonitorService(wmiSvc, smartSvc, ageSvc);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await monitor.InitializeAsync();
        var initMs = sw.ElapsedMilliseconds;

        var inv = await wmiSvc.CollectInventoryAsync();
        var invMs = sw.ElapsedMilliseconds - initMs;

        // Capture two snapshots 250ms apart so CPU delta tracker has a baseline
        _ = await monitor.CaptureSnapshotAsync(new AppSettings());
        await Task.Delay(250);
        sw.Restart();
        var snap = await monitor.CaptureSnapshotAsync(new AppSettings());
        var pollMs = sw.ElapsedMilliseconds;

        _out.WriteLine($"=== TIMING & ENVIRONMENT ===");
        _out.WriteLine($"Init: {initMs} ms | Inventory: {invMs} ms | Snapshot Poll: {pollMs} ms");
        _out.WriteLine($"Elevated: {snap.IsElevated} | Backend: {snap.SensorBackendStatus} | ActiveSensors: {snap.ActiveSensorCount}");
        _out.WriteLine($"BootMode: {snap.FirmwareBootMode} | HealthScore: {snap.Health.OverallScore?.ToString() ?? "N/A"} ({snap.Health.OverallState})");

        _out.WriteLine($"=== CPU ===");
        _out.WriteLine($"Name={snap.Cpu.Name} | Vendor={snap.Cpu.Vendor} | Cores={snap.Cpu.PhysicalCores}/{snap.Cpu.LogicalProcessors}");
        _out.WriteLine($"Load={MetricFormatter.FormatNullable(snap.Cpu.TotalLoadPercent, "%")} | Temp={MetricFormatter.FormatNullable(snap.Cpu.PackageTemperatureC, "C")} | Power={MetricFormatter.FormatNullable(snap.Cpu.PackagePowerWatts, "W")} ({snap.Cpu.PowerProvenance}) | AvgClk={MetricFormatter.FormatNullable(snap.Cpu.CoreClockAverageMhz, "MHz")} | Procs={snap.Cpu.ProcessCount} | Threads={snap.Cpu.ThreadCount}");

        _out.WriteLine($"=== GPUs ({snap.Gpus.Count}) ===");
        foreach (var g in snap.Gpus)
        {
            _out.WriteLine($"GPU[{g.Index}] {g.Name} ({g.Vendor}, iGPU={g.IsIntegrated}, Drv={g.DriverVersion}) | Load={MetricFormatter.FormatNullable(g.CoreLoadPercent, "%")} | Temp={MetricFormatter.FormatNullable(g.TemperatureC, "C")} | HotSpot={MetricFormatter.FormatNullable(g.HotSpotTemperatureC, "C")} | Power={MetricFormatter.FormatNullable(g.PowerWatts, "W")} | Fan={MetricFormatter.FormatNullable(g.FanSpeedRpm, "RPM")} ({MetricFormatter.FormatNullable(g.FanDutyPercent, "%")}) | VRAM={MetricFormatter.FormatNullable(g.VramUsedMb, "MB")}/{MetricFormatter.FormatNullable(g.VramTotalMb, "MB")}");
        }

        _out.WriteLine($"=== RAM ===");
        _out.WriteLine($"Used={snap.Ram.UsedPhysicalGb:F2}/{snap.Ram.TotalPhysicalGb:F2} GB ({snap.Ram.UsagePercent:F1}%) | Clock={MetricFormatter.FormatNullable(snap.Ram.MemoryClockMhz, "MHz")} | DIMMs={snap.Ram.Modules.Count}");
        foreach (var m in snap.Ram.Modules)
            _out.WriteLine($"  DIMM {m.DeviceLocator}: {MetricFormatter.FormatBytes(m.CapacityBytes)} {m.MemoryType} @ {m.ConfiguredSpeedMhz ?? m.SpeedMhz} MHz ({m.Manufacturer} {m.PartNumber})");

        _out.WriteLine($"=== POWER ===");
        _out.WriteLine($"CPU={MetricFormatter.FormatNullable(snap.Power.CpuPackageWatts, "W")} | GPU={MetricFormatter.FormatNullable(snap.Power.GpuTotalWatts, "W")} | DRAM={MetricFormatter.FormatNullable(snap.Power.DramWatts, "W")} | PSU={MetricFormatter.FormatNullable(snap.Power.PsuMeasuredWatts, "W")}");
        _out.WriteLine($"MeasuredSum={MetricFormatter.FormatNullable(snap.Power.MeasuredComponentSumWatts, "W")} | EstSystem={MetricFormatter.FormatNullable(snap.Power.EstimatedSystemWatts, "W")} ({snap.Power.SystemTotalProvenance}) | Plan={snap.Power.ActivePowerPlan}");
        _out.WriteLine($"Method: {snap.Power.EstimationMethodology}");
        foreach (var r in snap.Power.Rails)
            _out.WriteLine($"  Rail: [{r.Provenance}] {r.Component} / {r.SensorName} = {MetricFormatter.FormatNullable(r.Watts, "W")} ({r.Source})");

        _out.WriteLine($"=== THERMALS ({snap.ThermalsAndFans.Temperatures.Count}) & FANS ({snap.ThermalsAndFans.Fans.Count}) ===");
        foreach (var t in snap.ThermalsAndFans.Temperatures.Take(15))
            _out.WriteLine($"  Temp: {t.HardwareName} / {t.SensorName} = {t.CurrentC:F1} C");
        foreach (var f in snap.ThermalsAndFans.Fans)
            _out.WriteLine($"  Fan: {f.HardwareName} / {f.SensorName} = {MetricFormatter.FormatNullable(f.Rpm, "RPM")} ({MetricFormatter.FormatNullable(f.ControlPercent, "%")})");

        _out.WriteLine($"=== BATTERY ===");
        _out.WriteLine($"HasBattery={snap.Battery.HasBattery} | Status={snap.Battery.StatusText}");

        _out.WriteLine($"=== STORAGE ({snap.StorageDrives.Count}) ===");
        foreach (var d in snap.StorageDrives)
        {
            _out.WriteLine($"Disk[{d.DiskIndex}] {d.Manufacturer} | {d.Model} | SN={d.SerialNumber} | FW={d.FirmwareVersion} | {d.MediaKindLabel} ({d.InterfaceBus}) | Cap={MetricFormatter.FormatBytes(d.CapacityBytes)} | Temp={MetricFormatter.FormatNullable(d.TemperatureC, "C")} | POH={d.PowerOnFormatted} | Written={d.TotalDataWrittenDisplay} | Wear={MetricFormatter.FormatNullable(d.WearLevelUsedPercent, "%")} | Letters={d.DriveLettersDisplay} | Source={d.SmartSource}");
            if (d.PartitionLayout is not null)
            {
                var pl = d.PartitionLayout;
                _out.WriteLine($"  Layout: Style={pl.PartitionStyleLabel} | Boot={pl.BootModeDisplay} | Cap={pl.CapacityDisplay} | Alloc={pl.AllocatedDisplay} | Unalloc={pl.UnallocatedDisplay} | Count={pl.PartitionCount} | Sector={pl.SectorSizeDisplay}");
                foreach (var p in pl.Partitions)
                    _out.WriteLine($"    Part #{p.PartitionNumber?.ToString() ?? "-"}: {p.DisplayTitle} | FS={p.FileSystem} | Role={p.RoleLabel} ({p.FlagsDisplay}) | Size={p.SizeDisplay} ({p.PercentOfDisk:F1}%) | GUID={p.GptTypeGuid}");
            }
        }

        _out.WriteLine($"=== COMPUTER AGE & USAGE ===");
        var a = snap.ComputerAge;
        _out.WriteLine($"EstAge={a.EstimatedAgeDisplay} | Confidence={a.ConfidenceLabel} | BootMode={a.FirmwareBootModeLabel} | BIOS={a.BiosReleaseDateDisplay} | WinInstall={a.WindowsInstallDateDisplay} | LastBoot={a.LastBootTimeDisplay}");
        _out.WriteLine($"Evidence: {a.EvidenceSourceSummary}");
        _out.WriteLine($"EventLog: {a.EventLogStatusNote} | Boots={a.RecordedBootCount} Clean={a.RecordedCleanShutdownCount} Unexpected={a.RecordedUnexpectedShutdownCount}");
        foreach (var h in a.HardwareManufactureDates)
            _out.WriteLine($"  HwMfgDate: {h.Component} / {h.DeviceName} = {h.DisplayDate} ({h.Source})");

        // Strict invariants (must hold whether elevated or standard user)
        Assert.True(snap.Ram.TotalPhysicalGb > 0);
        Assert.True(snap.Cpu.LogicalProcessors is > 0);
        Assert.True(snap.Cpu.Uptime > TimeSpan.Zero);
        Assert.Contains("NOT the exact computer purchase date", snap.ComputerAge.CaveatDisclaimer, StringComparison.OrdinalIgnoreCase);

        foreach (var d in snap.StorageDrives)
        {
            if (d.PartitionLayout is { CapacityBytes: > 0, AllocatedBytes: long alloc, UnallocatedBytes: long unalloc })
            {
                Assert.True(alloc >= 0);
                Assert.True(unalloc >= 0);
            }
        }
    }
}
