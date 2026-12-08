namespace SystemPulsePro.Core.Models;

public enum DataProvenance
{
    Measured,
    Estimated,
    Unavailable
}

public enum HardwareAccessMode
{
    Standard,
    Advanced
}

public enum PawnIoDriverState
{
    NotInstalled,
    InstalledStopped,
    RunningAccessible,
    RunningInsufficientPermissions,
    BlockedOrIncompatible
}

public sealed record PawnIoDiagnosticInfo(
    PawnIoDriverState State,
    bool IsInstalled,
    bool IsRunning,
    bool IsDeviceAccessible,
    string ServiceStatus,
    string? DriverVersion,
    string? DriverPath,
    int? LastWin32Error,
    string Detail,
    string Recommendation)
{
    public string StatusLabel => State switch
    {
        PawnIoDriverState.RunningAccessible => "Running & Accessible",
        PawnIoDriverState.RunningInsufficientPermissions => "Installed (Requires Admin)",
        PawnIoDriverState.InstalledStopped => "Installed (Service Stopped)",
        PawnIoDriverState.BlockedOrIncompatible => "Driver Blocked / Incompatible",
        _ => "Not Installed"
    };
}

public sealed record SensorStatValue(
    double? Current,
    double? Min,
    double? Max,
    double? Average,
    int SampleCount,
    DateTime? LastUpdatedUtc,
    bool IsStale = false)
{
    public string FormatTriple(string unit = "", string format = "F1") =>
        SampleCount > 0 && Min.HasValue && Max.HasValue && Average.HasValue
            ? $"Min {MetricFormatter.FormatNullable(Min, unit, format)} · Avg {MetricFormatter.FormatNullable(Average, unit, format)} · Max {MetricFormatter.FormatNullable(Max, unit, format)}"
            : "Min/Avg/Max: N/A";
}

public sealed record NamedSensorStat(
    string Name,
    string Category,
    double? Current,
    double? Min,
    double? Max,
    double? Average,
    string Unit,
    string Source,
    string Reliability = "Direct Sensor",
    DateTime? LastUpdatedUtc = null,
    bool IsStale = false);

public enum SensorAvailabilityReason
{
    Available,
    UnsupportedHardware,
    MissingDependency,
    InsufficientPermissions,
    DriverBlocked,
    SensorReadFailure,
    TemporarilyUnavailable,
    StaleReading
}

public sealed record SensorDiagnosticEntry(
    string Domain,
    string MetricName,
    string CurrentValue,
    SensorAvailabilityReason Status,
    string ReasonDetail,
    string ActionableSolution,
    string? ActionKey = null,
    string DataSource = "Hardware",
    DateTime? LastSuccessUtc = null,
    bool IsStale = false)
{
    public bool IsUnavailable => Status != SensorAvailabilityReason.Available;

    public string LastSuccessDisplay => LastSuccessUtc.HasValue
        ? LastSuccessUtc.Value.ToLocalTime().ToString("HH:mm:ss")
        : "Never";

    public string StatusLabel => Status switch
    {
        SensorAvailabilityReason.Available => "Available",
        SensorAvailabilityReason.UnsupportedHardware => "Unsupported Hardware",
        SensorAvailabilityReason.MissingDependency => "Missing Dependency",
        SensorAvailabilityReason.InsufficientPermissions => "Insufficient Permissions",
        SensorAvailabilityReason.DriverBlocked => "Driver Blocked",
        SensorAvailabilityReason.SensorReadFailure => "Sensor Read Failure",
        SensorAvailabilityReason.TemporarilyUnavailable => "Temporarily Unavailable",
        SensorAvailabilityReason.StaleReading => "Stale Reading",
        _ => "Unknown"
    };
}

public sealed record SmartCtlProbeDiagnostics(
    bool IsInstalled,
    bool IsBundled,
    string? ResolvedPath,
    string? VersionString,
    DateTime? LastProbeUtc,
    int ScannedDeviceCount,
    int ParsedDriveCount,
    bool PermissionDenied,
    int StandbySkippedCount,
    string LastStatusSummary,
    IReadOnlyList<string> DiagnosticMessages);

public sealed record SmartCtlDiagnosticTestResult(
    bool Succeeded,
    string? SmartCtlPath,
    string? VersionString,
    int ScannedCount,
    int ParsedCount,
    bool PermissionDenied,
    string Summary,
    string RawPreview);

public enum HealthState
{
    Healthy,
    Warning,
    Critical,
    Unknown
}

public enum AlertSeverity
{
    Info,
    Warning,
    Critical
}

public enum StorageMediaKind
{
    NvmeSsd,
    SataSsd,
    Hdd,
    Removable,
    Unknown
}

public enum TemperatureUnit
{
    Celsius,
    Fahrenheit
}

public enum AppThemeMode
{
    Dark,
    Light
}

public sealed record SensorReading(
    string Name,
    double? Value,
    string Unit,
    DataProvenance Provenance = DataProvenance.Measured,
    string? Source = null,
    string? UnavailableReason = null,
    double? Min = null,
    double? Max = null)
{
    public bool IsAvailable => Value.HasValue && Provenance != DataProvenance.Unavailable;

    public string FormatValue(string format = "F1") =>
        IsAvailable ? $"{Value!.Value.ToString(format)} {Unit}".Trim() : "N/A";
}

public static class MetricFormatter
{
    public static string FormatNullable(double? value, string unit = "", string format = "F1")
    {
        if (!value.HasValue || double.IsNaN(value.Value) || double.IsInfinity(value.Value))
            return "N/A";

        var formatted = value.Value.ToString(format);
        return string.IsNullOrWhiteSpace(unit) ? formatted : $"{formatted} {unit}";
    }

    public static string FormatTemperature(double? celsius, TemperatureUnit unit = TemperatureUnit.Celsius, string format = "F1")
    {
        if (!celsius.HasValue || double.IsNaN(celsius.Value) || double.IsInfinity(celsius.Value))
            return "N/A";

        if (unit == TemperatureUnit.Fahrenheit)
        {
            var f = (celsius.Value * 9.0 / 5.0) + 32.0;
            return $"{f.ToString(format)} °F";
        }

        return $"{celsius.Value.ToString(format)} °C";
    }

    public static string FormatBytes(long? bytes)
    {
        if (!bytes.HasValue || bytes.Value < 0)
            return "N/A";

        string[] suffixes = ["B", "KB", "MB", "GB", "TB", "PB"];
        double value = bytes.Value;
        int idx = 0;
        while (value >= 1024 && idx < suffixes.Length - 1)
        {
            value /= 1024.0;
            idx++;
        }

        return idx == 0 ? $"{value:F0} {suffixes[idx]}" : $"{value:F2} {suffixes[idx]}";
    }

    public static string FormatInt(long? value, string unit = "")
    {
        if (!value.HasValue)
            return "N/A";
        return string.IsNullOrWhiteSpace(unit) ? $"{value.Value:N0}" : $"{value.Value:N0} {unit}";
    }
}
