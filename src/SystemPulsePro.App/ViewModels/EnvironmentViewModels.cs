using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemPulsePro.App.Controls;
using SystemPulsePro.App.Services;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.App.ViewModels;

public sealed record PowerRailRow(
    string Component,
    string SensorName,
    string WattsDisplay,
    DataProvenance Provenance,
    string ProvenanceBadge,
    string ScopeLabel,
    string Source);

public sealed record DailyEnergyRow(
    string DateLocal,
    string EnergyWhDisplay,
    string EnergyKwhDisplay,
    string EstimatedCostDisplay,
    string AvgPeakWattsDisplay,
    string ProvenanceLabel);

public sealed record CurrencyPreset(string Code, string Symbol, double DefaultTariff, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class PowerViewModel : ModuleViewModelBase
{
    private readonly ISettingsService _settingsService;
    private readonly IHistoryRepository _historyRepo;
    private readonly TelemetryCoordinator _coordinator;
    private DateTime _lastEnergyHistoryLoadUtc = DateTime.MinValue;
    private bool _isLoadingTariff;
    private bool _isReloadingEnergyHistory;

    public override string ModuleKey => "power";
    public override string Title => "Power Consumption";
    public override string Subtitle => "Measured component vs estimated system vs wall/PSU power, Wh/kWh energy integration, and electricity cost";

    [ObservableProperty] private string _measuredSumDisplay = "N/A";
    [ObservableProperty] private string _measuredStatsDisplay = "Min/Avg/Max: N/A";
    [ObservableProperty] private string _measuredSummaryNote = "No hardware power rails exposed.";

    [ObservableProperty] private string _estimatedSystemDisplay = "N/A";
    [ObservableProperty] private string _estimatedStatsDisplay = "Min/Avg/Max: N/A";
    [ObservableProperty] private DataProvenance _estimatedProvenance = DataProvenance.Unavailable;
    [ObservableProperty] private string _estimatedBadgeText = "UNAVAILABLE";

    [ObservableProperty] private string _wallPowerDisplay = "N/A";
    [ObservableProperty] private DataProvenance _wallPowerProvenance = DataProvenance.Unavailable;
    [ObservableProperty] private string _wallPowerBadge = "UNAVAILABLE";
    [ObservableProperty] private string _wallPowerNote = "No hardware PSU power meter or DC battery discharge rail detected.";

    [ObservableProperty] private string _cpuPowerDisplay = "N/A";
    [ObservableProperty] private string _gpuPowerDisplay = "N/A";
    [ObservableProperty] private string _dramPowerDisplay = "N/A";
    [ObservableProperty] private string _boardStoragePowerDisplay = "N/A";
    [ObservableProperty] private string _powerPlanDisplay = "N/A";
    [ObservableProperty] private string _methodologyNote = "Waiting for telemetry...";

    // Session Energy, Idle vs Load, and Electricity Cost
    [ObservableProperty] private string _sessionEnergyWhDisplay = "0.00 Wh";
    [ObservableProperty] private string _sessionEnergyKwhDisplay = "0.0000 kWh";
    [ObservableProperty] private string _sessionEnergyProvenanceText = "UNAVAILABLE";
    [ObservableProperty] private DataProvenance _sessionEnergyProvenance = DataProvenance.Unavailable;
    [ObservableProperty] private string _sessionDurationDisplay = "00:00:00";
    [ObservableProperty] private string _idleVsLoadDisplay = "Idle: N/A · Load: N/A";
    [ObservableProperty] private string _sessionCostDisplay = "N/A";
    [ObservableProperty] private string _projectedCostDisplay = "Daily: N/A · Monthly (30d): N/A";
    [ObservableProperty] private string _monthlyHistorySummary = "30-Day Recorded Total: 0.000 kWh";

    // Configurable Electricity Tariff (including BDT ৳)
    [ObservableProperty] private CurrencyPreset _selectedCurrency;
    [ObservableProperty] private string _tariffRateInput = "8.95";
    [ObservableProperty] private string _tariffStatusNote = string.Empty;
    [ObservableProperty] private bool _isTariffExpanded;
    [ObservableProperty] private string _copyFeedback = string.Empty;

    [ObservableProperty] private IReadOnlyList<ChartSeries> _powerSeries = [];
    [ObservableProperty] private IReadOnlyList<DateTime> _timestamps = [];
    [ObservableProperty] private IReadOnlyList<BarChartItem> _dailyEnergyBars = [];

    public ObservableCollection<CurrencyPreset> CurrencyOptions { get; } =
    [
        new("BDT", "৳", 8.95, "BDT (৳) — Bangladesh Taka"),
        new("USD", "$", 0.16, "USD ($) — US Dollar"),
        new("EUR", "€", 0.30, "EUR (€) — Euro"),
        new("GBP", "£", 0.25, "GBP (£) — British Pound"),
        new("INR", "₹", 8.00, "INR (₹) — Indian Rupee")
    ];

    public ObservableCollection<PowerRailRow> Rails { get; } = [];
    public ObservableCollection<DailyEnergyRow> DailyEnergyHistory { get; } = [];

    public PowerViewModel(
        ISettingsService settingsService,
        IHistoryRepository historyRepo,
        TelemetryCoordinator coordinator,
        UiStateService? uiState = null)
    {
        _settingsService = settingsService;
        _historyRepo = historyRepo;
        _coordinator = coordinator;
        _selectedCurrency = CurrencyOptions[0];
        AttachUiState(uiState, defaultTab: 0);
        _isTariffExpanded = GetSavedSectionExpanded("power.tariff", defaultExpanded: false);
    }

    partial void OnIsTariffExpandedChanged(bool value) => SaveSectionExpanded("power.tariff", value);

    [RelayCommand]
    private void CopyRailsTable()
    {
        var tsv = UiStateService.BuildTsv(
            Rails,
            ("Component", r => r.Component),
            ("Sensor", r => r.SensorName),
            ("Power", r => r.WattsDisplay),
            ("Type", r => r.ProvenanceBadge),
            ("Scope", r => r.ScopeLabel),
            ("Source", r => r.Source));
        if (UiStateService.TryCopyText(tsv))
            CopyFeedback = $"Copied {Rails.Count} power rail rows (TSV).";
    }

    partial void OnSelectedCurrencyChanged(CurrencyPreset value)
    {
        if (_isLoadingTariff || value is null) return;
        TariffRateInput = value.DefaultTariff.ToString("F2");
    }

    public override async Task OnActivatedAsync()
    {
        _isLoadingTariff = true;
        try
        {
            var s = _settingsService.Current;
            var match = CurrencyOptions.FirstOrDefault(c => c.Code.Equals(s.ElectricityCurrencyCode, StringComparison.OrdinalIgnoreCase)) ?? CurrencyOptions[0];
            SelectedCurrency = match;
            TariffRateInput = s.ElectricityTariffPerKwh.ToString("F2");
        }
        finally
        {
            _isLoadingTariff = false;
        }
        await ReloadEnergyHistoryAsync();
    }

    [RelayCommand]
    private async Task SaveTariffAsync()
    {
        if (!double.TryParse(TariffRateInput, out double rate) || rate < 0 || rate > 10000)
        {
            TariffStatusNote = "Enter a valid non-negative tariff rate per kWh.";
            return;
        }

        var s = _settingsService.Current;
        s.ElectricityCurrencyCode = SelectedCurrency.Code;
        s.ElectricityCurrencySymbol = SelectedCurrency.Symbol;
        s.ElectricityTariffPerKwh = Math.Round(rate, 4);
        await _settingsService.SaveAsync(s);
        TariffStatusNote = $"Saved tariff: {s.ElectricityCurrencySymbol}{s.ElectricityTariffPerKwh:F2} {s.ElectricityCurrencyCode}/kWh.";
        await ReloadEnergyHistoryAsync();
    }

    [RelayCommand]
    private void ResetPowerStats() => _coordinator.ResetStatistics();

    private async Task ReloadEnergyHistoryAsync()
    {
        if (_isReloadingEnergyHistory) return;
        _isReloadingEnergyHistory = true;
        try
        {
            var s = _settingsService.Current;
            var history = await _historyRepo.GetDailyEnergyHistoryAsync(30);
            _lastEnergyHistoryLoadUtc = DateTime.UtcNow;

            var rows = new List<DailyEnergyRow>(history.Count);
            var energyBars = new List<BarChartItem>();
            double maxWh = Math.Max(1.0, history.Select(h => h.PrimaryWh).DefaultIfEmpty(0).Max());
            double total30dKwh = 0;
            foreach (var d in history)
            {
                total30dKwh += d.PrimaryKwh;
                double cost = d.PrimaryKwh * Math.Max(0, s.ElectricityTariffPerKwh);
                rows.Add(new DailyEnergyRow(
                    d.DateLocal,
                    $"{d.PrimaryWh:F2} Wh",
                    $"{d.PrimaryKwh:F4} kWh",
                    $"{s.ElectricityCurrencySymbol}{cost:F2} {s.ElectricityCurrencyCode}",
                    $"Avg {d.AverageWatts:F1} W · Peak {d.PeakWatts:F1} W",
                    d.ProvenanceLabel));

                if (d.PrimaryWh > 0 && energyBars.Count < 10)
                {
                    energyBars.Add(new BarChartItem(
                        d.DateLocal,
                        d.PrimaryWh,
                        maxWh,
                        $"{d.PrimaryWh:F1} Wh",
                        d.ProvenanceLabel.Contains("Est", StringComparison.OrdinalIgnoreCase)
                            ? Color.FromRgb(245, 158, 11)
                            : Color.FromRgb(20, 184, 166)));
                }
            }
            SyncCollection(DailyEnergyHistory, rows);
            DailyEnergyBars = energyBars;

            double total30dCost = total30dKwh * Math.Max(0, s.ElectricityTariffPerKwh);
            MonthlyHistorySummary = $"Recorded 30-Day Energy: {total30dKwh:F3} kWh · Est. Cost: {s.ElectricityCurrencySymbol}{total30dCost:F2} {s.ElectricityCurrencyCode} (@ {s.ElectricityCurrencySymbol}{s.ElectricityTariffPerKwh:F2}/kWh)";
        }
        catch { }
        finally
        {
            _isReloadingEnergyHistory = false;
        }
    }

    protected override void OnSnapshotUpdated(HardwareSnapshot snapshot, LiveTelemetryRingBuffer buffer, AppSettings settings)
    {
        var p = snapshot.Power;
        MeasuredSumDisplay = FormatVal(p.MeasuredComponentSumWatts, "W");
        MeasuredStatsDisplay = p.MeasuredPowerStats?.FormatTriple("W") ?? "Min/Avg/Max: N/A";
        MeasuredSummaryNote = p.MeasuredComponentSummary;

        EstimatedSystemDisplay = FormatVal(p.EstimatedSystemWatts, "W");
        EstimatedStatsDisplay = p.EstimatedPowerStats?.FormatTriple("W") ?? "Min/Avg/Max: N/A";
        EstimatedProvenance = p.EstimatedSystemWatts.HasValue ? DataProvenance.Estimated : DataProvenance.Unavailable;
        EstimatedBadgeText = p.EstimatedSystemWatts.HasValue
            ? "ESTIMATED"
            : (p.IsEstimateIncomplete ? "INCOMPLETE" : "UNAVAILABLE");

        WallPowerDisplay = FormatVal(p.WallPowerWatts, "W");
        WallPowerProvenance = p.WallPowerProvenance;
        WallPowerBadge = p.WallPowerProvenance == DataProvenance.Measured ? "WALL MEASURED" : "UNAVAILABLE";
        WallPowerNote = p.WallPowerNote;

        CpuPowerDisplay = FormatVal(p.CpuPackageWatts, "W");
        GpuPowerDisplay = FormatVal(p.GpuTotalWatts, "W");
        DramPowerDisplay = FormatVal(p.DramWatts, "W");
        BoardStoragePowerDisplay = p.MotherboardWatts.HasValue || p.StorageWatts.HasValue
            ? $"Board {FormatVal(p.MotherboardWatts, "W")} · Storage {FormatVal(p.StorageWatts, "W")}"
            : "N/A (Not exposed)";
        PowerPlanDisplay = $"{p.ActivePowerPlan ?? "N/A"} · {(p.IsOnAcPower == true ? "AC Power" : p.IsOnAcPower == false ? "On Battery" : "Unknown Source")}";
        MethodologyNote = p.EstimationMethodology;

        // Session Energy & Tariff Cost
        SessionEnergyWhDisplay = $"{p.ActiveSessionWh:F3} Wh";
        SessionEnergyKwhDisplay = $"{p.ActiveSessionWh / 1000.0:F5} kWh";
        SessionEnergyProvenance = p.SessionEnergyProvenance;
        SessionEnergyProvenanceText = p.WallPowerWatts.HasValue
            ? "WALL MEASURED"
            : (p.EstimatedSystemWatts.HasValue
                ? "ESTIMATED SYSTEM"
                : (p.MeasuredComponentSumWatts.HasValue ? "COMPONENT ONLY" : "UNAVAILABLE"));
        SessionDurationDisplay = $"{(int)p.SessionEnergyDuration.TotalHours:D2}:{p.SessionEnergyDuration.Minutes:D2}:{p.SessionEnergyDuration.Seconds:D2}";
        IdleVsLoadDisplay = $"Idle Baseline: {FormatVal(p.IdlePowerBaselineWatts, "W")} · Load Avg: {FormatVal(p.LoadPowerAverageWatts, "W")}";

        SessionCostDisplay = p.EstimatedSessionCost.HasValue
            ? $"{p.CurrencySymbol}{p.EstimatedSessionCost.Value:F4} {p.CurrencyCode}"
            : "N/A";
        ProjectedCostDisplay = p.EstimatedDailyCost.HasValue && p.EstimatedMonthlyCost.HasValue
            ? $"Projected 24h: {p.CurrencySymbol}{p.EstimatedDailyCost.Value:F2} · 30d: {p.CurrencySymbol}{p.EstimatedMonthlyCost.Value:F2} {p.CurrencyCode}"
            : "Projected cost: N/A";

        if ((DateTime.UtcNow - _lastEnergyHistoryLoadUtc).TotalSeconds >= 20)
            _ = ReloadEnergyHistoryAsync();

        Timestamps = buffer.Timestamps;
        var powerSeries = new List<ChartSeries>();
        if (buffer.MeasuredPowerWatts.Any(v => v.HasValue))
            powerSeries.Add(new ChartSeries("Measured Components", Color.FromRgb(20, 184, 166), buffer.MeasuredPowerWatts, " W"));
        if (buffer.EstimatedPowerWatts.Any(v => v.HasValue))
            powerSeries.Add(new ChartSeries("Estimated System", Color.FromRgb(245, 158, 11), buffer.EstimatedPowerWatts, " W"));
        if (buffer.CpuPowerWatts.Any(v => v.HasValue))
            powerSeries.Add(new ChartSeries("CPU Package", Color.FromRgb(56, 189, 248), buffer.CpuPowerWatts, " W"));
        if (buffer.GpuPowerWatts.Any(v => v.HasValue))
            powerSeries.Add(new ChartSeries("GPU Board", Color.FromRgb(34, 197, 94), buffer.GpuPowerWatts, " W"));
        if (buffer.BatteryPowerWatts.Any(v => v.HasValue))
            powerSeries.Add(new ChartSeries("Battery", Color.FromRgb(129, 140, 248), buffer.BatteryPowerWatts, " W"));
        if (powerSeries.Count == 0 && buffer.PowerWatts.Any(v => v.HasValue))
        {
            powerSeries.Add(new ChartSeries(
                p.SystemTotalProvenance == DataProvenance.Estimated ? "Power (Estimated)" : "Power (Measured)",
                p.SystemTotalProvenance == DataProvenance.Estimated ? Color.FromRgb(245, 158, 11) : Color.FromRgb(20, 184, 166),
                buffer.PowerWatts, " W"));
        }
        PowerSeries = powerSeries;

        var railRows = new List<PowerRailRow>(p.Rails.Count);
        foreach (var rail in p.Rails)
        {
            railRows.Add(new PowerRailRow(
                rail.Component,
                rail.SensorName,
                FormatVal(rail.Watts, "W"),
                rail.Provenance,
                rail.Provenance.ToString().ToUpperInvariant(),
                rail.IsSubRail ? "Sub-rail (excluded from sum)" : "Primary",
                rail.Source));
        }
        SyncCollection(Rails, railRows);
    }
}

public sealed record TempSensorRow(string Hardware, string Role, string Sensor, string Current, string Min, string Avg, string Max, string Source, string Reliability, HealthState State);
public sealed record FanSensorRow(string Hardware, string Role, string Sensor, string RpmDisplay, string MinMaxDisplay, string DutyDisplay, double DutyNumeric, string Source);
public sealed record VoltageSensorRow(string Hardware, string Role, string Sensor, string CurrentV, string MinV, string AvgV, string MaxV, string Source, string Reliability, HealthState State);

public sealed partial class ThermalFanViewModel : ModuleViewModelBase
{
    private IReadOnlyList<TemperatureSensorReading> _allTemps = [];
    private IReadOnlyList<FanSensorReading> _allFans = [];
    private IReadOnlyList<VoltageSensorReading> _allVolts = [];

    public override string ModuleKey => "thermal";
    public override string Title => "Motherboard & Cooling";
    public override string Subtitle => "Read-only SuperIO thermals, fan tachometers, +12V/+5V/+3.3V rails, and live thermal/RPM trends";

    [ObservableProperty] private string _maxTempDisplay = "N/A";
    [ObservableProperty] private string _avgCpuGpuTempDisplay = "N/A";
    [ObservableProperty] private string _activeFansDisplay = "0";
    [ObservableProperty] private string _thermalSummary = "Collecting thermal telemetry...";

    // Motherboard / SuperIO KPIs
    [ObservableProperty] private string _boardSummary = "Motherboard · Read-Only Sensor Monitor";
    [ObservableProperty] private string _superIoChipDisplay = "Not Detected (Requires Admin + PawnIO)";
    [ObservableProperty] private string _motherboardTempDisplay = "N/A";
    [ObservableProperty] private string _vrmTempDisplay = "N/A";
    [ObservableProperty] private string _chipsetTempDisplay = "N/A";
    [ObservableProperty] private string _cpuFanRpmDisplay = "N/A";
    [ObservableProperty] private string _cpuOptAioDisplay = "OPT: N/A · Pump: N/A";
    [ObservableProperty] private string _rail12VDisplay = "N/A";
    [ObservableProperty] private string _rail5VDisplay = "N/A";
    [ObservableProperty] private string _rail33VDisplay = "N/A";

    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _copyFeedback = string.Empty;
    [ObservableProperty] private bool _hasTemperatures;
    [ObservableProperty] private bool _hasFans;
    [ObservableProperty] private bool _hasVoltages;
    [ObservableProperty] private bool _hasSuperIoDiagnostic;
    [ObservableProperty] private SensorAvailabilityReason _superIoStatus = SensorAvailabilityReason.Available;
    [ObservableProperty] private string _superIoStatusLabel = "Available";
    [ObservableProperty] private string _superIoReasonDetail = string.Empty;
    [ObservableProperty] private string _superIoSolution = string.Empty;
    [ObservableProperty] private IReadOnlyList<ChartSeries> _thermalTrendSeries = [];
    [ObservableProperty] private IReadOnlyList<ChartSeries> _fanRpmTrendSeries = [];
    [ObservableProperty] private IReadOnlyList<DateTime> _timestamps = [];
    [ObservableProperty] private double _thermalYMin = 20;
    [ObservableProperty] private double _thermalYMax = 100;
    [ObservableProperty] private string _thermalUnitSuffix = "°C";

    public ObservableCollection<TempSensorRow> Temperatures { get; } = [];
    public ObservableCollection<FanSensorRow> Fans { get; } = [];
    public ObservableCollection<VoltageSensorRow> Voltages { get; } = [];

    public ThermalFanViewModel(UiStateService? uiState = null)
    {
        AttachUiState(uiState, defaultTab: 0);
    }

    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    [RelayCommand]
    private void CopyActiveTable()
    {
        string tsv = SelectedTabIndex switch
        {
            1 => UiStateService.BuildTsv(Fans,
                ("Hardware", f => f.Hardware), ("Role", f => f.Role), ("Fan", f => f.Sensor),
                ("Speed", f => f.RpmDisplay), ("Min/Max RPM", f => f.MinMaxDisplay), ("Duty", f => f.DutyDisplay), ("Source", f => f.Source)),
            2 => UiStateService.BuildTsv(Voltages,
                ("Hardware", v => v.Hardware), ("Role", v => v.Role), ("Sensor", v => v.Sensor),
                ("Current", v => v.CurrentV), ("Min", v => v.MinV), ("Avg", v => v.AvgV), ("Max", v => v.MaxV), ("State", v => v.State.ToString())),
            _ => UiStateService.BuildTsv(Temperatures,
                ("Hardware", t => t.Hardware), ("Role", t => t.Role), ("Sensor", t => t.Sensor),
                ("Current", t => t.Current), ("Min", t => t.Min), ("Avg", t => t.Avg), ("Max", t => t.Max), ("Source", t => t.Source))
        };
        if (UiStateService.TryCopyText(tsv))
            CopyFeedback = "Copied active sensor table to clipboard (TSV).";
    }

    protected override void OnSnapshotUpdated(HardwareSnapshot snapshot, LiveTelemetryRingBuffer buffer, AppSettings settings)
    {
        var tf = snapshot.ThermalsAndFans;
        var mb = snapshot.Motherboard;

        MaxTempDisplay = FormatTemp(tf.MaxSystemTemperatureC);
        AvgCpuGpuTempDisplay = FormatTemp(tf.AverageCpuGpuTemperatureC);
        ActiveFansDisplay = $"{tf.ActiveFanCount} / {tf.Fans.Count}";
        ThermalSummary = tf.ThermalStatusSummary;

        BoardSummary = $"{mb.BoardName} · Source: {mb.DataSource} (Read-Only)";
        SuperIoChipDisplay = !string.IsNullOrWhiteSpace(mb.SuperIoChipName)
            ? $"{mb.SuperIoChipName} ({mb.Temperatures.Count}T / {mb.Fans.Count}F / {mb.Voltages.Count}V)"
            : (mb.IsSuperIoDetected ? "SuperIO Active" : "Not Exposed (Standard Mode or Unsupported EC)");

        MotherboardTempDisplay = FormatTemp(mb.MotherboardTempC);
        VrmTempDisplay = FormatTemp(mb.VrmTempC);
        ChipsetTempDisplay = FormatTemp(mb.ChipsetTempC);
        CpuFanRpmDisplay = FormatVal(mb.CpuFanRpm, "RPM", "F0");
        CpuOptAioDisplay = $"OPT: {FormatVal(mb.CpuOptFanRpm, "RPM", "F0")} · Pump: {FormatVal(mb.AioPumpRpm, "RPM", "F0")}";
        Rail12VDisplay = FormatVal(mb.Rail12V, "V", "F3");
        Rail5VDisplay = FormatVal(mb.Rail5V, "V", "F3");
        Rail33VDisplay = FormatVal(mb.Rail33V, "V", "F3");

        var superIoDiag = snapshot.SensorDiagnostics.FirstOrDefault(d => d.Domain == "Motherboard");
        if (superIoDiag is not null && superIoDiag.IsUnavailable)
        {
            HasSuperIoDiagnostic = true;
            SuperIoStatus = superIoDiag.Status;
            SuperIoStatusLabel = superIoDiag.StatusLabel;
            SuperIoReasonDetail = superIoDiag.ReasonDetail;
            SuperIoSolution = superIoDiag.ActionableSolution;
        }
        else
        {
            HasSuperIoDiagnostic = false;
        }

        _allTemps = tf.Temperatures;
        _allFans = tf.Fans;
        _allVolts = mb.Voltages;
        ApplyFilter();

        Timestamps = buffer.Timestamps;
        bool isF = settings.TemperatureUnit == TemperatureUnit.Fahrenheit;
        ThermalYMin = isF ? 68 : 20;
        ThermalYMax = isF ? 212 : 100;
        ThermalUnitSuffix = isF ? "°F" : "°C";

        IReadOnlyList<double?> Conv(IReadOnlyList<double?> src) =>
            isF ? src.Select(c => c.HasValue ? (c.Value * 9.0 / 5.0 + 32.0) : (double?)null).ToList() : src;

        var thermalSeries = new List<ChartSeries>();
        if (buffer.PeakSystemTempC.Any(v => v.HasValue))
            thermalSeries.Add(new ChartSeries("Peak System", Color.FromRgb(239, 68, 68), Conv(buffer.PeakSystemTempC), ThermalUnitSuffix));
        if (buffer.CpuTemp.Any(v => v.HasValue))
            thermalSeries.Add(new ChartSeries("CPU Package", Color.FromRgb(245, 158, 11), Conv(buffer.CpuTemp), ThermalUnitSuffix));
        if (buffer.GpuTemp.Any(v => v.HasValue))
            thermalSeries.Add(new ChartSeries("GPU Core", Color.FromRgb(56, 189, 248), Conv(buffer.GpuTemp), ThermalUnitSuffix));
        ThermalTrendSeries = thermalSeries;

        FanRpmTrendSeries = buffer.PrimaryFanRpm.Any(v => v.HasValue)
            ? [new ChartSeries("Primary Fan", Color.FromRgb(20, 184, 166), buffer.PrimaryFanRpm, " RPM")]
            : [];
    }

    private void ApplyFilter()
    {
        var q = SearchQuery?.Trim() ?? string.Empty;
        bool Match(params string?[] fields) =>
            string.IsNullOrEmpty(q) || fields.Any(f => !string.IsNullOrEmpty(f) && f.Contains(q, StringComparison.OrdinalIgnoreCase));

        var tempRows = new List<TempSensorRow>(_allTemps.Count);
        foreach (var t in _allTemps)
        {
            if (!Match(t.HardwareName, t.Category, t.Role, t.SensorName, t.Source)) continue;
            tempRows.Add(new TempSensorRow(
                t.HardwareName, t.Role, t.SensorName,
                FormatTemp(t.CurrentC), FormatTemp(t.MinC), FormatTemp(t.AvgC), FormatTemp(t.MaxC),
                t.Source, t.Reliability, t.State));
        }
        SyncCollection(Temperatures, tempRows);
        HasTemperatures = Temperatures.Count > 0;

        var fanRows = new List<FanSensorRow>(_allFans.Count);
        foreach (var f in _allFans)
        {
            if (!Match(f.HardwareName, f.Role, f.SensorName, f.Source)) continue;
            string rpmText = f.Rpm is 0 && f.ControlPercent is 0
                ? "0 RPM (0dB Idle)"
                : FormatVal(f.Rpm, "RPM", "F0");
            string mm = f.MinRpm.HasValue && f.MaxRpm.HasValue ? $"{f.MinRpm:F0} / {f.MaxRpm:F0}" : "N/A";
            fanRows.Add(new FanSensorRow(
                f.HardwareName, f.Role, f.SensorName, rpmText, mm,
                FormatVal(f.ControlPercent, "%", "F0"), f.ControlPercent ?? 0, f.Source));
        }
        SyncCollection(Fans, fanRows);
        HasFans = Fans.Count > 0;

        var voltRows = new List<VoltageSensorRow>(_allVolts.Count);
        foreach (var v in _allVolts)
        {
            if (!Match(v.HardwareName, v.Role, v.SensorName, v.Source)) continue;
            voltRows.Add(new VoltageSensorRow(
                v.HardwareName, v.Role, v.SensorName,
                FormatVal(v.CurrentV, "V", "F3"), FormatVal(v.MinV, "V", "F3"),
                FormatVal(v.AvgV, "V", "F3"), FormatVal(v.MaxV, "V", "F3"),
                v.Source, v.Reliability, v.State));
        }
        SyncCollection(Voltages, voltRows);
        HasVoltages = Voltages.Count > 0;
    }
}

public sealed partial class BatteryViewModel : ModuleViewModelBase
{
    public override string ModuleKey => "battery";
    public override string Title => "Battery Health";
    public override string Subtitle => "ACPI battery capacity degradation, wear level, charge/discharge wattage, and cycle tracking";

    [ObservableProperty] private bool _hasBattery;
    [ObservableProperty] private bool _isDetailsExpanded;
    [ObservableProperty] private string _batteryName = "Checking battery...";
    [ObservableProperty] private string _manufacturerAndChem = "N/A";
    [ObservableProperty] private string _statusText = "N/A";
    [ObservableProperty] private double? _chargeNumeric;
    [ObservableProperty] private double _chargeBarValue;
    [ObservableProperty] private double? _healthNumeric;
    [ObservableProperty] private double _healthBarValue;
    [ObservableProperty] private string _chargeDisplay = "N/A";
    [ObservableProperty] private string _healthDisplay = "N/A";
    [ObservableProperty] private string _wearDisplay = "N/A";
    [ObservableProperty] private string _designCapacityDisplay = "N/A";
    [ObservableProperty] private string _fullCapacityDisplay = "N/A";
    [ObservableProperty] private string _remainingCapacityDisplay = "N/A";
    [ObservableProperty] private string _voltageDisplay = "N/A";
    [ObservableProperty] private string _rateDisplay = "N/A";
    [ObservableProperty] private string _runtimeDisplay = "N/A";
    [ObservableProperty] private string _cycleCountDisplay = "N/A";
    [ObservableProperty] private string _temperatureDisplay = "N/A";
    [ObservableProperty] private HealthState _batteryState = HealthState.Unknown;
    [ObservableProperty] private string? _notes;

    public ObservableCollection<KeyValueRow> BatterySpecRows { get; } = [];

    public BatteryViewModel(UiStateService? uiState = null)
    {
        AttachUiState(uiState, defaultTab: 0);
        _isDetailsExpanded = GetSavedSectionExpanded("battery.details", defaultExpanded: false);
    }

    partial void OnIsDetailsExpandedChanged(bool value) => SaveSectionExpanded("battery.details", value);

    protected override void OnSnapshotUpdated(HardwareSnapshot snapshot, LiveTelemetryRingBuffer buffer, AppSettings settings)
    {
        var b = snapshot.Battery;
        HasBattery = b.HasBattery;
        BatteryName = b.Name;
        ManufacturerAndChem = $"{b.Manufacturer} · {b.Chemistry}";
        StatusText = b.StatusText;
        ChargeNumeric = b.ChargePercent;
        ChargeBarValue = Math.Clamp(b.ChargePercent ?? 0, 0, 100);
        HealthNumeric = b.HealthPercent;
        HealthBarValue = Math.Clamp(b.HealthPercent ?? 0, 0, 100);
        ChargeDisplay = FormatVal(b.ChargePercent, "%", "F0");
        HealthDisplay = FormatVal(b.HealthPercent, "%");
        WearDisplay = FormatVal(b.WearLevelPercent, "%");
        DesignCapacityDisplay = FormatVal(b.DesignCapacityMwh, "mWh", "F0");
        FullCapacityDisplay = FormatVal(b.FullChargeCapacityMwh, "mWh", "F0");
        RemainingCapacityDisplay = FormatVal(b.RemainingCapacityMwh, "mWh", "F0");
        VoltageDisplay = FormatVal(b.VoltageV, "V", "F2");
        RateDisplay = b.ChargeRateWatts is > 0
            ? $"+{b.ChargeRateWatts:F1} W (Charging)"
            : b.DischargeRateWatts is > 0
                ? $"-{b.DischargeRateWatts:F1} W (Discharging)"
                : "N/A";
        RuntimeDisplay = b.EstimatedRuntimeRemaining.HasValue
            ? $"{(int)b.EstimatedRuntimeRemaining.Value.TotalHours}h {b.EstimatedRuntimeRemaining.Value.Minutes:D2}m"
            : "N/A";
        CycleCountDisplay = b.CycleCount.HasValue ? $"{b.CycleCount:N0} cycles" : "N/A";
        TemperatureDisplay = FormatTemp(b.TemperatureC);
        BatteryState = b.HealthState;
        Notes = b.Notes;

        SyncCollection(BatterySpecRows,
        [
            new("Manufacturer & Chemistry", ManufacturerAndChem, "ACPI Smart Battery"),
            new("Design Capacity", DesignCapacityDisplay, "Factory rated capacity"),
            new("Full Charge Capacity", FullCapacityDisplay, $"Health: {HealthDisplay} · Wear: {WearDisplay}"),
            new("Remaining Charge", RemainingCapacityDisplay, $"Charge Level: {ChargeDisplay}"),
            new("Terminal Voltage", VoltageDisplay, $"Charge / Discharge Rate: {RateDisplay}"),
            new("Cycle Count", CycleCountDisplay, $"Battery Temperature: {TemperatureDisplay}")
        ]);
    }
}
