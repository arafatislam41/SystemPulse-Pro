using System.IO;
using System.Text;
using SystemPulsePro.App.Services;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Export;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;
using SystemPulsePro.Infrastructure.Diagnostics;
using SystemPulsePro.Infrastructure.Persistence;
using SystemPulsePro.Infrastructure.Suite;
using SystemPulsePro.Infrastructure.System;
using Xunit;

namespace SystemPulsePro.Tests;

/// <summary>
/// CI-safe simulated hardware safety and security regression tests for Phase 2 remediation
/// (AUD-001, AUD-002, AUD-003, AUD-006, AUD-007, AUD-008, AUD-009, AUD-010, AUD-018, AUD-019, AUD-023, AUD-024).
/// Strictly uses simulated hardware / test doubles — never touches physical drives or installs kernel drivers.
/// </summary>
public sealed class V122SafetyAndSecurityRemediationTests : IDisposable
{
    private readonly string _tempDir;

    public V122SafetyAndSecurityRemediationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"SystemPulsePro_Phase2Tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    // -------------------------------------------------------------------------
    // AUD-001: Centralized Disk Safety (Fail-Closed + Physical Extent Resolution)
    // -------------------------------------------------------------------------

    [Fact]
    public void Aud001_DriveSafetyPolicy_FailsClosedOnUnmappedPathOrUnknownHdd()
    {
        // Unmapped drive / empty inventory must fail closed
        var emptyEval = DriveBenchmarkSafetyPolicy.Evaluate("Z:\\", []);
        Assert.False(emptyEval.IsSafeToBenchmark);
        Assert.Equal(HealthState.Unknown, emptyEval.EvaluatedHealth);

        var healthySsd = new StorageDriveInfo
        {
            DiskIndex = 1,
            Model = "Simulated Healthy NVMe",
            MediaKind = StorageMediaKind.NvmeSsd,
            HealthState = HealthState.Healthy,
            SmartOverallPassed = true,
            DriveLetters = ["C:"]
        };
        var unmappedEval = DriveBenchmarkSafetyPolicy.Evaluate("X:\\", [healthySsd]);
        Assert.False(unmappedEval.IsSafeToBenchmark);

        // Standby/unreadable mechanical HDD with Unknown health must fail closed
        var unknownHdd = new StorageDriveInfo
        {
            DiskIndex = 0,
            Model = "Simulated Standby HDD",
            MediaKind = StorageMediaKind.Hdd,
            HealthState = HealthState.Unknown,
            SmartOverallPassed = null,
            DriveLetters = ["D:"]
        };
        var hddEval = DriveBenchmarkSafetyPolicy.Evaluate("D:\\", [healthySsd, unknownHdd]);
        Assert.False(hddEval.IsSafeToBenchmark);
    }

    [Fact]
    public async Task Aud001_DiskSpdService_BlocksSubstOrUiDesyncPointingToUnhealthyPhysicalDisk()
    {
        var unhealthyHdd = new StorageDriveInfo
        {
            DiskIndex = 0,
            Model = "Simulated Deteriorating HDD",
            MediaKind = StorageMediaKind.Hdd,
            HealthState = HealthState.Critical,
            SmartOverallPassed = false,
            PendingSectors = 16,
            UncorrectableSectors = 16,
            DriveLetters = ["D:"]
        };
        var healthySsd = new StorageDriveInfo
        {
            DiskIndex = 1,
            Model = "Simulated Healthy NVMe",
            MediaKind = StorageMediaKind.NvmeSsd,
            HealthState = HealthState.Healthy,
            SmartOverallPassed = true,
            DriveLetters = ["C:"]
        };

        // Create a dummy 32 MiB-aligned placeholder path? Even before size check, safety blocks if resolver maps to Disk 0
        string fakeRoFile = Path.Combine(_tempDir, "readonly_target.bin");
        using (var fs = new FileStream(fakeRoFile, FileMode.Create, FileAccess.Write))
            fs.SetLength(33L * 1024 * 1024);

        // Simulate UI desync / subst / junction where TargetDriveRoot claims C:\ and TargetPhysicalDrive is null,
        // but IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS resolves the actual file to PhysicalDrive0 (unhealthy HDD).
        var svc = new DiskSpdBenchmarkService(
            smartDiagnostics: null,
            safetySupervisor: null,
            driveInventoryProvider: _ => Task.FromResult<IReadOnlyList<StorageDriveInfo>>([unhealthyHdd, healthySsd]),
            physicalDiskResolver: _ => [0]);

        var res = await svc.RunBenchmarkAsync(new BenchmarkRequest
        {
            TargetDriveRoot = "C:\\",
            TargetPhysicalDrive = null, // Bypass attempt #4: caller omits TargetPhysicalDrive
            ReadOnlyMode = true,
            ExistingReadOnlyFilePath = fakeRoFile,
            DurationSecondsPerPhase = 2
        }, configuredDiskSpdPath: null);

        Assert.False(res.Succeeded);
        Assert.Contains("BENCHMARK BLOCKED", res.ErrorMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(@"\\.\PhysicalDrive0")]
    [InlineData(@"\\?\C:\temp")]
    [InlineData(@"\\fileserver\share\bench")]
    public async Task Aud001_DiskSpdService_RejectsRawDeviceExtendedAndUncPaths(string unsafePath)
    {
        var svc = new DiskSpdBenchmarkService();
        var res = await svc.RunBenchmarkAsync(new BenchmarkRequest
        {
            TargetDriveRoot = unsafePath,
            ReadOnlyMode = false
        }, configuredDiskSpdPath: null);

        Assert.False(res.Succeeded);
        Assert.Contains("disabled", res.ErrorMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    // -------------------------------------------------------------------------
    // AUD-002: Stale/Paused Telemetry & Multi-GPU Strict Matching
    // -------------------------------------------------------------------------

    [Fact]
    public void Aud002_SafetySupervisor_BlocksStaleOrPausedTelemetryAndAbortsLiveStress()
    {
        var supervisor = new SafetySupervisorService(new StubWhea(), new StubThrottling());

        // Stale snapshot (15 seconds old) must block CPU & GPU stress pre-checks
        var staleSnap = new HardwareSnapshot
        {
            TimestampUtc = DateTime.UtcNow.AddSeconds(-15),
            IsSnapshotStale = false,
            Cpu = new CpuMetrics { PackageTemperatureC = 45.0 },
            Ram = new RamMetrics { TotalPhysicalGb = 16, AvailablePhysicalGb = 10 },
            Gpus = [new GpuMetrics { Name = "Simulated RTX", TemperatureC = 42.0, VramTotalMb = 8192 }]
        };

        var cpuPre = supervisor.EvaluatePreCheck(DiagnosticToolKind.CpuStressTest, staleSnap, 30, 85);
        Assert.False(cpuPre.IsAllowed);
        Assert.Contains("paused or stale", cpuPre.HardBlockReason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        var gpuPre = supervisor.EvaluatePreCheck(DiagnosticToolKind.GpuStressTest, staleSnap, 30, 85);
        Assert.False(gpuPre.IsAllowed);
        Assert.Contains("paused or stale", gpuPre.HardBlockReason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        // Live watchdog abort when telemetry stays stale > 8 s
        var liveDecision = SafetySupervisorEvaluator.EvaluateLiveSafety(new SafetyLiveTelemetry
        {
            Tool = DiagnosticToolKind.CpuStressTest,
            ElapsedSeconds = 12,
            EffectiveMaxDurationSeconds = 60,
            IsTelemetryStaleOrPaused = true,
            TelemetryStaleSeconds = 8.5,
            SecondsSinceLastWorkerHeartbeat = 1.0
        }, new SafetyPolicyConfig());

        Assert.True(liveDecision.ShouldAbort);
        Assert.Contains("paused or stale", liveDecision.AbortReason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Aud002_MultiGpuStrictMatching_DoesNotFallbackToCoolIntegratedGpu()
    {
        var multiGpuSnap = new HardwareSnapshot
        {
            TimestampUtc = DateTime.UtcNow,
            IsSnapshotStale = false,
            Ram = new RamMetrics { TotalPhysicalGb = 16, AvailablePhysicalGb = 10 },
            Gpus =
            [
                new GpuMetrics { Name = "Intel UHD Graphics 770", TemperatureC = 38.0, VramTotalMb = 512 },
                new GpuMetrics { Name = "NVIDIA GeForce RTX 4070", TemperatureC = 79.0, VramTotalMb = 12288 }
            ]
        };

        // Selected adapter name diverges from both names on a 2-GPU system -> must return null (NOT Intel UHD 38C!)
        var unknownDiscrete = new GpuAdapterDescriptor
        {
            AdapterIndex = 1,
            Name = "AMD Radeon RX 7800 XT",
            DedicatedVideoMemoryBytes = 16L * 1024 * 1024 * 1024
        };
        var matched = SafetySupervisorService.MatchGpuAdapterStrict(multiGpuSnap, unknownDiscrete);
        Assert.Null(matched);

        // Matching discrete GPU resolves accurately
        var matchedNvidia = SafetySupervisorService.MatchGpuAdapterStrict(multiGpuSnap, new GpuAdapterDescriptor { Name = "RTX 4070" });
        Assert.NotNull(matchedNvidia);
        Assert.Equal(79.0, matchedNvidia!.TemperatureC);

        // VRAM Tester without GPU temp receives conservative safety cap
        var supervisor = new SafetySupervisorService(new StubWhea(), new StubThrottling());
        var vramPre = supervisor.EvaluatePreCheck(DiagnosticToolKind.VramTester, multiGpuSnap, 120, 100, requestedVramMb: 1024, selectedGpu: unknownDiscrete);
        Assert.True(vramPre.IsAllowed);
        Assert.True(vramPre.EffectiveMaxDurationSeconds <= 30);
        Assert.Contains(vramPre.Warnings, w => w.Contains("conservative cap", StringComparison.OrdinalIgnoreCase));
    }

    // -------------------------------------------------------------------------
    // AUD-010: Disk Benchmark Mutual Exclusion via ISafetySupervisor
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Aud010_DiskBenchmark_RespectsSafetySupervisorMutualExclusion()
    {
        Assert.True(SafetySupervisorEvaluator.IsIntensiveTool(DiagnosticToolKind.DiskBenchmark));

        var supervisor = new SafetySupervisorService(new StubWhea(), new StubThrottling());
        using var activeLease = supervisor.TryAcquireExclusiveWorkload(DiagnosticToolKind.CpuStressTest, out var err);
        Assert.NotNull(activeLease);
        Assert.Null(err);
        Assert.Equal(DiagnosticToolKind.CpuStressTest, supervisor.ActiveIntensiveTool);

        var diskSvc = new DiskSpdBenchmarkService(smartDiagnostics: null, safetySupervisor: supervisor);
        var blocked = await diskSvc.RunBenchmarkAsync(new BenchmarkRequest
        {
            TargetDriveRoot = Path.GetPathRoot(_tempDir) ?? "C:\\",
            CustomDirectory = _tempDir,
            ReadOnlyMode = false,
            DurationSecondsPerPhase = 2
        }, configuredDiskSpdPath: null);

        Assert.False(blocked.Succeeded);
        Assert.Contains("already running", blocked.ErrorMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        activeLease!.Dispose();
        Assert.Null(supervisor.ActiveIntensiveTool);
    }

    // -------------------------------------------------------------------------
    // AUD-003, AUD-006, AUD-023: PawnIO & Tool Path Security Hardening
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Aud003_Aud023_PawnIoHardening_RejectsUnpinnedAndRetiredPaths()
    {
        var priv = new SystemPrivilegeService(
            new SmartCtlDiagnosticsService(),
            new DiskSpdBenchmarkService(),
            new SqliteHistoryRepository(Path.Combine(_tempDir, "h.db")),
            new JsonSettingsService(Path.Combine(_tempDir, "s.json")));

        // Dead unpinned helper must always refuse
        string dummyExe = Path.Combine(_tempDir, "PawnIO_setup.exe");
        await File.WriteAllBytesAsync(dummyExe, Encoding.UTF8.GetBytes("NOT_A_VALID_SIGNED_PE"));
        Assert.False(priv.TryLaunchApprovedInstaller(dummyExe));

        // Missing pinned SHA-256 must be rejected before any staging/execution
        var noHash = await priv.LaunchVerifiedPawnIoInstallerAsync(dummyExe, automatedInstall: true, expectedSha256Hex: null);
        Assert.False(noHash.Succeeded);
        Assert.Contains("SHA-256", noHash.Summary, StringComparison.OrdinalIgnoreCase);

        // UNC path must be rejected
        Assert.False(SystemPrivilegeService.IsSafeLocalInstallerPath(@"\\evil\share\PawnIO_setup.exe", out _));
    }

    [Fact]
    public void Aud006_ToolResolution_RejectsUntrustedPathsAndTamperedHashes()
    {
        string userWritableExe = Path.Combine(_tempDir, "diskspd.exe");
        File.WriteAllText(userWritableExe, "fake");

        // Elevated mode must reject user-writable temp path outside AppBase/ProgramFiles
        var elevatedDiskSvc = new DiskSpdBenchmarkService(null, null, null, null, isElevatedProvider: () => true);
        Assert.Null(elevatedDiskSvc.ResolveDiskSpdPath(userWritableExe));
        Assert.Null(elevatedDiskSvc.ResolveDiskSpdPath(@"\\attacker\share\diskspd.exe"));

        // Wrong filename rejected even in non-elevated mode
        string wrongName = Path.Combine(_tempDir, "cmd.exe");
        File.WriteAllText(wrongName, "fake");
        var stdDiskSvc = new DiskSpdBenchmarkService(null, null, null, null, isElevatedProvider: () => false);
        Assert.Null(stdDiskSvc.ResolveDiskSpdPath(wrongName));

        // SmartCtl SHA-256 verification rejects tampered binary
        string fakeSmartCtl = Path.Combine(_tempDir, "smartctl.exe");
        File.WriteAllText(fakeSmartCtl, "tampered-smartctl");
        Assert.False(SmartCtlDiagnosticsService.VerifyFileSha256(fakeSmartCtl, SmartCtlDiagnosticsService.BundledSmartCtlExpectedSha256Hex));
    }

    // -------------------------------------------------------------------------
    // AUD-007 & AUD-024: Export Redaction Completeness & TSV/CSV Formula Neutralization
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Aud007_Aud024_DiagnosticExportsRedactAllFieldsAndSanitizeTsvFormulas()
    {
        var exporter = new ReportExportService();
        var run = new DiagnosticRunRecord
        {
            ToolKind = DiagnosticToolKind.CpuBenchmark,
            ToolDisplayName = "CPU Benchmark",
            HardwareSummary = @"Host path C:\Users\AliceDeveloper\bench.log",
            ParametersSummary = @"Dir=C:\Users\AliceDeveloper\Temp",
            CompletionReason = @"Completed for C:\Users\AliceDeveloper\out.txt",
            Notes = @"See C:\Users\AliceDeveloper\notes.txt",
            Metrics = [new DiagnosticMetricItem("Path", @"C:\Users\AliceDeveloper\m.dat", "info", "General", @"=CMD|' /C calc'!A0")],
            ErrorSamples = [@"Err at C:\Users\AliceDeveloper\err.log"]
        };

        string htmlPath = Path.Combine(_tempDir, "diag.html");
        string csvPath = Path.Combine(_tempDir, "diag.csv");
        string jsonPath = Path.Combine(_tempDir, "diag.json");

        await exporter.ExportDiagnosticRunHtmlAsync(htmlPath, run, redactSensitiveData: true);
        await exporter.ExportDiagnosticRunCsvAsync(csvPath, run, redactSensitiveData: true);
        await exporter.ExportDiagnosticRunJsonAsync(jsonPath, run, redactSensitiveData: true);

        foreach (string path in new[] { htmlPath, csvPath, jsonPath })
        {
            string content = await File.ReadAllTextAsync(path);
            Assert.DoesNotContain("AliceDeveloper", content, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("liceDeveloper", content, StringComparison.OrdinalIgnoreCase);
        }

        string csv = await File.ReadAllTextAsync(csvPath);
        Assert.Contains("'=CMD|", csv);

        // AUD-024: Clipboard TSV formula neutralization preserves negative numbers
        Assert.Equal("'=CMD|'/C calc'!A0", UiStateService.SanitizeTsv("=CMD|'/C calc'!A0"));
        Assert.Equal("'+1+1", UiStateService.SanitizeTsv("+1+1"));
        Assert.Equal("'@SUM(A1:A2)", UiStateService.SanitizeTsv("@SUM(A1:A2)"));
        Assert.Equal("'-cmd", UiStateService.SanitizeTsv("-cmd"));
        Assert.Equal("-3.5", UiStateService.SanitizeTsv("-3.5"));
    }

    private sealed class StubWhea : IWheaMonitorService
    {
        public int CountRecentWheaEvents(DateTime sinceUtc) => 0;
    }

    private sealed class StubThrottling : IThermalThrottlingDetector
    {
        public ThrottlingStatusSnapshot LatestStatus { get; } = new();
        public ThrottlingStatusSnapshot EvaluateSnapshot(HardwareSnapshot snapshot) => LatestStatus;
        public void ResetHistory() { }
    }
}
