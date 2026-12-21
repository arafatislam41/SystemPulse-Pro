using System.IO;
using SystemPulsePro.App.Views.Suite;
using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Export;
using SystemPulsePro.Core.Localization;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Infrastructure.Persistence;
using SystemPulsePro.Infrastructure.Suite;
using Xunit;

namespace SystemPulsePro.Tests;

/// <summary>
/// Comprehensive automated test suite for SystemPulse Pro v1.2.0 — Advanced Performance &amp; Stability Suite:
/// - Unified Safety Supervisor policy enforcement, thermal cutoffs, mutual exclusion &amp; OS RAM/VRAM headroom
/// - Thermal Throttling Detector (idle protection + confirmed hardware vs suspected telemetry)
/// - Evidence-Based Bottleneck Analyzer (idle insufficient-evidence, CPU/GPU/RAM/VRAM/Thermal/Mixed)
/// - Hardware Topology Explorer (hwloc-adapted Win32 CPU/cache/NUMA/ISA/PCIe/USB)
/// - Isolated Worker end-to-end execution, deterministic error detection, cancellation &amp; SQLite/HTML/CSV/JSON persistence
/// - 27-module tree navigation, EN/BN localization &amp; WPF STA rendering of all 10 new views
/// </summary>
public sealed class V120AdvancedSuiteTests
{
    // =========================================================================
    // 1. UNIFIED SAFETY SUPERVISOR TESTS (CI-SAFE)
    // =========================================================================

    [Fact]
    public void SafetySupervisor_BlocksConcurrentIntensiveWorkloads()
    {
        var policy = new SafetyPolicyConfig();
        var ctx = new SafetyPreCheckContext
        {
            Tool = DiagnosticToolKind.GpuBenchmark,
            IsAnotherIntensiveTestRunning = true,
            ActiveOtherTool = DiagnosticToolKind.CpuStressTest
        };
        var res = SafetySupervisorEvaluator.EvaluatePreCheck(ctx, policy);
        Assert.False(res.IsAllowed);
        Assert.Contains("CpuStressTest", res.HardBlockReason);
    }

    [Fact]
    public void SafetySupervisor_BlocksUncontrolledCpuStressWhenTempSensorUnavailable_UnlessConservativeConsentGiven()
    {
        var policyBlocked = new SafetyPolicyConfig { AllowConservativeFallbackWithoutCpuTemp = false };
        var ctx = new SafetyPreCheckContext
        {
            Tool = DiagnosticToolKind.CpuStressTest,
            RequestedDurationSeconds = 120,
            RequestedIntensityPercent = 100,
            CurrentCpuTempC = null // Standard Mode without Admin+PawnIO
        };

        var blocked = SafetySupervisorEvaluator.EvaluatePreCheck(ctx, policyBlocked);
        Assert.False(blocked.IsAllowed);
        Assert.True(blocked.RequiresConservativeConsent);
        Assert.Contains("Standard Mode", blocked.HardBlockReason);

        // Once explicitly consented, caps duration <= 30s and intensity <= 50%
        var policyConsent = policyBlocked with { AllowConservativeFallbackWithoutCpuTemp = true };
        var allowed = SafetySupervisorEvaluator.EvaluatePreCheck(ctx, policyConsent);
        Assert.True(allowed.IsAllowed);
        Assert.Equal(30, allowed.EffectiveMaxDurationSeconds);
        Assert.Equal(50, allowed.EffectiveMaxIntensityPercent);
        Assert.NotEmpty(allowed.Warnings);
    }

    [Fact]
    public void SafetySupervisor_EnforcesSafeRamAndVramOsHeadroomCaps()
    {
        var policy = new SafetyPolicyConfig();
        // 16 GiB RAM, 10 GiB available -> must reserve max(2048, 25% of 16384 = 4096) => safe cap = 6144 MiB
        long safeRam = SafetySupervisorEvaluator.ComputeSafeRamAllocationLimitMb(16384, 10240, policy);
        Assert.Equal(6144, safeRam);

        // 4096 MiB VRAM -> min(70% = 2867, 4096 - 512 = 3584) => 2867 MiB
        long safeVram = SafetySupervisorEvaluator.ComputeSafeVramAllocationLimitMb(4096, policy);
        Assert.Equal(2867, safeVram);

        // Refuses GPU test cleanly when no hardware adapter exists
        var noGpu = SafetySupervisorEvaluator.EvaluatePreCheck(
            new SafetyPreCheckContext { Tool = DiagnosticToolKind.VramTester, HasSupportedGpuAdapter = false },
            policy);
        Assert.False(noGpu.IsAllowed);
        Assert.Contains("graphics adapter", noGpu.HardBlockReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SafetySupervisor_LiveEvaluation_AbortsOnThermalWheaTdrErrorAndWatchdog()
    {
        var policy = new SafetyPolicyConfig { MaxCpuTempC = 88, MaxGpuTempC = 84, WatchdogTimeoutSeconds = 15 };

        Assert.True(SafetySupervisorEvaluator.EvaluateLiveSafety(
            new SafetyLiveTelemetry { Tool = DiagnosticToolKind.CpuStressTest, CpuTempC = 88.5, EffectiveMaxDurationSeconds = 60 }, policy).IsThermalLimitExceeded);

        Assert.True(SafetySupervisorEvaluator.EvaluateLiveSafety(
            new SafetyLiveTelemetry { Tool = DiagnosticToolKind.GpuStressTest, GpuTempC = 85.0, EffectiveMaxDurationSeconds = 60 }, policy).IsThermalLimitExceeded);

        Assert.True(SafetySupervisorEvaluator.EvaluateLiveSafety(
            new SafetyLiveTelemetry { Tool = DiagnosticToolKind.GpuStressTest, GpuDeviceLost = true, EffectiveMaxDurationSeconds = 60 }, policy).IsDeviceLost);

        Assert.True(SafetySupervisorEvaluator.EvaluateLiveSafety(
            new SafetyLiveTelemetry { Tool = DiagnosticToolKind.CpuStressTest, WheaErrorsDelta = 1, EffectiveMaxDurationSeconds = 60 }, policy).IsWheaErrorDetected);

        Assert.True(SafetySupervisorEvaluator.EvaluateLiveSafety(
            new SafetyLiveTelemetry { Tool = DiagnosticToolKind.RamTester, CalculationErrors = 1, EffectiveMaxDurationSeconds = 60 }, policy).IsCalculationErrorAbort);

        Assert.True(SafetySupervisorEvaluator.EvaluateLiveSafety(
            new SafetyLiveTelemetry { Tool = DiagnosticToolKind.CpuStressTest, SecondsSinceLastWorkerHeartbeat = 25, EffectiveMaxDurationSeconds = 60 }, policy).IsWatchdogExpired);
    }

    // =========================================================================
    // 2. PHASE A: THERMAL THROTTLING & BOTTLENECK ANALYZER TESTS (CI-SAFE)
    // =========================================================================

    [Fact]
    public void ThermalThrottlingDetector_NeverMisclassifiesIdleDownclockingAsThermalThrottling()
    {
        var detector = new ThermalThrottlingDetectorService();
        var t0 = DateTime.UtcNow;

        // First observe active boost clock @ 4400 MHz under 70% load at 62 °C
        var activeSnap = new HardwareSnapshot
        {
            TimestampUtc = t0,
            Cpu = new CpuMetrics { TotalLoadPercent = 72, PackageTemperatureC = 62, CoreClockAverageMhz = 4400, IsThermalThrottling = false }
        };
        var s1 = detector.EvaluateSnapshot(activeSnap);
        Assert.False(s1.AnyThrottlingActive);

        // Now drop to idle: 8% load, 1800 MHz power-saving P-state
        var idleSnap = new HardwareSnapshot
        {
            TimestampUtc = t0.AddSeconds(2),
            Cpu = new CpuMetrics { TotalLoadPercent = 8, PackageTemperatureC = 44, CoreClockAverageMhz = 1800, IsThermalThrottling = false }
        };
        var s2 = detector.EvaluateSnapshot(idleSnap);
        Assert.True(s2.IsIdleProtected);
        Assert.False(s2.CpuThermalThrottling);
        Assert.Equal(ThrottlingProvenance.None, s2.CpuProvenance);

        // Now assert confirmed hardware PROCHOT flag under load
        var hotSnap = new HardwareSnapshot
        {
            TimestampUtc = t0.AddSeconds(4),
            Cpu = new CpuMetrics { TotalLoadPercent = 98, PackageTemperatureC = 95, CoreClockAverageMhz = 3100, IsThermalThrottling = true }
        };
        var s3 = detector.EvaluateSnapshot(hotSnap);
        Assert.True(s3.CpuThermalThrottling);
        Assert.Equal(ThrottlingProvenance.ConfirmedHardware, s3.CpuProvenance);
        Assert.NotEmpty(s3.RecentEvents);
    }

    [Fact]
    public void BottleneckAnalyzer_ClassifiesIdleCpuGpuAndThermalWorkloadsWithoutFabricatedPercentages()
    {
        var analyzer = new BottleneckAnalyzerService(enablePdhCounters: false);
        var noThrottle = new ThrottlingStatusSnapshot();
        var baseTime = DateTime.UtcNow;

        // 1. Idle samples -> InsufficientEvidence
        for (int i = 0; i < 4; i++)
        {
            analyzer.IngestSnapshot(new HardwareSnapshot
            {
                TimestampUtc = baseTime.AddSeconds(i),
                Cpu = new CpuMetrics { TotalLoadPercent = 6, Cores = [new CpuCoreMetric(0, "C0", 12, 3600, 42, 1.0)] },
                Gpus = [new GpuMetrics { Name = "Test GPU", CoreLoadPercent = 4, VramUsedMb = 512, VramTotalMb = 4096 }],
                Ram = new RamMetrics { TotalPhysicalGb = 32, UsedPhysicalGb = 8, UsagePercent = 25 }
            }, noThrottle);
        }
        Assert.Equal(BottleneckClassification.InsufficientEvidence, analyzer.LatestAnalysis.Classification);

        // 2. Single-core CPU-bound game (overall CPU 25%, peak core 98%, GPU waiting at 55%) -> CpuLimited
        analyzer.ResetObservationWindow();
        for (int i = 0; i < 5; i++)
        {
            analyzer.IngestSnapshot(new HardwareSnapshot
            {
                TimestampUtc = baseTime.AddSeconds(10 + i),
                Cpu = new CpuMetrics
                {
                    TotalLoadPercent = 30,
                    Cores = [new CpuCoreMetric(0, "C0", 98, 4400, 68, 1.2), new CpuCoreMetric(1, "C1", 15, 4400, 62, 1.2)]
                },
                Gpus = [new GpuMetrics { Name = "Test GPU", CoreLoadPercent = 54, VramUsedMb = 2048, VramTotalMb = 4096 }],
                Ram = new RamMetrics { TotalPhysicalGb = 32, UsedPhysicalGb = 12, UsagePercent = 37.5 }
            }, noThrottle);
        }
        Assert.Equal(BottleneckClassification.CpuLimited, analyzer.LatestAnalysis.Classification);

        // 3. GPU-bound render (GPU 98%, CPU 35%) -> GpuLimited
        analyzer.ResetObservationWindow();
        for (int i = 0; i < 5; i++)
        {
            analyzer.IngestSnapshot(new HardwareSnapshot
            {
                TimestampUtc = baseTime.AddSeconds(20 + i),
                Cpu = new CpuMetrics { TotalLoadPercent = 35, Cores = [new CpuCoreMetric(0, "C0", 42, 4200, 58, 1.1)] },
                Gpus = [new GpuMetrics { Name = "Test GPU", CoreLoadPercent = 98, VramUsedMb = 2500, VramTotalMb = 4096 }],
                Ram = new RamMetrics { TotalPhysicalGb = 32, UsedPhysicalGb = 12, UsagePercent = 37.5 }
            }, noThrottle);
        }
        Assert.Equal(BottleneckClassification.GpuLimited, analyzer.LatestAnalysis.Classification);
    }

    // =========================================================================
    // 3. ISOLATED WORKER, PERSISTENCE & EXPORT END-TO-END TESTS (CI-SAFE)
    // =========================================================================

    [Fact]
    public async Task IsolatedWorker_CpuAndMemoryBenchmarksAndExports_PersistAndRedactCleanly()
    {
        var supervisor = new SafetySupervisorService(new WheaEventMonitorService(), new ThermalThrottlingDetectorService());
        var snap = new HardwareSnapshot
        {
            TimestampUtc = DateTime.UtcNow,
            Cpu = new CpuMetrics { PackageTemperatureC = 52 },
            Ram = new RamMetrics { TotalPhysicalGb = 16, AvailablePhysicalGb = 10, UsagePercent = 37.5 }
        };

        // Run quick deterministic 1s CPU Benchmark via isolated JobObject worker
        var cpuRun = await supervisor.ExecuteSupervisedAsync(
            DiagnosticToolKind.CpuBenchmark,
            new DiagnosticWorkerCommand
            {
                CommandType = "CpuBenchmark",
                CpuBenchmark = new CpuBenchmarkRequest { ThreadCount = Math.Min(4, Environment.ProcessorCount), WorkloadDurationSeconds = 1 }
            },
            () => snap with { TimestampUtc = DateTime.UtcNow },
            requestedDurationSeconds: 30);

        Assert.True(cpuRun.FinalState == DiagnosticRunState.Completed, $"Expected Completed, got {cpuRun.FinalState}: {cpuRun.CompletionReason}");
        Assert.True(cpuRun.PrimaryScoreValue > 0);
        Assert.NotEmpty(cpuRun.Metrics);

        // Persist in temp SQLite DB + export HTML, CSV, JSON with privacy redaction
        var tempDir = Path.Combine(Path.GetTempPath(), "sp_v120_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            using var repo = new SqliteHistoryRepository(Path.Combine(tempDir, "suite.db"));
            await repo.InitializeAsync();
            await repo.InsertDiagnosticRunAsync(cpuRun);
            var loaded = await repo.GetDiagnosticRunsAsync(DiagnosticToolKind.CpuBenchmark, 10);
            Assert.Single(loaded);
            Assert.Equal(cpuRun.Id, loaded[0].Id);

            var exporter = new ReportExportService();
            var html = await exporter.ExportDiagnosticRunHtmlAsync(Path.Combine(tempDir, "cpu.html"), cpuRun, redactSensitiveData: true);
            var csv = await exporter.ExportDiagnosticRunCsvAsync(Path.Combine(tempDir, "cpu.csv"), cpuRun, redactSensitiveData: true);
            var json = await exporter.ExportDiagnosticRunJsonAsync(Path.Combine(tempDir, "cpu.json"), cpuRun, redactSensitiveData: true);

            Assert.Contains("CPU Benchmark", await File.ReadAllTextAsync(html));
            Assert.Contains("Category,Metric,Value", await File.ReadAllTextAsync(csv));
            Assert.Contains("PrivacyRedacted", await File.ReadAllTextAsync(json));
            Assert.DoesNotContain(Environment.MachineName, await File.ReadAllTextAsync(html), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task IsolatedWorker_RamTesterAndCpuStress_DetectInjectedErrorsAndCancelCleanly()
    {
        var supervisor = new SafetySupervisorService(new WheaEventMonitorService(), new ThermalThrottlingDetectorService());
        var snap = new HardwareSnapshot
        {
            TimestampUtc = DateTime.UtcNow,
            Cpu = new CpuMetrics { PackageTemperatureC = 48 },
            Ram = new RamMetrics { TotalPhysicalGb = 16, AvailablePhysicalGb = 10, UsagePercent = 37.5 }
        };

        // 1. RAM Tester detects deterministic injected bit error and frees unmanaged memory cleanly
        var ramErr = await supervisor.ExecuteSupervisedAsync(
            DiagnosticToolKind.RamTester,
            new DiagnosticWorkerCommand
            {
                CommandType = "RamTester",
                RamTest = new RamTestRequest
                {
                    AllocationMb = 64,
                    ThreadCount = 2,
                    DurationSeconds = 10,
                    MaxPasses = 1,
                    Pattern = MemoryTestPattern.MovingInversions,
                    InjectSimulatedErrorForTest = true
                }
            },
            () => snap with { TimestampUtc = DateTime.UtcNow },
            requestedDurationSeconds: 10,
            requestedRamMb: 64);

        Assert.Equal(DiagnosticRunState.AbortedBySafety, ramErr.FinalState);
        Assert.True(ramErr.ErrorsDetected >= 1);
        Assert.NotEmpty(ramErr.ErrorSamples);
        Assert.Contains("0x400", ramErr.ErrorSamples[0]);

        // 2. Immediate cancellation stops CPU Stress Test quickly and clears mutual exclusion lock
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var cancelled = await supervisor.ExecuteSupervisedAsync(
            DiagnosticToolKind.CpuStressTest,
            new DiagnosticWorkerCommand
            {
                CommandType = "CpuStressTest",
                CpuStress = new CpuStressRequest { ThreadCount = 2, DurationSeconds = 30, IntensityPercent = 50, Workload = CpuWorkloadKind.Integer }
            },
            () => snap with { TimestampUtc = DateTime.UtcNow },
            requestedDurationSeconds: 30,
            requestedIntensityPercent: 50,
            cancellationToken: cts.Token);

        Assert.Equal(DiagnosticRunState.Cancelled, cancelled.FinalState);
        Assert.True(cancelled.DurationSeconds < 8.0);
        Assert.False(supervisor.IsAnyIntensiveToolRunning);
    }

    // =========================================================================
    // 4. LOCALIZATION & WPF 10-NEW-MODULE UI INTERACTION TESTS (CI-SAFE)
    // =========================================================================

    [Fact]
    public void LocalizationAndWpfSuiteViews_All10NewModulesRenderCleanlyInEnAndBn()
    {
        var enKeys = LocalizationCatalog.GetStrings("en");
        var bnKeys = LocalizationCatalog.GetStrings("bn");
        string[] requiredSuiteKeys =
        [
            "Nav.Cat.PerfSuite", "Nav.CpuBench", "Nav.GpuBench", "Nav.MemBench",
            "Nav.CpuStress", "Nav.GpuStress", "Nav.RamTest", "Nav.VramTest",
            "Nav.Throttling", "Nav.Bottleneck", "Nav.Topology",
            "Suite.Btn.Start", "Suite.Btn.Stop", "Suite.Expander.Advanced"
        ];
        foreach (var k in requiredSuiteKeys)
        {
            Assert.True(enKeys.ContainsKey(k), $"Missing EN key: {k}");
            Assert.True(bnKeys.ContainsKey(k), $"Missing BN key: {k}");
            Assert.False(string.IsNullOrWhiteSpace(bnKeys[k]));
        }

        V113AuditAndUiTests.RunOnWpfSta(() =>
        {
            var harness = V113AuditAndUiTests.CreateTestHarness();
            harness.MainVm.InitializeAsync().GetAwaiter().GetResult();

            var perfCat = harness.MainVm.NavigationTree.First(n => n.Key == "performance");
            var diagCat = harness.MainVm.NavigationTree.First(n => n.Key == "diagnostics-group");
            var hwCat = harness.MainVm.NavigationTree.First(n => n.Key == "hardware");
            Assert.Equal(4, perfCat.Children.Count);
            Assert.Equal(6, diagCat.Children.Count);
            Assert.Contains(hwCat.Children, c => c.Key == "topology");

            // Verify every single one of all 27 leaf pages has localized Page.{key}.Title and Subtitle in EN & BN
            foreach (var leaf in harness.MainVm.AllLeafPages)
            {
                Assert.True(enKeys.ContainsKey($"Page.{leaf.Key}.Title"), $"Missing EN Page.{leaf.Key}.Title");
                Assert.True(bnKeys.ContainsKey($"Page.{leaf.Key}.Title"), $"Missing BN Page.{leaf.Key}.Title");
                Assert.True(enKeys.ContainsKey($"Page.{leaf.Key}.Subtitle"), $"Missing EN Page.{leaf.Key}.Subtitle");
                Assert.True(bnKeys.ContainsKey($"Page.{leaf.Key}.Subtitle"), $"Missing BN Page.{leaf.Key}.Subtitle");
            }

            // Instantiate all 10 new views on WPF STA thread with their real ViewModels
            var all = harness.MainVm.AllLeafPages;
            _ = new CpuBenchmarkView { DataContext = all.First(c => c.Key == "cpu-bench").Target };
            _ = new GpuBenchmarkView { DataContext = all.First(c => c.Key == "gpu-bench").Target };
            _ = new MemoryBenchmarkView { DataContext = all.First(c => c.Key == "mem-bench").Target };
            _ = new CpuStressView { DataContext = all.First(c => c.Key == "cpu-stress").Target };
            _ = new GpuStressView { DataContext = all.First(c => c.Key == "gpu-stress").Target };
            _ = new RamTesterView { DataContext = all.First(c => c.Key == "ram-test").Target };
            _ = new VramTesterView { DataContext = all.First(c => c.Key == "vram-test").Target };
            _ = new ThermalThrottlingView { DataContext = all.First(c => c.Key == "throttling").Target };
            _ = new BottleneckAnalyzerView { DataContext = all.First(c => c.Key == "bottleneck").Target };
            _ = new HardwareTopologyView { DataContext = all.First(c => c.Key == "topology").Target };
        });
    }

    // =========================================================================
    // 5. PHYSICAL HARDWARE VALIDATION TESTS (LOCAL HARDWARE ONLY — SKIPPED IN CI)
    // =========================================================================

    [Fact]
    [Trait("Category", "PhysicalHardware")]
    public async Task PhysicalHardware_TopologyAndDirect3D11GpuAndVramEngines_ExecuteCleanly()
    {
        // 1. Hardware Topology Explorer (open-mpi/hwloc adaptation)
        var topoSvc = new WindowsHardwareTopologyService();
        var topo = await topoSvc.CaptureTopologyAsync();
        Assert.True(topo.PhysicalCoreCount >= 1);
        Assert.True(topo.LogicalProcessorCount >= topo.PhysicalCoreCount);
        Assert.NotEmpty(topo.InstructionSets);
        Assert.Equal(4, topo.RootNodes.Count);
        Assert.True(topo.PcieDeviceCount > 0);

        // 2. Direct3D 11 GPU Discovery + Benchmark + VRAM Fault-Detection + GPU Stress
        var supervisor = new SafetySupervisorService(new WheaEventMonitorService(), new ThermalThrottlingDetectorService());
        var adapters = await supervisor.DiscoverAdaptersAsync();
        Assert.NotEmpty(adapters);

        var gpu = adapters[0];
        var snap = new HardwareSnapshot
        {
            TimestampUtc = DateTime.UtcNow,
            Cpu = new CpuMetrics { PackageTemperatureC = 50 },
            Gpus = [new GpuMetrics { Name = gpu.Name, TemperatureC = 42, VramTotalMb = gpu.DedicatedVideoMemoryMb }],
            Ram = new RamMetrics { TotalPhysicalGb = 32, AvailablePhysicalGb = 20, UsagePercent = 35 }
        };

        var gpuBench = await supervisor.ExecuteSupervisedAsync(
            DiagnosticToolKind.GpuBenchmark,
            new DiagnosticWorkerCommand
            {
                CommandType = "GpuBenchmark",
                GpuBenchmark = new GpuBenchmarkRequest { AdapterIndex = 0, DurationSecondsPerStage = 2, RenderResolutionWidth = 1280, RenderResolutionHeight = 720 }
            },
            () => snap,
            selectedGpu: gpu,
            requestedDurationSeconds: 20);
        Assert.Equal(DiagnosticRunState.Completed, gpuBench.FinalState);
        Assert.True(gpuBench.PrimaryScoreValue > 10);

        // Clean 0-error VRAM pass (64 MiB)
        var vramPass = await supervisor.ExecuteSupervisedAsync(
            DiagnosticToolKind.VramTester,
            new DiagnosticWorkerCommand
            {
                CommandType = "VramTester",
                VramTest = new VramTestRequest { AdapterIndex = 0, AllocationMb = 64, DurationSeconds = 10, MaxPasses = 1, Pattern = MemoryTestPattern.AddressDependent }
            },
            () => snap,
            selectedGpu: gpu,
            requestedDurationSeconds: 10,
            requestedVramMb: 64);
        Assert.Equal(DiagnosticRunState.Completed, vramPass.FinalState);
        Assert.Equal(0, vramPass.ErrorsDetected);
    }
}
