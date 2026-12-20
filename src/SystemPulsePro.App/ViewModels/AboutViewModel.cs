using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SystemPulsePro.App.Services;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.App.ViewModels;

public sealed record ThirdPartyAttributionRow(
    string Component,
    string Version,
    string License,
    string AuthorOrProject,
    string PackagingRole);

public sealed partial class AboutViewModel : ModuleViewModelBase
{
    private readonly TelemetryCoordinator _coordinator;
    private readonly ISettingsService _settingsService;
    private readonly ISystemPrivilegeService _privilegeService;
    private readonly IReportExportService _exportService;
    private readonly LocalizationService _localization;
    public SoftwareUpdateViewModel? SoftwareUpdate { get; }

    private SystemCompatibilityReport? _latestReport;

    public override string ModuleKey => "about";
    public override string Title => _localization.Get("About.Title");
    public override string Subtitle => _localization.Get("About.Subtitle");

    // Official Immutable Identity & Academic Affiliation (Zero Fabricated Links or Photos)
    public string ProductName => AppIdentity.ProductName;
    public string AppVersion => ResolveVersionWithBuildCommit();
    public string BuildCommitDisplay => ResolveBuildCommitOnly();

    private static string ResolveBuildCommitOnly()
    {
        var infoAttr = typeof(AboutViewModel).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoAttr) && infoAttr.Contains('+'))
        {
            string commit = infoAttr[(infoAttr.IndexOf('+') + 1)..].Trim();
            if (commit.Length > 7) commit = commit[..7];
            return commit;
        }
        return "local";
    }

    private static string ResolveVersionWithBuildCommit()
    {
        string commit = ResolveBuildCommitOnly();
        return commit == "local" ? $"v{AppIdentity.Version}-beta" : $"v{AppIdentity.Version}-beta ({commit})";
    }
    public string DeveloperName => AppIdentity.DeveloperName;
    public string DeveloperEmail => AppIdentity.DeveloperEmail;
    public string DeveloperCountry => AppIdentity.DeveloperCountry;
    public string DeveloperUniversity => AppIdentity.DeveloperUniversity;
    public string DeveloperAcademicDepartment => AppIdentity.DeveloperAcademicDepartment;
    public string DeveloperAcademicStatus => AppIdentity.DeveloperAcademicStatus;
    public string DeveloperDescription => AppIdentity.DeveloperDescription;
    public string InstitutionalAffiliationNotice => AppIdentity.InstitutionalAffiliationNotice;
    public string ProductCategory => AppIdentity.ProductCategory;
    public string CopyrightText => AppIdentity.Copyright;

    [ObservableProperty] private string _contactActionNotice = string.Empty;

    // Live Per-User System Compatibility Summary
    [ObservableProperty] private string _compatVerdict = "Analyzing hardware & OS capabilities...";
    [ObservableProperty] private string _compatOsAndArch = "Detecting...";
    [ObservableProperty] private string _compatFormFactor = "Detecting...";
    [ObservableProperty] private string _compatFirmwareAndSecurity = "Detecting...";
    [ObservableProperty] private bool _redactExport = true;
    [ObservableProperty] private string _exportNotice = string.Empty;

    public ObservableCollection<SubsystemCompatibilityItem> CompatibilitySubsystems { get; } = [];
    public ObservableCollection<OsCompatibilityMatrixRow> OsCompatibilityMatrix { get; } = [];
    public ObservableCollection<ThirdPartyAttributionRow> ThirdPartyAttributions { get; } =
    [
        new(".NET 10 LTS & WPF", "10.0 LTS", "MIT", "Microsoft / .NET Foundation", "Runtime & Windows desktop UI"),
        new("LibreHardwareMonitorLib", "0.9.6", "MPL-2.0", "LibreHardwareMonitor Contributors", "Hardware sensor telemetry (PawnIO-based)"),
        new("Smartmontools (smartctl)", "7.5 (r5714)", "GPLv2", "Smartmontools Project", "Bundled unmodified out-of-process CLI (with COPYING & SOURCE_OFFER)"),
        new("Microsoft.Data.Sqlite / SQLitePCLRaw / SQLite", "10.0.16 / 2.1.14 / Public Domain", "MIT / Apache-2.0 / Public Domain", "Microsoft, Eric Sink & SQLite Authors", "Local WAL telemetry, energy history & native e_sqlite3.dll"),
        new("CommunityToolkit.Mvvm", "8.4.2", "MIT", ".NET Foundation", "Source-generated MVVM framework"),
        new("SharpCompress", "0.50.12", "MIT", "Adam Hathcock & Contributors", "Pure-C# LZMA1/LZMA2 decompression and selective 7z extraction"),
        new("MonoTorrent", "3.0.2", "MIT", "Alan McGovern & Contributors", "Isolated on-demand BitTorrent client for opt-in SDI index & driverpack transfers"),
        new("SharpGen.Runtime & SharpGen.Runtime.COM", "2.4.2-beta", "MIT", "Alexandre Mutel / SharpGenTools", "Transitive COM interop runtime used by Vortice.Windows in isolated worker"),
        new("HidSharp / DiskInfoToolkit / BlackSharp.Core / RAMSPDToolkit-NDD", "2.6.4 / 1.1.2 / 1.0.7 / 1.4.2", "Apache-2.0 / MIT", "Transitive LibreHardwareMonitor Dependencies", "USB HID, storage & SMBus helper libraries consumed via LibreHardwareMonitorLib"),
        new("PawnIO Driver (Optional External)", "2.2.0", "Freeware binary / GPLv2 source", "namazso (pawnio.eu)", "NOT bundled; optional user-approved Microsoft-signed kernel driver"),
        new("Microsoft DiskSpd (Optional External)", "Official", "MIT source / MS EULA binary", "Microsoft", "NOT bundled (binary non-redistributable); optional external benchmark CLI"),
        new("CrystalDiskInfo (Upstream Reference)", "9.9.5", "MIT", "hiyohiyo / Noriyuki Miyazaki & Minkyu Kim", "Clean-room C# adaptation of NVMe IOCTL probe, PCIe link speed & CheckDiskStatus rules"),
        new("CrystalDiskMark (Upstream Reference)", "9.0.3", "MIT", "hiyohiyo / Noriyuki Miyazaki", "Clean-room C# adaptation of DiskSpd profiles, CLI flags & peak/min-latency aggregation"),
        new("Vortice.Direct3D11 / DXGI / D3DCompiler", "3.8.3", "MIT", "Amer Koleci (Vortice.Windows)", "Managed bindings to Windows Direct3D 11, DXGI & HLSL compiler in isolated worker"),
        new("open-mpi/hwloc (Upstream Adaptation)", "commit 560beb3", "BSD-3-Clause", "Inria / Open MPI Contributors", "Windows GetLogicalProcessorInformationEx CPU/Cache/NUMA topology discovery logic"),
        new("microsoft/X-Mem (Upstream Adaptation)", "commit 5c2d5c6", "MIT", "Microsoft (Mark Gottscho)", "Pointer-chasing random-access latency & NUMA-aware memory benchmark methodology"),
        new("ssvb/tinymembench (Upstream Adaptation)", "commit a2cf6d7", "MIT", "Siarhei Siamashka", "Cache-to-RAM working-set sweep & latency chain methodology"),
        new("wilicc/gpu-burn (Upstream Adaptation)", "commit 0d19c94", "BSD-2-Clause", "Ville Timonen", "FP32 SGEMM + atomic epsilon error-compare GPU stress methodology ported to HLSL"),
        new("GpuZelenograd/memtest_vulkan (Upstream Adaptation)", "commit fd9ff59", "zlib", "galkinvv / GpuZelenograd", "Reversed-write/rotated-read VRAM test & bit-offset error reporting ported to HLSL"),
        new("7-Zip Public Domain (Reference Study)", "commit d3296e3", "Public Domain", "Igor Pavlov", "Compression/SHA-256 throughput study (LGPL & unRAR files excluded)")
    ];

    public AboutViewModel(
        TelemetryCoordinator coordinator,
        ISettingsService settingsService,
        ISystemPrivilegeService privilegeService,
        IReportExportService exportService,
        LocalizationService localization,
        UiStateService? uiState = null,
        SoftwareUpdateViewModel? softwareUpdate = null)
    {
        _coordinator = coordinator;
        _settingsService = settingsService;
        _privilegeService = privilegeService;
        _exportService = exportService;
        _localization = localization;
        SoftwareUpdate = softwareUpdate;
        AttachUiState(uiState, defaultTab: 0);

        _localization.LanguageChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Subtitle));
        };

        foreach (var row in SystemCompatibilityEvaluator.GetVerifiedOsCompatibilityMatrix())
            OsCompatibilityMatrix.Add(row);
    }

    public override Task OnActivatedAsync()
    {
        var s = _settingsService.Current;
        RedactExport = s.RedactSensitiveIdentifiersInExports;

        RefreshCompatibilityReport();
        return Task.CompletedTask;
    }

    protected override void OnSnapshotUpdated(HardwareSnapshot snapshot, LiveTelemetryRingBuffer buffer, AppSettings settings)
    {
        if (_latestReport is null)
            RefreshCompatibilityReport();
    }

    [RelayCommand]
    private void CopyDeveloperEmail()
    {
        try
        {
            Clipboard.SetText(AppIdentity.DeveloperEmail);
            ContactActionNotice = _localization.Get("DevProfile.EmailCopied");
        }
        catch
        {
            ContactActionNotice = AppIdentity.DeveloperEmail;
        }
    }

    [RelayCommand]
    private void ContactDeveloper()
    {
        // Opens default local email client with clean mailto URI ONLY — never transmits hardware reports or personal data.
        bool opened = _privilegeService.TryOpenMailto(AppIdentity.BuildContactDeveloperMailtoUri());
        ContactActionNotice = _localization.Get(opened ? "DevProfile.MailOpened" : "DevProfile.MailFailed");
    }

    [RelayCommand]
    private void RefreshCompatibilityReport()
    {
        var env = _privilegeService.GetDiagnosticStatus(_settingsService.Current);
        var report = SystemCompatibilityEvaluator.Evaluate(_coordinator.LatestSnapshot, _coordinator.LatestInventory, env);
        _latestReport = report;

        CompatVerdict = report.OverallVerdict;
        CompatOsAndArch = $"{report.OperatingSystem} · OS: {report.OsArchitecture} · Process: {report.ProcessArchitecture}";
        CompatFormFactor = $"{report.FormFactorLabel} · Boot: {report.FirmwareBootMode} · Mode: {report.ActiveAccessMode}";
        CompatFirmwareAndSecurity =
            $"HVCI Memory Integrity: {(report.IsHvciEnabled.HasValue ? (report.IsHvciEnabled.Value ? "Enabled" : "Off") : "Unknown")} · " +
            $"Secure Boot: {(report.IsSecureBootEnabled.HasValue ? (report.IsSecureBootEnabled.Value ? "Enabled" : "Off") : "Unknown")} · " +
            $"Smartmontools: {(report.IsSmartCtlAvailable ? "Ready" : "Missing")} · NVML: {(report.IsNvmlAvailable ? "Active" : "N/A")}";

        SyncCollection(CompatibilitySubsystems, report.Subsystems);
    }

    [RelayCommand]
    private async Task ExportCompatibilityReportAsync()
    {
        RefreshCompatibilityReport();
        if (_latestReport is null) return;

        var exportDir = _settingsService.Current.DefaultExportDirectory;
        var dlg = new SaveFileDialog
        {
            Title = "Export System Compatibility Report",
            Filter = "Compatibility Report (*.txt)|*.txt|Markdown (*.md)|*.md",
            InitialDirectory = Directory.Exists(exportDir)
                ? exportDir
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            FileName = $"SystemPulsePro_Compatibility_{DateTime.Now:yyyyMMdd_HHmmss}.txt"
        };

        if (dlg.ShowDialog() != true) return;

        try
        {
            var saved = await _exportService.ExportCompatibilityReportAsync(
                dlg.FileName,
                _latestReport,
                redactSensitiveData: RedactExport,
                developerProfile: _settingsService.Current.GetDeveloperProfile());
            ExportNotice = $"Exported compatibility report (Privacy Redaction: {(RedactExport ? "ON" : "OFF")}) to: {saved}";
        }
        catch (Exception ex)
        {
            ExportNotice = $"Compatibility export failed: {ex.Message}";
        }
    }
}
