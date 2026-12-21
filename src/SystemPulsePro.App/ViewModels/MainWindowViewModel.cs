using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemPulsePro.App.Services;
using SystemPulsePro.App.ViewModels.Suite;
using SystemPulsePro.Core.Localization;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.App.ViewModels;

/// <summary>
/// Represents either a collapsible top-level navigation category or a selectable page node
/// inside the two-level tree sidebar.
/// </summary>
public sealed partial class NavigationNode : ObservableObject
{
    public string Key { get; }
    public string LabelKey { get; }
    public string IconGlyph { get; }
    public ModuleViewModelBase? Target { get; }
    public NavigationNode? Parent { get; }
    public ObservableCollection<NavigationNode> Children { get; } = [];

    public bool IsCategory => Target is null;
    public bool IsLeaf => Target is not null;

    [ObservableProperty] private string _label;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _hasSelectedChild;
    [ObservableProperty] private int _badgeCount;

    public bool ShowCollapsedBadge => IsCategory && !IsExpanded && BadgeCount > 0;

    partial void OnIsExpandedChanged(bool value) => OnPropertyChanged(nameof(ShowCollapsedBadge));
    partial void OnBadgeCountChanged(int value) => OnPropertyChanged(nameof(ShowCollapsedBadge));

    public NavigationNode(
        string key,
        string labelKey,
        string iconGlyph,
        LocalizationService loc,
        ModuleViewModelBase? target = null,
        NavigationNode? parent = null,
        bool isExpanded = false)
    {
        Key = key;
        LabelKey = labelKey;
        IconGlyph = iconGlyph;
        Target = target;
        Parent = parent;
        _label = loc.Get(labelKey);
        _isExpanded = isExpanded;
    }

    public NavigationNode AddChild(string key, string labelKey, string iconGlyph, ModuleViewModelBase target, LocalizationService loc)
    {
        var child = new NavigationNode(key, labelKey, iconGlyph, loc, target, parent: this);
        Children.Add(child);
        return child;
    }

    public void RefreshLocalization(LocalizationService loc)
    {
        Label = loc.Get(LabelKey);
        foreach (var child in Children)
            child.RefreshLocalization(loc);
    }
}

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly TelemetryCoordinator _coordinator;
    private readonly ISettingsService _settingsService;
    private readonly ISystemPrivilegeService _privilegeService;
    private readonly ThemeService _themeService;
    private readonly LocalizationService _localization;
    private readonly AlertsViewModel _alertsVm;
    private readonly List<NavigationNode> _allLeafPages = [];
    private bool _isInitializing;
    private bool _disposed;

    public AdvancedHardwareAccessViewModel AccessPanel { get; }
    public SoftwareUpdateViewModel? SoftwareUpdate { get; }

    [ObservableProperty] private ModuleViewModelBase _currentModule;
    [ObservableProperty] private string _currentPageTitle = "System Health Dashboard";
    [ObservableProperty] private string _currentPageSubtitle = "Real-time hardware telemetry, health scoring, and live performance overview";
    [ObservableProperty] private string _lastUpdatedText = "Starting telemetry...";
    [ObservableProperty] private bool _isSnapshotStale;
    [ObservableProperty] private bool _isPaused;
    [ObservableProperty] private bool _isElevated;
    [ObservableProperty] private HealthState _telemetryHealthIndicator = HealthState.Healthy;
    [ObservableProperty] private string _privilegeStatusText = "Standard Mode";
    [ObservableProperty] private string _themeButtonLabel = "Light Mode";
    [ObservableProperty] private string _languageButtonLabel = "বাংলা";
    [ObservableProperty] private int _unacknowledgedAlerts;
    [ObservableProperty] private bool _isRefreshing;

    public ObservableCollection<NavigationNode> NavigationTree { get; } = [];
    public IReadOnlyList<NavigationNode> AllLeafPages => _allLeafPages;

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
        AdvancedHardwareAccessViewModel accessPanelVm,
        CpuBenchmarkViewModel cpuBenchVm,
        GpuBenchmarkViewModel gpuBenchVm,
        MemoryBenchmarkViewModel memBenchVm,
        CpuStressViewModel cpuStressVm,
        GpuStressViewModel gpuStressVm,
        RamTesterViewModel ramTestVm,
        VramTesterViewModel vramTestVm,
        ThermalThrottlingViewModel throttlingVm,
        BottleneckAnalyzerViewModel bottleneckVm,
        HardwareTopologyViewModel topologyVm,
        SoftwareUpdateViewModel? softwareUpdateVm = null,
        StorageHealthHistoryViewModel? storageHistoryVm = null,
        CrashAnalyzerViewModel? crashAnalyzerVm = null,
        PcInspectionViewModel? pcInspectionVm = null,
        DriverManagerViewModel? driverManagerVm = null)
    {
        _coordinator = coordinator;
        _settingsService = settingsService;
        _privilegeService = privilegeService;
        _themeService = themeService;
        _localization = localization;
        _alertsVm = alertsVm;
        AccessPanel = accessPanelVm;
        SoftwareUpdate = softwareUpdateVm;
        AccessPanel.CurrentModuleKeyProvider = () => CurrentModule.ModuleKey;
        AccessPanel.NavigateToDiagnosticsAsync = () => NavigateByKeyAsync("diagnostics");
        dashboardVm.NavigateToModuleAsync = NavigateByKeyAsync;
        if (driverManagerVm is not null)
        {
            dashboardVm.AttachDriverManager(driverManagerVm, async tabIndex =>
            {
                driverManagerVm.OpenFilteredTab(tabIndex);
                await NavigateByKeyAsync("driver-manager");
            });
        }

        // Section 4 Organizational Tree Navigation — Exact 27 distinct modules (0 duplicates, 0 removed)
        var overviewNode = new NavigationNode("dashboard", "Nav.Dashboard", "\uE80F", _localization, dashboardVm);
        NavigationTree.Add(overviewNode);

        var hardwareCat = new NavigationNode("hardware", "Nav.Cat.Hardware", "\uE950", _localization, isExpanded: true);
        hardwareCat.AddChild("cpu", "Nav.Cpu", "\uE950", cpuVm, _localization);
        hardwareCat.AddChild("gpu", "Nav.Gpu", "\uE7F4", gpuVm, _localization);
        hardwareCat.AddChild("ram", "Nav.Ram", "\uE964", ramVm, _localization);
        hardwareCat.AddChild("thermal", "Nav.Thermal", "\uE9CA", thermalVm, _localization);
        hardwareCat.AddChild("battery", "Nav.Battery", "\uE83F", batteryVm, _localization);
        hardwareCat.AddChild("topology", "Nav.Topology", "\uE839", topologyVm, _localization);
        NavigationTree.Add(hardwareCat);

        var storageCat = new NavigationNode("storage", "Nav.Cat.Storage", "\uEDA2", _localization, isExpanded: true);
        storageCat.AddChild("ssd", "Nav.Ssd", "\uEDA2", ssdVm, _localization);
        storageCat.AddChild("hdd", "Nav.Hdd", "\uE7F1", hddVm, _localization);
        if (storageHistoryVm is not null)
            storageCat.AddChild("storage-history", "Nav.StorageHistory", "\uE81C", storageHistoryVm, _localization);
        storageCat.AddChild("benchmark", "Nav.Benchmark", "\uE9D9", benchmarkVm, _localization);
        NavigationTree.Add(storageCat);

        var performanceCat = new NavigationNode("performance", "Nav.Cat.Performance", "\uEC4A", _localization, isExpanded: false);
        performanceCat.AddChild("cpu-bench", "Nav.CpuBench", "\uE950", cpuBenchVm, _localization);
        performanceCat.AddChild("gpu-bench", "Nav.GpuBench", "\uE7F4", gpuBenchVm, _localization);
        performanceCat.AddChild("mem-bench", "Nav.MemBench", "\uE964", memBenchVm, _localization);
        performanceCat.AddChild("bottleneck", "Nav.Bottleneck", "\uE9D2", bottleneckVm, _localization);
        NavigationTree.Add(performanceCat);

        var diagnosticsCat = new NavigationNode("diagnostics-group", "Nav.Cat.Diagnostics", "\uE9D5", _localization, isExpanded: false);
        diagnosticsCat.AddChild("cpu-stress", "Nav.CpuStress", "\uE945", cpuStressVm, _localization);
        diagnosticsCat.AddChild("gpu-stress", "Nav.GpuStress", "\uE7F4", gpuStressVm, _localization);
        diagnosticsCat.AddChild("ram-test", "Nav.RamTest", "\uE964", ramTestVm, _localization);
        diagnosticsCat.AddChild("vram-test", "Nav.VramTest", "\uE7F4", vramTestVm, _localization);
        diagnosticsCat.AddChild("throttling", "Nav.Throttling", "\uE9CA", throttlingVm, _localization);
        if (pcInspectionVm is not null)
            diagnosticsCat.AddChild("pc-inspection", "Nav.PcInspection", "\uE9D5", pcInspectionVm, _localization);
        if (crashAnalyzerVm is not null)
            diagnosticsCat.AddChild("crash-analyzer", "Nav.CrashAnalyzer", "\uE7BA", crashAnalyzerVm, _localization);
        diagnosticsCat.AddChild("diagnostics", "Nav.Diagnostics", "\uE9D5", diagnosticsVm, _localization);
        NavigationTree.Add(diagnosticsCat);

        var systemPowerCat = new NavigationNode("system-power", "Nav.Cat.SystemPower", "\uE770", _localization, isExpanded: false);
        systemPowerCat.AddChild("hwinfo", "Nav.HwInfo", "\uE770", hwInfoVm, _localization);
        systemPowerCat.AddChild("power", "Nav.Power", "\uE945", powerVm, _localization);
        if (driverManagerVm is not null)
            systemPowerCat.AddChild("driver-manager", "Nav.DriverManager", "\uE90F", driverManagerVm, _localization);
        NavigationTree.Add(systemPowerCat);

        var analyticsCat = new NavigationNode("analytics", "Nav.Cat.HistoryAlertsReports", "\uE9D2", _localization, isExpanded: false);
        analyticsCat.AddChild("history", "Nav.History", "\uE9D2", historyVm, _localization);
        analyticsCat.AddChild("alerts", "Nav.Alerts", "\uE7BA", alertsVm, _localization);
        analyticsCat.AddChild("export", "Nav.Export", "\uEDE1", exportVm, _localization);
        NavigationTree.Add(analyticsCat);

        var settingsNode = new NavigationNode("settings", "Nav.Settings", "\uE713", _localization, settingsVm);
        NavigationTree.Add(settingsNode);

        var aboutNode = new NavigationNode("about", "Nav.About", "\uE946", _localization, aboutVm);
        NavigationTree.Add(aboutNode);

        foreach (var root in NavigationTree)
        {
            if (root.IsLeaf)
                _allLeafPages.Add(root);
            else
                _allLeafPages.AddRange(root.Children);
        }

        _currentModule = dashboardVm;
        overviewNode.IsSelected = true;

        _coordinator.SnapshotUpdated += OnSnapshotUpdated;
        _coordinator.AlertsTriggered += OnAlertsTriggered;
        _alertsVm.AlertsStateChanged += OnAlertsStateChanged;
        _localization.LanguageChanged += OnLanguageChanged;
        _settingsService.SettingsChanged += OnSettingsChanged;
    }

    public async Task InitializeAsync(string? initialModuleKey = null, string? pendingVerifiedPawnIoPath = null)
    {
        _isInitializing = true;
        try
        {
            await _coordinator.StartAsync();

            var settings = _settingsService.Current;
            _themeService.ApplyTheme(settings.Theme);
            _localization.ApplyLanguage(settings.LanguageCode);
            ApplyPersistedExpandedCategories(settings.ExpandedNavigationGroups);
            RefreshLocalizedShell();

            var diag = _privilegeService.GetDiagnosticStatus(settings);
            IsElevated = diag.IsAdministrator;
            AccessPanel.RefreshFromCurrentState(forceInvalidateCache: true);
            PrivilegeStatusText = AccessPanel.HeaderStatusText;

            await _alertsVm.ReloadEventsAsync();
            SyncAlertBadge();

            // Restore preserved page after elevated restart (or last selected page)
            var targetKey = !string.IsNullOrWhiteSpace(initialModuleKey) ? initialModuleKey : settings.LastSelectedModuleKey;
            if (!string.IsNullOrWhiteSpace(targetKey))
            {
                var nav = _allLeafPages.FirstOrDefault(n => n.Key.Equals(targetKey, StringComparison.OrdinalIgnoreCase));
                if (nav is not null)
                    await NavigateAsync(nav);
                else
                    CurrentModule.ApplySnapshot(_coordinator.LatestSnapshot, _coordinator.LiveBuffer, settings);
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

            // Non-blocking automatic software update check after startup (respects user schedule & offline safety)
            if (SoftwareUpdate is not null)
            {
                _ = StartDelayedNonBlockingUpdateCheckAsync(SoftwareUpdate);
            }
        }
        finally
        {
            _isInitializing = false;
        }
    }

    private static async Task StartDelayedNonBlockingUpdateCheckAsync(SoftwareUpdateViewModel updateVm)
    {
        try
        {
            await Task.Delay(2500);
            await updateVm.InitializeStartupAsync();
        }
        catch { }
    }

    public Task NavigateByKeyAsync(string moduleKey)
    {
        var node = _allLeafPages.FirstOrDefault(n => n.Key.Equals(moduleKey, StringComparison.OrdinalIgnoreCase));
        return node is not null ? NavigateAsync(node) : Task.CompletedTask;
    }

    private void ApplyPersistedExpandedCategories(List<string>? expandedKeys)
    {
        var set = expandedKeys is not null
            ? new HashSet<string>(expandedKeys, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(["hardware", "storage"], StringComparer.OrdinalIgnoreCase);

        foreach (var node in NavigationTree.Where(n => n.IsCategory))
            node.IsExpanded = set.Contains(node.Key);
    }

    private async Task PersistNavigationStateAsync()
    {
        if (_isInitializing) return;
        try
        {
            var s = _settingsService.Current;
            s.ExpandedNavigationGroups = NavigationTree
                .Where(n => n.IsCategory && n.IsExpanded)
                .Select(n => n.Key)
                .ToList();
            s.LastSelectedModuleKey = CurrentModule.ModuleKey;
            await _settingsService.SaveAsync(s);
        }
        catch { }
    }

    private void RefreshLocalizedShell()
    {
        foreach (var node in NavigationTree)
            node.RefreshLocalization(_localization);

        CurrentPageTitle = _localization.Get($"Page.{CurrentModule.ModuleKey}.Title");
        CurrentPageSubtitle = _localization.Get($"Page.{CurrentModule.ModuleKey}.Subtitle");

        var isDark = _settingsService.Current.Theme == AppThemeMode.Dark;
        ThemeButtonLabel = _localization.Get(isDark ? "Header.LightMode" : "Header.DarkMode");
        LanguageButtonLabel = _localization.CurrentLanguageCode == LocalizationCatalog.BengaliCode ? "EN" : "বাংলা";
        AccessPanel.RefreshFromCurrentState();
        PrivilegeStatusText = AccessPanel.HeaderStatusText;

        var latest = _coordinator.LatestSnapshot;
        if (IsPaused)
        {
            LastUpdatedText = _localization.Get("Header.Paused");
            TelemetryHealthIndicator = HealthState.Warning;
        }
        else if (latest.TimestampUtc != default)
        {
            UpdateLastUpdatedLabel(latest);
        }
    }

    private void UpdateLastUpdatedLabel(HardwareSnapshot snapshot)
    {
        if (IsPaused)
        {
            TelemetryHealthIndicator = HealthState.Warning;
            LastUpdatedText = _localization.Get("Header.Paused");
            return;
        }

        IsSnapshotStale = snapshot.IsSnapshotStale;
        TelemetryHealthIndicator = snapshot.IsSnapshotStale ? HealthState.Warning : HealthState.Healthy;
        var stateWord = _localization.Get(snapshot.IsSnapshotStale ? "Header.Stale" : "Header.Live");
        var sensorsWord = _localization.Get("Header.Sensors");
        LastUpdatedText = $"{stateWord} · {snapshot.TimestampUtc.ToLocalTime():HH:mm:ss} · {snapshot.ActiveSensorCount} {sensorsWord}";
    }

    [RelayCommand]
    private async Task ToggleCategoryAsync(NavigationNode? category)
    {
        if (category is null || !category.IsCategory) return;
        category.IsExpanded = !category.IsExpanded;
        await PersistNavigationStateAsync();
    }

    [RelayCommand]
    private async Task NavigateAsync(NavigationNode? item)
    {
        if (item is null) return;
        if (item.IsCategory)
        {
            await ToggleCategoryAsync(item);
            return;
        }

        if (item.Target is null) return;

        foreach (var leaf in _allLeafPages)
            leaf.IsSelected = leaf == item;

        bool expandedChanged = false;
        foreach (var cat in NavigationTree.Where(n => n.IsCategory))
        {
            bool ownsSelected = item.Parent == cat;
            cat.HasSelectedChild = ownsSelected;
            if (ownsSelected && !cat.IsExpanded)
            {
                cat.IsExpanded = true;
                expandedChanged = true;
            }
        }

        CurrentModule = item.Target;
        CurrentPageTitle = _localization.Get($"Page.{item.Key}.Title");
        CurrentPageSubtitle = _localization.Get($"Page.{item.Key}.Subtitle");
        item.Target.ApplySnapshot(_coordinator.LatestSnapshot, _coordinator.LiveBuffer, _settingsService.Current);
        await item.Target.OnActivatedAsync();

        if (expandedChanged || !string.Equals(_settingsService.Current.LastSelectedModuleKey, item.Key, StringComparison.OrdinalIgnoreCase))
            await PersistNavigationStateAsync();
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
        TelemetryHealthIndicator = IsPaused ? HealthState.Warning : HealthState.Healthy;
        LastUpdatedText = _localization.Get(IsPaused ? "Header.Paused" : "Header.Resuming");
    }

    [RelayCommand]
    private async Task RefreshNowAsync()
    {
        if (IsRefreshing) return;
        IsRefreshing = true;
        try
        {
            _privilegeService.InvalidateDiagnosticCache();
            await _coordinator.ForceRefreshAsync(includeSmart: true);
            AccessPanel.RefreshFromCurrentState(forceInvalidateCache: true);
            PrivilegeStatusText = AccessPanel.HeaderStatusText;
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
        LastUpdatedText = $"{_localization.Get("Header.StatsReset")} · {DateTime.Now:HH:mm:ss}";
    }

    public bool IsWindowMinimized { get; set; }

    public void OnWindowRestored()
    {
        IsWindowMinimized = false;
        if (_disposed) return;
        var latest = _coordinator.LatestSnapshot;
        if (latest.TimestampUtc != default)
        {
            CurrentModule.ApplySnapshot(latest, _coordinator.LiveBuffer, _settingsService.Current);
            UpdateLastUpdatedLabel(latest);
        }
    }

    private void OnSnapshotUpdated(object? sender, HardwareSnapshot snapshot)
    {
        if (_disposed || IsWindowMinimized) return;
        CurrentModule.ApplySnapshot(snapshot, _coordinator.LiveBuffer, _settingsService.Current);
        UpdateLastUpdatedLabel(snapshot);
        if (AccessPanel.IsOpen)
            AccessPanel.RefreshFromCurrentState();
        PrivilegeStatusText = AccessPanel.HeaderStatusText;
    }

    private async void OnAlertsTriggered(object? sender, IReadOnlyList<AlertEvent> events)
    {
        if (_disposed) return;
        try
        {
            await _alertsVm.ReloadEventsAsync();
            SyncAlertBadge();
        }
        catch { }
    }

    private void OnAlertsStateChanged(object? sender, EventArgs e) => SyncAlertBadge();
    private void OnLanguageChanged(object? sender, string lang) => RefreshLocalizedShell();

    private void OnSettingsChanged(object? sender, AppSettings s)
    {
        if (_disposed) return;
        _localization.ApplyLanguage(s.LanguageCode);
        RefreshLocalizedShell();
        CurrentModule.ApplySnapshot(_coordinator.LatestSnapshot, _coordinator.LiveBuffer, s);
    }

    private void SyncAlertBadge()
    {
        UnacknowledgedAlerts = _alertsVm.UnacknowledgedCount;
        var alertNav = _allLeafPages.FirstOrDefault(n => n.Key == "alerts");
        if (alertNav is not null)
        {
            alertNav.BadgeCount = UnacknowledgedAlerts;
            if (alertNav.Parent is not null)
                alertNav.Parent.BadgeCount = UnacknowledgedAlerts;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _coordinator.SnapshotUpdated -= OnSnapshotUpdated;
        _coordinator.AlertsTriggered -= OnAlertsTriggered;
        _alertsVm.AlertsStateChanged -= OnAlertsStateChanged;
        _localization.LanguageChanged -= OnLanguageChanged;
        _settingsService.SettingsChanged -= OnSettingsChanged;
    }
}
