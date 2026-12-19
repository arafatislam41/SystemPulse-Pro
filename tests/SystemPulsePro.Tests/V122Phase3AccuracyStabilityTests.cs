using System.Diagnostics;
using System.IO;
using System.Text;
using SystemPulsePro.App.Services;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Infrastructure.Diagnostics;
using SystemPulsePro.Infrastructure.Persistence;
using SystemPulsePro.Infrastructure.Suite;
using Xunit;

namespace SystemPulsePro.Tests;

/// <summary>
/// CI-safe Phase 3 regression tests covering Sensor Accuracy (AUD-011..014),
/// Benchmark Accuracy (AUD-015..016), Stability/Concurrency (AUD-017),
/// and safe subprocess validation for JobObject termination (AUD-008) &amp; stderr draining (AUD-009).
/// Zero physical stress tests, zero disk benchmarks, zero kernel drivers.
/// </summary>
public sealed class V122Phase3AccuracyStabilityTests : IDisposable
{
    private readonly string _tempDir;

    public V122Phase3AccuracyStabilityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"SystemPulsePro_Phase3Tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    // -------------------------------------------------------------------------
    // PHASE 3A: SENSOR ACCURACY (AUD-011, AUD-013, AUD-014)
    // -------------------------------------------------------------------------

    [Fact]
    public void Aud011_ThermalThrottling_SeparatesConfirmedHardwareFromSuspectedTelemetry()
    {
        var detector = new ThermalThrottlingDetectorService();

        // High temp (94C) under load WITHOUT hardware PROCHOT or Distance-to-TjMax <= 1C must be SuspectedTelemetry
        var inferredSnap = new HardwareSnapshot
        {
            TimestampUtc = DateTime.UtcNow,
            Cpu = new CpuMetrics
            {
                PackageTemperatureC = 94.0,
                TotalLoadPercent = 85.0,
                CoreClockAverageMhz = 3200,
                EffectiveClockAverageMhz = 3000,
                IsThermalThrottling = null,
                ThermalLimitDistanceC = null
            }
        };
        var inferred = detector.EvaluateSnapshot(inferredSnap);
        Assert.NotEqual(ThrottlingProvenance.ConfirmedHardware, inferred.CpuProvenance);

        // Hardware Distance-to-TjMax = 0.0C must trigger ConfirmedHardware
        var hwSnap = new HardwareSnapshot
        {
            TimestampUtc = DateTime.UtcNow.AddSeconds(2),
            Cpu = new CpuMetrics
            {
                PackageTemperatureC = 95.0,
                TotalLoadPercent = 90.0,
                ThermalLimitDistanceC = 0.0,
                IsThermalThrottling = true
            }
        };
        var confirmed = detector.EvaluateSnapshot(hwSnap);
        Assert.Equal(ThrottlingProvenance.ConfirmedHardware, confirmed.CpuProvenance);
        Assert.True(confirmed.CpuThermalThrottling);
    }

    [Fact]
    public void Aud013_CrystalDiskStorageProbe_UsesCanonicalWdkPcieDevPropKeyPids()
    {
        var (curSpeed, curWidth, maxSpeed, maxWidth) = CrystalDiskStorageProbeService.GetPcieDevPropKeyPids();
        Assert.Equal(9u, curSpeed);
        Assert.Equal(10u, curWidth);
        Assert.Equal(11u, maxSpeed);
        Assert.Equal(12u, maxWidth);
    }

    [Fact]
    public void Aud014_MechanicalHdd_NeverGetsFabricated100PercentEnduranceOrZeroWear()
    {
        var hdd = new StorageDriveInfo
        {
            DiskIndex = 0,
            Model = "Simulated Mechanical HDD",
            MediaKind = StorageMediaKind.Hdd,
            InterfaceBus = "SATA",
            HealthRemainingPercent = 100.0, // Fabricated WMI Wear=0 -> 100%
            WearLevelUsedPercent = 0.0,
            SmartOverallPassed = true,
            PowerOnHours = 12345,
            PowerCycleCount = 678
        };

        var enriched = CrystalDiskInfoSmartEvaluator.EnrichDrive(hdd);
        Assert.Null(enriched.HealthRemainingPercent);
        Assert.Null(enriched.WearLevelUsedPercent);
        Assert.Equal(12345L, enriched.PowerOnHours);
        Assert.Equal(678L, enriched.PowerCycleCount);

        // NVMe SSD with genuine Percentage Used = 12% preserves 88% remaining endurance
        var nvme = new StorageDriveInfo
        {
            DiskIndex = 1,
            Model = "Simulated NVMe SSD",
            MediaKind = StorageMediaKind.NvmeSsd,
            InterfaceBus = "NVMe",
            WearLevelUsedPercent = 12.0,
            HealthRemainingPercent = 88.0,
            SmartOverallPassed = true
        };
        var enrichedNvme = CrystalDiskInfoSmartEvaluator.EnrichDrive(nvme);
        Assert.Equal(88.0, enrichedNvme.HealthRemainingPercent);
    }

    // -------------------------------------------------------------------------
    // PHASE 3B: BENCHMARK ACCURACY (AUD-015, AUD-016)
    // -------------------------------------------------------------------------

    [Fact]
    public void Aud015_GpuFrameTimingMath_ComputesExactPercentilesPointOneLowAndCpuSeparation()
    {
        // 1000 deterministic frame times: 990 frames at 8.0 ms, 9 frames at 16.0 ms, 1 frame at 25.0 ms
        var gpuMs = new List<double>(1000);
        var cpuMs = new List<double>(1000);
        for (int i = 0; i < 990; i++) { gpuMs.Add(8.0); cpuMs.Add(0.25); }
        for (int i = 0; i < 9; i++) { gpuMs.Add(16.0); cpuMs.Add(0.30); }
        gpuMs.Add(25.0); cpuMs.Add(0.40);

        var stats = BenchmarkStatisticsMath.ComputeFrameTimingStatistics(gpuMs, cpuMs);
        Assert.Equal(1000, stats.SampleCount);
        Assert.Equal(8.0, stats.P50FrameMs, 3);
        Assert.Equal(8.0, stats.P95FrameMs, 3);
        Assert.Equal(8.0, stats.P99FrameMs, 3);
        Assert.Equal(16.0, stats.P999FrameMs, 3);
        Assert.True(stats.AverageFps > 120.0);
        Assert.Equal(1000.0 / 16.0, stats.PointOnePercentLowFps, 2);
        Assert.InRange(stats.AverageCpuSubmissionMs, 0.24, 0.27);
    }

    [Fact]
    public void Aud016_MemoryBenchmarkMath_ComputesMedianCvAndEnforcesTotalBufferCap()
    {
        var bw = BenchmarkStatisticsMath.ComputeBandwidthStatistics([41.0, 42.0, 41.5, 40.5, 42.5, 41.2, 41.8]);
        Assert.Equal(7, bw.SampleCount);
        Assert.Equal(41.5, bw.MedianGbPerSec, 3);
        Assert.Equal(40.5, bw.MinGbPerSec, 3);
        Assert.Equal(42.5, bw.MaxGbPerSec, 3);
        Assert.InRange(bw.CoefficientOfVariationPercent, 1.0, 2.5);

        // Total memory accounting: safe cap = 512 MiB with random latency (136 MiB reserve) ->
        // src + dst <= 376 MiB -> WorkingSetMb <= 188 MiB (never 2.2x overrun!)
        int clamped = BenchmarkStatisticsMath.ComputeSafeMemoryWorkingSetMb(
            requestedWorkingSetMb: 512,
            safeRamAllocationLimitMb: 512,
            includeRandomLatency: true);
        Assert.InRange(clamped, 32, 188);
        Assert.True((clamped * 2) + 136 <= 512);
    }

    // -------------------------------------------------------------------------
    // PHASE 3C: STABILITY & CONCURRENCY (AUD-017)
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Aud017_RingSeries_JsonSettings_And_Sqlite_AreThreadSafeUnderConcurrency()
    {
        // 1. RingSeries<T> concurrent writer & reader stress
        var ring = new RingSeries<double?>(128);
        var writer = Task.Run(() =>
        {
            for (int i = 0; i < 5000; i++)
                ring.Add(i * 0.5);
        });
        var reader = Task.Run(() =>
        {
            for (int i = 0; i < 2000; i++)
            {
                var snap = ring.Snapshot();
                Assert.True(snap.Count <= 128);
            }
        });
        await Task.WhenAll(writer, reader);
        Assert.Equal(128, ring.Count);

        // 2. Concurrent atomic JsonSettingsService.SaveAsync
        string settingsPath = Path.Combine(_tempDir, "settings.json");
        var settingsSvc = new JsonSettingsService(settingsPath);
        var saveTasks = Enumerable.Range(0, 12).Select(i =>
            settingsSvc.SaveAsync(new AppSettings { PollingIntervalMs = 1500 + (i * 100) }));
        await Task.WhenAll(saveTasks);
        var loaded = await settingsSvc.LoadAsync();
        Assert.InRange(loaded.PollingIntervalMs, 1500, 2600);

        // 3. Concurrent SQLite writes & reads with DefaultTimeout=5
        string dbPath = Path.Combine(_tempDir, "history.db");
        using var repo = new SqliteHistoryRepository(dbPath);
        await repo.InitializeAsync();
        var now = DateTime.UtcNow;
        var dbTasks = new List<Task>();
        for (int i = 0; i < 10; i++)
        {
            int idx = i;
            dbTasks.Add(repo.InsertSampleAsync(new TelemetryHistorySample(
                0, now.AddSeconds(idx), 20 + idx, 45, 35, 10, 40, 35, 35, 30, 50, false, 95)));
            dbTasks.Add(repo.QuerySamplesAsync(now.AddMinutes(-5), now.AddMinutes(5)));
        }
        await Task.WhenAll(dbTasks);
        var queried = await repo.QuerySamplesAsync(now.AddMinutes(-5), now.AddMinutes(5));
        Assert.Equal(10, queried.Count);
    }

    // -------------------------------------------------------------------------
    // PHASE 3D: SAFE SUBPROCESS VALIDATION (AUD-008 & AUD-009)
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Aud008_Aud009_JobObjectTerminatesChildPromptly_AndLargeStderrDrainsWithoutDeadlock()
    {
        if (!OperatingSystem.IsWindows())
            return;

        // AUD-008: Win32JobObject deterministically terminates assigned benign child process
        using (var job = new Win32JobObject())
        {
            Assert.True(job.IsConfigured);
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                Arguments = "/c ping 127.0.0.1 -n 10 >nul",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            Assert.NotNull(proc);
            Assert.True(job.TryAssignProcess(proc!));

            var sw = Stopwatch.StartNew();
            job.TerminateAll(1);
            using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await proc!.WaitForExitAsync(waitCts.Token);
            sw.Stop();

            Assert.True(proc.HasExited);
            Assert.True(sw.ElapsedMilliseconds < 1500, $"JobObject kill took {sw.ElapsedMilliseconds}ms");
        }

        // AUD-009: Subprocess emitting > 64 KiB to StandardError completes without pipe deadlock when drained asynchronously
        using (var errProc = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            Arguments = "-NoProfile -Command \"[Console]::Error.WriteLine(('E' * 70000)); exit 3\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        }))
        {
            Assert.NotNull(errProc);
            var ring = new StringBuilder();
            const int maxTail = 16 * 1024;
            var drainTask = Task.Run(async () =>
            {
                string? line;
                while ((line = await errProc!.StandardError.ReadLineAsync()) is not null)
                {
                    if (line.Length > maxTail)
                        line = line[^maxTail..];
                    if (ring.Length + line.Length + 1 > maxTail)
                    {
                        int trim = Math.Min(ring.Length, (ring.Length + line.Length + 1) - maxTail);
                        ring.Remove(0, trim);
                    }
                    ring.AppendLine(line);
                }
            });

            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await errProc!.WaitForExitAsync(timeoutCts.Token);
            await drainTask.WaitAsync(timeoutCts.Token);

            Assert.Equal(3, errProc.ExitCode);
            Assert.True(ring.Length > 0 && ring.Length <= maxTail + 4);
        }
    }
}
