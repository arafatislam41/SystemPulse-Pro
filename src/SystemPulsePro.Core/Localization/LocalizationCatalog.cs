namespace SystemPulsePro.Core.Localization;

/// <summary>
/// Scalable cross-platform localization catalog supporting English (en) and Bengali (bn / বাংলা),
/// with runtime locale registration for future community or OS editions.
/// Covers all 17 modules, startup splash screen, shell chrome, primary section headers, KPI cards, and action buttons.
/// </summary>
public static class LocalizationCatalog
{
    public const string EnglishCode = "en";
    public const string BengaliCode = "bn";

    public sealed record LocaleDescriptor(string Code, string NativeName, string EnglishName);

    public static IReadOnlyList<LocaleDescriptor> BuiltInLocales { get; } =
    [
        new LocaleDescriptor(EnglishCode, "English", "English"),
        new LocaleDescriptor(BengaliCode, "বাংলা (Bengali)", "Bengali")
    ];

    private static readonly Dictionary<string, Dictionary<string, string>> Catalogs = new(StringComparer.OrdinalIgnoreCase)
    {
        [EnglishCode] = BuildEnglish(),
        [BengaliCode] = BuildBengali()
    };

    public static string NormalizeCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return EnglishCode;
        var clean = code.Trim().ToLowerInvariant();
        if (clean.StartsWith("bn", StringComparison.Ordinal)) return BengaliCode;
        if (Catalogs.ContainsKey(clean)) return clean;
        return EnglishCode;
    }

    public static IReadOnlyDictionary<string, string> GetStrings(string? languageCode)
    {
        var code = NormalizeCode(languageCode);
        return Catalogs.TryGetValue(code, out var dict) ? dict : Catalogs[EnglishCode];
    }

    public static string Get(string key, string? languageCode = null)
    {
        var code = NormalizeCode(languageCode);
        if (Catalogs.TryGetValue(code, out var dict) && dict.TryGetValue(key, out var val))
            return val;
        if (Catalogs[EnglishCode].TryGetValue(key, out var fallback))
            return fallback;
        return key;
    }

    public static void RegisterLocale(string code, IReadOnlyDictionary<string, string> translations)
    {
        if (string.IsNullOrWhiteSpace(code)) return;
        var merged = new Dictionary<string, string>(Catalogs[EnglishCode], StringComparer.Ordinal);
        foreach (var kv in translations)
            merged[kv.Key] = kv.Value;
        Catalogs[code.Trim().ToLowerInvariant()] = merged;
    }

    public static IReadOnlyCollection<string> GetAllKeys() => Catalogs[EnglishCode].Keys;

    private static Dictionary<string, string> BuildEnglish() => new(StringComparer.Ordinal)
    {
        ["App.Name"] = "SystemPulse Pro",
        ["App.Tagline"] = "Offline Hardware Telemetry",
        ["App.Category"] = "Hardware Monitoring, Diagnostics & Performance Analysis",
        ["App.DeveloperCredit"] = "Developed by Md. Arafat Islam · CSE, UIU · Bangladesh",
        ["App.Copyright"] = "© 2026 Md. Arafat Islam",

        // Sidebar Tree Categories & 17 Module Labels
        ["Nav.Group.Overview"] = "OVERVIEW",
        ["Nav.Group.Compute"] = "COMPUTE",
        ["Nav.Group.Storage"] = "STORAGE",
        ["Nav.Group.Environment"] = "ENVIRONMENT",
        ["Nav.Group.Insights"] = "INSIGHTS",
        ["Nav.Group.Tools"] = "TOOLS",

        ["Nav.Cat.Hardware"] = "Hardware",
        ["Nav.Cat.Storage"] = "Storage",
        ["Nav.Cat.System"] = "System",
        ["Nav.Cat.Analytics"] = "Analytics",

        ["Nav.Dashboard"] = "Overview",
        ["Nav.Cpu"] = "CPU",
        ["Nav.Gpu"] = "GPU",
        ["Nav.Ram"] = "Memory",
        ["Nav.Ssd"] = "SSD & NVMe",
        ["Nav.Hdd"] = "HDD & SMART",
        ["Nav.Benchmark"] = "Disk Benchmark",
        ["Nav.Power"] = "Power Consumption",
        ["Nav.Thermal"] = "Motherboard & Cooling",
        ["Nav.Battery"] = "Battery & UPS",
        ["Nav.HwInfo"] = "Hardware Information",
        ["Nav.Diagnostics"] = "Sensor Diagnostics",
        ["Nav.History"] = "Performance History",
        ["Nav.Alerts"] = "Alerts",
        ["Nav.Export"] = "Export Reports",
        ["Nav.Settings"] = "Settings",
        ["Nav.About"] = "About",

        // Top Shell Header & Footer
        ["Header.Live"] = "Live",
        ["Header.Stale"] = "Stale",
        ["Header.Paused"] = "Paused",
        ["Header.Resuming"] = "Resuming telemetry...",
        ["Header.StatsReset"] = "Stats reset",
        ["Header.Sensors"] = "sensors",
        ["Header.Pause"] = "Pause",
        ["Header.Resume"] = "Resume",
        ["Header.ResetStats"] = "Reset Stats",
        ["Header.Refresh"] = "Refresh",
        ["Header.LightMode"] = "Light Mode",
        ["Header.DarkMode"] = "Dark Mode",
        ["Header.RestartAdmin"] = "Restart as Administrator",
        ["Header.StandardMode"] = "Standard Mode",
        ["Header.ElevatedMode"] = "Administrator Mode",
        ["Header.OfflineNote"] = "100% Offline · Zero Telemetry",

        // All 17 Page Titles & Subtitles
        ["Page.dashboard.Title"] = "System Health Dashboard",
        ["Page.dashboard.Subtitle"] = "Real-time hardware telemetry, health scoring, and live performance overview",
        ["Page.cpu.Title"] = "CPU Monitoring",
        ["Page.cpu.Subtitle"] = "Tctl/Tdie & CCD thermals, reported vs effective clocks, VID vs measured voltage, PPT/TDC/EDC, and per-core stats",
        ["Page.gpu.Title"] = "GPU Monitoring",
        ["Page.gpu.Subtitle"] = "Core/hotspot/VRAM thermals, clocks, board power & cap, PCIe link gen/width, throttling, and multi-GPU telemetry",
        ["Page.ram.Title"] = "RAM Memory Monitoring",
        ["Page.ram.Subtitle"] = "Live physical utilization, commit charge, speed, and SMBIOS DDR3/DDR4/DDR5 module inventory",
        ["Page.ssd.Title"] = "SSD & NVMe Health Monitoring",
        ["Page.ssd.Subtitle"] = "Solid-state lifetime endurance, SMART diagnostics, thermal state, and read-only partition layout",
        ["Page.hdd.Title"] = "HDD Health & SMART Diagnostics",
        ["Page.hdd.Subtitle"] = "Hard disk lifetime counters, sector integrity, SMART attribute inspector, and read-only partition map",
        ["Page.benchmark.Title"] = "Storage Performance Benchmark",
        ["Page.benchmark.Subtitle"] = "Non-destructive temporary-file sequential & 4K random I/O benchmarking with SMART unhealthy-drive protection",
        ["Page.power.Title"] = "Power Consumption & Energy",
        ["Page.power.Subtitle"] = "Measured component vs estimated system vs wall/PSU power, Wh/kWh integration, Idle vs Load, and tariff costing",
        ["Page.thermal.Title"] = "Motherboard, Temperatures & Cooling",
        ["Page.thermal.Subtitle"] = "Read-only SuperIO motherboard thermals, cooling fan tachometers, +12V/+5V/+3.3V voltage rails, and sensor search",
        ["Page.battery.Title"] = "Battery & UPS Health",
        ["Page.battery.Subtitle"] = "Internal ACPI laptop battery health, wear level, charge rate, and external HID/USB UPS telemetry",
        ["Page.hwinfo.Title"] = "Complete Hardware Information",
        ["Page.hwinfo.Subtitle"] = "WMI & SMBIOS inventory, computer age estimation, hardware manufacturing dates, and boot/shutdown history",
        ["Page.diagnostics.Title"] = "Hardware Access & Sensor Diagnostics",
        ["Page.diagnostics.Subtitle"] = "Standard/Advanced access modes, signed PawnIO driver lifecycle, LHM & smartctl versions, and 8-state diagnostics",
        ["Page.history.Title"] = "Performance History & Live Graphs",
        ["Page.history.Subtitle"] = "SQLite time-series telemetry explorer across real-time, hourly, daily, and multi-day windows",
        ["Page.alerts.Title"] = "Configurable Alerts",
        ["Page.alerts.Subtitle"] = "Customize warning/critical thresholds, cooldown windows, and review persisted hardware alert events",
        ["Page.export.Title"] = "Report Export & Compatibility",
        ["Page.export.Subtitle"] = "Generate offline HTML5 reports, CSV exports, and compatibility reports with default privacy redaction",
        ["Page.settings.Title"] = "Application Settings",
        ["Page.settings.Subtitle"] = "Configure language, themes, access mode, electricity tariff, polling cadence, and local SQLite retention",
        ["Page.about.Title"] = "About SystemPulse Pro & Compatibility",
        ["Page.about.Subtitle"] = "Developer attribution, universal hardware compatibility report, OS matrix, and open-source licenses",

        // Dashboard
        ["Dashboard.Title"] = "System Health Dashboard",
        ["Dashboard.Subtitle"] = "Real-time hardware telemetry, health scoring, and live performance overview",
        ["Dashboard.OverallHealth"] = "OVERALL SYSTEM HEALTH",
        ["Dashboard.Processor"] = "PROCESSOR",
        ["Dashboard.Graphics"] = "GRAPHICS (GPU)",
        ["Dashboard.Memory"] = "SYSTEM MEMORY",
        ["Dashboard.PowerDraw"] = "POWER DRAW",
        ["Dashboard.StorageSubsystem"] = "STORAGE SUBSYSTEM",
        ["Dashboard.ThermalsCooling"] = "THERMALS & COOLING",
        ["Dashboard.BatteryUpsStatus"] = "BATTERY / UPS & AC STATUS",
        ["Dashboard.AgeHistory"] = "Computer Age, Firmware & Usage History",
        ["Dashboard.LiveUtilization"] = "Real-Time Utilization (%)",
        ["Dashboard.LiveThermals"] = "Live Thermal Telemetry",
        ["Dashboard.DetectedDrives"] = "Detected Storage Drives",
        ["Dashboard.HealthNotices"] = "Health Diagnostics & Sensor Notices",

        // CPU View
        ["Cpu.PackageTemp"] = "PACKAGE TEMP (TCTL/TDIE)",
        ["Cpu.PackagePower"] = "PACKAGE POWER",
        ["Cpu.ReportedClock"] = "REPORTED CLOCK",
        ["Cpu.CoreVoltage"] = "CORE VOLTAGE (ACTUAL)",
        ["Cpu.SiliconSection"] = "Silicon Power / Current Telemetry (PPT / TDC / EDC) & CCD Thermals",
        ["Cpu.LiveUtilization"] = "Live CPU Utilization",
        ["Cpu.PerCoreTitle"] = "Per-Core Telemetry (Load, Reported vs Effective Clock, Temp & Requested VID)",
        ["Cpu.AdvancedSensors"] = "Advanced CPU Sensor Table (Current / Min / Avg / Max)",

        // GPU View
        ["Gpu.Thermals"] = "CORE / HOTSPOT / VRAM",
        ["Gpu.ClocksVoltage"] = "CLOCKS & VOLTAGE",
        ["Gpu.BoardPower"] = "BOARD POWER",
        ["Gpu.VramUsage"] = "VRAM USAGE",
        ["Gpu.LiveUtilization"] = "Primary GPU Live Utilization",

        // RAM View
        ["Ram.UsedTotal"] = "USED / TOTAL PHYSICAL",
        ["Ram.Available"] = "AVAILABLE PHYSICAL",
        ["Ram.SpeedThermal"] = "SPEED & THERMAL",
        ["Ram.TrendTitle"] = "Memory Utilization Trend (%)",
        ["Ram.ModulesTitle"] = "Installed Physical Memory Modules (SMBIOS / WMI)",

        // SSD & HDD Views
        ["Ssd.DetectedTitle"] = "Detected NVMe & SATA Solid-State Drives",
        ["Ssd.RefreshButton"] = "Refresh SMART & Partitions",
        ["Ssd.LifetimeTitle"] = "SSD / NVMe Lifetime Statistics",
        ["Ssd.PartitionTitle"] = "Disk Partition Map & Geometry (Read-Only)",
        ["Ssd.SmartTableTitle"] = "SMART Health Attributes",
        ["Hdd.InspectorTitle"] = "HDD Health & Universal SMART Inspector",
        ["Hdd.ScanButton"] = "Scan SMART",
        ["Hdd.LifetimeTitle"] = "Drive Lifetime & Mechanical Wear Statistics",

        // Benchmark View
        ["Benchmark.Title"] = "Storage Performance Benchmark",
        ["Benchmark.Subtitle"] = "Non-destructive temporary-file sequential & 4K random I/O benchmarking with SMART unhealthy-drive protection",
        ["Benchmark.UnhealthyTitle"] = "SMART Safety Protection Active — Benchmark Blocked by Default",
        ["Benchmark.ConfigTitle"] = "Benchmark Configuration",
        ["Benchmark.TargetDrive"] = "Target Drive",
        ["Benchmark.ScratchSize"] = "Scratch Size (MB)",
        ["Benchmark.Duration"] = "Duration / Phase (s)",
        ["Benchmark.Preset"] = "Workload Preset",
        ["Benchmark.ReadOnlyCheck"] = "Read-Only Phases (Zero SSD Write Wear)",
        ["Benchmark.StartButton"] = "Start Safe Benchmark",
        ["Benchmark.CancelButton"] = "Cancel",
        ["Benchmark.PhaseTitle"] = "Phase Breakdown (Throughput, IOPS & Latency)",
        ["Benchmark.HistoryTitle"] = "Saved Benchmark History (SQLite)",

        // Power View
        ["Power.MeasuredCard"] = "1. MEASURED COMPONENT POWER",
        ["Power.EstimatedCard"] = "2. ESTIMATED SYSTEM POWER",
        ["Power.WallCard"] = "3. MEASURED WALL / PSU POWER",
        ["Power.EnergySection"] = "Session Energy Integration (Wh / kWh) & Electricity Cost",
        ["Power.ResetEnergy"] = "Reset Session Energy",
        ["Power.ApplyTariff"] = "Apply Tariff",
        ["Power.TimelineTitle"] = "Power Draw Timeline (Watts)",
        ["Power.DailyHistory"] = "Daily Energy Consumption History (SQLite)",
        ["Power.RailsTitle"] = "Detected Power Rails (Parent & Sub-Rails Strictly Separated)",

        // Thermal & Motherboard View
        ["Thermal.PeakTemp"] = "PEAK SYSTEM TEMPERATURE",
        ["Thermal.AvgCpuGpu"] = "AVG CPU / GPU TEMP",
        ["Thermal.ActiveFans"] = "ACTIVE COOLING FANS",
        ["Thermal.SuperIoSection"] = "Motherboard & SuperIO Sensors (Strictly Read-Only)",
        ["Thermal.ProbesTitle"] = "Temperature Probes (Session Min / Avg / Max · Source & Reliability)",
        ["Thermal.FansTitle"] = "Cooling Fan Tachometers & PWM Duty (Read-Only)",
        ["Thermal.VoltagesTitle"] = "Motherboard & Silicon Voltage Rails (Read-Only)",

        // Battery & UPS View
        ["Battery.Capacity"] = "CAPACITY METRICS",
        ["Battery.Electrical"] = "ELECTRICAL TELEMETRY",
        ["Battery.Longevity"] = "LONGEVITY & THERMAL",

        // Hardware Info View
        ["HwInfo.RefreshButton"] = "Refresh Inventory",
        ["HwInfo.AgeSection"] = "Computer Age, Firmware & Usage History",
        ["HwInfo.BootHistory"] = "System Boot & Shutdown History (Windows Event Log)",
        ["HwInfo.InventoryTitle"] = "Complete WMI & SMBIOS Hardware Inventory",

        // Diagnostics View
        ["Diag.RefreshButton"] = "Refresh Diagnostics",
        ["Diag.ExportButton"] = "Export Diagnostic Report...",
        ["Diag.ModeSection"] = "Hardware Access Mode",
        ["Diag.StandardBtn"] = "Use Standard Mode",
        ["Diag.AdvancedBtn"] = "Enable Advanced Mode",
        ["Diag.MatrixTitle"] = "Sensor Availability & Root-Cause Diagnostics (8-State Model)",
        ["Diag.TestSmartBtn"] = "Test smartctl Now",

        // History & Alerts Views
        ["History.TimeWindow"] = "Time Window:",
        ["History.ReloadBtn"] = "Reload History",
        ["History.UtilTitle"] = "Historical Utilization — CPU, RAM & GPU (%)",
        ["History.TempTitle"] = "Historical Temperatures — CPU, GPU & Storage (°C)",
        ["History.PowerTitle"] = "Historical Power Draw (Watts)",
        ["Alerts.RulesTitle"] = "Alert Threshold Rules",
        ["Alerts.ResetBtn"] = "Reset Defaults",
        ["Alerts.SaveBtn"] = "Save Alert Rules",
        ["Alerts.AckAllBtn"] = "Acknowledge All",
        ["Alerts.ClearBtn"] = "Clear Log",

        // Settings View
        ["Settings.Title"] = "Application Settings",
        ["Settings.Subtitle"] = "Configure language, themes, access mode, electricity tariff, polling cadence, and local SQLite retention",
        ["Settings.AppearanceSection"] = "Appearance, Language, Access Mode & Telemetry Preferences",
        ["Settings.LanguageLabel"] = "Interface Language",
        ["Settings.ThemeLabel"] = "Application Theme",
        ["Settings.TempUnitLabel"] = "Temperature Unit",
        ["Settings.AccessModeLabel"] = "Preferred Access Mode",
        ["Settings.PollingLabel"] = "Polling Interval (ms)",
        ["Settings.TariffSection"] = "Electricity Tariff & Energy Cost Estimation",
        ["Settings.ToolsSection"] = "External Companion Tools (Optional Custom Paths)",
        ["Settings.EnvSection"] = "Runtime Environment & Security Diagnostics",
        ["Settings.RedactExportsCheck"] = "Redact serial numbers, machine name, and local user paths in shared reports (Recommended)",
        ["Settings.SaveButton"] = "Save Settings",

        // Export View
        ["Export.Title"] = "Report Export & Compatibility",
        ["Export.Subtitle"] = "Generate offline HTML5 reports, CSV exports, and system compatibility reports with default privacy redaction",
        ["Export.PrivacyToggle"] = "Privacy Redaction ON (Redacts serial numbers, computer name, MAC addresses, and user profile paths)",
        ["Export.HtmlBtn"] = "Export HTML Report...",
        ["Export.CompatButton"] = "Export Compatibility Report...",
        ["Export.SnapshotBtn"] = "Export Snapshot CSV...",
        ["Export.HistoryBtn"] = "Export History CSV...",
        ["Export.StatusTitle"] = "Export Status",
        ["Export.OpenLastBtn"] = "Open Last Exported File",

        // About View
        ["About.Title"] = "About SystemPulse Pro & Compatibility",
        ["About.Subtitle"] = "Developer attribution, universal hardware compatibility report, OS matrix, and open-source licenses",
        ["About.DeveloperSection"] = "Developer & Official Application Identity",
        ["About.ContactSection"] = "Configurable Developer Contact Links (Optional — Empty by Default)",
        ["About.SaveContactButton"] = "Save Developer Links",
        ["About.CompatibilitySection"] = "Your Computer Compatibility Profile",
        ["About.OsMatrixSection"] = "Verified Operating System & Architecture Compatibility Matrix",
        ["About.ThirdPartySection"] = "Third-Party Dependencies & Open-Source Attribution",
        ["About.GenerateCompatReport"] = "Export Compatibility Report...",
        ["About.RefreshCompat"] = "Re-Scan Hardware Capabilities",

        // Splash & Common
        ["Splash.Initializing"] = "Detecting system hardware & telemetry capabilities...",
        ["Common.NotAvailable"] = "N/A",
        ["Common.ReadOnlyOffline"] = "Read-Only · 100% Offline · Zero Telemetry",

        // Header Permission Status Indicators & Tooltips
        ["PermStatus.StandardMode"] = "Standard Mode",
        ["PermStatus.AdvancedModeActive"] = "Advanced Mode Active",
        ["PermStatus.AdministratorAccessRequired"] = "Administrator Access Required",
        ["PermStatus.OptionalDriverMissing"] = "Optional Driver Missing",
        ["PermStatus.PartialHardwareAccess"] = "Partial Hardware Access",
        ["PermStatus.DriverBlockedOrUnavailable"] = "Driver Blocked or Unavailable",

        ["PermStatus.Tooltip.StandardMode"] = "Running with standard user privileges. Core CPU, GPU, RAM, storage, SMART, partition, and age monitoring work normally. Click to view optional Administrator capabilities.",
        ["PermStatus.Tooltip.AdvancedModeActive"] = "Running with Administrator privileges and the signed PawnIO driver. Supported low-level CPU, motherboard, and fan sensors are active. Hardware-unsupported sensors remain N/A.",
        ["PermStatus.Tooltip.AdministratorAccessRequired"] = "Additional hardware sensors on this PC require Administrator permission. Click to open the Advanced Hardware Access panel.",
        ["PermStatus.Tooltip.OptionalDriverMissing"] = "The optional signed PawnIO kernel driver is not installed. Low-level CPU MSR/SMU and motherboard SuperIO sensors need PawnIO alongside Administrator access.",
        ["PermStatus.Tooltip.PartialHardwareAccess"] = "Elevated mode is active, but some low-level sensors or SMART probes returned partial access or read failures. Open Sensor Diagnostics for per-sensor details.",
        ["PermStatus.Tooltip.DriverBlockedOrUnavailable"] = "The PawnIO kernel driver is blocked, stopped, or unavailable. Review Sensor Diagnostics without disabling Secure Boot, HVCI Memory Integrity, or Defender.",
        ["PermStatus.ClickToTogglePanel"] = "Click to open or close the centralized Hardware Access Panel.",

        // Right-Side Advanced Hardware Access Panel
        ["AccessPanel.Title"] = "Unlock Advanced Hardware Monitoring",
        ["AccessPanel.Intro"] = "SystemPulse Pro works in Standard Mode out of the box. Granting Administrator permission may unlock additional low-level hardware sensors when the required signed drivers and board firmware support them.",
        ["AccessPanel.CurrentStateLabel"] = "DETECTED ON THIS MACHINE",
        ["AccessPanel.PrivilegeLabel"] = "Privilege:",
        ["AccessPanel.DriverLabel"] = "PawnIO Driver:",
        ["AccessPanel.PrivilegeAdmin"] = "Administrator",
        ["AccessPanel.PrivilegeStandard"] = "Standard User",

        ["AccessPanel.GroupAdvancedTitle"] = "With Administrator Access",
        ["AccessPanel.GroupAdvancedHint"] = "Actual availability depends on your CPU, motherboard firmware, and PawnIO driver.",
        ["AccessPanel.Adv.CpuTemp"] = "Advanced CPU temperature monitoring",
        ["AccessPanel.Adv.CpuPower"] = "CPU package and per-core power measurements",
        ["AccessPanel.Adv.CpuVoltClock"] = "Supported CPU voltages and clock sensors",
        ["AccessPanel.Adv.MbTempVolt"] = "Motherboard temperature and voltage sensors",
        ["AccessPanel.Adv.Fans"] = "CPU and chassis fan speed monitoring",
        ["AccessPanel.Adv.LowLevelDiag"] = "Supported low-level hardware diagnostics",
        ["AccessPanel.Adv.Additional"] = "Additional hardware sensors where available",

        ["AccessPanel.GroupStandardTitle"] = "Without Administrator Access",
        ["AccessPanel.Std.Compute"] = "Basic CPU, GPU and RAM monitoring",
        ["AccessPanel.Std.Smart"] = "Supported SSD/HDD health and SMART information",
        ["AccessPanel.Std.PohCycles"] = "Disk power-on hours and power cycle counts where accessible",
        ["AccessPanel.Std.Partitions"] = "Storage information and GPT/MBR partition maps",
        ["AccessPanel.Std.Age"] = "Computer age estimation",
        ["AccessPanel.Std.Reports"] = "Basic system reports, history and alerts",

        // Dynamic Capability Badges
        ["AccessPanel.Badge.Active"] = "Active",
        ["AccessPanel.Badge.Partial"] = "Partial",
        ["AccessPanel.Badge.RequiresAdmin"] = "Admin Needed",
        ["AccessPanel.Badge.DriverMissing"] = "Driver Missing",
        ["AccessPanel.Badge.NeedsAdminDriver"] = "Admin + Driver",
        ["AccessPanel.Badge.DriverBlocked"] = "Blocked",
        ["AccessPanel.Badge.HwDependent"] = "Board / HW Dependent",

        // Privacy & Data Safety Notice
        ["AccessPanel.SafetyTitle"] = "Privacy & Data Safety Notice",
        ["AccessPanel.Safety.ReadOnly"] = "Hardware monitoring is read-only by design.",
        ["AccessPanel.Safety.Purpose"] = "Administrator access is requested for supported low-level hardware monitoring.",
        ["AccessPanel.Safety.NoModify"] = "Enabling Advanced Mode does not format disks, delete personal files, erase partitions, modify BIOS settings or change hardware configurations.",
        ["AccessPanel.Safety.NoUpload"] = "No personal information or hardware telemetry is uploaded.",
        ["AccessPanel.Safety.Benchmarks"] = "Disk benchmarks are separate, explicitly initiated operations.",
        ["AccessPanel.Safety.UnhealthyBlocked"] = "Intensive disk tests remain blocked on unhealthy drives.",
        ["AccessPanel.Safety.DriverApproval"] = "Optional driver installation requires separate informed user approval.",
        ["AccessPanel.Safety.RiskCaveat"] = "Transparency note: While monitoring is read-only and uses official Microsoft-signed drivers, elevated software and kernel drivers run with higher system privileges and cannot be guaranteed to carry zero risk.",

        // Panel Action Buttons & Inline Learn More
        ["AccessPanel.Btn.EnableAdvanced"] = "Enable Advanced Mode",
        ["AccessPanel.Btn.ContinueStandard"] = "Continue in Standard Mode",
        ["AccessPanel.Btn.LearnMore"] = "Learn More",
        ["AccessPanel.Btn.HideDetails"] = "Hide Details",
        ["AccessPanel.Btn.DontShowAgain"] = "Don't Show Again",
        ["AccessPanel.Btn.OpenDiagnostics"] = "Open Sensor Diagnostics",
        ["AccessPanel.Btn.ReopenPanel"] = "Open Advanced Hardware Access Panel",
        ["AccessPanel.LearnMoreText"] = "SystemPulse Pro launches in Standard Mode by default and never triggers UAC automatically. When you click Enable Advanced Mode, Windows displays a standard UAC prompt and relaunches with your settings, active page, history, and Portable Mode preserved. If the signed PawnIO driver is missing, you will be asked for separate explicit approval before verifying and installing the official signed package. Windows Secure Boot, HVCI Memory Integrity, and Defender are never disabled. Sensors absent on your motherboard or CPU continue to display N/A.",
        ["AccessPanel.Notice.UacCancelled"] = "Windows UAC approval was declined or cancelled. Continuing normally in Standard Mode without repeated prompts.",
        ["AccessPanel.Notice.AlreadyActive"] = "Advanced Mode is already active and functioning on this machine.",
        ["AccessPanel.Notice.PawnIoMissing"] = "Official signed PawnIO driver is not installed. Review and approve the integrated driver setup below to continue.",
        ["AccessPanel.Notice.PawnIoInstalled"] = "Official signed PawnIO driver installed and verified. Advanced Mode is ready.",
        ["AccessPanel.Notice.PawnIoBlocked"] = "PawnIO driver appears blocked or unavailable. Open Sensor Diagnostics for details without changing Windows security settings.",

        // Integrated In-App PawnIO Driver Setup Workflow
        ["DriverSetup.ApprovalTitle"] = "Approve Official Signed Driver Setup",
        ["DriverSetup.ApprovalSubtitle"] = "PawnIO (v2.2.0) is missing on this computer. SystemPulse Pro can automatically obtain, verify, and silently install the official signed driver for Advanced Mode.",
        ["DriverSetup.DetailVerify"] = "Integrity: Automatic SHA-256 checksum & Windows Authenticode verification before execution.",
        ["DriverSetup.DetailSilent"] = "Silent setup: Installs in the background with progress shown here — no extra installer windows or manual steps.",
        ["DriverSetup.DetailSecurity"] = "Security intact: Uses standard Windows UAC; never bypasses UAC, Driver Signature Enforcement, Secure Boot, Memory Integrity, or Windows Defender.",
        ["DriverSetup.DetailRisk"] = "Transparency: Kernel drivers run with elevated privileges and require your explicit consent.",
        ["DriverSetup.BtnApproveInstall"] = "Approve & Install Driver",
        ["DriverSetup.BtnCancel"] = "Cancel",
        ["DriverSetup.ProgressTitle"] = "Integrated Driver Setup in Progress",
        ["DriverSetup.NoticeCancelled"] = "Driver installation was cancelled. Continuing gracefully in Standard Mode.",
        ["DriverSetup.NoticeSuccess"] = "Official signed PawnIO driver verified and accessible. Advanced Mode Active!",

        // Settings & Diagnostics Reopen Controls (Single Source of Truth — No Competing Activation Workflows)
        ["Settings.ShowAccessPanelOnStartup"] = "Show Hardware Access panel on startup in Standard Mode",
        ["Settings.ReopenAccessPanelBtn"] = "Open Hardware Access Panel",
        ["Settings.AccessStatusSection"] = "Hardware Access Status",
        ["Diag.ReopenAccessPanelBtn"] = "Open Hardware Access Panel",
        ["Diag.AccessStatusHint"] = "Hardware access activation and optional signed PawnIO setup are managed centrally in the Hardware Access Panel.",
        ["AccessPanel.ActiveBannerTitle"] = "Advanced Mode Active",
        ["AccessPanel.ActiveBannerDetail"] = "Administrator access and signed PawnIO are running. Supported low-level sensors are active.",
        ["AccessPanel.Btn.Close"] = "Close",
        ["Dashboard.CoreResources"] = "Core Utilization & Temperatures",
        ["Dashboard.StorageHealthTitle"] = "Storage Health Summary",
        ["Dashboard.WarningsTitle"] = "Hardware Warnings",
        ["Dashboard.NoWarnings"] = "No active hardware warnings detected.",
        ["Dashboard.AccessModeLabel"] = "Access Mode",
        ["Dashboard.LimitedEvidenceHint"] = "Score requires sufficient thermal/SMART evidence",

        // Official Developer Profile Card
        ["DevProfile.CardTitle"] = "Developer Profile",
        ["DevProfile.DeveloperLabel"] = "Developer",
        ["DevProfile.EmailLabel"] = "Email",
        ["DevProfile.CountryLabel"] = "Country",
        ["DevProfile.UniversityLabel"] = "University",
        ["DevProfile.DepartmentLabel"] = "Academic Department",
        ["DevProfile.StatusLabel"] = "Academic Status",
        ["DevProfile.CopyrightLabel"] = "Copyright",
        ["DevProfile.Description"] = "Developed by Md. Arafat Islam, a Computer Science and Engineering student at United International University, Bangladesh.",
        ["DevProfile.AffiliationNotice"] = "Independent student project by Md. Arafat Islam. United International University (UIU) is listed solely as the developer's academic affiliation and does not own, sponsor, or officially endorse this software.",
        ["DevProfile.CopyEmailBtn"] = "Copy Email",
        ["DevProfile.ContactBtn"] = "Contact Developer",
        ["DevProfile.EmailCopied"] = "Developer email copied to clipboard: iamarafatislam41@gmail.com",
        ["DevProfile.MailOpened"] = "Opened your default email client. No hardware reports or personal data are transmitted automatically.",
        ["DevProfile.MailFailed"] = "Could not open an email client automatically. You can copy iamarafatislam41@gmail.com directly.",
        ["DevProfile.PrivacyNote"] = "Contacting the developer opens your local email app with an empty message — no hardware reports or personal data are sent automatically.",

        // Progressive Disclosure Tabs, Expandable Sections, Copy/Privacy & Units
        ["Ui.Tab.Overview"] = "Overview",
        ["Ui.Tab.Details"] = "Specifications & Lifetime",
        ["Ui.Tab.Partitions"] = "Partition Map",
        ["Ui.Tab.SmartTechnical"] = "SMART & Technical",
        ["Ui.Tab.PerCore"] = "Per-Core Telemetry",
        ["Ui.Tab.RawSensors"] = "Technical Sensors",
        ["Ui.Tab.Temperatures"] = "Temperatures",
        ["Ui.Tab.CoolingFans"] = "Cooling Fans",
        ["Ui.Tab.VoltageRails"] = "Voltages & SuperIO",
        ["Ui.Tab.EnergyOverview"] = "Graph & Energy Cost",
        ["Ui.Tab.PowerRails"] = "Power Rails",
        ["Ui.Tab.DailyEnergy"] = "30-Day Energy History",
        ["Ui.Tab.AgeHistory"] = "System Age & Boot History",
        ["Ui.Tab.WmiInventory"] = "WMI / SMBIOS Inventory",
        ["Ui.Tab.SensorMatrix"] = "Sensor Availability Matrix",
        ["Ui.Tab.DriversTools"] = "Drivers, Security & Tools",
        ["Ui.Tab.PhaseBreakdown"] = "Phase Results & Latency",
        ["Ui.Tab.BenchmarkHistory"] = "Benchmark History",
        ["Ui.Tab.AlertEvents"] = "Alert Event Log",
        ["Ui.Tab.AlertRules"] = "Alert Rules",
        ["Ui.Tab.CompatProfile"] = "System Compatibility",
        ["Ui.Tab.OsMatrix"] = "OS Support Matrix",
        ["Ui.Tab.ThirdParty"] = "Third-Party Licenses",
        ["Ui.Tab.AllCharts"] = "All Charts",
        ["Ui.Tab.Utilization"] = "Utilization",
        ["Ui.Tab.Thermals"] = "Thermals",
        ["Ui.Tab.Power"] = "Power",
        ["Ui.Btn.CopyTable"] = "Copy Table",
        ["Ui.Btn.RevealSerial"] = "Reveal Serial",
        ["Ui.Btn.HideSerial"] = "Mask Serial",
        ["Ui.Btn.CopySerial"] = "Copy Serial",
        ["Ui.Expander.AdvancedBenchmark"] = "Advanced Benchmark Parameters (Workload, Queue Depth, Threads & Units)",
        ["Ui.Expander.AdvancedSettings"] = "Advanced Telemetry, Retention & Electricity Tariff",
        ["Ui.Expander.ToolsDiagnostics"] = "External CLI Tools & Environment Diagnostics",
        ["Ui.Expander.AgeEvidence"] = "Age Estimation Evidence & Hardware Manufacture Dates",
        ["Ui.Expander.BootHistory"] = "System Boot & Shutdown Event Log",
        ["Ui.Expander.TariffConfig"] = "Electricity Tariff Configuration",
        ["Ui.Expander.BatteryDetails"] = "Capacity, Electrical & Longevity Specifications",
        ["Settings.StorageUnitsLabel"] = "Storage Unit Standard",
        ["Settings.MaskSerialsCheck"] = "Mask hardware serial numbers in UI by default (privacy protection for screenshots)",

        // v1.2.0 Performance & Diagnostics Suite Navigation & Controls
        ["Nav.Cat.PerfSuite"] = "Performance & Diagnostics",
        ["Nav.CpuBench"] = "CPU Benchmark",
        ["Nav.GpuBench"] = "GPU Benchmark",
        ["Nav.MemBench"] = "Memory Benchmark",
        ["Nav.CpuStress"] = "CPU Stress Test",
        ["Nav.GpuStress"] = "GPU Stress Test",
        ["Nav.RamTest"] = "RAM Tester",
        ["Nav.VramTest"] = "VRAM Tester",
        ["Nav.Throttling"] = "Thermal Throttling",
        ["Nav.Bottleneck"] = "Bottleneck Analyzer",
        ["Nav.Topology"] = "Hardware Topology",

        ["Suite.Btn.Start"] = "Start Test",
        ["Suite.Btn.Stop"] = "Emergency Stop",
        ["Suite.Kpi.LiveTemps"] = "LIVE TEMPERATURES",
        ["Suite.Kpi.LiveLoad"] = "LIVE LOAD & POWER",
        ["Suite.Kpi.RunState"] = "ENGINE STATUS",
        ["Suite.Tab.Overview"] = "Overview & Controls",
        ["Suite.Tab.History"] = "History & Comparison",
        ["Suite.Tab.Technical"] = "Technical & Upstream",
        ["Suite.Expander.Advanced"] = "Advanced Parameters & Safety Limits",
        ["Suite.Section.Results"] = "Measured Results",

        // v1.2.0 Page Header Titles & Subtitles (English)
        ["Page.cpu-bench.Title"] = "CPU Benchmark",
        ["Page.cpu-bench.Subtitle"] = "Deterministic Single-Core & Multi-Core Integer, FP64, SIMD, Compression & Crypto workloads",
        ["Page.gpu-bench.Title"] = "GPU Benchmark",
        ["Page.gpu-bench.Subtitle"] = "Direct3D 11 graphics shader & texture rendering (FPS / 1% Low), DirectCompute FP32 & VRAM bandwidth",
        ["Page.mem-bench.Title"] = "Memory Benchmark",
        ["Page.mem-bench.Subtitle"] = "Sequential Read/Write/Copy bandwidth (GB/s), Cache-to-RAM sweep & Sattolo pointer-chasing latency (ns)",
        ["Page.cpu-stress.Title"] = "CPU Stress Test",
        ["Page.cpu-stress.Subtitle"] = "Controlled processor stability testing with golden-checksum verification, WHEA correlation & thermal cutoff",
        ["Page.gpu-stress.Title"] = "GPU Stress Test",
        ["Page.gpu-stress.Subtitle"] = "Controlled DirectCompute SGEMM stability stress with atomic error verification, TDR detection & thermal cutoff",
        ["Page.ram-test.Title"] = "RAM Integrity Tester",
        ["Page.ram-test.Subtitle"] = "Non-destructive multi-threaded user-mode memory verification (Walking Bits, Alternating, Address, PRNG, Moving Inversions)",
        ["Page.vram-test.Title"] = "VRAM Integrity Tester",
        ["Page.vram-test.Subtitle"] = "DirectCompute GPU memory integrity testing with Walking Bits, Alternating, PRNG, Address-Rotated & byte-offset error reporting",
        ["Page.throttling.Title"] = "Thermal Throttling Detector",
        ["Page.throttling.Subtitle"] = "Confirmed hardware vs inferred thermal, power & current throttling diagnostics with idle protection",
        ["Page.bottleneck.Title"] = "Intelligent Bottleneck Analyzer",
        ["Page.bottleneck.Subtitle"] = "Evidence-based live workload bottleneck classification — zero fabricated bottleneck percentages",
        ["Page.topology.Title"] = "Hardware Topology Explorer",
        ["Page.topology.Subtitle"] = "Read-only CPU cores, caches, NUMA, ISA, memory DIMMs, PCIe link widths & USB controller tree"
    };

    private static Dictionary<string, string> BuildBengali() => new(StringComparer.Ordinal)
    {
        ["App.Name"] = "SystemPulse Pro",
        ["App.Tagline"] = "অফলাইন হার্ডওয়্যার টেলিমেট্রি",
        ["App.Category"] = "হার্ডওয়্যার মনিটরিং, ডায়াগনস্টিকস ও পারফরম্যান্স বিশ্লেষণ",
        ["App.DeveloperCredit"] = "ডেভেলপার: Md. Arafat Islam · সিএসই, ইউআইইউ · বাংলাদেশ",
        ["App.Copyright"] = "© 2026 Md. Arafat Islam",

        // Sidebar Tree Categories & 17 Module Labels
        ["Nav.Group.Overview"] = "সারসংক্ষেপ",
        ["Nav.Group.Compute"] = "কম্পিউট",
        ["Nav.Group.Storage"] = "স্টোরেজ",
        ["Nav.Group.Environment"] = "পরিবেশ ও শক্তি",
        ["Nav.Group.Insights"] = "বিশ্লেষণ",
        ["Nav.Group.Tools"] = "টুলস",

        ["Nav.Cat.Hardware"] = "হার্ডওয়্যার",
        ["Nav.Cat.Storage"] = "স্টোরেজ",
        ["Nav.Cat.System"] = "সিস্টেম",
        ["Nav.Cat.Analytics"] = "বিশ্লেষণ",

        ["Nav.Dashboard"] = "সারসংক্ষেপ",
        ["Nav.Cpu"] = "সিপিইউ",
        ["Nav.Gpu"] = "জিপিইউ",
        ["Nav.Ram"] = "মেমরি",
        ["Nav.Ssd"] = "এসএসডি ও এনভিএমই",
        ["Nav.Hdd"] = "এইচডিডি ও স্মার্ট",
        ["Nav.Benchmark"] = "ডিস্ক বেঞ্চমার্ক",
        ["Nav.Power"] = "বিদ্যুৎ ব্যবহার",
        ["Nav.Thermal"] = "মাদারবোর্ড ও কুলিং",
        ["Nav.Battery"] = "ব্যাটারি ও ইউপিএস",
        ["Nav.HwInfo"] = "হার্ডওয়্যার তথ্য",
        ["Nav.Diagnostics"] = "সেন্সর ডায়াগনস্টিকস",
        ["Nav.History"] = "পারফরম্যান্স ইতিহাস",
        ["Nav.Alerts"] = "সতর্কতা",
        ["Nav.Export"] = "রিপোর্ট এক্সপোর্ট",
        ["Nav.Settings"] = "সেটিংস",
        ["Nav.About"] = "পরিচিতি",

        // Top Shell Header & Footer
        ["Header.Live"] = "লাইভ",
        ["Header.Stale"] = "পুরনো ডেটা",
        ["Header.Paused"] = "বিরতিতে",
        ["Header.Resuming"] = "টেলিমেট্রি পুনরায় চালু হচ্ছে...",
        ["Header.StatsReset"] = "পরিসংখ্যান রিসেট",
        ["Header.Sensors"] = "সেন্সর",
        ["Header.Pause"] = "বিরতি",
        ["Header.Resume"] = "চালু করুন",
        ["Header.ResetStats"] = "রিসেট",
        ["Header.Refresh"] = "রিফ্রেশ",
        ["Header.LightMode"] = "লাইট মোড",
        ["Header.DarkMode"] = "ডার্ক মোড",
        ["Header.RestartAdmin"] = "অ্যাডমিন হিসেবে রিস্টার্ট",
        ["Header.StandardMode"] = "স্ট্যান্ডার্ড মোড",
        ["Header.ElevatedMode"] = "অ্যাডমিনিস্ট্রেটর মোড",
        ["Header.OfflineNote"] = "১০০% অফলাইন · শূন্য টেলিমেট্রি",

        // All 17 Page Titles & Subtitles
        ["Page.dashboard.Title"] = "সিস্টেম হেলথ ড্যাশবোর্ড",
        ["Page.dashboard.Subtitle"] = "রিয়েল-টাইম হার্ডওয়্যার টেলিমেট্রি, হেলথ স্কোর এবং লাইভ পারফরম্যান্স সারসংক্ষেপ",
        ["Page.cpu.Title"] = "সিপিইউ (CPU) মনিটরিং",
        ["Page.cpu.Subtitle"] = "Tctl/Tdie ও CCD তাপমাত্রা, রিপোর্টেড বনাম ইফেক্টিভ ক্লক, ভোল্টেজ বনাম VID, PPT/TDC/EDC ও কোর পরিসংখ্যান",
        ["Page.gpu.Title"] = "জিপিইউ (GPU) মনিটরিং",
        ["Page.gpu.Subtitle"] = "কোর/হটস্পট/VRAM তাপমাত্রা, ক্লক, বোর্ড পাওয়ার ও লিমিট, PCIe লিংক, থ্রটলিং ও মাল্টি-জিপিইউ টেলিমেট্রি",
        ["Page.ram.Title"] = "র‍্যাম (RAM) মেমরি মনিটরিং",
        ["Page.ram.Subtitle"] = "রিয়েল-টাইম মেমরি ব্যবহার, কমিট চার্জ, স্পিড এবং SMBIOS DDR3/DDR4/DDR5 মডিউল তালিকা",
        ["Page.ssd.Title"] = "এসএসডি ও এনভিএমই স্বাস্থ্য মনিটরিং",
        ["Page.ssd.Subtitle"] = "সলিড-স্টেট লাইফটাইম পরিসংখ্যান, SMART ডায়াগনস্টিকস, তাপমাত্রা এবং রিড-অনলি পার্টিশন ম্যাপ",
        ["Page.hdd.Title"] = "এইচডিডি স্বাস্থ্য ও SMART ডায়াগনস্টিকস",
        ["Page.hdd.Subtitle"] = "হার্ড ডিস্কের লাইফটাইম কাউন্টার, সেক্টর অবস্থা, SMART অ্যাট্রিবিউট ও রিড-অনলি পার্টিশন ম্যাপ",
        ["Page.benchmark.Title"] = "স্টোরেজ পারফরম্যান্স বেঞ্চমার্ক",
        ["Page.benchmark.Subtitle"] = "নিরাপদ অস্থায়ী ফাইলে সিকোয়েন্সিয়াল ও 4K র‍্যান্ডম বেঞ্চমার্ক (ত্রুটিপূর্ণ ড্রাইভ সুরক্ষাসহ)",
        ["Page.power.Title"] = "বিদ্যুৎ ব্যবহার ও এনার্জি বিশ্লেষণ",
        ["Page.power.Subtitle"] = "পরিমাপকৃত বনাম অনুমানকৃত বিদ্যুৎ, Wh/kWh এনার্জি হিসাব, আইডল বনাম লোড এবং ট্যারিফ অনুযায়ী খরচ",
        ["Page.thermal.Title"] = "মাদারবোর্ড, তাপমাত্রা ও কুলিং",
        ["Page.thermal.Subtitle"] = "রিড-অনলি SuperIO মাদারবোর্ড তাপমাত্রা, কুলিং ফ্যান RPM, +12V/+5V/+3.3V ভোল্টেজ ও সেন্সর অনুসন্ধান",
        ["Page.battery.Title"] = "ব্যাটারি ও ইউপিএস (UPS) স্বাস্থ্য",
        ["Page.battery.Subtitle"] = "ল্যাপটপ ব্যাটারির স্বাস্থ্য, ক্ষয় হার, চার্জ রেট এবং বাহ্যিক USB/HID ইউপিএস টেলিমেট্রি",
        ["Page.hwinfo.Title"] = "সম্পূর্ণ হার্ডওয়্যার তথ্য",
        ["Page.hwinfo.Subtitle"] = "WMI ও SMBIOS ইনভেন্টরি, কম্পিউটারের আনুমানিক বয়স, উৎপাদন তারিখ ও বুট/শাটডাউন ইতিহাস",
        ["Page.diagnostics.Title"] = "হার্ডওয়্যার অ্যাক্সেস ও সেন্সর ডায়াগনস্টিকস",
        ["Page.diagnostics.Subtitle"] = "স্ট্যান্ডার্ড/অ্যাডভান্সড মোড, PawnIO ড্রাইভার অবস্থা, LHM ও smartctl সংস্করণ এবং ৮-স্তর সেন্সর ডায়াগনস্টিকস",
        ["Page.history.Title"] = "পারফরম্যান্স ইতিহাস ও লাইভ গ্রাফ",
        ["Page.history.Subtitle"] = "SQLite টাইম-সিরিজ ডেটাবেস থেকে ঘণ্টা, দিন ও সপ্তাহব্যাপী পারফরম্যান্স গ্রাফ",
        ["Page.alerts.Title"] = "কনফিগারযোগ্য সতর্কতা",
        ["Page.alerts.Subtitle"] = "সতর্কতা ও ঝুঁকিপূর্ণ সীমা নির্ধারণ, কুলডাউন সময় এবং সংরক্ষিত সতর্কতা লগ",
        ["Page.export.Title"] = "রিপোর্ট এক্সপোর্ট ও সামঞ্জস্যতা",
        ["Page.export.Subtitle"] = "অফলাইন HTML5 রিপোর্ট, CSV এক্সপোর্ট এবং সিস্টেম সামঞ্জস্যতা রিপোর্ট (ডিফল্ট প্রাইভেসি রিড্যাকশনসহ)",
        ["Page.settings.Title"] = "অ্যাপ্লিকেশন সেটিংস",
        ["Page.settings.Subtitle"] = "ভাষা, থিম, অ্যাক্সেস মোড, বিদ্যুতের মূল্য, পোলিং সময় এবং লোকাল SQLite সংরক্ষণ কনফিগার করুন",
        ["Page.about.Title"] = "SystemPulse Pro পরিচিতি ও সামঞ্জস্যতা",
        ["Page.about.Subtitle"] = "ডেভেলপার পরিচিতি, সর্বজনীন হার্ডওয়্যার সামঞ্জস্যতা রিপোর্ট, ওএস ম্যাট্রিক্স এবং ওপেন-সোর্স লাইসেন্স",

        // Dashboard
        ["Dashboard.Title"] = "সিস্টেম হেলথ ড্যাশবোর্ড",
        ["Dashboard.Subtitle"] = "রিয়েল-টাইম হার্ডওয়্যার টেলিমেট্রি, হেলথ স্কোর এবং লাইভ পারফরম্যান্স সারসংক্ষেপ",
        ["Dashboard.OverallHealth"] = "সামগ্রিক সিস্টেম স্বাস্থ্য",
        ["Dashboard.Processor"] = "প্রসেসর (CPU)",
        ["Dashboard.Graphics"] = "গ্রাফিক্স (GPU)",
        ["Dashboard.Memory"] = "সিস্টেম মেমরি (RAM)",
        ["Dashboard.PowerDraw"] = "বিদ্যুৎ খরচ",
        ["Dashboard.StorageSubsystem"] = "স্টোরেজ সাবসিস্টেম",
        ["Dashboard.ThermalsCooling"] = "তাপমাত্রা ও কুলিং",
        ["Dashboard.BatteryUpsStatus"] = "ব্যাটারি / ইউপিএস ও এসি স্ট্যাটাস",
        ["Dashboard.AgeHistory"] = "কম্পিউটারের আনুমানিক বয়স, ফার্মওয়্যার ও ব্যবহারের ইতিহাস",
        ["Dashboard.LiveUtilization"] = "রিয়েল-টাইম ব্যবহার (%)",
        ["Dashboard.LiveThermals"] = "লাইভ তাপমাত্রা টেলিমেট্রি",
        ["Dashboard.DetectedDrives"] = "শনাক্তকৃত স্টোরেজ ড্রাইভ",
        ["Dashboard.HealthNotices"] = "স্বাস্থ্য ডায়াগনস্টিকস ও সেন্সর নোটিশ",

        // CPU View
        ["Cpu.PackageTemp"] = "প্যাকেজ তাপমাত্রা (TCTL/TDIE)",
        ["Cpu.PackagePower"] = "প্যাকেজ পাওয়ার",
        ["Cpu.ReportedClock"] = "রিপোর্টেড ক্লক",
        ["Cpu.CoreVoltage"] = "কোর ভোল্টেজ (প্রকৃত)",
        ["Cpu.SiliconSection"] = "সিলিকন পাওয়ার / কারেন্ট টেলিমেট্রি (PPT / TDC / EDC) ও CCD তাপমাত্রা",
        ["Cpu.LiveUtilization"] = "লাইভ সিপিইউ ব্যবহার",
        ["Cpu.PerCoreTitle"] = "প্রতি-কোর টেলিমেট্রি (লোড, রিপোর্টেড বনাম ইফেক্টিভ ক্লক, তাপমাত্রা ও VID)",
        ["Cpu.AdvancedSensors"] = "অ্যাডভান্সড সিপিইউ সেন্সর টেবিল (বর্তমান / সর্বনিম্ন / গড় / সর্বোচ্চ)",

        // GPU View
        ["Gpu.Thermals"] = "কোর / হটস্পট / VRAM তাপমাত্রা",
        ["Gpu.ClocksVoltage"] = "ক্লক ও ভোল্টেজ",
        ["Gpu.BoardPower"] = "বোর্ড পাওয়ার",
        ["Gpu.VramUsage"] = "VRAM ব্যবহার",
        ["Gpu.LiveUtilization"] = "প্রাথমিক জিপিইউ লাইভ ব্যবহার",

        // RAM View
        ["Ram.UsedTotal"] = "ব্যবহৃত / মোট মেমরি",
        ["Ram.Available"] = "অবশিষ্ট ফিজিক্যাল মেমরি",
        ["Ram.SpeedThermal"] = "স্পিড ও তাপমাত্রা",
        ["Ram.TrendTitle"] = "মেমরি ব্যবহারের ধারা (%)",
        ["Ram.ModulesTitle"] = "ইনস্টলকৃত ফিজিক্যাল মেমরি মডিউল (SMBIOS / WMI)",

        // SSD & HDD Views
        ["Ssd.DetectedTitle"] = "শনাক্তকৃত NVMe ও SATA সলিড-স্টেট ড্রাইভ",
        ["Ssd.RefreshButton"] = "SMART ও পার্টিশন রিফ্রেশ",
        ["Ssd.LifetimeTitle"] = "SSD / NVMe লাইফটাইম পরিসংখ্যান",
        ["Ssd.PartitionTitle"] = "ডিস্ক পার্টিশন ম্যাপ ও জ্যামিতি (রিড-অনলি)",
        ["Ssd.SmartTableTitle"] = "SMART স্বাস্থ্য অ্যাট্রিবিউট",
        ["Hdd.InspectorTitle"] = "এইচডিডি স্বাস্থ্য ও ইউনিভার্সাল SMART ইন্সপেক্টর",
        ["Hdd.ScanButton"] = "SMART স্ক্যান",
        ["Hdd.LifetimeTitle"] = "ড্রাইভ লাইফটাইম ও যান্ত্রিক ক্ষয় পরিসংখ্যান",

        // Benchmark View
        ["Benchmark.Title"] = "স্টোরেজ পারফরম্যান্স বেঞ্চমার্ক",
        ["Benchmark.Subtitle"] = "নিরাপদ অস্থায়ী ফাইলে সিকোয়েন্সিয়াল ও 4K র‍্যান্ডম বেঞ্চমার্ক (ত্রুটিপূর্ণ ড্রাইভ সুরক্ষাসহ)",
        ["Benchmark.UnhealthyTitle"] = "SMART নিরাপত্তা সুরক্ষা সক্রিয় — ত্রুটিপূর্ণ ড্রাইভে বেঞ্চমার্ক বন্ধ রাখা হয়েছে",
        ["Benchmark.ConfigTitle"] = "বেঞ্চমার্ক কনফিগারেশন",
        ["Benchmark.TargetDrive"] = "টার্গেট ড্রাইভ",
        ["Benchmark.ScratchSize"] = "টেস্ট ফাইল সাইজ (MB)",
        ["Benchmark.Duration"] = "সময়কাল / ধাপ (সেকেন্ড)",
        ["Benchmark.Preset"] = "ওয়ার্কলোড প্রিসেট",
        ["Benchmark.ReadOnlyCheck"] = "শুধুমাত্র রিড মোড (SSD রাইট ক্ষয় শূন্য)",
        ["Benchmark.StartButton"] = "নিরাপদ বেঞ্চমার্ক শুরু করুন",
        ["Benchmark.CancelButton"] = "বাতিল করুন",
        ["Benchmark.PhaseTitle"] = "ধাপভিত্তিক ফলাফল (থ্রুপুট, IOPS ও ল্যাটেন্সি)",
        ["Benchmark.HistoryTitle"] = "সংরক্ষিত বেঞ্চমার্ক ইতিহাস (SQLite)",

        // Power View
        ["Power.MeasuredCard"] = "১. পরিমাপকৃত কম্পোনেন্ট পাওয়ার",
        ["Power.EstimatedCard"] = "২. অনুমানকৃত সিস্টেম পাওয়ার",
        ["Power.WallCard"] = "৩. পরিমাপকৃত ওয়াল / পিএসইউ পাওয়ার",
        ["Power.EnergySection"] = "সেশন এনার্জি হিসাব (Wh / kWh) ও বিদ্যুতের খরচ",
        ["Power.ResetEnergy"] = "সেশন এনার্জি রিসেট",
        ["Power.ApplyTariff"] = "ট্যারিফ প্রয়োগ করুন",
        ["Power.TimelineTitle"] = "বিদ্যুৎ খরচের টাইমলাইন (ওয়াট)",
        ["Power.DailyHistory"] = "দৈনিক বিদ্যুৎ ব্যবহারের ইতিহাস (SQLite)",
        ["Power.RailsTitle"] = "শনাক্তকৃত পাওয়ার রেল (প্যারেন্ট ও সাব-রেল পৃথক)",

        // Thermal & Motherboard View
        ["Thermal.PeakTemp"] = "সর্বোচ্চ সিস্টেম তাপমাত্রা",
        ["Thermal.AvgCpuGpu"] = "গড় সিপিইউ / জিপিইউ তাপমাত্রা",
        ["Thermal.ActiveFans"] = "সক্রিয় কুলিং ফ্যান",
        ["Thermal.SuperIoSection"] = "মাদারবোর্ড ও SuperIO সেন্সর (শুধুমাত্র রিড-অনলি)",
        ["Thermal.ProbesTitle"] = "তাপমাত্রা প্রোব (সর্বনিম্ন / গড় / সর্বোচ্চ · উৎস ও নির্ভরযোগ্যতা)",
        ["Thermal.FansTitle"] = "কুলিং ফ্যান ট্যাকোমিটার ও PWM ডিউটি (রিড-অনলি)",
        ["Thermal.VoltagesTitle"] = "মাদারবোর্ড ও সিলিকন ভোল্টেজ রেল (রিড-অনলি)",

        // Battery & UPS View
        ["Battery.Capacity"] = "ক্যাপাসিটি মেট্রিক্স",
        ["Battery.Electrical"] = "বৈদ্যুতিক টেলিমেট্রি",
        ["Battery.Longevity"] = "আয়ুষ্কাল ও তাপমাত্রা",

        // Hardware Info View
        ["HwInfo.RefreshButton"] = "ইনভেন্টরি রিফ্রেশ",
        ["HwInfo.AgeSection"] = "কম্পিউটারের আনুমানিক বয়স, ফার্মওয়্যার ও ব্যবহারের ইতিহাস",
        ["HwInfo.BootHistory"] = "সিস্টেম বুট ও শাটডাউন ইতিহাস (Windows Event Log)",
        ["HwInfo.InventoryTitle"] = "সম্পূর্ণ WMI ও SMBIOS হার্ডওয়্যার ইনভেন্টরি",

        // Diagnostics View
        ["Diag.RefreshButton"] = "ডায়াগনস্টিকস রিফ্রেশ",
        ["Diag.ExportButton"] = "ডায়াগনস্টিক রিপোর্ট এক্সপোর্ট...",
        ["Diag.ModeSection"] = "হার্ডওয়্যার অ্যাক্সেস মোড",
        ["Diag.StandardBtn"] = "স্ট্যান্ডার্ড মোড ব্যবহার করুন",
        ["Diag.AdvancedBtn"] = "অ্যাডভান্সড মোড চালু করুন",
        ["Diag.MatrixTitle"] = "সেন্সর প্রাপ্যতা ও মূল-কারণ ডায়াগনস্টিকস (৮-স্তর মডেল)",
        ["Diag.TestSmartBtn"] = "smartctl পরীক্ষা করুন",

        // History & Alerts Views
        ["History.TimeWindow"] = "সময়সীমা:",
        ["History.ReloadBtn"] = "ইতিহাস রিলোড",
        ["History.UtilTitle"] = "ঐতিহাসিক ব্যবহার — CPU, RAM ও GPU (%)",
        ["History.TempTitle"] = "ঐতিহাসিক তাপমাত্রা — CPU, GPU ও স্টোরেজ (°C)",
        ["History.PowerTitle"] = "ঐতিহাসিক বিদ্যুৎ খরচ (ওয়াট)",
        ["Alerts.RulesTitle"] = "সতর্কতা থ্রেশহোল্ড নিয়মাবলি",
        ["Alerts.ResetBtn"] = "ডিফল্ট রিসেট",
        ["Alerts.SaveBtn"] = "নিয়ম সংরক্ষণ করুন",
        ["Alerts.AckAllBtn"] = "সব নিশ্চিত করুন",
        ["Alerts.ClearBtn"] = "লগ মুছুন",

        // Settings View
        ["Settings.Title"] = "অ্যাপ্লিকেশন সেটিংস",
        ["Settings.Subtitle"] = "ভাষা, থিম, অ্যাক্সেস মোড, বিদ্যুতের মূল্য, পোলিং সময় এবং লোকাল SQLite সংরক্ষণ কনফিগার করুন",
        ["Settings.AppearanceSection"] = "থিম, ভাষা, অ্যাক্সেস মোড এবং টেলিমেট্রি পছন্দসমূহ",
        ["Settings.LanguageLabel"] = "ইন্টারফেস ভাষা",
        ["Settings.ThemeLabel"] = "অ্যাপ্লিকেশন থিম",
        ["Settings.TempUnitLabel"] = "তাপমাত্রার একক",
        ["Settings.AccessModeLabel"] = "পছন্দের অ্যাক্সেস মোড",
        ["Settings.PollingLabel"] = "পোলিং ব্যবধান (মিলিসেকেন্ড)",
        ["Settings.TariffSection"] = "বিদ্যুতের ট্যারিফ ও এনার্জি খরচ অনুমান",
        ["Settings.ToolsSection"] = "সহায়ক কমান্ড-লাইন টুলস (ঐচ্ছিক কাস্টম পাথ)",
        ["Settings.EnvSection"] = "রানটাইম পরিবেশ ও নিরাপত্তা ডায়াগনস্টিকস",
        ["Settings.RedactExportsCheck"] = "শেয়ার করা রিপোর্টে সিরিয়াল নম্বর, কম্পিউটারের নাম ও ইউজার পাথ গোপন করুন (প্রস্তাবিত)",
        ["Settings.SaveButton"] = "সেটিংস সংরক্ষণ করুন",

        // Export View
        ["Export.Title"] = "রিপোর্ট এক্সপোর্ট ও সামঞ্জস্যতা",
        ["Export.Subtitle"] = "অফলাইন HTML5 রিপোর্ট, CSV এক্সপোর্ট এবং সিস্টেম সামঞ্জস্যতা রিপোর্ট (ডিফল্ট প্রাইভেসি রিড্যাকশনসহ)",
        ["Export.PrivacyToggle"] = "প্রাইভেসি রিড্যাকশন চালু (সিরিয়াল নম্বর, হোস্টনেম, MAC ঠিকানা ও ইউজার পাথ গোপন করে)",
        ["Export.HtmlBtn"] = "HTML রিপোর্ট এক্সপোর্ট...",
        ["Export.CompatButton"] = "সামঞ্জস্যতা রিপোর্ট এক্সপোর্ট...",
        ["Export.SnapshotBtn"] = "স্ন্যাপশট CSV এক্সপোর্ট...",
        ["Export.HistoryBtn"] = "ইতিহাস CSV এক্সপোর্ট...",
        ["Export.StatusTitle"] = "এক্সপোর্ট অবস্থা",
        ["Export.OpenLastBtn"] = "সর্বশেষ এক্সপোর্ট ফাইল খুলুন",

        // About View
        ["About.Title"] = "SystemPulse Pro পরিচিতি ও সামঞ্জস্যতা",
        ["About.Subtitle"] = "ডেভেলপার পরিচিতি, সর্বজনীন হার্ডওয়্যার সামঞ্জস্যতা রিপোর্ট, ওএস ম্যাট্রিক্স এবং ওপেন-সোর্স লাইসেন্স",
        ["About.DeveloperSection"] = "ডেভেলপার ও অফিশিয়াল অ্যাপ্লিকেশন পরিচয়",
        ["About.ContactSection"] = "ডেভেলপার যোগাযোগ লিংক (ঐচ্ছিক — ডিফল্ট খালি)",
        ["About.SaveContactButton"] = "যোগাযোগ তথ্য সংরক্ষণ",
        ["About.CompatibilitySection"] = "আপনার কম্পিউটারের হার্ডওয়্যার সামঞ্জস্যতা প্রোফাইল",
        ["About.OsMatrixSection"] = "যাচাইকৃত অপারেটিং সিস্টেম ও আর্কিটেকচার সামঞ্জস্যতা ম্যাট্রিক্স",
        ["About.ThirdPartySection"] = "থার্ড-পার্টি লাইব্রেরি ও ওপেন-সোর্স কৃতজ্ঞতা",
        ["About.GenerateCompatReport"] = "সামঞ্জস্যতা রিপোর্ট এক্সপোর্ট...",
        ["About.RefreshCompat"] = "হার্ডওয়্যার সক্ষমতা পুনরায় যাচাই করুন",

        // Splash & Common
        ["Splash.Initializing"] = "হার্ডওয়্যার ও টেলিমেট্রি সক্ষমতা শনাক্ত করা হচ্ছে...",
        ["Common.NotAvailable"] = "N/A",
        ["Common.ReadOnlyOffline"] = "রিড-অনলি · ১০০% অফলাইন · শূন্য টেলিমেট্রি",

        // Header Permission Status Indicators & Tooltips
        ["PermStatus.StandardMode"] = "স্ট্যান্ডার্ড মোড",
        ["PermStatus.AdvancedModeActive"] = "অ্যাডভান্সড মোড সক্রিয়",
        ["PermStatus.AdministratorAccessRequired"] = "অ্যাডমিনিস্ট্রেটর অনুমতি প্রয়োজন",
        ["PermStatus.OptionalDriverMissing"] = "ঐচ্ছিক ড্রাইভার অনুপস্থিত",
        ["PermStatus.PartialHardwareAccess"] = "আংশিক হার্ডওয়্যার অ্যাক্সেস",
        ["PermStatus.DriverBlockedOrUnavailable"] = "ড্রাইভার ব্লক বা অনুপলব্ধ",

        ["PermStatus.Tooltip.StandardMode"] = "সাধারণ ইউজার অনুমতিতে চলছে। মৌলিক CPU, GPU, RAM, স্টোরেজ, SMART, পার্টিশন ও কম্পিউটারের বয়স মনিটরিং স্বাভাবিকভাবে কাজ করছে। ঐচ্ছিক অ্যাডমিনিস্ট্রেটর সুবিধা দেখতে ক্লিক করুন।",
        ["PermStatus.Tooltip.AdvancedModeActive"] = "অ্যাডমিনিস্ট্রেটর অনুমতি এবং স্বাক্ষরিত PawnIO ড্রাইভারসহ সক্রিয়। সমর্থিত লো-লেভেল CPU, মাদারবোর্ড ও ফ্যান সেন্সর চালু রয়েছে। হার্ডওয়্যারে অনুপস্থিত সেন্সর N/A দেখায়।",
        ["PermStatus.Tooltip.AdministratorAccessRequired"] = "এই পিসিতে অতিরিক্ত হার্ডওয়্যার সেন্সর দেখার জন্য অ্যাডমিনিস্ট্রেটর অনুমতি প্রয়োজন। অ্যাডভান্সড হার্ডওয়্যার অ্যাক্সেস প্যানেল খুলতে ক্লিক করুন।",
        ["PermStatus.Tooltip.OptionalDriverMissing"] = "ঐচ্ছিক স্বাক্ষরিত PawnIO কার্নেল ড্রাইভার ইনস্টল করা নেই। লো-লেভেল CPU MSR/SMU ও মাদারবোর্ড SuperIO সেন্সরের জন্য অ্যাডমিনিস্ট্রেটর অনুমতির পাশাপাশি PawnIO প্রয়োজন।",
        ["PermStatus.Tooltip.PartialHardwareAccess"] = "অ্যাডমিনিস্ট্রেটর মোড চালু আছে, তবে কিছু লো-লেভেল সেন্সর বা SMART প্রোব আংশিক অ্যাক্সেস বা রিড ত্রুটি দেখাচ্ছে। বিস্তারিত জানতে সেন্সর ডায়াগনস্টিকস খুলুন।",
        ["PermStatus.Tooltip.DriverBlockedOrUnavailable"] = "PawnIO কার্নেল ড্রাইভার ব্লক, বন্ধ বা অনুপলব্ধ রয়েছে। Secure Boot, HVCI বা Defender বন্ধ না করেই সেন্সর ডায়াগনস্টিকস পরীক্ষা করুন।",
        ["PermStatus.ClickToTogglePanel"] = "কেন্দ্রীয় হার্ডওয়্যার অ্যাক্সেস প্যানেল খুলতে বা বন্ধ করতে ক্লিক করুন।",

        // Right-Side Advanced Hardware Access Panel
        ["AccessPanel.Title"] = "অ্যাডভান্সড হার্ডওয়্যার মনিটরিং আনলক করুন",
        ["AccessPanel.Intro"] = "SystemPulse Pro ডিফল্টভাবে স্ট্যান্ডার্ড মোডে কাজ করে। প্রয়োজনীয় স্বাক্ষরিত ড্রাইভার ও হার্ডওয়্যার সমর্থন থাকলে অ্যাডমিনিস্ট্রেটর অনুমতি অতিরিক্ত লো-লেভেল সেন্সর আনলক করতে পারে।",
        ["AccessPanel.CurrentStateLabel"] = "এই কম্পিউটারে শনাক্তকৃত অবস্থা",
        ["AccessPanel.PrivilegeLabel"] = "অনুমতি:",
        ["AccessPanel.DriverLabel"] = "PawnIO ড্রাইভার:",
        ["AccessPanel.PrivilegeAdmin"] = "অ্যাডমিনিস্ট্রেটর",
        ["AccessPanel.PrivilegeStandard"] = "সাধারণ ইউজার",

        ["AccessPanel.GroupAdvancedTitle"] = "অ্যাডমিনিস্ট্রেটর অ্যাক্সেসসহ",
        ["AccessPanel.GroupAdvancedHint"] = "প্রকৃত সেন্সর প্রাপ্যতা আপনার CPU, মাদারবোর্ড ফার্মওয়্যার ও PawnIO ড্রাইভারের ওপর নির্ভর করে।",
        ["AccessPanel.Adv.CpuTemp"] = "অ্যাডভান্সড সিপিইউ (CPU) তাপমাত্রা মনিটরিং",
        ["AccessPanel.Adv.CpuPower"] = "সিপিইউ প্যাকেজ ও প্রতি-কোর বিদ্যুৎ পরিমাপ",
        ["AccessPanel.Adv.CpuVoltClock"] = "সমর্থিত সিপিইউ ভোল্টেজ ও ক্লক সেন্সর",
        ["AccessPanel.Adv.MbTempVolt"] = "মাদারবোর্ডের তাপমাত্রা ও ভোল্টেজ সেন্সর",
        ["AccessPanel.Adv.Fans"] = "সিপিইউ ও কেসিং ফ্যানের গতি (RPM) মনিটরিং",
        ["AccessPanel.Adv.LowLevelDiag"] = "সমর্থিত লো-লেভেল হার্ডওয়্যার ডায়াগনস্টিকস",
        ["AccessPanel.Adv.Additional"] = "প্রযোজ্য ক্ষেত্রে অতিরিক্ত হার্ডওয়্যার সেন্সর",

        ["AccessPanel.GroupStandardTitle"] = "অ্যাডমিনিস্ট্রেটর অ্যাক্সেস ছাড়াই",
        ["AccessPanel.Std.Compute"] = "মৌলিক সিপিইউ, জিপিইউ ও র‍্যাম মনিটরিং",
        ["AccessPanel.Std.Smart"] = "সমর্থিত এসএসডি/এইচডিডি স্বাস্থ্য ও SMART তথ্য",
        ["AccessPanel.Std.PohCycles"] = "প্রাপ্য ক্ষেত্রে ডিস্ক পাওয়ার-অন ঘণ্টা ও পাওয়ার সাইকেল গণনা",
        ["AccessPanel.Std.Partitions"] = "স্টোরেজ তথ্য এবং GPT/MBR পার্টিশন ম্যাপ",
        ["AccessPanel.Std.Age"] = "কম্পিউটারের আনুমানিক বয়স নির্ণয়",
        ["AccessPanel.Std.Reports"] = "মৌলিক সিস্টেম রিপোর্ট, ইতিহাস ও সতর্কতা",

        // Dynamic Capability Badges
        ["AccessPanel.Badge.Active"] = "সক্রিয়",
        ["AccessPanel.Badge.Partial"] = "আংশিক",
        ["AccessPanel.Badge.RequiresAdmin"] = "অ্যাডমিন প্রয়োজন",
        ["AccessPanel.Badge.DriverMissing"] = "ড্রাইভার নেই",
        ["AccessPanel.Badge.NeedsAdminDriver"] = "অ্যাডমিন + ড্রাইভার",
        ["AccessPanel.Badge.DriverBlocked"] = "ব্লকড",
        ["AccessPanel.Badge.HwDependent"] = "হার্ডওয়্যার নির্ভর",

        // Privacy & Data Safety Notice
        ["AccessPanel.SafetyTitle"] = "গোপনীয়তা ও ডেটা নিরাপত্তা বিজ্ঞপ্তি",
        ["AccessPanel.Safety.ReadOnly"] = "হার্ডওয়্যার মনিটরিং সম্পূর্ণভাবে রিড-অনলি (শুধুমাত্র পাঠযোগ্য) হিসেবে নকশা করা।",
        ["AccessPanel.Safety.Purpose"] = "সমর্থিত লো-লেভেল হার্ডওয়্যার মনিটরিংয়ের জন্যই অ্যাডমিনিস্ট্রেটর অ্যাক্সেস চাওয়া হয়।",
        ["AccessPanel.Safety.NoModify"] = "অ্যাডভান্সড মোড চালু করলে ডিস্ক ফরম্যাট হয় না, ব্যক্তিগত ফাইল মুছে যায় না, পার্টিশন নষ্ট হয় না, BIOS সেটিংস বদলায় না বা হার্ডওয়্যার কনফিগারেশন পরিবর্তন হয় না।",
        ["AccessPanel.Safety.NoUpload"] = "কোনো ব্যক্তিগত তথ্য বা হার্ডওয়্যার টেলিমেট্রি কোথাও আপলোড করা হয় না।",
        ["AccessPanel.Safety.Benchmarks"] = "ডিস্ক বেঞ্চমার্ক আলাদা এবং কেবল ব্যবহারকারীর স্পষ্ট নির্দেশেই শুরু হয়।",
        ["AccessPanel.Safety.UnhealthyBlocked"] = "অসুস্থ বা ত্রুটিপূর্ণ ড্রাইভে ভারী ডিস্ক পরীক্ষা বন্ধ রাখা হয়।",
        ["AccessPanel.Safety.DriverApproval"] = "ঐচ্ছিক ড্রাইভার ইনস্টলেশনের জন্য আলাদাভাবে ব্যবহারকারীর সম্মতি প্রয়োজন।",
        ["AccessPanel.Safety.RiskCaveat"] = "স্বচ্ছতা নোট: যদিও মনিটরিং রিড-অনলি এবং অফিশিয়াল স্বাক্ষরিত ড্রাইভার ব্যবহৃত হয়, অ্যাডমিনিস্ট্রেটর সফটওয়্যার ও কার্নেল ড্রাইভার উচ্চতর সিস্টেম সুবিধায় চলে এবং সম্পূর্ণ ঝুঁকিশূন্য হওয়ার নিশ্চয়তা দেওয়া যায় না।",

        // Panel Action Buttons & Inline Learn More
        ["AccessPanel.Btn.EnableAdvanced"] = "অ্যাডভান্সড মোড চালু করুন",
        ["AccessPanel.Btn.ContinueStandard"] = "স্ট্যান্ডার্ড মোডে চালিয়ে যান",
        ["AccessPanel.Btn.LearnMore"] = "আরও জানুন",
        ["AccessPanel.Btn.HideDetails"] = "বিস্তারিত লুকান",
        ["AccessPanel.Btn.DontShowAgain"] = "আর দেখাবেন না",
        ["AccessPanel.Btn.OpenDiagnostics"] = "সেন্সর ডায়াগনস্টিকস খুলুন",
        ["AccessPanel.Btn.ReopenPanel"] = "অ্যাডভান্সড হার্ডওয়্যার অ্যাক্সেস প্যানেল খুলুন",
        ["AccessPanel.LearnMoreText"] = "SystemPulse Pro ডিফল্টভাবে স্ট্যান্ডার্ড মোডে চালু হয় এবং কখনোই স্বয়ংক্রিয়ভাবে UAC দেখায় না। 'অ্যাডভান্সড মোড চালু করুন' বাটনে ক্লিক করলে Windows UAC অনুমতি চাইবে এবং আপনার সেটিংস, বর্তমান পেজ, ইতিহাস ও পোর্টেবল মোড অক্ষুণ্ণ রেখে পুনরায় চালু হবে। স্বাক্ষরিত PawnIO ড্রাইভার না থাকলে অফিশিয়াল প্যাকেজ যাচাই ও ইনস্টলের আগে আলাদা অনুমতি চাওয়া হবে। Secure Boot, HVCI বা Defender কখনোই বন্ধ করা হয় না।",
        ["AccessPanel.Notice.UacCancelled"] = "Windows UAC অনুমতি বাতিল বা প্রত্যাখ্যান করা হয়েছে। বারবার প্রম্পট ছাড়াই স্ট্যান্ডার্ড মোডে স্বাভাবিকভাবে চলছে।",
        ["AccessPanel.Notice.AlreadyActive"] = "এই কম্পিউটারে অ্যাডভান্সড মোড ইতোমধ্যেই সক্রিয় ও কার্যকর রয়েছে।",
        ["AccessPanel.Notice.PawnIoMissing"] = "অফিশিয়াল স্বাক্ষরিত PawnIO ড্রাইভার ইনস্টল করা নেই। এগিয়ে যেতে নিচের সমন্বিত ড্রাইভার সেটআপ পর্যালোচনা ও অনুমোদন করুন।",
        ["AccessPanel.Notice.PawnIoInstalled"] = "অফিশিয়াল স্বাক্ষরিত PawnIO ড্রাইভার ইনস্টল ও যাচাই সম্পন্ন হয়েছে। অ্যাডভান্সড মোড প্রস্তুত।",
        ["AccessPanel.Notice.PawnIoBlocked"] = "PawnIO ড্রাইভার ব্লক বা অনুপলব্ধ রয়েছে। Windows নিরাপত্তা সেটিংস পরিবর্তন না করেই সেন্সর ডায়াগনস্টিকস দেখুন।",

        // Integrated In-App PawnIO Driver Setup Workflow
        ["DriverSetup.ApprovalTitle"] = "অফিশিয়াল স্বাক্ষরিত ড্রাইভার সেটআপ অনুমোদন করুন",
        ["DriverSetup.ApprovalSubtitle"] = "এই কম্পিউটারে PawnIO (v2.2.0) ইনস্টল নেই। অ্যাডভান্সড মোডের জন্য SystemPulse Pro স্বয়ংক্রিয়ভাবে অফিশিয়াল স্বাক্ষরিত ড্রাইভার সংগ্রহ, যাচাই এবং নীরবে ইনস্টল করতে পারে।",
        ["DriverSetup.DetailVerify"] = "নিরাপত্তা যাচাই: চালানোর আগে স্বয়ংক্রিয় SHA-256 চেকসাম ও Windows Authenticode স্বাক্ষর যাচাই করা হয়।",
        ["DriverSetup.DetailSilent"] = "নীরব ইনস্টলেশন: অতিরিক্ত ইনস্টলার উইন্ডো ছাড়াই ব্যাকগ্রাউন্ডে ইনস্টল হবে এবং অগ্রগতি এখানেই দেখা যাবে।",
        ["DriverSetup.DetailSecurity"] = "সুরক্ষা অক্ষুণ্ণ: কেবল স্ট্যান্ডার্ড Windows UAC ব্যবহৃত হয়; UAC, ড্রাইভার সিগনেচার, Secure Boot, Memory Integrity বা Windows Defender কখনোই বাইপাস করা হয় না।",
        ["DriverSetup.DetailRisk"] = "স্বচ্ছতা: কার্নেল ড্রাইভার উচ্চতর সিস্টেম সুবিধায় চলে এবং আপনার স্পষ্ট সম্মতি প্রয়োজন।",
        ["DriverSetup.BtnApproveInstall"] = "অনুমোদন ও ড্রাইভার ইনস্টল করুন",
        ["DriverSetup.BtnCancel"] = "বাতিল করুন",
        ["DriverSetup.ProgressTitle"] = "সমন্বিত ড্রাইভার সেটআপ চলছে",
        ["DriverSetup.NoticeCancelled"] = "ড্রাইভার ইনস্টলেশন বাতিল করা হয়েছে। স্ট্যান্ডার্ড মোডে স্বাভাবিকভাবে চলছে।",
        ["DriverSetup.NoticeSuccess"] = "অফিশিয়াল স্বাক্ষরিত PawnIO ড্রাইভার যাচাইকৃত ও সক্রিয়। অ্যাডভান্সড মোড চালু হয়েছে!",

        // Settings & Diagnostics Reopen Controls (Single Source of Truth — No Competing Activation Workflows)
        ["Settings.ShowAccessPanelOnStartup"] = "স্ট্যান্ডার্ড মোডে চালুর পর হার্ডওয়্যার অ্যাক্সেস প্যানেল দেখান",
        ["Settings.ReopenAccessPanelBtn"] = "হার্ডওয়্যার অ্যাক্সেস প্যানেল খুলুন",
        ["Settings.AccessStatusSection"] = "হার্ডওয়্যার অ্যাক্সেস অবস্থা",
        ["Diag.ReopenAccessPanelBtn"] = "হার্ডওয়্যার অ্যাক্সেস প্যানেল খুলুন",
        ["Diag.AccessStatusHint"] = "অ্যাডভান্সড মোড সক্রিয়করণ ও ঐচ্ছিক স্বাক্ষরিত PawnIO সেটআপ কেন্দ্রীয়ভাবে হার্ডওয়্যার অ্যাক্সেস প্যানেল থেকে পরিচালিত হয়।",
        ["AccessPanel.ActiveBannerTitle"] = "অ্যাডভান্সড মোড সক্রিয়",
        ["AccessPanel.ActiveBannerDetail"] = "অ্যাডমিনিস্ট্রেটর অ্যাক্সেস ও স্বাক্ষরিত PawnIO চালু রয়েছে। সমর্থিত লো-লেভেল সেন্সর সক্রিয়।",
        ["AccessPanel.Btn.Close"] = "বন্ধ করুন",
        ["Dashboard.CoreResources"] = "মূল ব্যবহার ও তাপমাত্রা",
        ["Dashboard.StorageHealthTitle"] = "স্টোরেজ হেলথ সারসংক্ষেপ",
        ["Dashboard.WarningsTitle"] = "হার্ডওয়্যার সতর্কতা",
        ["Dashboard.NoWarnings"] = "কোনো সক্রিয় হার্ডওয়্যার সতর্কতা নেই।",
        ["Dashboard.AccessModeLabel"] = "অ্যাক্সেস মোড",
        ["Dashboard.LimitedEvidenceHint"] = "স্কোরের জন্য পর্যাপ্ত তাপমাত্রা/SMART তথ্য প্রয়োজন",

        // Official Developer Profile Card
        ["DevProfile.CardTitle"] = "ডেভেলপার পরিচিতি",
        ["DevProfile.DeveloperLabel"] = "ডেভেলপার",
        ["DevProfile.EmailLabel"] = "ইমেইল",
        ["DevProfile.CountryLabel"] = "দেশ",
        ["DevProfile.UniversityLabel"] = "বিশ্ববিদ্যালয়",
        ["DevProfile.DepartmentLabel"] = "একাডেমিক বিভাগ",
        ["DevProfile.StatusLabel"] = "একাডেমিক অবস্থান",
        ["DevProfile.CopyrightLabel"] = "কপিরাইট",
        ["DevProfile.Description"] = "Md. Arafat Islam কর্তৃক নির্মিত — ইউনাইটেড ইন্টারন্যাশনাল ইউনিভার্সিটি (UIU), বাংলাদেশের কম্পিউটার সায়েন্স অ্যান্ড ইঞ্জিনিয়ারিং (CSE) বিভাগের শিক্ষার্থী।",
        ["DevProfile.AffiliationNotice"] = "এটি Md. Arafat Islam-এর একটি স্বাধীন শিক্ষার্থী প্রকল্প। United International University (UIU) শুধুমাত্র ডেভেলপারের একাডেমিক পরিচিতি হিসেবে উল্লেখিত; বিশ্ববিদ্যালয়টি এই সফটওয়্যারের মালিক, স্পনসর বা আনুষ্ঠানিক অনুমোদনকারী নয়।",
        ["DevProfile.CopyEmailBtn"] = "ইমেইল কপি করুন",
        ["DevProfile.ContactBtn"] = "ডেভেলপারের সাথে যোগাযোগ",
        ["DevProfile.EmailCopied"] = "ডেভেলপার ইমেইল ক্লিপবোর্ডে কপি হয়েছে: iamarafatislam41@gmail.com",
        ["DevProfile.MailOpened"] = "আপনার ডিফল্ট ইমেইল অ্যাপ খোলা হয়েছে। কোনো হার্ডওয়্যার রিপোর্ট বা ব্যক্তিগত তথ্য স্বয়ংক্রিয়ভাবে পাঠানো হয় না।",
        ["DevProfile.MailFailed"] = "ইমেইল অ্যাপ স্বয়ংক্রিয়ভাবে খোলা যায়নি। আপনি সরাসরি iamarafatislam41@gmail.com কপি করে যোগাযোগ করতে পারেন।",
        ["DevProfile.PrivacyNote"] = "যোগাযোগ বাটনে ক্লিক করলে কেবল আপনার লোকাল ইমেইল অ্যাপ একটি খালি বার্তাসহ খোলে — কোনো হার্ডওয়্যার রিপোর্ট বা ব্যক্তিগত তথ্য স্বয়ংক্রিয়ভাবে পাঠানো হয় না।",

        // Progressive Disclosure Tabs, Expandable Sections, Copy/Privacy & Units
        ["Ui.Tab.Overview"] = "সারসংক্ষেপ",
        ["Ui.Tab.Details"] = "বিবরণ ও লাইফটাইম",
        ["Ui.Tab.Partitions"] = "পার্টিশন ম্যাপ",
        ["Ui.Tab.SmartTechnical"] = "SMART ও টেকনিক্যাল",
        ["Ui.Tab.PerCore"] = "প্রতি-কোর টেলিমেট্রি",
        ["Ui.Tab.RawSensors"] = "টেকনিক্যাল সেন্সর",
        ["Ui.Tab.Temperatures"] = "তাপমাত্রা",
        ["Ui.Tab.CoolingFans"] = "কুলিং ফ্যান",
        ["Ui.Tab.VoltageRails"] = "ভোল্টেজ ও SuperIO",
        ["Ui.Tab.EnergyOverview"] = "গ্রাফ ও বিদ্যুৎ খরচ",
        ["Ui.Tab.PowerRails"] = "পাওয়ার রেইল",
        ["Ui.Tab.DailyEnergy"] = "৩০-দিনের বিদ্যুৎ ইতিহাস",
        ["Ui.Tab.AgeHistory"] = "সিস্টেমের বয়স ও বুট ইতিহাস",
        ["Ui.Tab.WmiInventory"] = "WMI / SMBIOS ইনভেন্টরি",
        ["Ui.Tab.SensorMatrix"] = "সেন্সর প্রাপ্যতা তালিকা",
        ["Ui.Tab.DriversTools"] = "ড্রাইভার, নিরাপত্তা ও টুলস",
        ["Ui.Tab.PhaseBreakdown"] = "ফলাফল ও ল্যাটেন্সি",
        ["Ui.Tab.BenchmarkHistory"] = "বেঞ্চমার্ক ইতিহাস",
        ["Ui.Tab.AlertEvents"] = "সতর্কতা ইভেন্ট লগ",
        ["Ui.Tab.AlertRules"] = "সতর্কতা নিয়মাবলী",
        ["Ui.Tab.CompatProfile"] = "সিস্টেম সামঞ্জস্যতা",
        ["Ui.Tab.OsMatrix"] = "ওএস সাপোর্ট ম্যাট্রিক্স",
        ["Ui.Tab.ThirdParty"] = "থার্ড-পার্টি লাইসেন্স",
        ["Ui.Tab.AllCharts"] = "সব চার্ট",
        ["Ui.Tab.Utilization"] = "ব্যবহার",
        ["Ui.Tab.Thermals"] = "তাপমাত্রা",
        ["Ui.Tab.Power"] = "বিদ্যুৎ",
        ["Ui.Btn.CopyTable"] = "টেবিল কপি",
        ["Ui.Btn.RevealSerial"] = "সিরিয়াল দেখান",
        ["Ui.Btn.HideSerial"] = "সিরিয়াল লুকান",
        ["Ui.Btn.CopySerial"] = "সিরিয়াল কপি",
        ["Ui.Expander.AdvancedBenchmark"] = "অ্যাডভান্সড বেঞ্চমার্ক প্যারামিটার (ওয়ার্কলোড, কিউ ডেপথ, থ্রেড ও ইউনিট)",
        ["Ui.Expander.AdvancedSettings"] = "অ্যাডভান্সড টেলিমেট্রি, রিটেনশন ও বিদ্যুৎ ট্যারিফ",
        ["Ui.Expander.ToolsDiagnostics"] = "বাহ্যিক সিএলআই টুলস ও এনভায়রনমেন্ট ডায়াগনস্টিকস",
        ["Ui.Expander.AgeEvidence"] = "বয়স নির্ণয়ের প্রমাণ ও হার্ডওয়্যার উৎপাদন তারিখ",
        ["Ui.Expander.BootHistory"] = "সিস্টেম বুট ও শাটডাউন ইভেন্ট লগ",
        ["Ui.Expander.TariffConfig"] = "বিদ্যুৎ ট্যারিফ কনফিগারেশন",
        ["Ui.Expander.BatteryDetails"] = "ক্ষমতা, বৈদ্যুতিক ও স্থায়িত্বের বিবরণ",
        ["Settings.StorageUnitsLabel"] = "স্টোরেজ ইউনিট মানদণ্ড",
        ["Settings.MaskSerialsCheck"] = "স্ক্রিনশট গোপনীয়তার জন্য UI-তে হার্ডওয়্যার সিরিয়াল নম্বর মাস্ক করুন",

        // v1.2.0 Performance & Diagnostics Suite Navigation & Controls (Bengali)
        ["Nav.Cat.PerfSuite"] = "পারফরম্যান্স ও ডায়াগনস্টিকস",
        ["Nav.CpuBench"] = "সিপিইউ বেঞ্চমার্ক",
        ["Nav.GpuBench"] = "জিপিইউ বেঞ্চমার্ক",
        ["Nav.MemBench"] = "মেমরি বেঞ্চমার্ক",
        ["Nav.CpuStress"] = "সিপিইউ স্ট্রেস টেস্ট",
        ["Nav.GpuStress"] = "জিপিইউ স্ট্রেস টেস্ট",
        ["Nav.RamTest"] = "র‍্যাম টেস্টার",
        ["Nav.VramTest"] = "ভির‍্যাম টেস্টার",
        ["Nav.Throttling"] = "থার্মাল থ্রটলিং",
        ["Nav.Bottleneck"] = "বটলনেক অ্যানালাইজার",
        ["Nav.Topology"] = "হার্ডওয়্যার টপোলজি",

        ["Suite.Btn.Start"] = "টেস্ট শুরু করুন",
        ["Suite.Btn.Stop"] = "জরুরি বন্ধ",
        ["Suite.Kpi.LiveTemps"] = "লাইভ তাপমাত্রা",
        ["Suite.Kpi.LiveLoad"] = "লাইভ লোড ও বিদ্যুৎ",
        ["Suite.Kpi.RunState"] = "ইঞ্জিন অবস্থা",
        ["Suite.Tab.Overview"] = "সারসংক্ষেপ ও নিয়ন্ত্রণ",
        ["Suite.Tab.History"] = "ইতিহাস ও তুলনা",
        ["Suite.Tab.Technical"] = "টেকনিক্যাল ও আপস্ট্রিম",
        ["Suite.Expander.Advanced"] = "অ্যাডভান্সড প্যারামিটার ও নিরাপত্তা সীমা",
        ["Suite.Section.Results"] = "পরিমাপকৃত ফলাফল",

        // v1.2.0 Page Header Titles & Subtitles (Bengali)
        ["Page.cpu-bench.Title"] = "সিপিইউ বেঞ্চমার্ক",
        ["Page.cpu-bench.Subtitle"] = "সিঙ্গেল-কোর ও মাল্টি-কোর ইন্টিজার, FP64, SIMD, কম্প্রেশন ও ক্রিপ্টোগ্রাফি পারফরম্যান্স পরিমাপ",
        ["Page.gpu-bench.Title"] = "জিপিইউ বেঞ্চমার্ক",
        ["Page.gpu-bench.Subtitle"] = "Direct3D 11 গ্রাফিক্স শেডার রেন্ডারিং (FPS / 1% Low), DirectCompute FP32 ও VRAM ব্যান্ডউইথ",
        ["Page.mem-bench.Title"] = "মেমরি বেঞ্চমার্ক",
        ["Page.mem-bench.Subtitle"] = "সিকোয়েন্সিয়াল Read/Write/Copy ব্যান্ডউইথ (GB/s), ক্যাশ-থেকে-র‍্যাম সুইপ ও র‍্যান্ডম ল্যাটেন্সি (ns)",
        ["Page.cpu-stress.Title"] = "সিপিইউ স্ট্রেস টেস্ট",
        ["Page.cpu-stress.Subtitle"] = "গোল্ডেন-চেকসাম যাচাই, WHEA এরর পর্যবেক্ষণ ও থার্মাল কাটঅফসহ নিয়ন্ত্রিত সিপিইউ স্থায়িত্ব পরীক্ষা",
        ["Page.gpu-stress.Title"] = "জিপিইউ স্ট্রেস টেস্ট",
        ["Page.gpu-stress.Subtitle"] = "DirectCompute SGEMM এরর যাচাই, TDR শনাক্তকরণ ও থার্মাল কাটঅফসহ নিয়ন্ত্রিত জিপিইউ স্ট্রেস পরীক্ষা",
        ["Page.ram-test.Title"] = "র‍্যাম টেস্টার",
        ["Page.ram-test.Subtitle"] = "ওএস রিজার্ভ সুরক্ষাসহ মাল্টি-থ্রেডেড ইউজার-মোড র‍্যাম ইন্টেগ্রিটি যাচাই (Walking Bits, Alternating, PRNG, Moving Inversions)",
        ["Page.vram-test.Title"] = "ভির‍্যাম টেস্টার",
        ["Page.vram-test.Subtitle"] = "DirectCompute জিপিইউ মেমরি ইন্টেগ্রিটি পরীক্ষা ও বাইট-অফসেট এরর রিপোর্টিং",
        ["Page.throttling.Title"] = "থার্মাল থ্রটলিং ডিটেক্টর",
        ["Page.throttling.Subtitle"] = "নিশ্চিত হার্ডওয়্যার সূচক বনাম টেলিমেট্রি থ্রটলিং বিশ্লেষণ ও আইডল সুরক্ষা",
        ["Page.bottleneck.Title"] = "বটলনেক অ্যানালাইজার",
        ["Page.bottleneck.Subtitle"] = "প্রমাণভিত্তিক লাইভ ওয়ার্কলোড বটলনেক শ্রেণিবিন্যাস — কোনো কাল্পনিক শতাংশ ছাড়াই",
        ["Page.topology.Title"] = "হার্ডওয়্যার টপোলজি এক্সপ্লোরার",
        ["Page.topology.Subtitle"] = "রিড-অনলি সিপিইউ কোর, ক্যাশ, NUMA, ISA, মেমরি DIMM, PCIe লিংক ও USB কন্ট্রোলার ট্রি"
    };
}
