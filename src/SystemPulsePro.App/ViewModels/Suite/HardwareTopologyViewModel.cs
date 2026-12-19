using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SystemPulsePro.App.Services;
using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.App.ViewModels.Suite;

public sealed partial class HardwareTopologyViewModel : ModuleViewModelBase
{
    private readonly IHardwareTopologyService _topologyService;
    private readonly IReportExportService _exportService;
    private readonly ISettingsService _settingsService;
    private bool _loaded;

    public override string ModuleKey => "topology";
    public override string Title => "Hardware Topology Explorer";
    public override string Subtitle => "Read-only CPU cores, caches, NUMA, ISA, memory DIMMs, PCIe links & USB tree";

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _cpuName = "Discovering topology...";
    [ObservableProperty] private string _coreTopologySummary = "—";
    [ObservableProperty] private string _cacheSummary = "—";
    [ObservableProperty] private string _numaAndGroupsSummary = "—";
    [ObservableProperty] private string _memorySummary = "—";
    [ObservableProperty] private string _ioDeviceCounts = "—";
    [ObservableProperty] private string _instructionSetsDisplay = "—";
    [ObservableProperty] private string _upstreamAttribution = string.Empty;
    [ObservableProperty] private string _selectedNodeTitle = "Select a hardware node to inspect details";
    [ObservableProperty] private string _selectedNodeCategory = "Topology Inspector";
    [ObservableProperty] private string _exportStatus = string.Empty;
    [ObservableProperty] private HardwareTopologyNode? _selectedNode;

    public ObservableCollection<HardwareTopologyNode> RootNodes { get; } = [];
    public ObservableCollection<KeyValueRow> SelectedProperties { get; } = [];

    public HardwareTopologyViewModel(
        IHardwareTopologyService topologyService,
        IReportExportService exportService,
        ISettingsService settingsService,
        UiStateService uiState)
    {
        _topologyService = topologyService;
        _exportService = exportService;
        _settingsService = settingsService;
        AttachUiState(uiState, defaultTab: 0);
    }

    partial void OnSelectedNodeChanged(HardwareTopologyNode? value)
    {
        if (value is null)
        {
            SelectedNodeTitle = "Select a hardware node";
            SelectedNodeCategory = "Topology Inspector";
            SelectedProperties.Clear();
            return;
        }
        SelectedNodeTitle = value.Name;
        SelectedNodeCategory = $"{value.Category} · {value.Summary}";
        SyncCollection(SelectedProperties, value.Properties);
    }

    public override async Task OnActivatedAsync()
    {
        if (!_loaded)
        {
            _loaded = true;
            await RefreshTopologyAsync();
        }
    }

    [RelayCommand]
    private async Task RefreshTopologyAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        ExportStatus = string.Empty;
        try
        {
            var snap = await _topologyService.CaptureTopologyAsync();
            CpuName = snap.CpuName;
            CoreTopologySummary = snap.HasHybridCores
                ? $"{snap.PackageCount} Socket · {snap.PhysicalCoreCount}C ({snap.PerformanceCoreCount}P + {snap.EfficiencyCoreCount}E) / {snap.LogicalProcessorCount}T"
                : $"{snap.PackageCount} Socket · {snap.PhysicalCoreCount}C / {snap.LogicalProcessorCount}T ({(snap.SmtEnabled ? "SMT Active" : "1T/Core")})";
            CacheSummary = snap.CacheSummary;
            NumaAndGroupsSummary = $"{snap.NumaNodeCount} NUMA Node(s) · {snap.ProcessorGroupCount} Processor Group(s)";
            MemorySummary = snap.MemorySummary;
            IoDeviceCounts = $"{snap.PcieDeviceCount} PCIe Devices · {snap.UsbDeviceCount} USB Endpoints";
            InstructionSetsDisplay = snap.InstructionSets.Count > 0 ? string.Join(", ", snap.InstructionSets) : "N/A";
            UpstreamAttribution = snap.UpstreamAttribution;

            RootNodes.Clear();
            foreach (var r in snap.RootNodes) RootNodes.Add(r);
            if (RootNodes.Count > 0) SelectedNode = RootNodes[0];
        }
        catch (Exception ex)
        {
            ExportStatus = $"Topology scan failed: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private void CopySelectedDetails()
    {
        if (SelectedProperties.Count == 0) return;
        if (UiStateService.TryCopyText(UiStateService.BuildKeyValueTsv(SelectedProperties)))
            ExportStatus = "Copied selected node details to clipboard.";
    }

    [RelayCommand]
    private async Task ExportJsonAsync()
    {
        var dlg = new SaveFileDialog
        {
            Title = "Export Hardware Topology (JSON)",
            Filter = "JSON File (*.json)|*.json",
            FileName = $"SystemPulsePro_Topology_{DateTime.Now:yyyyMMdd_HHmmss}.json"
        };
        if (dlg.ShowDialog() != true) return;

        var record = new DiagnosticRunRecord
        {
            ToolKind = DiagnosticToolKind.HardwareTopologyExplorer,
            ToolDisplayName = Title,
            EngineName = "SystemPulse Pro Hardware Topology Explorer",
            UpstreamAttribution = UpstreamAttribution,
            HardwareSummary = $"{CpuName} | {CoreTopologySummary} | {MemorySummary}",
            ParametersSummary = "Read-only Win32/WMI/CfgMgr32 hardware enumeration",
            PrimaryScoreLabel = "Discovered Devices",
            PrimaryScoreValue = RootNodes.Count,
            PrimaryScoreUnit = "subsystems",
            Metrics =
            [
                new("Processor Topology", CoreTopologySummary, "", "CPU"),
                new("Cache Hierarchy", CacheSummary, "", "CPU"),
                new("NUMA & Groups", NumaAndGroupsSummary, "", "CPU"),
                new("Supported ISA", InstructionSetsDisplay, "", "CPU"),
                new("Memory Topology", MemorySummary, "", "Memory"),
                new("I/O Fabric", IoDeviceCounts, "", "I/O")
            ]
        };

        await _exportService.ExportDiagnosticRunJsonAsync(dlg.FileName, record, null, _settingsService.Current.RedactSensitiveIdentifiersInExports);
        ExportStatus = $"Exported topology JSON: {System.IO.Path.GetFileName(dlg.FileName)}";
    }
}
