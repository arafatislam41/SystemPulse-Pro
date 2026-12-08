using System.IO.Compression;
using System.Text;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Localization;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Parsers;
using SystemPulsePro.Infrastructure.Diagnostics;
using SystemPulsePro.Infrastructure.Hardware;
using SystemPulsePro.Setup;
using Xunit;

namespace SystemPulsePro.Tests;

/// <summary>
/// Regression tests for issues uncovered during the v1.1.0 -> v1.1.1 public-release readiness audit:
/// - Unhealthy-drive benchmark protection (prevents stressing deteriorating drives by default)
/// - Full 17-module English/Bengali (en/bn) localization coverage
/// - SMART SATA SSD temperature & packed sector counter accuracy
/// - Stale snapshot propagation in SensorDiagnosticsEvaluator
/// - Canonical Zip-Slip defense, required license payload verification, and atomic upgrade rollback in InstallerEngine
/// </summary>
public sealed class ReleaseReadinessRegressionTests
{
    [Fact]
    public async Task DriveBenchmarkSafetyPolicy_BlocksDeterioratingHddAndRefusesDiskIo()
    {
        var failingHdd = new StorageDriveInfo
        {
            DiskIndex = 1,
            Model = "Simulated Deteriorating 1TB HDD",
            MediaKind = StorageMediaKind.Hdd,
            HealthState = HealthState.Critical,
            HealthSummary = "37 unrecovered media errors; 8 offline uncorrectable sectors; 8 pending sectors",
            SmartOverallPassed = true,
            PendingSectors = 8,
            UncorrectableSectors = 8,
            MediaErrors = 37,
            DriveLetters = ["D:", "E:"]
        };

        var eval = DriveBenchmarkSafetyPolicy.Evaluate("D:\\", [failingHdd]);
        Assert.False(eval.IsSafeToBenchmark);
        Assert.True(eval.IsHardBlockedCritical);
        Assert.Equal(HealthState.Critical, eval.EvaluatedHealth);
        Assert.Contains("BENCHMARK BLOCKED", eval.SummaryMessage);
        Assert.True(eval.FaultIndicators.Count >= 3);

        // Verify DiskSpdBenchmarkService refuses to touch disk or create any scratch directory
        var scratchDir = Path.Combine(Path.GetTempPath(), $"SPP_BlockedGuard_{Guid.NewGuid():N}");
        var svc = new DiskSpdBenchmarkService();
        var req = new BenchmarkRequest
        {
            TargetDriveRoot = "D:\\",
            CustomDirectory = scratchDir,
            TestFileSizeMb = 64,
            DurationSecondsPerPhase = 2,
            TargetPhysicalDrive = failingHdd,
            AllowUnhealthyDriveOverride = false
        };

        var result = await svc.RunBenchmarkAsync(req, configuredDiskSpdPath: null);
        Assert.False(result.Succeeded);
        Assert.Contains("BENCHMARK BLOCKED", result.ErrorMessage);
        Assert.False(Directory.Exists(scratchDir), "Blocked benchmark must never create directories or touch disk.");
    }

    [Fact]
    public void DriveBenchmarkSafetyPolicy_AllowsHealthyDriveAndBlocksWarningDriveByDefault()
    {
        var healthySsd = new StorageDriveInfo
        {
            DiskIndex = 0,
            Model = "Simulated Healthy NVMe",
            MediaKind = StorageMediaKind.NvmeSsd,
            HealthState = HealthState.Healthy,
            SmartOverallPassed = true,
            WearLevelUsedPercent = 4,
            PendingSectors = 0,
            UncorrectableSectors = 0,
            MediaErrors = 0,
            DriveLetters = ["C:"]
        };

        var warningSsd = new StorageDriveInfo
        {
            DiskIndex = 2,
            Model = "Simulated Aged SATA SSD",
            MediaKind = StorageMediaKind.SataSsd,
            HealthState = HealthState.Warning,
            HealthSummary = "Elevated SSD wear (82% used)",
            SmartOverallPassed = true,
            WearLevelUsedPercent = 82,
            DriveLetters = ["F:"]
        };

        var healthyEval = DriveBenchmarkSafetyPolicy.Evaluate("C:\\", [healthySsd, warningSsd]);
        Assert.True(healthyEval.IsSafeToBenchmark);
        Assert.False(healthyEval.IsHardBlockedCritical);

        var warningEval = DriveBenchmarkSafetyPolicy.Evaluate("F:\\", [healthySsd, warningSsd]);
        Assert.False(warningEval.IsSafeToBenchmark);
        Assert.False(warningEval.IsHardBlockedCritical);
        Assert.Equal(HealthState.Warning, warningEval.EvaluatedHealth);
    }

    [Fact]
    public void LocalizationCatalog_CoversAllSeventeenModulesAndStaleAndSafetyKeysInEnAndBn()
    {
        var moduleKeys = new[]
        {
            "dashboard", "cpu", "gpu", "ram", "ssd", "hdd", "benchmark",
            "power", "thermal", "battery", "hwinfo", "diagnostics",
            "history", "alerts", "export", "settings", "about"
        };

        var en = LocalizationCatalog.GetStrings("en");
        var bn = LocalizationCatalog.GetStrings("bn");
        Assert.Equal(en.Count, bn.Count);

        foreach (var mod in moduleKeys)
        {
            var titleKey = $"Page.{mod}.Title";
            var subKey = $"Page.{mod}.Subtitle";
            Assert.True(en.ContainsKey(titleKey), $"Missing English key {titleKey}");
            Assert.True(en.ContainsKey(subKey), $"Missing English key {subKey}");
            Assert.True(bn.ContainsKey(titleKey), $"Missing Bengali key {titleKey}");
            Assert.True(bn.ContainsKey(subKey), $"Missing Bengali key {subKey}");
            Assert.True(ContainsBengaliScript(bn[titleKey]), $"Bengali title '{bn[titleKey]}' for {titleKey} should contain Bengali script.");
            Assert.True(ContainsBengaliScript(bn[subKey]), $"Bengali subtitle '{bn[subKey]}' for {subKey} should contain Bengali script.");
        }

        Assert.True(ContainsBengaliScript(bn["Header.Stale"]));
        Assert.True(ContainsBengaliScript(bn["Benchmark.UnhealthyTitle"]));
        Assert.True(ContainsBengaliScript(bn["Splash.Initializing"]));
    }

    [Fact]
    public void SmartCtlJsonParser_SataSsdAt52CIsHealthyAndMasksHighBitSectorFlags()
    {
        const string sataSsdJson = """
        {
          "smartctl": { "version": [7, 5], "exit_status": 0 },
          "device": { "name": "/dev/pd0", "type": "ata", "protocol": "ATA" },
          "model_name": "Samsung SSD 870 EVO 1TB",
          "serial_number": "TEST-SATA-001",
          "firmware_version": "SVT02B6Q",
          "rotation_rate": 0,
          "smart_status": { "passed": true },
          "temperature": { "current": 52 },
          "ata_smart_attributes": {
            "table": [
              { "id": 5, "name": "Reallocated_Sector_Ct", "value": 100, "worst": 100, "thresh": 10, "when_failed": "", "raw": { "value": 4294967296, "string": "0" } },
              { "id": 190, "name": "Airflow_Temperature_Cel", "value": 48, "worst": 45, "thresh": 0, "when_failed": "", "raw": { "value": 52, "string": "52" } }
            ]
          }
        }
        """;

        var drive = SmartCtlJsonParser.ParseDriveInfo(sataSsdJson, 0);
        Assert.NotNull(drive);
        Assert.Equal(StorageMediaKind.SataSsd, drive.MediaKind);
        Assert.Equal(0, drive.ReallocatedSectors);
        Assert.Equal(HealthState.Healthy, drive.HealthState);
        Assert.All(drive.SmartAttributes, a => Assert.Equal(HealthState.Healthy, a.Status));
    }

    [Fact]
    public void SensorDiagnosticsEvaluator_FlagsStaleSnapshotExplicitly()
    {
        var snap = new HardwareSnapshot
        {
            TimestampUtc = DateTime.UtcNow.AddSeconds(-30),
            IsSnapshotStale = true,
            Cpu = new CpuMetrics { Name = "Test CPU", TotalLoadPercent = 25.0 }
        };

        var ctx = new SensorDiagnosticContext(
            IsElevated: false,
            IsPawnIoInstalled: false,
            LhmOpened: true,
            LhmFailureReason: null,
            CpuGhostZeroDetected: false,
            HasMotherboardOrSuperIoSensors: false,
            IsDiskSpdAvailable: false,
            DiskSpdPath: null,
            SmartCtlDiagnostics: new SmartCtlProbeDiagnostics(true, true, @"tools\smartmontools\smartctl.exe", "smartctl 7.5", DateTime.UtcNow, 1, 1, false, 0, "OK", []),
            IsSnapshotStale: true);

        var entries = SensorDiagnosticsEvaluator.Evaluate(snap, ctx);
        var cpuUtil = entries.Single(e => e.MetricName == "CPU Total Utilization");
        Assert.Equal(SensorAvailabilityReason.StaleReading, cpuUtil.Status);
        Assert.True(cpuUtil.IsStale);
        Assert.Contains("Stale", cpuUtil.CurrentValue);
    }

    [Fact]
    public void InstallerEngine_BlocksZipSlipTraversalAndSiblingPrefixEscape()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"SPP_ZipSlipTest_{Guid.NewGuid():N}");
        var targetDir = Path.Combine(tempRoot, "App");
        var siblingDir = Path.Combine(tempRoot, "AppEvil");
        Directory.CreateDirectory(tempRoot);

        try
        {
            // Sibling prefix bypass attempt: ..\AppEvil\pwn.txt resolves to tempRoot\AppEvil\pwn.txt
            // which starts with "tempRoot\App" if a trailing separator check is missing!
            using var zipMem = CreateZipStream(new Dictionary<string, string>
            {
                ["SystemPulsePro.exe"] = "stub",
                ["..\\AppEvil\\pwn.txt"] = "escaped"
            });

            Assert.Throws<InvalidDataException>(() =>
                InstallerEngine.DeployArchiveTransactional(zipMem, targetDir));

            Assert.False(File.Exists(Path.Combine(siblingDir, "pwn.txt")));
            Assert.False(Directory.Exists(targetDir));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void InstallerEngine_RejectsPayloadMissingLicensesWithoutTouchingExistingInstall()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"SPP_LicenseCheck_{Guid.NewGuid():N}");
        var installDir = Path.Combine(tempRoot, "SystemPulsePro");
        Directory.CreateDirectory(installDir);
        File.WriteAllText(Path.Combine(installDir, "SystemPulsePro.exe"), "PREVIOUS_V110_BINARY");

        try
        {
            // Payload missing LICENSE & THIRD_PARTY_LICENSES.txt must fail in staging
            using var badZip = CreateZipStream(new Dictionary<string, string>
            {
                ["SystemPulsePro.exe"] = "NEW_V111_BINARY",
                ["tools/smartmontools/smartctl.exe"] = "SMARTCTL_STUB"
            });

            Assert.Throws<IOException>(() =>
                InstallerEngine.DeployArchiveTransactional(badZip, installDir));

            // Existing v1.1.0 installation remains untouched
            Assert.Equal("PREVIOUS_V110_BINARY", File.ReadAllText(Path.Combine(installDir, "SystemPulsePro.exe")));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void InstallerEngine_TransactionalUpgradeRollsBackAutomaticallyOnCommitFailure()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"SPP_RollbackTest_{Guid.NewGuid():N}");
        var installDir = Path.Combine(tempRoot, "SystemPulsePro");
        Directory.CreateDirectory(Path.Combine(installDir, "tools", "smartmontools"));
        File.WriteAllText(Path.Combine(installDir, "SystemPulsePro.exe"), "EXISTING_V110_EXE");
        File.WriteAllText(Path.Combine(installDir, "tools", "smartmontools", "smartctl.exe"), "EXISTING_SMARTCTL");
        File.WriteAllText(Path.Combine(installDir, "LICENSE"), "MIT");
        File.WriteAllText(Path.Combine(installDir, "THIRD_PARTY_LICENSES.txt"), "NOTICES");

        try
        {
            using var validNewZip = CreateZipStream(new Dictionary<string, string>
            {
                ["SystemPulsePro.exe"] = "NEW_V111_EXE",
                ["tools/smartmontools/smartctl.exe"] = "NEW_SMARTCTL",
                ["LICENSE"] = "MIT 1.1.1",
                ["THIRD_PARTY_LICENSES.txt"] = "NOTICES 1.1.1"
            });

            // Inject a failure right after existing install was backed up and before commit
            Assert.Throws<IOException>(() =>
                InstallerEngine.DeployArchiveTransactional(
                    validNewZip,
                    installDir,
                    verb: "Upgrading",
                    selfExePath: null,
                    progress: null,
                    beforeCommitHook: _ => throw new IOException("Simulated disk fault during upgrade commit")));

            // Automatic rollback MUST have restored the previous v1.1.0 installation intact!
            Assert.True(Directory.Exists(installDir));
            Assert.Equal("EXISTING_V110_EXE", File.ReadAllText(Path.Combine(installDir, "SystemPulsePro.exe")));
            Assert.Equal("EXISTING_SMARTCTL", File.ReadAllText(Path.Combine(installDir, "tools", "smartmontools", "smartctl.exe")));

            // Temporary staging and backup sibling directories must be cleaned up
            var leftovers = Directory.GetDirectories(tempRoot, ".spp_*");
            Assert.Empty(leftovers);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void LibreHardwareMonitorService_FiltersStaticThermalThresholdsAndClassifiesStandbyRails()
    {
        // Static firmware threshold/limit/delta sensors MUST be excluded from live thermals & peak temperature
        Assert.True(LibreHardwareMonitorService.IsNonLiveTemperatureSensor("Warning Temperature"));
        Assert.True(LibreHardwareMonitorService.IsNonLiveTemperatureSensor("Critical Temperature"));
        Assert.True(LibreHardwareMonitorService.IsNonLiveTemperatureSensor("Distance to TjMax"));
        Assert.True(LibreHardwareMonitorService.IsNonLiveTemperatureSensor("Thermal Sensor Critical High Limit"));
        Assert.True(LibreHardwareMonitorService.IsNonLiveTemperatureSensor("Thermal Sensor High Limit"));
        Assert.True(LibreHardwareMonitorService.IsNonLiveTemperatureSensor("TjMax"));

        // Genuine live temperature diodes MUST pass through cleanly
        Assert.False(LibreHardwareMonitorService.IsNonLiveTemperatureSensor("Temperature"));
        Assert.False(LibreHardwareMonitorService.IsNonLiveTemperatureSensor("Temperature 1"));
        Assert.False(LibreHardwareMonitorService.IsNonLiveTemperatureSensor("Temperature 2"));
        Assert.False(LibreHardwareMonitorService.IsNonLiveTemperatureSensor("Core (Tctl/Tdie)"));
        Assert.False(LibreHardwareMonitorService.IsNonLiveTemperatureSensor("CCD1 (Tdie)"));
        Assert.False(LibreHardwareMonitorService.IsNonLiveTemperatureSensor("GPU Core"));
        Assert.False(LibreHardwareMonitorService.IsNonLiveTemperatureSensor("GPU Hot Spot"));
        Assert.False(LibreHardwareMonitorService.IsNonLiveTemperatureSensor("Temperature #1"));

        // SuperIO standby & ATX rail classification
        Assert.Equal("Standby Rail", LibreHardwareMonitorService.ClassifyVoltageRole("+3V Standby"));
        Assert.Equal("Standby Rail", LibreHardwareMonitorService.ClassifyVoltageRole("5VSB"));
        Assert.Equal("+3.3V Rail", LibreHardwareMonitorService.ClassifyVoltageRole("+3.3V"));
        Assert.Equal("CPU Vcore", LibreHardwareMonitorService.ClassifyVoltageRole("Vcore"));
    }

    private static MemoryStream CreateZipStream(Dictionary<string, string> entries)
    {
        var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = archive.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
                writer.Write(content);
            }
        }
        ms.Position = 0;
        return ms;
    }

    private static bool ContainsBengaliScript(string text) =>
        text.Any(c => c is >= '\u0980' and <= '\u09FF');
}
