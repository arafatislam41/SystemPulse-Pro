using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SystemPulsePro.App.Controls;
using SystemPulsePro.App.Services;
using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.App.ViewModels.Suite;

/// <summary>
/// Shared progressive-disclosure ViewModel base for all 7 intensive Benchmark &amp; Stability Testing modules.
/// Enforces explicit user initiation through ISafetySupervisor, live telemetry overlay, immediate Stop,
/// SQLite run history + comparison, and privacy-redacted HTML / CSV / JSON exports.
/// </summary>
public abstract partial class DiagnosticSuiteViewModelBase : ModuleViewModelBase
{
    protected readonly ISafetySupervisor Supervisor;
    protected readonly IHistoryRepository HistoryRepo;
    protected readonly IReportExportService ExportService;
    protected readonly ISettingsService SettingsService;
    protected readonly TelemetryCoordinator Coordinator;

    private CancellationTokenSource? _runCts;
    private Stopwatch? _runStopwatch;
    private bool _historyLoaded;
    private readonly List<ChartEventMarker> _sessionEventMarkers = [];

    protected abstract DiagnosticToolKind ToolKind { get; }
    protected abstract string DefaultEngineDescription { get; }
    protected abstract string DefaultUpstreamAttribution { get; }
    protected virtual string DisclosureLimitationText => string.Empty;

    [ObservableProperty] private DiagnosticRunState _runState = DiagnosticRunState.Idle;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private string _currentStage = "Ready — Click Start to begin";
    [ObservableProperty] private string _statusBannerText = "Idle. All benchmarks and stability tests require explicit manual initiation.";
    [ObservableProperty] private string _safetyWarningText = string.Empty;
    [ObservableProperty] private bool _hasSafetyWarning;
    [ObservableProperty] private string _primaryResultValue = "—";
    [ObservableProperty] private string _primaryResultLabel = "Primary Measurement";
    [ObservableProperty] private string _comparisonDeltaText = "No previous run to compare";
    [ObservableProperty] private string _liveTelemetrySummary = "Waiting for telemetry...";
    [ObservableProperty] private string _liveCpuTempDisplay = "N/A";
    [ObservableProperty] private string _liveGpuTempDisplay = "N/A";
    [ObservableProperty] private string _liveLoadDisplay = "N/A";
    [ObservableProperty] private string _livePowerDisplay = "N/A";
    [ObservableProperty] private string _elapsedTimeDisplay = "00:00";
    [ObservableProperty] private long _errorsDetectedCount;
    [ObservableProperty] private string _errorsDetectedDisplay = "0 errors";
    [ObservableProperty] private IReadOnlyList<ChartSeries> _liveWorkloadSeries = [];
    [ObservableProperty] private IReadOnlyList<ChartSeries> _liveThermalSeries = [];
    [ObservableProperty] private IReadOnlyList<DateTime> _liveChartTimestamps = [];
    [ObservableProperty] private IReadOnlyList<ChartEventMarker> _liveEventMarkers = [];
    [ObservableProperty] private double _thermalYMin = 20;
    [ObservableProperty] private double _thermalYMax = 105;
    [ObservableProperty] private string _thermalUnitSuffix = "°C";
    [ObservableProperty] private string _lastRunHardwareSummary = "—";
    [ObservableProperty] private string _lastRunParametersSummary = "—";
    [ObservableProperty] private string _lastRunNotes = string.Empty;
    [ObservableProperty] private string _engineDisplay = string.Empty;
    [ObservableProperty] private string _upstreamAttributionDisplay = string.Empty;
    [ObservableProperty] private string _exportFeedback = string.Empty;
    [ObservableProperty] private bool _isAdvancedExpanded;
    [ObservableProperty] private DiagnosticRunRecord? _latestRun;
    [ObservableProperty] private DiagnosticRunRecord? _selectedHistoryRun;

    public bool HasDisclosureNotice => !string.IsNullOrWhiteSpace(DisclosureLimitationText);
    public string DisclosureNotice => DisclosureLimitationText;
    public bool CanStart => !IsRunning;
    public bool CanExport => LatestRun is not null && !IsRunning;

    public ObservableCollection<DiagnosticMetricItem> ResultMetrics { get; } = [];
    public ObservableCollection<DiagnosticRunRecord> RunHistory { get; } = [];
    public ObservableCollection<string> ErrorSamples { get; } = [];

    protected DiagnosticSuiteViewModelBase(
        ISafetySupervisor supervisor,
        IHistoryRepository historyRepo,
        IReportExportService exportService,
        ISettingsService settingsService,
        TelemetryCoordinator coordinator,
        UiStateService uiState)
    {
        Supervisor = supervisor;
        HistoryRepo = historyRepo;
        ExportService = exportService;
        SettingsService = settingsService;
        Coordinator = coordinator;

        _engineDisplay = DefaultEngineDescription;
        _upstreamAttributionDisplay = DefaultUpstreamAttribution;

        AttachUiState(uiState, defaultTab: 0);
        _isAdvancedExpanded = GetSavedSectionExpanded($"{ModuleKey}.advanced", defaultExpanded: false);
    }

    partial void OnIsAdvancedExpandedChanged(bool value) => SaveSectionExpanded($"{ModuleKey}.advanced", value);

    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanExport));
        StartTestCommand.NotifyCanExecuteChanged();
        StopTestCommand.NotifyCanExecuteChanged();
    }

    partial void OnLatestRunChanged(DiagnosticRunRecord? value) => OnPropertyChanged(nameof(CanExport));

    partial void OnSelectedHistoryRunChanged(DiagnosticRunRecord? value)
    {
        if (value is not null && !IsRunning)
            ApplyRunToDisplay(value, FindPreviousRun(value));
    }

    public override async Task OnActivatedAsync()
    {
        if (!_historyLoaded)
        {
            _historyLoaded = true;
            await ReloadHistoryAsync();
        }
        RefreshPreCheckBanner();
    }

    protected override void OnSnapshotUpdated(HardwareSnapshot snapshot, LiveTelemetryRingBuffer buffer, AppSettings settings)
    {
        LiveCpuTempDisplay = FormatTemp(snapshot.Cpu.PackageTemperatureC);
        var gpu = snapshot.Gpus.FirstOrDefault();
        LiveGpuTempDisplay = FormatTemp(gpu?.TemperatureC ?? gpu?.HotSpotTemperatureC);
        LiveLoadDisplay = $"CPU {FormatVal(snapshot.Cpu.TotalLoadPercent, "%", "F0")} · GPU {FormatVal(gpu?.CoreLoadPercent, "%", "F0")}";
        double? pwr = snapshot.Cpu.PackagePowerWatts ?? gpu?.PowerWatts ?? snapshot.Power.MeasuredComponentSumWatts;
        LivePowerDisplay = FormatVal(pwr, " W", "F1");
        LiveTelemetrySummary = $"CPU {FormatVal(snapshot.Cpu.TotalLoadPercent, "%", "F0")} ({LiveCpuTempDisplay}) · GPU {FormatVal(gpu?.CoreLoadPercent, "%", "F0")} ({LiveGpuTempDisplay}) · RAM {snapshot.Ram.UsagePercent:F0}%";

        if (IsRunning && _runStopwatch is not null)
        {
            var el = _runStopwatch.Elapsed;
            ElapsedTimeDisplay = $"{(int)el.TotalMinutes:D2}:{el.Seconds:D2}";
        }

        // Update live workload & thermal rolling charts with real telemetry + throttling/error markers
        LiveChartTimestamps = buffer.Timestamps;
        LiveWorkloadSeries =
        [
            new ChartSeries("CPU Load", Color.FromRgb(56, 189, 248), buffer.CpuLoad, "%"),
            new ChartSeries("GPU Load", Color.FromRgb(34, 197, 94), buffer.GpuLoad, "%")
        ];

        bool isF = settings.TemperatureUnit == TemperatureUnit.Fahrenheit;
        ThermalYMin = isF ? 68 : 20;
        ThermalYMax = isF ? 221 : 105;
        ThermalUnitSuffix = isF ? "°F" : "°C";
        IReadOnlyList<double?> Conv(IReadOnlyList<double?> src) =>
            isF ? src.Select(c => c.HasValue ? (c.Value * 9.0 / 5.0 + 32.0) : (double?)null).ToList() : src;

        var thermals = new List<ChartSeries>();
        if (buffer.CpuTemp.Any(v => v.HasValue))
            thermals.Add(new ChartSeries("CPU Temp", Color.FromRgb(245, 158, 11), Conv(buffer.CpuTemp), ThermalUnitSuffix));
        if (buffer.GpuTemp.Any(v => v.HasValue))
            thermals.Add(new ChartSeries("GPU Temp", Color.FromRgb(239, 68, 68), Conv(buffer.GpuTemp), ThermalUnitSuffix));
        LiveThermalSeries = thermals;

        // Detect live throttling events and plot markers on the live timeline
        if (buffer.Timestamps.Count > 0)
        {
            var throttle = Coordinator.LatestThrottling;
            int idx = buffer.Timestamps.Count - 1;
            if (throttle is { AnyThrottlingActive: true })
            {
                if (_sessionEventMarkers.Count == 0 || _sessionEventMarkers[^1].SampleIndex != idx)
                {
                    _sessionEventMarkers.Add(new ChartEventMarker(idx, Color.FromRgb(245, 158, 11), "Throttle"));
                    if (_sessionEventMarkers.Count > 12) _sessionEventMarkers.RemoveAt(0);
                    LiveEventMarkers = _sessionEventMarkers.ToArray();
                }
            }
        }

        if (!IsRunning)
            RefreshPreCheckBanner();
    }

    protected virtual void RefreshPreCheckBanner()
    {
        var check = EvaluateToolPreCheck();
        if (!check.IsAllowed && !string.IsNullOrWhiteSpace(check.HardBlockReason))
        {
            HasSafetyWarning = true;
            SafetyWarningText = check.HardBlockReason;
        }
        else if (check.Warnings.Count > 0)
        {
            HasSafetyWarning = true;
            SafetyWarningText = string.Join(" ", check.Warnings);
        }
        else
        {
            HasSafetyWarning = false;
            SafetyWarningText = string.Empty;
        }
    }

    protected abstract SafetyPreCheckResult EvaluateToolPreCheck();
    protected abstract (DiagnosticWorkerCommand Command, int DurationSec, int IntensityPct, long RamMb, long VramMb, GpuAdapterDescriptor? Gpu) BuildExecutionSpec();

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartTestAsync()
    {
        if (IsRunning) return;
        ExportFeedback = string.Empty;

        var preCheck = EvaluateToolPreCheck();
        if (!preCheck.IsAllowed)
        {
            HasSafetyWarning = true;
            SafetyWarningText = preCheck.HardBlockReason ?? "Safety supervisor blocked test execution.";
            StatusBannerText = SafetyWarningText;
            RunState = DiagnosticRunState.AbortedBySafety;
            return;
        }

        var (command, durationSec, intensityPct, ramMb, vramMb, gpu) = BuildExecutionSpec();
        IsRunning = true;
        RunState = DiagnosticRunState.Running;
        ProgressPercent = 0;
        ElapsedTimeDisplay = "00:00";
        ErrorsDetectedCount = 0;
        ErrorsDetectedDisplay = "0 errors";
        _sessionEventMarkers.Clear();
        LiveEventMarkers = [];
        _runStopwatch = Stopwatch.StartNew();
        CurrentStage = "Initializing isolated worker...";
        StatusBannerText = $"Running {Title} under Unified Safety Supervisor...";
        ErrorSamples.Clear();

        _runCts?.Dispose();
        _runCts = new CancellationTokenSource();

        var progress = new Progress<DiagnosticProgressUpdate>(p =>
        {
            ProgressPercent = Math.Clamp(p.PercentComplete, 0, 100);
            CurrentStage = p.Stage;
            StatusBannerText = p.StatusMessage;
            if (_runStopwatch is not null)
            {
                var el = _runStopwatch.Elapsed;
                ElapsedTimeDisplay = $"{(int)el.TotalMinutes:D2}:{el.Seconds:D2}";
            }
            if (p.ErrorsDetected > ErrorsDetectedCount)
            {
                ErrorsDetectedCount = p.ErrorsDetected;
                ErrorsDetectedDisplay = $"{p.ErrorsDetected:N0} error(s)";
                int markerIdx = Math.Max(0, LiveChartTimestamps.Count - 1);
                _sessionEventMarkers.Add(new ChartEventMarker(markerIdx, Color.FromRgb(239, 68, 68), $"Err:{p.ErrorsDetected}"));
                LiveEventMarkers = _sessionEventMarkers.ToArray();
            }
            if (p.LivePrimaryValue.HasValue)
                PrimaryResultValue = $"{p.LivePrimaryValue.Value:F1} {p.LivePrimaryUnit}".Trim();
        });

        try
        {
            var result = await Supervisor.ExecuteSupervisedAsync(
                ToolKind,
                command,
                () => Coordinator.LatestSnapshot,
                progress,
                selectedGpu: gpu,
                requestedDurationSeconds: durationSec,
                requestedIntensityPercent: intensityPct,
                requestedRamMb: ramMb,
                requestedVramMb: vramMb,
                cancellationToken: _runCts.Token);

            var prev = RunHistory.FirstOrDefault();
            result = EnrichComparisonMetrics(result, prev);
            LatestRun = result;
            RunState = result.FinalState;
            ProgressPercent = result.FinalState == DiagnosticRunState.Completed ? 100 : ProgressPercent;
            StatusBannerText = $"{result.FinalState}: {result.CompletionReason}";
            ApplyRunToDisplay(result, prev);

            try { await HistoryRepo.InsertDiagnosticRunAsync(result); } catch { }
            await ReloadHistoryAsync();
        }
        catch (Exception ex)
        {
            RunState = DiagnosticRunState.Failed;
            StatusBannerText = $"Execution error: {ex.Message}";
        }
        finally
        {
            _runStopwatch?.Stop();
            if (_runStopwatch is not null)
            {
                var el = _runStopwatch.Elapsed;
                ElapsedTimeDisplay = $"{(int)el.TotalMinutes:D2}:{el.Seconds:D2}";
            }
            IsRunning = false;
            RefreshPreCheckBanner();
        }
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void StopTest()
    {
        if (!IsRunning) return;
        RunState = DiagnosticRunState.Stopping;
        StatusBannerText = "Emergency stop requested — terminating isolated worker and reclaiming memory...";
        try { _runCts?.Cancel(); } catch { }
        Supervisor.RequestEmergencyStop("Stopped immediately by user.");
    }

    [RelayCommand]
    private async Task ExportHtmlAsync() => await ExportCoreAsync("html", "HTML Report (*.html)|*.html");

    [RelayCommand]
    private async Task ExportCsvAsync() => await ExportCoreAsync("csv", "CSV Spreadsheet (*.csv)|*.csv");

    [RelayCommand]
    private async Task ExportJsonAsync() => await ExportCoreAsync("json", "JSON Data (*.json)|*.json");

    [RelayCommand]
    private void CopyResultsTable()
    {
        if (ResultMetrics.Count == 0) return;
        var tsv = UiStateService.BuildTsv(
            ResultMetrics,
            ("Category", m => m.Category),
            ("Metric", m => m.Name),
            ("Value", m => m.Value),
            ("Unit", m => m.Unit),
            ("Comparison", m => m.ComparisonDelta ?? "—"));
        if (UiStateService.TryCopyText(tsv))
            ExportFeedback = "Results table copied to clipboard.";
    }

    private async Task ExportCoreAsync(string format, string filter)
    {
        if (LatestRun is null) return;
        var dlg = new SaveFileDialog
        {
            Title = $"Export {Title} Report ({format.ToUpperInvariant()})",
            Filter = filter,
            FileName = $"SystemPulsePro_{ToolKind}_{DateTime.Now:yyyyMMdd_HHmmss}.{format}"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            bool redact = SettingsService.Current.RedactSensitiveIdentifiersInExports;
            var prev = FindPreviousRun(LatestRun);
            string path = format switch
            {
                "html" => await ExportService.ExportDiagnosticRunHtmlAsync(dlg.FileName, LatestRun, prev, redact),
                "csv" => await ExportService.ExportDiagnosticRunCsvAsync(dlg.FileName, LatestRun, redact),
                _ => await ExportService.ExportDiagnosticRunJsonAsync(dlg.FileName, LatestRun, prev, redact)
            };
            ExportFeedback = $"Saved {format.ToUpperInvariant()} report ({(redact ? "privacy-redacted" : "full")}): {System.IO.Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            ExportFeedback = $"Export failed: {ex.Message}";
        }
    }

    protected async Task ReloadHistoryAsync()
    {
        try
        {
            var runs = await HistoryRepo.GetDiagnosticRunsAsync(ToolKind, 30);
            SyncCollection(RunHistory, runs);
            if (LatestRun is null && runs.Count > 0)
            {
                LatestRun = runs[0];
                ApplyRunToDisplay(runs[0], runs.Count > 1 ? runs[1] : null);
            }
        }
        catch { }
    }

    private DiagnosticRunRecord? FindPreviousRun(DiagnosticRunRecord current) =>
        RunHistory.FirstOrDefault(r => !r.Id.Equals(current.Id, StringComparison.OrdinalIgnoreCase) && r.ExecutedAtUtc < current.ExecutedAtUtc);

    private static DiagnosticRunRecord EnrichComparisonMetrics(DiagnosticRunRecord current, DiagnosticRunRecord? previous)
    {
        if (previous is null || previous.Metrics.Count == 0) return current;
        var prevLookup = previous.Metrics
            .GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var updated = new List<DiagnosticMetricItem>(current.Metrics.Count);
        foreach (var m in current.Metrics)
        {
            string? delta = null;
            if (prevLookup.TryGetValue(m.Name, out var pm) &&
                double.TryParse(m.Value.Replace(",", "").Replace("×", ""), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double curVal) &&
                double.TryParse(pm.Value.Replace(",", "").Replace("×", ""), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double prevVal) &&
                Math.Abs(prevVal) > 1e-6)
            {
                double pct = ((curVal - prevVal) / prevVal) * 100.0;
                delta = $"{(pct >= 0 ? "+" : "")}{pct:F1}%";
            }
            updated.Add(m with { ComparisonDelta = delta });
        }
        return current with { Metrics = updated };
    }

    private void ApplyRunToDisplay(DiagnosticRunRecord run, DiagnosticRunRecord? previous)
    {
        PrimaryResultLabel = string.IsNullOrWhiteSpace(run.PrimaryScoreLabel) ? "Primary Result" : run.PrimaryScoreLabel;
        PrimaryResultValue = run.PrimaryScoreDisplay;
        ErrorsDetectedCount = run.ErrorsDetected;
        ErrorsDetectedDisplay = $"{run.ErrorsDetected:N0} error(s)";
        var runSpan = TimeSpan.FromSeconds(Math.Max(0, run.DurationSeconds));
        ElapsedTimeDisplay = $"{(int)runSpan.TotalMinutes:D2}:{runSpan.Seconds:D2}";
        EngineDisplay = $"{run.EngineName} (v{run.EngineVersion})";
        UpstreamAttributionDisplay = string.IsNullOrWhiteSpace(run.UpstreamAttribution) ? DefaultUpstreamAttribution : run.UpstreamAttribution;
        LastRunHardwareSummary = string.IsNullOrWhiteSpace(run.HardwareSummary) ? "—" : run.HardwareSummary;
        LastRunParametersSummary = string.IsNullOrWhiteSpace(run.ParametersSummary) ? "—" : run.ParametersSummary;
        LastRunNotes = run.Notes;

        if (previous is not null && run.PrimaryScoreValue.HasValue && previous.PrimaryScoreValue.HasValue && Math.Abs(previous.PrimaryScoreValue.Value) > 1e-6)
        {
            double pct = ((run.PrimaryScoreValue.Value - previous.PrimaryScoreValue.Value) / previous.PrimaryScoreValue.Value) * 100.0;
            ComparisonDeltaText = $"{(pct >= 0 ? "+" : "")}{pct:F1}% vs previous run ({previous.PrimaryScoreDisplay})";
        }
        else
        {
            ComparisonDeltaText = "Baseline saved — run again to compare";
        }

        SyncCollection(ResultMetrics, run.Metrics);
        SyncCollection(ErrorSamples, run.ErrorSamples);
    }
}
