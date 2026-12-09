using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SystemPulsePro.App.Controls;
using SystemPulsePro.App.Services;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.App.ViewModels;

public sealed partial class BenchmarkViewModel : ModuleViewModelBase
{
    private readonly IBenchmarkService _benchmarkService;
    private readonly IHistoryRepository _historyRepo;
    private readonly ISettingsService _settingsService;
    private readonly TelemetryCoordinator _coordinator;
    private readonly LocalizationService _localization;
    private CancellationTokenSource? _runCts;
    private Core.Analytics.DriveBenchmarkSafetyResult? _currentSafety;

    public override string ModuleKey => "benchmark";
    public override string Title => _localization.Get("Benchmark.Title");
    public override string Subtitle => _localization.Get("Benchmark.Subtitle");

    [ObservableProperty] private string _selectedDriveRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
    [ObservableProperty] private int _testFileSizeMb = 256;
    [ObservableProperty] private int _durationSeconds = 5;
    [ObservableProperty] private bool _readOnlyMode;
    [ObservableProperty] private BenchmarkPreset _selectedPreset = BenchmarkPreset.QuickSafe;

    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _isTargetDriveBlocked;
    [ObservableProperty] private bool _canStartBenchmark = true;
    [ObservableProperty] private string _safetyWarningBanner = string.Empty;
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private string _statusMessage = "Ready. Benchmarks strictly use an isolated temporary scratch file and remove it automatically.";
    [ObservableProperty] private string _engineBanner = "Checking DiskSpd availability...";

    // Latest result KPIs
    [ObservableProperty] private string _seqReadDisplay = "N/A";
    [ObservableProperty] private string _seqWriteDisplay = "N/A";
    [ObservableProperty] private string _rand4KReadDisplay = "N/A";
    [ObservableProperty] private string _rand4KWriteDisplay = "N/A";
    [ObservableProperty] private string _rand4KReadIopsDisplay = "N/A";
    [ObservableProperty] private string _rand4KWriteIopsDisplay = "N/A";
    [ObservableProperty] private string _lastResultNotes = string.Empty;

    public ObservableCollection<string> AvailableDrives { get; } = [];
    public ObservableCollection<int> SizeOptionsMb { get; } = [64, 128, 256, 512, 1024];
    public ObservableCollection<int> DurationOptionsSec { get; } = [3, 5, 10, 15];
    public ObservableCollection<BenchmarkPreset> PresetOptions { get; } = [BenchmarkPreset.QuickSafe, BenchmarkPreset.Standard, BenchmarkPreset.ThoroughReadOnly];
    public ObservableCollection<BenchmarkPhaseResult> CurrentPhases { get; } = [];
    public ObservableCollection<BenchmarkRunResult> PastRuns { get; } = [];

    public BenchmarkViewModel(
        IBenchmarkService benchmarkService,
        IHistoryRepository historyRepo,
        ISettingsService settingsService,
        TelemetryCoordinator coordinator,
        LocalizationService localization)
    {
        _benchmarkService = benchmarkService;
        _historyRepo = historyRepo;
        _settingsService = settingsService;
        _coordinator = coordinator;
        _localization = localization;
        _localization.LanguageChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Subtitle));
        };
        RefreshDrivesAndEngine();
    }

    private bool _syncingPreset;

    partial void OnSelectedDriveRootChanged(string value) => EvaluateTargetDriveSafety();
    partial void OnIsRunningChanged(bool value) => UpdateCanStart();

    partial void OnSelectedPresetChanged(BenchmarkPreset value)
    {
        if (_syncingPreset) return;
        _syncingPreset = true;
        try
        {
            switch (value)
            {
                case BenchmarkPreset.QuickSafe:
                    TestFileSizeMb = 256;
                    DurationSeconds = 5;
                    ReadOnlyMode = false;
                    break;
                case BenchmarkPreset.Standard:
                    TestFileSizeMb = 512;
                    DurationSeconds = 10;
                    ReadOnlyMode = false;
                    break;
                case BenchmarkPreset.ThoroughReadOnly:
                    TestFileSizeMb = 512;
                    DurationSeconds = 10;
                    ReadOnlyMode = true;
                    break;
            }
        }
        finally
        {
            _syncingPreset = false;
        }
    }

    partial void OnReadOnlyModeChanged(bool value)
    {
        if (_syncingPreset) return;
        if (!value && SelectedPreset == BenchmarkPreset.ThoroughReadOnly)
        {
            _syncingPreset = true;
            try { SelectedPreset = BenchmarkPreset.Standard; }
            finally { _syncingPreset = false; }
        }
    }

    public override async Task OnActivatedAsync()
    {
        RefreshDrivesAndEngine();
        EvaluateTargetDriveSafety();
        var history = await _historyRepo.GetBenchmarkHistoryAsync(20);
        PastRuns.Clear();
        foreach (var h in history) PastRuns.Add(h);
    }

    protected override void OnSnapshotUpdated(HardwareSnapshot snapshot, LiveTelemetryRingBuffer buffer, AppSettings settings)
    {
        EvaluateTargetDriveSafety();
    }

    private void RefreshDrivesAndEngine()
    {
        AvailableDrives.Clear();
        try
        {
            foreach (var d in DriveInfo.GetDrives().Where(x => x.IsReady && x.DriveType is DriveType.Fixed or DriveType.Removable))
                AvailableDrives.Add(d.Name);
        }
        catch { }

        if (AvailableDrives.Count > 0)
        {
            // Prefer a healthy physical drive by default so deteriorating drives are never pre-selected
            var drives = _coordinator.LatestSnapshot.StorageDrives;
            var currentSafety = Core.Analytics.DriveBenchmarkSafetyPolicy.Evaluate(SelectedDriveRoot, drives);
            if (!AvailableDrives.Contains(SelectedDriveRoot) || !currentSafety.IsSafeToBenchmark)
            {
                var firstHealthy = AvailableDrives.FirstOrDefault(root =>
                    Core.Analytics.DriveBenchmarkSafetyPolicy.Evaluate(root, drives).IsSafeToBenchmark);
                SelectedDriveRoot = firstHealthy ?? AvailableDrives[0];
            }
        }

        var path = _benchmarkService.ResolveDiskSpdPath(_settingsService.Current.DiskSpdExecutablePath);
        EngineBanner = string.IsNullOrWhiteSpace(path)
            ? "DiskSpd not detected — using Built-in Safe Direct I/O Engine (configure diskspd.exe in Settings for official Microsoft DiskSpd)."
            : $"Microsoft DiskSpd detected: {path}";

        EvaluateTargetDriveSafety();
    }

    private void EvaluateTargetDriveSafety()
    {
        _currentSafety = Core.Analytics.DriveBenchmarkSafetyPolicy.Evaluate(
            SelectedDriveRoot, _coordinator.LatestSnapshot.StorageDrives);
        IsTargetDriveBlocked = !_currentSafety.IsSafeToBenchmark;
        SafetyWarningBanner = IsTargetDriveBlocked ? _currentSafety.SummaryMessage : string.Empty;
        UpdateCanStart();
    }

    private void UpdateCanStart() => CanStartBenchmark = !IsRunning && !IsTargetDriveBlocked;

    [RelayCommand]
    private async Task StartBenchmarkAsync()
    {
        if (IsRunning) return;
        EvaluateTargetDriveSafety();
        if (IsTargetDriveBlocked)
        {
            StatusMessage = SafetyWarningBanner;
            return;
        }

        IsRunning = true;
        ProgressPercent = 0;
        CurrentPhases.Clear();
        _runCts = new CancellationTokenSource();

        var request = new BenchmarkRequest
        {
            TargetDriveRoot = SelectedDriveRoot,
            TestFileSizeMb = TestFileSizeMb,
            DurationSecondsPerPhase = DurationSeconds,
            ReadOnlyMode = ReadOnlyMode,
            Preset = SelectedPreset,
            TargetPhysicalDrive = _currentSafety?.MatchedPhysicalDrive,
            AllowUnhealthyDriveOverride = false
        };

        var progress = new Progress<BenchmarkProgress>(p =>
        {
            ProgressPercent = p.PercentComplete;
            StatusMessage = $"{p.CurrentPhase}: {p.StatusMessage}";
        });

        try
        {
            var result = await _benchmarkService.RunBenchmarkAsync(
                request, _settingsService.Current.DiskSpdExecutablePath, progress, _runCts.Token);

            if (result.Succeeded)
            {
                SeqReadDisplay = FormatVal(result.SequentialReadMbPerSec, "MB/s");
                SeqWriteDisplay = FormatVal(result.SequentialWriteMbPerSec, "MB/s");
                Rand4KReadDisplay = FormatVal(result.Random4KReadMbPerSec, "MB/s");
                Rand4KWriteDisplay = FormatVal(result.Random4KWriteMbPerSec, "MB/s");
                Rand4KReadIopsDisplay = FormatVal(result.Random4KReadIops, "IOPS", "F0");
                Rand4KWriteIopsDisplay = FormatVal(result.Random4KWriteIops, "IOPS", "F0");
                LastResultNotes = $"{result.EngineUsed} · {result.Notes}";
                StatusMessage = $"Benchmark completed on {result.TargetDrive} ({result.Phases.Count} phase(s)).";

                foreach (var ph in result.Phases) CurrentPhases.Add(ph);
                await _historyRepo.InsertBenchmarkResultAsync(result);
                PastRuns.Insert(0, result);
            }
            else
            {
                StatusMessage = result.ErrorMessage ?? "Benchmark failed.";
            }
        }
        finally
        {
            IsRunning = false;
            _runCts?.Dispose();
            _runCts = null;
        }
    }

    [RelayCommand]
    private void CancelBenchmark()
    {
        _runCts?.Cancel();
        StatusMessage = "Cancelling benchmark and cleaning temporary files...";
    }
}

public sealed partial class HardwareInfoViewModel : ModuleViewModelBase
{
    private readonly TelemetryCoordinator _coordinator;
    private List<HardwareInfoEntry> _allEntries = [];

    public override string ModuleKey => "hwinfo";
    public override string Title => "Complete Hardware Information";
    public override string Subtitle => "WMI & SMBIOS inventory, computer age estimation, hardware manufacturing dates, and boot/shutdown history";

    [ObservableProperty] private string _computerSummary = "Loading inventory...";
    [ObservableProperty] private string _boardBiosSummary = "N/A";
    [ObservableProperty] private string _osSummary = "N/A";
    [ObservableProperty] private string _searchQuery = string.Empty;

    // Computer Age & Usage History
    [ObservableProperty] private string _estimatedAgeDisplay = "N/A";
    [ObservableProperty] private AgeConfidenceLevel _ageConfidence = AgeConfidenceLevel.Unavailable;
    [ObservableProperty] private string _ageConfidenceLabel = "UNAVAILABLE";
    [ObservableProperty] private string _ageEvidenceSummary = "Collecting timeline artifacts...";
    [ObservableProperty] private string _ageCaveatDisclaimer = string.Empty;
    [ObservableProperty] private string _firmwareBootModeLabel = "Unknown";
    [ObservableProperty] private string _biosReleaseDateDisplay = "N/A";
    [ObservableProperty] private string _windowsInstallDateDisplay = "N/A";
    [ObservableProperty] private string _lastBootTimeDisplay = "N/A";
    [ObservableProperty] private string _currentUptimeDisplay = "N/A";
    [ObservableProperty] private string _eventLogSummary = "N/A";
    [ObservableProperty] private bool _hasHardwareDates;
    [ObservableProperty] private bool _hasBootEvents;

    public ObservableCollection<HardwareInfoEntry> FilteredEntries { get; } = [];
    public ObservableCollection<AgeEvidenceItem> AgeEvidenceItems { get; } = [];
    public ObservableCollection<HardwareManufactureDateInfo> HardwareManufactureDates { get; } = [];
    public ObservableCollection<BootShutdownEvent> BootShutdownEvents { get; } = [];

    public HardwareInfoViewModel(TelemetryCoordinator coordinator)
    {
        _coordinator = coordinator;
        _coordinator.InventoryUpdated += (_, inv) => LoadInventory(inv);
    }

    public override Task OnActivatedAsync()
    {
        LoadInventory(_coordinator.LatestInventory);
        ApplyAgeInfo(_coordinator.LatestSnapshot.ComputerAge);
        return Task.CompletedTask;
    }

    protected override void OnSnapshotUpdated(HardwareSnapshot snapshot, LiveTelemetryRingBuffer buffer, AppSettings settings)
    {
        ApplyAgeInfo(snapshot.ComputerAge);
    }

    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    [RelayCommand]
    private Task RefreshInventoryAsync() => _coordinator.RefreshInventoryAsync();

    public void LoadInventory(HardwareInventory inv)
    {
        ComputerSummary = $"{inv.ComputerName} · {inv.Manufacturer} {inv.Model}";
        BoardBiosSummary = $"{inv.MotherboardManufacturer} {inv.MotherboardProduct} · BIOS {inv.BiosVendor} {inv.BiosVersion} ({inv.BiosReleaseDate})";
        OsSummary = $"{inv.OsName} (Build {inv.OsBuild}, {inv.OsArchitecture}) · {inv.ComputerAge.FirmwareBootModeLabel}";
        _allEntries = inv.AllEntries.ToList();
        ApplyAgeInfo(inv.ComputerAge);
        ApplyFilter();
    }

    private void ApplyAgeInfo(ComputerAgeAndUsageInfo age)
    {
        EstimatedAgeDisplay = age.EstimatedAgeDisplay;
        AgeConfidence = age.Confidence;
        AgeConfidenceLabel = $"CONFIDENCE: {age.ConfidenceLabel}";
        AgeEvidenceSummary = age.EvidenceSourceSummary;
        AgeCaveatDisclaimer = age.CaveatDisclaimer;
        FirmwareBootModeLabel = age.FirmwareBootModeLabel;
        BiosReleaseDateDisplay = age.BiosReleaseDateDisplay;
        WindowsInstallDateDisplay = age.WindowsInstallDateDisplay;
        LastBootTimeDisplay = age.LastBootTimeDisplay;
        CurrentUptimeDisplay = age.CurrentUptimeDisplay;
        EventLogSummary = age.RecordedBootCount.HasValue
            ? $"{age.EventLogStatusNote} ({age.RecordedBootCount} boots · {age.RecordedCleanShutdownCount ?? 0} clean · {age.RecordedUnexpectedShutdownCount ?? 0} unexpected)"
            : age.EventLogStatusNote;

        SyncCollection(AgeEvidenceItems, age.EvidenceItems);
        SyncCollection(HardwareManufactureDates, age.HardwareManufactureDates);
        HasHardwareDates = HardwareManufactureDates.Count > 0;
        SyncCollection(BootShutdownEvents, age.RecentBootShutdownEvents);
        HasBootEvents = BootShutdownEvents.Count > 0;
    }

    private void ApplyFilter()
    {
        FilteredEntries.Clear();
        var q = SearchQuery?.Trim() ?? string.Empty;
        foreach (var e in _allEntries)
        {
            if (string.IsNullOrEmpty(q) ||
                e.Category.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.Property.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.Value.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                FilteredEntries.Add(e);
            }
        }
    }
}

public sealed partial class HistoryGraphsViewModel : ModuleViewModelBase
{
    private readonly IHistoryRepository _historyRepo;
    private readonly ISettingsService _settingsService;
    private CancellationTokenSource? _loadCts;
    private TemperatureUnit _lastUnit = TemperatureUnit.Celsius;

    public override string ModuleKey => "history";
    public override string Title => "Performance History & Live Graphs";
    public override string Subtitle => "SQLite time-series telemetry explorer across real-time, hourly, daily, and multi-day windows";

    [ObservableProperty] private string _selectedRange = "15 Minutes";
    [ObservableProperty] private int _sampleCount;
    [ObservableProperty] private string _databaseSizeDisplay = "0 KB";
    [ObservableProperty] private double _thermalYMin = 20;
    [ObservableProperty] private double _thermalYMax = 105;
    [ObservableProperty] private string _thermalUnitSuffix = "°C";
    [ObservableProperty] private IReadOnlyList<DateTime> _timestamps = [];
    [ObservableProperty] private IReadOnlyList<ChartSeries> _loadSeries = [];
    [ObservableProperty] private IReadOnlyList<ChartSeries> _thermalSeries = [];
    [ObservableProperty] private IReadOnlyList<ChartSeries> _powerSeries = [];

    public ObservableCollection<string> Ranges { get; } = ["15 Minutes", "1 Hour", "6 Hours", "24 Hours", "7 Days"];

    public HistoryGraphsViewModel(IHistoryRepository historyRepo, ISettingsService settingsService)
    {
        _historyRepo = historyRepo;
        _settingsService = settingsService;
        _lastUnit = settingsService.Current.TemperatureUnit;
        ApplyThermalAxisScale(_lastUnit);
        _settingsService.SettingsChanged += (_, s) =>
        {
            if (s.TemperatureUnit != _lastUnit)
            {
                _lastUnit = s.TemperatureUnit;
                ApplyThermalAxisScale(_lastUnit);
                _ = LoadRangeSafeAsync();
            }
        };
    }

    partial void OnSelectedRangeChanged(string value) => _ = LoadRangeSafeAsync();

    public override Task OnActivatedAsync() => LoadRangeAsync();

    protected override void OnSnapshotUpdated(HardwareSnapshot snapshot, LiveTelemetryRingBuffer buffer, AppSettings settings)
    {
        if (settings.TemperatureUnit != _lastUnit)
        {
            _lastUnit = settings.TemperatureUnit;
            ApplyThermalAxisScale(_lastUnit);
            _ = LoadRangeSafeAsync();
        }
    }

    private void ApplyThermalAxisScale(TemperatureUnit unit)
    {
        if (unit == TemperatureUnit.Fahrenheit)
        {
            ThermalYMin = 68;
            ThermalYMax = 221;
            ThermalUnitSuffix = "°F";
        }
        else
        {
            ThermalYMin = 20;
            ThermalYMax = 105;
            ThermalUnitSuffix = "°C";
        }
    }

    private async Task LoadRangeSafeAsync()
    {
        try { await LoadRangeAsync(); }
        catch (OperationCanceledException) { }
        catch { }
    }

    [RelayCommand]
    private async Task LoadRangeAsync()
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var ct = cts.Token;

        var now = DateTime.UtcNow;
        var from = SelectedRange switch
        {
            "15 Minutes" => now.AddMinutes(-15),
            "1 Hour" => now.AddHours(-1),
            "6 Hours" => now.AddHours(-6),
            "24 Hours" => now.AddHours(-24),
            "7 Days" => now.AddDays(-7),
            _ => now.AddMinutes(-15)
        };

        var samples = await _historyRepo.QuerySamplesAsync(from, now, maxPoints: 400, cancellationToken: ct);
        if (ct.IsCancellationRequested) return;

        var dbBytes = await _historyRepo.GetDatabaseSizeBytesAsync(ct);
        if (ct.IsCancellationRequested) return;

        var unit = _settingsService.Current.TemperatureUnit;
        _lastUnit = unit;
        ApplyThermalAxisScale(unit);

        double? ConvertTemp(double? c) =>
            c.HasValue && unit == TemperatureUnit.Fahrenheit ? (c.Value * 9.0 / 5.0 + 32.0) : c;
        string tUnit = unit == TemperatureUnit.Fahrenheit ? "°F" : "°C";

        DatabaseSizeDisplay = FormatBytes(dbBytes);
        SampleCount = samples.Count;

        Timestamps = samples.Select(s => s.TimestampUtc).ToList();
        LoadSeries =
        [
            new ChartSeries("CPU Load", Color.FromRgb(56, 189, 248), samples.Select(s => s.CpuLoadPercent).ToList(), "%"),
            new ChartSeries("RAM Usage", Color.FromRgb(129, 140, 248), samples.Select(s => s.RamUsagePercent).ToList(), "%"),
            new ChartSeries("GPU Load", Color.FromRgb(34, 197, 94), samples.Select(s => s.GpuLoadPercent).ToList(), "%")
        ];

        ThermalSeries =
        [
            new ChartSeries("CPU Temp", Color.FromRgb(245, 158, 11), samples.Select(s => ConvertTemp(s.CpuTempC)).ToList(), tUnit),
            new ChartSeries("GPU Temp", Color.FromRgb(239, 68, 68), samples.Select(s => ConvertTemp(s.GpuTempC)).ToList(), tUnit),
            new ChartSeries("Storage Peak", Color.FromRgb(168, 85, 247), samples.Select(s => ConvertTemp(s.MaxStorageTempC)).ToList(), tUnit)
        ];

        PowerSeries =
        [
            new ChartSeries("System Power", Color.FromRgb(20, 184, 166), samples.Select(s => s.SystemPowerWatts).ToList(), "W"),
            new ChartSeries("CPU Power", Color.FromRgb(56, 189, 248), samples.Select(s => s.CpuPowerWatts).ToList(), "W"),
            new ChartSeries("GPU Power", Color.FromRgb(34, 197, 94), samples.Select(s => s.GpuPowerWatts).ToList(), "W")
        ];
    }
}

public sealed partial class AlertsViewModel : ModuleViewModelBase
{
    private readonly IHistoryRepository _historyRepo;
    private readonly ISettingsService _settingsService;

    public override string ModuleKey => "alerts";
    public override string Title => "Configurable Alerts";
    public override string Subtitle => "Customize warning/critical thresholds, cooldown windows, and review persisted hardware alert events";

    [ObservableProperty] private int _unacknowledgedCount;
    [ObservableProperty] private string _saveStatus = string.Empty;

    public event EventHandler? AlertsStateChanged;

    public ObservableCollection<AlertRule> Rules { get; } = [];
    public ObservableCollection<AlertEvent> Events { get; } = [];

    public AlertsViewModel(IHistoryRepository historyRepo, ISettingsService settingsService)
    {
        _historyRepo = historyRepo;
        _settingsService = settingsService;
    }

    public override async Task OnActivatedAsync()
    {
        Rules.Clear();
        foreach (var r in _settingsService.Current.AlertRules)
            Rules.Add(CloneRule(r));

        await ReloadEventsAsync();
    }

    private static AlertRule CloneRule(AlertRule r) => new()
    {
        Id = r.Id,
        Name = r.Name,
        Metric = r.Metric,
        WarningThreshold = r.WarningThreshold,
        CriticalThreshold = r.CriticalThreshold,
        IsEnabled = r.IsEnabled,
        CooldownSeconds = r.CooldownSeconds,
        Unit = r.Unit
    };

    public async Task ReloadEventsAsync()
    {
        var list = await _historyRepo.GetAlertEventsAsync(200);
        Events.Clear();
        foreach (var e in list) Events.Add(e);
        UnacknowledgedCount = Events.Count(e => !e.IsAcknowledged);
        AlertsStateChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task SaveRulesAsync()
    {
        var validated = new List<AlertRule>(Rules.Count);
        foreach (var r in Rules)
        {
            if (!double.IsFinite(r.WarningThreshold) || !double.IsFinite(r.CriticalThreshold) ||
                r.WarningThreshold < 0 || r.CriticalThreshold < 0)
            {
                SaveStatus = $"Invalid threshold in '{r.Name}': warning and critical values must be non-negative numbers.";
                return;
            }
            if (r.CriticalThreshold < r.WarningThreshold)
            {
                SaveStatus = $"Invalid thresholds in '{r.Name}': Critical ({r.CriticalThreshold}) must be >= Warning ({r.WarningThreshold}).";
                return;
            }
            r.CooldownSeconds = Math.Clamp(r.CooldownSeconds, 5, 86_400);
            validated.Add(CloneRule(r));
        }

        var s = _settingsService.Current;
        s.AlertRules = validated;
        await _settingsService.SaveAsync(s);
        SaveStatus = $"Saved {validated.Count} alert rule(s) at {DateTime.Now:HH:mm:ss}.";
    }

    [RelayCommand]
    private async Task ResetDefaultRulesAsync()
    {
        var defaults = AppSettings.CreateDefaultAlertRules();
        Rules.Clear();
        foreach (var r in defaults) Rules.Add(r);
        await SaveRulesAsync();
    }

    [RelayCommand]
    private async Task AcknowledgeAllAsync()
    {
        await _historyRepo.AcknowledgeAllAlertsAsync();
        await ReloadEventsAsync();
    }

    [RelayCommand]
    private async Task ClearHistoryAsync()
    {
        await _historyRepo.ClearAlertsAsync();
        await ReloadEventsAsync();
    }
}

public sealed partial class ExportViewModel : ModuleViewModelBase
{
    private readonly IReportExportService _exportService;
    private readonly TelemetryCoordinator _coordinator;
    private readonly IHistoryRepository _historyRepo;
    private readonly ISettingsService _settingsService;
    private readonly ISystemPrivilegeService _privilegeService;

    public override string ModuleKey => "export";
    public override string Title => "Report Export & Compatibility";
    public override string Subtitle => "Generate offline HTML5 reports, CSV exports, and system compatibility reports with default privacy redaction";

    [ObservableProperty] private string _exportDirectory = string.Empty;
    [ObservableProperty] private string _lastExportStatus = "Select a format below to generate an offline report.";
    [ObservableProperty] private string? _lastExportedFile;
    [ObservableProperty] private bool _isExporting;
    [ObservableProperty] private bool _redactSensitiveData = true;

    public ExportViewModel(
        IReportExportService exportService,
        TelemetryCoordinator coordinator,
        IHistoryRepository historyRepo,
        ISettingsService settingsService,
        ISystemPrivilegeService privilegeService)
    {
        _exportService = exportService;
        _coordinator = coordinator;
        _historyRepo = historyRepo;
        _settingsService = settingsService;
        _privilegeService = privilegeService;
    }

    public override Task OnActivatedAsync()
    {
        ExportDirectory = _settingsService.Current.DefaultExportDirectory;
        RedactSensitiveData = _settingsService.Current.RedactSensitiveIdentifiersInExports;
        return Task.CompletedTask;
    }

    [RelayCommand]
    private async Task ExportHtmlAsync()
    {
        await RunExportAsync("html", "HTML Diagnostic Report (*.html)|*.html", async path =>
        {
            var history = await _historyRepo.QuerySamplesAsync(DateTime.UtcNow.AddHours(-24), DateTime.UtcNow, 500);
            var alerts = await _historyRepo.GetAlertEventsAsync(100);
            var benches = await _historyRepo.GetBenchmarkHistoryAsync(20);
            var s = _settingsService.Current;
            return await _exportService.ExportHtmlReportAsync(
                path, _coordinator.LatestSnapshot, _coordinator.LatestInventory, history, alerts, benches,
                s.TemperatureUnit, redactSensitiveData: RedactSensitiveData, developerProfile: s.GetDeveloperProfile());
        });
    }

    [RelayCommand]
    private async Task ExportSnapshotCsvAsync()
    {
        var s = _settingsService.Current;
        await RunExportAsync("snapshot.csv", "CSV Telemetry Snapshot (*.csv)|*.csv", path =>
            _exportService.ExportSnapshotCsvAsync(
                path, _coordinator.LatestSnapshot, _coordinator.LatestInventory,
                redactSensitiveData: RedactSensitiveData, developerProfile: s.GetDeveloperProfile()));
    }

    [RelayCommand]
    private async Task ExportHistoryCsvAsync()
    {
        await RunExportAsync("history.csv", "CSV Historical Series (*.csv)|*.csv", async path =>
        {
            var history = await _historyRepo.QuerySamplesAsync(DateTime.UtcNow.AddDays(-7), DateTime.UtcNow, 5000);
            return await _exportService.ExportHistoryCsvAsync(path, history);
        });
    }

    [RelayCommand]
    private async Task ExportCompatibilityReportAsync()
    {
        var s = _settingsService.Current;
        var env = _privilegeService.GetDiagnosticStatus(s);
        var compat = Core.Analytics.SystemCompatibilityEvaluator.Evaluate(_coordinator.LatestSnapshot, _coordinator.LatestInventory, env);
        await RunExportAsync("compatibility.txt", "System Compatibility Report (*.txt)|*.txt|Markdown (*.md)|*.md", path =>
            _exportService.ExportCompatibilityReportAsync(
                path, compat, redactSensitiveData: RedactSensitiveData, developerProfile: s.GetDeveloperProfile()));
    }

    [RelayCommand]
    private void OpenLastExportedFile()
    {
        var path = LastExportedFile;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch { }
    }

    private async Task RunExportAsync(string suffix, string filter, Func<string, Task<string>> exporter)
    {
        if (IsExporting) return;

        var prefix = RedactSensitiveData ? "SystemPulsePro_Redacted" : $"SystemPulsePro_{Environment.MachineName}";
        var dialog = new SaveFileDialog
        {
            Filter = filter,
            InitialDirectory = Directory.Exists(ExportDirectory) ? ExportDirectory : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            FileName = $"{prefix}_{DateTime.Now:yyyyMMdd_HHmmss}.{suffix}"
        };

        if (dialog.ShowDialog() != true) return;

        IsExporting = true;
        try
        {
            var path = await exporter(dialog.FileName);
            LastExportedFile = path;
            LastExportStatus = $"Successfully exported offline report (Privacy Redaction: {(RedactSensitiveData ? "ON" : "OFF")}) to: {path}";
        }
        catch (Exception ex)
        {
            LastExportStatus = $"Export failed: {ex.Message}";
        }
        finally
        {
            IsExporting = false;
        }
    }
}

public sealed partial class SettingsViewModel : ModuleViewModelBase
{
    private readonly ISettingsService _settingsService;
    private readonly ISystemPrivilegeService _privilegeService;
    private readonly ThemeService _themeService;
    private readonly LocalizationService _localization;
    private readonly AdvancedHardwareAccessViewModel _accessPanel;
    private bool _isLoadingSettings;

    /// <summary>Single source of truth for hardware access mode, privilege, and PawnIO status.</summary>
    public AdvancedHardwareAccessViewModel AccessStatus => _accessPanel;

    public override string ModuleKey => "settings";
    public override string Title => _localization.Get("Settings.Title");
    public override string Subtitle => _localization.Get("Settings.Subtitle");

    [ObservableProperty] private string _selectedLanguage = "English";
    [ObservableProperty] private AppThemeMode _theme = AppThemeMode.Dark;
    [ObservableProperty] private TemperatureUnit _temperatureUnit = TemperatureUnit.Celsius;
    [ObservableProperty] private int _pollingIntervalMs = 2000;
    [ObservableProperty] private int _smartRefreshSeconds = 300;
    [ObservableProperty] private bool _avoidWakingIdleHdds = true;
    [ObservableProperty] private int _historyRetentionDays = 14;
    [ObservableProperty] private int _maxHistoryRows = 500_000;
    [ObservableProperty] private bool _enableHistoryLogging = true;
    [ObservableProperty] private bool _enableAlerts = true;
    [ObservableProperty] private bool _enableEstimatedPowerFallback = true;
    [ObservableProperty] private bool _redactSensitiveIdentifiersInExports = true;
    [ObservableProperty] private bool _showAccessPanelOnStartup = true;
    [ObservableProperty] private string _selectedCurrencyPreset = "BDT (৳)";
    [ObservableProperty] private string _electricityCurrencyCode = "BDT";
    [ObservableProperty] private string _electricityCurrencySymbol = "৳";
    [ObservableProperty] private double _electricityTariffPerKwh = 8.95;
    [ObservableProperty] private string _smartCtlPath = string.Empty;
    [ObservableProperty] private string _diskSpdPath = string.Empty;
    [ObservableProperty] private string _exportDirectory = string.Empty;
    [ObservableProperty] private string _statusMessage = string.Empty;

    // Diagnostics
    [ObservableProperty] private EnvironmentDiagnosticStatus? _diagnostics;

    public ObservableCollection<string> LanguageOptions { get; } = ["English", "বাংলা (Bengali)"];
    public ObservableCollection<AppThemeMode> ThemeModes { get; } = [AppThemeMode.Dark, AppThemeMode.Light];
    public ObservableCollection<TemperatureUnit> TempUnits { get; } = [TemperatureUnit.Celsius, TemperatureUnit.Fahrenheit];
    public ObservableCollection<int> PollingOptionsMs { get; } = [1000, 2000, 3000, 5000, 10000];
    public ObservableCollection<string> CurrencyPresets { get; } = ["BDT (৳)", "USD ($)", "EUR (€)", "GBP (£)", "INR (₹)", "Custom"];

    public SettingsViewModel(
        ISettingsService settingsService,
        ISystemPrivilegeService privilegeService,
        ThemeService themeService,
        LocalizationService localization,
        AdvancedHardwareAccessViewModel accessPanel)
    {
        _settingsService = settingsService;
        _privilegeService = privilegeService;
        _themeService = themeService;
        _localization = localization;
        _accessPanel = accessPanel;
        _localization.LanguageChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Subtitle));
        };
    }

    partial void OnSelectedCurrencyPresetChanged(string value)
    {
        if (_isLoadingSettings) return;
        switch (value)
        {
            case "BDT (৳)":
                ElectricityCurrencyCode = "BDT";
                ElectricityCurrencySymbol = "৳";
                ElectricityTariffPerKwh = 8.95;
                break;
            case "USD ($)":
                ElectricityCurrencyCode = "USD";
                ElectricityCurrencySymbol = "$";
                ElectricityTariffPerKwh = 0.16;
                break;
            case "EUR (€)":
                ElectricityCurrencyCode = "EUR";
                ElectricityCurrencySymbol = "€";
                ElectricityTariffPerKwh = 0.30;
                break;
            case "GBP (£)":
                ElectricityCurrencyCode = "GBP";
                ElectricityCurrencySymbol = "£";
                ElectricityTariffPerKwh = 0.25;
                break;
            case "INR (₹)":
                ElectricityCurrencyCode = "INR";
                ElectricityCurrencySymbol = "₹";
                ElectricityTariffPerKwh = 8.00;
                break;
        }
    }

    public override Task OnActivatedAsync()
    {
        _isLoadingSettings = true;
        try
        {
            var s = _settingsService.Current;
            SelectedLanguage = s.LanguageCode.StartsWith("bn", StringComparison.OrdinalIgnoreCase) ? "বাংলা (Bengali)" : "English";
            Theme = s.Theme;
            TemperatureUnit = s.TemperatureUnit;
            PollingIntervalMs = s.PollingIntervalMs;
            SmartRefreshSeconds = s.SmartRefreshIntervalSeconds;
            AvoidWakingIdleHdds = s.AvoidWakingIdleHdds;
            HistoryRetentionDays = s.HistoryRetentionDays;
            MaxHistoryRows = s.MaxHistoryRows;
            EnableHistoryLogging = s.EnableHistoryLogging;
            EnableAlerts = s.EnableAlerts;
            EnableEstimatedPowerFallback = s.EnableEstimatedPowerFallback;
            RedactSensitiveIdentifiersInExports = s.RedactSensitiveIdentifiersInExports;
            ShowAccessPanelOnStartup = !s.SuppressAdvancedAccessPrompt;
            ElectricityCurrencyCode = s.ElectricityCurrencyCode;
            ElectricityCurrencySymbol = s.ElectricityCurrencySymbol;
            ElectricityTariffPerKwh = s.ElectricityTariffPerKwh;
            SelectedCurrencyPreset = s.ElectricityCurrencyCode.ToUpperInvariant() switch
            {
                "BDT" => "BDT (৳)",
                "USD" => "USD ($)",
                "EUR" => "EUR (€)",
                "GBP" => "GBP (£)",
                "INR" => "INR (₹)",
                _ => "Custom"
            };
            SmartCtlPath = s.SmartCtlExecutablePath ?? string.Empty;
            DiskSpdPath = s.DiskSpdExecutablePath ?? string.Empty;
            ExportDirectory = s.DefaultExportDirectory;
            Diagnostics = _privilegeService.GetDiagnosticStatus(s);
            _accessPanel.RefreshFromCurrentState();
        }
        finally
        {
            _isLoadingSettings = false;
        }
        return Task.CompletedTask;
    }

    [RelayCommand]
    private async Task SaveSettingsAsync()
    {
        var s = _settingsService.Current;
        s.LanguageCode = SelectedLanguage.Contains("বাংলা", StringComparison.OrdinalIgnoreCase) ? "bn" : "en";
        s.Theme = Theme;
        s.TemperatureUnit = TemperatureUnit;
        s.PollingIntervalMs = Math.Clamp(PollingIntervalMs, 1000, 10000);
        s.SmartRefreshIntervalSeconds = Math.Clamp(SmartRefreshSeconds, 60, 3600);
        s.AvoidWakingIdleHdds = AvoidWakingIdleHdds;
        s.HistoryRetentionDays = Math.Clamp(HistoryRetentionDays, 1, 365);
        s.MaxHistoryRows = Math.Clamp(MaxHistoryRows, 10_000, 5_000_000);
        SmartRefreshSeconds = s.SmartRefreshIntervalSeconds;
        HistoryRetentionDays = s.HistoryRetentionDays;
        MaxHistoryRows = s.MaxHistoryRows;
        s.EnableHistoryLogging = EnableHistoryLogging;
        s.EnableAlerts = EnableAlerts;
        s.EnableEstimatedPowerFallback = EnableEstimatedPowerFallback;
        s.RedactSensitiveIdentifiersInExports = RedactSensitiveIdentifiersInExports;
        s.SuppressAdvancedAccessPrompt = !ShowAccessPanelOnStartup;
        s.ElectricityCurrencyCode = string.IsNullOrWhiteSpace(ElectricityCurrencyCode) ? "BDT" : ElectricityCurrencyCode.Trim().ToUpperInvariant();
        s.ElectricityCurrencySymbol = string.IsNullOrWhiteSpace(ElectricityCurrencySymbol) ? "৳" : ElectricityCurrencySymbol.Trim();
        s.ElectricityTariffPerKwh = double.IsFinite(ElectricityTariffPerKwh) && ElectricityTariffPerKwh >= 0
            ? Math.Round(ElectricityTariffPerKwh, 4)
            : 8.95;
        ElectricityTariffPerKwh = s.ElectricityTariffPerKwh;
        s.SmartCtlExecutablePath = string.IsNullOrWhiteSpace(SmartCtlPath) ? null : SmartCtlPath.Trim();
        s.DiskSpdExecutablePath = string.IsNullOrWhiteSpace(DiskSpdPath) ? null : DiskSpdPath.Trim();
        if (!string.IsNullOrWhiteSpace(ExportDirectory))
            s.DefaultExportDirectory = ExportDirectory.Trim();

        await _settingsService.SaveAsync(s);
        _themeService.ApplyTheme(Theme);
        _localization.ApplyLanguage(s.LanguageCode);
        _privilegeService.InvalidateDiagnosticCache();
        Diagnostics = _privilegeService.GetDiagnosticStatus(s);
        _accessPanel.RefreshFromCurrentState(forceInvalidateCache: true);
        StatusMessage = $"Settings saved locally at {DateTime.Now:HH:mm:ss}. Zero telemetry.";
    }

    [RelayCommand]
    private void OpenAccessPanel() => _accessPanel.OpenPanel();

    [RelayCommand]
    private void BrowseSmartCtl()
    {
        var dlg = new OpenFileDialog { Filter = "smartctl.exe|smartctl.exe|Executables (*.exe)|*.exe" };
        if (dlg.ShowDialog() == true) SmartCtlPath = dlg.FileName;
    }

    [RelayCommand]
    private void BrowseDiskSpd()
    {
        var dlg = new OpenFileDialog { Filter = "diskspd.exe|diskspd.exe|Executables (*.exe)|*.exe" };
        if (dlg.ShowDialog() == true) DiskSpdPath = dlg.FileName;
    }
}
