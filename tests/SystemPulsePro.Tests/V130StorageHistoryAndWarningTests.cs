using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Infrastructure.Persistence;
using Xunit;

namespace SystemPulsePro.Tests;

public sealed class V130StorageHistoryAndWarningTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"sp_v130_sh_{Guid.NewGuid():N}");

    public V130StorageHistoryAndWarningTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void DriveIdentity_StableAcrossDriveLetterChanges_DistinguishesIdenticalModels_AndSeparatesMissingSerials()
    {
        var driveC = new StorageDriveInfo
        {
            Model = "Samsung SSD 980 PRO 1TB",
            SerialNumber = "S5GXNX0R123456",
            InterfaceBus = "NVMe",
            DriveLetters = ["C:"],
            DiskIndex = 0
        };
        var driveE = driveC with { DriveLetters = ["E:"], DiskIndex = 2 };
        var twinDrive = driveC with { SerialNumber = "S5GXNX0R999999", DriveLetters = ["D:"], DiskIndex = 1 };

        // Same physical drive keeps identical UID after drive-letter or disk-index change
        Assert.Equal(DriveIdentityResolver.ComputeStableDriveUid(driveC), DriveIdentityResolver.ComputeStableDriveUid(driveE));
        // Twin identical model with different serial gets distinct UID
        Assert.NotEqual(DriveIdentityResolver.ComputeStableDriveUid(driveC), DriveIdentityResolver.ComputeStableDriveUid(twinDrive));

        // Missing serials on two different controllers/paths must NOT merge ambiguously
        var noSerial1 = new StorageDriveInfo { Model = "Generic USB SSD", SerialNumber = "N/A", InterfaceBus = "USB", CapacityBytes = 500_000_000_000, DeviceId = @"\\.\PHYSICALDRIVE3" };
        var noSerial2 = noSerial1 with { DeviceId = @"\\.\PHYSICALDRIVE4" };
        string uid1 = DriveIdentityResolver.ComputeStableDriveUid(noSerial1);
        string uid2 = DriveIdentityResolver.ComputeStableDriveUid(noSerial2);
        Assert.StartsWith("amb_", uid1, StringComparison.Ordinal);
        Assert.NotEqual(uid1, uid2);
    }

    [Fact]
    public async Task SqliteStorageHistory_MigratesToSchemaV2_SupportsConcurrentAccess_AndPrunesByRetention()
    {
        string dbPath = Path.Combine(_tempDir, "history.db");
        using var repo = new SqliteHistoryRepository(dbPath);
        await repo.InitializeAsync();
        Assert.Equal(2, await repo.GetSchemaVersionAsync());

        var drive = new StorageDriveInfo
        {
            Model = "Samsung NVMe Test",
            SerialNumber = "S1234567890",
            InterfaceBus = "NVMe",
            MediaKind = StorageMediaKind.NvmeSsd,
            HealthState = HealthState.Healthy,
            TemperatureC = 38,
            WearLevelUsedPercent = 8,
            HealthRemainingPercent = 92,
            PowerOnHours = 1000
        };

        var oldSnap = DriveIdentityResolver.FromStorageDrive(drive, DateTime.UtcNow.AddDays(-40));
        var recentSnap = DriveIdentityResolver.FromStorageDrive(drive with { PowerOnHours = 1200, WearLevelUsedPercent = 9, HealthRemainingPercent = 91 }, DateTime.UtcNow.AddMinutes(-5));

        // Concurrent inserts + reads
        await Task.WhenAll(
            repo.InsertStorageHealthSnapshotAsync(oldSnap),
            repo.InsertStorageHealthSnapshotAsync(recentSnap),
            repo.GetTrackedStorageDrivesAsync());

        var tracked = await repo.GetTrackedStorageDrivesAsync();
        Assert.Single(tracked);
        Assert.Equal(2, tracked[0].SnapshotCount);

        // Prune > 30 days -> removes oldSnap, retains recentSnap
        await repo.PruneStorageHealthHistoryAsync(retentionDays: 30);
        var remaining = await repo.GetStorageHealthHistoryAsync(recentSnap.DriveUid, DateTime.UtcNow.AddDays(-60), DateTime.UtcNow.AddMinutes(5));
        Assert.Single(remaining);
        Assert.Equal(1200, remaining[0].PowerOnHours);
    }

    [Fact]
    public void ComparisonTable_NeverFabricatesHddEndurance_AndHandlesCounterResetsAndMissingFields()
    {
        var hddPrev = new StorageHealthSnapshotRecord
        {
            DriveUid = "drv_hdd",
            DisplayModel = "Test Mechanical HDD",
            MediaKind = StorageMediaKind.Hdd,
            HealthState = HealthState.Warning,
            ReallocatedSectors = 16,
            PendingSectors = 2,
            TemperatureC = null
        };
        var hddCur = hddPrev with
        {
            CapturedUtc = DateTime.UtcNow,
            ReallocatedSectors = 0, // Counter reset / replaced drive
            PendingSectors = 4,     // Increased
            TemperatureC = 36
        };

        var rows = DriveIdentityResolver.BuildComparisonTable(hddPrev, hddCur);
        // Must NEVER include SSD endurance rows for mechanical HDD
        Assert.DoesNotContain(rows, r => r.AttributeName.Contains("SSD Endurance", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(rows, r => r.AttributeName == "Current Pending Sectors" && r.DeltaDisplay == "+2" && r.Status == EarlyWarningSeverity.Critical);
        Assert.Contains(rows, r => r.AttributeName == "Reallocated Sectors" && r.Status == EarlyWarningSeverity.Information);
    }

    [Fact]
    public void EarlyWarningEngine_DetectsIncreasingBadSectors_ClassifiesCrcAsCable_AndDoesNotReAlarmHistoricalUnchangedErrors()
    {
        var engine = new HardwareFailureWarningEngine { DefaultCooldown = TimeSpan.FromMinutes(30) };
        var now = DateTime.UtcNow;

        var hdd = new StorageDriveInfo
        {
            Model = "Deteriorating Test HDD",
            SerialNumber = "HDD12345678",
            InterfaceBus = "SATA",
            MediaKind = StorageMediaKind.Hdd,
            HealthState = HealthState.Critical,
            ReallocatedSectors = 120,
            PendingSectors = 8,
            SmartAttributes = [new SmartAttribute(199, "UltraDMA CRC Error Count", 200, 200, 0, 5, "5", HealthState.Healthy)]
        };

        var prev = DriveIdentityResolver.FromStorageDrive(hdd with
        {
            ReallocatedSectors = 120, // Unchanged!
            PendingSectors = 4,       // Increased from 4 -> 8!
            SmartAttributes = [new SmartAttribute(199, "UltraDMA CRC Error Count", 200, 200, 0, 2, "2", HealthState.Healthy)] // CRC increased 2 -> 5!
        }, now.AddHours(-1));

        var snap = new HardwareSnapshot
        {
            TimestampUtc = now,
            Ram = new RamMetrics { TotalPhysicalGb = 16, UsedPhysicalGb = 15.5, UsagePercent = 96.8 }, // High RAM usage alone must NOT diagnose defective RAM!
            Battery = new BatteryMetrics { HasBattery = false }, // Desktop without battery must NOT warn!
            StorageDrives = [hdd]
        };

        var prevMap = new Dictionary<string, StorageHealthSnapshotRecord> { [prev.DriveUid] = prev };
        var warnings = engine.Evaluate(snap, prevMap, recentWheaErrorCount: 0, recentGpuResetCount: 0, nowUtc: now);

        // Pending sectors increased 4->8 => Critical MediaDegradation
        var pendingWarn = Assert.Single(warnings, w => w.DedupKey.StartsWith("storage:pending-inc:"));
        Assert.Equal(EarlyWarningSeverity.Critical, pendingWarn.Severity);
        Assert.Equal(HardwareWarningCategory.MediaDegradation, pendingWarn.Category);

        // Reallocated sectors unchanged 120->120 => Historical (NOT active critical escalation)
        var reallocHist = Assert.Single(warnings, w => w.DedupKey.StartsWith("storage:realloc-hist:"));
        Assert.NotEqual(EarlyWarningSeverity.Critical, reallocHist.Severity);

        // CRC increased 2->5 => CableOrInterface (NOT MediaDegradation!)
        var crcWarn = Assert.Single(warnings, w => w.DedupKey.StartsWith("storage:crc-inc:"));
        Assert.Equal(HardwareWarningCategory.CableOrInterface, crcWarn.Category);
        Assert.Equal(EarlyWarningSeverity.Warning, crcWarn.Severity);

        // High RAM usage alone -> ZERO MemoryHardwareError warnings; Desktop without battery -> ZERO BatteryDegradation warnings
        Assert.DoesNotContain(warnings, w => w.Category == HardwareWarningCategory.MemoryHardwareError);
        Assert.DoesNotContain(warnings, w => w.Category == HardwareWarningCategory.BatteryDegradation);

        // Cooldown, Acknowledge, and Snooze deduplication
        Assert.True(engine.ShouldEmitNotification(pendingWarn, now));
        Assert.False(engine.ShouldEmitNotification(pendingWarn, now.AddMinutes(5))); // Within 30m cooldown
        engine.Acknowledge(pendingWarn.DedupKey);
        Assert.False(engine.ShouldEmitNotification(pendingWarn, now.AddHours(2))); // Acknowledged
    }
}
