using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using SystemPulsePro.App.Services;
using SystemPulsePro.App.ViewModels;
using SystemPulsePro.App.ViewModels.Suite;
using SystemPulsePro.App.Views;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Security;
using SystemPulsePro.Core.Services;
using SystemPulsePro.Infrastructure.System;
using SystemPulsePro.Infrastructure;

namespace SystemPulsePro.App;

public partial class App : Application
{
    private ServiceProvider? _serviceProvider;
    private Mutex? _singleInstanceMutex;
    private bool _isExplicitExitRequested;
    private bool _isSystemSessionEnding;
    private bool _isUpdateOrInstallerExit;
    private WindowState _stateBeforeHideToTray = WindowState.Normal;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        bool isSelfCheck = e.Args.Any(a => a.Equals("--self-check", StringComparison.OrdinalIgnoreCase));
        bool simulatePawnIoMissing = e.Args.Any(a => a.Equals("--simulate-pawnio-missing", StringComparison.OrdinalIgnoreCase));
        string? screenshotDir = ParseArgValue(e.Args, "--capture-screenshots");
        string? soakPollsStr = ParseArgValue(e.Args, "--soak-polls");
        int soakPolls = int.TryParse(soakPollsStr, out int parsedSoak) ? Math.Clamp(parsedSoak, 0, 120) : 0;
        string? passiveSoakMinStr = ParseArgValue(e.Args, "--passive-soak-minutes");
        int passiveSoakMinutes = int.TryParse(passiveSoakMinStr, out int parsedPassiveMin) ? Math.Clamp(parsedPassiveMin, 0, 120) : 0;
        string? passiveSoakOut = ParseArgValue(e.Args, "--passive-soak-out");
        string? initialPageKey = ParseArgValue(e.Args, "--page");
        string? waitPidStr = ParseArgValue(e.Args, "--wait-for-pid");
        string? pendingPawnIoPath = ParseArgValue(e.Args, "--install-pawnio");
        bool startMinimizedToTrayArg = e.Args.Any(a => a.Equals("--minimized-to-tray", StringComparison.OrdinalIgnoreCase));
        bool isAutomatedRun = isSelfCheck || !string.IsNullOrWhiteSpace(screenshotDir) || soakPolls > 0 || passiveSoakMinutes > 0;

        // Wait gracefully for exiting parent instance during elevated restart handoff
        if (int.TryParse(waitPidStr, out int parentPid) && parentPid > 0)
        {
            await WaitForProcessExitAsync(parentPid, TimeSpan.FromSeconds(6));
        }

        // Prevent duplicate interactive instances (skip lock only for automated --self-check validation runs)
        if (!isAutomatedRun)
        {
            bool createdNew = false;
            try
            {
                _singleInstanceMutex = new Mutex(initiallyOwned: true, @"Local\SystemPulsePro_SingleInstance_v1", out createdNew);
                if (!createdNew)
                {
                    // Retry briefly in case a restart handoff is still shutting down
                    try { createdNew = _singleInstanceMutex.WaitOne(TimeSpan.FromSeconds(3)); }
                    catch (AbandonedMutexException) { createdNew = true; }
                }
            }
            catch
            {
                createdNew = true;
            }

            if (!createdNew)
            {
                // Signal the running instance to restore and activate its window (even if hidden in the system tray)
                if (!SingleInstanceActivationService.SignalExistingInstance())
                {
                    MessageBox.Show(
                        "SystemPulse Pro is already running in the background.\n\nDouble-click the SystemPulse Pro icon in the system tray to restore it.",
                        "SystemPulse Pro",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                Shutdown(0);
                return;
            }
        }

        var errors = new List<string>();

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var errText = $"[AppDomainUnhandled] {args.ExceptionObject}";
            errors.Add(errText);
            TryWriteErrorLog(errText);
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            var errText = $"[UnobservedTask] {args.Exception}";
            errors.Add(errText);
            TryWriteErrorLog(errText);
            args.SetObserved();
        };

        DispatcherUnhandledException += (_, args) =>
        {
            var errText = args.Exception.ToString();
            errors.Add(errText);
            TryWriteErrorLog(errText);

            if (!isAutomatedRun)
            {
                try
                {
                    var dlg = new SanitizedErrorDialogWindow("A runtime error occurred while running SystemPulse Pro.", args.Exception);
                    dlg.ShowDialog();
                }
                catch
                {
                    var (summary, _) = SensitiveTextSanitizer.FormatException(args.Exception);
                    MessageBox.Show(summary, "SystemPulse Pro", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            args.Handled = true;
        };

        try
        {
            var services = new ServiceCollection();
            services.AddSystemPulseInfrastructure();

            services.AddSingleton<ThemeService>();
            services.AddSingleton<LocalizationService>();
            services.AddSingleton<UiStateService>();
            services.AddSingleton<WindowPlacementService>();
            services.AddSingleton<WindowsStartupRegistrationService>();
            services.AddSingleton<NativeSystemTrayService>();
            services.AddSingleton<SingleInstanceActivationService>();
            services.AddSingleton<TelemetryCoordinator>();
            services.AddSingleton<SoftwareUpdateViewModel>(sp => new SoftwareUpdateViewModel(
                sp.GetRequiredService<IApplicationUpdateService>(),
                sp.GetRequiredService<ISettingsService>(),
                sp.GetRequiredService<LocalizationService>(),
                prepareAppShutdownAsync: async () =>
                {
                    _isUpdateOrInstallerExit = true;
                    try
                    {
                        sp.GetRequiredService<NativeSystemTrayService>().Dispose();
                        await sp.GetRequiredService<WindowPlacementService>().FlushPlacementAsync();
                        sp.GetRequiredService<ISafetySupervisor>().RequestEmergencyStop("Stopping active diagnostic for verified software update.", immediateKill: true);
                        sp.GetRequiredService<TelemetryCoordinator>().Dispose();
                    }
                    catch { }
                    await Task.Delay(150);
                },
                requestAppShutdown: () => Dispatcher.BeginInvoke(() => Shutdown(0))));

            // 17 Core Module ViewModels + Shell ViewModel
            services.AddSingleton<DashboardViewModel>();
            services.AddSingleton<SsdNvmeViewModel>();
            services.AddSingleton<HddSmartViewModel>();
            services.AddSingleton<CpuViewModel>();
            services.AddSingleton<GpuViewModel>();
            services.AddSingleton<RamViewModel>();
            services.AddSingleton<BenchmarkViewModel>();
            services.AddSingleton<PowerViewModel>();
            services.AddSingleton<ThermalFanViewModel>();
            services.AddSingleton<BatteryViewModel>();
            services.AddSingleton<HardwareInfoViewModel>();
            services.AddSingleton<SensorDiagnosticsViewModel>();
            services.AddSingleton<HistoryGraphsViewModel>();
            services.AddSingleton<AlertsViewModel>();
            services.AddSingleton<ExportViewModel>();
            services.AddSingleton<SettingsViewModel>();
            services.AddSingleton<AboutViewModel>();
            services.AddSingleton<AdvancedHardwareAccessViewModel>();

            // v1.2.0 Advanced Performance & Stability Suite (10 Native Modules)
            services.AddSingleton<CpuBenchmarkViewModel>();
            services.AddSingleton<GpuBenchmarkViewModel>();
            services.AddSingleton<MemoryBenchmarkViewModel>();
            services.AddSingleton<CpuStressViewModel>();
            services.AddSingleton<GpuStressViewModel>();
            services.AddSingleton<RamTesterViewModel>();
            services.AddSingleton<VramTesterViewModel>();
            services.AddSingleton<ThermalThrottlingViewModel>();
            services.AddSingleton<BottleneckAnalyzerViewModel>();
            services.AddSingleton<HardwareTopologyViewModel>();

            // v1.3.0 Intelligent Diagnostics Modules
            services.AddSingleton<WindowsCrashEventCorrelator>();
            services.AddSingleton<StorageHealthHistoryViewModel>();
            services.AddSingleton<CrashAnalyzerViewModel>();
            services.AddSingleton<PcInspectionViewModel>();

            // v1.4.0 Integrated Driver Manager
            services.AddSingleton<DriverManagerViewModel>();

            services.AddSingleton<MainWindowViewModel>();
            services.AddSingleton<MainWindow>();

            _serviceProvider = services.BuildServiceProvider();

            var locService = _serviceProvider.GetRequiredService<LocalizationService>();
            locService.ApplyLanguage("en");

            // Load persisted settings BEFORE constructing MainWindow & singleton ViewModels so
            // saved window placement, expanded sections, and selected module tabs restore cleanly on startup.
            var settingsService = _serviceProvider.GetRequiredService<ISettingsService>();
            await settingsService.LoadAsync();

            SplashWindow? splash = null;
            if (!isAutomatedRun || !string.IsNullOrWhiteSpace(screenshotDir))
            {
                splash = new SplashWindow();
                splash.Show();
                splash.UpdateLayout();
                if (!string.IsNullOrWhiteSpace(screenshotDir))
                {
                    Directory.CreateDirectory(screenshotDir);
                    CaptureWindowPng(splash, Path.Combine(screenshotDir, "splash.png"));
                }
            }

            try
            {
                var sw = Stopwatch.StartNew();
                var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
                var mainVm = _serviceProvider.GetRequiredService<MainWindowViewModel>();
                var placementService = _serviceProvider.GetRequiredService<WindowPlacementService>();
                mainWindow.DataContext = mainVm;

                bool isScreenshotRun = !string.IsNullOrWhiteSpace(screenshotDir);
                bool startHiddenInTray = !isAutomatedRun && (startMinimizedToTrayArg || settingsService.Current.StartMinimizedToTray);
                placementService.Attach(mainWindow, allowRestoreSavedPlacement: !isScreenshotRun && passiveSoakMinutes <= 0);

                var coordinator = _serviceProvider.GetRequiredService<TelemetryCoordinator>();
                var safetySupervisor = _serviceProvider.GetRequiredService<ISafetySupervisor>();
                var trayService = _serviceProvider.GetRequiredService<NativeSystemTrayService>();
                var activationService = _serviceProvider.GetRequiredService<SingleInstanceActivationService>();

                void HideWindowToTray()
                {
                    if (mainWindow.WindowState != WindowState.Minimized)
                        _stateBeforeHideToTray = mainWindow.WindowState;

                    coordinator.IsHiddenInTray = true;
                    mainVm.IsWindowMinimized = true;
                    mainWindow.ShowInTaskbar = false;
                    mainWindow.Hide();
                }

                void RestoreWindowFromTray()
                {
                    coordinator.IsHiddenInTray = false;
                    mainVm.IsWindowMinimized = false;
                    mainWindow.ShowInTaskbar = true;
                    if (!mainWindow.IsVisible)
                        mainWindow.Show();

                    mainWindow.WindowState = _stateBeforeHideToTray == WindowState.Maximized
                        ? WindowState.Maximized
                        : WindowState.Normal;
                    placementService.RecoverWindowIfOffScreen();
                    mainWindow.Activate();
                    mainWindow.Topmost = true;
                    mainWindow.Topmost = false;
                    mainWindow.Focus();
                    coordinator.EmitLatestSnapshotToUi();
                }

                async Task RequestExplicitExitAsync()
                {
                    if (_isExplicitExitRequested) return;
                    _isExplicitExitRequested = true;
                    try
                    {
                        safetySupervisor.RequestEmergencyStop("User exited SystemPulse Pro.", immediateKill: true);
                        trayService.Dispose();
                        activationService.Dispose();
                        await placementService.FlushPlacementAsync();
                    }
                    catch { }
                    Shutdown(0);
                }

                if (!isAutomatedRun)
                {
                    // Keep app alive when main window hides to system tray; never intercept Windows shutdown/logoff
                    ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    SessionEnding += (_, _) =>
                    {
                        _isSystemSessionEnding = true;
                        try
                        {
                            safetySupervisor.RequestEmergencyStop("Windows session ending.", immediateKill: true);
                            trayService.Dispose();
                        }
                        catch { }
                    };

                    placementService.ShouldInterceptCloseToTray = () =>
                    {
                        var s = settingsService.Current;
                        var decision = TrayClosePolicyEvaluator.EvaluateWindowClose(new TrayCloseContext(
                            CloseToSystemTray: s.CloseToSystemTray,
                            IsExplicitExitRequested: _isExplicitExitRequested,
                            IsSystemSessionEnding: _isSystemSessionEnding,
                            IsUpdateOrInstallerExit: _isUpdateOrInstallerExit,
                            IsAutomatedRun: isAutomatedRun,
                            IsActiveDiagnosticRunning: safetySupervisor.IsAnyIntensiveToolRunning,
                            ShowBackgroundNotifications: s.ShowBackgroundNotifications,
                            HasShownBackgroundTrayNotice: s.HasShownBackgroundTrayNotice));

                        if (decision.Action != TrayWindowAction.HideToTray)
                            return false;

                        HideWindowToTray();

                        if (decision.ShouldShowActiveWorkloadNotice)
                        {
                            trayService.ShowBalloonNotification(
                                locService.Get("Tray.Notice.WorkloadTitle"),
                                locService.Get("Tray.Notice.WorkloadBody"),
                                isWarning: true);
                        }
                        else if (decision.ShouldShowOneTimeBackgroundNotice)
                        {
                            s.HasShownBackgroundTrayNotice = true;
                            _ = settingsService.SaveAsync(s, CancellationToken.None);
                            trayService.ShowBalloonNotification(
                                locService.Get("Tray.Notice.Title"),
                                locService.Get("Tray.Notice.Body"),
                                isWarning: false);
                        }

                        return true;
                    };

                    mainWindow.StateChanged += (_, _) =>
                    {
                        if (mainWindow.WindowState == WindowState.Minimized &&
                            TrayClosePolicyEvaluator.EvaluateWindowMinimize(settingsService.Current.MinimizeToSystemTray, isAutomatedRun) == TrayWindowAction.HideToTray)
                        {
                            HideWindowToTray();
                        }
                    };

                    trayService.IsMonitoringPausedProvider = () => coordinator.IsPaused;
                    trayService.AreNotificationsEnabledProvider = () => settingsService.Current.ShowBackgroundNotifications;
                    trayService.IsActiveWorkloadRunningProvider = () => safetySupervisor.IsAnyIntensiveToolRunning;
                    TrayOverviewFlyoutWindow? trayFlyout = null;
                    trayService.OpenRequested += () => Dispatcher.BeginInvoke(() =>
                    {
                        try { trayFlyout?.Hide(); } catch { }
                        RestoreWindowFromTray();
                    });
                    trayService.QuickOverviewRequested += () => Dispatcher.BeginInvoke(() =>
                    {
                        trayFlyout ??= new TrayOverviewFlyoutWindow(RestoreWindowFromTray);
                        var crit = coordinator.LatestSnapshot.StorageDrives.FirstOrDefault(d => d.HealthState == HealthState.Critical);
                        string? alertMsg = crit is not null ? $"Critical storage warning: {crit.Model}" : null;
                        trayFlyout.UpdateAndShowNearTray(
                            coordinator.LatestSnapshot,
                            settingsService.Current.TemperatureUnit,
                            coordinator.IsPaused,
                            safetySupervisor.IsAnyIntensiveToolRunning,
                            safetySupervisor.ActiveIntensiveTool?.ToString(),
                            alertMsg);
                    });
                    trayService.TogglePauseMonitoringRequested += () => Dispatcher.BeginInvoke(() =>
                    {
                        mainVm.TogglePauseCommand.Execute(null);
                        trayService.UpdateTooltip(SystemTrayTooltipFormatter.FormatLiveTooltip(
                            coordinator.LatestSnapshot,
                            settingsService.Current.TemperatureUnit,
                            coordinator.IsPaused,
                            safetySupervisor.IsAnyIntensiveToolRunning));
                    });
                    trayService.ToggleNotificationsRequested += () => Dispatcher.BeginInvoke(async () =>
                    {
                        var s = settingsService.Current;
                        s.ShowBackgroundNotifications = !s.ShowBackgroundNotifications;
                        try { await settingsService.SaveAsync(s, CancellationToken.None); } catch { }
                    });
                    trayService.OpenSettingsRequested += () => Dispatcher.BeginInvoke(async () =>
                    {
                        RestoreWindowFromTray();
                        await mainVm.NavigateByKeyAsync("settings");
                    });
                    trayService.EmergencyStopRequested += () => Dispatcher.BeginInvoke(() =>
                    {
                        safetySupervisor.RequestEmergencyStop("Emergency Stop triggered from System Tray.", immediateKill: true);
                    });
                    trayService.ExitRequested += () => Dispatcher.BeginInvoke(() => _ = RequestExplicitExitAsync());

                    trayService.Initialize();
                    coordinator.BackgroundSnapshotCaptured += snap =>
                    {
                        string tip = SystemTrayTooltipFormatter.FormatLiveTooltip(
                            snap,
                            settingsService.Current.TemperatureUnit,
                            coordinator.IsPaused,
                            safetySupervisor.IsAnyIntensiveToolRunning);
                        Dispatcher.BeginInvoke(() => trayService.UpdateTooltip(tip));
                    };

                    activationService.StartListening(() => Dispatcher.BeginInvoke(RestoreWindowFromTray));
                }

                if (isScreenshotRun)
                {
                    mainWindow.SuppressAnimations = true;
                    mainWindow.Width = 1380;
                    mainWindow.Height = 860;
                    mainWindow.WindowState = WindowState.Normal;
                }
                if (passiveSoakMinutes > 0)
                {
                    ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    mainWindow.ShowActivated = false;
                    mainWindow.Title = $"SystemPulse Pro v{AppIdentity.Version} — {passiveSoakMinutes}-Min Passive Stability Soak (Automated)";
                    mainWindow.Closing += (_, _) =>
                    {
                        try
                        {
                            if (!string.IsNullOrWhiteSpace(passiveSoakOut))
                                File.AppendAllText(passiveSoakOut, $"# WINDOW_CLOSING_EVENT Utc={DateTime.UtcNow:O} State={mainWindow.WindowState}{Environment.NewLine}");
                        }
                        catch { }
                    };
                }
                splash?.UpdateStatus("Initializing hardware telemetry & SMART diagnostics...");
                if (startHiddenInTray)
                {
                    coordinator.IsHiddenInTray = true;
                    mainVm.IsWindowMinimized = true;
                    mainWindow.ShowInTaskbar = false;
                }
                else
                {
                    mainWindow.Show();
                }

                string? resolvedInitialPage = !string.IsNullOrWhiteSpace(initialPageKey)
                    ? initialPageKey
                    : (settingsService.Current.RestorePreviousPageOnStartup ? settingsService.Current.LastSelectedModuleKey : "dashboard");

                await mainVm.InitializeAsync(resolvedInitialPage, pendingPawnIoPath);
                splash?.Close();
                splash = null;
                var initMs = sw.ElapsedMilliseconds;

                if (isAutomatedRun && simulatePawnIoMissing)
                {
                    mainVm.AccessPanel.SetAutomatedDiagnosticOverride(PawnIoDriverState.NotInstalled, adminOverride: false);
                    mainVm.AccessPanel.EvaluateStartupVisibility();
                }

                if (isAutomatedRun)
                {
                    if (passiveSoakMinutes > 0)
                    {
                        await RunPassiveLongSoakAsync(mainWindow, mainVm, _serviceProvider, initMs, passiveSoakMinutes, passiveSoakOut, errors);
                    }
                    else
                    {
                        await RunUiSelfCheckAsync(mainWindow, mainVm, _serviceProvider, initMs, screenshotDir, simulatePawnIoMissing, soakPolls, errors);
                    }
                    await placementService.FlushPlacementAsync();
                    Shutdown(errors.Count == 0 ? 0 : 1);
                }
            }
            finally
            {
                try { splash?.Close(); } catch { }
            }
        }
        catch (Exception ex)
        {
            TryWriteErrorLog(ex.ToString());
            if (isAutomatedRun)
            {
                WriteSelfCheckLog($"FATAL: {ex}");
                Shutdown(1);
            }
            else
            {
                MessageBox.Show($"Failed to start SystemPulse Pro:\n\n{ex.Message}", "SystemPulse Pro", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
            }
        }
    }

    private static string? ParseArgValue(string[] args, string flag)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                return args[i + 1];
            if (args[i].StartsWith(flag + "=", StringComparison.OrdinalIgnoreCase))
                return args[i][(flag.Length + 1)..].Trim('"');
        }
        return null;
    }

    private static async Task RunUiSelfCheckAsync(
        MainWindow win,
        MainWindowViewModel vm,
        ServiceProvider sp,
        long initMs,
        string? screenshotDir,
        bool simulatePawnIoMissing,
        int soakPolls,
        List<string> errors)
    {
        var coordinator = sp.GetRequiredService<TelemetryCoordinator>();
        var monitor = sp.GetRequiredService<IHardwareMonitorService>();
        var settingsSvc = sp.GetRequiredService<ISettingsService>();

        // Collect 2 extra live samples so sparklines and real-time charts render curves
        var pollTimes = new List<long>();
        for (int p = 0; p < 3; p++)
        {
            var psw = Stopwatch.StartNew();
            await coordinator.ForceRefreshAsync(includeSmart: false);
            pollTimes.Add(psw.ElapsedMilliseconds);
            await Task.Delay(250);
        }

        if (!string.IsNullOrWhiteSpace(screenshotDir))
            Directory.CreateDirectory(screenshotDir);

        var snap = coordinator.LatestSnapshot;
        var lines = new List<string>
        {
            $"Version={AppIdentity.Version}",
            $"InitMs={initMs}",
            $"AvgPollMs={(pollTimes.Count > 0 ? pollTimes.Average() : 0):F1}",
            $"PollSamplesMs={string.Join(",", pollTimes)}",
            $"Elevated={vm.IsElevated}",
            $"AccessMode={snap.ActiveAccessMode}",
            $"HeaderPermissionStatus={vm.AccessPanel.PermissionStatus} ({vm.AccessPanel.HeaderStatusText})",
            $"AccessPanelOpenAtStartup={vm.AccessPanel.IsOpen}",
            $"SimulatedPawnIoMissing={simulatePawnIoMissing}",
            $"PawnIO={snap.IsPawnIoInstalled}",
            $"PawnIOState={snap.PawnIoStatus?.State.ToString() ?? "Unknown"}",
            $"PawnIOService={snap.PawnIoStatus?.ServiceStatus ?? "N/A"}",
            $"PawnIOVersion={snap.PawnIoStatus?.DriverVersion ?? "N/A"}",
            $"LHMVersion={snap.LibreHardwareMonitorVersion}",
            $"SmartCtlPath={snap.SmartCtlStatus?.ResolvedPath ?? "None"}",
            $"SmartCtlVersion={snap.SmartCtlStatus?.VersionString ?? "N/A"}",
            $"Backend={snap.SensorBackendStatus}",
            $"Status={vm.LastUpdatedText}",
            $"WorkingSetMB={Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0):F1}",
            $"NavTreeRoots={vm.NavigationTree.Count}",
            $"NavItems={vm.AllLeafPages.Count}",
            $"CPU={snap.Cpu.Name} | Load={MetricFormatter.FormatNullable(snap.Cpu.TotalLoadPercent, "%")} | Temp={MetricFormatter.FormatTemperature(snap.Cpu.PackageTemperatureC)} | Power={MetricFormatter.FormatNullable(snap.Cpu.PackagePowerWatts, "W")} | CorePwr={MetricFormatter.FormatNullable(snap.Cpu.CorePowerWatts, "W")} | SoCPwr={MetricFormatter.FormatNullable(snap.Cpu.SocPowerWatts, "W")} | Clock={MetricFormatter.FormatNullable(snap.Cpu.CoreClockAverageMhz, "MHz", "F0")} | EffClk={MetricFormatter.FormatNullable(snap.Cpu.EffectiveClockAverageMhz, "MHz", "F0")} | Boost={MetricFormatter.FormatNullable(snap.Cpu.BoostClockMaxMhz, "MHz", "F0")} | Volt={MetricFormatter.FormatNullable(snap.Cpu.CoreVoltageV, "V", "F3")} | VID={MetricFormatter.FormatNullable(snap.Cpu.CoreVidAverageV, "V", "F3")} | SoCV={MetricFormatter.FormatNullable(snap.Cpu.SocVoltageV, "V", "F3")} | PPT={MetricFormatter.FormatNullable(snap.Cpu.PptWatts, "W")} | TDC={MetricFormatter.FormatNullable(snap.Cpu.TdcAmps, "A")} | EDC={MetricFormatter.FormatNullable(snap.Cpu.EdcAmps, "A")} | Throttle={snap.Cpu.ThermalThrottlingDisplay} | CCDs={snap.Cpu.CcdTemperatures.Count} | RawCpuSensors={snap.Cpu.AdvancedSensors.Count}"
        };

        foreach (var ccd in snap.Cpu.CcdTemperatures)
            lines.Add($"CPU_CCD={ccd.Name} | Cur={MetricFormatter.FormatNullable(ccd.Current, ccd.Unit)} | Min={MetricFormatter.FormatNullable(ccd.Min, ccd.Unit)} | Max={MetricFormatter.FormatNullable(ccd.Max, ccd.Unit)}");

        foreach (var g in snap.Gpus)
        {
            lines.Add($"GPU={g.Name} | Src={g.TelemetrySource} | Load={MetricFormatter.FormatNullable(g.CoreLoadPercent, "%")} | Temp={MetricFormatter.FormatTemperature(g.TemperatureC)} | HotSpot={MetricFormatter.FormatTemperature(g.HotSpotTemperatureC)} | VramTemp={MetricFormatter.FormatTemperature(g.MemoryTemperatureC)} | Power={MetricFormatter.FormatNullable(g.PowerWatts, "W")} | PowerLimit={MetricFormatter.FormatNullable(g.PowerLimitWatts, "W")} | Fan={MetricFormatter.FormatNullable(g.FanSpeedRpm, "RPM", "F0")} | PCIe={g.PcieLinkDisplay ?? "N/A"} | Throttle={g.ThrottleReasonSummary ?? "N/A"}");
        }

        lines.Add($"Motherboard={snap.Motherboard.BoardName} | SuperIO={snap.Motherboard.SuperIoChipName ?? "None"} | Detected={snap.Motherboard.IsSuperIoDetected} | BoardTemp={MetricFormatter.FormatTemperature(snap.Motherboard.MotherboardTempC)} | VrmTemp={MetricFormatter.FormatTemperature(snap.Motherboard.VrmTempC)} | ChipsetTemp={MetricFormatter.FormatTemperature(snap.Motherboard.ChipsetTempC)} | CpuFan={MetricFormatter.FormatNullable(snap.Motherboard.CpuFanRpm, "RPM", "F0")} | +12V={MetricFormatter.FormatNullable(snap.Motherboard.Rail12V, "V", "F3")} | +5V={MetricFormatter.FormatNullable(snap.Motherboard.Rail5V, "V", "F3")} | +3.3V={MetricFormatter.FormatNullable(snap.Motherboard.Rail33V, "V", "F3")} | Temps={snap.Motherboard.Temperatures.Count} | Fans={snap.Motherboard.Fans.Count} | Volts={snap.Motherboard.Voltages.Count}");
        foreach (var mt in snap.Motherboard.Temperatures)
            lines.Add($"MB_Temp={mt.SensorName} ({mt.Role}) | Cur={MetricFormatter.FormatTemperature(mt.CurrentC)} | Src={mt.Source}");
        foreach (var mf in snap.Motherboard.Fans)
            lines.Add($"MB_Fan={mf.SensorName} ({mf.Role}) | RPM={MetricFormatter.FormatNullable(mf.Rpm, "RPM", "F0")} | Duty={MetricFormatter.FormatNullable(mf.ControlPercent, "%", "F0")}");
        foreach (var mv in snap.Motherboard.Voltages)
            lines.Add($"MB_Volt={mv.SensorName} ({mv.Role}) | V={MetricFormatter.FormatNullable(mv.CurrentV, "V", "F3")} | State={mv.State}");

        lines.Add($"RAM={snap.Ram.UsedPhysicalGb:F2}/{snap.Ram.TotalPhysicalGb:F2} GB ({snap.Ram.UsagePercent:F1}%) | DIMMs={snap.Ram.Modules.Count}");
        lines.Add($"Power=Measured:{MetricFormatter.FormatNullable(snap.Power.MeasuredComponentSumWatts, "W")} | Est:{MetricFormatter.FormatNullable(snap.Power.EstimatedSystemWatts, "W")} | Incomplete={snap.Power.IsEstimateIncomplete} | Wall:{MetricFormatter.FormatNullable(snap.Power.WallPowerWatts, "W")} | SessionWh:{snap.Power.ActiveSessionWh:F4} ({snap.Power.SessionEnergyProvenance}) | IdleW:{MetricFormatter.FormatNullable(snap.Power.IdlePowerBaselineWatts, "W")} | LoadW:{MetricFormatter.FormatNullable(snap.Power.LoadPowerAverageWatts, "W")} | Tariff:{snap.Power.TariffRatePerKwh} {snap.Power.CurrencyCode}/kWh");
        lines.Add($"Thermals=Peak:{MetricFormatter.FormatTemperature(snap.ThermalsAndFans.MaxSystemTemperatureC)} | Temps:{snap.ThermalsAndFans.Temperatures.Count} | Fans:{snap.ThermalsAndFans.Fans.Count}");

        foreach (var d in snap.StorageDrives)
        {
            lines.Add(
                $"Drive[{d.DiskIndex}]={d.Model} | SN={d.SerialNumber} | FW={d.FirmwareVersion} | Kind={d.MediaKindLabel} | " +
                $"Src={d.SmartSource} | Health={d.HealthState} | CDI={d.CrystalHealthLabel} | Mode={d.TransferModeDisplay} | Std={d.StandardVersion} | Feat={d.SupportedFeatures} | " +
                $"Temp={MetricFormatter.FormatTemperature(d.TemperatureC)} | " +
                $"POH={MetricFormatter.FormatInt(d.PowerOnHours)} | Cycles={MetricFormatter.FormatInt(d.PowerCycleCount)} | " +
                $"Written={d.TotalDataWrittenDisplay} | Read={d.TotalDataReadDisplay} | Wear={MetricFormatter.FormatNullable(d.WearLevelUsedPercent, "%", "F0")} | " +
                $"Rem={MetricFormatter.FormatNullable(d.HealthRemainingPercent, "%", "F0")} | Unsafe={MetricFormatter.FormatInt(d.UnsafeShutdowns)} | " +
                $"StartStop={MetricFormatter.FormatInt(d.StartStopCount)} | LoadUnload={MetricFormatter.FormatInt(d.LoadUnloadCycleCount)} | " +
                $"Realloc={MetricFormatter.FormatInt(d.ReallocatedSectors)} | Pending={MetricFormatter.FormatInt(d.PendingSectors)} | " +
                $"Uncorr={MetricFormatter.FormatInt(d.UncorrectableSectors)} | MediaErr={MetricFormatter.FormatInt(d.MediaErrors)} | " +
                $"Style={d.PartitionStyleDisplay} | Attrs={d.SmartAttributes.Count}");
        }

        foreach (var sd in snap.SensorDiagnostics)
        {
            lines.Add($"SensorDiag={sd.Domain}::{sd.MetricName}=[{sd.Status}] Value={sd.CurrentValue} | Reason={sd.ReasonDetail}");
        }

        // Capture first-run right-side Advanced Hardware Access panel screenshots (Dark, Light, Bengali, Small Screen) when open
        var dashNavInitial = vm.AllLeafPages.FirstOrDefault(n => n.Key == "dashboard");
        if (dashNavInitial is not null)
            await vm.NavigateCommand.ExecuteAsync(dashNavInitial);

        await WaitForRenderAsync(win);
        if (vm.AccessPanel.IsOpen)
        {
            if (!string.IsNullOrWhiteSpace(screenshotDir))
                CaptureWindowPng(win, Path.Combine(screenshotDir, "access_panel_dark.png"));

            // Light theme with access panel
            await vm.ToggleThemeCommand.ExecuteAsync(null);
            await WaitForRenderAsync(win);
            if (!string.IsNullOrWhiteSpace(screenshotDir))
                CaptureWindowPng(win, Path.Combine(screenshotDir, "access_panel_light.png"));
            await vm.ToggleThemeCommand.ExecuteAsync(null);
            await WaitForRenderAsync(win);

            // Bengali with access panel (long Bengali text wrapping test)
            await vm.ToggleLanguageCommand.ExecuteAsync(null);
            await WaitForRenderAsync(win);
            if (!string.IsNullOrWhiteSpace(screenshotDir))
                CaptureWindowPng(win, Path.Combine(screenshotDir, "access_panel_bn.png"));
            await vm.ToggleLanguageCommand.ExecuteAsync(null);
            await WaitForRenderAsync(win);

            // Compact / Small screen (1040x680) responsive overlay check
            double origW = win.Width, origH = win.Height;
            win.Width = 1040;
            win.Height = 680;
            win.UpdateResponsiveAccessPanelLayout();
            await WaitForRenderAsync(win);
            if (!string.IsNullOrWhiteSpace(screenshotDir))
                CaptureWindowPng(win, Path.Combine(screenshotDir, "access_panel_small.png"));
            win.Width = origW;
            win.Height = origH;
            win.UpdateResponsiveAccessPanelLayout();
            await WaitForRenderAsync(win);

            // In PawnIO-missing verification mode, also exercise clicking Enable Advanced Mode to verify the
            // integrated in-app explicit user approval card in Dark, Light, and Bengali (zero driver/system changes).
            if (simulatePawnIoMissing)
            {
                await vm.AccessPanel.EnableAdvancedModeCommand.ExecuteAsync(null);
                await WaitForRenderAsync(win);
                lines.Add($"IntegratedDriverApprovalShown={vm.AccessPanel.IsDriverSetupApprovalVisible}");
                if (!string.IsNullOrWhiteSpace(screenshotDir))
                    CaptureWindowPng(win, Path.Combine(screenshotDir, "driver_setup_approval_dark.png"));

                await vm.ToggleThemeCommand.ExecuteAsync(null);
                await WaitForRenderAsync(win);
                if (!string.IsNullOrWhiteSpace(screenshotDir))
                    CaptureWindowPng(win, Path.Combine(screenshotDir, "driver_setup_approval_light.png"));
                await vm.ToggleThemeCommand.ExecuteAsync(null);
                await WaitForRenderAsync(win);

                await vm.ToggleLanguageCommand.ExecuteAsync(null);
                await WaitForRenderAsync(win);
                if (!string.IsNullOrWhiteSpace(screenshotDir))
                    CaptureWindowPng(win, Path.Combine(screenshotDir, "driver_setup_approval_bn.png"));
                await vm.ToggleLanguageCommand.ExecuteAsync(null);
                await WaitForRenderAsync(win);

                vm.AccessPanel.CancelPawnIoSetupCommand.Execute(null);
                await WaitForRenderAsync(win);
                lines.Add($"IntegratedDriverApprovalAfterCancel={vm.AccessPanel.IsDriverSetupApprovalVisible}");
            }

            // Exercise Learn More toggle & Continue in Standard Mode dismissal
            vm.AccessPanel.ToggleLearnMoreCommand.Execute(null);
            lines.Add($"AccessPanelLearnMoreExpanded={vm.AccessPanel.IsLearnMoreExpanded}");
            await vm.AccessPanel.ContinueInStandardModeCommand.ExecuteAsync(null);
            await WaitForRenderAsync(win);
            lines.Add($"AccessPanelAfterContinueStandard={vm.AccessPanel.IsOpen}");
        }

        // Exercise ALL 17 tree navigation views in live WPF dispatcher and verify parent auto-expansion
        foreach (var item in vm.AllLeafPages)
        {
            await vm.NavigateCommand.ExecuteAsync(item);
            if (item.Parent is not null && !item.Parent.IsExpanded)
                errors.Add($"Parent category '{item.Parent.Key}' did not auto-expand for '{item.Key}'.");
            if (item.Target is SensorDiagnosticsViewModel diagVm && !string.IsNullOrWhiteSpace(screenshotDir))
            {
                await diagVm.TestSmartCtlCommand.ExecuteAsync(null);
            }
            await WaitForRenderAsync(win);
            lines.Add($"ViewOK={item.Key}:{item.Label} | Parent={item.Parent?.Key ?? "root"}");

            if (!string.IsNullOrWhiteSpace(screenshotDir))
                CaptureWindowPng(win, Path.Combine(screenshotDir, $"{item.Key}.png"));

            // Exercise internal progressive-disclosure tabs on SSD view (Partition Map + SMART & Technical)
            if (item.Target is SsdNvmeViewModel ssdVm && !string.IsNullOrWhiteSpace(screenshotDir))
            {
                int origTab = ssdVm.SelectedTabIndex;
                ssdVm.SelectedTabIndex = 1;
                await WaitForRenderAsync(win);
                CaptureWindowPng(win, Path.Combine(screenshotDir, "ssd_partitions.png"));
                ssdVm.SelectedTabIndex = 2;
                await WaitForRenderAsync(win);
                CaptureWindowPng(win, Path.Combine(screenshotDir, "ssd_smart.png"));
                ssdVm.SelectedTabIndex = origTab;
                await WaitForRenderAsync(win);
            }

            // Read-only UI verification of SMART unhealthy-drive benchmark guard (NEVER runs any benchmark or disk I/O)
            if (item.Target is BenchmarkViewModel benchVm)
            {
                bool origAdv = benchVm.IsAdvancedExpanded;
                lines.Add($"BenchmarkAdvancedDefaultCollapsed={!origAdv}");
                if (!string.IsNullOrWhiteSpace(screenshotDir))
                {
                    benchVm.IsAdvancedExpanded = true;
                    await WaitForRenderAsync(win);
                    CaptureWindowPng(win, Path.Combine(screenshotDir, "benchmark_advanced.png"));
                    benchVm.IsAdvancedExpanded = origAdv;
                    await WaitForRenderAsync(win);
                }
                string initialDrive = benchVm.SelectedDriveRoot;
                lines.Add($"BenchmarkDefaultDrive={initialDrive} | DefaultBlocked={benchVm.IsTargetDriveBlocked} | CanStart={benchVm.CanStartBenchmark}");

                var unhealthyDrive = snap.StorageDrives.FirstOrDefault(d =>
                    d.HealthState is HealthState.Critical or HealthState.Warning ||
                    d.PendingSectors > 0 || d.UncorrectableSectors > 0 || d.MediaErrors > 0);
                var unhealthyLetter = unhealthyDrive?.PartitionLayout?.Partitions
                    .Select(p => p.DriveLetter)
                    .FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));

                if (!string.IsNullOrWhiteSpace(unhealthyLetter))
                {
                    string normalizedRoot = unhealthyLetter.TrimEnd('\\') + "\\";
                    var matchRoot = benchVm.AvailableDrives.FirstOrDefault(r =>
                        r.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase));
                    if (!string.IsNullOrWhiteSpace(matchRoot))
                    {
                        benchVm.SelectedDriveRoot = matchRoot;
                        await WaitForRenderAsync(win);
                        lines.Add($"BenchmarkUnhealthyDriveCheck={matchRoot} | Blocked={benchVm.IsTargetDriveBlocked} | CanStart={benchVm.CanStartBenchmark} | Banner={benchVm.SafetyWarningBanner}");
                        if (!string.IsNullOrWhiteSpace(screenshotDir))
                            CaptureWindowPng(win, Path.Combine(screenshotDir, "benchmark_blocked.png"));
                        benchVm.SelectedDriveRoot = initialDrive;
                        await WaitForRenderAsync(win);
                    }
                }

                // Read-only UI verification of strict Read-Only disclosure & consent gate (ZERO disk writes)
                benchVm.ReadOnlyMode = true;
                await WaitForRenderAsync(win);
                lines.Add($"BenchmarkReadOnlyConsentGateCheck=ConsentMissing:{benchVm.IsReadOnlyConsentMissing} | CanStart:{benchVm.CanStartBenchmark}");
                if (!string.IsNullOrWhiteSpace(screenshotDir))
                    CaptureWindowPng(win, Path.Combine(screenshotDir, "benchmark_ro_consent.png"));
                benchVm.ReadOnlyMode = false;
                await WaitForRenderAsync(win);
            }
        }

        // Capture Dashboard and About (Developer Profile) in Light theme and return to Dark theme
        var dashNav = vm.AllLeafPages.FirstOrDefault(n => n.Key == "dashboard");
        if (dashNav is not null)
            await vm.NavigateCommand.ExecuteAsync(dashNav);

        // Capture resolution & DPI-equivalent DIP viewport checks on Dashboard
        if (!string.IsNullOrWhiteSpace(screenshotDir))
        {
            double origW = win.Width, origH = win.Height;
            foreach (var (tag, w, h) in new[]
            {
                ("vp_1366x768", 1366.0, 768.0),
                ("vp_1920x1080_150dpi", 1280.0, 720.0),
                ("vp_1920x1080_200dpi", 960.0, 540.0)
            })
            {
                win.Width = w;
                win.Height = h;
                win.UpdateResponsiveAccessPanelLayout();
                await WaitForRenderAsync(win);
                CaptureWindowPng(win, Path.Combine(screenshotDir, $"dashboard_{tag}.png"));
            }
            win.Width = origW;
            win.Height = origH;
            win.UpdateResponsiveAccessPanelLayout();
            await WaitForRenderAsync(win);
        }

        await vm.ToggleThemeCommand.ExecuteAsync(null);
        await WaitForRenderAsync(win);
        lines.Add($"ThemeAfterToggle1={vm.ThemeButtonLabel}");
        if (!string.IsNullOrWhiteSpace(screenshotDir))
        {
            var lightDir = Path.Combine(screenshotDir, "light");
            Directory.CreateDirectory(lightDir);
            CaptureWindowPng(win, Path.Combine(screenshotDir, "dashboard_light.png"));

            // Capture ALL 27 modules in Light Theme as well as Dark Theme
            foreach (var item in vm.AllLeafPages)
            {
                await vm.NavigateCommand.ExecuteAsync(item);
                await WaitForRenderAsync(win);
                CaptureWindowPng(win, Path.Combine(lightDir, $"{item.Key}.png"));
                if (item.Key == "about")
                    CaptureWindowPng(win, Path.Combine(screenshotDir, "about_light.png"));
            }
            lines.Add($"LightThemeAll27Captured={vm.AllLeafPages.Count}");
        }
        else
        {
            var aboutNav = vm.AllLeafPages.FirstOrDefault(n => n.Key == "about");
            if (aboutNav is not null)
            {
                await vm.NavigateCommand.ExecuteAsync(aboutNav);
                await WaitForRenderAsync(win);
            }
        }

        if (dashNav is not null)
            await vm.NavigateCommand.ExecuteAsync(dashNav);

        await vm.ToggleThemeCommand.ExecuteAsync(null);
        await WaitForRenderAsync(win);
        lines.Add($"ThemeAfterToggle2={vm.ThemeButtonLabel}");

        // Exercise runtime English -> Bengali (বাংলা) localization switch across key views & capture screenshots, then restore English
        await vm.ToggleLanguageCommand.ExecuteAsync(null);
        await WaitForRenderAsync(win);
        lines.Add($"LanguageAfterToggle1={vm.LanguageButtonLabel} | Title={vm.CurrentPageTitle}");
        if (!string.IsNullOrWhiteSpace(screenshotDir))
            CaptureWindowPng(win, Path.Combine(screenshotDir, "dashboard_bn.png"));

        foreach (var bnKey in new[] { "benchmark", "storage-history", "crash-analyzer", "pc-inspection", "driver-manager", "settings", "about" })
        {
            var navItem = vm.AllLeafPages.FirstOrDefault(n => n.Key == bnKey);
            if (navItem is not null)
            {
                await vm.NavigateCommand.ExecuteAsync(navItem);
                await WaitForRenderAsync(win);
                lines.Add($"ViewBN={bnKey}:{navItem.Label} | Title={vm.CurrentPageTitle}");
                if (!string.IsNullOrWhiteSpace(screenshotDir))
                    CaptureWindowPng(win, Path.Combine(screenshotDir, $"{bnKey}_bn.png"));
            }
        }

        if (dashNav is not null)
            await vm.NavigateCommand.ExecuteAsync(dashNav);

        await vm.ToggleLanguageCommand.ExecuteAsync(null);
        await WaitForRenderAsync(win);
        lines.Add($"LanguageAfterToggle2={vm.LanguageButtonLabel} | Title={vm.CurrentPageTitle}");

        // Exercise Pause / Resume / Refresh buttons and verify Dismiss -> Reopen of centralized Access Panel
        vm.TogglePauseCommand.Execute(null);
        vm.TogglePauseCommand.Execute(null);
        await vm.RefreshNowCommand.ExecuteAsync(null);

        await vm.AccessPanel.ContinueInStandardModeCommand.ExecuteAsync(null);
        bool closedAfterDismiss = !vm.AccessPanel.IsOpen;
        vm.AccessPanel.TogglePanelFromHeaderCommand.Execute(null);
        bool reopenedFromHeader = vm.AccessPanel.IsOpen;
        vm.AccessPanel.ClosePanelCommand.Execute(null);
        lines.Add($"AccessPanelDismissReopenOk={closedAfterDismiss && reopenedFromHeader}");

        // Optional sustained steady-state memory & background process soak audit (zero screenshot bitmap allocations)
        if (soakPolls > 0)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            using var soakProc = Process.GetCurrentProcess();
            soakProc.Refresh();
            double startWs = soakProc.WorkingSet64 / (1024.0 * 1024.0);
            double startPriv = soakProc.PrivateMemorySize64 / (1024.0 * 1024.0);
            double startHeap = GC.GetTotalMemory(true) / (1024.0 * 1024.0);
            int startHandles = soakProc.HandleCount;
            int startThreads = soakProc.Threads.Count;

            var soakTimes = new List<long>(soakPolls);
            for (int i = 0; i < soakPolls; i++)
            {
                var ssw = Stopwatch.StartNew();
                await coordinator.ForceRefreshAsync(includeSmart: false);
                soakTimes.Add(ssw.ElapsedMilliseconds);
                await Task.Delay(200);
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            soakProc.Refresh();
            double endWs = soakProc.WorkingSet64 / (1024.0 * 1024.0);
            double endPriv = soakProc.PrivateMemorySize64 / (1024.0 * 1024.0);
            double endHeap = GC.GetTotalMemory(true) / (1024.0 * 1024.0);
            int endHandles = soakProc.HandleCount;
            int endThreads = soakProc.Threads.Count;
            int activeSmartCtl = Process.GetProcessesByName("smartctl").Length;

            lines.Add($"SoakPolls={soakPolls} | AvgPollMs={soakTimes.Average():F1} | MaxPollMs={soakTimes.Max()}");
            lines.Add($"SoakWorkingSetMB={startWs:F1}->{endWs:F1} (Delta={endWs - startWs:+0.0;-0.0;0.0})");
            lines.Add($"SoakPrivateMemMB={startPriv:F1}->{endPriv:F1} (Delta={endPriv - startPriv:+0.0;-0.0;0.0})");
            lines.Add($"SoakManagedHeapMB={startHeap:F1}->{endHeap:F1} (Delta={endHeap - startHeap:+0.0;-0.0;0.0})");
            lines.Add($"SoakHandles={startHandles}->{endHandles} | Threads={startThreads}->{endThreads} | LingeringSmartCtl={activeSmartCtl}");
        }

        using var proc = Process.GetCurrentProcess();
        proc.Refresh();
        lines.Add($"WorkingSetMB={proc.WorkingSet64 / (1024.0 * 1024.0):F1}");
        lines.Add($"PrivateMemMB={proc.PrivateMemorySize64 / (1024.0 * 1024.0):F1}");
        lines.Add($"ManagedHeapMB={GC.GetTotalMemory(false) / (1024.0 * 1024.0):F1}");
        lines.Add($"Handles={proc.HandleCount} | Threads={proc.Threads.Count}");
        lines.Add($"GCCounts=Gen0:{GC.CollectionCount(0)},Gen1:{GC.CollectionCount(1)},Gen2:{GC.CollectionCount(2)}");
        lines.Add($"TotalCpuSec={proc.TotalProcessorTime.TotalSeconds:F2}");
        lines.Add($"UnhandledErrors={errors.Count}");
        foreach (var err in errors)
            lines.Add($"ERROR: {err}");

        var report = string.Join(Environment.NewLine, lines);
        WriteSelfCheckLog(report);
        if (!string.IsNullOrWhiteSpace(screenshotDir))
            File.WriteAllText(Path.Combine(screenshotDir, "validation_summary.txt"), report);
    }

    private static async Task RunPassiveLongSoakAsync(
        MainWindow win,
        MainWindowViewModel vm,
        ServiceProvider sp,
        long initMs,
        int totalMinutes,
        string? outPath,
        List<string> errors)
    {
        var coordinator = sp.GetRequiredService<TelemetryCoordinator>();
        var settingsSvc = sp.GetRequiredService<ISettingsService>();
        var dashNav = vm.AllLeafPages.FirstOrDefault(n => n.Key == "dashboard");
        if (dashNav is not null)
            await vm.NavigateCommand.ExecuteAsync(dashNav);
        if (vm.AccessPanel.IsOpen)
            await vm.AccessPanel.ContinueInStandardModeCommand.ExecuteAsync(null);
        await WaitForRenderAsync(win);

        string reportPath = string.IsNullOrWhiteSpace(outPath)
            ? Path.Combine(ResolveLogDirectory(), "passive_soak_report.txt")
            : outPath;
        Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);

        using var proc = Process.GetCurrentProcess();
        int cpuCores = Math.Max(1, Environment.ProcessorCount);

        static long SumChartFrames(DependencyObject root)
        {
            long sum = 0;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is Controls.LiveChartControl lc) sum += lc.RenderedFrameCount;
                sum += SumChartFrames(child);
            }
            return sum;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetProcessIoCounters(IntPtr hProcess, out IoCounters lpIoCounters);

        static long GetProcessWriteBytes(Process p)
        {
            try
            {
                return GetProcessIoCounters(p.Handle, out var c) ? (long)c.WriteTransferCount : 0;
            }
            catch { return 0; }
        }

        static double GetDbTotalKb()
        {
            try
            {
                string dir = ResolveLogDirectory();
                long total = 0;
                foreach (var name in new[] { "history.db", "history.db-wal", "history.db-shm" })
                {
                    var p = Path.Combine(dir, name);
                    if (File.Exists(p)) total += new FileInfo(p).Length;
                }
                return total / 1024.0;
            }
            catch { return 0; }
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        proc.Refresh();

        var startWallUtc = DateTime.UtcNow;
        var prevWall = Stopwatch.StartNew();
        var prevCpu = proc.TotalProcessorTime;
        long prevWriteBytes = GetProcessWriteBytes(proc);
        double startDbKb = GetDbTotalKb();
        double startPrivMb = proc.PrivateMemorySize64 / (1024.0 * 1024.0);
        double startWsMb = proc.WorkingSet64 / (1024.0 * 1024.0);
        double startHeapMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
        int startHandles = proc.HandleCount;
        int startThreads = proc.Threads.Count;

        bool isFourPhase60 = totalMinutes >= 60;
        int minimizeStartMin = totalMinutes >= 10 && !isFourPhase60 ? totalMinutes / 2 : -1;
        int minimizeEndMin = totalMinutes >= 10 && !isFourPhase60 ? Math.Min(totalMinutes - 2, minimizeStartMin + 5) : -1;

        var activeCpuSamples = new List<double>();
        var minimizedCpuSamples = new List<double>();
        var trayHiddenCpuSamples = new List<double>();
        var restoredCpuSamples = new List<double>();
        var uiPingSamplesMs = new List<double>();
        double peakPrivMb = startPrivMb;
        double peakWsMb = startWsMb;
        double peakCpuPct = 0;
        long hiddenFramesDelta = 0;
        long trayHiddenFramesDelta = 0;
        long restoredFramesDelta = 0;
        long framesAtMinimize = 0;
        long framesAtTrayHide = 0;
        long framesAtRestore = 0;
        string[] navRotation = ["dashboard", "storage-history", "crash-analyzer", "pc-inspection", "cpu", "settings"];

        var rows = new List<string>
        {
            $"# SystemPulse Pro v{AppIdentity.Version} Passive Monitoring Soak Report",
            $"StartedUtc={startWallUtc:O}",
            $"DurationMinutes={totalMinutes} | Schedule={(isFourPhase60 ? "4Phase-15Fg/15Min/15Tray/15RestoredNav" : "Standard")} | PollingIntervalMs={settingsSvc.Current.PollingIntervalMs} | LogicalCPUs={cpuCores} | InitMs={initMs}",
            $"Baseline: PrivMB={startPrivMb:F1} | WsMB={startWsMb:F1} | HeapMB={startHeapMb:F1} | Handles={startHandles} | Threads={startThreads} | DbKB={startDbKb:F1}",
            "Minute,Mode,CpuPct,PrivMB,WsMB,HeapMB,Handles,Threads,TotalPolls,AvgPollMs,MaxPollMs,UiPingMs,ChartFrames,DbTotalKB,DiskWriteKB,Alerts,BlackBoxFrames,SmartCtlCount,Errors"
        };

        File.WriteAllLines(reportPath, rows);

        if (isFourPhase60)
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;

        for (int min = 1; min <= totalMinutes; min++)
        {
            string modeTag;
            if (isFourPhase60)
            {
                if (min <= 15)
                {
                    modeTag = "Foreground";
                }
                else if (min <= 30)
                {
                    modeTag = "Minimized";
                    if (win.WindowState != WindowState.Minimized)
                    {
                        win.WindowState = WindowState.Minimized;
                        vm.IsWindowMinimized = true;
                        await Task.Delay(500);
                        framesAtMinimize = SumChartFrames(win);
                    }
                }
                else if (min <= 45)
                {
                    modeTag = "TrayHidden";
                    if (min == 31)
                    {
                        hiddenFramesDelta = SumChartFrames(win) - framesAtMinimize;
                        coordinator.IsHiddenInTray = true;
                        vm.IsWindowMinimized = true;
                        win.ShowInTaskbar = false;
                        win.Hide();
                        await Task.Delay(500);
                        framesAtTrayHide = SumChartFrames(win);
                    }
                }
                else
                {
                    modeTag = "RestoredNav";
                    if (min == 46)
                    {
                        trayHiddenFramesDelta = SumChartFrames(win) - framesAtTrayHide;
                        coordinator.IsHiddenInTray = false;
                        vm.IsWindowMinimized = false;
                        win.ShowInTaskbar = true;
                        win.Show();
                        win.WindowState = WindowState.Normal;
                        await WaitForRenderAsync(win);
                        framesAtRestore = SumChartFrames(win);
                    }
                    else
                    {
                        string nextKey = navRotation[(min - 46) % navRotation.Length];
                        var navNode = vm.AllLeafPages.FirstOrDefault(n => n.Key == nextKey);
                        if (navNode is not null)
                        {
                            await vm.NavigateCommand.ExecuteAsync(navNode);
                            await WaitForRenderAsync(win);
                        }
                    }
                }
            }
            else
            {
                bool shouldMinimize = minimizeStartMin > 0 && min > minimizeStartMin && min <= minimizeEndMin;
                modeTag = shouldMinimize ? "Minimized" : "Active";
                if (shouldMinimize && win.WindowState != WindowState.Minimized)
                {
                    win.WindowState = WindowState.Minimized;
                    await Task.Delay(500);
                    framesAtMinimize = SumChartFrames(win);
                }
                else if (!shouldMinimize && win.WindowState == WindowState.Minimized)
                {
                    hiddenFramesDelta = SumChartFrames(win) - framesAtMinimize;
                    win.WindowState = WindowState.Normal;
                    await WaitForRenderAsync(win);
                    framesAtRestore = SumChartFrames(win);
                }
            }

            // Wait 60 seconds of real passive background monitoring
            await Task.Delay(TimeSpan.FromSeconds(60));

            // Measure UI thread responsiveness ping
            var uiSw = Stopwatch.StartNew();
            await win.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
            uiSw.Stop();
            double uiPingMs = uiSw.Elapsed.TotalMilliseconds;
            uiPingSamplesMs.Add(uiPingMs);

            proc.Refresh();
            double elapsedSec = Math.Max(0.1, prevWall.Elapsed.TotalSeconds);
            var curCpu = proc.TotalProcessorTime;
            double cpuPct = ((curCpu - prevCpu).TotalSeconds / (elapsedSec * cpuCores)) * 100.0;
            prevCpu = curCpu;
            prevWall.Restart();

            long curWriteBytes = GetProcessWriteBytes(proc);
            double writeKb = Math.Max(0, curWriteBytes - prevWriteBytes) / 1024.0;
            prevWriteBytes = curWriteBytes;

            if (cpuPct > peakCpuPct) peakCpuPct = cpuPct;
            if (modeTag == "Minimized") minimizedCpuSamples.Add(cpuPct);
            else if (modeTag == "TrayHidden") trayHiddenCpuSamples.Add(cpuPct);
            else if (modeTag == "RestoredNav") restoredCpuSamples.Add(cpuPct);
            else activeCpuSamples.Add(cpuPct);

            double privMb = proc.PrivateMemorySize64 / (1024.0 * 1024.0);
            double wsMb = proc.WorkingSet64 / (1024.0 * 1024.0);
            double heapMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
            if (privMb > peakPrivMb) peakPrivMb = privMb;
            if (wsMb > peakWsMb) peakWsMb = wsMb;

            long chartFrames = SumChartFrames(win);
            if (!isFourPhase60 && minimizeEndMin > 0 && min == minimizeEndMin + 1)
                restoredFramesDelta = chartFrames - framesAtRestore;
            else if (isFourPhase60 && min == 60)
                restoredFramesDelta = chartFrames - framesAtRestore;

            double dbKb = GetDbTotalKb();
            int alertCount = coordinator.LatestEarlyWarnings.Count;
            int bbFrames = coordinator.BlackBox.FrameCount;
            int smartCount = Process.GetProcessesByName("smartctl").Length;
            string csvLine = $"{min},{modeTag},{cpuPct:F2},{privMb:F1},{wsMb:F1},{heapMb:F1},{proc.HandleCount},{proc.Threads.Count},{coordinator.TotalPollCount},{coordinator.AveragePollDurationMs:F1},{coordinator.MaxPollDurationMs},{uiPingMs:F2},{chartFrames},{dbKb:F1},{writeKb:F1},{alertCount},{bbFrames},{smartCount},{errors.Count}";
            rows.Add(csvLine);
            File.WriteAllLines(reportPath, rows);
        }

        if (!win.IsVisible)
        {
            coordinator.IsHiddenInTray = false;
            vm.IsWindowMinimized = false;
            win.ShowInTaskbar = true;
            win.Show();
        }
        if (win.WindowState == WindowState.Minimized)
        {
            hiddenFramesDelta = SumChartFrames(win) - framesAtMinimize;
            win.WindowState = WindowState.Normal;
            await WaitForRenderAsync(win);
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        proc.Refresh();
        double endPrivMb = proc.PrivateMemorySize64 / (1024.0 * 1024.0);
        double endWsMb = proc.WorkingSet64 / (1024.0 * 1024.0);
        double endHeapMb = GC.GetTotalMemory(true) / (1024.0 * 1024.0);
        double endDbKb = GetDbTotalKb();

        rows.Add($"# SUMMARY");
        rows.Add($"CompletedUtc={DateTime.UtcNow:O}");
        rows.Add($"ForegroundAvgCpuPct={(activeCpuSamples.Count > 0 ? activeCpuSamples.Average() : 0):F2} | MinimizedAvgCpuPct={(minimizedCpuSamples.Count > 0 ? minimizedCpuSamples.Average() : 0):F2} | TrayHiddenAvgCpuPct={(trayHiddenCpuSamples.Count > 0 ? trayHiddenCpuSamples.Average() : 0):F2} | RestoredNavAvgCpuPct={(restoredCpuSamples.Count > 0 ? restoredCpuSamples.Average() : 0):F2} | PeakCpuPct={peakCpuPct:F2}");
        rows.Add($"PrivateMemMB={startPrivMb:F1}->{endPrivMb:F1} (Delta={endPrivMb - startPrivMb:+0.0;-0.0;0.0}, Peak={peakPrivMb:F1})");
        rows.Add($"WorkingSetMB={startWsMb:F1}->{endWsMb:F1} (Delta={endWsMb - startWsMb:+0.0;-0.0;0.0}, Peak={peakWsMb:F1})");
        rows.Add($"ManagedHeapMB={startHeapMb:F1}->{endHeapMb:F1} (Delta={endHeapMb - startHeapMb:+0.0;-0.0;0.0})");
        rows.Add($"DatabaseKB={startDbKb:F1}->{endDbKb:F1} (Delta={endDbKb - startDbKb:+0.0;-0.0;0.0})");
        rows.Add($"Handles={startHandles}->{proc.HandleCount} | Threads={startThreads}->{proc.Threads.Count}");
        rows.Add($"OrganicPolls={coordinator.TotalPollCount} | AvgPollMs={coordinator.AveragePollDurationMs:F1} | MaxPollMs={coordinator.MaxPollDurationMs}");
        rows.Add($"UiPingAvgMs={(uiPingSamplesMs.Count > 0 ? uiPingSamplesMs.Average() : 0):F2} | UiPingMaxMs={(uiPingSamplesMs.Count > 0 ? uiPingSamplesMs.Max() : 0):F2}");
        rows.Add($"MinimizedChartFramesDelta={hiddenFramesDelta} | TrayHiddenChartFramesDelta={trayHiddenFramesDelta} | RestoredChartFramesDelta={restoredFramesDelta}");
        rows.Add($"BlackBoxFrames={coordinator.BlackBox.FrameCount} | ActiveEarlyWarnings={coordinator.LatestEarlyWarnings.Count}");
        rows.Add($"LingeringSmartCtl={Process.GetProcessesByName("smartctl").Length} | UnhandledErrors={errors.Count}");
        File.WriteAllLines(reportPath, rows);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    private static async Task WaitForRenderAsync(MainWindow win)
    {
        win.SnapEntranceAnimationToEnd();
        win.UpdateLayout();
        await win.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        await win.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
        await Task.Delay(140);
        win.SnapEntranceAnimationToEnd();
        win.UpdateLayout();
    }

    private static void CaptureWindowPng(Window win, string filePath)
    {
        try
        {
            win.UpdateLayout();
            var dpi = VisualTreeHelper.GetDpi(win);
            int pixelW = Math.Max(1, (int)Math.Round(win.ActualWidth * dpi.DpiScaleX));
            int pixelH = Math.Max(1, (int)Math.Round(win.ActualHeight * dpi.DpiScaleY));
            var rtb = new RenderTargetBitmap(pixelW, pixelH, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            rtb.Render(win);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(filePath);
            encoder.Save(fs);
        }
        catch
        {
            // Ignore transient screenshot error
        }
    }

    private static string ResolveLogDirectory()
    {
        string portableMarker = Path.Combine(AppContext.BaseDirectory, "portable.mode");
        string dir = File.Exists(portableMarker)
            ? Path.Combine(AppContext.BaseDirectory, "data")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemPulsePro");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryWriteErrorLog(string content)
    {
        try
        {
            var path = Path.Combine(ResolveLogDirectory(), "error.log");
            const long maxErrorLogBytes = 256 * 1024;
            if (File.Exists(path) && new FileInfo(path).Length > maxErrorLogBytes)
            {
                var rotated = path + ".1";
                try { File.Move(path, rotated, overwrite: true); } catch { }
            }
            string safeContent = SensitiveTextSanitizer.Sanitize(
                SystemPulsePro.Core.Export.ReportPrivacyRedactor.RedactFreeText(content ?? string.Empty, Environment.MachineName, true));
            File.AppendAllText(path, $"[{DateTime.UtcNow:O}]{Environment.NewLine}{safeContent}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }
    }

    private static void WriteSelfCheckLog(string content)
    {
        try
        {
            var path = Path.Combine(ResolveLogDirectory(), "selfcheck.log");
            File.WriteAllText(path, content);
        }
        catch { }
    }

    private static async Task WaitForProcessExitAsync(int pid, TimeSpan timeout)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            using var cts = new CancellationTokenSource(timeout);
            await proc.WaitForExitAsync(cts.Token);
        }
        catch
        {
            // Parent process already exited or inaccessible
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            // Immediately stop any active diagnostic/stress worker process cleanly before tearing down services
            _serviceProvider?.GetService<ISafetySupervisor>()?.RequestEmergencyStop("Application exiting.", immediateKill: true);
        }
        catch { }

        try
        {
            _serviceProvider?.GetService<NativeSystemTrayService>()?.Dispose();
            _serviceProvider?.GetService<SingleInstanceActivationService>()?.Dispose();
            _serviceProvider?.GetService<MainWindowViewModel>()?.Dispose();
            _serviceProvider?.GetService<TelemetryCoordinator>()?.Dispose();
            _serviceProvider?.Dispose();
        }
        catch { }

        try
        {
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;
        }
        catch { }

        base.OnExit(e);
    }
}
