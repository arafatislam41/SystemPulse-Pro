using System.Text.RegularExpressions;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Export;

/// <summary>
/// Redacts machine names, hardware serial numbers, MAC addresses, and local Windows user profile paths
/// by default before sharing diagnostic, compatibility, HTML, or CSV reports.
/// </summary>
public static partial class ReportPrivacyRedactor
{
    private const string RedactedHostToken = "[REDACTED-HOST]";
    private const string RedactedSerialToken = "[REDACTED-SERIAL]";
    private const string RedactedMacToken = "[REDACTED-MAC]";
    private const string RedactedUserPathReplacement = @"$1:\Users\[REDACTED]";

    [GeneratedRegex(@"([A-Za-z]):\\Users\\[^\\/""'\r\n<>|]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WindowsUserPathRegex();

    [GeneratedRegex(@"\b(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\b", RegexOptions.CultureInvariant)]
    private static partial Regex MacAddressRegex();

    public static string RedactHost(string? hostName, bool redact)
    {
        if (!redact || string.IsNullOrWhiteSpace(hostName))
            return hostName ?? "N/A";
        return RedactedHostToken;
    }

    public static string RedactSerial(string? serial, bool redact)
    {
        if (!redact || string.IsNullOrWhiteSpace(serial) ||
            serial.Equals("N/A", StringComparison.OrdinalIgnoreCase) ||
            serial.Equals("None", StringComparison.OrdinalIgnoreCase) ||
            serial.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
        {
            return serial ?? "N/A";
        }

        return RedactedSerialToken;
    }

    public static string RedactPath(string? path, bool redact)
    {
        if (!redact || string.IsNullOrWhiteSpace(path))
            return path ?? "N/A";

        var result = WindowsUserPathRegex().Replace(path, RedactedUserPathReplacement);
        var currentUser = Environment.UserName;
        if (!string.IsNullOrWhiteSpace(currentUser) && currentUser.Length >= 3)
        {
            result = result.Replace($@"\{currentUser}\", @"\[REDACTED]\", StringComparison.OrdinalIgnoreCase);
            if (result.EndsWith($@"\{currentUser}", StringComparison.OrdinalIgnoreCase))
                result = result[..^(currentUser.Length)] + "[REDACTED]";
        }

        return result;
    }

    public static string RedactFreeText(string? text, string? hostName, bool redact)
    {
        if (!redact || string.IsNullOrWhiteSpace(text))
            return text ?? string.Empty;

        var result = RedactPath(text, true);
        result = MacAddressRegex().Replace(result, RedactedMacToken);

        if (!string.IsNullOrWhiteSpace(hostName) && hostName.Length >= 3)
            result = result.Replace(hostName, RedactedHostToken, StringComparison.OrdinalIgnoreCase);

        return result;
    }

    public static HardwareSnapshot RedactSnapshot(HardwareSnapshot snapshot, bool redact)
    {
        if (!redact) return snapshot;

        var redactedDrives = snapshot.StorageDrives.Select(d => d with
        {
            SerialNumber = RedactSerial(d.SerialNumber, true)
        }).ToList();

        var redactedDiags = snapshot.SensorDiagnostics.Select(e => e with
        {
            CurrentValue = RedactFreeText(e.CurrentValue, Environment.MachineName, true),
            ReasonDetail = RedactFreeText(e.ReasonDetail, Environment.MachineName, true),
            ActionableSolution = RedactFreeText(e.ActionableSolution, Environment.MachineName, true)
        }).ToList();

        return snapshot with
        {
            StorageDrives = redactedDrives,
            SensorDiagnostics = redactedDiags
        };
    }

    public static HardwareInventory RedactInventory(HardwareInventory inventory, bool redact)
    {
        if (!redact) return inventory;

        var host = inventory.ComputerName;
        var redactedEntries = inventory.AllEntries.Select(e =>
        {
            if (e.Property.Contains("Computer Name", StringComparison.OrdinalIgnoreCase))
                return e with { Value = RedactedHostToken };
            if (e.Property.Contains("Serial", StringComparison.OrdinalIgnoreCase))
                return e with { Value = RedactSerial(e.Value, true) };
            return e with { Value = RedactFreeText(e.Value, host, true) };
        }).ToList();

        return inventory with
        {
            ComputerName = RedactedHostToken,
            AllEntries = redactedEntries
        };
    }

    public static EnvironmentDiagnosticStatus RedactEnvironment(EnvironmentDiagnosticStatus env, bool redact)
    {
        if (!redact) return env;

        return env with
        {
            SmartCtlPath = env.SmartCtlPath is null ? null : RedactPath(env.SmartCtlPath, true),
            DiskSpdPath = env.DiskSpdPath is null ? null : RedactPath(env.DiskSpdPath, true),
            DatabasePath = RedactPath(env.DatabasePath, true),
            SettingsPath = RedactPath(env.SettingsPath, true),
            PawnIoDiagnostics = env.PawnIoDiagnostics is null
                ? null
                : env.PawnIoDiagnostics with { DriverPath = env.PawnIoDiagnostics.DriverPath is null ? null : RedactPath(env.PawnIoDiagnostics.DriverPath, true) }
        };
    }
}
