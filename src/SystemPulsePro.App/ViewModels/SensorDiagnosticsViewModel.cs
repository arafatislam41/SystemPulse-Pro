using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SystemPulsePro.App.Services;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.App.ViewModels;

public sealed partial class SensorDiagnosticsViewModel : ModuleViewModelBase
{
    private const string SmartmontoolsOfficialUrl = "https://github.com/smartmontools/smartmontools/releases";

    private readonly TelemetryCoordinator _coordinator;
    private readonly ISettingsService _settingsService;
    private readonly ISystemPrivilegeService _privilegeService;
    private readonly ISmartDiagnosticsService _smartService;
    private readonly IReportExportService _exportService;
    private readonly AdvancedHardwareAccessViewModel _accessPanel;

    private IReadOnlyList<SensorDiagnosticEntry> _allDiagnostics = [];

    /// <summary>Single source of truth for privilege level, PawnIO status, and centralized hardware access workflow.</summary>
    public AdvancedHardwareAccessViewModel AccessStatus => _accessPanel;

    public override string ModuleKey => "diagnostics";
    public override string Title => "Hardware Access & Sensor Diagnostics";
    public override string Subtitle => "Standard/Advanced access modes, signed PawnIO driver lifecycle, LHM & smartctl versions, and 8-state sensor diagnostics";

    // Access Mode & Runtime Metadata
    [ObservableProperty] private HardwareAccessMode _activeAccessMode = HardwareAccessMode.Standard;
    [ObservableProperty] private string _activeAccessModeLabel = "STANDARD MODE";
    [ObservableProperty] private HardwareAccessMode _preferredAccessMode = HardwareAccessMode.Standard;
    [ObservableProperty] private string _lhmVersionDisplay = "LibreHardwareMonitor 0.9.6";
    [ObservableProperty] private string _portableModeDisplay = "Standard AppData";
    [ObservableProperty] private string _hvciStatusDisplay = "Checking...";
    [ObservableProperty] private string _secureBootStatusDisplay = "Checking...";
    [ObservableProperty] private string _lastSuccessfulPollDisplay = "Pending...";
    [ObservableProperty] private bool _isSnapshotStale;

    // Hardware access summary cards
    [ObservableProperty] private bool _isAdministrator;
    [ObservableProperty] private string _privilegeBadge = "STANDARD USER";
    [ObservableProperty] private HealthState _privilegeHealth = HealthState.Warning;
    [ObservableProperty] private string _privilegeDetail = "Running with standard user privileges.";

    [ObservableProperty] private PawnIoDriverState _pawnIoState = PawnIoDriverState.NotInstalled;
    [ObservableProperty] private string _pawnIoBadge = "NOT INSTALLED";
    [ObservableProperty] private string _pawnIoVersionDisplay = "Driver Version: N/A";
    [ObservableProperty] private string _pawnIoServiceSummary = "SCM Service: Checking...";
    [ObservableProperty] private string _pawnIoDetail = "Checking signed PawnIO driver registration...";

    [ObservableProperty] private bool _isSmartCtlAvailable;
    [ObservableProperty] private string _smartCtlBadge = "CHECKING";
    [ObservableProperty] private HealthState _smartCtlHealth = HealthState.Unknown;
    [ObservableProperty] private string _smartCtlPathDisplay = "N/A";
    [ObservableProperty] private string _smartCtlDetail = "Probing smartctl.exe...";

    [ObservableProperty] private string _securityPostureBanner =
        "Windows Security Intact: SystemPulse Pro NEVER disables Secure Boot, HVCI Memory Integrity, UAC, or Windows Defender. All hardware monitoring is strictly read-only and 100% offline.";

    [ObservableProperty] private string _hardwareCoverageNote =
        "Note: Even in Advanced Hardware Mode (Administrator + PawnIO), motherboard firmware, SuperIO wiring, or GPU architecture determines which sensors exist. Unsupported metrics always display N/A.";

    // Availability breakdown counts (all 8 states covered)
    [ObservableProperty] private int _availableCount;
    [ObservableProperty] private int _unavailableCount;
    [ObservableProperty] private int _insufficientPermissionsCount;
    [ObservableProperty] private int _missingDependencyCount;
    [ObservableProperty] private int _unsupportedHardwareCount;
    [ObservableProperty] private int _driverBlockedCount;
    [ObservableProperty] private int _sensorReadFailureCount;
    [ObservableProperty] private int _tempOrStaleCount;

    // Filter & search
    [ObservableProperty] private string _selectedFilter = "All Sensors";
    [ObservableProperty] private string _searchQuery = string.Empty;

    public ObservableCollection<string> FilterOptions { get; } =
    [
        "All Sensors",
        "Unavailable Only",
        "Available",
        "Insufficient Permissions",
        "Missing Dependency",
        "Driver Blocked",
        "Unsupported Hardware",
        "Sensor Read Failure",
        "Temporarily Unavailable",
        "Stale Reading"
    ];

    // Live SmartCtl test runner output
    [ObservableProperty] private bool _isTestingSmartCtl;
    [ObservableProperty] private bool _hasTestOutput;
    [ObservableProperty] private string _testSummary = string.Empty;
    [ObservableProperty] private string _testRawOutput = string.Empty;
    [ObservableProperty] private string _actionNotice = string.Empty;

    public ObservableCollection<SensorDiagnosticEntry> FilteredDiagnostics { get; } = [];

    public SensorDiagnosticsViewModel(
        TelemetryCoordinator coordinator,
        ISettingsService settingsService,
        ISystemPrivilegeService privilegeService,
        ISmartDiagnosticsService smartService,
        IReportExportService exportService,
        AdvancedHardwareAccessViewModel accessPanel,
        UiStateService? uiState = null)
    {
        _coordinator = coordinator;
        _settingsService = settingsService;
        _privilegeService = privilegeService;
        _smartService = smartService;
        _exportService = exportService;
        _accessPanel = accessPanel;
        AttachUiState(uiState, defaultTab: 0);
    }

    [RelayCommand]
    private void CopyDiagnosticsTable()
    {
        var tsv = UiStateService.BuildTsv(
            FilteredDiagnostics,
            ("Domain", d => d.Domain),
            ("Metric", d => d.MetricName),
            ("Value", d => d.CurrentValue),
            ("Status", d => d.StatusLabel),
            ("Source", d => d.DataSource),
            ("Last OK", d => d.LastSuccessDisplay),
            ("Reason", d => d.ReasonDetail),
            ("Solution", d => d.ActionableSolution));
        if (UiStateService.TryCopyText(tsv))
            ActionNotice = $"Copied {FilteredDiagnostics.Count} sensor diagnostic rows (TSV).";
    }

    [RelayCommand]
    private void OpenAccessPanel() => _accessPanel.OpenPanel();

    partial void OnSelectedFilterChanged(string value) => ApplyFilter();
    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    public override Task OnActivatedAsync()
    {
        RefreshEnvironmentCards();
        ApplySnapshot(_coordinator.LatestSnapshot, _coordinator.LiveBuffer, _settingsService.Current);
        return Task.CompletedTask;
    }

    protected override void OnSnapshotUpdated(HardwareSnapshot snapshot, LiveTelemetryRingBuffer buffer, AppSettings settings)
    {
        RefreshEnvironmentCards();
        _allDiagnostics = snapshot.SensorDiagnostics;

        ActiveAccessMode = snapshot.ActiveAccessMode;
        ActiveAccessModeLabel = snapshot.ActiveAccessMode == HardwareAccessMode.Advanced
            ? "ADVANCED HARDWARE MODE"
            : "STANDARD MODE";
        PreferredAccessMode = settings.PreferredAccessMode;
        LhmVersionDisplay = $"LibreHardwareMonitor {snapshot.LibreHardwareMonitorVersion}";
        IsSnapshotStale = snapshot.IsSnapshotStale;
        LastSuccessfulPollDisplay = snapshot.LastSuccessfulPollUtc.HasValue
            ? $"{snapshot.LastSuccessfulPollUtc.Value.ToLocalTime():HH:mm:ss} ({(snapshot.IsSnapshotStale ? "STALE" : "LIVE")})"
            : "Pending...";

        AvailableCount = _allDiagnostics.Count(d => d.Status == SensorAvailabilityReason.Available);
        InsufficientPermissionsCount = _allDiagnostics.Count(d => d.Status == SensorAvailabilityReason.InsufficientPermissions);
        MissingDependencyCount = _allDiagnostics.Count(d => d.Status == SensorAvailabilityReason.MissingDependency);
        UnsupportedHardwareCount = _allDiagnostics.Count(d => d.Status == SensorAvailabilityReason.UnsupportedHardware);
        DriverBlockedCount = _allDiagnostics.Count(d => d.Status == SensorAvailabilityReason.DriverBlocked);
        SensorReadFailureCount = _allDiagnostics.Count(d => d.Status == SensorAvailabilityReason.SensorReadFailure);
        TempOrStaleCount = _allDiagnostics.Count(d => d.Status is SensorAvailabilityReason.TemporarilyUnavailable or SensorAvailabilityReason.StaleReading);
        UnavailableCount = _allDiagnostics.Count - AvailableCount;

        ApplyFilter();
    }

    private void RefreshEnvironmentCards()
    {
        var env = _privilegeService.GetDiagnosticStatus(_settingsService.Current);

        IsAdministrator = env.IsAdministrator;
        PrivilegeBadge = env.IsAdministrator ? "ADMINISTRATOR" : "STANDARD USER";
        PrivilegeHealth = env.IsAdministrator ? HealthState.Healthy : HealthState.Warning;
        PrivilegeDetail = env.IsAdministrator
            ? "Elevated privileges active. Raw SMART IOCTLs and signed PawnIO kernel telemetry are permitted."
            : "Running without Administrator privileges. Standard Mode stays safe; optional elevation unlocks CPU MSR/SMU and SuperIO fans.";

        var p = env.PawnIoDiagnostics;
        if (p is not null)
        {
            PawnIoState = p.State;
            PawnIoBadge = p.StatusLabel.ToUpperInvariant();
            PawnIoVersionDisplay = !string.IsNullOrWhiteSpace(p.DriverVersion)
                ? $"Driver Version: {p.DriverVersion}"
                : "Driver Version: N/A";
            PawnIoServiceSummary = p.LastWin32Error.HasValue
                ? $"SCM: {p.ServiceStatus} · Win32 Error: {p.LastWin32Error}"
                : $"SCM: {p.ServiceStatus} · Device Accessible: {(p.IsDeviceAccessible ? "Yes" : "No")}";
            PawnIoDetail = p.Detail;
        }
        else
        {
            PawnIoState = PawnIoDriverState.NotInstalled;
            PawnIoBadge = "NOT INSTALLED";
            PawnIoVersionDisplay = "Driver Version: N/A";
            PawnIoServiceSummary = "SCM: Unknown";
            PawnIoDetail = env.PawnIoStatusDetail ?? "PawnIO driver status unknown.";
        }

        IsSmartCtlAvailable = env.IsSmartCtlAvailable;
        SmartCtlBadge = !env.IsSmartCtlAvailable
            ? "MISSING"
            : env.IsSmartCtlBundled
                ? "BUNDLED 7.5"
                : "EXTERNAL";
        SmartCtlHealth = env.IsSmartCtlAvailable ? HealthState.Healthy : HealthState.Warning;
        SmartCtlPathDisplay = env.SmartCtlPath ?? "Not detected (expected tools\\smartmontools\\smartctl.exe)";
        SmartCtlDetail = _smartService.LastDiagnostics.LastStatusSummary;

        LhmVersionDisplay = $"LibreHardwareMonitor {env.LibreHardwareMonitorVersion}";
        PortableModeDisplay = env.IsPortableMode ? "Portable Mode (local ./data)" : "Installed Mode (%LocalAppData%)";
        HvciStatusDisplay = env.IsHvciEnabled.HasValue
            ? (env.IsHvciEnabled.Value ? "Enabled (Protected)" : "Off")
            : "Unknown";
        SecureBootStatusDisplay = env.IsSecureBootEnabled.HasValue
            ? (env.IsSecureBootEnabled.Value ? "Enabled (Protected)" : "Off")
            : "Unknown";
        SecurityPostureBanner = env.SecurityPostureSummary;
    }

    private void ApplyFilter()
    {
        var q = SearchQuery?.Trim() ?? string.Empty;

        var desired = _allDiagnostics.Where(d =>
        {
            bool statusMatch = SelectedFilter switch
            {
                "Unavailable Only" => d.IsUnavailable,
                "Available" => d.Status == SensorAvailabilityReason.Available,
                "Insufficient Permissions" => d.Status == SensorAvailabilityReason.InsufficientPermissions,
                "Missing Dependency" => d.Status == SensorAvailabilityReason.MissingDependency,
                "Driver Blocked" => d.Status == SensorAvailabilityReason.DriverBlocked,
                "Unsupported Hardware" => d.Status == SensorAvailabilityReason.UnsupportedHardware,
                "Sensor Read Failure" => d.Status == SensorAvailabilityReason.SensorReadFailure,
                "Temporarily Unavailable" => d.Status == SensorAvailabilityReason.TemporarilyUnavailable,
                "Stale Reading" => d.Status == SensorAvailabilityReason.StaleReading,
                _ => true
            };

            if (!statusMatch) return false;
            if (string.IsNullOrEmpty(q)) return true;

            return d.Domain.Contains(q, StringComparison.OrdinalIgnoreCase)
                || d.MetricName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || d.CurrentValue.Contains(q, StringComparison.OrdinalIgnoreCase)
                || d.DataSource.Contains(q, StringComparison.OrdinalIgnoreCase)
                || d.ReasonDetail.Contains(q, StringComparison.OrdinalIgnoreCase)
                || d.ActionableSolution.Contains(q, StringComparison.OrdinalIgnoreCase);
        }).ToList();

        if (FilteredDiagnostics.Count == desired.Count)
        {
            for (int i = 0; i < desired.Count; i++)
            {
                if (!Equals(FilteredDiagnostics[i], desired[i]))
                    FilteredDiagnostics[i] = desired[i];
            }
            return;
        }

        FilteredDiagnostics.Clear();
        foreach (var item in desired)
            FilteredDiagnostics.Add(item);
    }

    [RelayCommand]
    private async Task ExportDiagnosticReportAsync()
    {
        var s = _settingsService.Current;
        var exportDir = s.DefaultExportDirectory;
        var prefix = s.RedactSensitiveIdentifiersInExports
            ? "SystemPulsePro_HardwareAccess_Redacted"
            : $"SystemPulsePro_HardwareAccess_{Environment.MachineName}";
        var dlg = new SaveFileDialog
        {
            Title = "Export Hardware Access Diagnostic Report",
            Filter = "Diagnostic Report (*.txt)|*.txt|Markdown Report (*.md)|*.md",
            InitialDirectory = Directory.Exists(exportDir)
                ? exportDir
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            FileName = $"{prefix}_{DateTime.Now:yyyyMMdd_HHmmss}.txt"
        };

        if (dlg.ShowDialog() != true)
            return;

        try
        {
            var env = _privilegeService.GetDiagnosticStatus(s);
            var saved = await _exportService.ExportHardwareDiagnosticsReportAsync(
                dlg.FileName,
                _coordinator.LatestSnapshot,
                env,
                redactSensitiveData: s.RedactSensitiveIdentifiersInExports,
                developerProfile: s.GetDeveloperProfile());
            ActionNotice = $"Exported offline hardware access diagnostic report (Redaction: {(s.RedactSensitiveIdentifiersInExports ? "ON" : "OFF")}) to: {saved}";
        }
        catch (Exception ex)
        {
            ActionNotice = $"Failed to export diagnostic report: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task TestSmartCtlAsync()
    {
        if (IsTestingSmartCtl) return;
        IsTestingSmartCtl = true;
        TestSummary = "Running smartctl --scan --json and probing physical drives...";
        HasTestOutput = true;

        try
        {
            var result = await _smartService.RunDiagnosticSelfTestAsync(_settingsService.Current.SmartCtlExecutablePath);
            TestSummary = result.Summary;
            TestRawOutput = result.RawPreview;
            RefreshEnvironmentCards();
        }
        catch (Exception ex)
        {
            TestSummary = $"smartctl test failed: {ex.Message}";
            TestRawOutput = ex.ToString();
        }
        finally
        {
            IsTestingSmartCtl = false;
        }
    }

    [RelayCommand]
    private async Task BrowseSmartCtlAsync()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Locate smartctl.exe (Smartmontools)",
            Filter = "smartctl.exe|smartctl.exe|Executables (*.exe)|*.exe"
        };

        if (dlg.ShowDialog() != true)
            return;

        var s = _settingsService.Current;
        s.SmartCtlExecutablePath = dlg.FileName;
        await _settingsService.SaveAsync(s);
        ActionNotice = $"Configured smartctl.exe path: {dlg.FileName}";
        await _coordinator.ForceRefreshAsync(includeSmart: true);
        RefreshEnvironmentCards();
    }

    [RelayCommand]
    private void OpenSmartmontoolsOfficial()
    {
        var confirm = MessageBox.Show(
            $"Open the official Smartmontools releases page?\n\n{SmartmontoolsOfficialUrl}\n\n" +
            "Note: SystemPulse Pro already bundles unmodified official smartctl.exe 7.5 (GPLv2) in tools\\smartmontools\\.",
            "Official Smartmontools Releases",
            MessageBoxButton.YesNo,
            MessageBoxImage.Information);

        if (confirm == MessageBoxResult.Yes)
            _privilegeService.TryOpenOfficialUrl(SmartmontoolsOfficialUrl);
    }

    [RelayCommand]
    private async Task RefreshDiagnosticsAsync()
    {
        ActionNotice = "Refreshing hardware sensors, PawnIO driver status, & SMART diagnostics...";
        _privilegeService.InvalidateDiagnosticCache();
        await _coordinator.ForceRefreshAsync(includeSmart: true);
        _accessPanel.RefreshFromCurrentState(forceInvalidateCache: true);
        RefreshEnvironmentCards();
        ActionNotice = $"Diagnostics refreshed at {DateTime.Now:HH:mm:ss}.";
    }
}
