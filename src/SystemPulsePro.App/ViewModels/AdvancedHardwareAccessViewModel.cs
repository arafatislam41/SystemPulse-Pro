using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemPulsePro.App.Services;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.App.ViewModels;

public sealed record LocalizedCapabilityRow(
    string Key,
    string Title,
    CapabilityAccessState State,
    string BadgeText,
    string DetailText);

/// <summary>
/// ViewModel powering both the persistent compact Header Permission Status indicator
/// and the non-blocking right-side Advanced Hardware Access panel.
/// Dynamically reflects live privilege level, PawnIO driver status, and per-sensor capabilities.
/// </summary>
public sealed partial class AdvancedHardwareAccessViewModel : ObservableObject
{
    private readonly TelemetryCoordinator _coordinator;
    private readonly ISettingsService _settingsService;
    private readonly ISystemPrivilegeService _privilegeService;
    private readonly LocalizationService _localization;
    private readonly object _syncLock = new();

    private HardwareAccessEvaluation? _latestEvaluation;
    private bool _dismissedInSession;
    private bool _startupPromptEvaluated;
    private PawnIoDriverState? _simulatedPawnIoOverride;
    private bool? _simulatedAdminOverride;
    private CancellationTokenSource? _driverSetupCts;

    public Func<string>? CurrentModuleKeyProvider { get; set; }
    public Func<Task>? NavigateToDiagnosticsAsync { get; set; }

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private bool _isLearnMoreExpanded;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusNotice = string.Empty;

    // Integrated In-App PawnIO Driver Setup state (zero raw MessageBox popups)
    [ObservableProperty] private bool _isDriverSetupApprovalVisible;
    [ObservableProperty] private bool _isDriverSetupInProgress;
    [ObservableProperty] private double _driverSetupProgressPercent;
    [ObservableProperty] private string _driverSetupProgressMessage = string.Empty;
    [ObservableProperty] private string _driverPlatformCompatSummary = string.Empty;
    [ObservableProperty] private PawnIoSetupStage _driverSetupStage = PawnIoSetupStage.Idle;

    // Header persistent status indicator properties
    [ObservableProperty] private PermissionStatusKind _permissionStatus = PermissionStatusKind.StandardMode;
    [ObservableProperty] private string _headerStatusText = "Standard Mode";
    [ObservableProperty] private string _headerStatusTooltip = string.Empty;
    [ObservableProperty] private bool _isAdvancedModeActiveAndFunctioning;
    [ObservableProperty] private bool _canShowEnableAdvancedButton = true;
    [ObservableProperty] private bool _isAdministrator;
    [ObservableProperty] private HardwareAccessMode _activeAccessMode = HardwareAccessMode.Standard;

    // Panel live detected environment summary
    [ObservableProperty] private string _detectedPrivilegeDisplay = "Standard User";
    [ObservableProperty] private string _detectedPawnIoDisplay = "Checking...";
    [ObservableProperty] private PawnIoDriverState _detectedPawnIoState = PawnIoDriverState.NotInstalled;
    [ObservableProperty] private string _dynamicSummaryText = string.Empty;
    [ObservableProperty] private string _learnMoreButtonText = "Learn More";

    public ObservableCollection<LocalizedCapabilityRow> AdvancedCapabilities { get; } = [];
    public ObservableCollection<LocalizedCapabilityRow> StandardCapabilities { get; } = [];

    public AdvancedHardwareAccessViewModel(
        TelemetryCoordinator coordinator,
        ISettingsService settingsService,
        ISystemPrivilegeService privilegeService,
        LocalizationService localization)
    {
        _coordinator = coordinator;
        _settingsService = settingsService;
        _privilegeService = privilegeService;
        _localization = localization;

        _localization.LanguageChanged += (_, _) => RefreshFromCurrentState();
    }

    /// <summary>
    /// Optional automated self-check hook ONLY (used by --simulate-pawnio-missing during verification runs)
    /// to test and capture UI behavior when PawnIO is unavailable without modifying the host system driver.
    /// </summary>
    public void SetAutomatedDiagnosticOverride(PawnIoDriverState? pawnIoOverride, bool? adminOverride = null)
    {
        _simulatedPawnIoOverride = pawnIoOverride;
        _simulatedAdminOverride = adminOverride;
        RefreshFromCurrentState();
    }

    public void RefreshFromCurrentState(bool forceInvalidateCache = false)
    {
        var app = Application.Current;
        if (app is not null && !app.Dispatcher.CheckAccess() &&
            !app.Dispatcher.HasShutdownStarted && !app.Dispatcher.HasShutdownFinished &&
            app.Dispatcher.Thread.IsAlive)
        {
            app.Dispatcher.Invoke(() => RefreshFromCurrentState(forceInvalidateCache));
            return;
        }

        if (forceInvalidateCache)
            _privilegeService.InvalidateDiagnosticCache();

        var settings = _settingsService.Current;
        var env = _privilegeService.GetDiagnosticStatus(settings);
        var snap = _coordinator.LatestSnapshot;

        if (_simulatedPawnIoOverride.HasValue || _simulatedAdminOverride.HasValue)
        {
            var overriddenState = _simulatedPawnIoOverride ?? env.PawnIoDiagnostics?.State ?? PawnIoDriverState.NotInstalled;
            bool overriddenAdmin = _simulatedAdminOverride ?? env.IsAdministrator;
            bool overriddenInstalled = overriddenState != PawnIoDriverState.NotInstalled;
            bool overriddenRunning = overriddenState is PawnIoDriverState.RunningAccessible or PawnIoDriverState.RunningInsufficientPermissions;
            env = env with
            {
                IsAdministrator = overriddenAdmin,
                IsPawnIoInstalled = overriddenInstalled,
                PawnIoDiagnostics = new PawnIoDiagnosticInfo(
                    overriddenState,
                    overriddenInstalled,
                    overriddenRunning,
                    overriddenState == PawnIoDriverState.RunningAccessible,
                    overriddenRunning ? "RUNNING" : "Not Registered",
                    overriddenInstalled ? "2.2.0" : null,
                    null, null,
                    overriddenState == PawnIoDriverState.NotInstalled
                        ? "Simulated test state: PawnIO driver not installed."
                        : "Simulated test state.",
                    "Simulated diagnostic check.")
            };

            // When simulating PawnIO missing in Standard Mode, ensure kernel sensors reflect missing driver honestly
            if (overriddenState == PawnIoDriverState.NotInstalled && !overriddenAdmin)
            {
                snap = snap with
                {
                    IsElevated = false,
                    IsPawnIoInstalled = false,
                    ActiveAccessMode = HardwareAccessMode.Standard,
                    Cpu = snap.Cpu with { PackageTemperatureC = null, PackagePowerWatts = null, CorePowerWatts = null, CoreVoltageV = null, CoreClockAverageMhz = null, EffectiveClockAverageMhz = null, CcdTemperatures = [] },
                    Motherboard = snap.Motherboard with { IsSuperIoDetected = false, Temperatures = [], Fans = [], Voltages = [] }
                };
            }
        }

        var eval = HardwareAccessCapabilityEvaluator.Evaluate(snap, env, settings);
        _latestEvaluation = eval;

        PermissionStatus = eval.StatusKind;
        IsAdministrator = eval.IsAdministrator;
        ActiveAccessMode = eval.IsAdvancedModeActiveAndFunctioning ? HardwareAccessMode.Advanced : HardwareAccessMode.Standard;
        IsAdvancedModeActiveAndFunctioning = eval.IsAdvancedModeActiveAndFunctioning;
        CanShowEnableAdvancedButton = !eval.IsAdvancedModeActiveAndFunctioning;

        HeaderStatusText = _localization.Get(eval.StatusTitleKey);
        var baseTooltip = _localization.Get(eval.StatusTooltipKey);
        var clickCue = _localization.Get("PermStatus.ClickToTogglePanel");
        HeaderStatusTooltip = $"{baseTooltip}\n({eval.DynamicSummaryLine})\n{clickCue}";

        DetectedPrivilegeDisplay = _localization.Get(eval.IsAdministrator
            ? "AccessPanel.PrivilegeAdmin"
            : "AccessPanel.PrivilegeStandard");
        DetectedPawnIoState = eval.PawnIoState;
        DetectedPawnIoDisplay = env.PawnIoDiagnostics?.StatusLabel ?? (env.IsPawnIoInstalled ? "Installed" : "Not Installed");
        DynamicSummaryText = eval.DynamicSummaryLine;
        LearnMoreButtonText = _localization.Get(IsLearnMoreExpanded ? "AccessPanel.Btn.HideDetails" : "AccessPanel.Btn.LearnMore");

        SyncCapabilityRows(AdvancedCapabilities, eval.AdvancedAccessCapabilities);
        SyncCapabilityRows(StandardCapabilities, eval.StandardAccessCapabilities);

        // If Advanced Mode becomes active & functioning, never keep a promotional prompt open automatically
        if (eval.IsAdvancedModeActiveAndFunctioning && !_startupPromptEvaluated)
        {
            IsOpen = false;
        }
    }

    /// <summary>
    /// Called strictly AFTER the main Dashboard and initial hardware telemetry snapshot have loaded.
    /// Never triggers UAC automatically; only shows the non-blocking right-side panel when appropriate.
    /// </summary>
    public void EvaluateStartupVisibility()
    {
        RefreshFromCurrentState();
        _startupPromptEvaluated = true;

        if (_latestEvaluation is null)
            return;

        IsOpen = HardwareAccessWorkflow.ShouldAutoShowAccessPanel(
            _latestEvaluation,
            _settingsService.Current,
            _dismissedInSession);
    }

    [RelayCommand]
    public void OpenPanel()
    {
        RefreshFromCurrentState(forceInvalidateCache: true);
        StatusNotice = IsAdvancedModeActiveAndFunctioning
            ? _localization.Get("AccessPanel.Notice.AlreadyActive")
            : string.Empty;
        IsOpen = true;
    }

    [RelayCommand]
    private void TogglePanelFromHeader()
    {
        if (IsOpen)
        {
            _dismissedInSession = true;
            IsOpen = false;
            return;
        }

        // Always allow reopening the centralized Hardware Access Panel after dismissal
        // (in Advanced Mode Active, the panel displays a non-promotional Active status banner — never an upgrade button).
        OpenPanel();
    }

    [RelayCommand]
    private void ClosePanel()
    {
        _dismissedInSession = true;
        IsOpen = false;
    }

    [RelayCommand]
    private async Task ContinueInStandardModeAsync()
    {
        _dismissedInSession = true;
        IsOpen = false;
        StatusNotice = string.Empty;
        await HardwareAccessWorkflow.DismissForSessionAsync(_settingsService);
        RefreshFromCurrentState();
    }

    [RelayCommand]
    private async Task DontShowAgainAsync()
    {
        _dismissedInSession = true;
        IsOpen = false;
        StatusNotice = string.Empty;
        await HardwareAccessWorkflow.PersistDontShowAgainAsync(_settingsService);
        RefreshFromCurrentState();
    }

    [RelayCommand]
    private void ToggleLearnMore()
    {
        IsLearnMoreExpanded = !IsLearnMoreExpanded;
        LearnMoreButtonText = _localization.Get(IsLearnMoreExpanded ? "AccessPanel.Btn.HideDetails" : "AccessPanel.Btn.LearnMore");
    }

    [RelayCommand]
    private async Task OpenSensorDiagnosticsAsync()
    {
        if (NavigateToDiagnosticsAsync is not null)
            await NavigateToDiagnosticsAsync();
    }

    [RelayCommand]
    private async Task EnableAdvancedModeAsync()
    {
        if (IsBusy) return;
        RefreshFromCurrentState(forceInvalidateCache: true);

        if (_latestEvaluation is null)
            return;

        if (_latestEvaluation.IsAdvancedModeActiveAndFunctioning)
        {
            StatusNotice = _localization.Get("AccessPanel.Notice.AlreadyActive");
            return;
        }

        // Case 1: PawnIO driver is missing — automatically initiate the seamless integrated driver setup workflow
        // inside SystemPulse Pro (check platform compatibility, clearly inform user, obtain explicit in-app approval).
        if (_latestEvaluation.PawnIoState == PawnIoDriverState.NotInstalled)
        {
            var compat = _privilegeService.CheckPawnIoPlatformCompatibility();
            DriverPlatformCompatSummary = compat.Summary;

            if (!compat.IsSupported)
            {
                IsDriverSetupApprovalVisible = false;
                IsDriverSetupInProgress = false;
                DriverSetupStage = PawnIoSetupStage.Failed;
                StatusNotice = compat.Summary;
                return;
            }

            DriverSetupStage = PawnIoSetupStage.AwaitingUserApproval;
            IsDriverSetupApprovalVisible = true;
            IsDriverSetupInProgress = false;
            StatusNotice = string.Empty;
            return;
        }

        if (_latestEvaluation.PawnIoState == PawnIoDriverState.BlockedOrIncompatible)
        {
            StatusNotice = _localization.Get("AccessPanel.Notice.PawnIoBlocked");
            if (_latestEvaluation.IsAdministrator)
                return;
        }

        // Case 2: PawnIO is installed (running or stopped) — if already elevated, reinitialize hardware handles
        // and verify live PawnIO accessibility; otherwise request legitimate Windows UAC elevation.
        IsBusy = true;
        try
        {
            if (_latestEvaluation.IsAdministrator)
            {
                await _coordinator.ReinitializeAndRefreshAsync();
                RefreshFromCurrentState(forceInvalidateCache: true);
                StatusNotice = IsAdvancedModeActiveAndFunctioning
                    ? _localization.Get("AccessPanel.Notice.AlreadyActive")
                    : _localization.Get("AccessPanel.Notice.PawnIoBlocked");
                return;
            }

            string activePage = CurrentModuleKeyProvider?.Invoke() ?? "dashboard";
            var outcome = await HardwareAccessWorkflow.RequestAdministratorElevationAsync(
                _settingsService,
                _privilegeService,
                activePage,
                _latestEvaluation.IsAdministrator);

            switch (outcome)
            {
                case ElevationRelaunchOutcome.LaunchedElevated:
                    Application.Current?.Shutdown();
                    break;
                case ElevationRelaunchOutcome.AlreadyElevated:
                    await _coordinator.ReinitializeAndRefreshAsync();
                    RefreshFromCurrentState(forceInvalidateCache: true);
                    StatusNotice = IsAdvancedModeActiveAndFunctioning
                        ? _localization.Get("AccessPanel.Notice.AlreadyActive")
                        : _localization.Get("AccessPanel.Notice.PawnIoBlocked");
                    break;
                case ElevationRelaunchOutcome.CancelledOrDenied:
                default:
                    // Continue normally in Standard Mode without displaying repeated prompts
                    StatusNotice = _localization.Get("AccessPanel.Notice.UacCancelled");
                    RefreshFromCurrentState(forceInvalidateCache: true);
                    break;
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Runs strictly AFTER the user explicitly clicks "Approve & Install Driver" in the in-app approval card.
    /// Automatically obtains & verifies the official signed package, shows real-time progress inside SystemPulse Pro,
    /// performs silent installation (with standard UAC), verifies driver accessibility, and activates Advanced Mode.
    /// </summary>
    [RelayCommand]
    private async Task ApproveAndInstallPawnIoAsync()
    {
        if (IsBusy) return;

        IsDriverSetupApprovalVisible = false;
        IsDriverSetupInProgress = true;
        IsBusy = true;
        DriverSetupProgressPercent = 6;
        DriverSetupStage = PawnIoSetupStage.CheckingCompatibility;
        DriverSetupProgressMessage = "Starting verified PawnIO driver setup...";
        StatusNotice = string.Empty;

        _driverSetupCts?.Dispose();
        _driverSetupCts = new CancellationTokenSource();

        var progress = new Progress<PawnIoSetupProgress>(p =>
        {
            DriverSetupStage = p.Stage;
            DriverSetupProgressPercent = p.Percent;
            DriverSetupProgressMessage = p.Message;
        });

        try
        {
            string activePage = CurrentModuleKeyProvider?.Invoke() ?? "dashboard";
            bool currentlyAdmin = _latestEvaluation?.IsAdministrator ?? false;

            var result = await HardwareAccessWorkflow.ExecuteApprovedPawnIoSetupAsync(
                _settingsService,
                _privilegeService,
                activePage,
                currentlyAdmin,
                progress,
                _driverSetupCts.Token);

            if (result.RequiresElevatedHandoff)
            {
                // Single-UAC elevated instance is starting with --install-pawnio to complete silent install + activation
                Application.Current?.Shutdown();
                return;
            }

            if (result.Succeeded)
            {
                DriverSetupProgressPercent = 98;
                DriverSetupProgressMessage = "Re-initializing hardware telemetry & activating Advanced Mode...";
                await _coordinator.ReinitializeAndRefreshAsync();
                RefreshFromCurrentState(forceInvalidateCache: true);
                DriverSetupProgressPercent = 100;
                DriverSetupStage = PawnIoSetupStage.Completed;
                StatusNotice = _localization.Get("DriverSetup.NoticeSuccess");
                IsDriverSetupInProgress = false;

                if (IsAdvancedModeActiveAndFunctioning)
                {
                    await Task.Delay(900);
                    IsOpen = false;
                }
                return;
            }

            // Cancelled, UAC denied, or failed: gracefully continue in Standard Mode
            IsDriverSetupInProgress = false;
            DriverSetupProgressPercent = 0;
            StatusNotice = result.UserCancelledOrDenied
                ? _localization.Get("AccessPanel.Notice.UacCancelled")
                : result.Summary;
            RefreshFromCurrentState();
        }
        catch (OperationCanceledException)
        {
            IsDriverSetupInProgress = false;
            DriverSetupProgressPercent = 0;
            DriverSetupStage = PawnIoSetupStage.CancelledOrDenied;
            StatusNotice = _localization.Get("DriverSetup.NoticeCancelled");
            RefreshFromCurrentState();
        }
        finally
        {
            IsBusy = false;
            _driverSetupCts?.Dispose();
            _driverSetupCts = null;
        }
    }

    [RelayCommand]
    private void CancelPawnIoSetup()
    {
        _driverSetupCts?.Cancel();
        IsDriverSetupApprovalVisible = false;
        IsDriverSetupInProgress = false;
        DriverSetupProgressPercent = 0;
        DriverSetupStage = PawnIoSetupStage.CancelledOrDenied;
        StatusNotice = _localization.Get("DriverSetup.NoticeCancelled");
        RefreshFromCurrentState();
    }

    /// <summary>
    /// Invoked automatically when SystemPulse Pro relaunches elevated via single-UAC handoff (--install-pawnio)
    /// after explicit user approval in Standard Mode. Re-verifies SHA-256 & Authenticode signature before silent install,
    /// displays live progress in the UI, verifies driver accessibility, re-opens hardware sensors, and activates Advanced Mode.
    /// </summary>
    public async Task CompletePendingElevatedPawnIoInstallAsync(string packagePath, string expectedSha256Hex)
    {
        if (string.IsNullOrWhiteSpace(packagePath))
            return;

        IsOpen = true;
        IsDriverSetupApprovalVisible = false;
        IsDriverSetupInProgress = true;
        IsBusy = true;
        DriverSetupProgressPercent = 68;
        DriverSetupStage = PawnIoSetupStage.VerifyingPackage;
        DriverSetupProgressMessage = "Verifying official signed PawnIO package before silent background install...";
        StatusNotice = string.Empty;

        var progress = new Progress<PawnIoSetupProgress>(p =>
        {
            DriverSetupStage = p.Stage;
            DriverSetupProgressPercent = p.Percent;
            DriverSetupProgressMessage = p.Message;
        });

        try
        {
            var result = await HardwareAccessWorkflow.CompleteVerifiedDriverInstallElevatedAsync(
                _privilegeService,
                packagePath,
                expectedSha256Hex,
                progress);

            if (result.Succeeded)
            {
                DriverSetupProgressPercent = 98;
                DriverSetupProgressMessage = "Activating Advanced Mode sensors...";
                await _coordinator.ReinitializeAndRefreshAsync();
                RefreshFromCurrentState(forceInvalidateCache: true);
                DriverSetupProgressPercent = 100;
                DriverSetupStage = PawnIoSetupStage.Completed;
                IsDriverSetupInProgress = false;
                StatusNotice = _localization.Get("DriverSetup.NoticeSuccess");

                if (IsAdvancedModeActiveAndFunctioning)
                {
                    await Task.Delay(900);
                    IsOpen = false;
                }
            }
            else
            {
                IsDriverSetupInProgress = false;
                DriverSetupProgressPercent = 0;
                StatusNotice = result.Summary;
                RefreshFromCurrentState();
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void SyncCapabilityRows(
        ObservableCollection<LocalizedCapabilityRow> target,
        IReadOnlyList<HardwareCapabilityItem> source)
    {
        lock (_syncLock)
        {
            var desired = source.Select(item => new LocalizedCapabilityRow(
                item.Key,
                _localization.Get(item.TitleKey),
                item.State,
                _localization.Get(item.StatusBadgeKey),
                item.DetailText)).ToList();

            if (target.Count == desired.Count)
            {
                for (int i = 0; i < desired.Count; i++)
                {
                    if (!Equals(target[i], desired[i]))
                        target[i] = desired[i];
                }
                return;
            }

            target.Clear();
            foreach (var row in desired)
                target.Add(row);
        }
    }
}
