using Microsoft.Win32;
using SystemPulsePro.App.Services;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Localization;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;
using SystemPulsePro.Infrastructure.Persistence;
using SystemPulsePro.Infrastructure.System;
using Xunit;

namespace SystemPulsePro.Tests;

public sealed class V123NativeSystemTrayTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"sp_v123_tray_{Guid.NewGuid():N}");

    public V123NativeSystemTrayTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void CloseToTray_HidesWindowOnClose_ShowsOneTimeNoticeOnlyOnce_AndPreservesTaskbarMinimizeByDefault()
    {
        // First close with CloseToSystemTray=true shows one-time notification
        var first = TrayClosePolicyEvaluator.EvaluateWindowClose(new TrayCloseContext(
            CloseToSystemTray: true,
            IsExplicitExitRequested: false,
            IsSystemSessionEnding: false,
            IsUpdateOrInstallerExit: false,
            IsAutomatedRun: false,
            IsActiveDiagnosticRunning: false,
            ShowBackgroundNotifications: true,
            HasShownBackgroundTrayNotice: false));
        Assert.Equal(TrayWindowAction.HideToTray, first.Action);
        Assert.True(first.ShouldShowOneTimeBackgroundNotice);
        Assert.False(first.ShouldShowActiveWorkloadNotice);

        // Second close (after notice already shown) hides silently without repeating balloon
        var repeated = TrayClosePolicyEvaluator.EvaluateWindowClose(new TrayCloseContext(
            CloseToSystemTray: true,
            IsExplicitExitRequested: false,
            IsSystemSessionEnding: false,
            IsUpdateOrInstallerExit: false,
            IsAutomatedRun: false,
            IsActiveDiagnosticRunning: false,
            ShowBackgroundNotifications: true,
            HasShownBackgroundTrayNotice: true));
        Assert.Equal(TrayWindowAction.HideToTray, repeated.Action);
        Assert.False(repeated.ShouldShowOneTimeBackgroundNotice);

        // Normal Minimize stays on taskbar by default; hides to tray only when opted in
        Assert.Equal(TrayWindowAction.KeepInTaskbar, TrayClosePolicyEvaluator.EvaluateWindowMinimize(minimizeToSystemTray: false, isAutomatedRun: false));
        Assert.Equal(TrayWindowAction.HideToTray, TrayClosePolicyEvaluator.EvaluateWindowMinimize(minimizeToSystemTray: true, isAutomatedRun: false));
    }

    [Theory]
    [InlineData(true, false, false, false)]  // Explicit Exit
    [InlineData(false, true, false, false)]  // Windows Shutdown / Restart / Logoff
    [InlineData(false, false, true, false)]  // Installer / Updater Shutdown
    [InlineData(false, false, false, true)]  // Automated CLI Run
    public void SafeExit_NeverInterceptsExplicitExitOsShutdownUpdatesOrAutomatedRuns(
        bool explicitExit, bool sessionEnding, bool updateExit, bool automatedRun)
    {
        var decision = TrayClosePolicyEvaluator.EvaluateWindowClose(new TrayCloseContext(
            CloseToSystemTray: true,
            IsExplicitExitRequested: explicitExit,
            IsSystemSessionEnding: sessionEnding,
            IsUpdateOrInstallerExit: updateExit,
            IsAutomatedRun: automatedRun,
            IsActiveDiagnosticRunning: true,
            ShowBackgroundNotifications: true,
            HasShownBackgroundTrayNotice: false));

        Assert.Equal(TrayWindowAction.AllowRealClose, decision.Action);
        Assert.False(decision.ShouldShowOneTimeBackgroundNotice);
        Assert.False(decision.ShouldShowActiveWorkloadNotice);
    }

    [Fact]
    public void ActiveDiagnosticWorkload_ShowsWarningOnHide_AndNeverReducesSafetyPollingFrequency()
    {
        var hideDuringStress = TrayClosePolicyEvaluator.EvaluateWindowClose(new TrayCloseContext(
            CloseToSystemTray: true,
            IsExplicitExitRequested: false,
            IsSystemSessionEnding: false,
            IsUpdateOrInstallerExit: false,
            IsAutomatedRun: false,
            IsActiveDiagnosticRunning: true,
            ShowBackgroundNotifications: true,
            HasShownBackgroundTrayNotice: true));

        Assert.Equal(TrayWindowAction.HideToTray, hideDuringStress.Action);
        Assert.True(hideDuringStress.ShouldShowActiveWorkloadNotice);

        // Passive hidden mode uses slower background interval (10000 ms)
        int passiveBg = TrayClosePolicyEvaluator.ResolveEffectivePollingIntervalMs(
            foregroundIntervalMs: 2000, backgroundIntervalMs: 10000, isHiddenInTray: true, isActiveDiagnosticRunning: false);
        Assert.Equal(10000, passiveBg);

        // Active diagnostic workload MUST NOT slow down safety monitoring even while hidden in tray
        int activeBg = TrayClosePolicyEvaluator.ResolveEffectivePollingIntervalMs(
            foregroundIntervalMs: 2000, backgroundIntervalMs: 15000, isHiddenInTray: true, isActiveDiagnosticRunning: true);
        Assert.True(activeBg <= 2000, $"Expected <= 2000ms safety polling during active workload, got {activeBg}ms");
    }

    [Fact]
    public void LiveTrayTooltip_UsesRealTelemetryOnly_ShowsNAForMissingSensors_AndRespectsWin32127CharLimit()
    {
        var partialSnap = new HardwareSnapshot
        {
            ActiveAccessMode = HardwareAccessMode.Standard,
            Cpu = new CpuMetrics { Name = "Test CPU", TotalLoadPercent = 18.4, PackageTemperatureC = null },
            Gpus = [new GpuMetrics { Name = "Test GPU", CoreLoadPercent = 7.0, TemperatureC = 34.0 }],
            Ram = new RamMetrics { TotalPhysicalGb = 32.0, UsedPhysicalGb = 12.8, UsagePercent = 40.0 },
            StorageDrives =
            [
                new StorageDriveInfo { Model = "NVMe", HealthState = HealthState.Healthy },
                new StorageDriveInfo { Model = "HDD", HealthState = HealthState.Critical }
            ]
        };

        string tip = SystemTrayTooltipFormatter.FormatLiveTooltip(partialSnap, TemperatureUnit.Celsius, isMonitoringPaused: false, isWorkloadActive: false);
        Assert.True(tip.Length <= SystemTrayTooltipFormatter.MaxWin32TooltipLength, $"Tooltip exceeded 127 chars ({tip.Length})");
        Assert.Contains("CPU N/A 18%", tip, StringComparison.Ordinal);
        Assert.Contains("GPU 34°C 7%", tip, StringComparison.Ordinal);
        Assert.Contains("RAM 40%", tip, StringComparison.Ordinal);
        Assert.Contains("1 Critical/2", tip, StringComparison.Ordinal);

        string overview = SystemTrayTooltipFormatter.FormatQuickHardwareOverview(partialSnap, TemperatureUnit.Celsius, isMonitoringPaused: true, isWorkloadActive: true, activeWorkloadName: "CpuStressTest");
        Assert.Contains("Standard Mode (Monitoring Paused)", overview, StringComparison.Ordinal);
        Assert.Contains("Active Diagnostic: CpuStressTest", overview, StringComparison.Ordinal);
        Assert.Contains("Temp: N/A", overview, StringComparison.Ordinal);
    }

    [Fact]
    public void SecondInstanceActivation_SignalsExistingListenerPromptly()
    {
        string uniqueEvent = $@"Local\SystemPulsePro_TestActivate_{Guid.NewGuid():N}";
        using var signaled = new ManualResetEventSlim(false);
        using var listener = new SingleInstanceActivationService(uniqueEvent);
        listener.StartListening(() => signaled.Set());

        Assert.True(SingleInstanceActivationService.SignalExistingInstance(uniqueEvent));
        Assert.True(signaled.Wait(TimeSpan.FromSeconds(2)), "Existing instance listener did not wake up on second-instance signal.");
    }

    [Fact]
    public void WindowsStartupRegistration_OptInStandardModeAndCleanRemoval_InIsolatedRegistryStore()
    {
        var store = new InMemoryStartupRegistryStore();
        var svc = new WindowsStartupRegistrationService(WindowsStartupRegistrationService.DefaultRunSubKeyPath, "SystemPulsePro", store);
        Assert.False(svc.IsRegistered());

        string fakeExe = @"C:\Program Files\SystemPulsePro\SystemPulsePro.exe";
        Assert.True(svc.ApplyStartupPreference(enabled: true, startMinimizedToTray: true, executablePathOverride: fakeExe));
        Assert.True(svc.IsRegistered());
        Assert.Equal($"\"{fakeExe}\" --minimized-to-tray", svc.GetRegisteredCommand());

        Assert.True(svc.ApplyStartupPreference(enabled: true, startMinimizedToTray: false, executablePathOverride: fakeExe));
        Assert.Equal($"\"{fakeExe}\"", svc.GetRegisteredCommand());

        Assert.True(svc.ApplyStartupPreference(enabled: false, startMinimizedToTray: false, executablePathOverride: fakeExe));
        Assert.False(svc.IsRegistered());
    }

    private sealed class InMemoryStartupRegistryStore : IStartupRegistryStore
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
        public string? GetValue(string subKeyPath, string valueName) => _values.TryGetValue($"{subKeyPath}\\{valueName}", out var v) ? v : null;
        public void SetValue(string subKeyPath, string valueName, string value) => _values[$"{subKeyPath}\\{valueName}"] = value;
        public void DeleteValue(string subKeyPath, string valueName) => _values.Remove($"{subKeyPath}\\{valueName}");
    }

    [Fact]
    public async Task SystemTraySettings_PersistAtomicallyAcrossRestartsAndClampIntervals()
    {
        string path = Path.Combine(_tempDir, "tray-settings.json");
        var svc = new JsonSettingsService(path);
        var s = new AppSettings
        {
            CloseToSystemTray = true,
            MinimizeToSystemTray = true,
            StartWithWindows = false,
            StartMinimizedToTray = true,
            ShowBackgroundNotifications = false,
            HasShownBackgroundTrayNotice = true,
            BackgroundRefreshIntervalMs = 999999, // must clamp to 60000
            TrayIconDisplayMode = TrayIconDisplayMode.CpuTemperature,
            RestorePreviousPageOnStartup = true,
            LastSelectedModuleKey = "gpu"
        };
        await svc.SaveAsync(s);

        var reloaded = await new JsonSettingsService(path).LoadAsync();
        Assert.True(reloaded.CloseToSystemTray);
        Assert.True(reloaded.MinimizeToSystemTray);
        Assert.False(reloaded.StartWithWindows);
        Assert.True(reloaded.StartMinimizedToTray);
        Assert.False(reloaded.ShowBackgroundNotifications);
        Assert.True(reloaded.HasShownBackgroundTrayNotice);
        Assert.Equal(60000, reloaded.BackgroundRefreshIntervalMs);
        Assert.Equal(TrayIconDisplayMode.CpuTemperature, reloaded.TrayIconDisplayMode);
        Assert.True(reloaded.RestorePreviousPageOnStartup);
        Assert.Equal("gpu", reloaded.LastSelectedModuleKey);
    }

    [Fact]
    public void TrayIconBadge_ReturnsNullForUnavailableSensors_NeverFabricatesZero()
    {
        var snap = new HardwareSnapshot
        {
            Cpu = new CpuMetrics { PackageTemperatureC = null, TotalLoadPercent = 42.3 },
            Gpus = [new GpuMetrics { TemperatureC = 64.6 }],
            Ram = new RamMetrics { TotalPhysicalGb = 32, UsedPhysicalGb = 16, UsagePercent = 50.0 }
        };

        var cpuTemp = SystemTrayTooltipFormatter.ResolveTrayIconBadge(snap, TrayIconDisplayMode.CpuTemperature);
        Assert.Null(cpuTemp.Text); // Unavailable sensor -> falls back to app logo, NEVER "0"

        var gpuTemp = SystemTrayTooltipFormatter.ResolveTrayIconBadge(snap, TrayIconDisplayMode.GpuTemperature);
        Assert.Equal("65", gpuTemp.Text);

        var cpuLoad = SystemTrayTooltipFormatter.ResolveTrayIconBadge(snap, TrayIconDisplayMode.CpuUtilization);
        Assert.Equal("42", cpuLoad.Text);

        var ramUse = SystemTrayTooltipFormatter.ResolveTrayIconBadge(snap, TrayIconDisplayMode.RamUtilization);
        Assert.Equal("50", ramUse.Text);

        var logo = SystemTrayTooltipFormatter.ResolveTrayIconBadge(snap, TrayIconDisplayMode.AppLogo);
        Assert.Null(logo.Text);
    }

    [Fact]
    public void SystemTrayLocalization_EnAndBnKeysHaveCompleteParity()
    {
        var en = LocalizationCatalog.GetStrings("en");
        var bn = LocalizationCatalog.GetStrings("bn");
        string[] requiredKeys =
        [
            "Tray.Menu.Open",
            "Tray.Menu.QuickOverview",
            "Tray.Menu.PauseMonitoring",
            "Tray.Menu.ResumeMonitoring",
            "Tray.Menu.DisableNotifications",
            "Tray.Menu.EnableNotifications",
            "Tray.Menu.Settings",
            "Tray.Menu.EmergencyStop",
            "Tray.Menu.Exit",
            "Tray.Notice.Title",
            "Tray.Notice.Body",
            "Tray.Notice.WorkloadTitle",
            "Tray.Notice.WorkloadBody",
            "Settings.Tray.SectionTitle",
            "Settings.Tray.CloseToTray",
            "Settings.Tray.MinimizeToTray",
            "Settings.Tray.StartWithWindows",
            "Settings.Tray.StartMinimized",
            "Settings.Tray.ShowNotifications",
            "Settings.Tray.BackgroundInterval",
            "Settings.Tray.RestorePreviousPage"
        ];

        foreach (var k in requiredKeys)
        {
            Assert.True(en.ContainsKey(k) && !string.IsNullOrWhiteSpace(en[k]), $"Missing EN key: {k}");
            Assert.True(bn.ContainsKey(k) && !string.IsNullOrWhiteSpace(bn[k]), $"Missing BN key: {k}");
        }
    }

    [Fact]
    public void NativeSystemTrayService_InitializeExplorerRestartAndDispose_DoNotThrowOrLeakIcon()
    {
        Exception? staException = null;
        var thread = new Thread(() =>
        {
            try
            {
                var loc = new LocalizationService();
                using var tray = new NativeSystemTrayService(loc);
                tray.Initialize();
                tray.UpdateTooltip("SystemPulse Pro\nCPU 45°C 12% | GPU 38°C 4%\nRAM 32% | Disk: 2 OK");
                tray.HandleExplorerRestart();
                tray.Dispose();
                Assert.False(tray.IsIconRegistered);
            }
            catch (Exception ex)
            {
                staException = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
        Assert.Null(staException);
    }
}
