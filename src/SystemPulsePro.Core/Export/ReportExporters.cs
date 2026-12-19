using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.Core.Export;

public sealed class ReportExportService : IReportExportService
{
    public async Task<string> ExportHardwareDiagnosticsReportAsync(
        string filePath,
        HardwareSnapshot snapshot,
        EnvironmentDiagnosticStatus env,
        bool redactSensitiveData = true,
        DeveloperProfile? developerProfile = null,
        CancellationToken cancellationToken = default)
    {
        EnsureDirectory(filePath);
        var safeSnap = ReportPrivacyRedactor.RedactSnapshot(snapshot, redactSensitiveData);
        var safeEnv = ReportPrivacyRedactor.RedactEnvironment(env, redactSensitiveData);
        var hostDisplay = ReportPrivacyRedactor.RedactHost(Environment.MachineName, redactSensitiveData);

        var sb = new StringBuilder(4096);
        sb.AppendLine($"{AppIdentity.ProductName} v{AppIdentity.Version} — Hardware Access & Sensor Diagnostics Report");
        sb.AppendLine("=====================================================================");
        sb.AppendLine($"Product Category:   {AppIdentity.ProductCategory}");
        sb.AppendLine($"Developer:          {AppIdentity.DeveloperName} ({AppIdentity.DeveloperCountry}) | {AppIdentity.Copyright}");
        sb.AppendLine($"Academic Profile:   {AppIdentity.DeveloperAcademicStatus}, {AppIdentity.DeveloperAcademicDepartment}, {AppIdentity.DeveloperUniversity}");
        AppendDeveloperContacts(sb, developerProfile ?? new DeveloperProfile());
        sb.AppendLine($"Affiliation Note:   {AppIdentity.InstitutionalAffiliationNotice}");
        sb.AppendLine($"Privacy Redaction:  {(redactSensitiveData ? "ENABLED (Serials, host name & user profile paths redacted)" : "Disabled (Full local identifiers included)")}");
        sb.AppendLine($"Generated (Local):  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Generated (UTC):    {DateTime.UtcNow:O}");
        sb.AppendLine($"Host / OS:          {hostDisplay} | {Environment.OSVersion}");
        sb.AppendLine($"Access Mode:        {safeSnap.ActiveAccessMode} (Elevated: {safeEnv.IsAdministrator})");
        sb.AppendLine($"Portable Mode:      {safeEnv.IsPortableMode}");
        sb.AppendLine($"LHM Version:        {safeEnv.LibreHardwareMonitorVersion}");
        sb.AppendLine($"Smartmontools:      {(safeEnv.IsSmartCtlAvailable ? $"{safeEnv.SmartCtlVersion ?? "Detected"} ({safeEnv.SmartCtlPath})" : "Not Installed")}");
        sb.AppendLine($"DiskSpd:            {(safeEnv.IsDiskSpdAvailable ? safeEnv.DiskSpdPath : "Not Installed (Built-in Direct I/O Active)")}");
        sb.AppendLine($"PawnIO State:       {safeEnv.PawnIoDiagnostics?.StatusLabel ?? (safeEnv.IsPawnIoInstalled ? "Installed" : "Not Installed")}");
        if (safeEnv.PawnIoDiagnostics is not null)
        {
            sb.AppendLine($"PawnIO Service:     {safeEnv.PawnIoDiagnostics.ServiceStatus} | Version: {safeEnv.PawnIoDiagnostics.DriverVersion ?? "N/A"} | Win32Error: {safeEnv.PawnIoDiagnostics.LastWin32Error?.ToString() ?? "0"}");
            sb.AppendLine($"PawnIO Detail:      {safeEnv.PawnIoDiagnostics.Detail}");
        }
        sb.AppendLine($"Security Posture:   {safeEnv.SecurityPostureSummary}");
        sb.AppendLine($"HVCI Memory Integrity: {(safeEnv.IsHvciEnabled.HasValue ? (safeEnv.IsHvciEnabled.Value ? "Enabled" : "Disabled") : "Unknown")}");
        sb.AppendLine($"Secure Boot:        {(safeEnv.IsSecureBootEnabled.HasValue ? (safeEnv.IsSecureBootEnabled.Value ? "Enabled" : "Disabled") : "Unknown")}");
        sb.AppendLine($"Last Poll (UTC):    {safeSnap.LastSuccessfulPollUtc?.ToString("O") ?? "N/A"} (Stale: {safeSnap.IsSnapshotStale})");
        sb.AppendLine($"Active Sensors:     {safeSnap.ActiveSensorCount}");
        sb.AppendLine();
        sb.AppendLine("Sensor Availability Matrix");
        sb.AppendLine("--------------------------");
        foreach (var d in safeSnap.SensorDiagnostics)
        {
            sb.AppendLine($"[{d.StatusLabel}] {d.Domain} :: {d.MetricName}");
            sb.AppendLine($"  Value:    {d.CurrentValue} | Source: {d.DataSource} | Last OK: {d.LastSuccessDisplay}");
            sb.AppendLine($"  Reason:   {d.ReasonDetail}");
            sb.AppendLine($"  Solution: {d.ActionableSolution}");
        }
        sb.AppendLine();
        sb.AppendLine($"Offline Privacy Notice: Generated 100% locally by {AppIdentity.ProductName} v{AppIdentity.Version} · {AppIdentity.DeveloperDescription} · Contact: {AppIdentity.DeveloperEmail} · {AppIdentity.Copyright}. Zero telemetry.");
        await File.WriteAllTextAsync(filePath, sb.ToString(), Encoding.UTF8, cancellationToken);
        return filePath;
    }

    public async Task<string> ExportCompatibilityReportAsync(
        string filePath,
        SystemCompatibilityReport report,
        bool redactSensitiveData = true,
        DeveloperProfile? developerProfile = null,
        CancellationToken cancellationToken = default)
    {
        EnsureDirectory(filePath);
        var hostDisplay = ReportPrivacyRedactor.RedactHost(Environment.MachineName, redactSensitiveData);

        var sb = new StringBuilder(4096);
        sb.AppendLine($"{AppIdentity.ProductName} v{AppIdentity.Version} — System Hardware & OS Compatibility Report");
        sb.AppendLine("=========================================================================");
        sb.AppendLine($"Product Category:   {AppIdentity.ProductCategory}");
        sb.AppendLine($"Developer:          {AppIdentity.DeveloperName} ({AppIdentity.DeveloperCountry}) | {AppIdentity.Copyright}");
        sb.AppendLine($"Academic Profile:   {AppIdentity.DeveloperAcademicStatus}, {AppIdentity.DeveloperAcademicDepartment}, {AppIdentity.DeveloperUniversity}");
        AppendDeveloperContacts(sb, developerProfile ?? new DeveloperProfile());
        sb.AppendLine($"Affiliation Note:   {AppIdentity.InstitutionalAffiliationNotice}");
        sb.AppendLine($"Privacy Redaction:  {(redactSensitiveData ? "ENABLED (Serials, machine name & user paths redacted)" : "Disabled")}");
        sb.AppendLine($"Generated (UTC):    {report.GeneratedUtc:O}");
        sb.AppendLine($"Host:               {hostDisplay}");
        sb.AppendLine($"Operating System:   {report.OperatingSystem}");
        sb.AppendLine($"OS / Process Arch:  {report.OsArchitecture} / {report.ProcessArchitecture}");
        sb.AppendLine($"Form Factor:        {report.FormFactorLabel}");
        sb.AppendLine($"Firmware Boot Mode: {report.FirmwareBootMode}");
        sb.AppendLine($"Active Access Mode: {report.ActiveAccessMode} (Admin: {report.IsAdministrator}, PawnIO Active: {report.IsPawnIoRunning})");
        sb.AppendLine($"Companion Drivers:  Smartmontools={report.IsSmartCtlAvailable} | NVML={report.IsNvmlAvailable}");
        sb.AppendLine($"Security Posture:   HVCI Memory Integrity={(report.IsHvciEnabled?.ToString() ?? "Unknown")} | Secure Boot={(report.IsSecureBootEnabled?.ToString() ?? "Unknown")}");
        sb.AppendLine($"Overall Verdict:    {report.OverallVerdict}");
        sb.AppendLine();
        sb.AppendLine("Detected Hardware Capabilities");
        sb.AppendLine("------------------------------");
        foreach (var item in report.Subsystems)
        {
            var hw = ReportPrivacyRedactor.RedactFreeText(item.DetectedHardware, Environment.MachineName, redactSensitiveData);
            var det = ReportPrivacyRedactor.RedactFreeText(item.Details, Environment.MachineName, redactSensitiveData);
            sb.AppendLine($"[{item.SupportLevelLabel}] {item.Subsystem}");
            sb.AppendLine($"  Detected:       {hw}");
            sb.AppendLine($"  Details:        {det}");
            sb.AppendLine($"  Recommendation: {item.Recommendation}");
        }
        sb.AppendLine();
        sb.AppendLine("Verified Operating System & Architecture Compatibility Matrix");
        sb.AppendLine("-------------------------------------------------------------");
        foreach (var row in report.OsCompatibilityMatrix)
        {
            sb.AppendLine($"- {row.OperatingSystem} ({row.Architecture}): {row.SupportStatus}");
            sb.AppendLine($"  Scope: {row.TelemetryScope}");
            sb.AppendLine($"  Notes: {row.Notes}");
        }
        sb.AppendLine();
        sb.AppendLine($"Offline Privacy Notice: Generated 100% locally by {AppIdentity.ProductName} v{AppIdentity.Version} · {AppIdentity.DeveloperDescription} · Contact: {AppIdentity.DeveloperEmail} · {AppIdentity.Copyright}.");
        await File.WriteAllTextAsync(filePath, sb.ToString(), Encoding.UTF8, cancellationToken);
        return filePath;
    }

    public async Task<string> ExportHtmlReportAsync(
        string filePath,
        HardwareSnapshot snapshot,
        HardwareInventory inventory,
        IReadOnlyList<TelemetryHistorySample> history,
        IReadOnlyList<AlertEvent> alerts,
        IReadOnlyList<BenchmarkRunResult> benchmarks,
        TemperatureUnit temperatureUnit,
        bool redactSensitiveData = true,
        DeveloperProfile? developerProfile = null,
        CancellationToken cancellationToken = default)
    {
        EnsureDirectory(filePath);
        var safeSnap = ReportPrivacyRedactor.RedactSnapshot(snapshot, redactSensitiveData);
        var safeInv = ReportPrivacyRedactor.RedactInventory(inventory, redactSensitiveData);
        var html = BuildHtml(safeSnap, safeInv, history, alerts, benchmarks, temperatureUnit, redactSensitiveData, developerProfile);
        await File.WriteAllTextAsync(filePath, html, Encoding.UTF8, cancellationToken);
        return filePath;
    }

    public async Task<string> ExportSnapshotCsvAsync(
        string filePath,
        HardwareSnapshot snapshot,
        HardwareInventory inventory,
        bool redactSensitiveData = true,
        DeveloperProfile? developerProfile = null,
        CancellationToken cancellationToken = default)
    {
        EnsureDirectory(filePath);
        var safeSnap = ReportPrivacyRedactor.RedactSnapshot(snapshot, redactSensitiveData);
        var safeInv = ReportPrivacyRedactor.RedactInventory(inventory, redactSensitiveData);
        var sb = new StringBuilder();
        sb.AppendLine("Section,Component,Metric,Value,Unit,Provenance,Notes");

        void Row(string section, string comp, string metric, string val, string unit = "", string prov = "Measured", string notes = "")
        {
            sb.AppendLine(string.Join(",",
                Csv(section), Csv(comp), Csv(metric), Csv(val), Csv(unit), Csv(prov), Csv(notes)));
        }

        var effectiveProfile = developerProfile ?? new DeveloperProfile();
        Row("Metadata", AppIdentity.ProductName, "Version / Developer", $"v{AppIdentity.Version} · {AppIdentity.DeveloperDescription} · {AppIdentity.Copyright}", "", "Identity", redactSensitiveData ? "Privacy Redaction: Enabled" : "Privacy Redaction: Disabled");
        if (effectiveProfile.HasAnyContactInfo)
            Row("Metadata", AppIdentity.DeveloperName, "Developer Contact", FormatContactLine(effectiveProfile), "", "Official", AppIdentity.InstitutionalAffiliationNotice);

        snapshot = safeSnap;
        inventory = safeInv;

        Row("System", inventory.ComputerName, "Overall Health Score", snapshot.Health.OverallScore?.ToString() ?? "N/A", "/100", "Computed", snapshot.Health.Headline);
        Row("System", inventory.ComputerName, "OS", inventory.OsName, "", "WMI", inventory.OsBuild);
        Row("System", inventory.ComputerName, "Firmware Boot Mode", snapshot.ComputerAge.FirmwareBootModeLabel, "", "Win32", "");
        Row("System", inventory.ComputerName, "Estimated Computer Age", snapshot.ComputerAge.EstimatedAgeDisplay, "", $"Estimated ({snapshot.ComputerAge.ConfidenceLabel})", snapshot.ComputerAge.CaveatDisclaimer);
        Row("System", inventory.ComputerName, "BIOS Release Date", snapshot.ComputerAge.BiosReleaseDateDisplay, "", "WMI", "Firmware date (not purchase date)");
        Row("System", inventory.ComputerName, "Windows Install Date", snapshot.ComputerAge.WindowsInstallDateDisplay, "", "Windows", "OS install date (not purchase date)");
        Row("System", inventory.ComputerName, "Last Boot Time", snapshot.ComputerAge.LastBootTimeDisplay, "", "Windows", $"Uptime: {snapshot.ComputerAge.CurrentUptimeDisplay}");
        Row("CPU", snapshot.Cpu.Name, "Total Load", FormatNum(snapshot.Cpu.TotalLoadPercent), "%", "Measured", "");
        Row("CPU", snapshot.Cpu.Name, "Package Temperature", FormatNum(snapshot.Cpu.PackageTemperatureC), "C", "Measured", "");
        Row("CPU", snapshot.Cpu.Name, "Package Power", FormatNum(snapshot.Cpu.PackagePowerWatts), "W", snapshot.Cpu.PowerProvenance.ToString(), "");
        Row("CPU", snapshot.Cpu.Name, "Average Core Clock", FormatNum(snapshot.Cpu.CoreClockAverageMhz), "MHz", "Measured", "");

        foreach (var gpu in snapshot.Gpus)
        {
            Row("GPU", gpu.Name, "Core Load", FormatNum(gpu.CoreLoadPercent), "%");
            Row("GPU", gpu.Name, "Temperature", FormatNum(gpu.TemperatureC), "C");
            Row("GPU", gpu.Name, "Power", FormatNum(gpu.PowerWatts), "W", gpu.PowerProvenance.ToString());
            Row("GPU", gpu.Name, "VRAM Used", FormatNum(gpu.VramUsedMb), "MB");
            Row("GPU", gpu.Name, "VRAM Total", FormatNum(gpu.VramTotalMb), "MB");
        }

        Row("RAM", "System Memory", "Used Physical", FormatNum(snapshot.Ram.UsedPhysicalGb, "F2"), "GB");
        Row("RAM", "System Memory", "Total Physical", FormatNum(snapshot.Ram.TotalPhysicalGb, "F2"), "GB");
        Row("RAM", "System Memory", "Usage Percent", FormatNum(snapshot.Ram.UsagePercent), "%");

        foreach (var drive in snapshot.StorageDrives)
        {
            Row("Storage", drive.Model, "Manufacturer / Serial / Firmware", $"{drive.Manufacturer} | {drive.SerialNumber} | {drive.FirmwareVersion}", "", drive.SmartSource, drive.InterfaceBus);
            Row("Storage", drive.Model, "Media Type", drive.MediaKindLabel, "", drive.SmartSource, drive.InterfaceBus);
            Row("Storage", drive.Model, "Temperature", FormatNum(drive.TemperatureC), "C", drive.SmartSource, "");
            Row("Storage", drive.Model, "Health Remaining", FormatNum(drive.HealthRemainingPercent), "%", drive.SmartSource, drive.HealthSummary);
            Row("Storage", drive.Model, "Wear Used", FormatNum(drive.WearLevelUsedPercent), "%", drive.SmartSource, "");
            Row("Storage", drive.Model, "Power-On Time", drive.PowerOnFormatted, "", drive.SmartSource, drive.EstimatedLifetimeUsage);
            Row("Storage", drive.Model, "Power Cycles", drive.PowerCycleCount?.ToString() ?? "N/A", "", drive.SmartSource, "");
            Row("Storage", drive.Model, "Total Data Written", drive.TotalDataWrittenDisplay, "", drive.SmartSource, "");
            Row("Storage", drive.Model, "Total Data Read", drive.TotalDataReadDisplay, "", drive.SmartSource, "");
            Row("Storage", drive.Model, "Unsafe Shutdowns", drive.UnsafeShutdowns?.ToString() ?? "N/A", "", drive.SmartSource, "");
            Row("Storage", drive.Model, "Start/Stop Count", drive.StartStopCount?.ToString() ?? "N/A", "", drive.SmartSource, "");
            Row("Storage", drive.Model, "Load/Unload Cycles", drive.LoadUnloadCycleCount?.ToString() ?? "N/A", "", drive.SmartSource, "");
            Row("Storage", drive.Model, "Sectors (Realloc/Pending/Uncorr)", $"{drive.ReallocatedSectors?.ToString() ?? "N/A"} / {drive.PendingSectors?.ToString() ?? "N/A"} / {drive.UncorrectableSectors?.ToString() ?? "N/A"}", "", drive.SmartSource, "");
            Row("Storage", drive.Model, "Media Integrity Errors", drive.MediaErrors?.ToString() ?? "N/A", "", drive.SmartSource, "");
            if (drive.PartitionLayout is not null)
            {
                var pl = drive.PartitionLayout;
                Row("Partitions", drive.Model, "Partition Style & Sector Size", $"{pl.PartitionStyleLabel} | {pl.SectorSizeDisplay}", "", "Read-Only Storage API", $"Allocated: {pl.AllocatedDisplay}, Unallocated: {pl.UnallocatedDisplay}, Count: {pl.PartitionCount}");
            }
        }

        Row("Power", "Platform", "Measured Component Sum", FormatNum(snapshot.Power.MeasuredComponentSumWatts), "W",
            snapshot.Power.MeasuredComponentSumWatts.HasValue ? "Measured" : "Unavailable", "Hardware rails only");
        Row("Power", "Platform", "Estimated System Total", FormatNum(snapshot.Power.EstimatedSystemWatts), "W",
            snapshot.Power.SystemTotalProvenance.ToString(), snapshot.Power.EstimationMethodology);

        if (snapshot.Battery.HasBattery)
        {
            Row("Battery", snapshot.Battery.Name, "Charge Level", FormatNum(snapshot.Battery.ChargePercent), "%");
            Row("Battery", snapshot.Battery.Name, "Health", FormatNum(snapshot.Battery.HealthPercent), "%");
            Row("Battery", snapshot.Battery.Name, "Wear Level", FormatNum(snapshot.Battery.WearLevelPercent), "%");
            Row("Battery", snapshot.Battery.Name, "Cycle Count", snapshot.Battery.CycleCount?.ToString() ?? "N/A", "cycles");
        }

        await File.WriteAllTextAsync(filePath, sb.ToString(), Encoding.UTF8, cancellationToken);
        return filePath;
    }

    public async Task<string> ExportHistoryCsvAsync(
        string filePath,
        IReadOnlyList<TelemetryHistorySample> history,
        CancellationToken cancellationToken = default)
    {
        EnsureDirectory(filePath);
        var sb = new StringBuilder();
        sb.AppendLine("TimestampUtc,CpuLoadPercent,CpuTempC,CpuPowerW,GpuLoadPercent,GpuTempC,GpuPowerW,RamUsagePercent,MaxStorageTempC,SystemPowerW,SystemPowerEstimated,HealthScore");

        foreach (var s in history)
        {
            sb.AppendLine(string.Join(",",
                Csv(s.TimestampUtc.ToString("O", CultureInfo.InvariantCulture)),
                Csv(FormatNum(s.CpuLoadPercent)),
                Csv(FormatNum(s.CpuTempC)),
                Csv(FormatNum(s.CpuPowerWatts)),
                Csv(FormatNum(s.GpuLoadPercent)),
                Csv(FormatNum(s.GpuTempC)),
                Csv(FormatNum(s.GpuPowerWatts)),
                Csv(FormatNum(s.RamUsagePercent)),
                Csv(FormatNum(s.MaxStorageTempC)),
                Csv(FormatNum(s.SystemPowerWatts)),
                Csv(s.IsSystemPowerEstimated ? "true" : "false"),
                Csv(s.HealthScore?.ToString(CultureInfo.InvariantCulture) ?? "N/A")));
        }

        await File.WriteAllTextAsync(filePath, sb.ToString(), Encoding.UTF8, cancellationToken);
        return filePath;
    }

    private static string BuildHtml(
        HardwareSnapshot s,
        HardwareInventory inv,
        IReadOnlyList<TelemetryHistorySample> history,
        IReadOnlyList<AlertEvent> alerts,
        IReadOnlyList<BenchmarkRunResult> benchmarks,
        TemperatureUnit unit,
        bool redactSensitiveData,
        DeveloperProfile? developerProfile)
    {
        var sb = new StringBuilder(16_384);
        string E(string? txt) => WebUtility.HtmlEncode(txt ?? "N/A");
        string T(double? c) => E(MetricFormatter.FormatTemperature(c, unit));
        string N(double? v, string u = "", string f = "F1") => E(MetricFormatter.FormatNullable(v, u, f));

        var badgeClass = s.Health.OverallState switch
        {
            HealthState.Healthy => "ok",
            HealthState.Warning => "warn",
            HealthState.Critical => "crit",
            _ => "muted"
        };

        sb.Append("""
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1.0" />
<title>SystemPulse Pro — Hardware Diagnostic Report</title>
<style>
  :root { --bg:#0d1117; --card:#161b22; --border:#30363d; --text:#e6edf3; --muted:#8b949e; --accent:#38bdf8; --ok:#22c55e; --warn:#f59e0b; --crit:#ef4444; }
  * { box-sizing:border-box; }
  body { margin:0; padding:32px; background:var(--bg); color:var(--text); font-family:'Segoe UI',system-ui,-apple-system,sans-serif; line-height:1.5; }
  .wrap { max-width:1200px; margin:0 auto; }
  header { display:flex; justify-content:space-between; align-items:center; border-bottom:1px solid var(--border); padding-bottom:20px; margin-bottom:24px; flex-wrap:wrap; gap:16px; }
  h1 { margin:0; font-size:24px; letter-spacing:-0.02em; }
  h2 { margin:28px 0 12px; font-size:17px; color:var(--accent); border-left:3px solid var(--accent); padding-left:10px; }
  .meta { color:var(--muted); font-size:13px; }
  .grid { display:grid; grid-template-columns:repeat(auto-fit,minmax(220px,1fr)); gap:14px; margin-bottom:20px; }
  .card { background:var(--card); border:1px solid var(--border); border-radius:10px; padding:16px; }
  .label { font-size:12px; color:var(--muted); text-transform:uppercase; letter-spacing:0.05em; }
  .val { font-size:22px; font-weight:600; margin-top:4px; font-variant-numeric:tabular-nums; }
  .sub { font-size:12px; color:var(--muted); margin-top:4px; }
  .badge { display:inline-block; padding:3px 10px; border-radius:999px; font-size:12px; font-weight:600; }
  .ok { background:rgba(34,197,94,0.16); color:var(--ok); }
  .warn { background:rgba(245,158,11,0.16); color:var(--warn); }
  .crit { background:rgba(239,68,68,0.16); color:var(--crit); }
  .muted { background:rgba(139,148,158,0.16); color:var(--muted); }
  table { width:100%; border-collapse:collapse; background:var(--card); border:1px solid var(--border); border-radius:10px; overflow:hidden; font-size:13px; margin-bottom:16px; }
  th, td { text-align:left; padding:10px 12px; border-bottom:1px solid var(--border); }
  th { background:rgba(255,255,255,0.03); color:var(--muted); font-weight:600; font-size:12px; text-transform:uppercase; }
  tr:last-child td { border-bottom:none; }
  .mono { font-family:'Cascadia Mono','Consolas',monospace; font-variant-numeric:tabular-nums; }
  footer { margin-top:36px; padding-top:16px; border-top:1px solid var(--border); color:var(--muted); font-size:12px; text-align:center; }
</style>
</head>
<body>
<div class="wrap">
""");

        sb.Append($"""
<header>
  <div>
    <h1>{E(AppIdentity.ProductName)} v{E(AppIdentity.Version)} — Diagnostic Report</h1>
    <div class="meta">Host: <strong>{E(inv.ComputerName)}</strong> · Generated: {E(s.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"))} · Mode: {(s.IsElevated ? "Administrator" : "Standard Mode")} · Privacy Redaction: {(redactSensitiveData ? "Enabled" : "Disabled")}</div>
  </div>
  <div>
    <span class="badge {badgeClass}">Health Score: {(s.Health.OverallScore.HasValue ? $"{s.Health.OverallScore}/100 ({s.Health.OverallState})" : "N/A")}</span>
  </div>
</header>
<div class="card" style="margin-bottom:20px;">
  <div class="label">Executive Summary</div>
  <div style="margin-top:6px;">{E(s.Health.Headline)}</div>
</div>
""");

        sb.Append($"""
<div class="grid">
  <div class="card"><div class="label">CPU</div><div class="val">{N(s.Cpu.TotalLoadPercent, "%")}</div><div class="sub">{E(s.Cpu.Name)} · Temp: {T(s.Cpu.PackageTemperatureC)}</div></div>
  <div class="card"><div class="label">Memory</div><div class="val">{N(s.Ram.UsagePercent, "%")}</div><div class="sub">{N(s.Ram.UsedPhysicalGb, "GB", "F2")} / {N(s.Ram.TotalPhysicalGb, "GB", "F2")}</div></div>
  <div class="card"><div class="label">Primary GPU</div><div class="val">{(s.Gpus.Count > 0 ? N(s.Gpus[0].CoreLoadPercent, "%") : "N/A")}</div><div class="sub">{(s.Gpus.Count > 0 ? $"{E(s.Gpus[0].Name)} · {T(s.Gpus[0].TemperatureC)}" : "No GPU telemetry")}</div></div>
  <div class="card"><div class="label">Power ({E(s.Power.SystemTotalProvenance.ToString())})</div><div class="val">{N(s.Power.PsuMeasuredWatts ?? s.Power.MeasuredComponentSumWatts ?? s.Power.EstimatedSystemWatts, "W")}</div><div class="sub">{E(s.Power.EstimationMethodology)}</div></div>
</div>
""");

        // Computer Age & Usage History section
        var age = s.ComputerAge;
        sb.Append("<h2>Computer Age, Firmware &amp; Usage History</h2>");
        sb.Append($"""
<div class="grid">
  <div class="card"><div class="label">Estimated Age ({E(age.ConfidenceLabel)})</div><div class="val">{E(age.EstimatedAgeDisplay)}</div><div class="sub">{E(age.EvidenceSourceSummary)}</div></div>
  <div class="card"><div class="label">Firmware &amp; BIOS</div><div class="val">{E(age.FirmwareBootModeLabel)}</div><div class="sub">BIOS Release: {E(age.BiosReleaseDateDisplay)}</div></div>
  <div class="card"><div class="label">Windows Install Date</div><div class="val" style="font-size:17px;">{E(age.WindowsInstallDateDisplay)}</div><div class="sub">Last Boot: {E(age.LastBootTimeDisplay)}</div></div>
  <div class="card"><div class="label">Uptime &amp; Boot History</div><div class="val" style="font-size:18px;">{E(age.CurrentUptimeDisplay)}</div><div class="sub">{(age.RecordedBootCount.HasValue ? $"{age.RecordedBootCount} boots · {age.RecordedCleanShutdownCount ?? 0} clean · {age.RecordedUnexpectedShutdownCount ?? 0} unexpected" : E(age.EventLogStatusNote))}</div></div>
</div>
<div class="card" style="margin-bottom:16px;"><div class="meta">{E(age.CaveatDisclaimer)}</div></div>
""");

        // Storage, Lifetime Statistics & Partition Information section
        sb.Append("<h2>Storage Lifetime Statistics, SMART &amp; Disk Partitions</h2>");
        if (s.StorageDrives.Count == 0)
        {
            sb.Append("<div class='card'>No storage drives reported.</div>");
        }
        else
        {
            sb.Append("<table><thead><tr><th>Drive (Mfg / Model / Serial / FW)</th><th>Type / Style</th><th>Power-On &amp; Cycles</th><th>Written / Read</th><th>Lifespan &amp; Wear</th><th>Errors &amp; Mechanical</th><th>SMART Status</th></tr></thead><tbody>");
            foreach (var d in s.StorageDrives)
            {
                var stClass = d.HealthState switch { HealthState.Healthy => "ok", HealthState.Warning => "warn", HealthState.Critical => "crit", _ => "muted" };
                sb.Append($"<tr><td><strong>{E(d.Model)}</strong><div class='meta mono'>{E(d.Manufacturer)} · SN {E(d.SerialNumber)} · FW {E(d.FirmwareVersion)}</div></td><td>{E(d.MediaKindLabel)} ({E(d.InterfaceBus)})<div class='meta mono'>{E(d.PartitionStyleDisplay)} · {E(MetricFormatter.FormatBytes(d.CapacityBytes))}</div></td><td class='mono'>{E(d.PowerOnFormatted)}<div class='meta'>Cycles: {E(MetricFormatter.FormatInt(d.PowerCycleCount))} · Unsafe: {E(MetricFormatter.FormatInt(d.UnsafeShutdowns))}</div></td><td class='mono'>W: {E(d.TotalDataWrittenDisplay)}<div class='meta'>R: {E(d.TotalDataReadDisplay)}</div></td><td class='mono'>{N(d.HealthRemainingPercent, "%", "F0")} left<div class='meta'>{E(d.EstimatedLifetimeUsage)}</div></td><td class='mono'>Media: {E(MetricFormatter.FormatInt(d.MediaErrors))} · Realloc: {E(MetricFormatter.FormatInt(d.ReallocatedSectors))}<div class='meta'>Start/Stop: {E(MetricFormatter.FormatInt(d.StartStopCount))} · Load/Unload: {E(MetricFormatter.FormatInt(d.LoadUnloadCycleCount))}</div></td><td><span class='badge {stClass}'>{E(d.HealthState.ToString())}</span> {E(d.HealthSummary)}</td></tr>");
            }
            sb.Append("</tbody></table>");

            foreach (var d in s.StorageDrives.Where(x => x.PartitionLayout is not null))
            {
                var pl = d.PartitionLayout!;
                sb.Append($"<div class='card' style='margin-bottom:12px;'><strong>{E(d.Model)} — Partition Map ({E(pl.PartitionStyleLabel)} · {E(pl.BootModeDisplay)})</strong><div class='meta'>Capacity: {E(pl.CapacityDisplay)} · Allocated: {E(pl.AllocatedDisplay)} · Unallocated: {E(pl.UnallocatedDisplay)} · Partitions: {pl.PartitionCount} · Sectors: {E(pl.SectorSizeDisplay)}</div></div>");
                if (pl.Partitions.Count > 0)
                {
                    sb.Append("<table><thead><tr><th>#</th><th>Partition / Volume</th><th>File System</th><th>Role &amp; Flags</th><th>Size</th><th>% Disk</th><th>Start Offset</th></tr></thead><tbody>");
                    foreach (var p in pl.Partitions)
                    {
                        sb.Append($"<tr><td class='mono'>{(p.PartitionNumber.HasValue ? p.PartitionNumber.Value.ToString() : "-")}</td><td>{E(p.DisplayTitle)}</td><td class='mono'>{E(p.FileSystem)}</td><td>{E(p.RoleLabel)} ({E(p.FlagsDisplay)})</td><td class='mono'>{E(p.SizeDisplay)}</td><td class='mono'>{p.PercentOfDisk:F1}%</td><td class='mono'>{E(p.OffsetDisplay)}</td></tr>");
                    }
                    sb.Append("</tbody></table>");
                }
            }
        }

        // Power section
        sb.Append("<h2>Power Telemetry (Measured vs Estimated)</h2>");
        sb.Append("<table><thead><tr><th>Component</th><th>Sensor</th><th>Power</th><th>Classification</th><th>Source</th></tr></thead><tbody>");
        foreach (var rail in s.Power.Rails)
        {
            var pClass = rail.Provenance == DataProvenance.Measured ? "ok" : rail.Provenance == DataProvenance.Estimated ? "warn" : "muted";
            sb.Append($"<tr><td>{E(rail.Component)}</td><td>{E(rail.SensorName)}</td><td class='mono'>{N(rail.Watts, "W")}</td><td><span class='badge {pClass}'>{E(rail.Provenance.ToString().ToUpperInvariant())}</span></td><td>{E(rail.Source)}</td></tr>");
        }
        if (s.Power.Rails.Count == 0)
            sb.Append("<tr><td colspan='5'>No direct hardware power rails exposed on this system.</td></tr>");
        sb.Append("</tbody></table>");

        // Temperatures & Fans
        sb.Append("<h2>Temperatures &amp; Cooling Fans</h2>");
        sb.Append("<table><thead><tr><th>Hardware</th><th>Sensor</th><th>Current</th><th>Min / Max</th><th>Status</th></tr></thead><tbody>");
        foreach (var t in s.ThermalsAndFans.Temperatures)
        {
            sb.Append($"<tr><td>{E(t.HardwareName)}</td><td>{E(t.SensorName)}</td><td class='mono'>{T(t.CurrentC)}</td><td class='mono'>{T(t.MinC)} / {T(t.MaxC)}</td><td>{E(t.State.ToString())}</td></tr>");
        }
        foreach (var f in s.ThermalsAndFans.Fans)
        {
            sb.Append($"<tr><td>{E(f.HardwareName)}</td><td>Fan: {E(f.SensorName)}</td><td class='mono'>{N(f.Rpm, "RPM", "F0")}</td><td class='mono'>{N(f.ControlPercent, "% duty", "F0")}</td><td>{E(f.State.ToString())}</td></tr>");
        }
        sb.Append("</tbody></table>");

        // Battery
        sb.Append("<h2>Battery Health</h2>");
        if (!s.Battery.HasBattery)
        {
            sb.Append("<div class='card'>No internal battery detected (Desktop or AC-only system).</div>");
        }
        else
        {
            sb.Append($"<div class='grid'><div class='card'><div class='label'>Status</div><div class='val'>{E(s.Battery.StatusText)} ({N(s.Battery.ChargePercent, "%", "F0")})</div><div class='sub'>{E(s.Battery.Name)}</div></div><div class='card'><div class='label'>Battery Health</div><div class='val'>{N(s.Battery.HealthPercent, "%")}</div><div class='sub'>Wear: {N(s.Battery.WearLevelPercent, "%")}</div></div><div class='card'><div class='label'>Design / Full Capacity</div><div class='val'>{N(s.Battery.FullChargeCapacityMwh, "mWh", "F0")}</div><div class='sub'>Design: {N(s.Battery.DesignCapacityMwh, "mWh", "F0")}</div></div><div class='card'><div class='label'>Cycles &amp; Voltage</div><div class='val'>{E(MetricFormatter.FormatInt(s.Battery.CycleCount, "cycles"))}</div><div class='sub'>Voltage: {N(s.Battery.VoltageV, "V", "F2")}</div></div></div>");
        }

        // Benchmarks
        if (benchmarks.Count > 0)
        {
            sb.Append("<h2>Recent Storage Benchmarks</h2>");
            sb.Append("<table><thead><tr><th>Date</th><th>Drive</th><th>Engine</th><th>Seq Read</th><th>Seq Write</th><th>Rand 4K Read</th><th>Rand 4K Write</th></tr></thead><tbody>");
            foreach (var b in benchmarks.Take(10))
            {
                sb.Append($"<tr><td class='mono'>{E(b.ExecutedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"))}</td><td>{E(b.TargetDrive)} ({E(b.DriveModel)})</td><td>{E(b.EngineUsed)}</td><td class='mono'>{N(b.SequentialReadMbPerSec, "MB/s")}</td><td class='mono'>{N(b.SequentialWriteMbPerSec, "MB/s")}</td><td class='mono'>{N(b.Random4KReadMbPerSec, "MB/s")} ({N(b.Random4KReadIops, "IOPS", "F0")})</td><td class='mono'>{N(b.Random4KWriteMbPerSec, "MB/s")} ({N(b.Random4KWriteIops, "IOPS", "F0")})</td></tr>");
            }
            sb.Append("</tbody></table>");
        }

        // Alerts
        if (alerts.Count > 0)
        {
            sb.Append("<h2>Recent Alerts</h2>");
            sb.Append("<table><thead><tr><th>Time</th><th>Severity</th><th>Component</th><th>Message</th></tr></thead><tbody>");
            foreach (var a in alerts.Take(25))
            {
                var ac = a.Severity == AlertSeverity.Critical ? "crit" : a.Severity == AlertSeverity.Warning ? "warn" : "muted";
                sb.Append($"<tr><td class='mono'>{E(a.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"))}</td><td><span class='badge {ac}'>{E(a.Severity.ToString())}</span></td><td>{E(a.ComponentName)}</td><td>{E(a.Message)}</td></tr>");
            }
            sb.Append("</tbody></table>");
        }

        // Hardware Inventory
        sb.Append("<h2>Hardware Inventory</h2>");
        sb.Append("<table><thead><tr><th>Category</th><th>Property</th><th>Value</th></tr></thead><tbody>");
        foreach (var entry in inv.AllEntries)
        {
            sb.Append($"<tr><td>{E(entry.Category)}</td><td>{E(entry.Property)}</td><td class='mono'>{E(entry.Value)}</td></tr>");
        }
        sb.Append("</tbody></table>");

        var effectiveProfile = developerProfile ?? new DeveloperProfile();
        var contactSuffix = effectiveProfile.HasAnyContactInfo
            ? $" · {E(FormatContactLine(effectiveProfile))}"
            : string.Empty;
        sb.Append($"<footer><div>Generated offline by {E(AppIdentity.ProductName)} v{E(AppIdentity.Version)} · {E(AppIdentity.DeveloperDescription)} · {E(AppIdentity.Copyright)}{contactSuffix} · Zero telemetry · Historical samples attached: {history.Count}</div><div style=\"margin-top:4px;opacity:0.85;\">{E(AppIdentity.InstitutionalAffiliationNotice)}</div></footer></div></body></html>");
        return sb.ToString();
    }

    private static void AppendDeveloperContacts(StringBuilder sb, DeveloperProfile? profile)
    {
        if (profile is null || !profile.HasAnyContactInfo) return;
        if (!string.IsNullOrWhiteSpace(profile.Email)) sb.AppendLine($"Contact Email:      {profile.Email}");
        if (!string.IsNullOrWhiteSpace(profile.Website)) sb.AppendLine($"Website:            {profile.Website}");
        if (!string.IsNullOrWhiteSpace(profile.GitHub)) sb.AppendLine($"GitHub:             {profile.GitHub}");
        if (!string.IsNullOrWhiteSpace(profile.SocialLinks)) sb.AppendLine($"Social Profiles:    {profile.SocialLinks}");
    }

    private static string FormatContactLine(DeveloperProfile profile)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(profile.Email)) parts.Add($"Email: {profile.Email}");
        if (!string.IsNullOrWhiteSpace(profile.Website)) parts.Add($"Web: {profile.Website}");
        if (!string.IsNullOrWhiteSpace(profile.GitHub)) parts.Add($"GitHub: {profile.GitHub}");
        if (!string.IsNullOrWhiteSpace(profile.SocialLinks)) parts.Add(profile.SocialLinks);
        return string.Join(" | ", parts);
    }

    private static void EnsureDirectory(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
    }

    private static string FormatNum(double? value, string format = "F1") =>
        value.HasValue && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value)
            ? value.Value.ToString(format, CultureInfo.InvariantCulture)
            : "N/A";

    private static string Csv(string? input)
    {
        var s = input ?? string.Empty;
        if (s.Length > 0 && IsFormulaPrefix(s))
            s = "'" + s;
        if (s.Contains(',') || s.Contains('"') || s.Contains('\n') || s.Contains('\r'))
            return $"\"{s.Replace("\"", "\"\"")}\"";
        return s;
    }

    private static bool IsFormulaPrefix(string s)
    {
        char first = s[0];
        if (first is '=' or '@' or '\t' or '\r')
            return true;
        if (first is '+' or '-')
        {
            // Preserve genuine signed numbers (e.g. "-3.5") while neutralizing formulas like "+1+1" or "-CMD|..."
            return !double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
        }
        return false;
    }

    public async Task<string> ExportDiagnosticRunHtmlAsync(
        string filePath,
        DiagnosticRunRecord run,
        DiagnosticRunRecord? previousRun = null,
        bool redactSensitiveData = true,
        DeveloperProfile? developerProfile = null,
        CancellationToken cancellationToken = default)
    {
        EnsureDirectory(filePath);
        static string E(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);
        var host = ReportPrivacyRedactor.RedactHost(Environment.MachineName, redactSensitiveData);
        var hwSummary = ReportPrivacyRedactor.RedactFreeText(run.HardwareSummary, Environment.MachineName, redactSensitiveData);
        var notes = ReportPrivacyRedactor.RedactFreeText(run.Notes, Environment.MachineName, redactSensitiveData);
        var completionReason = ReportPrivacyRedactor.RedactFreeText(run.CompletionReason, Environment.MachineName, redactSensitiveData);
        var paramsSummary = ReportPrivacyRedactor.RedactFreeText(run.ParametersSummary, Environment.MachineName, redactSensitiveData);

        var sb = new StringBuilder(4096);
        sb.Append("<!DOCTYPE html><html lang='en'><head><meta charset='utf-8'/>");
        sb.Append($"<title>{E(AppIdentity.ProductName)} — {E(run.ToolDisplayName)} Report</title>");
        sb.Append("<style>body{font-family:'Segoe UI',sans-serif;background:#0f172a;color:#e2e8f0;margin:24px;} .wrap{max-width:960px;margin:0 auto;background:#1e293b;border-radius:10px;padding:24px;border:1px solid #334155;} h1{margin:0 0 6px;font-size:22px;color:#f8fafc;} h2{margin:20px 0 8px;font-size:15px;color:#38bdf8;border-bottom:1px solid #334155;padding-bottom:4px;} table{width:100%;border-collapse:collapse;font-size:13px;margin-top:8px;} th,td{text-align:left;padding:7px 10px;border-bottom:1px solid #334155;} th{color:#94a3b8;font-weight:600;} .mono{font-family:Consolas,monospace;} .meta{color:#94a3b8;font-size:12px;} footer{margin-top:22px;padding-top:12px;border-top:1px solid #334155;font-size:11.5px;color:#94a3b8;}</style></head><body><div class='wrap'>");
        sb.Append($"<h1>{E(AppIdentity.ProductName)} v{E(AppIdentity.Version)} — {E(run.ToolDisplayName)}</h1>");
        sb.Append($"<div class='meta'>Executed: {E(run.ExecutedAtDisplay)} | Host: {E(host)} | State: {E(run.FinalState.ToString())} | Privacy Redaction: {(redactSensitiveData ? "Enabled" : "Disabled")}</div>");

        sb.Append("<h2>Execution Summary</h2><table><tbody>");
        sb.Append($"<tr><th>Engine</th><td>{E(run.EngineName)} (v{E(run.EngineVersion)})</td><th>Duration</th><td class='mono'>{run.DurationSeconds:F2} s</td></tr>");
        sb.Append($"<tr><th>Primary Result</th><td class='mono'>{E(run.PrimaryScoreLabel)}: {E(run.PrimaryScoreDisplay)}</td><th>Completion</th><td>{E(completionReason)}</td></tr>");
        sb.Append($"<tr><th>Hardware</th><td colspan='3'>{E(hwSummary)}</td></tr>");
        sb.Append($"<tr><th>Parameters</th><td colspan='3' class='mono'>{E(paramsSummary)}</td></tr>");
        sb.Append($"<tr><th>Max CPU / GPU Temp</th><td class='mono'>{FormatNum(run.MaxCpuTempC)} °C / {FormatNum(run.MaxGpuTempC)} °C</td><th>Errors / Throttling / WHEA</th><td class='mono'>{run.ErrorsDetected} / {run.ThrottlingEventsDetected} / {run.WheaEventsDetected}</td></tr>");
        if (!string.IsNullOrWhiteSpace(run.UpstreamAttribution))
            sb.Append($"<tr><th>Upstream Attribution</th><td colspan='3'>{E(run.UpstreamAttribution)}</td></tr>");
        sb.Append("</tbody></table>");

        if (previousRun is not null && run.PrimaryScoreValue.HasValue && previousRun.PrimaryScoreValue.HasValue && previousRun.PrimaryScoreValue.Value > 0)
        {
            double delta = run.PrimaryScoreValue.Value - previousRun.PrimaryScoreValue.Value;
            double pct = (delta / previousRun.PrimaryScoreValue.Value) * 100.0;
            sb.Append($"<h2>Comparison vs Previous Run ({E(previousRun.ExecutedAtDisplay)})</h2>");
            sb.Append($"<p class='mono'>Current: {E(run.PrimaryScoreDisplay)} | Previous: {E(previousRun.PrimaryScoreDisplay)} | Delta: {(delta >= 0 ? "+" : "")}{delta:F2} ({(pct >= 0 ? "+" : "")}{pct:F1}%)</p>");
        }

        sb.Append("<h2>Measured Metrics</h2><table><thead><tr><th>Category</th><th>Metric</th><th>Value</th><th>Unit</th><th>Comparison</th></tr></thead><tbody>");
        foreach (var m in run.Metrics)
        {
            var safeVal = ReportPrivacyRedactor.RedactFreeText(m.Value, Environment.MachineName, redactSensitiveData);
            var safeDelta = m.ComparisonDelta is null ? "—" : ReportPrivacyRedactor.RedactFreeText(m.ComparisonDelta, Environment.MachineName, redactSensitiveData);
            sb.Append($"<tr><td>{E(m.Category)}</td><td>{E(m.Name)}</td><td class='mono'>{E(safeVal)}</td><td>{E(m.Unit)}</td><td class='mono'>{E(safeDelta)}</td></tr>");
        }
        sb.Append("</tbody></table>");

        if (run.ErrorSamples.Count > 0)
        {
            sb.Append("<h2>Detected Error Samples</h2><ul>");
            foreach (var err in run.ErrorSamples)
                sb.Append($"<li class='mono'>{E(ReportPrivacyRedactor.RedactFreeText(err, Environment.MachineName, redactSensitiveData))}</li>");
            sb.Append("</ul>");
        }

        if (!string.IsNullOrWhiteSpace(notes))
            sb.Append($"<h2>Technical Notes</h2><p>{E(notes)}</p>");

        var profile = developerProfile ?? new DeveloperProfile();
        sb.Append($"<footer><div>Generated offline by {E(AppIdentity.ProductName)} v{E(AppIdentity.Version)} · {E(AppIdentity.DeveloperDescription)} · {E(AppIdentity.Copyright)} · {E(FormatContactLine(profile))} · Zero telemetry</div><div style='margin-top:4px;'>{E(AppIdentity.InstitutionalAffiliationNotice)}</div></footer></div></body></html>");
        await File.WriteAllTextAsync(filePath, sb.ToString(), Encoding.UTF8, cancellationToken);
        return filePath;
    }

    public async Task<string> ExportDiagnosticRunCsvAsync(
        string filePath,
        DiagnosticRunRecord run,
        bool redactSensitiveData = true,
        CancellationToken cancellationToken = default)
    {
        EnsureDirectory(filePath);
        var sb = new StringBuilder(2048);
        sb.AppendLine("Category,Metric,Value,Unit,Comparison");
        sb.AppendLine($"Summary,Tool,{Csv(run.ToolDisplayName)},,");
        sb.AppendLine($"Summary,Engine,{Csv(run.EngineName)},{Csv(run.EngineVersion)},");
        sb.AppendLine($"Summary,ExecutedUtc,{Csv(run.ExecutedAtUtc.ToString("O", CultureInfo.InvariantCulture))},,");
        sb.AppendLine($"Summary,DurationSeconds,{run.DurationSeconds.ToString("F2", CultureInfo.InvariantCulture)},s,");
        sb.AppendLine($"Summary,FinalState,{Csv(run.FinalState.ToString())},,");
        sb.AppendLine($"Summary,CompletionReason,{Csv(ReportPrivacyRedactor.RedactFreeText(run.CompletionReason, Environment.MachineName, redactSensitiveData))},,");
        sb.AppendLine($"Summary,Hardware,{Csv(ReportPrivacyRedactor.RedactFreeText(run.HardwareSummary, Environment.MachineName, redactSensitiveData))},,");
        sb.AppendLine($"Summary,Parameters,{Csv(ReportPrivacyRedactor.RedactFreeText(run.ParametersSummary, Environment.MachineName, redactSensitiveData))},,");
        sb.AppendLine($"Summary,MaxCpuTempC,{FormatNum(run.MaxCpuTempC)},C,");
        sb.AppendLine($"Summary,MaxGpuTempC,{FormatNum(run.MaxGpuTempC)},C,");
        sb.AppendLine($"Summary,ErrorsDetected,{run.ErrorsDetected},count,");
        sb.AppendLine($"Summary,ThrottlingEvents,{run.ThrottlingEventsDetected},count,");
        sb.AppendLine($"Summary,WheaEvents,{run.WheaEventsDetected},count,");
        foreach (var m in run.Metrics)
        {
            var safeVal = ReportPrivacyRedactor.RedactFreeText(m.Value, Environment.MachineName, redactSensitiveData);
            var safeDelta = m.ComparisonDelta is null ? null : ReportPrivacyRedactor.RedactFreeText(m.ComparisonDelta, Environment.MachineName, redactSensitiveData);
            sb.AppendLine($"{Csv(m.Category)},{Csv(m.Name)},{Csv(safeVal)},{Csv(m.Unit)},{Csv(safeDelta)}");
        }
        await File.WriteAllTextAsync(filePath, sb.ToString(), Encoding.UTF8, cancellationToken);
        return filePath;
    }

    public async Task<string> ExportDiagnosticRunJsonAsync(
        string filePath,
        DiagnosticRunRecord run,
        DiagnosticRunRecord? previousRun = null,
        bool redactSensitiveData = true,
        CancellationToken cancellationToken = default)
    {
        EnsureDirectory(filePath);
        var safeRun = run with
        {
            HardwareSummary = ReportPrivacyRedactor.RedactFreeText(run.HardwareSummary, Environment.MachineName, redactSensitiveData),
            ParametersSummary = ReportPrivacyRedactor.RedactFreeText(run.ParametersSummary, Environment.MachineName, redactSensitiveData),
            CompletionReason = ReportPrivacyRedactor.RedactFreeText(run.CompletionReason, Environment.MachineName, redactSensitiveData),
            Notes = ReportPrivacyRedactor.RedactFreeText(run.Notes, Environment.MachineName, redactSensitiveData),
            Metrics = run.Metrics.Select(m => m with
            {
                Value = ReportPrivacyRedactor.RedactFreeText(m.Value, Environment.MachineName, redactSensitiveData),
                ComparisonDelta = m.ComparisonDelta is null ? null : ReportPrivacyRedactor.RedactFreeText(m.ComparisonDelta, Environment.MachineName, redactSensitiveData)
            }).ToList(),
            ErrorSamples = run.ErrorSamples.Select(e => ReportPrivacyRedactor.RedactFreeText(e, Environment.MachineName, redactSensitiveData)).ToList()
        };

        var payload = new
        {
            Product = AppIdentity.ProductName,
            Version = AppIdentity.Version,
            Developer = AppIdentity.DeveloperName,
            PrivacyRedacted = redactSensitiveData,
            Host = ReportPrivacyRedactor.RedactHost(Environment.MachineName, redactSensitiveData),
            Run = safeRun,
            PreviousRun = previousRun is null ? null : previousRun with
            {
                HardwareSummary = ReportPrivacyRedactor.RedactFreeText(previousRun.HardwareSummary, Environment.MachineName, redactSensitiveData),
                Notes = ReportPrivacyRedactor.RedactFreeText(previousRun.Notes, Environment.MachineName, redactSensitiveData)
            }
        };

        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(filePath, json, Encoding.UTF8, cancellationToken);
        return filePath;
    }
}
