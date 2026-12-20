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
using SystemPulsePro.Infrastructure.System;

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
    [ObservableProperty] private int _passCount = 1;
    [ObservableProperty] private BenchmarkTestDataPattern _selectedTestDataPattern = BenchmarkTestDataPattern.Random;
    [ObservableProperty] private BenchmarkWorkloadScope _selectedWorkloadScope = BenchmarkWorkloadScope.AllProfileWorkloads;
    [ObservableProperty] private int _customBlockSizeKb = 1024;
    [ObservableProperty] private int _customQueueDepth = 8;
    [ObservableProperty] private int _customThreads = 1;
    [ObservableProperty] private bool _customIsRandom;
    [ObservableProperty] private bool _useDecimalMegabytes = true;
    [ObservableProperty] private bool _isSingleWorkloadMode;
    [ObservableProperty] private bool _isCustomWorkloadMode;
    [ObservableProperty] private bool _isAdvancedExpanded;
    [ObservableProperty] private bool _readOnlyMode;
    [ObservableProperty] private string? _existingReadOnlyFilePath;
    [ObservableProperty] private bool _allowReadOnlyScratchConsent;
    [ObservableProperty] private bool _isReadOnlyConsentMissing;
    [ObservableProperty] private string _readOnlySafetyNote = string.Empty;
    [ObservableProperty] private BenchmarkPreset _selectedPreset = BenchmarkPreset.QuickSafe;

    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _isTargetDriveBlocked;
    [ObservableProperty] private bool _canStartBenchmark = true;
    [ObservableProperty] private string _safetyWarningBanner = string.Empty;
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private string _statusMessage = "Ready. Benchmarks use isolated uncompressed test files (or a zero-write existing file in Read-Only Mode).";
    [ObservableProperty] private string _engineBanner = "Checking DiskSpd availability...";
    [ObservableProperty] private string _copyFeedback = string.Empty;

    // Latest result KPIs
    [ObservableProperty] private string _seqReadDisplay = "N/A";
    [ObservableProperty] private string _seqWriteDisplay = "N/A";
    [ObservableProperty] private string _rand4KReadDisplay = "N/A";
    [ObservableProperty] private string _rand4KWriteDisplay = "N/A";
    [ObservableProperty] private string _rand4KReadIopsDisplay = "N/A";
    [ObservableProperty] private string _rand4KWriteIopsDisplay = "N/A";
    [ObservableProperty] private string _lastResultNotes = string.Empty;
    [ObservableProperty] private IReadOnlyList<BarChartItem> _throughputComparisonBars = [];
    [ObservableProperty] private IReadOnlyList<BarChartItem> _latencyComparisonBars = [];

    public ObservableCollection<string> AvailableDrives { get; } = [];
    public ObservableCollection<int> SizeOptionsMb { get; } = [64, 128, 256, 512, 1024];
    public ObservableCollection<int> DurationOptionsSec { get; } = [3, 5, 10, 15];
    public ObservableCollection<int> PassCountOptions { get; } = [1, 3, 5];
    public ObservableCollection<BenchmarkTestDataPattern> TestDataPatternOptions { get; } = [BenchmarkTestDataPattern.Random, BenchmarkTestDataPattern.AllZeroFill];
    public ObservableCollection<BenchmarkWorkloadScope> WorkloadScopeOptions { get; } =
    [
        BenchmarkWorkloadScope.AllProfileWorkloads,
        BenchmarkWorkloadScope.Seq1MOnly,
        BenchmarkWorkloadScope.Seq128KOnly,
        BenchmarkWorkloadScope.Rnd4KOnly,
        BenchmarkWorkloadScope.CustomSingle
    ];
    public ObservableCollection<int> BlockSizeOptionsKb { get; } = [4, 16, 64, 128, 512, 1024];
    public ObservableCollection<int> QueueDepthOptions { get; } = [1, 2, 4, 8, 16, 32, 64];
    public ObservableCollection<int> ThreadCountOptions { get; } = [1, 2, 4, 8, 16];
    public ObservableCollection<BenchmarkPreset> PresetOptions { get; } =
    [
        BenchmarkPreset.QuickSafe,
        BenchmarkPreset.CrystalDiskMarkDefault,
        BenchmarkPreset.CrystalDiskMarkNvme,
        BenchmarkPreset.CrystalDiskMarkRealWorld,
        BenchmarkPreset.Standard,
        BenchmarkPreset.ThoroughReadOnly
    ];
    public ObservableCollection<BenchmarkPhaseResult> CurrentPhases { get; } = [];
    public ObservableCollection<BenchmarkRunResult> PastRuns { get; } = [];

    public BenchmarkViewModel(
        IBenchmarkService benchmarkService,
        IHistoryRepository historyRepo,
        ISettingsService settingsService,
        TelemetryCoordinator coordinator,
        LocalizationService localization,
        UiStateService? uiState = null)
    {
        _benchmarkService = benchmarkService;
        _historyRepo = historyRepo;
        _settingsService = settingsService;
        _coordinator = coordinator;
        _localization = localization;
        AttachUiState(uiState, defaultTab: 0);
        _isAdvancedExpanded = GetSavedSectionExpanded("benchmark.advanced", defaultExpanded: false);
        _localization.LanguageChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Subtitle));
        };
        RefreshDrivesAndEngine();
    }

    private bool _syncingPreset;

    partial void OnSelectedDriveRootChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(ExistingReadOnlyFilePath))
        {
            string? fileRoot = Path.GetPathRoot(ExistingReadOnlyFilePath);
            if (!string.Equals(fileRoot, value, StringComparison.OrdinalIgnoreCase))
                ExistingReadOnlyFilePath = null;
        }
        EvaluateTargetDriveSafety();
    }
    partial void OnIsRunningChanged(bool value) => UpdateCanStart();
    partial void OnExistingReadOnlyFilePathChanged(string? value) => UpdateCanStart();
    partial void OnAllowReadOnlyScratchConsentChanged(bool value) => UpdateCanStart();
    partial void OnTestFileSizeMbChanged(int value) => UpdateCanStart();
    partial void OnIsAdvancedExpandedChanged(bool value) => SaveSectionExpanded("benchmark.advanced", value);
    partial void OnSelectedWorkloadScopeChanged(BenchmarkWorkloadScope value)
    {
        IsSingleWorkloadMode = value != BenchmarkWorkloadScope.AllProfileWorkloads;
        IsCustomWorkloadMode = value == BenchmarkWorkloadScope.CustomSingle;
    }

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
                    PassCount = 1;
                    ReadOnlyMode = false;
                    break;
                case BenchmarkPreset.CrystalDiskMarkDefault:
                case BenchmarkPreset.CrystalDiskMarkNvme:
                case BenchmarkPreset.CrystalDiskMarkRealWorld:
                    TestFileSizeMb = 1024;
                    DurationSeconds = 5;
                    PassCount = 3;
                    ReadOnlyMode = false;
                    break;
                case BenchmarkPreset.Standard:
                    TestFileSizeMb = 512;
                    DurationSeconds = 10;
                    PassCount = 1;
                    ReadOnlyMode = false;
                    break;
                case BenchmarkPreset.ThoroughReadOnly:
                    TestFileSizeMb = 512;
                    DurationSeconds = 10;
                    PassCount = 1;
                    ReadOnlyMode = true;
                    break;
            }
        }
        finally
        {
            _syncingPreset = false;
            UpdateCanStart();
        }
    }

    partial void OnReadOnlyModeChanged(bool value)
    {
        if (!_syncingPreset && !value && SelectedPreset == BenchmarkPreset.ThoroughReadOnly)
        {
            _syncingPreset = true;
            try { SelectedPreset = BenchmarkPreset.Standard; }
            finally { _syncingPreset = false; }
        }
        if (!value)
            AllowReadOnlyScratchConsent = false;
        UpdateCanStart();
    }

    public override async Task OnActivatedAsync()
    {
        RefreshDrivesAndEngine();
        EvaluateTargetDriveSafety();
        var history = await _historyRepo.GetBenchmarkHistoryAsync(20);
        PastRuns.Clear();
        foreach (var h in history) PastRuns.Add(h);
        if (CurrentPhases.Count == 0 && PastRuns.Count > 0)
            RebuildComparisonBarsFromRun(PastRuns[0], UseDecimalMegabytes ? "MB/s" : "MiB/s");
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

    private void UpdateCanStart()
    {
        bool effectiveRo = ReadOnlyMode || SelectedPreset == BenchmarkPreset.ThoroughReadOnly;
        if (!effectiveRo)
        {
            IsReadOnlyConsentMissing = false;
            ReadOnlySafetyNote = string.Empty;
        }
        else
        {
            var probeReq = new BenchmarkRequest
            {
                TargetDriveRoot = SelectedDriveRoot,
                TestFileSizeMb = TestFileSizeMb,
                DurationSecondsPerPhase = DurationSeconds,
                ReadOnlyMode = true,
                Preset = SelectedPreset,
                ExistingReadOnlyFilePath = ExistingReadOnlyFilePath,
                AllowReadOnlyScratchFileCreation = AllowReadOnlyScratchConsent
            };
            var check = Core.Analytics.CrystalDiskMarkMethodology.ValidateReadOnlySafety(probeReq);
            IsReadOnlyConsentMissing = !check.IsAllowed;
            ReadOnlySafetyNote = check.IsAllowed
                ? (check.UsesExistingFile
                    ? $"Strictly Zero-Write Read-Only Mode active against existing file: {Path.GetFileName(ExistingReadOnlyFilePath)} (0 bytes written; file never modified or deleted)."
                    : $"Explicit consent granted: SystemPulse Pro will write a one-time {TestFileSizeMb} MiB temporary scratch file, run Read-Only phases, and delete it automatically.")
                : (check.BlockReason ?? "Select an existing readable file (>= 32 MiB) or grant explicit temporary scratch file consent.");
        }

        CanStartBenchmark = !IsRunning && !IsTargetDriveBlocked && !IsReadOnlyConsentMissing;
    }

    [RelayCommand]
    private void BrowseExistingReadOnlyFile()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Select an Existing Readable File (>= 32 MiB) for Zero-Write Read-Only Benchmark",
            Filter = "All Files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dlg.ShowDialog() == true)
        {
            ExistingReadOnlyFilePath = dlg.FileName;
            var root = Path.GetPathRoot(dlg.FileName);
            if (!string.IsNullOrWhiteSpace(root) && AvailableDrives.Contains(root))
                SelectedDriveRoot = root;
            EvaluateTargetDriveSafety();
        }
    }

    [RelayCommand]
    private void ClearExistingReadOnlyFile()
    {
        ExistingReadOnlyFilePath = null;
        UpdateCanStart();
    }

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
        if (IsReadOnlyConsentMissing)
        {
            StatusMessage = ReadOnlySafetyNote;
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
            PassCount = PassCount,
            IncludeWarmupPass = Core.Analytics.CrystalDiskMarkMethodology.IsCrystalDiskMarkPreset(SelectedPreset),
            TestDataPattern = SelectedTestDataPattern,
            UseDecimalMegabytes = UseDecimalMegabytes,
            WorkloadScope = SelectedWorkloadScope,
            CustomBlockSizeKb = IsCustomWorkloadMode ? CustomBlockSizeKb : null,
            CustomQueueDepth = IsSingleWorkloadMode ? CustomQueueDepth : null,
            CustomThreads = IsSingleWorkloadMode ? CustomThreads : null,
            CustomIsRandom = IsCustomWorkloadMode ? CustomIsRandom : null,
            ReadOnlyMode = ReadOnlyMode,
            ExistingReadOnlyFilePath = ExistingReadOnlyFilePath,
            AllowReadOnlyScratchFileCreation = AllowReadOnlyScratchConsent,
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
                string speedUnit = UseDecimalMegabytes ? "MB/s" : "MiB/s";
                SeqReadDisplay = FormatVal(result.SequentialReadMbPerSec, speedUnit);
                SeqWriteDisplay = FormatVal(result.SequentialWriteMbPerSec, speedUnit);
                Rand4KReadDisplay = FormatVal(result.Random4KReadMbPerSec, speedUnit);
                Rand4KWriteDisplay = FormatVal(result.Random4KWriteMbPerSec, speedUnit);
                Rand4KReadIopsDisplay = FormatVal(result.Random4KReadIops, "IOPS", "F0");
                Rand4KWriteIopsDisplay = FormatVal(result.Random4KWriteIops, "IOPS", "F0");
                LastResultNotes = $"{result.EngineUsed} · {result.Notes}";
                StatusMessage = $"Benchmark completed on {result.TargetDrive} ({result.Phases.Count} phase(s)).";

                foreach (var ph in result.Phases) CurrentPhases.Add(ph);
                RebuildComparisonBarsFromPhases(result.Phases, speedUnit);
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

    [RelayCommand]
    private void CopyPhasesTable()
    {
        var tsv = UiStateService.BuildTsv(
            CurrentPhases,
            ("Phase", p => p.PhaseName),
            ("Block KB", p => p.BlockSizeKb.ToString()),
            ("Queue", p => p.QueueDepth.ToString()),
            ("Threads", p => p.Threads.ToString()),
            ("Throughput", p => p.ThroughputMbPerSec.ToString("F2")),
            ("IOPS", p => p.Iops.ToString("F1")),
            ("Avg Latency ms", p => p.AverageLatencyMs?.ToString("F3") ?? "N/A"),
            ("P99 Latency ms", p => p.P99LatencyMs?.ToString("F3") ?? "N/A"),
            ("Engine", p => p.EngineUsed));
        if (UiStateService.TryCopyText(tsv))
            CopyFeedback = $"Copied {CurrentPhases.Count} benchmark phase rows (TSV).";
    }

    private void RebuildComparisonBarsFromPhases(IReadOnlyList<BenchmarkPhaseResult> phases, string speedUnit)
    {
        if (phases.Count == 0)
        {
            ThroughputComparisonBars = [];
            LatencyComparisonBars = [];
            return;
        }

        double maxTp = Math.Max(1.0, phases.Max(p => p.ThroughputMbPerSec));
        var tpBars = new List<BarChartItem>(phases.Count);
        foreach (var p in phases)
        {
            bool isWrite = p.PhaseName.Contains("Write", StringComparison.OrdinalIgnoreCase);
            tpBars.Add(new BarChartItem(
                p.PhaseName,
                p.ThroughputMbPerSec,
                maxTp,
                $"{p.ThroughputMbPerSec:F1} {speedUnit}",
                isWrite ? Color.FromRgb(20, 184, 166) : Color.FromRgb(56, 189, 248)));
        }
        ThroughputComparisonBars = tpBars;

        var latPhases = phases.Where(p => p.AverageLatencyMs.HasValue && p.AverageLatencyMs.Value > 0).ToList();
        if (latPhases.Count > 0)
        {
            double maxLat = Math.Max(0.1, latPhases.Max(p => p.P99LatencyMs ?? p.AverageLatencyMs!.Value));
            LatencyComparisonBars = latPhases.Select(p =>
            {
                double val = p.AverageLatencyMs!.Value;
                string txt = p.P99LatencyMs.HasValue
                    ? $"{val:F2} ms (P99 {p.P99LatencyMs:F2})"
                    : $"{val:F2} ms";
                return new BarChartItem(p.PhaseName, val, maxLat, txt, Color.FromRgb(245, 158, 11));
            }).ToList();
        }
        else
        {
            LatencyComparisonBars = [];
        }
    }

    private void RebuildComparisonBarsFromRun(BenchmarkRunResult run, string speedUnit)
    {
        var items = new List<(string Label, double? Val, Color Col)>
        {
            ("SEQ 1M Read", run.SequentialReadMbPerSec, Color.FromRgb(56, 189, 248)),
            ("SEQ 1M Write", run.SequentialWriteMbPerSec, Color.FromRgb(20, 184, 166)),
            ("RND 4K Read", run.Random4KReadMbPerSec, Color.FromRgb(129, 140, 248)),
            ("RND 4K Write", run.Random4KWriteMbPerSec, Color.FromRgb(245, 158, 11))
        }.Where(x => x.Val is > 0).ToList();

        if (items.Count == 0) return;
        double maxTp = Math.Max(1.0, items.Max(x => x.Val!.Value));
        ThroughputComparisonBars = items.Select(x =>
            new BarChartItem(x.Label, x.Val!.Value, maxTp, $"{x.Val.Value:F1} {speedUnit}", x.Col)).ToList();
    }
}

public sealed partial class HardwareInfoViewModel : ModuleViewModelBase
{
    private readonly TelemetryCoordinator _coordinator;
    private readonly UiStateService? _uiState;
    private List<HardwareInfoEntry> _allEntries = [];

    public override string ModuleKey => "hwinfo";
    public override string Title => "Complete Hardware Information";
    public override string Subtitle => "Platform summary, computer age estimation, boot history, and searchable WMI/SMBIOS inventory";

    [ObservableProperty] private string _computerSummary = "Loading inventory...";
    [ObservableProperty] private string _boardBiosSummary = "N/A";
    [ObservableProperty] private string _osSummary = "N/A";
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _selectedCategory = "All Categories";
    [ObservableProperty] private bool _isAgeEvidenceExpanded;
    [ObservableProperty] private bool _isBootHistoryExpanded;
    [ObservableProperty] private bool _isSerialRevealed;
    [ObservableProperty] private string _copyFeedback = string.Empty;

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

    public ObservableCollection<string> CategoryOptions { get; } = ["All Categories"];
    public ObservableCollection<HardwareInfoEntry> FilteredEntries { get; } = [];
    public ObservableCollection<AgeEvidenceItem> AgeEvidenceItems { get; } = [];
    public ObservableCollection<HardwareManufactureDateInfo> HardwareManufactureDates { get; } = [];
    public ObservableCollection<BootShutdownEvent> BootShutdownEvents { get; } = [];

    public HardwareInfoViewModel(TelemetryCoordinator coordinator, UiStateService? uiState = null)
    {
        _coordinator = coordinator;
        _uiState = uiState;
        AttachUiState(uiState, defaultTab: 0);
        _isAgeEvidenceExpanded = GetSavedSectionExpanded("hwinfo.ageEvidence", defaultExpanded: false);
        _isBootHistoryExpanded = GetSavedSectionExpanded("hwinfo.bootHistory", defaultExpanded: false);
        _isSerialRevealed = !(uiState?.MaskSerialNumbersInUi ?? true);
        _coordinator.InventoryUpdated += (_, inv) => LoadInventory(inv);
        if (uiState is not null)
            uiState.DisplayPreferencesChanged += (_, _) => ApplyFilter();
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
    partial void OnSelectedCategoryChanged(string value) => ApplyFilter();
    partial void OnIsAgeEvidenceExpandedChanged(bool value) => SaveSectionExpanded("hwinfo.ageEvidence", value);
    partial void OnIsBootHistoryExpandedChanged(bool value) => SaveSectionExpanded("hwinfo.bootHistory", value);

    [RelayCommand]
    private Task RefreshInventoryAsync() => _coordinator.RefreshInventoryAsync();

    [RelayCommand]
    private void ToggleSerialReveal()
    {
        IsSerialRevealed = !IsSerialRevealed;
        ApplyFilter();
    }

    [RelayCommand]
    private void CopyInventoryTable()
    {
        var tsv = UiStateService.BuildTsv(
            FilteredEntries,
            ("Category", e => e.Category),
            ("Property", e => e.Property),
            ("Value", e => e.Value));
        if (UiStateService.TryCopyText(tsv))
            CopyFeedback = $"Copied {FilteredEntries.Count} hardware inventory rows (TSV).";
    }

    public void LoadInventory(HardwareInventory inv)
    {
        ComputerSummary = $"{inv.ComputerName} · {inv.Manufacturer} {inv.Model}";
        BoardBiosSummary = $"{inv.MotherboardManufacturer} {inv.MotherboardProduct} · BIOS {inv.BiosVendor} {inv.BiosVersion} ({inv.BiosReleaseDate})";
        OsSummary = $"{inv.OsName} (Build {inv.OsBuild}, {inv.OsArchitecture}) · {inv.ComputerAge.FirmwareBootModeLabel}";
        _allEntries = inv.AllEntries.ToList();

        var cats = new List<string> { "All Categories" };
        cats.AddRange(_allEntries.Select(e => e.Category).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x));
        SyncCollection(CategoryOptions, cats);
        if (!CategoryOptions.Contains(SelectedCategory))
            SelectedCategory = "All Categories";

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
        bool mask = !IsSerialRevealed && (_uiState?.MaskSerialNumbersInUi ?? MaskSerials);
        var q = SearchQuery?.Trim() ?? string.Empty;
        var cat = SelectedCategory;
        var result = new List<HardwareInfoEntry>();
        foreach (var e in _allEntries)
        {
            if (!string.IsNullOrEmpty(cat) && !cat.Equals("All Categories", StringComparison.OrdinalIgnoreCase) &&
                !e.Category.Equals(cat, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string displayVal = mask && e.Property.Contains("Serial", StringComparison.OrdinalIgnoreCase)
                ? MetricFormatter.MaskSerialNumber(e.Value, true)
                : e.Value;

            if (string.IsNullOrEmpty(q) ||
                e.Category.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.Property.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                displayVal.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                result.Add(displayVal == e.Value ? e : e with { Value = displayVal });
            }
        }
        SyncCollection(FilteredEntries, result);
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

    public HistoryGraphsViewModel(IHistoryRepository historyRepo, ISettingsService settingsService, UiStateService? uiState = null)
    {
        _historyRepo = historyRepo;
        _settingsService = settingsService;
        AttachUiState(uiState, defaultTab: 0);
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

        DatabaseSizeDisplay = MetricFormatter.FormatBinaryBytes(dbBytes);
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
    [ObservableProperty] private bool _hasUnacknowledgedAlerts;
    [ObservableProperty] private string _eventSearchQuery = string.Empty;
    [ObservableProperty] private string _saveStatus = string.Empty;

    private List<AlertEvent> _allEvents = [];

    public event EventHandler? AlertsStateChanged;

    public ObservableCollection<AlertRule> Rules { get; } = [];
    public ObservableCollection<AlertEvent> Events { get; } = [];

    public AlertsViewModel(IHistoryRepository historyRepo, ISettingsService settingsService, UiStateService? uiState = null)
    {
        _historyRepo = historyRepo;
        _settingsService = settingsService;
        AttachUiState(uiState, defaultTab: 0);
    }

    partial void OnEventSearchQueryChanged(string value) => ApplyEventFilter();

    private void ApplyEventFilter()
    {
        var q = EventSearchQuery?.Trim() ?? string.Empty;
        var filtered = string.IsNullOrEmpty(q)
            ? _allEvents
            : _allEvents.Where(e =>
                e.ComponentName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.Message.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.Severity.ToString().Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        SyncCollection(Events, filtered);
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
        _allEvents = list.ToList();
        ApplyEventFilter();
        UnacknowledgedCount = _allEvents.Count(e => !e.IsAcknowledged);
        HasUnacknowledgedAlerts = UnacknowledgedCount > 0;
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
    private readonly WindowsStartupRegistrationService? _startupRegistration;
    private bool _isLoadingSettings;

    /// <summary>Single source of truth for hardware access mode, privilege, and PawnIO status.</summary>
    public AdvancedHardwareAccessViewModel AccessStatus => _accessPanel;
    public SoftwareUpdateViewModel? SoftwareUpdate { get; }

    public override string ModuleKey => "settings";
    public override string Title => _localization.Get("Settings.Title");
    public override string Subtitle => _localization.Get("Settings.Subtitle");

    [ObservableProperty] private string _selectedLanguage = "English";
    [ObservableProperty] private AppThemeMode _theme = AppThemeMode.Dark;
    [ObservableProperty] private TemperatureUnit _temperatureUnit = TemperatureUnit.Celsius;
    [ObservableProperty] private StorageUnitStandard _storageUnitStandard = StorageUnitStandard.BinaryIec;
    [ObservableProperty] private bool _maskSerialNumbersInUi = true;
    [ObservableProperty] private bool _isAdvancedTelemetryExpanded;
    [ObservableProperty] private bool _isToolsDiagnosticsExpanded;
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
    [ObservableProperty] private bool _closeToSystemTray = true;
    [ObservableProperty] private bool _minimizeToSystemTray;
    [ObservableProperty] private bool _startWithWindows;
    [ObservableProperty] private bool _startMinimizedToTray;
    [ObservableProperty] private bool _showBackgroundNotifications = true;
    [ObservableProperty] private int _backgroundRefreshIntervalMs = 5000;
    [ObservableProperty] private TrayIconDisplayMode _trayIconDisplayMode = TrayIconDisplayMode.AppLogo;
    [ObservableProperty] private bool _restorePreviousPageOnStartup = true;

    public int[] BackgroundRefreshOptionsMs { get; } = [2000, 5000, 10000, 30000, 60000];
    public TrayIconDisplayMode[] TrayIconDisplayModes { get; } = Enum.GetValues<TrayIconDisplayMode>();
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
    public ObservableCollection<StorageUnitStandard> StorageUnitOptions { get; } = [StorageUnitStandard.BinaryIec, StorageUnitStandard.DecimalSi];
    public ObservableCollection<int> PollingOptionsMs { get; } = [1000, 2000, 3000, 5000, 10000];
    public ObservableCollection<string> CurrencyPresets { get; } = ["BDT (৳)", "USD ($)", "EUR (€)", "GBP (£)", "INR (₹)", "Custom"];

    public SettingsViewModel(
        ISettingsService settingsService,
        ISystemPrivilegeService privilegeService,
        ThemeService themeService,
        LocalizationService localization,
        AdvancedHardwareAccessViewModel accessPanel,
        UiStateService? uiState = null,
        SoftwareUpdateViewModel? softwareUpdate = null,
        WindowsStartupRegistrationService? startupRegistration = null)
    {
        _settingsService = settingsService;
        _privilegeService = privilegeService;
        _themeService = themeService;
        _localization = localization;
        _accessPanel = accessPanel;
        _startupRegistration = startupRegistration;
        SoftwareUpdate = softwareUpdate;
        AttachUiState(uiState, defaultTab: 0);
        _isAdvancedTelemetryExpanded = GetSavedSectionExpanded("settings.advancedTelemetry", defaultExpanded: false);
        _isToolsDiagnosticsExpanded = GetSavedSectionExpanded("settings.toolsDiagnostics", defaultExpanded: false);
        _localization.LanguageChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Subtitle));
        };
    }

    partial void OnIsAdvancedTelemetryExpandedChanged(bool value) => SaveSectionExpanded("settings.advancedTelemetry", value);
    partial void OnIsToolsDiagnosticsExpandedChanged(bool value) => SaveSectionExpanded("settings.toolsDiagnostics", value);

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
            StorageUnitStandard = s.StorageUnitStandard;
            MaskSerialNumbersInUi = s.MaskSerialNumbersInUi;
            PollingIntervalMs = s.PollingIntervalMs;
            CloseToSystemTray = s.CloseToSystemTray;
            MinimizeToSystemTray = s.MinimizeToSystemTray;
            StartWithWindows = s.StartWithWindows;
            StartMinimizedToTray = s.StartMinimizedToTray;
            ShowBackgroundNotifications = s.ShowBackgroundNotifications;
            BackgroundRefreshIntervalMs = Math.Clamp(s.BackgroundRefreshIntervalMs, 2000, 60000);
            TrayIconDisplayMode = s.TrayIconDisplayMode;
            RestorePreviousPageOnStartup = s.RestorePreviousPageOnStartup;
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
            SoftwareUpdate?.LoadPreferencesFromSettings();
            SoftwareUpdate?.RefreshSigningStatus();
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
        s.StorageUnitStandard = StorageUnitStandard;
        s.MaskSerialNumbersInUi = MaskSerialNumbersInUi;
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
        s.CloseToSystemTray = CloseToSystemTray;
        s.MinimizeToSystemTray = MinimizeToSystemTray;
        s.StartWithWindows = StartWithWindows;
        s.StartMinimizedToTray = StartMinimizedToTray;
        s.ShowBackgroundNotifications = ShowBackgroundNotifications;
        s.BackgroundRefreshIntervalMs = Math.Clamp(BackgroundRefreshIntervalMs, 2000, 60000);
        BackgroundRefreshIntervalMs = s.BackgroundRefreshIntervalMs;
        s.TrayIconDisplayMode = TrayIconDisplayMode;
        s.RestorePreviousPageOnStartup = RestorePreviousPageOnStartup;
        _startupRegistration?.ApplyStartupPreference(s.StartWithWindows, s.StartMinimizedToTray);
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
        SoftwareUpdate?.ApplyPreferencesToSettings(s);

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
