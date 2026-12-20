using System.Text;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Export;
using SystemPulsePro.Core.Localization;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Security;
using SystemPulsePro.Core.Services;
using SystemPulsePro.Infrastructure.Persistence;
using Xunit;

namespace SystemPulsePro.Tests;

public sealed class V130ComprehensiveAuditTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"sp_v130_audit_{Guid.NewGuid():N}");

    public V130ComprehensiveAuditTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void SystemTray_100CloseRestoreCycles_ConsistentPolicyAndSingleOneTimeNotice()
    {
        bool noticeShown = false;
        int noticesEmitted = 0;

        for (int i = 0; i < 100; i++)
        {
            var decision = TrayClosePolicyEvaluator.EvaluateWindowClose(new TrayCloseContext(
                CloseToSystemTray: true,
                IsExplicitExitRequested: false,
                IsSystemSessionEnding: false,
                IsUpdateOrInstallerExit: false,
                IsAutomatedRun: false,
                IsActiveDiagnosticRunning: false,
                ShowBackgroundNotifications: true,
                HasShownBackgroundTrayNotice: noticeShown));

            Assert.Equal(TrayWindowAction.HideToTray, decision.Action);
            if (decision.ShouldShowOneTimeBackgroundNotice)
            {
                noticesEmitted++;
                noticeShown = true;
            }
        }

        Assert.Equal(1, noticesEmitted);

        // Explicit exit always terminates immediately
        var exitDecision = TrayClosePolicyEvaluator.EvaluateWindowClose(new TrayCloseContext(
            CloseToSystemTray: true,
            IsExplicitExitRequested: true,
            IsSystemSessionEnding: false,
            IsUpdateOrInstallerExit: false,
            IsAutomatedRun: false,
            IsActiveDiagnosticRunning: false,
            ShowBackgroundNotifications: true,
            HasShownBackgroundTrayNotice: true));
        Assert.Equal(TrayWindowAction.AllowRealClose, exitDecision.Action);
    }

    [Fact]
    public async Task StorageHistory_IdenticalModelsDistinctSerials_AndSurvivesDatabaseRestart()
    {
        string dbPath = Path.Combine(_tempDir, "history.db");
        var driveA = new StorageDriveInfo { Model = "Samsung 990 PRO 1TB", SerialNumber = "S6Z2NX0T111111A", InterfaceBus = "NVMe", MediaKind = StorageMediaKind.NvmeSsd, TemperatureC = 38.0, HealthState = HealthState.Healthy };
        var driveB = new StorageDriveInfo { Model = "Samsung 990 PRO 1TB", SerialNumber = "S6Z2NX0T222222B", InterfaceBus = "NVMe", MediaKind = StorageMediaKind.NvmeSsd, TemperatureC = 42.0, HealthState = HealthState.Healthy };

        var snapA = DriveIdentityResolver.FromStorageDrive(driveA, DateTime.UtcNow.AddMinutes(-10));
        var snapB = DriveIdentityResolver.FromStorageDrive(driveB, DateTime.UtcNow.AddMinutes(-10));
        Assert.NotEqual(snapA.DriveUid, snapB.DriveUid);

        // Write in Session 1
        using (var repo1 = new SqliteHistoryRepository(dbPath))
        {
            await repo1.InitializeAsync();
            await repo1.InsertStorageHealthSnapshotAsync(snapA);
            await repo1.InsertStorageHealthSnapshotAsync(snapB);
        }

        // Reopen in Session 2 (simulating app restart)
        using (var repo2 = new SqliteHistoryRepository(dbPath))
        {
            await repo2.InitializeAsync();
            var tracked = await repo2.GetTrackedStorageDrivesAsync();
            Assert.Equal(2, tracked.Count);
            var rowsA = await repo2.GetStorageHealthHistoryAsync(snapA.DriveUid, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddMinutes(5));
            Assert.Single(rowsA);
            Assert.Equal(38.0, rowsA[0].TemperatureC);
        }
    }

    [Fact]
    public void EarlyWarningEngine_AllScenarios_AcknowledgeSnoozeCooldownAndResolution()
    {
        var engine = new HardwareFailureWarningEngine { DefaultCooldown = TimeSpan.FromMinutes(15) };
        var now = DateTime.UtcNow;

        var drive = new StorageDriveInfo
        {
            Model = "Test NVMe",
            SerialNumber = "SN-TEST-99",
            MediaKind = StorageMediaKind.NvmeSsd,
            HealthState = HealthState.Critical,
            ReallocatedSectors = 10,
            PendingSectors = 4,
            UncorrectableSectors = 2,
            AvailableSparePercent = 5,
            AvailableSpareThresholdPercent = 10,
            SmartAttributes = [new SmartAttribute(0xC7, "UltraDMA CRC Error Count", 100, 100, 0, 12, "0x0C", HealthState.Warning)]
        };
        var prevSnap = DriveIdentityResolver.FromStorageDrive(drive with
        {
            ReallocatedSectors = 8,
            PendingSectors = 2,
            UncorrectableSectors = 1,
            SmartAttributes = [new SmartAttribute(0xC7, "UltraDMA CRC Error Count", 100, 100, 0, 5, "0x05", HealthState.Healthy)]
        }, now.AddHours(-1));

        var snap = new HardwareSnapshot
        {
            Cpu = new CpuMetrics { Name = "Test CPU", PackageTemperatureC = 99.0, IsThermalThrottling = true },
            Gpus = [new GpuMetrics { Name = "Test GPU", TemperatureC = 96.0 }],
            Battery = new BatteryMetrics { HasBattery = true, WearLevelPercent = 45.0 },
            StorageDrives = [drive]
        };

        var prevMap = new Dictionary<string, StorageHealthSnapshotRecord> { [prevSnap.DriveUid] = prevSnap };
        var warnings = engine.Evaluate(snap, prevMap, recentWheaErrorCount: 3, recentGpuResetCount: 2, nowUtc: now);

        Assert.Contains(warnings, w => w.Category == HardwareWarningCategory.MediaDegradation && w.Severity == EarlyWarningSeverity.Critical);
        Assert.Contains(warnings, w => w.Category == HardwareWarningCategory.CableOrInterface);
        Assert.Contains(warnings, w => w.Category == HardwareWarningCategory.Thermal && w.ComponentName == "Test CPU");
        Assert.Contains(warnings, w => w.Category == HardwareWarningCategory.CpuGpuThrottling);
        Assert.Contains(warnings, w => w.Category == HardwareWarningCategory.MemoryHardwareError);
        Assert.Contains(warnings, w => w.Category == HardwareWarningCategory.BatteryDegradation);

        // Cooldown + Acknowledge + Snooze + ClearResolved
        var first = warnings[0];
        Assert.True(engine.ShouldEmitNotification(first, now));
        Assert.False(engine.ShouldEmitNotification(first, now.AddMinutes(5))); // cooldown active
        Assert.True(engine.ShouldEmitNotification(first, now.AddMinutes(20))); // cooldown expired

        engine.Snooze(first.DedupKey, TimeSpan.FromHours(2), now.AddMinutes(20));
        Assert.False(engine.ShouldEmitNotification(first, now.AddHours(1)));

        engine.Acknowledge(first.DedupKey);
        Assert.False(engine.ShouldEmitNotification(first, now.AddHours(5)));

        // Clearing resolved keys when warning disappears allows future notification if it recurs later
        engine.ClearResolved([]);
        Assert.True(engine.ShouldEmitNotification(first, now.AddHours(6)));
    }

    [Fact]
    public void BlackBoxRecorder_RestoresCheckpointsAfterInterruptedSession()
    {
        var session1 = new BlackBoxRecorderService { WindowMinutes = 10 };
        var t0 = DateTime.UtcNow.AddMinutes(-3);
        session1.RecordFrame(new BlackBoxFrame { TimestampUtc = t0, CpuLoadPct = 25, CpuTempC = 55 });
        session1.RecordFrame(new BlackBoxFrame { TimestampUtc = t0.AddSeconds(10), CpuLoadPct = 80, CpuTempC = 82 });
        var checkpoint = session1.GetAllFrames();

        // Simulate new session after abrupt termination
        var session2 = new BlackBoxRecorderService { WindowMinutes = 10 };
        int restored = session2.RestoreFromCheckpoint(checkpoint);
        Assert.Equal(2, restored);
        Assert.Equal(2, session2.FrameCount);
        Assert.Equal(82, session2.GetAllFrames()[^1].CpuTempC);
    }

    [Fact]
    public async Task PcInspection_IncludesPlatformSecurity_AndExportsAllFourFormats()
    {
        var snap = new HardwareSnapshot
        {
            Cpu = new CpuMetrics { Name = "Sample CPU", PhysicalCores = 6, LogicalProcessors = 12, PackageTemperatureC = 45 },
            Ram = new RamMetrics { TotalPhysicalGb = 16, UsedPhysicalGb = 6, UsagePercent = 37.5 },
            Battery = new BatteryMetrics { HasBattery = false },
            StorageDrives = [new StorageDriveInfo { Model = "Sample SSD", SerialNumber = "SECRET-SN-1234", MediaKind = StorageMediaKind.NvmeSsd, HealthState = HealthState.Healthy }]
        };
        var inv = new HardwareInventory { ComputerName = "PRIVATE-LAPTOP", Manufacturer = "OEM", Model = "Model X", OsName = "Windows 11" };
        var sec = new SystemPlatformSecurityInfo
        {
            WindowsActivationStatus = "Licensed (Activated)",
            TpmStatus = "Present & Active (Spec 2.0)",
            SecureBootStatus = "Enabled"
        };

        var report = PcInspectionEvaluator.Evaluate(snap, inv, securityInfo: sec);
        var secComp = Assert.Single(report.Components, c => c.Category == "Platform & Security");
        Assert.Equal(InspectionComponentStatus.Pass, secComp.Status);
        Assert.Contains("TPM", secComp.Summary);

        string pdfPath = Path.Combine(_tempDir, "insp.pdf");
        string htmlPath = Path.Combine(_tempDir, "insp.html");
        string jsonPath = Path.Combine(_tempDir, "insp.json");
        string csvPath = Path.Combine(_tempDir, "insp.csv");

        await InspectionPdfReportWriter.ExportPdfAsync(pdfPath, report);
        await InspectionPdfReportWriter.ExportHtmlAsync(htmlPath, report);
        await InspectionPdfReportWriter.ExportJsonAsync(jsonPath, report);
        await InspectionPdfReportWriter.ExportCsvAsync(csvPath, report);

        string pdfText = Encoding.ASCII.GetString(await File.ReadAllBytesAsync(pdfPath));
        Assert.StartsWith("%PDF-1.4", pdfText);
        Assert.Contains("/MediaBox [0 0 595 842]", pdfText);
        Assert.Contains("%%EOF", pdfText);
        Assert.DoesNotContain("PRIVATE-LAPTOP", pdfText);
        Assert.DoesNotContain("SECRET-SN-1234", pdfText);

        Assert.Contains("Platform &amp; Security", await File.ReadAllTextAsync(htmlPath));
        var parsedJson = System.Text.Json.JsonSerializer.Deserialize<PcInspectionReport>(await File.ReadAllTextAsync(jsonPath));
        Assert.NotNull(parsedJson);
        Assert.Contains(parsedJson!.Components, c => c.Category == "Platform & Security");
        Assert.Contains("Category,Component,Status,Summary,Recommendation", await File.ReadAllTextAsync(csvPath));
    }

    [Fact]
    public void SensitiveTextSanitizer_RedactsUserPathsUsernamesTokensAndSerials()
    {
        string raw = @"IOException at C:\Users\arafat_dev\Documents\secret.txt on host DEV-PC-01 with Bearer ghp_1234567890abcdef and SerialNumber=S4EVNX0M987654";
        string clean = SensitiveTextSanitizer.Sanitize(raw, currentUserName: "arafat_dev", machineName: "DEV-PC-01");

        Assert.DoesNotContain("arafat_dev", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DEV-PC-01", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ghp_1234567890abcdef", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("S4EVNX0M987654", clean, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<redacted>", clean);
        Assert.Contains("<redacted-token>", clean);
        Assert.Contains("<redacted-serial>", clean);
    }

    [Fact]
    public void V130Localization_AllNewKeysHaveEnglishAndBengaliParity()
    {
        var en = LocalizationCatalog.GetStrings(LocalizationCatalog.EnglishCode);
        var bn = LocalizationCatalog.GetStrings(LocalizationCatalog.BengaliCode);

        string[] requiredPrefixes = ["History.", "Crash.", "Insp.", "ErrorDialog.", "Page.storage-history.", "Page.crash-analyzer.", "Page.pc-inspection."];
        var v130Keys = en.Keys.Where(k => requiredPrefixes.Any(p => k.StartsWith(p, StringComparison.Ordinal))).ToList();
        Assert.True(v130Keys.Count >= 40, $"Expected >=40 v1.3.0 localization keys, found {v130Keys.Count}");

        foreach (var key in v130Keys)
        {
            Assert.True(bn.ContainsKey(key), $"Missing Bengali key: {key}");
            Assert.False(string.IsNullOrWhiteSpace(bn[key]), $"Blank Bengali translation for key: {key}");
        }
    }

    [Fact]
    public async Task PcInspection_BengaliHtmlExport_PreservesComplexScriptAndPrivacyRedaction()
    {
        var snap = new HardwareSnapshot
        {
            Cpu = new CpuMetrics { Name = "Sample CPU", PhysicalCores = 6, LogicalProcessors = 12, PackageTemperatureC = 44 },
            Ram = new RamMetrics { TotalPhysicalGb = 16, UsedPhysicalGb = 6, UsagePercent = 37.5 },
            Battery = new BatteryMetrics { HasBattery = false },
            StorageDrives = [new StorageDriveInfo { Model = "Sample NVMe SSD", SerialNumber = "SECRET-BN-SERIAL", MediaKind = StorageMediaKind.NvmeSsd, HealthState = HealthState.Healthy }]
        };
        var inv = new HardwareInventory { ComputerName = "PRIVATE-BN-HOST", Manufacturer = "Sample OEM", Model = "Ref14", OsName = "Windows 11" };
        var report = PcInspectionEvaluator.Evaluate(snap, inv);

        string bnHtmlPath = Path.Combine(_tempDir, "insp_bn.html");
        await InspectionPdfReportWriter.ExportHtmlAsync(bnHtmlPath, report, languageCode: "bn");
        string html = await File.ReadAllTextAsync(bnHtmlPath, Encoding.UTF8);

        Assert.Contains("lang=\"bn\"", html);
        Assert.Contains("Nirmala UI", html);
        Assert.Contains("ব্যবহৃত পিসি ও ল্যাপটপ ইনস্পেকশন রিপোর্ট", html);
        Assert.Contains("কম্পোনেন্ট ইনস্পেকশন ফলাফল", html);
        Assert.DoesNotContain("PRIVATE-BN-HOST", html);
        Assert.DoesNotContain("SECRET-BN-SERIAL", html);
    }
}
