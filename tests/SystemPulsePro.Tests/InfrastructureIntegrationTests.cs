using SystemPulsePro.Core.Export;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Infrastructure.Diagnostics;
using SystemPulsePro.Infrastructure.Hardware;
using SystemPulsePro.Infrastructure.Persistence;
using Xunit;

namespace SystemPulsePro.Tests;

public sealed class InfrastructureIntegrationTests : IDisposable
{
    private readonly string _tempDir;

    public InfrastructureIntegrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"SystemPulsePro_Tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task SqliteHistoryRepository_PersistsSamplesAlertsBenchmarksAndDownsamples()
    {
        var dbPath = Path.Combine(_tempDir, "test_history.db");
        var repo = new SqliteHistoryRepository(dbPath);
        await repo.InitializeAsync();

        var baseTime = DateTime.UtcNow.AddMinutes(-30);
        for (int i = 0; i < 40; i++)
        {
            await repo.InsertSampleAsync(new TelemetryHistorySample(
                0, baseTime.AddSeconds(i * 10), 25 + i * 0.5, 52.0, 22.5, 10.0, 44.0, 14.0, 48.0, 36.0, 58.0, true, 95));
        }

        var downsampled = await repo.QuerySamplesAsync(baseTime.AddMinutes(-1), DateTime.UtcNow, maxPoints: 10);
        Assert.Equal(10, downsampled.Count);

        var alertId = await repo.InsertAlertEventAsync(new AlertEvent(
            0, DateTime.UtcNow, "cpu-temp", "CPU Temp", AlertMetricType.CpuTemperatureC,
            AlertSeverity.Warning, "Test CPU", 84.0, 80.0, "°C", "CPU reached 84°C", false));
        Assert.True(alertId > 0);

        await repo.AcknowledgeAlertAsync(alertId);
        var alerts = await repo.GetAlertEventsAsync();
        Assert.Single(alerts);
        Assert.True(alerts[0].IsAcknowledged);

        await repo.InsertBenchmarkResultAsync(new BenchmarkRunResult
        {
            TargetDrive = @"C:\",
            DriveModel = "Test NVMe",
            EngineUsed = "Test Engine",
            TestFileSizeMb = 64,
            DurationSecondsPerPhase = 2,
            SequentialReadMbPerSec = 3200.5,
            Succeeded = true
        });
        var benches = await repo.GetBenchmarkHistoryAsync();
        Assert.Single(benches);
        Assert.Equal(3200.5, benches[0].SequentialReadMbPerSec);
    }

    [Fact]
    public async Task DiskSpdBenchmarkService_RejectsRawPhysicalDriveAndRunsSafeReadOnlyScratchTest()
    {
        var svc = new DiskSpdBenchmarkService();

        // Must refuse destructive raw device paths
        var blocked = await svc.RunBenchmarkAsync(new BenchmarkRequest
        {
            TargetDriveRoot = @"\\.\PhysicalDrive0",
            TestFileSizeMb = 32,
            DurationSecondsPerPhase = 2
        }, null);
        Assert.False(blocked.Succeeded);
        Assert.Contains("disabled for data safety", blocked.ErrorMessage!, StringComparison.OrdinalIgnoreCase);

        // Must run safely on temp dir and clean up scratch files completely
        var benchDir = Path.Combine(_tempDir, "bench_target");
        Directory.CreateDirectory(benchDir);

        var ok = await svc.RunBenchmarkAsync(new BenchmarkRequest
        {
            TargetDriveRoot = Path.GetPathRoot(benchDir) ?? @"C:\",
            CustomDirectory = benchDir,
            TestFileSizeMb = 32,
            DurationSecondsPerPhase = 2,
            ReadOnlyMode = true,
            AllowReadOnlyScratchFileCreation = true,
            Preset = BenchmarkPreset.QuickSafe
        }, null);

        Assert.True(ok.Succeeded, ok.ErrorMessage);
        Assert.NotNull(ok.SequentialReadMbPerSec);
        Assert.True(ok.SequentialReadMbPerSec > 0);
        Assert.Null(ok.SequentialWriteMbPerSec); // ReadOnlyMode must skip write phases
        Assert.Empty(Directory.GetFileSystemEntries(benchDir)); // Zero leftover scratch files!
    }

    [Fact]
    public async Task ReportExportService_GeneratesValidOfflineHtmlAndCsv()
    {
        var exporter = new ReportExportService();
        var snap = new HardwareSnapshot
        {
            Cpu = new CpuMetrics { Name = "Intel Core Ultra <Test>", TotalLoadPercent = 24.5, PackageTemperatureC = 51.0 },
            Ram = new RamMetrics { TotalPhysicalGb = 32, UsedPhysicalGb = 14.2, UsagePercent = 44.4 },
            ComputerAge = new ComputerAgeAndUsageInfo
            {
                EstimatedAgeDisplay = "~2 yrs 4 mo",
                Confidence = AgeConfidenceLevel.Medium,
                FirmwareBootMode = FirmwareBootMode.Uefi,
                EvidenceSourceSummary = "BIOS + Windows install date"
            },
            StorageDrives =
            [
                new StorageDriveInfo
                {
                    Manufacturer = "Samsung",
                    Model = "Samsung 990 PRO 2TB",
                    MediaKind = StorageMediaKind.NvmeSsd,
                    PowerOnHours = 4380,
                    PartitionLayout = new DiskPartitionLayout
                    {
                        DiskIndex = 0,
                        PartitionStyle = PartitionStyle.Gpt,
                        CapacityBytes = 2000L * 1024 * 1024 * 1024,
                        AllocatedBytes = 1800L * 1024 * 1024 * 1024,
                        UnallocatedBytes = 200L * 1024 * 1024 * 1024,
                        PartitionCount = 2,
                        LogicalSectorSizeBytes = 512,
                        PhysicalSectorSizeBytes = 4096,
                        FirmwareBootMode = FirmwareBootMode.Uefi,
                        Partitions =
                        [
                            new DiskPartitionInfo { PartitionNumber = 1, SizeBytes = 260L * 1024 * 1024, FileSystem = "FAT32", Role = PartitionRole.EfiSystem, IsEfi = true, PercentOfDisk = 0.1 }
                        ]
                    }
                }
            ],
            Power = new PowerMetrics
            {
                MeasuredComponentSumWatts = 28.5,
                EstimatedSystemWatts = 52.0,
                SystemTotalProvenance = DataProvenance.Estimated,
                EstimationMethodology = "ESTIMATED test methodology"
            }
        };
        var inv = new HardwareInventory { ComputerName = "WORKSTATION-01", OsName = "Windows 11 Pro" };

        var htmlPath = Path.Combine(_tempDir, "report.html");
        var csvPath = Path.Combine(_tempDir, "snapshot.csv");

        await exporter.ExportHtmlReportAsync(htmlPath, snap, inv, [], [], [], TemperatureUnit.Celsius);
        await exporter.ExportSnapshotCsvAsync(csvPath, snap, inv);

        var html = await File.ReadAllTextAsync(htmlPath);
        Assert.Contains("<!DOCTYPE html>", html);
        Assert.Contains("Intel Core Ultra &lt;Test&gt;", html); // verifies HTML escaping
        Assert.Contains("ESTIMATED", html);
        Assert.Contains("NOT the exact computer purchase date", html);
        Assert.Contains("4,380 hrs (182.5 d", html);
        Assert.Contains("Partition Map (GPT", html);
        Assert.Contains("EFI System", html);
        Assert.DoesNotContain("http://", html); // strictly offline
        Assert.DoesNotContain("https://", html);

        var csv = await File.ReadAllTextAsync(csvPath);
        Assert.Contains("Section,Component,Metric,Value,Unit,Provenance,Notes", csv);
        Assert.Contains("Estimated", csv);
        Assert.Contains("GPT", csv);
    }

    [Fact]
    [Trait("Category", "PhysicalHardware")]
    public async Task LiveHardwareMonitorService_CapturesRealNonFabricatedSnapshotWithoutCrashing()
    {
        var wmi = new WmiHardwareInventoryService();
        var smart = new SmartCtlDiagnosticsService();
        using var monitor = new LibreHardwareMonitorService(wmi, smart);

        await monitor.InitializeAsync();
        var snap = await monitor.CaptureSnapshotAsync(new AppSettings());

        Assert.NotNull(snap);
        Assert.True(snap.Ram.TotalPhysicalGb > 0); // GlobalMemoryStatusEx returns real machine RAM
        Assert.True(snap.Cpu.LogicalProcessors is > 0);
        Assert.True(snap.Cpu.Uptime > TimeSpan.Zero);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
    }
}
