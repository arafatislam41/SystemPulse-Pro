using System.Globalization;
using System.Text;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Analytics;

/// <summary>
/// Formats compact live Windows System Tray tooltips (strictly &lt;= 127 characters per Win32 NOTIFYICONDATAW.szTip)
/// and Quick Hardware Overview text from actual available telemetry only — never fabricating missing sensors.
/// </summary>
public static class SystemTrayTooltipFormatter
{
    public const int MaxWin32TooltipLength = 127;

    public static string FormatLiveTooltip(
        HardwareSnapshot? snapshot,
        TemperatureUnit unit = TemperatureUnit.Celsius,
        bool isMonitoringPaused = false,
        bool isWorkloadActive = false)
    {
        if (snapshot is null)
            return ClampWin32("SystemPulse Pro\nWaiting for telemetry...");

        string cpuTemp = FormatTempCompact(snapshot.Cpu.PackageTemperatureC, unit);
        string cpuLoad = snapshot.Cpu.TotalLoadPercent.HasValue
            ? $"{snapshot.Cpu.TotalLoadPercent.Value:F0}%"
            : "N/A";

        var primaryGpu = SelectPrimaryGpu(snapshot.Gpus);
        string gpuTemp = primaryGpu is not null ? FormatTempCompact(primaryGpu.TemperatureC, unit) : "N/A";
        string gpuLoad = primaryGpu?.CoreLoadPercent is double gl ? $"{gl:F0}%" : "N/A";

        string ramText = snapshot.Ram.TotalPhysicalGb > 0
            ? $"{snapshot.Ram.UsagePercent:F0}% ({snapshot.Ram.UsedPhysicalGb:F1}/{snapshot.Ram.TotalPhysicalGb:F0}GB)"
            : "N/A";

        string storageText = FormatStorageSummary(snapshot.StorageDrives);

        string header = isWorkloadActive
            ? "SystemPulse Pro [Active Test]"
            : (isMonitoringPaused ? "SystemPulse Pro [Paused]" : "SystemPulse Pro");

        var sb = new StringBuilder(128);
        sb.Append(header).Append('\n');
        sb.Append("CPU ").Append(cpuTemp).Append(' ').Append(cpuLoad)
          .Append(" | GPU ").Append(gpuTemp).Append(' ').Append(gpuLoad).Append('\n');
        sb.Append("RAM ").Append(ramText).Append(" | ").Append(storageText);

        return ClampWin32(sb.ToString());
    }

    /// <summary>
    /// Resolves compact numeric text for optional numeric tray icon modes.
    /// Returns null when the selected sensor is unavailable so the tray falls back to the app logo (never fabricates 0).
    /// </summary>
    public static (string? Text, bool IsWarning, bool IsCritical) ResolveTrayIconBadge(
        HardwareSnapshot? snapshot,
        TrayIconDisplayMode mode,
        TemperatureUnit unit = TemperatureUnit.Celsius)
    {
        if (snapshot is null || mode == TrayIconDisplayMode.AppLogo)
            return (null, false, false);

        switch (mode)
        {
            case TrayIconDisplayMode.CpuTemperature:
                if (snapshot.Cpu.PackageTemperatureC is double ct && double.IsFinite(ct))
                {
                    double v = unit == TemperatureUnit.Fahrenheit ? (ct * 9.0 / 5.0) + 32.0 : ct;
                    return (Math.Round(v).ToString("F0", CultureInfo.InvariantCulture), ct >= 80, ct >= 92);
                }
                return (null, false, false);

            case TrayIconDisplayMode.GpuTemperature:
                var gpu = SelectPrimaryGpu(snapshot.Gpus);
                if (gpu?.TemperatureC is double gt && double.IsFinite(gt))
                {
                    double v = unit == TemperatureUnit.Fahrenheit ? (gt * 9.0 / 5.0) + 32.0 : gt;
                    return (Math.Round(v).ToString("F0", CultureInfo.InvariantCulture), gt >= 80, gt >= 92);
                }
                return (null, false, false);

            case TrayIconDisplayMode.CpuUtilization:
                if (snapshot.Cpu.TotalLoadPercent is double cl && double.IsFinite(cl))
                    return (Math.Clamp(Math.Round(cl), 0, 99).ToString("F0", CultureInfo.InvariantCulture), cl >= 85, cl >= 96);
                return (null, false, false);

            case TrayIconDisplayMode.RamUtilization:
                if (snapshot.Ram.TotalPhysicalGb > 0 && double.IsFinite(snapshot.Ram.UsagePercent))
                    return (Math.Clamp(Math.Round(snapshot.Ram.UsagePercent), 0, 99).ToString("F0", CultureInfo.InvariantCulture), snapshot.Ram.UsagePercent >= 85, snapshot.Ram.UsagePercent >= 95);
                return (null, false, false);

            default:
                return (null, false, false);
        }
    }

    public static string FormatQuickHardwareOverview(
        HardwareSnapshot? snapshot,
        TemperatureUnit unit = TemperatureUnit.Celsius,
        bool isMonitoringPaused = false,
        bool isWorkloadActive = false,
        string? activeWorkloadName = null)
    {
        if (snapshot is null)
            return "Telemetry is still initializing.";

        string cpuTemp = FormatTempCompact(snapshot.Cpu.PackageTemperatureC, unit);
        string cpuLoad = snapshot.Cpu.TotalLoadPercent.HasValue
            ? $"{snapshot.Cpu.TotalLoadPercent.Value:F1}%"
            : "N/A";

        var primaryGpu = SelectPrimaryGpu(snapshot.Gpus);
        string gpuName = primaryGpu?.Name ?? "No GPU detected";
        string gpuTemp = primaryGpu is not null ? FormatTempCompact(primaryGpu.TemperatureC, unit) : "N/A";
        string gpuLoad = primaryGpu?.CoreLoadPercent is double gl ? $"{gl:F1}%" : "N/A";

        string ramText = snapshot.Ram.TotalPhysicalGb > 0
            ? $"{snapshot.Ram.UsedPhysicalGb:F1} / {snapshot.Ram.TotalPhysicalGb:F1} GB ({snapshot.Ram.UsagePercent:F1}%)"
            : "N/A";

        string storageText = FormatStorageSummary(snapshot.StorageDrives);
        string modeText = snapshot.ActiveAccessMode == HardwareAccessMode.Advanced
            ? "Advanced Mode"
            : "Standard Mode";

        var sb = new StringBuilder(320);
        sb.AppendLine($"Mode: {modeText}" + (isMonitoringPaused ? " (Monitoring Paused)" : ""));
        if (isWorkloadActive)
            sb.AppendLine($"Active Diagnostic: {activeWorkloadName ?? "Running"}");
        sb.AppendLine($"CPU: {snapshot.Cpu.Name}");
        sb.AppendLine($"  Temp: {cpuTemp} · Load: {cpuLoad}");
        sb.AppendLine($"GPU: {gpuName}");
        sb.AppendLine($"  Temp: {gpuTemp} · Load: {gpuLoad}");
        sb.AppendLine($"RAM: {ramText}");
        sb.Append($"Storage: {storageText}");
        return sb.ToString();
    }

    public static string FormatStorageSummary(IReadOnlyList<StorageDriveInfo>? drives)
    {
        if (drives is null || drives.Count == 0)
            return "Disk: N/A";

        int critical = 0;
        int warning = 0;
        int healthy = 0;
        foreach (var d in drives)
        {
            switch (d.HealthState)
            {
                case HealthState.Critical:
                    critical++;
                    break;
                case HealthState.Warning:
                    warning++;
                    break;
                case HealthState.Healthy:
                    healthy++;
                    break;
            }
        }

        if (critical > 0)
            return $"Disk: {critical} Critical/{drives.Count}";
        if (warning > 0)
            return $"Disk: {warning} Warn/{drives.Count}";
        if (healthy == drives.Count)
            return $"Disk: {healthy} OK";
        return $"Disk: {healthy}/{drives.Count} OK";
    }

    private static GpuMetrics? SelectPrimaryGpu(IReadOnlyList<GpuMetrics>? gpus)
    {
        if (gpus is null || gpus.Count == 0) return null;
        return gpus.FirstOrDefault(g => g.TemperatureC.HasValue || g.CoreLoadPercent.HasValue) ?? gpus[0];
    }

    private static string FormatTempCompact(double? celsius, TemperatureUnit unit)
    {
        if (!celsius.HasValue || double.IsNaN(celsius.Value) || double.IsInfinity(celsius.Value))
            return "N/A";

        double val = unit == TemperatureUnit.Fahrenheit
            ? (celsius.Value * 9.0 / 5.0) + 32.0
            : celsius.Value;
        string suffix = unit == TemperatureUnit.Fahrenheit ? "°F" : "°C";
        return string.Create(CultureInfo.InvariantCulture, $"{val:F0}{suffix}");
    }

    private static string ClampWin32(string text)
    {
        if (string.IsNullOrEmpty(text))
            return "SystemPulse Pro";
        if (text.Length <= MaxWin32TooltipLength)
            return text;
        return text[..(MaxWin32TooltipLength - 1)] + "…";
    }
}
