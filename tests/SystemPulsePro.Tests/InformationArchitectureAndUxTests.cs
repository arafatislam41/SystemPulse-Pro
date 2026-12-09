using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SystemPulsePro.App.Controls;
using SystemPulsePro.App.Services;
using SystemPulsePro.App.ViewModels;
using SystemPulsePro.App.Views;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Localization;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Infrastructure.Persistence;
using Xunit;

namespace SystemPulsePro.Tests;

/// <summary>
/// Regression tests for the Unified 3-Level Information Architecture &amp; Progressive Disclosure UX:
/// exact IEC (GiB/TiB) vs SI (GB/TB) unit handling, privacy-aware serial masking, tab/expander
/// persistence across reloads, searchable/sortable/copyable tables, individual benchmark workloads,
/// and live WPF STA interaction verification.
/// </summary>
public sealed class InformationArchitectureAndUxTests
{
    [Fact]
    public void MetricFormatter_HandlesExactIecBinaryVsSiDecimalUnitsAndPrivacySerialMasking()
    {
        // 512 GB NVMe (exact physical bytes)
        const long nvme512 = 512_110_190_592L;
        Assert.Equal("476.94 GiB", MetricFormatter.FormatBinaryBytes(nvme512));
        Assert.Equal("512.11 GB", MetricFormatter.FormatDecimalBytes(nvme512));
        Assert.Equal("476.94 GiB (512.11 GB)", MetricFormatter.FormatCapacityDual(nvme512, StorageUnitStandard.BinaryIec));
        Assert.Equal("512.11 GB (476.94 GiB)", MetricFormatter.FormatCapacityDual(nvme512, StorageUnitStandard.DecimalSi));

        // 1 TB HDD (exact physical bytes)
        const long hdd1tb = 1_000_204_886_016L;
        Assert.Equal("931.51 GiB", MetricFormatter.FormatBinaryBytes(hdd1tb));
        Assert.Equal("1.00 TB", MetricFormatter.FormatDecimalBytes(hdd1tb));

        // Cumulative host writes (> 1 TiB): never conflates base-1024 TiB with base-1000 TB
        const long written = 34_789_000_000_000L; // ~31.64 TiB / 34.79 TB
        string volIec = MetricFormatter.FormatDataVolume(written, StorageUnitStandard.BinaryIec);
        string volSi = MetricFormatter.FormatDataVolume(written, StorageUnitStandard.DecimalSi);
        Assert.Contains("31.64 TiB", volIec);
        Assert.Contains("34.79 TB", volIec);
        Assert.StartsWith("34.79 TB", volSi);

        // Privacy-aware serial masking (synthetic dummy serials only)
        Assert.Equal("SYNT••••3456", MetricFormatter.MaskSerialNumber("SYNTHSN0123456", mask: true));
        Assert.Equal("SI••••01", MetricFormatter.MaskSerialNumber("SIMHDD01", mask: true));
        Assert.Equal("SYNTHSN0123456", MetricFormatter.MaskSerialNumber("SYNTHSN0123456", mask: false));
        Assert.Equal("N/A", MetricFormatter.MaskSerialNumber("N/A", mask: true));
        Assert.Equal("N/A", MetricFormatter.MaskSerialNumber(null, mask: true));
    }

    [Fact]
    public async Task UiStateService_PersistsSelectedTabsExpandedSectionsAndPreferencesAcrossReload()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SysPulseUiState_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string settingsPath = Path.Combine(tempDir, "settings.json");

        try
        {
            var svc1 = new JsonSettingsService(settingsPath);
            await svc1.LoadAsync();
            var ui1 = new UiStateService(svc1);

            var harness = V113AuditAndUiTests.CreateTestHarness();
            var benchSvc = new SystemPulsePro.Infrastructure.Diagnostics.DiskSpdBenchmarkService();
            var themeSvc = new ThemeService();
            var ssdVm = new SsdNvmeViewModel(harness.Coordinator, ui1);
            var cpuVm = new CpuViewModel(ui1);
            var benchVm = new BenchmarkViewModel(benchSvc, harness.History, svc1, harness.Coordinator, harness.Localization, ui1);
            var settingsVm = new SettingsViewModel(svc1, harness.Privilege, themeSvc, harness.Localization, harness.AccessVm, ui1);

            // Default collapsed state for advanced sections
            Assert.False(benchVm.IsAdvancedExpanded);
            Assert.False(settingsVm.IsAdvancedTelemetryExpanded);
            Assert.False(settingsVm.IsToolsDiagnosticsExpanded);

            // Mutate tabs, expanders, storage unit standard, and serial masking
            ssdVm.SelectedTabIndex = 2; // SMART & Technical
            cpuVm.SelectedTabIndex = 1; // Per-Core Telemetry
            benchVm.IsAdvancedExpanded = true;
            settingsVm.IsAdvancedTelemetryExpanded = true;
            settingsVm.StorageUnitStandard = StorageUnitStandard.DecimalSi;
            settingsVm.MaskSerialNumbersInUi = false;
            await settingsVm.SaveSettingsCommand.ExecuteAsync(null);
            await Task.Delay(350); // Allow debounced UI state save to flush

            // Reload fresh settings service + fresh UiStateService + fresh ViewModels
            var svc2 = new JsonSettingsService(settingsPath);
            await svc2.LoadAsync();
            var ui2 = new UiStateService(svc2);

            var ssdVmReloaded = new SsdNvmeViewModel(harness.Coordinator, ui2);
            var cpuVmReloaded = new CpuViewModel(ui2);
            var benchVmReloaded = new BenchmarkViewModel(benchSvc, harness.History, svc2, harness.Coordinator, harness.Localization, ui2);
            var settingsVmReloaded = new SettingsViewModel(svc2, harness.Privilege, themeSvc, harness.Localization, harness.AccessVm, ui2);
            await settingsVmReloaded.OnActivatedAsync();

            Assert.Equal(2, ssdVmReloaded.SelectedTabIndex);
            Assert.Equal(1, cpuVmReloaded.SelectedTabIndex);
            Assert.True(benchVmReloaded.IsAdvancedExpanded);
            Assert.True(settingsVmReloaded.IsAdvancedTelemetryExpanded);
            Assert.False(settingsVmReloaded.IsToolsDiagnosticsExpanded);
            Assert.Equal(StorageUnitStandard.DecimalSi, settingsVmReloaded.StorageUnitStandard);
            Assert.False(settingsVmReloaded.MaskSerialNumbersInUi);
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void StorageAndHardwareViewModels_FilterTablesMaskSerialsAndKeepWarningsVisible()
    {
        var harness = V113AuditAndUiTests.CreateTestHarness();
        var ui = new UiStateService(harness.Settings);
        var hddVm = new HddSmartViewModel(harness.Coordinator, ui);

        var warningDrive = new StorageDriveInfo
        {
            DiskIndex = 0,
            DeviceId = "PHYSICALDRIVE0",
            Model = "SIM-HDD-1TB",
            SerialNumber = "SIMHDD01",
            MediaKind = StorageMediaKind.Hdd,
            CapacityBytes = 1_000_204_886_016L,
            HealthState = HealthState.Critical,
            CrystalHealthStatus = CrystalDiskHealthStatus.Caution,
            CrystalHealthLabel = "Caution",
            ReallocatedSectors = 8,
            MediaErrors = 63,
            SmartWarnings = ["CRITICAL: 63 unrecovered media / data integrity error(s).", "WARNING: 8 reallocated sector(s)."],
            SmartAttributes =
            [
                new(0x05, "Reallocated_Sector_Ct", 100, 100, 10, 8, "8", HealthState.Warning),
                new(0xC2, "Temperature_Celsius", 32, 48, 0, 32, "32", HealthState.Healthy),
                new(0xBB, "Reported_Uncorrect", 37, 37, 0, 63, "63", HealthState.Critical)
            ]
        };

        var snap = new HardwareSnapshot { StorageDrives = [warningDrive] };
        hddVm.ApplySnapshot(snap, harness.Coordinator.LiveBuffer, harness.Settings.Current);

        Assert.NotNull(hddVm.SelectedDrive);
        // Privacy masked by default
        Assert.Equal("SI••••01", hddVm.SelectedDrive!.SerialDisplay);
        Assert.DoesNotContain("SIMHDD01", hddVm.SelectedDrive.SerialDisplay);
        // Critical warnings stay exposed at Level 1
        Assert.True(hddVm.SelectedDrive.HasSmartWarnings);
        Assert.Equal(2, hddVm.SelectedSmartWarnings.Count);
        // Level 2 Key-Value specifications populated
        Assert.True(hddVm.SelectedSpecifications.Count >= 14);
        Assert.Contains(hddVm.SelectedSpecifications, r => r.Property == "Physical Capacity" && r.Value.Contains("931.51 GiB"));

        // SMART search filters Level 3 attributes live
        Assert.Equal(3, hddVm.SelectedSmartAttributes.Count);
        hddVm.SmartSearchQuery = "Reallocated";
        Assert.Single(hddVm.SelectedSmartAttributes);
        Assert.Equal(0x05, hddVm.SelectedSmartAttributes[0].Id);
        hddVm.SmartSearchQuery = string.Empty;
        Assert.Equal(3, hddVm.SelectedSmartAttributes.Count);

        // Hardware Info category filter + serial privacy masking
        var hwVm = new HardwareInfoViewModel(harness.Coordinator, ui);
        hwVm.LoadInventory(new HardwareInventory
        {
            AllEntries =
            [
                new("Motherboard", "Serial Number", "MB9988776655"),
                new("Processor", "Name", "AMD Ryzen 5 5600"),
                new("Memory", "Speed", "3200 MHz")
            ]
        });
        Assert.Equal(3, hwVm.FilteredEntries.Count);
        Assert.Contains(hwVm.FilteredEntries, e => e.Property == "Serial Number" && e.Value == "MB99••••6655");
        hwVm.SelectedCategory = "Processor";
        Assert.Single(hwVm.FilteredEntries);
        Assert.Equal("AMD Ryzen 5 5600", hwVm.FilteredEntries[0].Value);
    }

    [Fact]
    public void BenchmarkMethodology_SupportsIndividualWorkloadsQueueDepthThreadsAndReadOnlyGuard()
    {
        // Individual SEQ1M workload with custom Q16T2
        var seqSingle = CrystalDiskMarkMethodology.BuildWorkloadPlan(new BenchmarkRequest
        {
            WorkloadScope = BenchmarkWorkloadScope.Seq1MOnly,
            CustomQueueDepth = 16,
            CustomThreads = 2,
            ReadOnlyMode = false
        }, durationSec: 5);
        Assert.Equal(2, seqSingle.Count);
        Assert.Equal(("SEQ1M Q16T2 Read", 1024, 16, 2, false, false),
            (seqSingle[0].Name, seqSingle[0].BlockSizeKb, seqSingle[0].QueueDepth, seqSingle[0].Threads, seqSingle[0].IsRandom, seqSingle[0].IsWrite));
        Assert.Equal(("SEQ1M Q16T2 Write", 1024, 16, 2, false, true),
            (seqSingle[1].Name, seqSingle[1].BlockSizeKb, seqSingle[1].QueueDepth, seqSingle[1].Threads, seqSingle[1].IsRandom, seqSingle[1].IsWrite));

        // Custom single workload in Read-Only mode MUST NEVER emit a Write phase
        var customRo = CrystalDiskMarkMethodology.BuildWorkloadPlan(new BenchmarkRequest
        {
            WorkloadScope = BenchmarkWorkloadScope.CustomSingle,
            CustomBlockSizeKb = 64,
            CustomQueueDepth = 32,
            CustomThreads = 4,
            CustomIsRandom = true,
            ReadOnlyMode = true
        }, durationSec: 5);
        Assert.Single(customRo);
        Assert.Equal(("RND64K Q32T4 Read", 64, 32, 4, true, false),
            (customRo[0].Name, customRo[0].BlockSizeKb, customRo[0].QueueDepth, customRo[0].Threads, customRo[0].IsRandom, customRo[0].IsWrite));
    }

    [Fact]
    public void LocalizationCatalog_ProgressiveDisclosureKeysHaveCompleteEnglishAndBengaliParity()
    {
        string[] requiredKeys =
        [
            "Ui.Tab.Overview", "Ui.Tab.Details", "Ui.Tab.Partitions", "Ui.Tab.SmartTechnical",
            "Ui.Tab.PerCore", "Ui.Tab.RawSensors", "Ui.Tab.Temperatures", "Ui.Tab.CoolingFans",
            "Ui.Tab.VoltageRails", "Ui.Tab.EnergyOverview", "Ui.Tab.PowerRails", "Ui.Tab.DailyEnergy",
            "Ui.Tab.AgeHistory", "Ui.Tab.WmiInventory", "Ui.Tab.SensorMatrix", "Ui.Tab.DriversTools",
            "Ui.Tab.PhaseBreakdown", "Ui.Tab.BenchmarkHistory", "Ui.Tab.AlertEvents", "Ui.Tab.AlertRules",
            "Ui.Tab.CompatProfile", "Ui.Tab.OsMatrix", "Ui.Tab.ThirdParty", "Ui.Btn.CopyTable",
            "Ui.Btn.RevealSerial", "Ui.Btn.HideSerial", "Ui.Btn.CopySerial",
            "Ui.Expander.AdvancedBenchmark", "Ui.Expander.AdvancedSettings", "Ui.Expander.ToolsDiagnostics",
            "Settings.StorageUnitsLabel", "Settings.MaskSerialsCheck"
        ];

        var en = LocalizationCatalog.GetStrings("en");
        var bn = LocalizationCatalog.GetStrings("bn");
        foreach (var k in requiredKeys)
        {
            Assert.True(en.ContainsKey(k) && !string.IsNullOrWhiteSpace(en[k]), $"Missing EN key: {k}");
            Assert.True(bn.ContainsKey(k) && !string.IsNullOrWhiteSpace(bn[k]), $"Missing BN key: {k}");
        }
    }

    [Fact]
    public void WpfUiInteraction_ProgressiveDisclosureTabsExpandersAndCopyableGridsWorkAtRuntime()
    {
        V113AuditAndUiTests.RunOnWpfSta(() =>
        {
            var harness = V113AuditAndUiTests.CreateTestHarness();
            harness.Localization.ApplyLanguage("en");

            // 1. BenchmarkView: Advanced Expander collapsed by default, toggles cleanly, TabControl switches tabs
            var benchView = new BenchmarkView { DataContext = harness.BenchmarkVm };
            benchView.Measure(new Size(1200, 800));
            benchView.Arrange(new Rect(0, 0, 1200, 800));
            benchView.UpdateLayout();

            var expander = FindVisualChild<Expander>(benchView);
            Assert.NotNull(expander);
            Assert.False(expander!.IsExpanded);
            expander.IsExpanded = true;
            Assert.True(harness.BenchmarkVm.IsAdvancedExpanded);

            var benchTabs = FindVisualChild<TabControl>(benchView);
            Assert.NotNull(benchTabs);
            Assert.Equal(2, benchTabs!.Items.Count);
            benchTabs.SelectedIndex = 1;
            Assert.Equal(1, harness.BenchmarkVm.SelectedTabIndex);

            // 2. SsdNvmeView: TabControl has 3 levels (Specifications, Partitions, SMART) and DataGrid supports sort + context menu
            var ssdView = new SsdNvmeView { DataContext = harness.MainVm.AllLeafPages.First(p => p.Key == "ssd").Target };
            ssdView.Measure(new Size(1200, 800));
            ssdView.Arrange(new Rect(0, 0, 1200, 800));
            ssdView.UpdateLayout();

            var ssdTabs = FindVisualChild<TabControl>(ssdView);
            Assert.NotNull(ssdTabs);
            Assert.Equal(3, ssdTabs!.Items.Count);

            var grids = FindVisualChildren<DataGrid>(ssdView);
            Assert.NotEmpty(grids);
            foreach (var g in grids)
            {
                Assert.True(g.CanUserSortColumns);
                Assert.NotNull(g.ContextMenu);
                Assert.True(g.ContextMenu!.Items.Count >= 3);
            }

            // 3. SettingsView: Both advanced expanders start collapsed by default
            var settingsView = new SettingsView { DataContext = harness.SettingsVm };
            settingsView.Measure(new Size(1200, 800));
            settingsView.Arrange(new Rect(0, 0, 1200, 800));
            settingsView.UpdateLayout();

            var settingsExpanders = FindVisualChildren<Expander>(settingsView);
            Assert.Equal(2, settingsExpanders.Count);
            Assert.All(settingsExpanders, ex => Assert.False(ex.IsExpanded));
        });
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject =>
        FindVisualChildren<T>(root).FirstOrDefault();

    private static List<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        var results = new List<T>();
        void Walk(DependencyObject current)
        {
            int count = VisualTreeHelper.GetChildrenCount(current);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(current, i);
                if (child is T match)
                    results.Add(match);
                Walk(child);
            }
        }
        Walk(root);
        return results;
    }
}
