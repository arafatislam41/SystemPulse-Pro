using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Parsers;
using SystemPulsePro.Infrastructure.Diagnostics;
using SystemPulsePro.Infrastructure.Hardware;
using Xunit;

namespace SystemPulsePro.Tests;

public sealed class ProductionAuditTests
{
    [Fact]
    public void PowerMetrics_PreventsDuplicateSubRailAndIntegratedGpuDoubleCounting()
    {
        var cpu = new CpuMetrics { Name = "Intel Core i7", PackagePowerWatts = 45.0, PowerProvenance = DataProvenance.Measured };
        var gpus = new List<GpuMetrics>
        {
            new() { Name = "Intel UHD Graphics 770", IsIntegrated = true, PowerWatts = 12.0, PowerProvenance = DataProvenance.Measured },
            new() { Name = "NVIDIA GeForce RTX 4070", IsIntegrated = false, PowerWatts = 120.0, PowerProvenance = DataProvenance.Measured }
        };
        var rails = new List<PowerRailReading>
        {
            new("CPU", "CPU Package", 45.0, DataProvenance.Measured, "RAPL", IsSubRail: false),
            new("CPU", "CPU Package", 45.0, DataProvenance.Measured, "RAPL", IsSubRail: false), // intentional duplicate
            new("CPU", "CPU Cores (Sub-rail)", 33.0, DataProvenance.Measured, "RAPL", IsSubRail: true),
            new("GPU (NVIDIA GeForce RTX 4070)", "GPU Package", 120.0, DataProvenance.Measured, "NVML", IsSubRail: false)
        };

        var metrics = LibreHardwareMonitorService.BuildPowerMetrics(
            cpu, gpus, dramW: null, psuW: null,
            new BatteryMetrics { HasBattery = false, IsAcConnected = true },
            new RamMetrics { Modules = [new("A1", "Corsair", "CMK", 16L << 30, 3200, 3200, "DDR4", "DIMM")] },
            [new StorageDriveInfo { MediaKind = StorageMediaKind.NvmeSsd }],
            rails,
            new AppSettings { EnableEstimatedPowerFallback = true });

        // Must sum ONLY CPU Package (45) + Discrete GPU (120) = 165 W (NOT +12 iGPU, NOT +33 sub-rail!)
        Assert.Equal(165.0, metrics.MeasuredComponentSumWatts);
        Assert.Contains("iGPU excluded", metrics.MeasuredComponentSummary, StringComparison.OrdinalIgnoreCase);

        // Wall power must stay strictly Unavailable when no PSU/battery discharge rail exists
        Assert.Null(metrics.WallPowerWatts);
        Assert.Equal(DataProvenance.Unavailable, metrics.WallPowerProvenance);

        // Estimated system total must be clearly marked Estimated and > measured sum
        Assert.NotNull(metrics.EstimatedSystemWatts);
        Assert.True(metrics.EstimatedSystemWatts > 165.0);
        Assert.Equal(DataProvenance.Estimated, metrics.SystemTotalProvenance);

        // Duplicate rail entry must be deduplicated
        Assert.Equal(1, metrics.Rails.Count(r => r.Component == "CPU" && r.SensorName == "CPU Package"));
    }

    [Fact]
    public void PowerMetrics_RefusesSystemEstimateWhenCpuPowerIsUnavailable()
    {
        var cpu = new CpuMetrics { Name = "AMD Ryzen 5 5600", PackagePowerWatts = null, PowerProvenance = DataProvenance.Unavailable };
        var gpus = new List<GpuMetrics>
        {
            new() { Name = "NVIDIA GeForce GTX 960", IsIntegrated = false, PowerWatts = 17.6, PowerProvenance = DataProvenance.Measured }
        };

        var metrics = LibreHardwareMonitorService.BuildPowerMetrics(
            cpu, gpus, dramW: null, psuW: null,
            new BatteryMetrics { HasBattery = false, IsAcConnected = true },
            new RamMetrics(),
            [],
            [],
            new AppSettings { EnableEstimatedPowerFallback = true });

        Assert.Equal(17.6, metrics.MeasuredComponentSumWatts);
        Assert.Null(metrics.EstimatedSystemWatts);
        Assert.Null(metrics.WallPowerWatts);
        Assert.Contains("cannot be estimated without measured CPU package power", metrics.EstimationMethodology, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SmartCtlJsonParser_HandlesManufacturerSpecificUnitsAndDistinguishesWearFromHealth()
    {
        // 1. Kingston SATA SSD with GiB unit on ID 241 (must NOT multiply by 512 bytes!)
        const string kingstonJson = """
        {
          "device": { "name": "/dev/sda", "protocol": "ATA" },
          "model_name": "KINGSTON SA400S37480G",
          "rotation_rate": 0,
          "smart_status": { "passed": true },
          "ata_smart_attributes": {
            "table": [
              { "id": 9, "name": "Power_On_Hours", "value": 100, "worst": 100, "thresh": 0, "when_failed": "", "raw": { "value": 5200, "string": "5200 (12 0 0)" } },
              { "id": 231, "name": "SSD_Life_Left", "value": 94, "worst": 94, "thresh": 10, "when_failed": "", "raw": { "value": 6, "string": "6" } },
              { "id": 241, "name": "Total_Writes_GiB", "value": 100, "worst": 100, "thresh": 0, "when_failed": "", "raw": { "value": 4096, "string": "4096" } }
            ]
          }
        }
        """;

        var kingston = SmartCtlJsonParser.ParseDriveInfo(kingstonJson, 0);
        Assert.NotNull(kingston);
        Assert.Equal("Kingston", kingston.Manufacturer);
        Assert.Equal(5200, kingston.PowerOnHours);
        Assert.Equal(4096L * 1024L * 1024L * 1024L, kingston.TotalBytesWritten); // 4 TiB exact!
        Assert.Equal(94, kingston.HealthRemainingPercent);
        Assert.Equal(6, kingston.WearLevelUsedPercent);

        // 2. Low-wear NVMe SSD with media errors -> Endurance Left is 98%, yet Actual Device Health MUST be Critical!
        const string failingNvmeJson = """
        {
          "device": { "name": "/dev/nvme0", "protocol": "NVMe" },
          "model_name": "WD Black SN850X 1000GB",
          "smart_status": { "passed": true },
          "nvme_smart_health_information_log": {
            "critical_warning": 0,
            "temperature": 42,
            "available_spare": 100,
            "available_spare_threshold": 10,
            "percentage_used": 2,
            "media_errors": 5
          }
        }
        """;

        var nvme = SmartCtlJsonParser.ParseDriveInfo(failingNvmeJson, 1);
        Assert.NotNull(nvme);
        Assert.Equal("Western Digital", nvme.Manufacturer);
        Assert.Equal(2, nvme.WearLevelUsedPercent);
        Assert.Equal(98, nvme.HealthRemainingPercent);
        Assert.Equal(HealthState.Critical, nvme.HealthState); // Actual device health != wear %!
        Assert.Contains("Health: Critical", nvme.EstimatedLifetimeUsage);

        // 3. HDD with colliding vendor attribute ID 231 must NEVER be interpreted as SSD remaining life
        const string hddJson = """
        {
          "device": { "name": "/dev/sdb", "protocol": "ATA" },
          "model_name": "ST1000DM010-2EP102",
          "rotation_rate": 7200,
          "smart_status": { "passed": true },
          "ata_smart_attributes": {
            "table": [
              { "id": 231, "name": "Unknown_Attribute", "value": 100, "worst": 100, "thresh": 0, "when_failed": "", "raw": { "value": 0, "string": "0" } },
              { "id": 241, "name": "Unknown_Vendor_Counter", "value": 100, "worst": 100, "thresh": 0, "when_failed": "", "raw": { "value": 12345, "string": "12345" } }
            ]
          }
        }
        """;

        var hdd = SmartCtlJsonParser.ParseDriveInfo(hddJson, 2);
        Assert.NotNull(hdd);
        Assert.Null(hdd.WearLevelUsedPercent);
        Assert.Null(hdd.HealthRemainingPercent);
        Assert.Null(hdd.TotalBytesWritten); // Unknown vendor unit -> N/A, never guessed!
    }

    [Fact]
    public void ComputerAgeEstimator_AvoidsFalseConfidenceOnBiosAndOsDatesAlone()
    {
        var now = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);
        var info = ComputerAgeEstimator.Estimate(
            biosReleaseDateUtc: new DateTime(2026, 1, 4, 0, 0, 0, DateTimeKind.Utc),
            windowsInstallDateUtc: new DateTime(2026, 8, 13, 0, 0, 0, DateTimeKind.Utc),
            lastBootTimeUtc: now.AddHours(-2),
            currentUptime: TimeSpan.FromHours(2),
            bootMode: FirmwareBootMode.Uefi,
            hardwareDates: [],
            recentEvents: [],
            recordedBootCount: 160,
            recordedCleanShutdownCount: 100,
            recordedUnexpectedShutdownCount: 10,
            earliestEventLogDateUtc: new DateTime(2026, 8, 19, 0, 0, 0, DateTimeKind.Utc),
            eventLogStatusNote: "Analyzed 600 records",
            drives: null,
            referenceNowUtc: now);

        Assert.Equal(AgeConfidenceLevel.Low, info.Confidence);
        Assert.Contains("indirect", info.EstimatedAgeDisplay, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DiskPartitionLayoutBuilder_ClassifiesLinuxFilesystemAndSwapGuids()
    {
        const long gb = 1024L * 1024L * 1024L;
        var layout = DiskPartitionLayoutBuilder.Build(1, PartitionStyle.Gpt, 100 * gb, 512, 4096, FirmwareBootMode.Uefi,
        [
            new RawPartitionEntry(1, 1024 * 1024, 24 * gb, null, null, null, "{0fc63daf-8483-4772-8e79-3d69d8477de4}", null, false, false, false, true),
            new RawPartitionEntry(2, 24 * gb + 1024 * 1024, 2 * gb, null, null, null, "{0657fd6d-a4ab-43c4-84e5-0933c84b4f4f}", null, false, false, false, true)
        ]);

        Assert.Equal(PartitionRole.LinuxFilesystem, layout.Partitions[0].Role);
        Assert.Equal("Linux FS", layout.Partitions[0].FileSystem);
        Assert.Equal(PartitionRole.LinuxSwap, layout.Partitions[1].Role);
        Assert.Equal("Linux Swap", layout.Partitions[1].FileSystem);
    }

    [Fact]
    public async Task BenchmarkService_NeverOverwritesOrDeletesExistingUserFilesInTargetFolder()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"SystemPulsePro_SafeBench_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var sentinelFile = Path.Combine(tempDir, "important_user_data.txt");
        const string sentinelContent = "DO NOT MODIFY OR DELETE THIS USER FILE";
        await File.WriteAllTextAsync(sentinelFile, sentinelContent);

        try
        {
            var svc = new DiskSpdBenchmarkService();
            var res = await svc.RunBenchmarkAsync(new BenchmarkRequest
            {
                TargetDriveRoot = Path.GetPathRoot(tempDir) ?? @"C:\",
                CustomDirectory = tempDir,
                TestFileSizeMb = 32,
                DurationSecondsPerPhase = 2,
                ReadOnlyMode = false, // Even in read+write mode, must only touch isolated scratch file!
                Preset = BenchmarkPreset.QuickSafe
            }, null);

            Assert.True(res.Succeeded, res.ErrorMessage);
            Assert.True(File.Exists(sentinelFile));
            Assert.Equal(sentinelContent, await File.ReadAllTextAsync(sentinelFile));
            // Only the untouched user sentinel file may remain (zero benchmark temp files left behind)
            Assert.Single(Directory.GetFileSystemEntries(tempDir));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }
}
