using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemPulsePro.App.Services;
using SystemPulsePro.Core.Localization;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.App.ViewModels;

public sealed partial class NavigationItem : ObservableObject
{
    public string SectionKey { get; }
    public string LabelKey { get; }
    public bool ShowSectionHeader { get; }
    public string Key { get; }
    public string IconGlyph { get; }
    public ModuleViewModelBase Target { get; }

    [ObservableProperty] private string _section;
    [ObservableProperty] private string _label;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private int _badgeCount;

    public NavigationItem(string sectionKey, bool showSectionHeader, string key, string labelKey, string iconGlyph, ModuleViewModelBase target, LocalizationService loc)
    {
        SectionKey = sectionKey;
        LabelKey = labelKey;
        ShowSectionHeader = showSectionHeader;
        Key = key;
        IconGlyph = iconGlyph;
        Target = target;
        _section = loc.Get(sectionKey);
        _label = loc.Get(labelKey);
    }

    public void RefreshLocalization(LocalizationService loc)
    {
        Section = loc.Get(SectionKey);
        Label = loc.Get(LabelKey);
    }
}

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly TelemetryCoordinator _coordinator;
    private readonly ISettingsService _settingsService;
    private readonly ISystemPrivilegeService _privilegeService;
    private readonly ThemeService _themeService;
    private readonly LocalizationService _localization;
    private readonly AlertsViewModel _alertsVm;

    public AdvancedHardwareAccessViewModel AccessPanel { get; }

    [ObservableProperty] private ModuleViewModelBase _currentModule;
    [ObservableProperty] private string _currentPageTitle = "System Health Dashboard";
    [ObservableProperty] private string _currentPageSubtitle = "Real-time hardware telemetry, health scoring, and live performance overview";
    [ObservableProperty] private string _lastUpdatedText = "Starting telemetry...";
    [ObservableProperty] private bool _isSnapshotStale;
    [ObservableProperty] private bool _isPaused;
    [ObservableProperty] private bool _isElevated;
    [ObservableProperty] private string _privilegeStatusText = "Standard Mode";
    [ObservableProperty] private string _themeButtonLabel = "Light Mode";
    [ObservableProperty] private string _languageButtonLabel = "বাংলা";
    [ObservableProperty] private int _unacknowledgedAlerts;
    [ObservableProperty] private bool _isRefreshing;

    public ObservableCollection<NavigationItem> NavigationItems { get; } = [];

    public MainWindowViewModel(
        TelemetryCoordinator coordinator,
        ISettingsService settingsService,
        ISystemPrivilegeService privilegeService,
        ThemeService themeService,
        LocalizationService localization,
        DashboardViewModel dashboardVm,
        SsdNvmeViewModel ssdVm,
        HddSmartViewModel hddVm,
        CpuViewModel cpuVm,
        GpuViewModel gpuVm,
        RamViewModel ramVm,
        BenchmarkViewModel benchmarkVm,
        PowerViewModel powerVm,
        ThermalFanViewModel thermalVm,
        BatteryViewModel batteryVm,
        HardwareInfoViewModel hwInfoVm,
        SensorDiagnosticsViewModel diagnosticsVm,
        HistoryGraphsViewModel historyVm,
        AlertsViewModel alertsVm,
        ExportViewModel exportVm,
        SettingsViewModel settingsVm,
        AboutViewModel aboutVm,
        AdvancedHardwareAccessViewModel accessPanelVm)
    {
        _coordinator = coordinator;
        _settingsService = settingsService;
        _privilegeService = privilegeService;
        _themeService = themeService;
        _localization = localization;
        _alertsVm = alertsVm;
        AccessPanel = accessPanelVm;
        AccessPanel.CurrentModuleKeyProvider = () => CurrentModule.ModuleKey;
        AccessPanel.NavigateToDiagnosticsAsync = async () =>
        {
            var diagNav = NavigationItems.FirstOrDefault(n => n.Key == "diagnostics");
            if (diagNav is not null)
                await NavigateAsync(diagNav);
        };

        // Segoe Fluent Icons / Segoe MDL2 Assets glyphs (built into Windows 10/11)
        NavigationItems.Add(new("Nav.Group.Overview", true, "dashboard", "Nav.Dashboard", "\uE80F", dashboardVm, _localization));
        NavigationItems.Add(new("Nav.Group.Compute", true, "cpu", "Nav.Cpu", "\uE950", cpuVm, _localization));
        NavigationItems.Add(new("Nav.Group.Compute", false, "gpu", "Nav.Gpu", "\uE7F4", gpuVm, _localization));
        NavigationItems.Add(new("Nav.Group.Compute", false, "ram", "Nav.Ram", "\uE964", ramVm, _localization));
        NavigationItems.Add(new("Nav.Group.Storage", true, "ssd", "Nav.Ssd", "\uEDA2", ssdVm, _localization));
        NavigationItems.Add(new("Nav.Group.Storage", false, "hdd", "Nav.Hdd", "\uE7F1", hddVm, _localization));
        NavigationItems.Add(new("Nav.Group.Storage", false, "benchmark", "Nav.Benchmark", "\uE9D9", benchmarkVm, _localization));
        NavigationItems.Add(new("Nav.Group.Environment", true, "power", "Nav.Power", "\uE945", powerVm, _localization));
        NavigationItems.Add(new("Nav.Group.Environment", false, "thermal", "Nav.Thermal", "\uE9CA", thermalVm, _localization));
        NavigationItems.Add(new("Nav.Group.Environment", false, "battery", "Nav.Battery", "\uE83F", batteryVm, _localization));
        NavigationItems.Add(new("Nav.Group.Insights", true, "hwinfo", "Nav.HwInfo", "\uE946", hwInfoVm, _localization));
        NavigationItems.Add(new("Nav.Group.Insights", false, "diagnostics", "Nav.Diagnostics", "\uE9D5", diagnosticsVm, _localization));
        NavigationItems.Add(new("Nav.Group.Insights", false, "history", "Nav.History", "\uE9D2", historyVm, _localization));
        NavigationItems.Add(new("Nav.Group.Insights", false, "alerts", "Nav.Alerts", "\uE7BA", alertsVm, _localization));
        NavigationItems.Add(new("Nav.Group.Tools", true, "export", "Nav.Export", "\uEDE1", exportVm, _localization));
        NavigationItems.Add(new("Nav.Group.Tools", false, "settings", "Nav.Settings", "\uE713", settingsVm, _localization));
        NavigationItems.Add(new("Nav.Group.Tools", false, "about", "Nav.About", "\uE946", aboutVm, _localization));

        _currentModule = dashboardVm;
        NavigationItems[0].IsSelected = true;

        _coordinator.SnapshotUpdated += OnSnapshotUpdated;
        _coordinator.AlertsTriggered += OnAlertsTriggered;
        _alertsVm.AlertsStateChanged += (_, _) => SyncAlertBadge();
        _localization.LanguageChanged += (_, _) => RefreshLocalizedShell();
        _settingsService.SettingsChanged += (_, s) =>
        {
            _localization.ApplyLanguage(s.LanguageCode);
            RefreshLocalizedShell();
            CurrentModule.ApplySnapshot(_coordinator.LatestSnapshot, _coordinator.LiveBuffer, s);
        };
    }

    public async Task InitializeAsync(string? initialModuleKey = null, string? pendingVerifiedPawnIoPath = null)
    {
        await _coordinator.StartAsync();

        var settings = _settingsService.Current;
        _themeService.ApplyTheme(settings.Theme);
        _localization.ApplyLanguage(settings.LanguageCode);
        RefreshLocalizedShell();

        var diag = _privilegeService.GetDiagnosticStatus(settings);
        IsElevated = diag.IsAdministrator;
        AccessPanel.RefreshFromCurrentState();
        PrivilegeStatusText = AccessPanel.HeaderStatusText;

        await _alertsVm.ReloadEventsAsync();
        SyncAlertBadge();

        // Restore preserved page after elevated restart (or last selected page)
        var targetKey = !string.IsNullOrWhiteSpace(initialModuleKey) ? initialModuleKey : settings.LastSelectedModuleKey;
        if (!string.IsNullOrWhiteSpace(targetKey))
        {
            var nav = NavigationItems.FirstOrDefault(n => n.Key.Equals(targetKey, StringComparison.OrdinalIgnoreCase));
            if (nav is not null)
                await NavigateAsync(nav);
        }
        else
        {
            CurrentModule.ApplySnapshot(_coordinator.LatestSnapshot, _coordinator.LiveBuffer, settings);
        }

        // If elevated instance was launched via single-UAC handoff to complete approved silent PawnIO installation:
        if (!string.IsNullOrWhiteSpace(pendingVerifiedPawnIoPath) && IsElevated)
        {
            await AccessPanel.CompletePendingElevatedPawnIoInstallAsync(
                pendingVerifiedPawnIoPath,
                SystemPulsePro.Infrastructure.System.SystemPrivilegeService.OfficialPawnIoSha256);
            PrivilegeStatusText = AccessPanel.HeaderStatusText;
            return;
        }

        // Display the non-blocking right-side Advanced Hardware Access panel ONLY AFTER Dashboard/initial view has loaded
        AccessPanel.EvaluateStartupVisibility();
        PrivilegeStatusText = AccessPanel.HeaderStatusText;
    }

    private void RefreshLocalizedShell()
    {
        foreach (var nav in NavigationItems)
            nav.RefreshLocalization(_localization);

        CurrentPageTitle = _localization.Get($"Page.{CurrentModule.ModuleKey}.Title");
        CurrentPageSubtitle = _localization.Get($"Page.{CurrentModule.ModuleKey}.Subtitle");

        var isDark = _settingsService.Current.Theme == AppThemeMode.Dark;
        ThemeButtonLabel = _localization.Get(isDark ? "Header.LightMode" : "Header.DarkMode");
        LanguageButtonLabel = _localization.CurrentLanguageCode == LocalizationCatalog.BengaliCode ? "EN" : "বাংলা";
        AccessPanel.RefreshFromCurrentState();
        PrivilegeStatusText = AccessPanel.HeaderStatusText;

        var latest = _coordinator.LatestSnapshot;
        if (!IsPaused && latest.TimestampUtc != default)
            UpdateLastUpdatedLabel(latest);
    }

    private void UpdateLastUpdatedLabel(HardwareSnapshot snapshot)
    {
        IsSnapshotStale = snapshot.IsSnapshotStale;
        var stateWord = _localization.Get(snapshot.IsSnapshotStale ? "Header.Stale" : "Header.Live");
        var sensorsWord = _localization.Get("Header.Sensors");
        LastUpdatedText = $"{stateWord} · {snapshot.TimestampUtc.ToLocalTime():HH:mm:ss} · {snapshot.ActiveSensorCount} {sensorsWord}";
    }

    [RelayCommand]
    private async Task NavigateAsync(NavigationItem? item)
    {
        if (item is null) return;
        foreach (var nav in NavigationItems)
            nav.IsSelected = nav == item;

        CurrentModule = item.Target;
        CurrentPageTitle = _localization.Get($"Page.{item.Key}.Title");
        CurrentPageSubtitle = _localization.Get($"Page.{item.Key}.Subtitle");
        item.Target.ApplySnapshot(_coordinator.LatestSnapshot, _coordinator.LiveBuffer, _settingsService.Current);
        await item.Target.OnActivatedAsync();
    }

    [RelayCommand]
    private async Task ToggleThemeAsync()
    {
        var s = _settingsService.Current;
        s.Theme = s.Theme == AppThemeMode.Dark ? AppThemeMode.Light : AppThemeMode.Dark;
        _themeService.ApplyTheme(s.Theme);
        RefreshLocalizedShell();
        await _settingsService.SaveAsync(s);
    }

    [RelayCommand]
    private async Task ToggleLanguageAsync()
    {
        var s = _settingsService.Current;
        s.LanguageCode = _localization.CurrentLanguageCode == LocalizationCatalog.BengaliCode
            ? LocalizationCatalog.EnglishCode
            : LocalizationCatalog.BengaliCode;
        _localization.ApplyLanguage(s.LanguageCode);
        await _settingsService.SaveAsync(s);
    }

    [RelayCommand]
    private void TogglePause()
    {
        IsPaused = !IsPaused;
        _coordinator.IsPaused = IsPaused;
        LastUpdatedText = IsPaused ? "Monitoring paused" : "Resuming live polling...";
    }

    [RelayCommand]
    private async Task RefreshNowAsync()
    {
        if (IsRefreshing) return;
        IsRefreshing = true;
        try
        {
            await _coordinator.ForceRefreshAsync(includeSmart: true);
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    [RelayCommand]
    private void ResetStatistics()
    {
        _coordinator.ResetStatistics();
        LastUpdatedText = $"Stats reset · {DateTime.Now:HH:mm:ss}";
    }

    [RelayCommand]
    private async Task RequestElevationAsync()
    {
        var outcome = await SystemPulsePro.Core.Analytics.HardwareAccessWorkflow.RequestAdministratorElevationAsync(
            _settingsService,
            _privilegeService,
            CurrentModule.ModuleKey,
            IsElevated);

        if (outcome == ElevationRelaunchOutcome.LaunchedElevated)
        {
            Application.Current.Shutdown();
        }
        else if (outcome == ElevationRelaunchOutcome.CancelledOrDenied)
        {
            AccessPanel.RefreshFromCurrentState();
            PrivilegeStatusText = AccessPanel.HeaderStatusText;
        }
    }

    private void OnSnapshotUpdated(object? sender, HardwareSnapshot snapshot)
    {
        CurrentModule.ApplySnapshot(snapshot, _coordinator.LiveBuffer, _settingsService.Current);
        UpdateLastUpdatedLabel(snapshot);
        AccessPanel.RefreshFromCurrentState();
        PrivilegeStatusText = AccessPanel.HeaderStatusText;
    }

    private async void OnAlertsTriggered(object? sender, IReadOnlyList<AlertEvent> events)
    {
        await _alertsVm.ReloadEventsAsync();
        SyncAlertBadge();
    }

    private void SyncAlertBadge()
    {
        UnacknowledgedAlerts = _alertsVm.UnacknowledgedCount;
        var alertNav = NavigationItems.FirstOrDefault(n => n.Key == "alerts");
        if (alertNav is not null)
            alertNav.BadgeCount = UnacknowledgedAlerts;
    }
}
