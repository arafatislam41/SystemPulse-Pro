using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemPulsePro.App.Controls;
using SystemPulsePro.App.Services;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.App.ViewModels;

public sealed partial class DashboardViewModel : ModuleViewModelBase
{
    private readonly LocalizationService _localization;
    private readonly TelemetryCoordinator? _coordinator;

    /// <summary>Single source of truth for current Hardware Access Mode and permission status.</summary>
    public AdvancedHardwareAccessViewModel AccessStatus { get; }

    /// <summary>Navigation delegate wired by MainWindowViewModel for compact Dashboard Quick Actions.</summary>
    public Func<string, Task>? NavigateToModuleAsync { get; set; }

    public override string ModuleKey => "dashboard";
    public override string Title => _localization.Get("Dashboard.Title");
    public override string Subtitle => _localization.Get("Dashboard.Subtitle");

    public DashboardViewModel(
        LocalizationService localization,
        AdvancedHardwareAccessViewModel accessStatus,
        TelemetryCoordinator? coordinator = null)
    {
        _localization = localization;
        AccessStatus = accessStatus;
        _coordinator = coordinator;
        _localization.LanguageChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Subtitle));
        };
    }

    [ObservableProperty] private string _earlyWarningSummaryText = "Early Warning: No active hardware degradation signals detected.";
    [ObservableProperty] private bool _hasEarlyWarnings;

    // v1.4.0 Compact Dashboard Driver Health Card
    private DriverManagerViewModel? _driverManager;
    private Func<int, Task>? _openDriverManagerTabAsync;
    [ObservableProperty] private DriverHealthSummary _driverHealth = new();
    [ObservableProperty] private string _driverLastScanDisplay = "Not scanned";

    public void AttachDriverManager(DriverManagerViewModel driverManager, Func<int, Task> openTabAsync)
    {
        _driverManager = driverManager;
        _openDriverManagerTabAsync = openTabAsync;
        _driverManager.DriverHealthUpdated += summary =>
        {
            DriverHealth = summary;
            DriverLastScanDisplay = summary.LastSuccessfulScanUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "Not scanned";
        };
    }

    [RelayCommand] private Task OpenDriverManagerOverviewAsync() => _openDriverManagerTabAsync?.Invoke(0) ?? Task.CompletedTask;
    [RelayCommand] private Task OpenDriverUpdatesAsync() => _openDriverManagerTabAsync?.Invoke(1) ?? Task.CompletedTask;
    [RelayCommand] private Task OpenDriverMissingAsync() => _openDriverManagerTabAsync?.Invoke(2) ?? Task.CompletedTask;
    [RelayCommand] private Task OpenDriverProblemsAsync() => _openDriverManagerTabAsync?.Invoke(3) ?? Task.CompletedTask;
    [RelayCommand] private Task OpenDriverInstalledAsync() => _openDriverManagerTabAsync?.Invoke(4) ?? Task.CompletedTask;
    [RelayCommand] private async Task CheckDriverUpdatesFromDashboardAsync()
    {
        if (_driverManager is not null)
            await _driverManager.ScanDriversAsync();
    }

    [RelayCommand] private Task OpenPcInspectionAsync() => NavigateToModuleAsync?.Invoke("pc-inspection") ?? Task.CompletedTask;
    [RelayCommand] private Task OpenStorageHistoryAsync() => NavigateToModuleAsync?.Invoke("storage-history") ?? Task.CompletedTask;
    [RelayCommand] private Task OpenCrashAnalyzerAsync() => NavigateToModuleAsync?.Invoke("crash-analyzer") ?? Task.CompletedTask;
    [RelayCommand] private Task OpenExportReportsAsync() => NavigateToModuleAsync?.Invoke("export") ?? Task.CompletedTask;

    [ObservableProperty] private double? _healthScore;
    [ObservableProperty] private bool _hasHealthScore;
    [ObservableProperty] private string _healthScoreBadgeText = "N/A";
    [ObservableProperty] private HealthState _overallHealthState = HealthState.Unknown;
    [ObservableProperty] private string _healthHeadline = "Collecting live hardware telemetry...";
    [ObservableProperty] private double _thermalYMin = 20;
    [ObservableProperty] private double _thermalYMax = 105;
    [ObservableProperty] private string _thermalUnitSuffix = "°C";
    [ObservableProperty] private int _warningCount;
    [ObservableProperty] private string _warningCountText = "0 warnings";

    // CPU KPI
    [ObservableProperty] private string _cpuName = "Detecting processor...";
    [ObservableProperty] private string _cpuLoadDisplay = "N/A";
    [ObservableProperty] private string _cpuTempDisplay = "N/A";
    [ObservableProperty] private string _cpuPowerDisplay = "N/A";
    [ObservableProperty] private HealthState _cpuState = HealthState.Unknown;
    [ObservableProperty] private IReadOnlyList<double?> _cpuSparkline = [];

    // GPU KPI
    [ObservableProperty] private string _gpuName = "Detecting GPU...";
    [ObservableProperty] private string _gpuLoadDisplay = "N/A";
    [ObservableProperty] private string _gpuTempDisplay = "N/A";
    [ObservableProperty] private string _gpuVramDisplay = "N/A";
    [ObservableProperty] private HealthState _gpuState = HealthState.Unknown;
    [ObservableProperty] private IReadOnlyList<double?> _gpuSparkline = [];

    // RAM KPI
    [ObservableProperty] private string _ramUsageDisplay = "N/A";
    [ObservableProperty] private string _ramDetailDisplay = "N/A";
    [ObservableProperty] private HealthState _ramState = HealthState.Unknown;
    [ObservableProperty] private IReadOnlyList<double?> _ramSparkline = [];

    // Storage KPI
    [ObservableProperty] private string _storageSummaryDisplay = "N/A";
    [ObservableProperty] private string _storageTempDisplay = "N/A";
    [ObservableProperty] private HealthState _storageState = HealthState.Unknown;

    // Power KPI
    [ObservableProperty] private string _powerDisplay = "N/A";
    [ObservableProperty] private DataProvenance _powerProvenance = DataProvenance.Unavailable;
    [ObservableProperty] private string _powerProvenanceLabel = "UNAVAILABLE";
    [ObservableProperty] private string _powerSubtext = "Waiting for telemetry...";
    [ObservableProperty] private string _powerSessionEnergyDisplay = "Session: 0.00 Wh";
    [ObservableProperty] private IReadOnlyList<double?> _powerSparkline = [];

    // Access Mode
    [ObservableProperty] private HardwareAccessMode _activeAccessMode = HardwareAccessMode.Standard;
    [ObservableProperty] private string _accessModeLabel = "STANDARD MODE";

    // Thermal & Battery KPIs
    [ObservableProperty] private string _maxTempDisplay = "N/A";
    [ObservableProperty] private string _fanCountDisplay = "N/A";
    [ObservableProperty] private HealthState _thermalState = HealthState.Unknown;
    [ObservableProperty] private string _batterySummaryDisplay = "N/A";
    [ObservableProperty] private string _batterySubtext = "Checking power source...";
    [ObservableProperty] private HealthState _batteryState = HealthState.Unknown;

    // Live Multi-Metric Chart + Adjustable Time Range
    public IReadOnlyList<string> LiveWindowOptions { get; } = ["30 samples", "60 samples", "90 samples"];
    [ObservableProperty] private string _selectedLiveWindowOption = "90 samples";
    [ObservableProperty] private int _liveChartMaxVisibleSamples = 90;
    [ObservableProperty] private IReadOnlyList<ChartSeries> _utilizationSeries = [];
    [ObservableProperty] private IReadOnlyList<ChartSeries> _thermalSeries = [];
    [ObservableProperty] private IReadOnlyList<DateTime> _chartTimestamps = [];

    partial void OnSelectedLiveWindowOptionChanged(string value)
    {
        LiveChartMaxVisibleSamples = value switch
        {
            "30 samples" => 30,
            "60 samples" => 60,
            _ => 90
        };
    }

    // Diagnostics & System status
    [ObservableProperty] private string _uptimeDisplay = "0d 00:00:00";
    [ObservableProperty] private string _backendStatus = "Initializing...";
    [ObservableProperty] private int _activeSensorCount;
    [ObservableProperty] private bool _hasDiagnostics;
    [ObservableProperty] private bool _hasMissingSensorHints;
    [ObservableProperty] private bool _hasUnavailableSensorNotices;

    // Computer Age & Usage History
    [ObservableProperty] private string _estimatedAgeDisplay = "N/A";
    [ObservableProperty] private AgeConfidenceLevel _ageConfidence = AgeConfidenceLevel.Unavailable;
    [ObservableProperty] private string _ageConfidenceLabel = "UNAVAILABLE";
    [ObservableProperty] private string _ageEvidenceSummary = "Collecting hardware and OS timeline artifacts...";
    [ObservableProperty] private string _ageCaveatDisclaimer = string.Empty;
    [ObservableProperty] private string _firmwareBootModeDisplay = "Unknown";
    [ObservableProperty] private string _biosReleaseDateDisplay = "N/A";
    [ObservableProperty] private string _windowsInstallDateDisplay = "N/A";
    [ObservableProperty] private string _lastBootTimeDisplay = "N/A";
    [ObservableProperty] private string _bootHistorySummary = "N/A";

    public ObservableCollection<HealthDiagnosticItem> Diagnostics { get; } = [];
    public ObservableCollection<string> MissingSensorHints { get; } = [];
    public ObservableCollection<SensorDiagnosticEntry> UnavailableSensorNotices { get; } = [];
    public ObservableCollection<StorageDriveInfo> DriveOverview { get; } = [];

    protected override void OnSnapshotUpdated(HardwareSnapshot s, LiveTelemetryRingBuffer buffer, AppSettings settings)
    {
        HealthScore = s.Health.OverallScore;
        HasHealthScore = s.Health.OverallScore.HasValue;
        HealthScoreBadgeText = s.Health.OverallScore.HasValue ? $"{s.Health.OverallScore.Value}/100" : "N/A";
        OverallHealthState = s.Health.OverallState;
        HealthHeadline = s.Health.Headline;
        WarningCount = s.Health.Diagnostics.Count;
        WarningCountText = s.Health.Diagnostics.Count == 0
            ? "No warnings"
            : $"{s.Health.Diagnostics.Count} warning(s)";

        // CPU
        CpuName = s.Cpu.Name;
        CpuLoadDisplay = FormatVal(s.Cpu.TotalLoadPercent, "%");
        CpuTempDisplay = FormatTemp(s.Cpu.PackageTemperatureC);
        CpuPowerDisplay = s.Cpu.PackagePowerWatts.HasValue ? $"{s.Cpu.PackagePowerWatts:F1} W" : "N/A";
        CpuState = s.Health.CpuState;
        CpuSparkline = buffer.CpuLoad;

        // GPU
        var primaryGpu = s.Gpus.FirstOrDefault();
        if (primaryGpu is not null)
        {
            GpuName = primaryGpu.Name;
            GpuLoadDisplay = FormatVal(primaryGpu.CoreLoadPercent, "%");
            GpuTempDisplay = FormatTemp(primaryGpu.TemperatureC);
            GpuVramDisplay = primaryGpu.VramUsedMb.HasValue && primaryGpu.VramTotalMb.HasValue
                ? $"{primaryGpu.VramUsedMb / 1024.0:F1} / {primaryGpu.VramTotalMb / 1024.0:F1} GiB"
                : (primaryGpu.VramTotalMb.HasValue ? $"{primaryGpu.VramTotalMb / 1024.0:F1} GiB VRAM" : "N/A");
        }
        else
        {
            GpuName = "No GPU telemetry";
            GpuLoadDisplay = "N/A";
            GpuTempDisplay = "N/A";
            GpuVramDisplay = "N/A";
        }
        GpuState = s.Health.GpuState;
        GpuSparkline = buffer.GpuLoad;

        // RAM (Win32 GlobalMemoryStatusEx divided by 1024^3 -> exact IEC GiB)
        RamUsageDisplay = s.Ram.TotalPhysicalGb > 0 ? $"{s.Ram.UsagePercent:F1} %" : "N/A";
        RamDetailDisplay = s.Ram.TotalPhysicalGb > 0
            ? $"{s.Ram.UsedPhysicalGb:F1} / {s.Ram.TotalPhysicalGb:F1} GiB used"
            : "N/A";
        RamState = s.Health.MemoryState;
        RamSparkline = buffer.RamUsage;

        // Storage
        int ssdCount = s.StorageDrives.Count(d => d.MediaKind is StorageMediaKind.NvmeSsd or StorageMediaKind.SataSsd);
        int hddCount = s.StorageDrives.Count(d => d.MediaKind == StorageMediaKind.Hdd);
        StorageSummaryDisplay = s.StorageDrives.Count > 0
            ? $"{s.StorageDrives.Count} Drive(s) · {ssdCount} SSD / {hddCount} HDD"
            : "No drives detected";
        var maxDiskTemp = s.StorageDrives.Where(d => d.TemperatureC.HasValue).Select(d => d.TemperatureC!.Value).DefaultIfEmpty().Max();
        StorageTempDisplay = s.StorageDrives.Any(d => d.TemperatureC.HasValue) ? $"Peak: {FormatTemp(maxDiskTemp)}" : "Temp: N/A";
        StorageState = s.Health.StorageState;

        // Power (strict separation of Wall/PSU vs Measured Components vs Estimated System)
        var watts = s.Power.WallPowerWatts ?? s.Power.EstimatedSystemWatts ?? s.Power.MeasuredComponentSumWatts;
        PowerDisplay = FormatVal(watts, "W");
        PowerProvenance = s.Power.WallPowerWatts.HasValue
            ? DataProvenance.Measured
            : s.Power.EstimatedSystemWatts.HasValue
                ? DataProvenance.Estimated
                : s.Power.MeasuredComponentSumWatts.HasValue
                    ? DataProvenance.Measured
                    : DataProvenance.Unavailable;
        PowerProvenanceLabel = s.Power.WallPowerWatts.HasValue
            ? "WALL"
            : s.Power.EstimatedSystemWatts.HasValue
                ? "ESTIMATED"
                : s.Power.MeasuredComponentSumWatts.HasValue
                    ? "COMPONENT"
                    : "N/A";
        PowerSubtext = s.Power.WallPowerWatts.HasValue
            ? "Direct PSU / Battery DC draw"
            : s.Power.EstimatedSystemWatts.HasValue
                ? $"Measured rails: {s.Power.MeasuredComponentSumWatts:F1} W · Wall N/A"
                : s.Power.MeasuredComponentSumWatts.HasValue
                    ? s.Power.MeasuredComponentSummary
                    : (s.Power.ActivePowerPlan ?? "Power telemetry unavailable");
        PowerSessionEnergyDisplay = s.Power.ActiveSessionWh > 0
            ? $"Session: {s.Power.ActiveSessionWh:F2} Wh ({s.Power.CurrencySymbol}{s.Power.EstimatedSessionCost:F2})"
            : "Measured rails never mixed as estimates";
        PowerSparkline = buffer.PowerWatts;

        ActiveAccessMode = s.ActiveAccessMode;
        AccessModeLabel = s.ActiveAccessMode == HardwareAccessMode.Advanced
            ? "ADVANCED MODE"
            : "STANDARD MODE";

        // Thermals & Fans
        MaxTempDisplay = FormatTemp(s.ThermalsAndFans.MaxSystemTemperatureC);
        FanCountDisplay = s.ThermalsAndFans.Fans.Count > 0
            ? $"{s.ThermalsAndFans.ActiveFanCount} active / {s.ThermalsAndFans.Fans.Count} fan(s)"
            : "Fans: N/A";
        ThermalState = s.Health.ThermalState;

        // Battery
        if (s.Battery.HasBattery)
        {
            BatterySummaryDisplay = $"{FormatVal(s.Battery.ChargePercent, "%", "F0")} · {s.Battery.StatusText}";
            BatterySubtext = s.Battery.HealthPercent.HasValue
                ? $"Health: {s.Battery.HealthPercent:F1}% (Wear {s.Battery.WearLevelPercent:F1}%)"
                : "Design capacity N/A";
        }
        else
        {
            BatterySummaryDisplay = s.Battery.StatusText;
            BatterySubtext = "Desktop / AC Power";
        }
        BatteryState = s.Health.BatteryState;

        // Charts
        ChartTimestamps = buffer.Timestamps;
        UtilizationSeries =
        [
            new ChartSeries("CPU", Color.FromRgb(56, 189, 248), buffer.CpuLoad, "%"),
            new ChartSeries("RAM", Color.FromRgb(129, 140, 248), buffer.RamUsage, "%"),
            new ChartSeries("GPU", Color.FromRgb(34, 197, 94), buffer.GpuLoad, "%")
        ];

        var cpuTemps = settings.TemperatureUnit == TemperatureUnit.Fahrenheit
            ? buffer.CpuTemp.Select(c => c.HasValue ? (c.Value * 9.0 / 5.0 + 32.0) : (double?)null).ToList()
            : buffer.CpuTemp;
        var gpuTemps = settings.TemperatureUnit == TemperatureUnit.Fahrenheit
            ? buffer.GpuTemp.Select(c => c.HasValue ? (c.Value * 9.0 / 5.0 + 32.0) : (double?)null).ToList()
            : buffer.GpuTemp;
        var tUnit = settings.TemperatureUnit == TemperatureUnit.Fahrenheit ? "°F" : "°C";
        ThermalYMin = settings.TemperatureUnit == TemperatureUnit.Fahrenheit ? 68 : 20;
        ThermalYMax = settings.TemperatureUnit == TemperatureUnit.Fahrenheit ? 221 : 105;
        ThermalUnitSuffix = tUnit;

        ThermalSeries =
        [
            new ChartSeries("CPU Temp", Color.FromRgb(245, 158, 11), cpuTemps, tUnit),
            new ChartSeries("GPU Temp", Color.FromRgb(239, 68, 68), gpuTemps, tUnit)
        ];

        // Uptime & Status
        UptimeDisplay = $"{(int)s.Cpu.Uptime.TotalDays}d {s.Cpu.Uptime.Hours:D2}h {s.Cpu.Uptime.Minutes:D2}m";
        BackendStatus = s.SensorBackendStatus;
        ActiveSensorCount = s.ActiveSensorCount;

        // Computer Age & Usage History
        var age = s.ComputerAge;
        EstimatedAgeDisplay = age.EstimatedAgeDisplay;
        AgeConfidence = age.Confidence;
        AgeConfidenceLabel = $"CONFIDENCE: {age.ConfidenceLabel}";
        AgeEvidenceSummary = age.EvidenceSourceSummary;
        AgeCaveatDisclaimer = age.CaveatDisclaimer;
        FirmwareBootModeDisplay = age.FirmwareBootModeLabel;
        BiosReleaseDateDisplay = age.BiosReleaseDateDisplay;
        WindowsInstallDateDisplay = age.WindowsInstallDateDisplay;
        LastBootTimeDisplay = age.LastBootTimeDisplay;
        BootHistorySummary = age.RecordedBootCount.HasValue
            ? $"{age.RecordedBootCount} boots · {age.RecordedCleanShutdownCount ?? 0} clean · {age.RecordedUnexpectedShutdownCount ?? 0} unexpected"
            : "Event log N/A";

        // Differential in-place collection updates (zero DataGrid container thrash)
        SyncCollection(Diagnostics, s.Health.Diagnostics);
        HasDiagnostics = Diagnostics.Count > 0;

        SyncCollection(MissingSensorHints, s.MissingSensorHints);
        HasMissingSensorHints = MissingSensorHints.Count > 0;

        var unavailableNotices = s.SensorDiagnostics
            .Where(d => d.IsUnavailable && d.Domain != "Benchmark")
            .Take(5)
            .ToList();
        SyncCollection(UnavailableSensorNotices, unavailableNotices);
        HasUnavailableSensorNotices = UnavailableSensorNotices.Count > 0;

        SyncCollection(DriveOverview, s.StorageDrives);

        // v1.3.0 Hardware Failure Early Warning summary
        if (_coordinator is not null)
        {
            var warnings = _coordinator.LatestEarlyWarnings;
            HasEarlyWarnings = warnings.Count > 0;
            if (warnings.Count == 0)
            {
                EarlyWarningSummaryText = "Early Warning: No active hardware degradation signals detected.";
            }
            else
            {
                var top = warnings[0];
                EarlyWarningSummaryText = $"[{top.Severity}] {top.WhatHappened} ({top.ComponentName}) — {warnings.Count} active finding(s).";
            }
        }
    }
}
