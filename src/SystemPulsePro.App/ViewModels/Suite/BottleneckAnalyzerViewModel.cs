using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SystemPulsePro.App.Services;
using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.App.ViewModels.Suite;

public sealed partial class BottleneckAnalyzerViewModel : ModuleViewModelBase
{
    private readonly IBottleneckAnalyzer _analyzer;
    private readonly IReportExportService _exportService;
    private readonly ISettingsService _settingsService;

    public override string ModuleKey => "bottleneck";
    public override string Title => "Intelligent Bottleneck Analyzer";
    public override string Subtitle => "Evidence-based live workload bottleneck classification — zero fabricated bottleneck percentages";

    [ObservableProperty] private string _classificationLabel = "Insufficient Evidence";
    [ObservableProperty] private HealthState _classificationState = HealthState.Unknown;
    [ObservableProperty] private string _confidenceDisplay = "Low";
    [ObservableProperty] private string _observationSummary = "0 s (0 samples)";
    [ObservableProperty] private string _headlineSummary = "Collecting active workload telemetry...";
    [ObservableProperty] private string _detailedExplanation = string.Empty;
    [ObservableProperty] private string _cpuSummary = "N/A";
    [ObservableProperty] private string _gpuSummary = "N/A";
    [ObservableProperty] private string _memorySummary = "N/A";
    [ObservableProperty] private string _storageSummary = "N/A";
    [ObservableProperty] private string _exportStatus = string.Empty;

    public ObservableCollection<BottleneckEvidenceItem> EvidenceItems { get; } = [];

    public BottleneckAnalyzerViewModel(
        IBottleneckAnalyzer analyzer,
        IReportExportService exportService,
        ISettingsService settingsService,
        UiStateService uiState)
    {
        _analyzer = analyzer;
        _exportService = exportService;
        _settingsService = settingsService;
        AttachUiState(uiState, defaultTab: 0);
    }

    protected override void OnSnapshotUpdated(HardwareSnapshot snapshot, LiveTelemetryRingBuffer buffer, AppSettings settings)
    {
        ApplyResult(_analyzer.LatestAnalysis);
    }

    public override Task OnActivatedAsync()
    {
        ApplyResult(_analyzer.LatestAnalysis);
        return Task.CompletedTask;
    }

    private void ApplyResult(BottleneckAnalysisResult r)
    {
        ClassificationLabel = r.ClassificationLabel;
        ClassificationState = r.Classification switch
        {
            BottleneckClassification.Balanced => HealthState.Healthy,
            BottleneckClassification.InsufficientEvidence => HealthState.Unknown,
            BottleneckClassification.ThermalLimited or BottleneckClassification.RamCapacityLimited or BottleneckClassification.VramCapacityLimited => HealthState.Critical,
            _ => HealthState.Warning
        };
        ConfidenceDisplay = r.Confidence.ToString();
        ObservationSummary = $"{r.ObservationWindowSeconds:F0} s rolling window ({r.SampleCount} samples)";
        HeadlineSummary = r.Summary;
        DetailedExplanation = r.DetailedExplanation;
        CpuSummary = $"Avg {FormatVal(r.CpuAveragePercent, "%", "F1")} · Peak Core {FormatVal(r.CpuMaxCorePercent, "%", "F1")}";
        GpuSummary = $"Core {FormatVal(r.GpuLoadPercent, "%", "F1")} · VRAM {FormatVal(r.VramPressurePercent, "%", "F1")}";
        MemorySummary = $"RAM Pressure {FormatVal(r.RamPressurePercent, "%", "F1")}";
        StorageSummary = $"QD {FormatVal(r.StorageQueueDepth, "", "F2")} · {FormatVal(r.StorageAvgLatencyMs, " ms", "F1")}";

        SyncCollection(EvidenceItems, r.EvidenceItems);
    }

    [RelayCommand]
    private void ResetWindow()
    {
        _analyzer.ResetObservationWindow();
        ApplyResult(_analyzer.LatestAnalysis);
        ExportStatus = "Observation window reset.";
    }

    [RelayCommand]
    private async Task ExportReportAsync()
    {
        var dlg = new SaveFileDialog
        {
            Title = "Export Bottleneck Analysis (JSON)",
            Filter = "JSON File (*.json)|*.json",
            FileName = $"SystemPulsePro_Bottleneck_{DateTime.Now:yyyyMMdd_HHmmss}.json"
        };
        if (dlg.ShowDialog() != true) return;

        var r = _analyzer.LatestAnalysis;
        var rec = new DiagnosticRunRecord
        {
            ToolKind = DiagnosticToolKind.BottleneckAnalyzer,
            ToolDisplayName = Title,
            EngineName = "SystemPulse Pro Evidence-Based Bottleneck Analyzer",
            UpstreamAttribution = "Multi-window live telemetry analyzer combining LibreHardwareMonitor (MPL-2.0) and read-only Windows PDH PhysicalDisk counters.",
            DurationSeconds = r.ObservationWindowSeconds,
            CompletionReason = $"{r.ClassificationLabel} (Confidence: {r.Confidence})",
            PrimaryScoreLabel = "Classification",
            PrimaryScoreUnit = r.ClassificationLabel,
            Metrics = r.EvidenceItems.Select(e => new DiagnosticMetricItem(e.Subsystem, e.ObservedValue, "", e.MetricName, e.ContributionNote)).ToList(),
            Notes = r.DetailedExplanation
        };
        await _exportService.ExportDiagnosticRunJsonAsync(dlg.FileName, rec, null, _settingsService.Current.RedactSensitiveIdentifiersInExports);
        ExportStatus = $"Saved JSON report: {System.IO.Path.GetFileName(dlg.FileName)}";
    }
}
