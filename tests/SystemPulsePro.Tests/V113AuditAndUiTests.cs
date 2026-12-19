using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using SystemPulsePro.App.Services;
using SystemPulsePro.App.ViewModels;
using SystemPulsePro.App.ViewModels.Suite;
using SystemPulsePro.App.Views;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;
using SystemPulsePro.Infrastructure.Diagnostics;
using SystemPulsePro.Infrastructure.Suite;
using Xunit;

namespace SystemPulsePro.Tests;

/// <summary>
/// v1.1.3 regression tests covering every defect found during the functional audit,
/// the unified single-source-of-truth Advanced Hardware Access workflow,
/// collapsible tree navigation persistence, and real STA-thread WPF UI interactions.
/// All tests here are 100% CI-safe (zero physical sensor, admin, or kernel driver requirements).
/// </summary>
public sealed class V113AuditAndUiTests
{
    [Fact]
    public void HealthScoreCalculator_DoesNotFabricateScoreWhenHardwareEvidenceIsInsufficient()
    {
        // Only RAM + CPU load (no temperatures, no SMART health, no battery health) -> MUST NOT fabricate 100/100
        var utilizationOnly = new HardwareSnapshot
        {
            Cpu = new CpuMetrics { Name = "Generic CPU", TotalLoadPercent = 18.0, PackageTemperatureC = null },
            Ram = new RamMetrics { TotalPhysicalGb = 16, UsedPhysicalGb = 6, UsagePercent = 37.5 }
        };

        var summary = HealthScoreCalculator.Evaluate(utilizationOnly);
        Assert.Null(summary.OverallScore);
        Assert.Equal(HealthState.Unknown, summary.OverallState);
        Assert.Contains("insufficient", summary.Headline, StringComparison.OrdinalIgnoreCase);

        // Once real physical thermal or SMART evidence exists alongside >= 2 subsystems -> computes valid score
        var withHardwareEvidence = utilizationOnly with
        {
            Cpu = utilizationOnly.Cpu with { PackageTemperatureC = 48.0 }
        };
        var validSummary = HealthScoreCalculator.Evaluate(withHardwareEvidence);
        Assert.Equal(100, validSummary.OverallScore);
        Assert.Equal(HealthState.Healthy, validSummary.OverallState);
    }

    [Fact]
    public async Task Benchmark_ThoroughReadOnlyPreset_EnforcesReadOnlyModeWithoutDiskWrites()
    {
        string scratchDir = Path.Combine(Path.GetTempPath(), $"SysPulseV113Bench_{Guid.NewGuid():N}");
        Directory.CreateDirectory(scratchDir);
        try
        {
            var svc = new DiskSpdBenchmarkService();
            // Caller intentionally omits ReadOnlyMode=true while choosing ThoroughReadOnly preset:
            var request = new BenchmarkRequest
            {
                TargetDriveRoot = Path.GetPathRoot(scratchDir) ?? "C:\\",
                CustomDirectory = scratchDir,
                TestFileSizeMb = 32,
                DurationSecondsPerPhase = 2,
                ReadOnlyMode = false,
                AllowReadOnlyScratchFileCreation = true,
                Preset = BenchmarkPreset.ThoroughReadOnly
            };

            var result = await svc.RunBenchmarkAsync(request, configuredDiskSpdPath: null);
            Assert.True(result.Succeeded, result.ErrorMessage);
            Assert.True(result.ReadOnlyMode);
            Assert.NotEmpty(result.Phases);
            Assert.All(result.Phases, p => Assert.DoesNotContain("Write", p.PhaseName, StringComparison.OrdinalIgnoreCase));
            Assert.Null(result.SequentialWriteMbPerSec);
            Assert.Null(result.Random4KWriteMbPerSec);
        }
        finally
        {
            try { if (Directory.Exists(scratchDir)) Directory.Delete(scratchDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void BenchmarkViewModel_PresetSelection_SyncsReadOnlyModeAndSettingsCleanly()
    {
        var harness = CreateTestHarness();
        var vm = harness.BenchmarkVm;

        vm.SelectedPreset = BenchmarkPreset.ThoroughReadOnly;
        Assert.True(vm.ReadOnlyMode);
        Assert.Equal(512, vm.TestFileSizeMb);
        Assert.Equal(10, vm.DurationSeconds);

        // Unchecking ReadOnlyMode while on ThoroughReadOnly switches preset off ThoroughReadOnly so UI never contradicts itself
        vm.ReadOnlyMode = false;
        Assert.Equal(BenchmarkPreset.Standard, vm.SelectedPreset);

        vm.SelectedPreset = BenchmarkPreset.QuickSafe;
        Assert.False(vm.ReadOnlyMode);
        Assert.Equal(256, vm.TestFileSizeMb);
        Assert.Equal(5, vm.DurationSeconds);
    }

    [Fact]
    public async Task HistoryAndDashboard_TemperatureCharts_AdaptAxisAndValuesForFahrenheit()
    {
        var harness = CreateTestHarness();
        var now = DateTime.UtcNow;
        harness.History.Samples.Add(new TelemetryHistorySample(
            1, now.AddMinutes(-2), 25, 50.0, 35.0, 15, 60.0, 40.0, 42.0, 38.0, 75.0, false, 98));
        harness.History.Samples.Add(new TelemetryHistorySample(
            2, now.AddMinutes(-1), 30, 55.0, 40.0, 20, 65.0, 45.0, 44.0, 40.0, 85.0, false, 96));

        var fahrenheitSettings = new AppSettings { TemperatureUnit = TemperatureUnit.Fahrenheit };
        await harness.Settings.SaveAsync(fahrenheitSettings);

        await harness.HistoryVm.OnActivatedAsync();
        Assert.Equal(68, harness.HistoryVm.ThermalYMin);
        Assert.Equal(221, harness.HistoryVm.ThermalYMax);
        Assert.Equal("°F", harness.HistoryVm.ThermalUnitSuffix);
        Assert.Equal(122.0, harness.HistoryVm.ThermalSeries[0].Values[0]!.Value, precision: 1); // 50°C = 122°F
        Assert.Equal(140.0, harness.HistoryVm.ThermalSeries[1].Values[0]!.Value, precision: 1); // 60°C = 140°F

        // Dashboard thermal chart must also update axis to Fahrenheit so curves never clip at 105
        var snap = new HardwareSnapshot
        {
            TimestampUtc = now,
            Cpu = new CpuMetrics { Name = "Test CPU", TotalLoadPercent = 20, PackageTemperatureC = 50.0 },
            Gpus = [new GpuMetrics { Name = "Test GPU", CoreLoadPercent = 10, TemperatureC = 60.0 }],
            Ram = new RamMetrics { TotalPhysicalGb = 16, UsedPhysicalGb = 8, UsagePercent = 50 }
        };
        harness.Coordinator.LiveBuffer.Push(snap);
        harness.Coordinator.LiveBuffer.Push(snap);
        harness.DashboardVm.ApplySnapshot(snap, harness.Coordinator.LiveBuffer, fahrenheitSettings);
        Assert.Equal(68, harness.DashboardVm.ThermalYMin);
        Assert.Equal(221, harness.DashboardVm.ThermalYMax);
        Assert.Equal("°F", harness.DashboardVm.ThermalUnitSuffix);
    }

    [Fact]
    public async Task PowerAndSettings_CurrencyPresetChanges_UpdateTariffWithoutOverwritingSavedCustomTariff()
    {
        var harness = CreateTestHarness();
        harness.Settings.Current.ElectricityCurrencyCode = "USD";
        harness.Settings.Current.ElectricityCurrencySymbol = "$";
        harness.Settings.Current.ElectricityTariffPerKwh = 0.24; // Custom user rate

        // Activation must preserve custom saved tariff
        await harness.PowerVm.OnActivatedAsync();
        Assert.Equal("USD", harness.PowerVm.SelectedCurrency.Code);
        Assert.Equal("0.24", harness.PowerVm.TariffRateInput);

        // User switching preset to BDT updates tariff input to BDT default
        harness.PowerVm.SelectedCurrency = harness.PowerVm.CurrencyOptions.First(c => c.Code == "BDT");
        Assert.Equal("8.95", harness.PowerVm.TariffRateInput);

        // Same preservation & switching behavior in SettingsViewModel
        await harness.SettingsVm.OnActivatedAsync();
        Assert.Equal("USD ($)", harness.SettingsVm.SelectedCurrencyPreset);
        Assert.Equal(0.24, harness.SettingsVm.ElectricityTariffPerKwh, precision: 2);

        harness.SettingsVm.SelectedCurrencyPreset = "EUR (€)";
        Assert.Equal("EUR", harness.SettingsVm.ElectricityCurrencyCode);
        Assert.Equal("€", harness.SettingsVm.ElectricityCurrencySymbol);
        Assert.Equal(0.30, harness.SettingsVm.ElectricityTariffPerKwh, precision: 2);
    }

    [Fact]
    public async Task AlertsViewModel_ClonesRulesBeforeSaveAndRejectsInvalidThresholds()
    {
        var harness = CreateTestHarness();
        await harness.AlertsVm.OnActivatedAsync();

        double originalWarn = harness.Settings.Current.AlertRules[0].WarningThreshold;
        harness.AlertsVm.Rules[0].WarningThreshold = 999; // Mutated in UI, NOT saved yet
        Assert.Equal(originalWarn, harness.Settings.Current.AlertRules[0].WarningThreshold);

        // Saving invalid Critical < Warning must fail validation without corrupting saved settings
        harness.AlertsVm.Rules[0].WarningThreshold = 95;
        harness.AlertsVm.Rules[0].CriticalThreshold = 80;
        await harness.AlertsVm.SaveRulesCommand.ExecuteAsync(null);
        Assert.Contains("Invalid", harness.AlertsVm.SaveStatus, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(originalWarn, harness.Settings.Current.AlertRules[0].WarningThreshold);

        // Valid thresholds save cleanly & clamp cooldown >= 5s
        harness.AlertsVm.Rules[0].WarningThreshold = 75;
        harness.AlertsVm.Rules[0].CriticalThreshold = 90;
        harness.AlertsVm.Rules[0].CooldownSeconds = 1;
        await harness.AlertsVm.SaveRulesCommand.ExecuteAsync(null);
        Assert.Contains("Saved", harness.AlertsVm.SaveStatus, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(75, harness.Settings.Current.AlertRules[0].WarningThreshold);
        Assert.Equal(5, harness.Settings.Current.AlertRules[0].CooldownSeconds);
    }

    [Fact]
    public void CentralizedAdvancedMode_SingleSourceOfTruth_NoCompetingCommandsInSettingsOrDiagnostics()
    {
        var harness = CreateTestHarness();

        // Single shared AdvancedHardwareAccessViewModel instance across MainWindow, Dashboard, Settings, and Diagnostics
        Assert.Same(harness.MainVm.AccessPanel, harness.DashboardVm.AccessStatus);
        Assert.Same(harness.MainVm.AccessPanel, harness.SettingsVm.AccessStatus);
        Assert.Same(harness.MainVm.AccessPanel, harness.DiagnosticsVm.AccessStatus);

        // Verify removed redundant/competing activation commands do NOT exist on MainWindowViewModel, SettingsViewModel, or SensorDiagnosticsViewModel
        Assert.Null(typeof(MainWindowViewModel).GetProperty("RequestElevationCommand"));
        Assert.Null(typeof(SensorDiagnosticsViewModel).GetProperty("SelectAdvancedModeCommand"));
        Assert.Null(typeof(SensorDiagnosticsViewModel).GetProperty("SelectStandardModeCommand"));
        Assert.Null(typeof(SensorDiagnosticsViewModel).GetProperty("RequestElevationCommand"));
        Assert.Null(typeof(SensorDiagnosticsViewModel).GetProperty("OpenPawnIoGuidedSetupCommand"));
        Assert.Null(typeof(SensorDiagnosticsViewModel).GetProperty("RunApprovedPawnIoInstallerCommand"));
        Assert.Null(typeof(SettingsViewModel).GetProperty("PreferredAccessMode"));
        Assert.Null(typeof(SettingsViewModel).GetProperty("AccessModes"));
    }

    [Fact]
    public async Task CentralizedAdvancedMode_WorkflowHandlesMissingDriverApprovalOfflineUacCancelAndActiveStatus()
    {
        var harness = CreateTestHarness();

        // 1. Missing PawnIO: clicking Enable Advanced Mode displays explicit in-app approval card (never auto-installs silently)
        harness.Privilege.IsAdmin = false;
        harness.Privilege.PawnState = PawnIoDriverState.NotInstalled;
        harness.MainVm.AccessPanel.RefreshFromCurrentState(forceInvalidateCache: true);
        Assert.True(harness.MainVm.AccessPanel.CanShowEnableAdvancedButton);

        await harness.MainVm.AccessPanel.EnableAdvancedModeCommand.ExecuteAsync(null);
        Assert.True(harness.MainVm.AccessPanel.IsDriverSetupApprovalVisible);
        Assert.Equal(PawnIoSetupStage.AwaitingUserApproval, harness.MainVm.AccessPanel.DriverSetupStage);

        // 2. Offline condition after user approval: graceful fallback to Standard Mode
        harness.Privilege.SimulateOfflineDownload = true;
        await harness.MainVm.AccessPanel.ApproveAndInstallPawnIoCommand.ExecuteAsync(null);
        Assert.False(harness.MainVm.AccessPanel.IsDriverSetupInProgress);
        Assert.Contains("offline", harness.MainVm.AccessPanel.StatusNotice, StringComparison.OrdinalIgnoreCase);

        // 3. PawnIO installed + UAC cancelled: stays cleanly in Standard Mode without crashing
        harness.Privilege.PawnState = PawnIoDriverState.RunningInsufficientPermissions;
        harness.Privilege.RelaunchOutcome = ElevationRelaunchOutcome.CancelledOrDenied;
        harness.MainVm.AccessPanel.RefreshFromCurrentState(forceInvalidateCache: true);
        await harness.MainVm.AccessPanel.EnableAdvancedModeCommand.ExecuteAsync(null);
        Assert.Equal(1, harness.Privilege.RelaunchCount);
        Assert.Contains("Standard Mode", harness.MainVm.AccessPanel.StatusNotice, StringComparison.OrdinalIgnoreCase);

        // 4. Advanced Mode Active: button is replaced with active status
        harness.Privilege.IsAdmin = true;
        harness.Privilege.PawnState = PawnIoDriverState.RunningAccessible;
        harness.Monitor.SnapshotToReturn = new HardwareSnapshot
        {
            IsElevated = true,
            IsPawnIoInstalled = true,
            ActiveAccessMode = HardwareAccessMode.Advanced,
            ActiveSensorCount = 120,
            Cpu = new CpuMetrics { Name = "Test CPU", TotalLoadPercent = 12, PackageTemperatureC = 44, PackagePowerWatts = 32, CoreClockAverageMhz = 3600, CoreVoltageV = 1.25 },
            Motherboard = new MotherboardMetrics { IsSuperIoDetected = true, Temperatures = [new("Board", "Temp #1", "Motherboard", 32, 30, 33, HealthState.Healthy, 31, "LHM", "Board", "High")] }
        };
        await harness.Coordinator.ForceRefreshAsync(includeSmart: false);
        harness.MainVm.AccessPanel.RefreshFromCurrentState(forceInvalidateCache: true);

        Assert.Equal(PermissionStatusKind.AdvancedModeActive, harness.MainVm.AccessPanel.PermissionStatus);
        Assert.True(harness.MainVm.AccessPanel.IsAdvancedModeActiveAndFunctioning);
        Assert.False(harness.MainVm.AccessPanel.CanShowEnableAdvancedButton);
    }

    [Fact]
    public async Task CollapsibleTreeNavigation_ContainsAll17ModulesPersistsExpansionAndAutoExpandsActiveParent()
    {
        var harness = CreateTestHarness();
        await harness.MainVm.InitializeAsync();

        // Exact 9 top-level nodes per v1.2.1 Section 4: Overview, Hardware, Storage, Performance, Diagnostics, System and Power, History Alerts & Reports, Settings, About
        Assert.Equal(
            ["dashboard", "hardware", "storage", "performance", "diagnostics-group", "system-power", "analytics", "settings", "about"],
            harness.MainVm.NavigationTree.Select(n => n.Key).ToArray());

        // Exact 27 distinct leaf modules (all 17 original + 10 v1.2.0 Advanced Suite modules, 0 duplicates, 0 removed)
        Assert.Equal(27, harness.MainVm.AllLeafPages.Count);
        Assert.Equal(27, harness.MainVm.AllLeafPages.Select(n => n.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        // Collapsing a category persists to AppSettings.ExpandedNavigationGroups
        var hardwareCat = harness.MainVm.NavigationTree.First(n => n.Key == "hardware");
        Assert.True(hardwareCat.IsExpanded);
        await harness.MainVm.ToggleCategoryCommand.ExecuteAsync(hardwareCat);
        Assert.False(hardwareCat.IsExpanded);
        Assert.DoesNotContain("hardware", harness.Settings.Current.ExpandedNavigationGroups);

        // Navigating to a child inside a collapsed category automatically expands its parent and marks HasSelectedChild
        var diagCat = harness.MainVm.NavigationTree.First(n => n.Key == "diagnostics-group");
        Assert.False(diagCat.IsExpanded);
        var diagNode = harness.MainVm.AllLeafPages.First(n => n.Key == "diagnostics");
        await harness.MainVm.NavigateCommand.ExecuteAsync(diagNode);

        Assert.True(diagCat.IsExpanded);
        Assert.True(diagCat.HasSelectedChild);
        Assert.True(diagNode.IsSelected);
        Assert.Contains("diagnostics-group", harness.Settings.Current.ExpandedNavigationGroups);
        Assert.Equal("diagnostics", harness.Settings.Current.LastSelectedModuleKey);

        harness.MainVm.Dispose();
    }

    private static readonly Lazy<System.Windows.Threading.Dispatcher> WpfStaDispatcher = new(() =>
    {
        var ready = new ManualResetEventSlim(false);
        System.Windows.Threading.Dispatcher? dispatcher = null;
        var thread = new Thread(() =>
        {
            if (Application.ResourceAssembly is null)
                Application.ResourceAssembly = typeof(MainWindow).Assembly;
            var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            if (app.Resources.MergedDictionaries.Count == 0)
            {
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/SystemPulsePro;component/Themes/ThemeTokens.Dark.xaml", UriKind.Absolute)
                });
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/SystemPulsePro;component/Themes/Controls.xaml", UriKind.Absolute)
                });
                app.Resources.Add("BoolToVis", new SystemPulsePro.App.Converters.BoolToVisibilityConverter());
                app.Resources.Add("InverseBoolToVis", new SystemPulsePro.App.Converters.BoolToVisibilityConverter { Invert = true });
                app.Resources.Add("InverseBool", new SystemPulsePro.App.Converters.InverseBoolConverter());
                app.Resources.Add("HealthBrushConverter", new SystemPulsePro.App.Converters.HealthStateToBrushConverter());
                app.Resources.Add("HealthSoftBrushConverter", new SystemPulsePro.App.Converters.HealthStateToBrushConverter { UseSoftBackground = true });
                app.Resources.Add("NullableMetric", new SystemPulsePro.App.Converters.NullableMetricConverter());
            }
            dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            ready.Set();
            System.Windows.Threading.Dispatcher.Run();
        })
        {
            IsBackground = true
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return dispatcher!;
    });

    internal static void RunOnWpfSta(Action action) => WpfStaDispatcher.Value.Invoke(action);

    [Fact]
    public void WpfUiInteraction_MainWindowHasExactlyOneEnableAdvancedModeButtonAndTreeExpandsOnClick()
    {
        WpfStaDispatcher.Value.Invoke(() =>
        {
            var harness = CreateTestHarness();
            harness.Localization.ApplyLanguage("en");
            harness.MainVm.AccessPanel.RefreshFromCurrentState(forceInvalidateCache: true);
            harness.MainVm.AccessPanel.IsOpen = true;

            var win = new MainWindow
            {
                DataContext = harness.MainVm,
                SuppressAnimations = true,
                Width = 1366,
                Height = 768,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000
            };

            win.Show();
            win.UpdateLayout();

            // Verify visual tree has EXACTLY ONE "Enable Advanced Mode" button across the entire MainWindow
            var enableButtons = FindVisualChildren<Button>(win)
                .Where(b => string.Equals(AutomationProperties.GetName(b), "Enable Advanced Mode", StringComparison.OrdinalIgnoreCase))
                .ToList();
            Assert.Single(enableButtons);

            // Verify toggling a tree category button in the visual tree collapses and re-expands its children
            var analyticsCat = harness.MainVm.NavigationTree.First(n => n.Key == "analytics");
            Assert.False(analyticsCat.IsExpanded);
            var analyticsBtn = FindVisualChildren<Button>(win)
                .First(b => ReferenceEquals(b.Tag, analyticsCat));
            analyticsBtn.Command!.Execute(analyticsBtn.CommandParameter);
            win.UpdateLayout();
            Assert.True(analyticsCat.IsExpanded);

            // Verify SensorDiagnosticsView and SettingsView render cleanly with ZERO extra "Enable Advanced Mode" buttons
            var diagView = new SensorDiagnosticsView { DataContext = harness.DiagnosticsVm };
            diagView.Measure(new Size(1100, 800));
            diagView.Arrange(new Rect(0, 0, 1100, 800));
            var diagEnableBtns = FindVisualChildren<Button>(diagView)
                .Where(b => string.Equals(AutomationProperties.GetName(b), "Enable Advanced Mode", StringComparison.OrdinalIgnoreCase))
                .ToList();
            Assert.Empty(diagEnableBtns);

            var settingsView = new SettingsView { DataContext = harness.SettingsVm };
            settingsView.Measure(new Size(1100, 800));
            settingsView.Arrange(new Rect(0, 0, 1100, 800));
            var settingsEnableBtns = FindVisualChildren<Button>(settingsView)
                .Where(b => string.Equals(AutomationProperties.GetName(b), "Enable Advanced Mode", StringComparison.OrdinalIgnoreCase))
                .ToList();
            Assert.Empty(settingsEnableBtns);

            win.Close();
            harness.MainVm.Dispose();
            harness.Coordinator.Dispose();
        });
    }

    private static List<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        var list = new List<T>();
        void Walk(DependencyObject current)
        {
            int count = VisualTreeHelper.GetChildrenCount(current);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(current, i);
                if (child is T match) list.Add(match);
                Walk(child);
            }
        }
        Walk(root);
        return list;
    }

    internal sealed record TestHarness(
        FakeMonitorService Monitor,
        FakeInventoryService Inventory,
        FakeHistoryRepository History,
        InMemorySettingsService Settings,
        StubPrivilegeService Privilege,
        LocalizationService Localization,
        TelemetryCoordinator Coordinator,
        DashboardViewModel DashboardVm,
        BenchmarkViewModel BenchmarkVm,
        PowerViewModel PowerVm,
        HistoryGraphsViewModel HistoryVm,
        AlertsViewModel AlertsVm,
        SettingsViewModel SettingsVm,
        SensorDiagnosticsViewModel DiagnosticsVm,
        AdvancedHardwareAccessViewModel AccessVm,
        MainWindowViewModel MainVm);

    internal static TestHarness CreateTestHarness()
    {
        var monitor = new FakeMonitorService();
        var inventory = new FakeInventoryService();
        var history = new FakeHistoryRepository();
        var settings = new InMemorySettingsService();
        var privilege = new StubPrivilegeService();
        var smart = new FakeSmartService();
        var bench = new DiskSpdBenchmarkService();
        var exporter = new Core.Export.ReportExportService();
        var theme = new ThemeService();
        var loc = new LocalizationService();
        var uiState = new UiStateService(settings);
        var throttlingDetector = new ThermalThrottlingDetectorService();
        var bottleneckAnalyzer = new BottleneckAnalyzerService(enablePdhCounters: false);
        var whea = new WheaEventMonitorService();
        var supervisor = new SafetySupervisorService(whea, throttlingDetector);
        var topologyService = new WindowsHardwareTopologyService();
        var coordinator = new TelemetryCoordinator(monitor, inventory, history, settings, new AlertEvaluator(), throttlingDetector, bottleneckAnalyzer);

        var accessVm = new AdvancedHardwareAccessViewModel(coordinator, settings, privilege, loc);
        var dashVm = new DashboardViewModel(loc, accessVm);
        var ssdVm = new SsdNvmeViewModel(coordinator);
        var hddVm = new HddSmartViewModel(coordinator);
        var cpuVm = new CpuViewModel();
        var gpuVm = new GpuViewModel();
        var ramVm = new RamViewModel();
        var benchVm = new BenchmarkViewModel(bench, history, settings, coordinator, loc);
        var powerVm = new PowerViewModel(settings, history, coordinator);
        var thermalVm = new ThermalFanViewModel();
        var batVm = new BatteryViewModel();
        var hwInfoVm = new HardwareInfoViewModel(coordinator);
        var diagVm = new SensorDiagnosticsViewModel(coordinator, settings, privilege, smart, exporter, accessVm);
        var historyVm = new HistoryGraphsViewModel(history, settings);
        var alertsVm = new AlertsViewModel(history, settings);
        var exportVm = new ExportViewModel(exporter, coordinator, history, settings, privilege);
        var settingsVm = new SettingsViewModel(settings, privilege, theme, loc, accessVm);
        var aboutVm = new AboutViewModel(coordinator, settings, privilege, exporter, loc);

        var cpuBenchVm = new CpuBenchmarkViewModel(supervisor, history, exporter, settings, coordinator, uiState);
        var gpuBenchVm = new GpuBenchmarkViewModel(supervisor, supervisor, history, exporter, settings, coordinator, uiState);
        var memBenchVm = new MemoryBenchmarkViewModel(supervisor, history, exporter, settings, coordinator, uiState);
        var cpuStressVm = new CpuStressViewModel(supervisor, history, exporter, settings, coordinator, uiState);
        var gpuStressVm = new GpuStressViewModel(supervisor, supervisor, history, exporter, settings, coordinator, uiState);
        var ramTestVm = new RamTesterViewModel(supervisor, history, exporter, settings, coordinator, uiState);
        var vramTestVm = new VramTesterViewModel(supervisor, supervisor, history, exporter, settings, coordinator, uiState);
        var throttlingVm = new ThermalThrottlingViewModel(throttlingDetector, exporter, settings, uiState);
        var bottleneckVm = new BottleneckAnalyzerViewModel(bottleneckAnalyzer, exporter, settings, uiState);
        var topologyVm = new HardwareTopologyViewModel(topologyService, exporter, settings, uiState);

        var mainVm = new MainWindowViewModel(
            coordinator, settings, privilege, theme, loc,
            dashVm, ssdVm, hddVm, cpuVm, gpuVm, ramVm, benchVm, powerVm, thermalVm, batVm,
            hwInfoVm, diagVm, historyVm, alertsVm, exportVm, settingsVm, aboutVm, accessVm,
            cpuBenchVm, gpuBenchVm, memBenchVm, cpuStressVm, gpuStressVm, ramTestVm, vramTestVm,
            throttlingVm, bottleneckVm, topologyVm);

        return new TestHarness(monitor, inventory, history, settings, privilege, loc, coordinator, dashVm, benchVm, powerVm, historyVm, alertsVm, settingsVm, diagVm, accessVm, mainVm);
    }

    internal sealed class FakeMonitorService : IHardwareMonitorService
    {
        public bool IsInitialized { get; private set; }
        public HardwareSnapshot SnapshotToReturn { get; set; } = new()
        {
            TimestampUtc = DateTime.UtcNow,
            Cpu = new CpuMetrics { Name = "Simulated CPU", TotalLoadPercent = 14 },
            Ram = new RamMetrics { TotalPhysicalGb = 16, UsedPhysicalGb = 6, UsagePercent = 37.5 }
        };
        public Task InitializeAsync(CancellationToken ct = default) { IsInitialized = true; return Task.CompletedTask; }
        public Task ReinitializeHardwareAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<HardwareSnapshot> CaptureSnapshotAsync(AppSettings s, CancellationToken ct = default) => Task.FromResult(SnapshotToReturn with { TimestampUtc = DateTime.UtcNow });
        public Task RefreshSmartDiagnosticsAsync(AppSettings s, CancellationToken ct = default) => Task.CompletedTask;
        public void ResetStatistics() { }
        public void HandlePowerModeChanged(bool isSuspended) { }
        public void Dispose() { }
    }

    internal sealed class FakeInventoryService : IHardwareInventoryService
    {
        public Task<HardwareInventory> CollectInventoryAsync(CancellationToken ct = default) =>
            Task.FromResult(new HardwareInventory { ComputerName = "SIM-PC", OsName = "Windows 11 Pro" });
    }

    internal sealed class FakeSmartService : ISmartDiagnosticsService
    {
        public SmartCtlProbeDiagnostics LastDiagnostics => new(false, false, null, null, null, 0, 0, false, 0, "Simulated", []);
        public string? ResolveSmartCtlPath(string? configuredPath) => null;
        public Task<IReadOnlyList<StorageDriveInfo>> ProbeDrivesAsync(string? path, bool avoid = true, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<StorageDriveInfo>>([]);
        public Task<SmartCtlDiagnosticTestResult> RunDiagnosticSelfTestAsync(string? path, CancellationToken ct = default) =>
            Task.FromResult(new SmartCtlDiagnosticTestResult(false, null, null, 0, 0, false, "Simulated", ""));
    }

    internal sealed class FakeHistoryRepository : IHistoryRepository
    {
        public string DatabasePath => "memory.db";
        public List<TelemetryHistorySample> Samples { get; } = [];
        public List<AlertEvent> Alerts { get; } = [];
        public List<BenchmarkRunResult> Benchmarks { get; } = [];
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task InsertSampleAsync(TelemetryHistorySample sample, CancellationToken ct = default) { Samples.Add(sample); return Task.CompletedTask; }
        public Task<IReadOnlyList<TelemetryHistorySample>> QuerySamplesAsync(DateTime fromUtc, DateTime toUtc, int maxPoints = 600, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TelemetryHistorySample>>(Samples.ToList());
        public Task<long> InsertAlertEventAsync(AlertEvent ev, CancellationToken ct = default) { Alerts.Add(ev); return Task.FromResult((long)Alerts.Count); }
        public Task<IReadOnlyList<AlertEvent>> GetAlertEventsAsync(int limit = 200, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AlertEvent>>(Alerts.ToList());
        public Task AcknowledgeAlertAsync(long id, CancellationToken ct = default) => Task.CompletedTask;
        public Task AcknowledgeAllAlertsAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task ClearAlertsAsync(CancellationToken ct = default) { Alerts.Clear(); return Task.CompletedTask; }
        public Task InsertBenchmarkResultAsync(BenchmarkRunResult r, CancellationToken ct = default) { Benchmarks.Add(r); return Task.CompletedTask; }
        public Task<IReadOnlyList<BenchmarkRunResult>> GetBenchmarkHistoryAsync(int limit = 50, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<BenchmarkRunResult>>(Benchmarks.ToList());
        public Task PruneOldSamplesAsync(int days, CancellationToken ct = default) => Task.CompletedTask;
        public Task PruneExcessRowsAsync(int maxRows, CancellationToken ct = default) => Task.CompletedTask;
        public Task RecordEnergyDeltaAsync(DateTime ts, double m, double e, double w, double watts, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<DailyEnergySummary>> GetDailyEnergyHistoryAsync(int days = 30, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<DailyEnergySummary>>([]);
        public Task<long> GetDatabaseSizeBytesAsync(CancellationToken ct = default) => Task.FromResult(4096L);
    }

    internal sealed class InMemorySettingsService : ISettingsService
    {
        public AppSettings Current { get; private set; } = new();
        public string SettingsFilePath => "memory-settings.json";
        public event EventHandler<AppSettings>? SettingsChanged;
        public Task<AppSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(Current);
        public Task SaveAsync(AppSettings settings, CancellationToken ct = default)
        {
            Current = settings;
            SettingsChanged?.Invoke(this, settings);
            return Task.CompletedTask;
        }
    }

    internal sealed class StubPrivilegeService : ISystemPrivilegeService
    {
        public bool IsAdmin { get; set; }
        public PawnIoDriverState PawnState { get; set; } = PawnIoDriverState.NotInstalled;
        public bool SimulateOfflineDownload { get; set; }
        public ElevationRelaunchOutcome RelaunchOutcome { get; set; } = ElevationRelaunchOutcome.CancelledOrDenied;
        public int RelaunchCount { get; private set; }

        public EnvironmentDiagnosticStatus GetDiagnosticStatus(AppSettings settings) => new(
            IsAdmin,
            PawnState != PawnIoDriverState.NotInstalled,
            false, null, false, null, "memory.db", "memory.json",
            PawnIoDiagnostics: ProbePawnIoDiagnostics());

        public PawnIoDiagnosticInfo ProbePawnIoDiagnostics() => new(
            PawnState,
            PawnState != PawnIoDriverState.NotInstalled,
            PawnState is PawnIoDriverState.RunningAccessible or PawnIoDriverState.RunningInsufficientPermissions,
            PawnState == PawnIoDriverState.RunningAccessible,
            PawnState == PawnIoDriverState.NotInstalled ? "Not Registered" : "RUNNING",
            PawnState == PawnIoDriverState.NotInstalled ? null : "2.2.0",
            null, null, "Simulated PawnIO", "Simulated");

        public bool TryRelaunchAsAdministrator(string? preserveModuleKey = null) => RelaunchAsAdministrator(preserveModuleKey) == ElevationRelaunchOutcome.LaunchedElevated;
        public ElevationRelaunchOutcome RelaunchAsAdministrator(string? preserveModuleKey = null, string? pendingVerifiedPawnIoPath = null)
        {
            RelaunchCount++;
            return RelaunchOutcome;
        }
        public bool TryOpenOfficialUrl(string url) => true;
        public bool TryOpenMailto(string mailtoUri) => true;
        public bool TryLaunchApprovedInstaller(string installerPath) => false;
        public PawnIoCompatibilityCheck CheckPawnIoPlatformCompatibility() => new(true, "X64", "2.2.0", "Compatible Windows x64 platform.");
        public PawnIoVerificationResult VerifyPawnIoPackage(string installerPath, string? expectedSha256Hex = null) =>
            new(true, installerPath, expectedSha256Hex ?? "ABC", true, "PawnIO", "Verified");
        public Task<PawnIoVerificationResult> DownloadAndVerifyOfficialPawnIoAsync(IProgress<PawnIoSetupProgress>? progress = null, CancellationToken ct = default) =>
            Task.FromResult(SimulateOfflineDownload
                ? new PawnIoVerificationResult(false, null, null, false, null, "Unable to reach GitHub (system appears offline). Continuing gracefully in Standard Mode.")
                : new PawnIoVerificationResult(true, @"C:\Temp\PawnIO_setup.exe", "ABC", true, "PawnIO", "Verified"));
        public Task<PawnIoInstallResult> LaunchVerifiedPawnIoInstallerAsync(string path, bool auto = true, string? sha = null, CancellationToken ct = default) =>
            Task.FromResult(new PawnIoInstallResult(true, false, 0, "Installed"));
        public Task<PawnIoDiagnosticInfo> WaitForPawnIoAccessibleAsync(bool req, TimeSpan timeout, CancellationToken ct = default) =>
            Task.FromResult(ProbePawnIoDiagnostics());
    }
}
