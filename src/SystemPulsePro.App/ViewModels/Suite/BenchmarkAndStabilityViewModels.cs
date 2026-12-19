using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemPulsePro.App.Services;
using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.App.ViewModels.Suite;

// =========================================================================
// 1. CPU BENCHMARK VIEWMODEL
// =========================================================================
public sealed partial class CpuBenchmarkViewModel : DiagnosticSuiteViewModelBase
{
    public override string ModuleKey => "cpu-bench";
    public override string Title => "CPU Benchmark";
    public override string Subtitle => "Deterministic Single-Core & Multi-Core Integer, FP64, SIMD, Compression & Crypto workloads";
    protected override DiagnosticToolKind ToolKind => DiagnosticToolKind.CpuBenchmark;
    protected override string DefaultEngineDescription => $"SystemPulse Pro Native CPU Benchmark Engine (v{AppIdentity.Version})";
    protected override string DefaultUpstreamAttribution => "Deterministic MIT native workloads; compression/SHA-256 methodology inspired by 7-Zip Public Domain (commit d3296e3) & Apache-2.0 integer mix (no third-party trademarks or score equivalence claimed).";

    public int MaxThreads => Environment.ProcessorCount;
    [ObservableProperty] private int _threadCount = Environment.ProcessorCount;
    [ObservableProperty] private int _stageDurationSeconds = 2;
    [ObservableProperty] private bool _runSingleCore = true;
    [ObservableProperty] private bool _runMultiCore = true;
    [ObservableProperty] private bool _includeSimd = true;
    [ObservableProperty] private bool _includeCompression = true;
    [ObservableProperty] private bool _includeCryptography = true;

    public CpuBenchmarkViewModel(
        ISafetySupervisor supervisor,
        IHistoryRepository historyRepo,
        IReportExportService exportService,
        ISettingsService settingsService,
        TelemetryCoordinator coordinator,
        UiStateService uiState)
        : base(supervisor, historyRepo, exportService, settingsService, coordinator, uiState) { }

    protected override SafetyPreCheckResult EvaluateToolPreCheck() =>
        Supervisor.EvaluatePreCheck(ToolKind, Coordinator.LatestSnapshot, Math.Max(15, StageDurationSeconds * 10), 100);

    protected override (DiagnosticWorkerCommand, int, int, long, long, GpuAdapterDescriptor?) BuildExecutionSpec()
    {
        var req = new CpuBenchmarkRequest
        {
            ThreadCount = Math.Clamp(ThreadCount, 1, MaxThreads),
            RunSingleCore = RunSingleCore,
            RunMultiCore = RunMultiCore,
            IncludeSimd = IncludeSimd,
            IncludeCompression = IncludeCompression,
            IncludeCryptography = IncludeCryptography,
            WorkloadDurationSeconds = Math.Clamp(StageDurationSeconds, 1, 10)
        };
        int estDur = Math.Clamp(req.WorkloadDurationSeconds * 12 + 15, 20, 180);
        return (new DiagnosticWorkerCommand { CommandType = "CpuBenchmark", CpuBenchmark = req }, estDur, 100, 0, 0, null);
    }
}

// =========================================================================
// 2. MEMORY BENCHMARK VIEWMODEL (X-Mem + tinymembench MIT adaptation)
// =========================================================================
public sealed partial class MemoryBenchmarkViewModel : DiagnosticSuiteViewModelBase
{
    public override string ModuleKey => "mem-bench";
    public override string Title => "Memory Benchmark";
    public override string Subtitle => "Sequential Read/Write/Copy bandwidth (GB/s), Cache-to-RAM sweep & Sattolo pointer-chasing latency (ns)";
    protected override DiagnosticToolKind ToolKind => DiagnosticToolKind.MemoryBenchmark;
    protected override string DefaultEngineDescription => $"SystemPulse Pro Memory Bandwidth & Latency Engine (v{AppIdentity.Version})";
    protected override string DefaultUpstreamAttribution => "Pointer-chasing random latency, cache-vs-RAM working-set sweep & NUMA affinity adapted from microsoft/X-Mem (MIT, commit 5c2d5c6) and ssvb/tinymembench (MIT, commit a2cf6d7).";

    public int MaxThreads => Environment.ProcessorCount;
    public IReadOnlyList<int> WorkingSetOptionsMb { get; } = [64, 128, 256, 512];
    [ObservableProperty] private int _workingSetMb = 256;
    [ObservableProperty] private int _threadCount = Environment.ProcessorCount;
    [ObservableProperty] private bool _runCacheSweep = true;
    [ObservableProperty] private bool _runRandomLatency = true;
    [ObservableProperty] private bool _pinNumaNode = false;
    [ObservableProperty] private string _memoryHardwareConfig = "Detecting RAM configuration...";

    public MemoryBenchmarkViewModel(
        ISafetySupervisor supervisor,
        IHistoryRepository historyRepo,
        IReportExportService exportService,
        ISettingsService settingsService,
        TelemetryCoordinator coordinator,
        UiStateService uiState)
        : base(supervisor, historyRepo, exportService, settingsService, coordinator, uiState) { }

    protected override void OnSnapshotUpdated(HardwareSnapshot snapshot, LiveTelemetryRingBuffer buffer, AppSettings settings)
    {
        base.OnSnapshotUpdated(snapshot, buffer, settings);
        string clk = snapshot.Ram.MemoryClockMhz.HasValue ? $" · {snapshot.Ram.MemoryClockMhz:F0} MHz" : "";
        MemoryHardwareConfig = $"{snapshot.Ram.TotalPhysicalGb:F1} GiB Physical ({snapshot.Ram.AvailablePhysicalGb:F1} GiB Available){clk} · CPU {FormatVal(snapshot.Cpu.CoreClockAverageMhz, " MHz", "F0")}";
    }

    protected override SafetyPreCheckResult EvaluateToolPreCheck() =>
        Supervisor.EvaluatePreCheck(ToolKind, Coordinator.LatestSnapshot, 45, 100, requestedRamMb: WorkingSetMb * 2L);

    protected override (DiagnosticWorkerCommand, int, int, long, long, GpuAdapterDescriptor?) BuildExecutionSpec()
    {
        var req = new MemoryBenchmarkRequest
        {
            WorkingSetMb = Math.Clamp(WorkingSetMb, 64, 512),
            ThreadCount = Math.Clamp(ThreadCount, 1, MaxThreads),
            RunCacheSweep = RunCacheSweep,
            RunRandomLatency = RunRandomLatency,
            PinNumaNode = PinNumaNode
        };
        return (new DiagnosticWorkerCommand { CommandType = "MemoryBenchmark", MemoryBenchmark = req }, 60, 100, WorkingSetMb * 2L, 0, null);
    }
}

// =========================================================================
// 3. GPU BENCHMARK VIEWMODEL (Direct3D 11 + DirectCompute 5.0)
// =========================================================================
public sealed partial class GpuBenchmarkViewModel : DiagnosticSuiteViewModelBase
{
    private readonly IGpuAdapterDiscoveryService _gpuDiscovery;
    private bool _adaptersLoaded;

    public override string ModuleKey => "gpu-bench";
    public override string Title => "GPU Benchmark";
    public override string Subtitle => "Direct3D 11 graphics shader & texture rendering (FPS / 1% Low), DirectCompute FP32 & VRAM bandwidth";
    protected override DiagnosticToolKind ToolKind => DiagnosticToolKind.GpuBenchmark;
    protected override string DefaultEngineDescription => $"SystemPulse Pro Direct3D 11 & DirectCompute Engine (v{AppIdentity.Version})";
    protected override string DefaultUpstreamAttribution => "Original MIT HLSL Graphics & DirectCompute 5.0 workloads via Windows Direct3D 11 / DXGI / D3DCompiler (Vortice.Windows MIT v3.8.3). Supports NVIDIA, AMD & Intel GPUs.";

    public ObservableCollection<GpuAdapterDescriptor> GpuAdapters { get; } = [];
    public IReadOnlyList<string> ResolutionOptions { get; } = ["1280×720 (720p)", "1920×1080 (1080p)", "2560×1440 (1440p)"];

    [ObservableProperty] private GpuAdapterDescriptor? _selectedAdapter;
    [ObservableProperty] private string _selectedResolution = "1920×1080 (1080p)";
    [ObservableProperty] private int _stageDurationSeconds = 4;
    [ObservableProperty] private bool _runDirect3DRender = true;
    [ObservableProperty] private bool _runDirectCompute = true;
    [ObservableProperty] private bool _runVramBandwidth = true;
    [ObservableProperty] private string _detectedApiSummary = "Detecting graphics adapters...";

    public GpuBenchmarkViewModel(
        ISafetySupervisor supervisor,
        IGpuAdapterDiscoveryService gpuDiscovery,
        IHistoryRepository historyRepo,
        IReportExportService exportService,
        ISettingsService settingsService,
        TelemetryCoordinator coordinator,
        UiStateService uiState)
        : base(supervisor, historyRepo, exportService, settingsService, coordinator, uiState)
    {
        _gpuDiscovery = gpuDiscovery;
    }

    public override async Task OnActivatedAsync()
    {
        if (!_adaptersLoaded)
        {
            _adaptersLoaded = true;
            await RefreshGpuAdaptersAsync();
        }
        await base.OnActivatedAsync();
    }

    [RelayCommand]
    private async Task RefreshGpuAdaptersAsync()
    {
        var list = await _gpuDiscovery.DiscoverAdaptersAsync();
        SyncCollection(GpuAdapters, list);
        SelectedAdapter ??= GpuAdapters.FirstOrDefault();
        DetectedApiSummary = SelectedAdapter is not null
            ? $"{SelectedAdapter.Direct3DFeatureLevel} · DirectCompute 5.0={(SelectedAdapter.SupportsDirectCompute5 ? "Yes" : "No")} · OpenCL={(SelectedAdapter.SupportsOpenCl ? "Present" : "No")} · Vulkan={(SelectedAdapter.SupportsVulkan ? "Present" : "No")}"
            : "No hardware Direct3D 11 GPU adapter detected.";
        RefreshPreCheckBanner();
    }

    protected override SafetyPreCheckResult EvaluateToolPreCheck() =>
        Supervisor.EvaluatePreCheck(ToolKind, Coordinator.LatestSnapshot, StageDurationSeconds * 3 + 15, 100, selectedGpu: SelectedAdapter);

    protected override (DiagnosticWorkerCommand, int, int, long, long, GpuAdapterDescriptor?) BuildExecutionSpec()
    {
        (int w, int h) = SelectedResolution.StartsWith("2560") ? (2560, 1440)
            : SelectedResolution.StartsWith("1280") ? (1280, 720)
            : (1920, 1080);

        var req = new GpuBenchmarkRequest
        {
            AdapterIndex = SelectedAdapter?.AdapterIndex ?? 0,
            RunDirect3DRender = RunDirect3DRender,
            RunDirectCompute = RunDirectCompute,
            RunVramBandwidth = RunVramBandwidth,
            RenderResolutionWidth = w,
            RenderResolutionHeight = h,
            DurationSecondsPerStage = Math.Clamp(StageDurationSeconds, 2, 15)
        };
        return (new DiagnosticWorkerCommand { CommandType = "GpuBenchmark", GpuBenchmark = req }, req.DurationSecondsPerStage * 3 + 20, 100, 0, 0, SelectedAdapter);
    }
}

// =========================================================================
// 4. CPU STRESS TEST VIEWMODEL
// =========================================================================
public sealed partial class CpuStressViewModel : DiagnosticSuiteViewModelBase
{
    public override string ModuleKey => "cpu-stress";
    public override string Title => "CPU Stress Test";
    public override string Subtitle => "Controlled processor stability testing with golden-checksum verification, WHEA correlation & thermal cutoff";
    protected override DiagnosticToolKind ToolKind => DiagnosticToolKind.CpuStressTest;
    protected override string DefaultEngineDescription => $"SystemPulse Pro Deterministic CPU Stress Engine (v{AppIdentity.Version})";
    protected override string DefaultUpstreamAttribution => "Clean-room MIT deterministic CPU stress engine (AVX2/FMA3/SSE2/FP64/Integer). Prime95 (proprietary GIMPS EULA) & stress-ng (GPLv2) excluded per license audit.";
    protected override string DisclosureLimitationText => "Read-only stability test: never modifies CPU voltage, clocks, power limits, or BIOS. In Standard Mode (without CPU thermal sensor), high-intensity stress is blocked unless you opt into the conservative bounded fallback (max 30 s, <= 50% intensity) or enable Advanced Mode.";

    public int MaxThreads => Environment.ProcessorCount;
    public IReadOnlyList<StressProfileKind> Profiles { get; } = [StressProfileKind.Quick, StressProfileKind.Standard, StressProfileKind.Custom];
    public IReadOnlyList<CpuWorkloadKind> Workloads { get; } = [CpuWorkloadKind.Mixed, CpuWorkloadKind.Integer, CpuWorkloadKind.FloatingPoint, CpuWorkloadKind.SimdSse2, CpuWorkloadKind.SimdAvx2Fma];

    [ObservableProperty] private StressProfileKind _selectedProfile = StressProfileKind.Quick;
    [ObservableProperty] private CpuWorkloadKind _selectedWorkload = CpuWorkloadKind.Mixed;
    [ObservableProperty] private int _threadCount = Environment.ProcessorCount;
    [ObservableProperty] private int _intensityPercent = 80;
    [ObservableProperty] private int _durationSeconds = 30;
    [ObservableProperty] private double _maxCpuTempCutoffC = 90.0;
    [ObservableProperty] private bool _allowConservativeFallbackWithoutTemp;
    [ObservableProperty] private bool _abortOnCalculationError = true;

    public CpuStressViewModel(
        ISafetySupervisor supervisor,
        IHistoryRepository historyRepo,
        IReportExportService exportService,
        ISettingsService settingsService,
        TelemetryCoordinator coordinator,
        UiStateService uiState)
        : base(supervisor, historyRepo, exportService, settingsService, coordinator, uiState) { }

    partial void OnSelectedProfileChanged(StressProfileKind value)
    {
        switch (value)
        {
            case StressProfileKind.Quick:
                DurationSeconds = 30;
                IntensityPercent = 75;
                break;
            case StressProfileKind.Standard:
                DurationSeconds = 120;
                IntensityPercent = 95;
                break;
        }
        RefreshPreCheckBanner();
    }

    partial void OnAllowConservativeFallbackWithoutTempChanged(bool value)
    {
        SyncSafetyPolicy();
        RefreshPreCheckBanner();
    }

    partial void OnMaxCpuTempCutoffCChanged(double value) => SyncSafetyPolicy();
    partial void OnAbortOnCalculationErrorChanged(bool value) => SyncSafetyPolicy();

    private void SyncSafetyPolicy()
    {
        Supervisor.UpdatePolicy(Supervisor.CurrentPolicy with
        {
            MaxCpuTempC = Math.Clamp(MaxCpuTempCutoffC, 65.0, 95.0),
            AllowConservativeFallbackWithoutCpuTemp = AllowConservativeFallbackWithoutTemp,
            AbortOnCalculationError = AbortOnCalculationError
        });
    }

    protected override SafetyPreCheckResult EvaluateToolPreCheck()
    {
        SyncSafetyPolicy();
        return Supervisor.EvaluatePreCheck(ToolKind, Coordinator.LatestSnapshot, DurationSeconds, IntensityPercent);
    }

    protected override (DiagnosticWorkerCommand, int, int, long, long, GpuAdapterDescriptor?) BuildExecutionSpec()
    {
        SyncSafetyPolicy();
        var req = new CpuStressRequest
        {
            Profile = SelectedProfile,
            Workload = SelectedWorkload,
            ThreadCount = Math.Clamp(ThreadCount, 1, MaxThreads),
            IntensityPercent = Math.Clamp(IntensityPercent, 10, 100),
            DurationSeconds = Math.Clamp(DurationSeconds, 5, 600)
        };
        return (new DiagnosticWorkerCommand { CommandType = "CpuStressTest", CpuStress = req }, req.DurationSeconds, req.IntensityPercent, 0, 0, null);
    }
}

// =========================================================================
// 5. GPU STRESS TEST VIEWMODEL (wilicc/gpu-burn BSD-2-Clause adaptation)
// =========================================================================
public sealed partial class GpuStressViewModel : DiagnosticSuiteViewModelBase
{
    private readonly IGpuAdapterDiscoveryService _gpuDiscovery;
    private bool _adaptersLoaded;

    public override string ModuleKey => "gpu-stress";
    public override string Title => "GPU Stress Test";
    public override string Subtitle => "Controlled DirectCompute SGEMM stability stress with atomic error verification, TDR detection & thermal cutoff";
    protected override DiagnosticToolKind ToolKind => DiagnosticToolKind.GpuStressTest;
    protected override string DefaultEngineDescription => $"SystemPulse Pro DirectCompute GPU Stability Engine (v{AppIdentity.Version})";
    protected override string DefaultUpstreamAttribution => "FP32 SGEMM + atomic epsilon error-comparison methodology adapted from wilicc/gpu-burn (BSD 2-Clause, commit 0d19c94) and ported to vendor-neutral DirectCompute 5.0 HLSL.";
    protected override string DisclosureLimitationText => "Read-only graphics stability test: never modifies fan curves, GPU firmware, power limits, or overclocking settings. Automatically halts on thermal ceiling, calculation mismatch, or DXGI device reset (TDR).";

    public ObservableCollection<GpuAdapterDescriptor> GpuAdapters { get; } = [];
    public IReadOnlyList<StressProfileKind> Profiles { get; } = [StressProfileKind.Quick, StressProfileKind.Standard, StressProfileKind.Custom];
    public IReadOnlyList<GpuWorkloadKind> Workloads { get; } = [GpuWorkloadKind.DirectCompute, GpuWorkloadKind.Combined];

    [ObservableProperty] private GpuAdapterDescriptor? _selectedAdapter;
    [ObservableProperty] private StressProfileKind _selectedProfile = StressProfileKind.Quick;
    [ObservableProperty] private GpuWorkloadKind _selectedWorkload = GpuWorkloadKind.DirectCompute;
    [ObservableProperty] private int _intensityPercent = 85;
    [ObservableProperty] private int _durationSeconds = 30;
    [ObservableProperty] private double _maxGpuTempCutoffC = 85.0;

    public GpuStressViewModel(
        ISafetySupervisor supervisor,
        IGpuAdapterDiscoveryService gpuDiscovery,
        IHistoryRepository historyRepo,
        IReportExportService exportService,
        ISettingsService settingsService,
        TelemetryCoordinator coordinator,
        UiStateService uiState)
        : base(supervisor, historyRepo, exportService, settingsService, coordinator, uiState)
    {
        _gpuDiscovery = gpuDiscovery;
    }

    public override async Task OnActivatedAsync()
    {
        if (!_adaptersLoaded)
        {
            _adaptersLoaded = true;
            var list = await _gpuDiscovery.DiscoverAdaptersAsync();
            SyncCollection(GpuAdapters, list);
            SelectedAdapter ??= GpuAdapters.FirstOrDefault();
        }
        await base.OnActivatedAsync();
    }

    partial void OnSelectedProfileChanged(StressProfileKind value)
    {
        if (value == StressProfileKind.Quick) { DurationSeconds = 30; IntensityPercent = 80; }
        else if (value == StressProfileKind.Standard) { DurationSeconds = 120; IntensityPercent = 95; }
    }

    partial void OnMaxGpuTempCutoffCChanged(double value) =>
        Supervisor.UpdatePolicy(Supervisor.CurrentPolicy with { MaxGpuTempC = Math.Clamp(value, 65.0, 92.0) });

    protected override SafetyPreCheckResult EvaluateToolPreCheck() =>
        Supervisor.EvaluatePreCheck(ToolKind, Coordinator.LatestSnapshot, DurationSeconds, IntensityPercent, selectedGpu: SelectedAdapter);

    protected override (DiagnosticWorkerCommand, int, int, long, long, GpuAdapterDescriptor?) BuildExecutionSpec()
    {
        Supervisor.UpdatePolicy(Supervisor.CurrentPolicy with { MaxGpuTempC = Math.Clamp(MaxGpuTempCutoffC, 65.0, 92.0) });
        var req = new GpuStressRequest
        {
            AdapterIndex = SelectedAdapter?.AdapterIndex ?? 0,
            Profile = SelectedProfile,
            Workload = SelectedWorkload,
            IntensityPercent = Math.Clamp(IntensityPercent, 10, 100),
            DurationSeconds = Math.Clamp(DurationSeconds, 5, 600)
        };
        return (new DiagnosticWorkerCommand { CommandType = "GpuStressTest", GpuStress = req }, req.DurationSeconds, req.IntensityPercent, 0, 0, SelectedAdapter);
    }
}

// =========================================================================
// 6. RAM INTEGRITY TESTER VIEWMODEL
// =========================================================================
public sealed partial class RamTesterViewModel : DiagnosticSuiteViewModelBase
{
    public override string ModuleKey => "ram-test";
    public override string Title => "RAM Integrity Tester";
    public override string Subtitle => "Non-destructive multi-threaded user-mode memory verification (Walking Bits, Alternating, Address, PRNG, Moving Inversions)";
    protected override DiagnosticToolKind ToolKind => DiagnosticToolKind.RamTester;
    protected override string DefaultEngineDescription => $"SystemPulse Pro User-Mode RAM Integrity Engine (v{AppIdentity.Version})";
    protected override string DefaultUpstreamAttribution => "Clean-room MIT multi-threaded memory pattern verifier. memtester & memtest86plus excluded due to GPLv2.";
    protected override string DisclosureLimitationText => "Windows user-mode memory test: reserves >= 25% / >= 2 GiB physical RAM headroom to reduce OS paging risk, cannot verify kernel or OS-reserved memory, and cannot guarantee zero paging or zero hardware risk. Use a bootable pre-OS tester for full physical RAM coverage.";

    public int MaxThreads => Environment.ProcessorCount;
    public IReadOnlyList<MemoryTestPattern> Patterns { get; } =
    [
        MemoryTestPattern.AllPatterns,
        MemoryTestPattern.MovingInversions,
        MemoryTestPattern.WalkingOnes,
        MemoryTestPattern.WalkingZeros,
        MemoryTestPattern.Alternating,
        MemoryTestPattern.AddressDependent,
        MemoryTestPattern.SeededRandom
    ];

    [ObservableProperty] private long _allocationMb = 1024;
    [ObservableProperty] private long _safeMaxRamMb = 4096;
    [ObservableProperty] private int _threadCount = Math.Max(1, Environment.ProcessorCount / 2);
    [ObservableProperty] private int _durationSeconds = 45;
    [ObservableProperty] private int _maxPasses = 2;
    [ObservableProperty] private MemoryTestPattern _selectedPattern = MemoryTestPattern.AllPatterns;
    [ObservableProperty] private string _ramHeadroomSummary = "Calculating safe OS-reserved RAM budget...";

    public RamTesterViewModel(
        ISafetySupervisor supervisor,
        IHistoryRepository historyRepo,
        IReportExportService exportService,
        ISettingsService settingsService,
        TelemetryCoordinator coordinator,
        UiStateService uiState)
        : base(supervisor, historyRepo, exportService, settingsService, coordinator, uiState) { }

    protected override void OnSnapshotUpdated(HardwareSnapshot snapshot, LiveTelemetryRingBuffer buffer, AppSettings settings)
    {
        base.OnSnapshotUpdated(snapshot, buffer, settings);
        var check = Supervisor.EvaluatePreCheck(ToolKind, snapshot, DurationSeconds, 100, AllocationMb);
        SafeMaxRamMb = Math.Max(64, check.SafeRamAllocationLimitMb);
        RamHeadroomSummary = $"Available: {snapshot.Ram.AvailablePhysicalGb:F1} GiB / {snapshot.Ram.TotalPhysicalGb:F1} GiB · Safe Test Ceiling: {SafeMaxRamMb:N0} MiB (OS Reserve Protected)";
    }

    protected override SafetyPreCheckResult EvaluateToolPreCheck() =>
        Supervisor.EvaluatePreCheck(ToolKind, Coordinator.LatestSnapshot, DurationSeconds, 100, requestedRamMb: AllocationMb);

    protected override (DiagnosticWorkerCommand, int, int, long, long, GpuAdapterDescriptor?) BuildExecutionSpec()
    {
        var req = new RamTestRequest
        {
            AllocationMb = Math.Clamp(AllocationMb, 64, Math.Max(64, SafeMaxRamMb)),
            ThreadCount = Math.Clamp(ThreadCount, 1, MaxThreads),
            DurationSeconds = Math.Clamp(DurationSeconds, 5, 600),
            MaxPasses = Math.Clamp(MaxPasses, 1, 20),
            Pattern = SelectedPattern
        };
        return (new DiagnosticWorkerCommand { CommandType = "RamTester", RamTest = req }, req.DurationSeconds, 100, req.AllocationMb, 0, null);
    }
}

// =========================================================================
// 7. VRAM INTEGRITY TESTER VIEWMODEL (GpuZelenograd/memtest_vulkan zlib adaptation)
// =========================================================================
public sealed partial class VramTesterViewModel : DiagnosticSuiteViewModelBase
{
    private readonly IGpuAdapterDiscoveryService _gpuDiscovery;
    private bool _adaptersLoaded;

    public override string ModuleKey => "vram-test";
    public override string Title => "VRAM Integrity Tester";
    public override string Subtitle => "DirectCompute GPU memory integrity testing with Walking Bits, Alternating, PRNG, Address-Rotated & byte-offset error reporting";
    protected override DiagnosticToolKind ToolKind => DiagnosticToolKind.VramTester;
    protected override string DefaultEngineDescription => $"SystemPulse Pro DirectCompute VRAM Verifier (v{AppIdentity.Version})";
    protected override string DefaultUpstreamAttribution => "Reversed-write/rotated-read GPU memory testing and atomic bit/offset diagnostics adapted from GpuZelenograd/memtest_vulkan (zlib License, commit fd9ff59) + DirectCompute 5.0 patterns.";
    protected override string DisclosureLimitationText => "User-mode VRAM testing reserves desktop/OS framebuffer headroom (max <= 70% dedicated VRAM, leaving >= 512 MiB free) so Windows stays responsive. Because the OS display driver owns active framebuffers, user-mode testing cannot guarantee 100% physical VRAM chip coverage.";

    public ObservableCollection<GpuAdapterDescriptor> GpuAdapters { get; } = [];
    public IReadOnlyList<MemoryTestPattern> Patterns { get; } =
    [
        MemoryTestPattern.AllPatterns,
        MemoryTestPattern.AddressDependent,
        MemoryTestPattern.WalkingOnes,
        MemoryTestPattern.WalkingZeros,
        MemoryTestPattern.Alternating,
        MemoryTestPattern.SeededRandom
    ];

    [ObservableProperty] private GpuAdapterDescriptor? _selectedAdapter;
    [ObservableProperty] private long _allocationMb = 512;
    [ObservableProperty] private long _safeMaxVramMb = 2048;
    [ObservableProperty] private int _durationSeconds = 45;
    [ObservableProperty] private int _maxPasses = 2;
    [ObservableProperty] private MemoryTestPattern _selectedPattern = MemoryTestPattern.AllPatterns;
    [ObservableProperty] private string _vramHeadroomSummary = "Detecting GPU VRAM budget...";

    public VramTesterViewModel(
        ISafetySupervisor supervisor,
        IGpuAdapterDiscoveryService gpuDiscovery,
        IHistoryRepository historyRepo,
        IReportExportService exportService,
        ISettingsService settingsService,
        TelemetryCoordinator coordinator,
        UiStateService uiState)
        : base(supervisor, historyRepo, exportService, settingsService, coordinator, uiState)
    {
        _gpuDiscovery = gpuDiscovery;
    }

    public override async Task OnActivatedAsync()
    {
        if (!_adaptersLoaded)
        {
            _adaptersLoaded = true;
            var list = await _gpuDiscovery.DiscoverAdaptersAsync();
            SyncCollection(GpuAdapters, list);
            SelectedAdapter ??= GpuAdapters.FirstOrDefault();
            UpdateVramHeadroom();
        }
        await base.OnActivatedAsync();
    }

    partial void OnSelectedAdapterChanged(GpuAdapterDescriptor? value)
    {
        UpdateVramHeadroom();
        RefreshPreCheckBanner();
    }

    private void UpdateVramHeadroom()
    {
        if (SelectedAdapter is null)
        {
            VramHeadroomSummary = "No hardware GPU detected.";
            SafeMaxVramMb = 64;
            return;
        }
        SafeMaxVramMb = Math.Max(64, SafetySupervisorEvaluator.ComputeSafeVramAllocationLimitMb(SelectedAdapter.DedicatedVideoMemoryMb, Supervisor.CurrentPolicy));
        if (AllocationMb > SafeMaxVramMb) AllocationMb = SafeMaxVramMb;
        VramHeadroomSummary = $"{SelectedAdapter.Name}: {SelectedAdapter.DedicatedVideoMemoryMb:N0} MiB Dedicated VRAM · Safe User-Mode Ceiling: {SafeMaxVramMb:N0} MiB (Desktop Headroom Reserved)";
    }

    protected override SafetyPreCheckResult EvaluateToolPreCheck() =>
        Supervisor.EvaluatePreCheck(ToolKind, Coordinator.LatestSnapshot, DurationSeconds, 100, requestedVramMb: AllocationMb, selectedGpu: SelectedAdapter);

    protected override (DiagnosticWorkerCommand, int, int, long, long, GpuAdapterDescriptor?) BuildExecutionSpec()
    {
        var req = new VramTestRequest
        {
            AdapterIndex = SelectedAdapter?.AdapterIndex ?? 0,
            AllocationMb = Math.Clamp(AllocationMb, 64, Math.Max(64, SafeMaxVramMb)),
            DurationSeconds = Math.Clamp(DurationSeconds, 5, 600),
            MaxPasses = Math.Clamp(MaxPasses, 1, 20),
            Pattern = SelectedPattern
        };
        return (new DiagnosticWorkerCommand { CommandType = "VramTester", VramTest = req }, req.DurationSeconds, 100, 0, req.AllocationMb, SelectedAdapter);
    }
}
