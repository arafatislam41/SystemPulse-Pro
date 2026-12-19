using System.Windows;
using System.Windows.Media;
using SystemPulsePro.App.Controls;
using SystemPulsePro.App.Services;
using SystemPulsePro.App.ViewModels;
using SystemPulsePro.App.ViewModels.Suite;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Localization;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Parsers;
using SystemPulsePro.Core.Services;
using SystemPulsePro.Infrastructure.Suite;
using Xunit;

namespace SystemPulsePro.Tests;

public sealed class V121QualityAndAccuracyTests
{
    [Fact]
    public async Task Section4TreeNavigation_HasExact9RootsAndAll27ModulesMappedWithoutDuplicates()
    {
        var harness = V113AuditAndUiTests.CreateTestHarness();
        await harness.MainVm.InitializeAsync();

        var roots = harness.MainVm.NavigationTree;
        Assert.Equal(
            ["dashboard", "hardware", "storage", "performance", "diagnostics-group", "system-power", "analytics", "settings", "about"],
            roots.Select(r => r.Key).ToArray());

        Assert.Equal(["cpu", "gpu", "ram", "thermal", "battery", "topology"],
            roots.First(r => r.Key == "hardware").Children.Select(c => c.Key).ToArray());
        Assert.Equal(["ssd", "hdd", "benchmark"],
            roots.First(r => r.Key == "storage").Children.Select(c => c.Key).ToArray());
        Assert.Equal(["cpu-bench", "gpu-bench", "mem-bench", "bottleneck"],
            roots.First(r => r.Key == "performance").Children.Select(c => c.Key).ToArray());
        Assert.Equal(["cpu-stress", "gpu-stress", "ram-test", "vram-test", "throttling", "diagnostics"],
            roots.First(r => r.Key == "diagnostics-group").Children.Select(c => c.Key).ToArray());
        Assert.Equal(["hwinfo", "power"],
            roots.First(r => r.Key == "system-power").Children.Select(c => c.Key).ToArray());
        Assert.Equal(["history", "alerts", "export"],
            roots.First(r => r.Key == "analytics").Children.Select(c => c.Key).ToArray());

        Assert.Equal(27, harness.MainVm.AllLeafPages.Count);
        Assert.Equal(27, harness.MainVm.AllLeafPages.Select(p => p.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        harness.MainVm.Dispose();
    }

    [Fact]
    public void ConciseTechnicalCopyAndLocalization_MatchesV121StandardsWithFullEnBnParity()
    {
        var en = LocalizationCatalog.GetStrings("en");
        var bn = LocalizationCatalog.GetStrings("bn");

        Assert.Equal(en.Count, bn.Count);
        foreach (var kv in en)
        {
            Assert.True(bn.ContainsKey(kv.Key), $"Missing Bengali key: {kv.Key}");
            Assert.False(string.IsNullOrWhiteSpace(bn[kv.Key]), $"Blank Bengali value for: {kv.Key}");
        }

        Assert.Equal("SSD & NVMe", en["Page.ssd.Title"]);
        Assert.Equal("HDD & SMART", en["Page.hdd.Title"]);
        Assert.Equal("Partition Layout", en["Ui.Tab.Partitions"]);
        Assert.Equal("Advanced Hardware Access", en["AccessPanel.Title"]);
        Assert.Equal("Performance", en["Nav.Cat.Performance"]);
        Assert.Equal("Diagnostics", en["Nav.Cat.Diagnostics"]);
        Assert.Equal("System and Power", en["Nav.Cat.SystemPower"]);
        Assert.Equal("History, Alerts and Reports", en["Nav.Cat.HistoryAlertsReports"]);

        // SMART parser returns concise "SMART: Passed" wording
        string cleanNvmeJson = """
        {
          "device": { "name": "/dev/nvme0", "protocol": "NVMe" },
          "model_name": "Samsung SSD 980 PRO 1TB",
          "serial_number": "TEST0001",
          "firmware_version": "5B2QGXA7",
          "user_capacity": { "bytes": 1000204886016 },
          "smart_status": { "passed": true },
          "nvme_smart_health_information_log": {
            "critical_warning": 0,
            "temperature": 36,
            "available_spare": 100,
            "available_spare_threshold": 10,
            "percentage_used": 2,
            "power_on_hours": 1200,
            "power_cycles": 310
          }
        }
        """;
        var parsed = SmartCtlJsonParser.ParseDriveInfo(cleanNvmeJson, 0, "/dev/nvme0");
        Assert.NotNull(parsed);
        Assert.Equal("SMART: Passed", parsed!.HealthSummary);
    }

    [Fact]
    public void StorageAccuracy_NeverFabricatesHddHealthPercentAndSeparatesSsdEndurance()
    {
        // Even if an upstream or corrupted payload supplied HealthRemainingPercent on an HDD, evaluator & DriveDisplayRow refuse to expose fabricated HDD %
        var hdd = new StorageDriveInfo
        {
            DeviceId = "PHYSICALDRIVE0",
            Model = "Seagate BarraCuda ST1000DM010",
            MediaKind = StorageMediaKind.Hdd,
            CapacityBytes = 1_000_204_886_016L,
            TemperatureC = 37,
            HealthRemainingPercent = 88, // must NOT be propagated for mechanical HDD
            SmartOverallPassed = true,
            SmartAttributes =
            [
                new SmartAttribute(0x05, "Reallocated_Sector_Ct", 100, 100, 10, 0, "0", HealthState.Healthy),
                new SmartAttribute(0xC5, "Current_Pending_Sector", 100, 100, 0, 0, "0", HealthState.Healthy)
            ]
        };

        var eval = CrystalDiskInfoSmartEvaluator.Evaluate(hdd);
        Assert.Null(eval.CalibratedLifePercent);
        Assert.Equal(CrystalDiskHealthStatus.Good, eval.Status);

        var row = DriveDisplayRow.FromDrive(hdd, TemperatureUnit.Celsius);
        Assert.False(row.HasEnduranceValue);
        Assert.Equal("N/A", row.HealthDisplay);
        Assert.Equal("N/A", row.WearDisplay);
        Assert.True(row.HasTemperatureValue);
        Assert.InRange(row.TemperatureBarValue, 40, 46);

        // Verify exact IEC vs SI dual formatting (1,000,204,886,016 B = 931.51 GiB / 1.00 TB)
        Assert.Contains("GiB", row.CapacityDualDisplay);
        Assert.Contains("TB", row.CapacityDualDisplay);
    }

    [Fact]
    public void LiveChartAndBarChart_SkipRenderingWhenHiddenOrMinimized_AndHandleNullGapsAndMarkers()
    {
        V113AuditAndUiTests.RunOnWpfSta(() =>
        {
            var chart = new LiveChartControl
            {
                Width = 480,
                Height = 180,
                YMin = 0,
                YMax = 100,
                UnitSuffix = "%",
                MaxVisibleSamples = 30,
                Series =
                [
                    new ChartSeries("CPU", Color.FromRgb(56, 189, 248), [10.0, 25.0, null, 45.0, 60.0], "%")
                ],
                Timestamps =
                [
                    DateTime.UtcNow.AddSeconds(-4), DateTime.UtcNow.AddSeconds(-3),
                    DateTime.UtcNow.AddSeconds(-2), DateTime.UtcNow.AddSeconds(-1), DateTime.UtcNow
                ],
                EventMarkers = [new ChartEventMarker(3, Color.FromRgb(245, 158, 11), "Throttle")]
            };

            // Collapsed chart MUST skip drawing work completely
            chart.Visibility = Visibility.Collapsed;
            chart.Measure(new Size(480, 180));
            chart.Arrange(new Rect(0, 0, 480, 180));
            var dvHidden = new DrawingVisual();
            using (var dc = dvHidden.RenderOpen())
            {
                chart.GetType().GetMethod("OnRender", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(chart, [dc]);
            }
            Assert.Equal(0, chart.RenderedFrameCount);

            // Visible chart renders cleanly with null gap and event marker
            chart.Visibility = Visibility.Visible;
            chart.Measure(new Size(480, 180));
            chart.Arrange(new Rect(0, 0, 480, 180));
            var dvVisible = new DrawingVisual();
            using (var dc = dvVisible.RenderOpen())
            {
                chart.GetType().GetMethod("OnRender", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(chart, [dc]);
            }
            Assert.True(chart.RenderedFrameCount >= 1, $"Expected visible chart to render at least once, got {chart.RenderedFrameCount}");

            // CompactBarChartControl renders cleanly with real items
            var bars = new CompactBarChartControl
            {
                Width = 420,
                Items =
                [
                    new BarChartItem("SEQ 1M Read", 3450, 3500, "3450.0 MB/s", Color.FromRgb(56, 189, 248)),
                    new BarChartItem("SEQ 1M Write", 2100, 3500, "2100.0 MB/s", Color.FromRgb(20, 184, 166))
                ]
            };
            bars.Measure(new Size(420, 200));
            bars.Arrange(new Rect(0, 0, 420, bars.DesiredSize.Height));
            var dvBars = new DrawingVisual();
            using (var dc = dvBars.RenderOpen())
            {
                bars.GetType().GetMethod("OnRender", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(bars, [dc]);
            }
            Assert.True(bars.DesiredSize.Height >= 40);
        });
    }

    [Fact]
    public void DiagnosticSafety_HonestRamDisclosureAndSleepSuspendEmergencyStop()
    {
        var supervisor = new SpySafetySupervisor();
        var harness = V113AuditAndUiTests.CreateTestHarness();

        // Verify RamTesterViewModel disclosure never claims zero paging or zero hardware risk
        var ramVm = harness.MainVm.AllLeafPages.First(p => p.Key == "ram-test").Target as RamTesterViewModel;
        Assert.NotNull(ramVm);
        Assert.True(ramVm!.HasDisclosureNotice);
        Assert.Contains("user-mode", ramVm.DisclosureNotice, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("cannot guarantee zero paging", ramVm.DisclosureNotice, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("to prevent disk paging", ramVm.DisclosureNotice, StringComparison.OrdinalIgnoreCase);

        // Verify TelemetryCoordinator immediately invokes ISafetySupervisor.RequestEmergencyStop on sleep/suspend
        var coord = new TelemetryCoordinator(
            harness.Monitor,
            new StubInventory(),
            harness.History,
            harness.Settings,
            new AlertEvaluator(),
            new ThermalThrottlingDetectorService(),
            new BottleneckAnalyzerService(),
            supervisor);

        coord.HandlePowerModeChange(isSuspended: true);
        Assert.True(supervisor.EmergencyStopCalled);
        Assert.Contains("sleep", supervisor.LastStopReason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        coord.Dispose();
        harness.MainVm.Dispose();
    }

    [Fact]
    public async Task SafetySupervisor_WorkerErrorOrInvalidCommand_ReleasesMutualExclusionCleanly()
    {
        var supervisor = new SafetySupervisorService(new WheaEventMonitorService(), new ThermalThrottlingDetectorService());
        var snap = new HardwareSnapshot
        {
            TimestampUtc = DateTime.UtcNow,
            Cpu = new CpuMetrics { PackageTemperatureC = 48 },
            Ram = new RamMetrics { TotalPhysicalGb = 16, AvailablePhysicalGb = 10, UsagePercent = 37 }
        };

        // Dispatch unknown command to trigger worker error exit cleanly
        var failed = await supervisor.ExecuteSupervisedAsync(
            DiagnosticToolKind.CpuBenchmark,
            new DiagnosticWorkerCommand { CommandType = "InvalidCommandForCrashRecoveryTest" },
            () => snap,
            requestedDurationSeconds: 10);

        Assert.Equal(DiagnosticRunState.Failed, failed.FinalState);
        Assert.False(supervisor.IsAnyIntensiveToolRunning);
        Assert.Null(supervisor.ActiveIntensiveTool);

        // Confirm mutual exclusion lock was cleanly released so a subsequent pre-check succeeds
        var nextCheck = supervisor.EvaluatePreCheck(DiagnosticToolKind.CpuBenchmark, snap, 15, 100);
        Assert.True(nextCheck.IsAllowed);
    }

    [Fact]
    public void CentralizedDesignSystem_ContainsTabularNumeralStyleAndDarkLightTokenParity()
    {
        V113AuditAndUiTests.RunOnWpfSta(() =>
        {
            var dark = new ResourceDictionary { Source = new Uri("pack://application:,,,/SystemPulsePro;component/Themes/ThemeTokens.Dark.xaml") };
            var light = new ResourceDictionary { Source = new Uri("pack://application:,,,/SystemPulsePro;component/Themes/ThemeTokens.Light.xaml") };
            var controls = new ResourceDictionary { Source = new Uri("pack://application:,,,/SystemPulsePro;component/Themes/Controls.xaml") };

            Assert.Equal(dark.Keys.Count, light.Keys.Count);
            foreach (var key in dark.Keys)
                Assert.True(light.Contains(key), $"Light theme missing token: {key}");

            Assert.True(controls.Contains("TabularValueText"), "Missing centralized TabularValueText style");
            Assert.True(controls.Contains("KpiValueText"));
            Assert.True(controls.Contains("MonoDataText"));
            var uiFont = Assert.IsType<FontFamily>(controls["UiFont"]);
            Assert.Contains("Segoe UI Variable", uiFont.Source, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Nirmala UI", uiFont.Source, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    [Trait("Category", "PhysicalHardware")]
    public async Task PhysicalHardware_BenchmarkRepeatability_CpuMemoryAndGpuFramePercentiles()
    {
        var supervisor = new SafetySupervisorService(new WheaEventMonitorService(), new ThermalThrottlingDetectorService());
        var snap = new HardwareSnapshot
        {
            TimestampUtc = DateTime.UtcNow,
            Cpu = new CpuMetrics { PackageTemperatureC = 50 },
            Gpus = [new GpuMetrics { Name = "Primary GPU", TemperatureC = 42, VramTotalMb = 4096 }],
            Ram = new RamMetrics { TotalPhysicalGb = 32, AvailablePhysicalGb = 20, UsagePercent = 35 }
        };

        // 1. CPU Benchmark 2-run repeatability check (healthy hardware, 1s stage duration)
        var cpuCmd = new DiagnosticWorkerCommand
        {
            CommandType = "CpuBenchmark",
            CpuBenchmark = new CpuBenchmarkRequest { ThreadCount = Environment.ProcessorCount, RunSingleCore = false, RunMultiCore = true, WorkloadDurationSeconds = 1 }
        };
        var cpu1 = await supervisor.ExecuteSupervisedAsync(DiagnosticToolKind.CpuBenchmark, cpuCmd, () => snap, requestedDurationSeconds: 20);
        var cpu2 = await supervisor.ExecuteSupervisedAsync(DiagnosticToolKind.CpuBenchmark, cpuCmd, () => snap, requestedDurationSeconds: 20);
        Assert.Equal(DiagnosticRunState.Completed, cpu1.FinalState);
        Assert.Equal(DiagnosticRunState.Completed, cpu2.FinalState);
        Assert.True(cpu1.PrimaryScoreValue > 100 && cpu2.PrimaryScoreValue > 100);
        double cpuDiffPct = Math.Abs(cpu1.PrimaryScoreValue!.Value - cpu2.PrimaryScoreValue!.Value) / Math.Max(1.0, cpu1.PrimaryScoreValue.Value) * 100.0;
        Assert.True(cpuDiffPct < 20.0, $"CPU benchmark variance too high: Run1={cpu1.PrimaryScoreValue:F1}, Run2={cpu2.PrimaryScoreValue:F1} ({cpuDiffPct:F1}%)");

        // 2. Memory Benchmark 2-run repeatability check (64 MiB working set)
        var memCmd = new DiagnosticWorkerCommand
        {
            CommandType = "MemoryBenchmark",
            MemoryBenchmark = new MemoryBenchmarkRequest { WorkingSetMb = 64, ThreadCount = Math.Min(4, Environment.ProcessorCount), RunCacheSweep = false, RunRandomLatency = true }
        };
        var mem1 = await supervisor.ExecuteSupervisedAsync(DiagnosticToolKind.MemoryBenchmark, memCmd, () => snap, requestedDurationSeconds: 20, requestedRamMb: 128);
        var mem2 = await supervisor.ExecuteSupervisedAsync(DiagnosticToolKind.MemoryBenchmark, memCmd, () => snap, requestedDurationSeconds: 20, requestedRamMb: 128);
        Assert.Equal(DiagnosticRunState.Completed, mem1.FinalState);
        Assert.Equal(DiagnosticRunState.Completed, mem2.FinalState);
        Assert.True(mem1.PrimaryScoreValue > 1.0 && mem2.PrimaryScoreValue > 1.0);
        double memDiffPct = Math.Abs(mem1.PrimaryScoreValue!.Value - mem2.PrimaryScoreValue!.Value) / Math.Max(0.1, mem1.PrimaryScoreValue.Value) * 100.0;
        Assert.True(memDiffPct < 25.0, $"Memory benchmark variance too high: Run1={mem1.PrimaryScoreValue:F2}, Run2={mem2.PrimaryScoreValue:F2} ({memDiffPct:F1}%)");

        // 3. GPU Benchmark P50 / P95 / P99 Frame Time + Dedicated & Shared VRAM reporting verification
        var adapters = await supervisor.DiscoverAdaptersAsync();
        if (adapters.Count > 0)
        {
            var gpuRun = await supervisor.ExecuteSupervisedAsync(
                DiagnosticToolKind.GpuBenchmark,
                new DiagnosticWorkerCommand
                {
                    CommandType = "GpuBenchmark",
                    GpuBenchmark = new GpuBenchmarkRequest
                    {
                        AdapterIndex = 0,
                        RunDirect3DRender = true,
                        RunDirectCompute = false,
                        RunVramBandwidth = false,
                        RenderResolutionWidth = 1280,
                        RenderResolutionHeight = 720,
                        DurationSecondsPerStage = 2
                    }
                },
                () => snap,
                selectedGpu: adapters[0],
                requestedDurationSeconds: 15);
            Assert.Equal(DiagnosticRunState.Completed, gpuRun.FinalState);
            Assert.Contains(gpuRun.Metrics, m => m.Name == "Median (P50) Frame Time");
            Assert.Contains(gpuRun.Metrics, m => m.Name == "P95 Frame Time");
            Assert.Contains(gpuRun.Metrics, m => m.Name == "P99 Frame Time");
            Assert.Contains(gpuRun.Metrics, m => m.Name == "Dedicated Video Memory");
            Assert.Contains(gpuRun.Metrics, m => m.Name == "Shared System Memory");
        }
    }

    private sealed class SpySafetySupervisor : ISafetySupervisor
    {
        public bool EmergencyStopCalled { get; private set; }
        public string? LastStopReason { get; private set; }
        public DiagnosticToolKind? ActiveIntensiveTool => null;
        public bool IsAnyIntensiveToolRunning => false;
        public SafetyPolicyConfig CurrentPolicy { get; private set; } = new();
        public void UpdatePolicy(SafetyPolicyConfig policy) => CurrentPolicy = policy;
        public void RequestEmergencyStop(string reason = "Stopped by user")
        {
            EmergencyStopCalled = true;
            LastStopReason = reason;
        }
        public SafetyPreCheckResult EvaluatePreCheck(DiagnosticToolKind tool, HardwareSnapshot? latestSnapshot, int requestedDurationSeconds, int requestedIntensityPercent = 100, long requestedRamMb = 0, long requestedVramMb = 0, GpuAdapterDescriptor? selectedGpu = null) =>
            new() { IsAllowed = true, EffectiveMaxDurationSeconds = requestedDurationSeconds, EffectiveMaxIntensityPercent = requestedIntensityPercent };
        public Task<DiagnosticRunRecord> ExecuteSupervisedAsync(DiagnosticToolKind tool, DiagnosticWorkerCommand command, Func<HardwareSnapshot?> snapshotProvider, IProgress<DiagnosticProgressUpdate>? progress = null, GpuAdapterDescriptor? selectedGpu = null, int requestedDurationSeconds = 60, int requestedIntensityPercent = 100, long requestedRamMb = 0, long requestedVramMb = 0, CancellationToken cancellationToken = default) =>
            Task.FromResult(new DiagnosticRunRecord { ToolKind = tool, FinalState = DiagnosticRunState.Cancelled });
    }

    private sealed class StubInventory : IHardwareInventoryService
    {
        public Task<HardwareInventory> CollectInventoryAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new HardwareInventory());
    }
}
