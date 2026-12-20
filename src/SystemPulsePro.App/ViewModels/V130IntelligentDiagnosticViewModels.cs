using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemPulsePro.App.Controls;
using SystemPulsePro.App.Services;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Export;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Security;
using SystemPulsePro.Core.Services;
using SystemPulsePro.Infrastructure.System;

namespace SystemPulsePro.App.ViewModels;

public sealed partial class StorageHealthHistoryViewModel : ModuleViewModelBase
{
    private readonly IHistoryRepository _historyRepo;
    private readonly TelemetryCoordinator _coordinator;
    private readonly LocalizationService _localization;

    public override string ModuleKey => "storage-history";
    public override string Title => _localization.Get("Page.storage-history.Title");
    public override string Subtitle => _localization.Get("Page.storage-history.Subtitle");

    public ObservableCollection<TrackedStorageDriveSummary> TrackedDrives { get; } = [];
    public ObservableCollection<StorageHealthSnapshotRecord> Snapshots { get; } = [];
    public ObservableCollection<StorageAttributeComparisonRow> ComparisonRows { get; } = [];
    public ObservableCollection<HardwareEarlyWarning> ActiveStorageWarnings { get; } = [];

    public string[] TimeRangeOptions { get; } = ["24 Hours", "7 Days", "30 Days", "90 Days", "1 Year"];

    [ObservableProperty] private TrackedStorageDriveSummary? _selectedDrive;
    [ObservableProperty] private HardwareEarlyWarning? _selectedWarning;
    [ObservableProperty] private string _selectedTimeRange = "30 Days";
    [ObservableProperty] private string _summaryText = "Select a physical drive to inspect historical SMART trends.";
    [ObservableProperty] private string _lastChangeText = "N/A";
    [ObservableProperty] private int _snapshotCount;
    [ObservableProperty] private string _warningActionNotice = string.Empty;
    [ObservableProperty] private IReadOnlyList<ChartSeries> _temperatureHistorySeries = [];
    [ObservableProperty] private IReadOnlyList<DateTime> _temperatureHistoryTimestamps = [];

    public StorageHealthHistoryViewModel(
        IHistoryRepository historyRepo,
        TelemetryCoordinator coordinator,
        LocalizationService localization)
    {
        _historyRepo = historyRepo;
        _coordinator = coordinator;
        _localization = localization;
        _localization.LanguageChanged += (_, _) => { OnPropertyChanged(nameof(Title)); OnPropertyChanged(nameof(Subtitle)); };
    }

    public override async Task OnActivatedAsync() => await RefreshHistoryAsync();

    partial void OnSelectedDriveChanged(TrackedStorageDriveSummary? value) => _ = LoadSelectedDriveHistoryAsync();
    partial void OnSelectedTimeRangeChanged(string value) => _ = LoadSelectedDriveHistoryAsync();

    [RelayCommand]
    private async Task RefreshHistoryAsync()
    {
        try
        {
            var drives = await _historyRepo.GetTrackedStorageDrivesAsync();
            TrackedDrives.Clear();
            foreach (var d in drives) TrackedDrives.Add(d);

            ActiveStorageWarnings.Clear();
            foreach (var w in _coordinator.LatestEarlyWarnings.Where(w =>
                w.Category is HardwareWarningCategory.MediaDegradation or HardwareWarningCategory.CableOrInterface or HardwareWarningCategory.EnduranceWear or HardwareWarningCategory.PowerInterruption or HardwareWarningCategory.Thermal))
            {
                ActiveStorageWarnings.Add(w);
            }

            if (SelectedDrive is null && TrackedDrives.Count > 0)
                SelectedDrive = TrackedDrives[0];
            else
                await LoadSelectedDriveHistoryAsync();
        }
        catch (Exception ex)
        {
            SummaryText = $"History load error: {ex.Message}";
        }
    }

    private async Task LoadSelectedDriveHistoryAsync()
    {
        Snapshots.Clear();
        ComparisonRows.Clear();
        if (SelectedDrive is null)
        {
            SnapshotCount = 0;
            SummaryText = "No tracked drive history recorded yet.";
            return;
        }

        int days = SelectedTimeRange switch
        {
            "24 Hours" => 1,
            "7 Days" => 7,
            "30 Days" => 30,
            "90 Days" => 90,
            _ => 365
        };

        var fromUtc = DateTime.UtcNow.AddDays(-days);
        var rows = await _historyRepo.GetStorageHealthHistoryAsync(SelectedDrive.DriveUid, fromUtc, DateTime.UtcNow.AddMinutes(5));
        foreach (var r in rows) Snapshots.Add(r);
        SnapshotCount = rows.Count;

        if (rows.Count == 0)
        {
            SummaryText = $"{SelectedDrive.DisplayModel} — no snapshots in selected range ({SelectedTimeRange}).";
            LastChangeText = "N/A";
            return;
        }

        var first = rows[0];
        var latest = rows[^1];
        LastChangeText = latest.CapturedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        SummaryText = $"{latest.DisplayModel} ({latest.InterfaceBus}) · Status: {latest.HealthState} · {rows.Count} snapshot(s) in {SelectedTimeRange}";

        var comp = DriveIdentityResolver.BuildComparisonTable(rows.Count > 1 ? first : null, latest);
        foreach (var c in comp) ComparisonRows.Add(c);

        var tempValues = rows.Select(r => r.TemperatureC).ToList();
        var tempTimes = rows.Select(r => r.CapturedUtc.ToLocalTime()).ToList();
        TemperatureHistoryTimestamps = tempTimes;
        TemperatureHistorySeries = tempValues.Any(v => v.HasValue)
            ? [new ChartSeries("Drive Temp (°C)", Color.FromRgb(56, 189, 248), tempValues)]
            : [];
    }

    [RelayCommand]
    private void AcknowledgeSelectedWarning()
    {
        if (SelectedWarning is null) return;
        _coordinator.EarlyWarningEngine.Acknowledge(SelectedWarning.DedupKey);
        WarningActionNotice = $"Acknowledged: {SelectedWarning.ComponentName}";
    }

    [RelayCommand]
    private void SnoozeSelectedWarning()
    {
        if (SelectedWarning is null) return;
        _coordinator.EarlyWarningEngine.Snooze(SelectedWarning.DedupKey, TimeSpan.FromHours(4));
        WarningActionNotice = $"Snoozed for 4 hours: {SelectedWarning.ComponentName}";
    }

    [RelayCommand]
    private void ClearResolvedWarnings()
    {
        _coordinator.EarlyWarningEngine.ClearResolved(ActiveStorageWarnings.Select(w => w.DedupKey));
        WarningActionNotice = "Cleared resolved warning states.";
    }
}

public sealed partial class CrashAnalyzerViewModel : ModuleViewModelBase
{
    private readonly TelemetryCoordinator _coordinator;
    private readonly WindowsCrashEventCorrelator _correlator;
    private readonly LocalizationService _localization;

    public override string ModuleKey => "crash-analyzer";
    public override string Title => _localization.Get("Page.crash-analyzer.Title");
    public override string Subtitle => _localization.Get("Page.crash-analyzer.Subtitle");

    public ObservableCollection<CrashIncidentRecord> Incidents { get; } = [];
    public ObservableCollection<BlackBoxFrame> SelectedPreIncidentFrames { get; } = [];

    public int[] WindowOptionsMinutes { get; } = [5, 10, 15, 30];

    [ObservableProperty] private CrashIncidentRecord? _selectedIncident;
    [ObservableProperty] private int _blackBoxWindowMinutes = 10;
    [ObservableProperty] private int _bufferedFramesCount;
    [ObservableProperty] private string _recorderStatusText = "Black Box active (rolling RAM buffer).";
    [ObservableProperty] private string _incidentStatusText = "Click Scan Event Logs to correlate Windows incidents.";
    [ObservableProperty] private string _exportIncidentStatusText = string.Empty;
    [ObservableProperty] private IReadOnlyList<ChartSeries> _preIncidentChartSeries = [];
    [ObservableProperty] private IReadOnlyList<DateTime> _preIncidentChartTimestamps = [];

    private readonly ISettingsService? _settingsService;

    public CrashAnalyzerViewModel(
        TelemetryCoordinator coordinator,
        WindowsCrashEventCorrelator correlator,
        LocalizationService localization,
        ISettingsService? settingsService = null)
    {
        _coordinator = coordinator;
        _correlator = correlator;
        _localization = localization;
        _settingsService = settingsService;
        _localization.LanguageChanged += (_, _) => { OnPropertyChanged(nameof(Title)); OnPropertyChanged(nameof(Subtitle)); };
    }

    partial void OnBlackBoxWindowMinutesChanged(int value)
    {
        _coordinator.BlackBox.WindowMinutes = value;
        UpdateRecorderStatus();
    }

    partial void OnSelectedIncidentChanged(CrashIncidentRecord? value)
    {
        SelectedPreIncidentFrames.Clear();
        if (value is null)
        {
            PreIncidentChartSeries = [];
            PreIncidentChartTimestamps = [];
            return;
        }
        foreach (var f in value.PreIncidentFrames)
            SelectedPreIncidentFrames.Add(f);

        PreIncidentChartTimestamps = value.PreIncidentFrames.Select(f => f.TimestampUtc.ToLocalTime()).ToList();
        var cpuTemps = value.PreIncidentFrames.Select(f => f.CpuTempC).ToList();
        var gpuTemps = value.PreIncidentFrames.Select(f => f.GpuTempC).ToList();
        var series = new List<ChartSeries>();
        if (cpuTemps.Any(v => v.HasValue))
            series.Add(new ChartSeries("CPU °C", Color.FromRgb(251, 146, 60), cpuTemps));
        if (gpuTemps.Any(v => v.HasValue))
            series.Add(new ChartSeries("GPU °C", Color.FromRgb(56, 189, 248), gpuTemps));
        PreIncidentChartSeries = series;
    }

    public override Task OnActivatedAsync()
    {
        UpdateRecorderStatus();
        return ScanEventLogsAsync();
    }

    [RelayCommand]
    private async Task ScanEventLogsAsync()
    {
        UpdateRecorderStatus();
        IncidentStatusText = "Scanning read-only Windows System Event Log...";
        var found = await Task.Run(() => _correlator.CollectRecentIncidents(_coordinator.BlackBox, lookbackDays: 14, maxEvents: 40));
        Incidents.Clear();
        foreach (var inc in found) Incidents.Add(inc);
        SelectedIncident = Incidents.FirstOrDefault();
        IncidentStatusText = Incidents.Count == 0
            ? "No correlated crash, BugCheck, WHEA, or storage error events found in the last 14 days."
            : $"Found {Incidents.Count} correlated Windows incident(s) in the last 14 days.";
    }

    [RelayCommand]
    private void ClearBlackBox()
    {
        _coordinator.BlackBox.Clear();
        UpdateRecorderStatus();
    }

    [RelayCommand]
    private async Task ExportIncidentJsonAsync()
    {
        if (SelectedIncident is null)
        {
            ExportIncidentStatusText = "Select an incident first.";
            return;
        }
        string dir = _settingsService?.Current.DefaultExportDirectory
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SystemPulsePro", "Reports");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, $"SystemPulsePro-Incident-{SelectedIncident.Id}.json");
        string json = JsonSerializer.Serialize(SelectedIncident, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(path, SensitiveTextSanitizer.Sanitize(json));
        ExportIncidentStatusText = $"Exported: {Path.GetFileName(path)}";
    }

    private void UpdateRecorderStatus()
    {
        BufferedFramesCount = _coordinator.BlackBox.FrameCount;
        string mode = _coordinator.BlackBox.IsMemoryOnlyFallback ? "RAM-only safe fallback" : "Rolling RAM + safe checkpoints";
        RecorderStatusText = $"Black Box: {BufferedFramesCount} frames buffered ({_coordinator.BlackBox.WindowMinutes} min window · {mode})";
    }
}

public sealed partial class PcInspectionViewModel : ModuleViewModelBase
{
    private readonly TelemetryCoordinator _coordinator;
    private readonly WindowsCrashEventCorrelator _correlator;
    private readonly ISettingsService _settingsService;
    private readonly LocalizationService _localization;

    private ManualHardwareCheckState _manualState = new();

    public override string ModuleKey => "pc-inspection";
    public override string Title => _localization.Get("Page.pc-inspection.Title");
    public override string Subtitle => _localization.Get("Page.pc-inspection.Subtitle");

    public ObservableCollection<InspectionComponentResult> Components { get; } = [];
    public InspectionMode[] ModeOptions { get; } = Enum.GetValues<InspectionMode>();

    [ObservableProperty] private InspectionMode _selectedMode = InspectionMode.QuickReadOnly;
    [ObservableProperty] private PcInspectionReport? _latestReport;
    [ObservableProperty] private string _overallVerdictText = "Ready — click Start Inspection for a read-only hardware check.";
    [ObservableProperty] private string _coverageSummaryText = "0 checks completed";
    [ObservableProperty] private string _exportStatusText = string.Empty;
    [ObservableProperty] private bool _hideSerialNumbers = true;
    [ObservableProperty] private bool _hideComputerName = true;
    [ObservableProperty] private bool _hideUsernamesAndPaths = true;

    public PcInspectionViewModel(
        TelemetryCoordinator coordinator,
        WindowsCrashEventCorrelator correlator,
        ISettingsService settingsService,
        LocalizationService localization)
    {
        _coordinator = coordinator;
        _correlator = correlator;
        _settingsService = settingsService;
        _localization = localization;
        _localization.LanguageChanged += (_, _) => { OnPropertyChanged(nameof(Title)); OnPropertyChanged(nameof(Subtitle)); };
    }

    private SystemPlatformSecurityInfo? _lastSecurityInfo;

    [RelayCommand]
    private async Task StartInspectionAsync()
    {
        OverallVerdictText = "Running read-only hardware inspection...";
        var incidentsTask = Task.Run(() => _correlator.CollectRecentIncidents(_coordinator.BlackBox, lookbackDays: 14, maxEvents: 25));
        var secTask = Task.Run(() => PlatformSecurityProbe.Probe());
        await Task.WhenAll(incidentsTask, secTask);
        _lastSecurityInfo = secTask.Result;
        RebuildReport(incidentsTask.Result);
    }

    public void RecordManualCheckResult(string checkKey, InspectionComponentStatus status, string notes)
    {
        _manualState = checkKey switch
        {
            "display" => _manualState with { DisplayPixels = status, DisplayNotes = notes },
            "keyboard" => _manualState with { Keyboard = status, KeyboardNotes = notes },
            "mouse" => _manualState with { Mouse = status, MouseNotes = notes },
            "audio" => _manualState with { AudioOutput = status, AudioNotes = notes },
            "mic" => _manualState with { Microphone = status, MicrophoneNotes = notes },
            "webcam" => _manualState with { Webcam = status, WebcamNotes = notes },
            "usb" => _manualState with { UsbPorts = status, UsbNotes = notes },
            _ => _manualState
        };
        if (LatestReport is not null)
            RebuildReport([]);
    }

    private void RebuildReport(IReadOnlyList<CrashIncidentRecord> incidents)
    {
        var privacy = new InspectionPrivacyOptions
        {
            HideSerialNumbers = HideSerialNumbers,
            HideComputerName = HideComputerName,
            HideUsernamesAndPaths = HideUsernamesAndPaths,
            HideNetworkAddresses = true
        };

        var report = PcInspectionEvaluator.Evaluate(
            _coordinator.LatestSnapshot,
            _coordinator.LatestInventory,
            _coordinator.LatestEarlyWarnings,
            incidents,
            _manualState,
            SelectedMode,
            privacy,
            securityInfo: _lastSecurityInfo);

        LatestReport = report;
        OverallVerdictText = $"[{report.OverallStatus.ToString().ToUpperInvariant()}] {report.OverallSummary}";
        CoverageSummaryText = $"{report.ChecksCompleted} Completed · {report.ChecksUnavailable} Unavailable · {report.ChecksRequiringManualConfirmation} Manual Pending";
        Components.Clear();
        foreach (var c in report.Components) Components.Add(c);
    }

    [RelayCommand]
    private async Task ExportPdfAsync()
    {
        if (LatestReport is null) await StartInspectionAsync();
        if (LatestReport is null) return;
        string dir = _settingsService.Current.DefaultExportDirectory;
        Directory.CreateDirectory(dir);
        string lang = _localization.CurrentLanguageCode;
        string path = Path.Combine(dir, $"SystemPulsePro-Inspection-{LatestReport.InspectionId}-{lang}.pdf");
        var (_, shaped) = await UnicodeInspectionPdfExporter.ExportA4PdfAsync(path, LatestReport, lang);
        ExportStatusText = shaped ? $"Unicode A4 PDF exported: {Path.GetFileName(path)}" : $"PDF exported: {Path.GetFileName(path)}";
    }

    [RelayCommand]
    private async Task ExportHtmlAsync()
    {
        if (LatestReport is null) await StartInspectionAsync();
        if (LatestReport is null) return;
        string dir = _settingsService.Current.DefaultExportDirectory;
        Directory.CreateDirectory(dir);
        string lang = _localization.CurrentLanguageCode;
        string path = Path.Combine(dir, $"SystemPulsePro-Inspection-{LatestReport.InspectionId}-{lang}.html");
        await InspectionPdfReportWriter.ExportHtmlAsync(path, LatestReport, languageCode: lang);
        ExportStatusText = $"HTML exported: {Path.GetFileName(path)}";
    }

    [RelayCommand]
    private async Task ExportJsonAsync()
    {
        if (LatestReport is null) await StartInspectionAsync();
        if (LatestReport is null) return;
        string dir = _settingsService.Current.DefaultExportDirectory;
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, $"SystemPulsePro-Inspection-{LatestReport.InspectionId}.json");
        await InspectionPdfReportWriter.ExportJsonAsync(path, LatestReport);
        ExportStatusText = $"JSON exported: {Path.GetFileName(path)}";
    }

    [RelayCommand]
    private async Task ExportCsvAsync()
    {
        if (LatestReport is null) await StartInspectionAsync();
        if (LatestReport is null) return;
        string dir = _settingsService.Current.DefaultExportDirectory;
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, $"SystemPulsePro-Inspection-{LatestReport.InspectionId}.csv");
        await InspectionPdfReportWriter.ExportCsvAsync(path, LatestReport);
        ExportStatusText = $"CSV exported: {Path.GetFileName(path)}";
    }
}
