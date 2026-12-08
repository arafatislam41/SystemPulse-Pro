using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Export;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Infrastructure.Persistence;
using SystemPulsePro.Infrastructure.System;
using Xunit;

namespace SystemPulsePro.Tests;

public sealed class AdvancedHardwareModeTests
{
    [Fact]
    public void SensorStatsTracker_ComputesMinMaxAverageResetsAndFlagsStaleAfterSuspend()
    {
        var tracker = new SensorStatsTracker();
        var t0 = new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc);

        var s1 = tracker.Record("cpu/temp", 42.0, t0);
        var s2 = tracker.Record("cpu/temp", 58.0, t0.AddSeconds(2));
        var s3 = tracker.Record("cpu/temp", 50.0, t0.AddSeconds(4));

        Assert.Equal(50.0, s3.Current);
        Assert.Equal(42.0, s3.Min);
        Assert.Equal(58.0, s3.Max);
        Assert.Equal(50.0, s3.Average);
        Assert.Equal(3, s3.SampleCount);
        Assert.False(s3.IsStale);

        // Fresh read within threshold
        var fresh = tracker.GetCurrentOrStale("cpu/temp", t0.AddSeconds(8), TimeSpan.FromSeconds(15));
        Assert.NotNull(fresh);
        Assert.False(fresh.IsStale);
        Assert.Equal(50.0, fresh.Current);

        // Mark pre-suspend stale -> current becomes null while preserving historical Min/Max/Avg
        tracker.MarkAllPreSuspendStale(t0.AddMinutes(-5));
        var stale = tracker.GetCurrentOrStale("cpu/temp", t0.AddSeconds(10), TimeSpan.FromSeconds(15));
        Assert.NotNull(stale);
        Assert.True(stale.IsStale);
        Assert.Null(stale.Current);
        Assert.True(tracker.WasPreviouslySeenAndStale("cpu/temp", t0.AddSeconds(10), TimeSpan.FromSeconds(15)));

        // Reset clears all stats cleanly
        tracker.Reset();
        Assert.Null(tracker.GetCurrentOrStale("cpu/temp", t0.AddSeconds(12), TimeSpan.FromSeconds(15)));
    }

    [Fact]
    public void PowerEnergyIntegrator_TrapezoidalWhIntegrationSkipsSleepGapsAndCalculatesBdtCost()
    {
        var integrator = new PowerEnergyIntegrator(maxValidGapSeconds: 30.0);
        var t0 = new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc);

        // Sample 1: 100 W estimated, 80 W measured
        var r1 = integrator.RecordSample(t0, measuredComponentW: 80.0, estimatedSystemW: 100.0, wallPsuW: null, cpuLoadPercent: 12, gpuLoadPercent: 5, tariffRatePerKwh: 8.95);
        Assert.Equal(0, r1.ActiveSessionWh);
        Assert.Equal(DataProvenance.Estimated, r1.ActiveProvenance);

        // Sample 2: 18 seconds later (valid gap <= 30s), power rose linearly from 100 W to 140 W -> avg 120 W * (18 / 3600) h = 0.6 Wh
        var r2 = integrator.RecordSample(t0.AddSeconds(18), measuredComponentW: 120.0, estimatedSystemW: 140.0, wallPsuW: null, cpuLoadPercent: 55, gpuLoadPercent: 10, tariffRatePerKwh: 8.95);
        Assert.Equal(0.6, r2.SessionEstimatedWh, 3);
        Assert.Equal(0.5, r2.SessionMeasuredWh, 3);
        Assert.Equal(TimeSpan.FromSeconds(18), r2.ActiveDuration);

        // Simulated 4-hour sleep gap (> 30s) -> MUST be skipped with ZERO Wh spike!
        var rSleep = integrator.RecordSample(t0.AddHours(4).AddSeconds(18), measuredComponentW: 80.0, estimatedSystemW: 100.0, wallPsuW: null, cpuLoadPercent: 10, gpuLoadPercent: 4, tariffRatePerKwh: 8.95);
        Assert.Equal(0.6, rSleep.SessionEstimatedWh, 3);
        Assert.Equal(0.0, rSleep.DeltaEstimatedWh, 5);
        Assert.Equal(TimeSpan.FromSeconds(18), rSleep.ActiveDuration);

        // Explicit sleep/resume reset also prevents post-resume spike even on short suspend
        integrator.HandleSleepOrResume();
        var rResume = integrator.RecordSample(t0.AddHours(4).AddSeconds(28), measuredComponentW: 80.0, estimatedSystemW: 100.0, wallPsuW: null, cpuLoadPercent: 10, gpuLoadPercent: 4, tariffRatePerKwh: 8.95);
        Assert.Equal(0.6, rResume.SessionEstimatedWh, 3);

        // BDT tariff cost check: 0.6 Wh = 0.0006 kWh * 8.95 BDT/kWh = 0.00537 -> rounded 4 dp = 0.0054
        Assert.NotNull(rResume.EstimatedSessionCost);
        Assert.Equal(0.0054, rResume.EstimatedSessionCost!.Value, 4);
        Assert.NotNull(rResume.EstimatedMonthlyCost);
        Assert.True(rResume.EstimatedMonthlyCost > 0);
    }

    [Fact]
    public void PowerEnergyIntegrator_SeparatesIdleAndLoadBaselinesCleanly()
    {
        var integrator = new PowerEnergyIntegrator();
        var t = new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc);

        integrator.RecordSample(t, 45.0, 70.0, null, cpuLoadPercent: 8.0, gpuLoadPercent: 3.0, tariffRatePerKwh: 8.95);
        integrator.RecordSample(t.AddSeconds(2), 55.0, 80.0, null, cpuLoadPercent: 15.0, gpuLoadPercent: 5.0, tariffRatePerKwh: 8.95);
        var snap = integrator.RecordSample(t.AddSeconds(4), 160.0, 190.0, null, cpuLoadPercent: 78.0, gpuLoadPercent: 60.0, tariffRatePerKwh: 8.95);

        Assert.Equal(75.0, snap.IdlePowerBaselineWatts);
        Assert.Equal(190.0, snap.LoadPowerAverageWatts);

        integrator.Reset();
        var afterReset = integrator.RecordSample(t.AddSeconds(6), 40.0, 65.0, null, cpuLoadPercent: 25.0, gpuLoadPercent: 20.0, tariffRatePerKwh: 8.95);
        Assert.Equal(0, afterReset.ActiveSessionWh);
        Assert.Null(afterReset.IdlePowerBaselineWatts);
        Assert.Null(afterReset.LoadPowerAverageWatts);
    }

    [Fact]
    public void SensorDiagnosticsEvaluator_ClassifiesAllEightAvailabilityStatesAccurately()
    {
        var baseSnap = new HardwareSnapshot
        {
            Cpu = new CpuMetrics { Name = "AMD Ryzen 5 5600", Vendor = "AMD", TotalLoadPercent = 14.0, PackageTemperatureC = null, PackagePowerWatts = null },
            Gpus = [new GpuMetrics { Name = "NVIDIA GeForce GTX 960", Vendor = "NVIDIA", TemperatureC = 36.0, PowerWatts = 17.5, PowerLimitWatts = 130.0, MemoryTemperatureC = null, FanSpeedRpm = 0, FanDutyPercent = 0, TelemetrySource = "LHM + NVML" }],
            Ram = new RamMetrics { TotalPhysicalGb = 32.0, UsedPhysicalGb = 10.0, AvailablePhysicalGb = 22.0, UsagePercent = 31.2 },
            Battery = new BatteryMetrics { HasBattery = false, IsAcConnected = true },
            Power = new PowerMetrics { GpuTotalWatts = 17.5, MeasuredComponentSumWatts = 17.5, WallPowerWatts = null },
            StorageDrives = [new StorageDriveInfo { Model = "ST1000DM010", SmartSource = "smartctl 7.5" }]
        };

        var smartOk = new SmartCtlProbeDiagnostics(true, true, @"tools\smartmontools\smartctl.exe", "smartctl 7.5", DateTime.UtcNow, 1, 1, false, 0, "OK", []);

        // 1) DriverBlocked
        var blockedPawn = new PawnIoDiagnosticInfo(
            PawnIoDriverState.BlockedOrIncompatible, true, false, false, "Blocked", "2.2.0", null, 577,
            "Blocked by security policy", "Reinstall signed PawnIO");
        var blockedEntries = SensorDiagnosticsEvaluator.Evaluate(baseSnap, new SensorDiagnosticContext(
            true, true, true, null, false, false, false, null, smartOk, PawnIoDiagnostics: blockedPawn));
        Assert.Equal(SensorAvailabilityReason.DriverBlocked, blockedEntries.Single(e => e.MetricName == "CPU Package Temperature").Status);
        Assert.Equal(SensorAvailabilityReason.Available, blockedEntries.Single(e => e.MetricName == "CPU Total Utilization").Status);
        Assert.Equal(SensorAvailabilityReason.UnsupportedHardware, blockedEntries.Single(e => e.MetricName == "GPU VRAM Temperature").Status);
        Assert.Equal(SensorAvailabilityReason.MissingDependency, blockedEntries.Single(e => e.MetricName.Contains("DiskSpd")).Status);

        // 2) TemporarilyUnavailable (system suspend/resume transition)
        var suspendedEntries = SensorDiagnosticsEvaluator.Evaluate(baseSnap, new SensorDiagnosticContext(
            true, true, true, null, false, false, true, "diskspd.exe", smartOk, IsTemporarilySuspended: true));
        Assert.Equal(SensorAvailabilityReason.TemporarilyUnavailable, suspendedEntries.Single(e => e.MetricName == "CPU Package Temperature").Status);

        // 3) StaleReading (previously seen sensor stopped refreshing)
        var oldSuccess = DateTime.UtcNow.AddMinutes(-3);
        var staleEntries = SensorDiagnosticsEvaluator.Evaluate(baseSnap, new SensorDiagnosticContext(
            true, true, true, null, false, false, true, "diskspd.exe", smartOk,
            LastSuccessLookup: key => key == "cpu/temp" ? oldSuccess : DateTime.UtcNow,
            IsStaleLookup: key => key == "cpu/temp"));
        var staleTemp = staleEntries.Single(e => e.MetricName == "CPU Package Temperature");
        Assert.Equal(SensorAvailabilityReason.StaleReading, staleTemp.Status);
        Assert.True(staleTemp.IsStale);

        // 4) InsufficientPermissions (non-elevated) & SensorReadFailure (elevated + PawnIO + ghost 0)
        var nonAdminEntries = SensorDiagnosticsEvaluator.Evaluate(baseSnap, new SensorDiagnosticContext(
            false, true, true, null, false, false, true, "diskspd.exe", smartOk));
        Assert.Equal(SensorAvailabilityReason.InsufficientPermissions, nonAdminEntries.Single(e => e.MetricName == "CPU Package Temperature").Status);

        var ghostFailEntries = SensorDiagnosticsEvaluator.Evaluate(baseSnap, new SensorDiagnosticContext(
            true, true, true, null, true, false, true, "diskspd.exe", smartOk));
        Assert.Equal(SensorAvailabilityReason.SensorReadFailure, ghostFailEntries.Single(e => e.MetricName == "CPU Package Temperature").Status);
    }

    [Fact]
    public async Task SqliteHistoryRepository_RecordsDailyEnergyAndEnforcesBoundedRowLimit()
    {
        var tempDb = Path.Combine(Path.GetTempPath(), $"SystemPulsePro_EnergyCap_{Guid.NewGuid():N}.db");
        try
        {
            using var repo = new SqliteHistoryRepository(tempDb);
            await repo.InitializeAsync();

            var now = DateTime.UtcNow;
            for (int i = 0; i < 25; i++)
            {
                await repo.InsertSampleAsync(new TelemetryHistorySample(
                    0, now.AddSeconds(i), 20.0, 40.0, 10.0, 5.0, 35.0, 18.0, 50.0, 45.0, 68.0, true, 95));
            }

            await repo.PruneExcessRowsAsync(maxRows: 10);
            var remaining = await repo.QuerySamplesAsync(now.AddMinutes(-5), now.AddMinutes(5), 100);
            Assert.Equal(10, remaining.Count);

            var localDay = DateTime.Now;
            await repo.RecordEnergyDeltaAsync(localDay, 1.5, 2.5, 0.0, 85.0);
            await repo.RecordEnergyDeltaAsync(localDay, 2.0, 3.5, 0.0, 125.0);

            var daily = await repo.GetDailyEnergyHistoryAsync(7);
            Assert.Single(daily);
            Assert.Equal(3.5, daily[0].MeasuredWh, 3);
            Assert.Equal(6.0, daily[0].EstimatedWh, 3);
            Assert.Equal(125.0, daily[0].PeakWatts, 1);
            Assert.Equal(2, daily[0].SampleCount);
        }
        finally
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                try { if (File.Exists(tempDb + suffix)) File.Delete(tempDb + suffix); } catch { }
            }
        }
    }

    [Fact]
    public async Task ReportExportService_ExportsOfflineHardwareAccessDiagnosticsReport()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"SystemPulsePro_DiagReport_{Guid.NewGuid():N}.txt");
        try
        {
            var svc = new ReportExportService();
            var snap = new HardwareSnapshot
            {
                ActiveAccessMode = HardwareAccessMode.Advanced,
                LibreHardwareMonitorVersion = "0.9.6",
                Cpu = new CpuMetrics { Name = "AMD Ryzen 5 5600", PackageTemperatureC = 48.2, PackagePowerWatts = 34.5 },
                Motherboard = new MotherboardMetrics { IsSuperIoDetected = true, SuperIoChipName = "Nuvoton NCT6798D" },
                SensorDiagnostics =
                [
                    new SensorDiagnosticEntry("CPU", "CPU Package Temperature", "48.2 °C", SensorAvailabilityReason.Available, "OK", "None", null, "LHM 0.9.6 + PawnIO", DateTime.UtcNow)
                ]
            };
            var env = new EnvironmentDiagnosticStatus(
                IsAdministrator: true,
                IsPawnIoInstalled: true,
                IsSmartCtlAvailable: true,
                SmartCtlPath: @"tools\smartmontools\smartctl.exe",
                IsDiskSpdAvailable: false,
                DiskSpdPath: null,
                DatabasePath: @"C:\data\history.db",
                SettingsPath: @"C:\data\settings.json",
                SmartCtlVersion: "smartctl 7.5",
                IsSmartCtlBundled: true,
                PawnIoStatusDetail: "Active",
                PawnIoDiagnostics: new PawnIoDiagnosticInfo(
                    PawnIoDriverState.RunningAccessible, true, true, true, "Running", "2.2.0", @"C:\Windows\System32\drivers\PawnIO.sys", null, "Active", "None"),
                LibreHardwareMonitorVersion: "0.9.6",
                IsPortableMode: false,
                IsHvciEnabled: true,
                IsSecureBootEnabled: true);

            var saved = await svc.ExportHardwareDiagnosticsReportAsync(tempFile, snap, env);
            Assert.True(File.Exists(saved));
            var content = await File.ReadAllTextAsync(saved);
            Assert.Contains($"SystemPulse Pro v{AppIdentity.Version}", content);
            Assert.Contains("Running & Accessible", content);
            Assert.Contains("CPU Package Temperature", content);
            Assert.Contains("HVCI Memory Integrity", content);
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    [Fact]
    [Trait("Category", "PhysicalHardware")]
    public void SystemPrivilegeService_ProbesPawnIoLifecycleSafelyWithoutCrashing()
    {
        var info = SystemPrivilegeService.ProbePawnIoDiagnosticsStatic();
        Assert.NotNull(info);
        Assert.False(string.IsNullOrWhiteSpace(info.StatusLabel));
        Assert.False(string.IsNullOrWhiteSpace(info.Detail));
        Assert.False(string.IsNullOrWhiteSpace(info.ServiceStatus));
    }

    [Fact]
    public void AlertEvaluator_EvaluatesMotherboardAndVrmTemperatureThresholds()
    {
        var evaluator = new AlertEvaluator();
        var rules = new List<AlertRule>
        {
            new() { Name = "VRM Thermal Alert", Metric = AlertMetricType.VrmTemperatureC, WarningThreshold = 80, CriticalThreshold = 95, CooldownSeconds = 60, IsEnabled = true },
            new() { Name = "Board Thermal Alert", Metric = AlertMetricType.MotherboardTemperatureC, WarningThreshold = 55, CriticalThreshold = 70, CooldownSeconds = 60, IsEnabled = true }
        };

        var snap = new HardwareSnapshot
        {
            Motherboard = new MotherboardMetrics
            {
                VrmTempC = 86.5,
                MotherboardTempC = 42.0
            }
        };

        var alerts = evaluator.Evaluate(snap, rules, DateTime.UtcNow);
        var vrmAlert = Assert.Single(alerts);
        Assert.Equal(AlertMetricType.VrmTemperatureC, vrmAlert.Metric);
        Assert.Equal(AlertSeverity.Warning, vrmAlert.Severity);
        Assert.Equal(86.5, vrmAlert.MeasuredValue);
    }
}
