using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Parsers;
using SystemPulsePro.Infrastructure.Persistence;
using Xunit;

namespace SystemPulsePro.Tests;

public sealed class SensorDiagnosticsAndSmartTests
{
    [Fact]
    public void SensorDiagnosticsEvaluator_DistinguishesAllFourUnavailableCategoriesAccurately()
    {
        var baseSnapshot = new HardwareSnapshot
        {
            Cpu = new CpuMetrics { Name = "AMD Ryzen 5 5600", TotalLoadPercent = 12.4, PackageTemperatureC = null, PackagePowerWatts = null },
            Gpus = [new GpuMetrics { Name = "NVIDIA GeForce GTX 960", Vendor = "NVIDIA", TemperatureC = 44, PowerWatts = 17.6, FanSpeedRpm = 900, FanDutyPercent = 30 }],
            Ram = new RamMetrics { TotalPhysicalGb = 31.91, UsedPhysicalGb = 12.0, AvailablePhysicalGb = 19.91, UsagePercent = 37.6 },
            Battery = new BatteryMetrics { HasBattery = false, IsAcConnected = true },
            Power = new PowerMetrics { GpuTotalWatts = 17.6, MeasuredComponentSumWatts = 17.6, WallPowerWatts = null, WallPowerProvenance = DataProvenance.Unavailable },
            StorageDrives = [new StorageDriveInfo { Model = "SAMSUNG MZVL2512HCJQ-00BL2", SmartSource = "Windows WMI (Basic)" }]
        };

        // Case 1: Standard user without PawnIO and without smartctl -> InsufficientPermissions + MissingDependency + UnsupportedHardware
        var standardCtx = new SensorDiagnosticContext(
            IsElevated: false,
            IsPawnIoInstalled: false,
            LhmOpened: true,
            LhmFailureReason: null,
            CpuGhostZeroDetected: true,
            HasMotherboardOrSuperIoSensors: false,
            IsDiskSpdAvailable: false,
            DiskSpdPath: null,
            SmartCtlDiagnostics: new SmartCtlProbeDiagnostics(false, false, null, null, null, 0, 0, false, 0, "Not installed", []));

        var stdEntries = SensorDiagnosticsEvaluator.Evaluate(baseSnapshot, standardCtx);
        Assert.Equal(SensorAvailabilityReason.Available, stdEntries.Single(e => e.MetricName == "CPU Total Utilization").Status);
        Assert.Equal(SensorAvailabilityReason.InsufficientPermissions, stdEntries.Single(e => e.MetricName == "CPU Package Temperature").Status);
        Assert.Equal(SensorAvailabilityReason.InsufficientPermissions, stdEntries.Single(e => e.MetricName == "CPU Package Power (RAPL/SMU)").Status);
        Assert.Equal(SensorAvailabilityReason.MissingDependency, stdEntries.Single(e => e.MetricName == "Full SMART Diagnostics (NVMe & SATA)").Status);
        Assert.Equal(SensorAvailabilityReason.UnsupportedHardware, stdEntries.Single(e => e.MetricName == "Total Wall / PSU System Power").Status);
        Assert.Equal(SensorAvailabilityReason.UnsupportedHardware, stdEntries.Single(e => e.MetricName == "Internal ACPI Battery Health").Status);
        Assert.Equal(SensorAvailabilityReason.MissingDependency, stdEntries.Single(e => e.MetricName.Contains("DiskSpd")).Status);

        // Case 2: Administrator WITHOUT PawnIO -> MissingDependency specifically for PawnIO-backed sensors
        var adminNoPawnCtx = standardCtx with
        {
            IsElevated = true,
            IsPawnIoInstalled = false,
            SmartCtlDiagnostics = new SmartCtlProbeDiagnostics(true, true, @"tools\smartmontools\smartctl.exe", "smartctl 7.5 (r5714)", DateTime.UtcNow, 2, 2, false, 0, "OK", [])
        };
        var adminNoPawnEntries = SensorDiagnosticsEvaluator.Evaluate(baseSnapshot, adminNoPawnCtx);
        Assert.Equal(SensorAvailabilityReason.MissingDependency, adminNoPawnEntries.Single(e => e.MetricName == "CPU Package Temperature").Status);
        Assert.Equal(SensorAvailabilityReason.MissingDependency, adminNoPawnEntries.Single(e => e.MetricName == "Motherboard SuperIO Temps & Case/CPU Fans").Status);

        // Case 3: Administrator WITH PawnIO yet ghost 0.0 C returned -> SensorReadFailure (never fabricated!)
        var ghostFailCtx = adminNoPawnCtx with { IsPawnIoInstalled = true, CpuGhostZeroDetected = true };
        var ghostEntries = SensorDiagnosticsEvaluator.Evaluate(baseSnapshot, ghostFailCtx);
        Assert.Equal(SensorAvailabilityReason.SensorReadFailure, ghostEntries.Single(e => e.MetricName == "CPU Package Temperature").Status);
        Assert.Equal("N/A", ghostEntries.Single(e => e.MetricName == "CPU Package Temperature").CurrentValue);
        Assert.Equal(SensorAvailabilityReason.UnsupportedHardware, ghostEntries.Single(e => e.MetricName == "DIMM Thermal / DRAM Power Sensors").Status);
    }

    [Fact]
    public void SmartCtlJsonParser_ValidatesRealSamsungPm9a1AndSeagateSt1000Dm010Payloads()
    {
        const string samsungJson = """
        {
          "smartctl": { "version": [7, 5], "svn_revision": "5714", "exit_status": 0 },
          "device": { "name": "/dev/pd1", "type": "nvme", "protocol": "NVMe" },
          "model_name": "SAMSUNG MZVL2512HCJQ-00BL2",
          "serial_number": "SIM-NVME-00012345",
          "firmware_version": "CL1QGXA7",
          "user_capacity": { "bytes": 512110190592 },
          "temperature": { "current": 46 },
          "smart_status": { "passed": true, "nvme": { "value": 0 } },
          "nvme_smart_health_information_log": {
            "critical_warning": 0,
            "temperature": 46,
            "available_spare": 100,
            "available_spare_threshold": 10,
            "percentage_used": 7,
            "data_units_read": 84172947,
            "data_units_written": 66924297,
            "power_cycles": 4047,
            "power_on_hours": 2435,
            "unsafe_shutdowns": 811,
            "media_errors": 0,
            "num_err_log_entries": 0,
            "temperature_sensors": [46, 49]
          }
        }
        """;

        var meta = SmartCtlJsonParser.ParseDiagnosticMetadata(samsungJson);
        Assert.Equal("smartctl 7.5 (r5714)", meta.VersionString);
        Assert.False(meta.IsPermissionDenied);

        var pm9a1 = SmartCtlJsonParser.ParseDriveInfo(samsungJson, 1);
        Assert.NotNull(pm9a1);
        Assert.Equal("Samsung", pm9a1.Manufacturer);
        Assert.Equal(StorageMediaKind.NvmeSsd, pm9a1.MediaKind);
        Assert.Equal(HealthState.Healthy, pm9a1.HealthState);
        Assert.Equal(46, pm9a1.TemperatureC);
        Assert.Equal(2435, pm9a1.PowerOnHours);
        Assert.Equal(4047, pm9a1.PowerCycleCount);
        Assert.Equal(7, pm9a1.WearLevelUsedPercent);
        Assert.Equal(93, pm9a1.HealthRemainingPercent);
        Assert.Equal(811, pm9a1.UnsafeShutdowns);
        Assert.Equal(0, pm9a1.MediaErrors);
        Assert.Equal(66_924_297L * 512_000L, pm9a1.TotalBytesWritten);

        const string seagateJson = """
        {
          "smartctl": { "version": [7, 5], "svn_revision": "5714", "exit_status": 4 },
          "device": { "name": "/dev/pd0", "type": "ata", "protocol": "ATA" },
          "model_family": "Seagate BarraCuda 3.5 (CMR)",
          "model_name": "ST1000DM010-2EP102",
          "serial_number": "SIM-HDD-00067890",
          "firmware_version": "1001",
          "smart_status": { "passed": true },
          "power_on_time": { "hours": 1521 },
          "power_cycle_count": 1297,
          "temperature": { "current": 33 },
          "ata_smart_attributes": {
            "table": [
              { "id": 4, "name": "Start_Stop_Count", "value": 99, "worst": 99, "raw": { "value": 1854, "string": "1854" } },
              { "id": 5, "name": "Reallocated_Sector_Ct", "value": 100, "worst": 100, "raw": { "value": 0, "string": "0" } },
              { "id": 9, "name": "Power_On_Hours", "value": 99, "worst": 99, "raw": { "value": 1521, "string": "1521" } },
              { "id": 12, "name": "Power_Cycle_Count", "value": 99, "worst": 99, "raw": { "value": 1297, "string": "1297" } },
              { "id": 187, "name": "Reported_Uncorrect", "value": 97, "worst": 97, "raw": { "value": 3, "string": "3" } },
              { "id": 193, "name": "Load_Cycle_Count", "value": 100, "worst": 100, "raw": { "value": 1924, "string": "1924" } },
              { "id": 194, "name": "Temperature_Celsius", "value": 33, "worst": 18, "raw": { "value": 77309411361, "string": "33 (0 18 0 0 0)" } },
              { "id": 197, "name": "Current_Pending_Sector", "value": 100, "worst": 100, "raw": { "value": 0, "string": "0" } },
              { "id": 198, "name": "Offline_Uncorrectable", "value": 100, "worst": 100, "raw": { "value": 0, "string": "0" } },
              { "id": 241, "name": "Total_LBAs_Written", "value": 100, "worst": 253, "raw": { "value": 9508692892, "string": "9508692892" } },
              { "id": 242, "name": "Total_LBAs_Read", "value": 100, "worst": 253, "raw": { "value": 13718907007, "string": "13718907007" } }
            ]
          }
        }
        """;

        var hdd = SmartCtlJsonParser.ParseDriveInfo(seagateJson, 0);
        Assert.NotNull(hdd);
        Assert.Equal("Seagate", hdd.Manufacturer);
        Assert.Equal(StorageMediaKind.Hdd, hdd.MediaKind);
        Assert.Equal(33, hdd.TemperatureC);
        Assert.Equal(1521, hdd.PowerOnHours);
        Assert.Equal(1297, hdd.PowerCycleCount);
        Assert.Equal(1854, hdd.StartStopCount);
        Assert.Equal(1924, hdd.LoadUnloadCycleCount);
        Assert.Equal(0, hdd.ReallocatedSectors);
        Assert.Equal(0, hdd.PendingSectors);
        Assert.Equal(0, hdd.UncorrectableSectors);
        Assert.Equal(3, hdd.MediaErrors);
        Assert.Equal(9_508_692_892L * 512L, hdd.TotalBytesWritten);
        Assert.Equal(13_718_907_007L * 512L, hdd.TotalBytesRead);
        // 3 reported uncorrectable errors with 0 pending/reallocated/offline uncorrectable -> Warning (not fabricated Healthy!)
        Assert.Equal(HealthState.Warning, hdd.HealthState);
        Assert.Contains(hdd.SmartAttributes, a => a.Id == 187 && a.Status == HealthState.Warning);
        Assert.NotEmpty(hdd.SmartWarnings);
    }

    [Fact]
    public async Task SqliteHistoryRepository_PersistentWalConnectionWritesAndDisposesCleanly()
    {
        var tempDb = Path.Combine(Path.GetTempPath(), $"SystemPulsePro_WalTest_{Guid.NewGuid():N}.db");
        try
        {
            using (var repo = new SqliteHistoryRepository(tempDb))
            {
                await repo.InitializeAsync();
                var now = DateTime.UtcNow;
                for (int i = 0; i < 10; i++)
                {
                    await repo.InsertSampleAsync(new TelemetryHistorySample(
                        0, now.AddSeconds(i), 15.0 + i, 45.0, 22.0, 8.0, 40.0, 17.5, 42.0, 46.0, 58.0, true, 92));
                }

                var queried = await repo.QuerySamplesAsync(now.AddMinutes(-1), now.AddMinutes(1), 50);
                Assert.Equal(10, queried.Count);
            }

            // Ensure file is not locked after Dispose()
            Assert.True(File.Exists(tempDb));
            File.Delete(tempDb);
        }
        finally
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                try { if (File.Exists(tempDb + suffix)) File.Delete(tempDb + suffix); } catch { }
            }
        }
    }
}
