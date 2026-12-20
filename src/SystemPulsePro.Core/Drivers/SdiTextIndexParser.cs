using System.Text.Json;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Drivers;

/// <summary>
/// Clean-room MIT parser for Snappy Driver Installer (SDI) text index dumps (indexes\SDI\txt\DP_*.txt),
/// SDI-compatible JSON index manifests, and safe path validation for staged driver archives.
/// Zero GPL v3 source code copied from upstream SDI.
/// </summary>
public static class SdiTextIndexParser
{
    public static (IReadOnlyList<DriverIndexEntry> Entries, string? ParseWarning) ParseJsonIndex(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return ([], "Index JSON content is empty.");

        try
        {
            var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            var entries = JsonSerializer.Deserialize<List<DriverIndexEntry>>(json, opts);
            if (entries is null)
                return ([], "Index JSON deserialized to null.");

            // Reject invalid or path-traversal INF entries
            var valid = new List<DriverIndexEntry>(entries.Count);
            foreach (var e in entries)
            {
                if (string.IsNullOrWhiteSpace(e.InfRelativePath) || !IsSafeRelativePath(e.InfRelativePath))
                    continue;
                if (e.HardwareIds.Count == 0 && e.CompatibleIds.Count == 0)
                    continue;
                valid.Add(e);
            }
            return (valid, null);
        }
        catch (Exception ex)
        {
            return ([], $"Corrupted or invalid driver index JSON: {ex.Message}");
        }
    }

    /// <summary>
    /// Parses human-readable SDI index dumps produced by SDI's documented `-output_dir` / `-keepunpackedindex` switches.
    /// Extracts driverpack name, INF path, provider, version, date, architecture, and Hardware IDs safely.
    /// </summary>
    public static IReadOnlyList<DriverIndexEntry> ParseSdiTextDump(string text, string driverPackName)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];

        var results = new List<DriverIndexEntry>();
        string currentInf = string.Empty;
        string currentProvider = "Unknown";
        string currentVersion = string.Empty;
        DateTime? currentDate = null;
        string currentArch = "x64";
        string currentDesc = string.Empty;
        var currentHwIds = new List<string>();

        void Flush()
        {
            if (!string.IsNullOrWhiteSpace(currentInf) && IsSafeRelativePath(currentInf) && currentHwIds.Count > 0)
            {
                results.Add(new DriverIndexEntry
                {
                    PackageId = $"{driverPackName}::{currentInf}",
                    DriverPackName = driverPackName,
                    InfRelativePath = currentInf,
                    Provider = currentProvider,
                    DeviceDescription = string.IsNullOrWhiteSpace(currentDesc) ? Path.GetFileNameWithoutExtension(currentInf) : currentDesc,
                    Version = currentVersion,
                    ReleaseDateUtc = currentDate,
                    Architecture = currentArch,
                    HardwareIds = currentHwIds.ToList(),
                    IsSignedWhql = true,
                    SourceName = $"SDI Index ({driverPackName})"
                });
            }
            currentHwIds.Clear();
        }

        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith(';')) continue;

            if (trimmed.EndsWith(".inf", StringComparison.OrdinalIgnoreCase) && !trimmed.Contains('='))
            {
                Flush();
                currentInf = trimmed.Replace('/', '\\');
                currentVersion = string.Empty;
                currentDate = null;
                currentArch = currentInf.Contains("x86", StringComparison.OrdinalIgnoreCase) && !currentInf.Contains("x64", StringComparison.OrdinalIgnoreCase) ? "x86" : "x64";
                continue;
            }

            if (trimmed.StartsWith("DriverVer=", StringComparison.OrdinalIgnoreCase))
            {
                var val = trimmed["DriverVer=".Length..].Trim();
                var parts = val.Split(',', StringSplitOptions.TrimEntries);
                if (parts.Length >= 1 && DateTime.TryParse(parts[0], out var dt))
                    currentDate = DateTime.SpecifyKind(dt, DateTimeKind.Utc);
                if (parts.Length >= 2)
                    currentVersion = parts[1];
                continue;
            }

            if (trimmed.StartsWith("Provider=", StringComparison.OrdinalIgnoreCase))
            {
                currentProvider = trimmed["Provider=".Length..].Trim().Trim('"');
                continue;
            }

            if (trimmed.StartsWith("Desc=", StringComparison.OrdinalIgnoreCase))
            {
                currentDesc = trimmed["Desc=".Length..].Trim().Trim('"');
                continue;
            }

            if (trimmed.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("HDAUDIO\\", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("ACPI\\", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("HID\\", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("BTHENUM\\", StringComparison.OrdinalIgnoreCase))
            {
                currentHwIds.Add(trimmed);
            }
        }

        Flush();
        return results;
    }

    public static bool IsSafeRelativePath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return false;
        if (Path.IsPathRooted(relativePath)) return false;
        if (relativePath.Contains("..", StringComparison.Ordinal)) return false;
        if (relativePath.Contains(':')) return false;
        return true;
    }
}
