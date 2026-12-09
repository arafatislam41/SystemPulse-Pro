using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemPulsePro.App.Controls;
using SystemPulsePro.App.Services;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.App.ViewModels;

public sealed record CpuCoreRow(
    string Name,
    string LoadDisplay,
    double LoadNumeric,
    string ClockDisplay,
    string EffectiveClockDisplay,
    string TempDisplay,
    string RequestedVidDisplay,
    string ActualVoltageDisplay);

public sealed record AdvancedSensorRow(
    string Name,
    string Category,
    string CurrentDisplay,
    string MinDisplay,
    string AvgDisplay,
    string MaxDisplay,
    string Source,
    string Reliability);

public sealed partial class CpuViewModel : ModuleViewModelBase
{
    private IReadOnlyList<NamedSensorStat> _allRawSensors = [];

    public override string ModuleKey => "cpu";
    public override string Title => "CPU Monitoring";
    public override string Subtitle => "Processor utilization, package thermals & power, silicon limits, per-core telemetry, and raw sensors";

    [ObservableProperty] private string _cpuName = "Detecting...";
    [ObservableProperty] private string _vendorAndSpec = "N/A";
    [ObservableProperty] private double? _totalLoadNumeric;
    [ObservableProperty] private double _totalLoadBarValue;
    [ObservableProperty] private string _totalLoadDisplay = "N/A";
    [ObservableProperty] private string _loadStatsSummary = "Min/Avg/Max: N/A";

    [ObservableProperty] private string _packageTempDisplay = "N/A";
    [ObservableProperty] private string _packageTempStatsSummary = "Min/Avg/Max: N/A";
    [ObservableProperty] private string _packagePowerDisplay = "N/A";
    [ObservableProperty] private string _packagePowerSubtext = "Core: N/A · SoC: N/A";
    [ObservableProperty] private string _packagePowerStatsSummary = "Min/Avg/Max: N/A";
    [ObservableProperty] private DataProvenance _powerProvenance = DataProvenance.Unavailable;

    [ObservableProperty] private string _avgClockDisplay = "N/A";
    [ObservableProperty] private string _clockDetailSubtext = "Effective: N/A · Boost: N/A";
    [ObservableProperty] private string _voltageDisplay = "N/A";
    [ObservableProperty] private string _voltageSubtext = "Req. VID: N/A · SoC: N/A";
    [ObservableProperty] private string _thermalThrottleDisplay = "N/A";

    // AMD PPT / TDC / EDC
    [ObservableProperty] private string _pptDisplay = "N/A";
    [ObservableProperty] private double _pptPercentNumeric;
    [ObservableProperty] private string _pptSubtext = "Limit: N/A";
    [ObservableProperty] private string _tdcDisplay = "N/A";
    [ObservableProperty] private double _tdcPercentNumeric;
    [ObservableProperty] private string _tdcSubtext = "Limit: N/A";
    [ObservableProperty] private string _edcDisplay = "N/A";
    [ObservableProperty] private double _edcPercentNumeric;
    [ObservableProperty] private string _edcSubtext = "Limit: N/A";
    [ObservableProperty] private string _ccdSummaryDisplay = "N/A";

    [ObservableProperty] private string _processThreadDisplay = "N/A";
    [ObservableProperty] private string _cacheDisplay = "N/A";
    [ObservableProperty] private string? _sensorNotes;
    [ObservableProperty] private string _sensorSearchQuery = string.Empty;
    [ObservableProperty] private int _advancedSensorCount;
    [ObservableProperty] private string _copyFeedback = string.Empty;
    [ObservableProperty] private IReadOnlyList<ChartSeries> _loadHistorySeries = [];
    [ObservableProperty] private IReadOnlyList<DateTime> _timestamps = [];

    public ObservableCollection<KeyValueRow> SiliconDetails { get; } = [];
    public ObservableCollection<CpuCoreRow> Cores { get; } = [];
    public ObservableCollection<AdvancedSensorRow> FilteredAdvancedSensors { get; } = [];

    public CpuViewModel(UiStateService? uiState = null)
    {
        AttachUiState(uiState, defaultTab: 0);
    }

    partial void OnSensorSearchQueryChanged(string value) => ApplySensorFilter();

    [RelayCommand]
    private void CopySensorsTable()
    {
        var tsv = UiStateService.BuildTsv(
            FilteredAdvancedSensors,
            ("Sensor", s => s.Name),
            ("Category", s => s.Category),
            ("Current", s => s.CurrentDisplay),
            ("Min", s => s.MinDisplay),
            ("Avg", s => s.AvgDisplay),
            ("Max", s => s.MaxDisplay),
            ("Source", s => s.Source),
            ("Reliability", s => s.Reliability));
        if (UiStateService.TryCopyText(tsv))
            CopyFeedback = $"Copied {FilteredAdvancedSensors.Count} CPU sensor rows (TSV).";
    }

    protected override void OnSnapshotUpdated(HardwareSnapshot snapshot, LiveTelemetryRingBuffer buffer, AppSettings settings)
    {
        var c = snapshot.Cpu;
        CpuName = c.Name;
        VendorAndSpec = $"{c.Vendor} · {c.PhysicalCores?.ToString() ?? "N/A"} Cores / {c.LogicalProcessors?.ToString() ?? "N/A"} Threads · Base {FormatVal(c.MaxClockMhz, "MHz", "F0")} · Bus {FormatVal(c.BusSpeedMhz, "MHz", "F1")}";
        TotalLoadNumeric = c.TotalLoadPercent;
        TotalLoadBarValue = Math.Clamp(c.TotalLoadPercent ?? 0, 0, 100);
        TotalLoadDisplay = FormatVal(c.TotalLoadPercent, "%");
        LoadStatsSummary = c.LoadStats?.FormatTriple("%") ?? "Min/Avg/Max: N/A";

        PackageTempDisplay = FormatTemp(c.PackageTemperatureC);
        PackageTempStatsSummary = FormatTempTriple(c.PackageTempStats);

        PackagePowerDisplay = FormatVal(c.PackagePowerWatts, "W");
        PackagePowerSubtext = $"Core: {FormatVal(c.CorePowerWatts, "W")} · SoC: {FormatVal(c.SocPowerWatts, "W")}";
        PackagePowerStatsSummary = c.PackagePowerStats?.FormatTriple("W") ?? "Min/Avg/Max: N/A";
        PowerProvenance = c.PowerProvenance;

        AvgClockDisplay = FormatVal(c.CoreClockAverageMhz, "MHz", "F0");
        ClockDetailSubtext = $"Effective: {FormatVal(c.EffectiveClockAverageMhz, "MHz", "F0")} · Boost: {FormatVal(c.BoostClockMaxMhz, "MHz", "F0")}";

        VoltageDisplay = FormatVal(c.CoreVoltageV, "V", "F3");
        VoltageSubtext = $"Req. VID: {FormatVal(c.CoreVidAverageV, "V", "F3")} · SoC: {FormatVal(c.SocVoltageV, "V", "F3")}";
        ThermalThrottleDisplay = c.ThermalThrottlingDisplay;

        PptDisplay = c.PptWatts.HasValue ? $"{c.PptWatts:F1} W" : (c.PptPercent.HasValue ? $"{c.PptPercent:F1}%" : "N/A");
        PptPercentNumeric = Math.Clamp(c.PptPercent ?? 0, 0, 100);
        PptSubtext = c.PptLimitWatts.HasValue
            ? $"Limit: {c.PptLimitWatts:F0} W ({FormatVal(c.PptPercent, "%")})"
            : (c.PptPercent.HasValue ? $"Utilization: {c.PptPercent:F1}%" : "N/A (AMD SMU)");

        TdcDisplay = c.TdcAmps.HasValue ? $"{c.TdcAmps:F1} A" : (c.TdcPercent.HasValue ? $"{c.TdcPercent:F1}%" : "N/A");
        TdcPercentNumeric = Math.Clamp(c.TdcPercent ?? 0, 0, 100);
        TdcSubtext = c.TdcLimitAmps.HasValue
            ? $"Limit: {c.TdcLimitAmps:F0} A ({FormatVal(c.TdcPercent, "%")})"
            : (c.TdcPercent.HasValue ? $"Utilization: {c.TdcPercent:F1}%" : "N/A (AMD SMU)");

        EdcDisplay = c.EdcAmps.HasValue ? $"{c.EdcAmps:F1} A" : (c.EdcPercent.HasValue ? $"{c.EdcPercent:F1}%" : "N/A");
        EdcPercentNumeric = Math.Clamp(c.EdcPercent ?? 0, 0, 100);
        EdcSubtext = c.EdcLimitAmps.HasValue
            ? $"Limit: {c.EdcLimitAmps:F0} A ({FormatVal(c.EdcPercent, "%")})"
            : (c.EdcPercent.HasValue ? $"Utilization: {c.EdcPercent:F1}%" : "N/A (AMD SMU)");

        CcdSummaryDisplay = c.CcdTemperatures.Count > 0
            ? string.Join(" · ", c.CcdTemperatures.Select(t => $"{t.Name}: {FormatTemp(t.Current)}"))
            : "N/A";

        ProcessThreadDisplay = c.ProcessCount.HasValue ? $"{c.ProcessCount:N0} processes · {c.ThreadCount:N0} threads" : "N/A";
        CacheDisplay = $"L2: {c.L2CacheKb ?? "N/A"} · L3: {c.L3CacheKb ?? "N/A"}";
        SensorNotes = c.SensorNotes;

        var details = new List<KeyValueRow>
        {
            new("Core Voltage (SVI2 / Vcore)", VoltageDisplay, VoltageSubtext),
            new("Effective / Boost Clocks", AvgClockDisplay, ClockDetailSubtext),
            new("Package Power (RAPL / SMU)", PackagePowerDisplay, $"{PackagePowerSubtext} · {PackagePowerStatsSummary}"),
            new("PPT (Package Power Tracking)", PptDisplay, PptSubtext),
            new("TDC (Thermal Design Current)", TdcDisplay, TdcSubtext),
            new("EDC (Electrical Design Current)", EdcDisplay, EdcSubtext),
            new("CCD / Die Thermals", CcdSummaryDisplay, $"Thermal Throttle: {ThermalThrottleDisplay}"),
            new("Cache & OS Scheduling", CacheDisplay, ProcessThreadDisplay)
        };
        SyncCollection(SiliconDetails, details);

        Timestamps = buffer.Timestamps;
        LoadHistorySeries =
        [
            new ChartSeries("CPU Total Load", Color.FromRgb(56, 189, 248), buffer.CpuLoad, "%")
        ];

        var coreRows = new List<CpuCoreRow>(c.Cores.Count);
        foreach (var core in c.Cores)
        {
            coreRows.Add(new CpuCoreRow(
                core.Name,
                FormatVal(core.LoadPercent, "%"),
                core.LoadPercent ?? 0,
                FormatVal(core.ClockMhz, "MHz", "F0"),
                FormatVal(core.EffectiveClockMhz, "MHz", "F0"),
                FormatTemp(core.TemperatureC),
                FormatVal(core.RequestedVidV, "V", "F3"),
                FormatVal(core.VoltageV, "V", "F3")));
        }
        SyncCollection(Cores, coreRows);

        _allRawSensors = c.AdvancedSensors;
        AdvancedSensorCount = _allRawSensors.Count;
        ApplySensorFilter();
    }

    private void ApplySensorFilter()
    {
        var q = SensorSearchQuery?.Trim() ?? string.Empty;
        var rows = new List<AdvancedSensorRow>();
        foreach (var s in _allRawSensors)
        {
            if (!string.IsNullOrEmpty(q) &&
                !s.Name.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !s.Category.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string fmt = s.Unit == "V" ? "F3" : (s.Unit == "MHz" ? "F0" : "F1");
            string cur = s.Unit == "°C" ? FormatTemp(s.Current) : FormatVal(s.Current, s.Unit, fmt);
            string min = s.Unit == "°C" ? FormatTemp(s.Min) : FormatVal(s.Min, s.Unit, fmt);
            string avg = s.Unit == "°C" ? FormatTemp(s.Average) : FormatVal(s.Average, s.Unit, fmt);
            string max = s.Unit == "°C" ? FormatTemp(s.Max) : FormatVal(s.Max, s.Unit, fmt);

            rows.Add(new AdvancedSensorRow(s.Name, s.Category, cur, min, avg, max, s.Source, s.Reliability));
        }

        SyncCollection(FilteredAdvancedSensors, rows);
    }

    private string FormatTempTriple(SensorStatValue? stat) =>
        stat is { SampleCount: > 0 }
            ? $"Min {FormatTemp(stat.Min)} · Avg {FormatTemp(stat.Average)} · Max {FormatTemp(stat.Max)}"
            : "Min/Avg/Max: N/A";
}

public sealed record GpuDisplayCard(
    string Name,
    string VendorBadge,
    string DriverAndSource,
    double? CoreLoadNumeric,
    double CoreLoadBarValue,
    string CoreLoadDisplay,
    string TempDisplay,
    string HotSpotDisplay,
    string VramTempDisplay,
    string TempStatsDisplay,
    string CoreClockDisplay,
    string MemClockDisplay,
    string VoltageDisplay,
    string PowerDisplay,
    string PowerLimitDisplay,
    string PowerStatsDisplay,
    DataProvenance PowerProvenance,
    string FanDisplay,
    string VramDisplay,
    double VramPercentNumeric,
    string PcieLinkDisplay,
    string ThrottleSummary,
    string? SensorNotes);

public sealed partial class GpuViewModel : ModuleViewModelBase
{
    public override string ModuleKey => "gpu";
    public override string Title => "GPU Monitoring";
    public override string Subtitle => "Graphics load, core/hotspot thermals, board power, VRAM allocation, PCIe link, and fan telemetry";

    [ObservableProperty] private bool _hasGpus;
    [ObservableProperty] private IReadOnlyList<ChartSeries> _gpuHistorySeries = [];
    [ObservableProperty] private IReadOnlyList<DateTime> _timestamps = [];

    public ObservableCollection<GpuDisplayCard> Gpus { get; } = [];
    public ObservableCollection<KeyValueRow> TechnicalDetails { get; } = [];

    public GpuViewModel(UiStateService? uiState = null)
    {
        AttachUiState(uiState, defaultTab: 0);
    }

    protected override void OnSnapshotUpdated(HardwareSnapshot snapshot, LiveTelemetryRingBuffer buffer, AppSettings settings)
    {
        var gpuCards = new List<GpuDisplayCard>(snapshot.Gpus.Count);
        var techRows = new List<KeyValueRow>();

        foreach (var g in snapshot.Gpus)
        {
            string fanText = g.FanSpeedRpm.HasValue && g.FanDutyPercent.HasValue
                ? $"{g.FanSpeedRpm:F0} RPM ({g.FanDutyPercent:F0}%)"
                : g.FanSpeedRpm.HasValue ? $"{g.FanSpeedRpm:F0} RPM"
                : g.FanDutyPercent.HasValue ? $"{g.FanDutyPercent:F0}%"
                : "N/A";

            string vramText = g.VramUsedMb.HasValue && g.VramTotalMb.HasValue
                ? $"{g.VramUsedMb / 1024.0:F2} / {g.VramTotalMb / 1024.0:F2} GiB ({g.VramLoadPercent:F0}%)"
                : g.VramTotalMb.HasValue ? $"{g.VramTotalMb / 1024.0:F2} GiB Total (usage N/A)"
                : "N/A";

            string tempStats = g.TempStats is { SampleCount: > 0 }
                ? $"Min {FormatTemp(g.TempStats.Min)} · Avg {FormatTemp(g.TempStats.Average)} · Max {FormatTemp(g.TempStats.Max)}"
                : "Min/Avg/Max: N/A";

            string powerStats = g.PowerStats?.FormatTriple("W") ?? "Min/Avg/Max: N/A";
            string prefix = snapshot.Gpus.Count > 1 ? $"[{g.Name}] " : string.Empty;

            gpuCards.Add(new GpuDisplayCard(
                g.Name,
                g.IsIntegrated ? $"{g.Vendor} · Integrated" : $"{g.Vendor} · Discrete",
                $"Driver: {g.DriverVersion ?? "N/A"} · Source: {g.TelemetrySource}",
                g.CoreLoadPercent,
                Math.Clamp(g.CoreLoadPercent ?? 0, 0, 100),
                FormatVal(g.CoreLoadPercent, "%"),
                FormatTemp(g.TemperatureC),
                FormatTemp(g.HotSpotTemperatureC),
                FormatTemp(g.MemoryTemperatureC),
                tempStats,
                FormatVal(g.CoreClockMhz, "MHz", "F0"),
                FormatVal(g.MemoryClockMhz, "MHz", "F0"),
                FormatVal(g.CoreVoltageV, "V", "F3"),
                FormatVal(g.PowerWatts, "W"),
                g.PowerLimitWatts.HasValue ? $"Limit: {g.PowerLimitWatts:F0} W" : "Limit: N/A",
                powerStats,
                g.PowerProvenance,
                fanText,
                vramText,
                g.VramLoadPercent ?? 0,
                g.PcieLinkDisplay ?? "N/A",
                g.ThrottleReasonSummary ?? "N/A",
                g.SensorNotes));

            techRows.Add(new($"{prefix}Core / Hotspot / VRAM Temp", $"{FormatTemp(g.TemperatureC)} / {FormatTemp(g.HotSpotTemperatureC)} / {FormatTemp(g.MemoryTemperatureC)}", tempStats));
            techRows.Add(new($"{prefix}Core / Memory Clocks", $"{FormatVal(g.CoreClockMhz, "MHz", "F0")} / {FormatVal(g.MemoryClockMhz, "MHz", "F0")}", $"Core Voltage: {FormatVal(g.CoreVoltageV, "V", "F3")}"));
            techRows.Add(new($"{prefix}Board Power & Limit", $"{FormatVal(g.PowerWatts, "W")} ({g.PowerProvenance})", $"{(g.PowerLimitWatts.HasValue ? $"Limit: {g.PowerLimitWatts:F0} W" : "Limit: N/A")} · {powerStats}"));
            techRows.Add(new($"{prefix}VRAM Allocation", vramText, "Binary IEC GiB (1024 MiB)"));
            techRows.Add(new($"{prefix}Cooling Fan", fanText, "0 RPM indicates passive zero-dB fan stop when cool"));
            techRows.Add(new($"{prefix}PCIe Bus Link", g.PcieLinkDisplay ?? "N/A", $"Throttle State: {g.ThrottleReasonSummary ?? "N/A"}"));
            techRows.Add(new($"{prefix}Driver & Backend", g.DriverVersion ?? "N/A", g.TelemetrySource));
        }
        SyncCollection(Gpus, gpuCards);
        SyncCollection(TechnicalDetails, techRows);

        HasGpus = Gpus.Count > 0;
        Timestamps = buffer.Timestamps;
        GpuHistorySeries =
        [
            new ChartSeries("Primary GPU Load", Color.FromRgb(34, 197, 94), buffer.GpuLoad, "%")
        ];
    }
}

public sealed record RamModuleRow(string Slot, string Capacity, string Type, string Speed, string Manufacturer, string PartNumber);

public sealed partial class RamViewModel : ModuleViewModelBase
{
    public override string ModuleKey => "ram";
    public override string Title => "RAM Monitoring";
    public override string Subtitle => "Physical memory utilization (GiB), commit charge, pagefile footprint, and installed DIMM specifications";

    [ObservableProperty] private double? _usagePercentNumeric;
    [ObservableProperty] private double _usageBarValue;
    [ObservableProperty] private string _usagePercentDisplay = "N/A";
    [ObservableProperty] private string _usedPhysicalDisplay = "N/A";
    [ObservableProperty] private string _availablePhysicalDisplay = "N/A";
    [ObservableProperty] private string _totalPhysicalDisplay = "N/A";
    [ObservableProperty] private string _commitDisplay = "N/A";
    [ObservableProperty] private string _clockDisplay = "N/A";
    [ObservableProperty] private string _temperatureDisplay = "N/A";
    [ObservableProperty] private IReadOnlyList<ChartSeries> _ramSeries = [];
    [ObservableProperty] private IReadOnlyList<DateTime> _timestamps = [];

    public ObservableCollection<KeyValueRow> MemoryDetails { get; } = [];
    public ObservableCollection<RamModuleRow> Modules { get; } = [];

    public RamViewModel(UiStateService? uiState = null)
    {
        AttachUiState(uiState, defaultTab: 0);
    }

    protected override void OnSnapshotUpdated(HardwareSnapshot snapshot, LiveTelemetryRingBuffer buffer, AppSettings settings)
    {
        var r = snapshot.Ram;
        UsagePercentNumeric = r.TotalPhysicalGb > 0 ? r.UsagePercent : null;
        UsageBarValue = Math.Clamp(r.TotalPhysicalGb > 0 ? r.UsagePercent : 0, 0, 100);
        UsagePercentDisplay = r.TotalPhysicalGb > 0 ? $"{r.UsagePercent:F1} %" : "N/A";
        // GlobalMemoryStatusEx computes values divided by 1024^3 -> exact IEC GiB
        UsedPhysicalDisplay = r.TotalPhysicalGb > 0 ? $"{r.UsedPhysicalGb:F2} GiB" : "N/A";
        AvailablePhysicalDisplay = r.TotalPhysicalGb > 0 ? $"{r.AvailablePhysicalGb:F2} GiB" : "N/A";
        TotalPhysicalDisplay = r.TotalPhysicalGb > 0 ? $"{r.TotalPhysicalGb:F2} GiB" : "N/A";
        CommitDisplay = r.CommitUsedGb.HasValue && r.CommitTotalGb.HasValue
            ? $"{r.CommitUsedGb:F2} / {r.CommitTotalGb:F2} GiB"
            : "N/A";
        ClockDisplay = FormatVal(r.MemoryClockMhz, "MHz", "F0");
        TemperatureDisplay = FormatTemp(r.TemperatureC);

        SyncCollection(MemoryDetails,
        [
            new("Physical Memory (Used / Total)", $"{UsedPhysicalDisplay} / {TotalPhysicalDisplay}", $"{UsagePercentDisplay} utilized (IEC GiB)"),
            new("Available Physical Memory", AvailablePhysicalDisplay, "Win32 GlobalMemoryStatusEx"),
            new("Commit Charge (Used / Limit)", CommitDisplay, "Physical RAM + Pagefile virtual commit"),
            new("Pagefile (Used / Total)", r.PageFileUsedGb.HasValue && r.PageFileTotalGb.HasValue ? $"{r.PageFileUsedGb:F2} / {r.PageFileTotalGb:F2} GiB" : "N/A", "Windows paging file"),
            new("Memory Speed / DIMM Thermal", $"{ClockDisplay} · Temp: {TemperatureDisplay}", $"{r.Modules.Count} installed DIMM slot(s) reported by SMBIOS")
        ]);

        Timestamps = buffer.Timestamps;
        RamSeries =
        [
            new ChartSeries("RAM Usage", Color.FromRgb(129, 140, 248), buffer.RamUsage, "%")
        ];

        var moduleRows = new List<RamModuleRow>(r.Modules.Count);
        foreach (var m in r.Modules)
        {
            moduleRows.Add(new RamModuleRow(
                m.DeviceLocator,
                MetricFormatter.FormatBinaryBytes(m.CapacityBytes),
                $"{m.MemoryType} ({m.FormFactor})",
                (m.ConfiguredSpeedMhz ?? m.SpeedMhz) is int spd ? $"{spd} MHz" : "N/A",
                m.Manufacturer,
                m.PartNumber));
        }
        SyncCollection(Modules, moduleRows);
    }
}
