using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Analytics;

public sealed record DriveBenchmarkSafetyResult(
    bool IsSafeToBenchmark,
    bool IsHardBlockedCritical,
    string TargetDriveLabel,
    StorageDriveInfo? MatchedPhysicalDrive,
    HealthState EvaluatedHealth,
    string SummaryMessage,
    IReadOnlyList<string> FaultIndicators);

/// <summary>
/// Prevents storage benchmarks and intensive I/O workloads from running by default on unhealthy
/// or deteriorating physical drives (pending/uncorrectable/reallocated sectors, media errors,
/// SMART failures, or Warning/Critical SMART health).
/// </summary>
public static class DriveBenchmarkSafetyPolicy
{
    public static DriveBenchmarkSafetyResult Evaluate(
        string? targetPathOrDriveRoot,
        IReadOnlyList<StorageDriveInfo>? physicalDrives)
    {
        var driveLetter = NormalizeDriveLetter(targetPathOrDriveRoot);
        if (string.IsNullOrEmpty(driveLetter) || physicalDrives is null || physicalDrives.Count == 0)
        {
            return new DriveBenchmarkSafetyResult(
                IsSafeToBenchmark: false,
                IsHardBlockedCritical: false,
                TargetDriveLabel: targetPathOrDriveRoot ?? "Unknown",
                MatchedPhysicalDrive: null,
                EvaluatedHealth: HealthState.Unknown,
                SummaryMessage: "BENCHMARK BLOCKED (UNVERIFIED): Physical SMART health could not be established for this path. Intensive disk I/O is refused until the underlying physical drive is verified healthy.",
                FaultIndicators: ["Underlying physical drive SMART health could not be verified"]);
        }

        var matched = physicalDrives.FirstOrDefault(d =>
            d.DriveLetters.Any(l => NormalizeDriveLetter(l).Equals(driveLetter, StringComparison.OrdinalIgnoreCase)));

        if (matched is null)
        {
            return new DriveBenchmarkSafetyResult(
                IsSafeToBenchmark: false,
                IsHardBlockedCritical: false,
                TargetDriveLabel: driveLetter,
                MatchedPhysicalDrive: null,
                EvaluatedHealth: HealthState.Unknown,
                SummaryMessage: $"BENCHMARK BLOCKED (UNVERIFIED): No physical SMART mapping found for {driveLetter}. Intensive disk I/O is refused to prevent bypassing unhealthy-drive protection.",
                FaultIndicators: [$"No physical SMART mapping found for {driveLetter}"]);
        }

        return EvaluateDrive(matched, driveLetter);
    }

    /// <summary>
    /// Evaluates benchmark safety strictly by dynamically resolved Windows physical disk numbers
    /// (from IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS). Fails closed if disk numbers cannot be resolved,
    /// if any underlying physical disk is missing from SMART inventory, or if any disk is unhealthy.
    /// </summary>
    public static DriveBenchmarkSafetyResult EvaluateByPhysicalDiskNumbers(
        string? targetLabel,
        IReadOnlyCollection<int>? physicalDiskNumbers,
        IReadOnlyList<StorageDriveInfo>? physicalDrives)
    {
        string label = string.IsNullOrWhiteSpace(targetLabel) ? "Unknown" : targetLabel;
        if (physicalDiskNumbers is null || physicalDiskNumbers.Count == 0)
        {
            return new DriveBenchmarkSafetyResult(
                IsSafeToBenchmark: false,
                IsHardBlockedCritical: false,
                TargetDriveLabel: label,
                MatchedPhysicalDrive: null,
                EvaluatedHealth: HealthState.Unknown,
                SummaryMessage: $"BENCHMARK BLOCKED (UNVERIFIED): Could not resolve physical disk extent(s) for '{label}'. Intensive disk I/O is blocked fail-closed.",
                FaultIndicators: ["Unable to resolve underlying physical disk identity"]);
        }

        if (physicalDrives is null || physicalDrives.Count == 0)
        {
            return new DriveBenchmarkSafetyResult(
                IsSafeToBenchmark: false,
                IsHardBlockedCritical: false,
                TargetDriveLabel: label,
                MatchedPhysicalDrive: null,
                EvaluatedHealth: HealthState.Unknown,
                SummaryMessage: $"BENCHMARK BLOCKED (UNVERIFIED): SMART drive inventory is unavailable for '{label}'. Intensive disk I/O is blocked fail-closed.",
                FaultIndicators: ["SMART drive inventory unavailable"]);
        }

        StorageDriveInfo? firstMatched = null;
        foreach (int diskNum in physicalDiskNumbers.Distinct())
        {
            var drive = physicalDrives.FirstOrDefault(d => d.DiskIndex == diskNum);
            if (drive is null)
            {
                return new DriveBenchmarkSafetyResult(
                    IsSafeToBenchmark: false,
                    IsHardBlockedCritical: false,
                    TargetDriveLabel: $"{label} (PhysicalDrive{diskNum})",
                    MatchedPhysicalDrive: null,
                    EvaluatedHealth: HealthState.Unknown,
                    SummaryMessage: $"BENCHMARK BLOCKED (UNVERIFIED): PhysicalDrive{diskNum} backing '{label}' has no verified SMART health record.",
                    FaultIndicators: [$"PhysicalDrive{diskNum} missing from SMART inventory"]);
            }

            firstMatched ??= drive;
            var res = EvaluateDrive(drive, $"{label} [PhysicalDrive{diskNum}]");
            if (!res.IsSafeToBenchmark)
                return res;
        }

        return EvaluateDrive(firstMatched!, label);
    }

    public static DriveBenchmarkSafetyResult EvaluateDrive(StorageDriveInfo drive, string? targetLabel = null)
    {
        var label = $"{drive.Model} ({targetLabel ?? drive.DriveLettersDisplay})";
        var faults = new List<string>();
        bool hardCritical = false;

        if (drive.SmartOverallPassed == false)
        {
            faults.Add("SMART overall self-assessment FAILED");
            hardCritical = true;
        }
        if (drive.CriticalWarningFlags is > 0)
        {
            faults.Add($"NVMe critical warning active (0x{drive.CriticalWarningFlags:X2})");
            hardCritical = true;
        }
        if (drive.UncorrectableSectors is > 0)
        {
            faults.Add($"{drive.UncorrectableSectors:N0} offline uncorrectable sector(s)");
            hardCritical = true;
        }
        if (drive.PendingSectors is > 0)
        {
            faults.Add($"{drive.PendingSectors:N0} current pending sector(s)");
            if (drive.PendingSectors >= 1) hardCritical = true;
        }
        if (drive.ReallocatedSectors is > 0)
        {
            faults.Add($"{drive.ReallocatedSectors:N0} reallocated sector(s)");
            if (drive.ReallocatedSectors > 10) hardCritical = true;
        }
        if (drive.MediaErrors is > 0)
        {
            faults.Add($"{drive.MediaErrors:N0} media / uncorrectable read error(s)");
            if (drive.MediaErrors > 10 || drive.MediaKind == StorageMediaKind.NvmeSsd) hardCritical = true;
        }
        if (drive.WearLevelUsedPercent is >= 92)
        {
            faults.Add($"SSD rated wear critical ({drive.WearLevelUsedPercent:F0}%)");
            hardCritical = true;
        }
        if (drive.HealthState == HealthState.Critical)
        {
            hardCritical = true;
            if (faults.Count == 0) faults.Add($"Critical drive health ({drive.HealthSummary})");
        }
        else if (drive.HealthState == HealthState.Warning && faults.Count == 0)
        {
            faults.Add($"Warning drive health ({drive.HealthSummary})");
        }
        else if (drive.MediaKind == StorageMediaKind.Hdd &&
                 drive.HealthState == HealthState.Unknown &&
                 drive.SmartOverallPassed != true &&
                 faults.Count == 0)
        {
            faults.Add("Mechanical HDD SMART health is Unknown or unreadable (standby/standard-mode unverified)");
        }

        if (faults.Count > 0)
        {
            var severity = hardCritical ? "CRITICAL" : "WARNING";
            var summary =
                $"BENCHMARK BLOCKED ({severity}): {label} reports SMART health anomalies ({string.Join("; ", faults)}). " +
                "Intensive disk benchmarks and stress tests are disabled by default to protect your data from further degradation. Back up important data immediately.";
            return new DriveBenchmarkSafetyResult(
                IsSafeToBenchmark: false,
                IsHardBlockedCritical: hardCritical,
                TargetDriveLabel: label,
                MatchedPhysicalDrive: drive,
                EvaluatedHealth: hardCritical ? HealthState.Critical : HealthState.Warning,
                SummaryMessage: summary,
                FaultIndicators: faults);
        }

        return new DriveBenchmarkSafetyResult(
            IsSafeToBenchmark: true,
            IsHardBlockedCritical: false,
            TargetDriveLabel: label,
            MatchedPhysicalDrive: drive,
            EvaluatedHealth: drive.HealthState,
            SummaryMessage: $"Target physical drive {label} passed SMART safety pre-check.",
            FaultIndicators: []);
    }

    public static string NormalizeDriveLetter(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        var trimmed = path.Trim();
        if (trimmed.Length >= 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':')
            return $"{char.ToUpperInvariant(trimmed[0])}:";
        return string.Empty;
    }
}
