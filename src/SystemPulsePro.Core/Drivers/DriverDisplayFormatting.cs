using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Drivers;

/// <summary>
/// Centralized human-readable formatting for Driver Manager UI:
/// - Maps internal enums to clean user-facing labels (never raw enum names)
/// - Uses consistent IEC binary units (KiB, MiB, GiB, KiB/s, MiB/s)
/// - Separates Installed Signature, Index-Reported Signature, and Downloaded Package Verification
/// </summary>
public static class DriverDisplayFormatting
{
    public static string FormatStatusLabel(DriverStatus status) => status switch
    {
        DriverStatus.RecommendedUpdate => "Recommended",
        DriverStatus.UpdateAvailable => "Available",
        DriverStatus.OptionalUpdate => "Optional",
        DriverStatus.ReviewRequired => "Review Required",
        DriverStatus.CurrentDriverNewer => "Newer Installed",
        DriverStatus.MissingDriver => "Missing",
        DriverStatus.RestartRequired => "Restart Required",
        DriverStatus.DriverProblem => "Problem",
        DriverStatus.DisabledDevice => "Disabled",
        DriverStatus.Downgraded => "Downgraded",
        DriverStatus.Incompatible => "Blocked",
        DriverStatus.UpToDate => "Up to Date",
        DriverStatus.Unknown => "No Match",
        _ => "No Match"
    };

    public static string FormatActionLabel(DriverStatus status) => status switch
    {
        DriverStatus.RecommendedUpdate => "Update",
        DriverStatus.UpdateAvailable => "Update",
        DriverStatus.OptionalUpdate => "Update",
        DriverStatus.MissingDriver => "Install",
        DriverStatus.Downgraded => "Update",
        DriverStatus.ReviewRequired => "Review",
        _ => "Details"
    };

    public static string FormatMatchTierLabel(DriverMatchTier tier) => tier switch
    {
        DriverMatchTier.ExactHardwareId => "Exact Hardware ID",
        DriverMatchTier.HardwareIdSubsystem => "Subsystem Hardware ID",
        DriverMatchTier.HardwareIdBase => "Base Hardware ID",
        DriverMatchTier.CompatibleId => "Compatible ID Only",
        _ => "No Match"
    };

    public static string FormatIecBytes(long bytes)
    {
        if (bytes < 0) return "Unknown";
        const double KiB = 1024.0;
        const double MiB = 1024.0 * 1024.0;
        const double GiB = 1024.0 * 1024.0 * 1024.0;
        if (bytes >= GiB) return $"{bytes / GiB:F2} GiB";
        if (bytes >= MiB) return $"{bytes / MiB:F2} MiB";
        if (bytes >= KiB) return $"{bytes / KiB:F1} KiB";
        return $"{bytes} B";
    }

    public static string FormatIecSpeed(long bytesPerSecond)
    {
        if (bytesPerSecond <= 0) return "0.0 KiB/s";
        const double KiB = 1024.0;
        const double MiB = 1024.0 * 1024.0;
        if (bytesPerSecond >= MiB) return $"{bytesPerSecond / MiB:F2} MiB/s";
        return $"{bytesPerSecond / KiB:F1} KiB/s";
    }

    public static string FormatEta(TimeSpan? eta)
    {
        if (eta is null || eta.Value < TimeSpan.Zero) return "Calculating...";
        if (eta.Value.TotalHours >= 1)
            return $"{(int)eta.Value.TotalHours:D2}:{eta.Value.Minutes:D2}:{eta.Value.Seconds:D2} remaining";
        return $"{eta.Value.Minutes:D2}:{eta.Value.Seconds:D2} remaining";
    }

    public static string FormatIndexReportedSignature(DriverIndexEntry? entry)
    {
        if (entry is null) return "N/A";
        return !string.IsNullOrWhiteSpace(entry.CatalogFileName)
            ? $"Catalog declared ({entry.CatalogFileName}) — verification pending download"
            : "No catalog declared in index";
    }

    public static string FormatDownloadedPackageVerification(DriverSignatureVerificationResult? verification)
    {
        if (verification is null)
            return "Signature verification pending";
        if (verification.IsValid)
            return $"Verified Publisher ({verification.SignerName}) · Verified Catalog · Verified Package Integrity";
        return $"Blocked — Signature verification failed ({verification.Summary})";
    }

    public static string FormatInstallOutcomeLabel(DriverInstallOutcomeState outcome) => outcome switch
    {
        DriverInstallOutcomeState.Active or DriverInstallOutcomeState.Installed => "Installed successfully",
        DriverInstallOutcomeState.RestartPending => "Restart required",
        DriverInstallOutcomeState.AlreadyCurrent => "Already current",
        DriverInstallOutcomeState.BetterDriverAlreadyInstalled => "Better driver already installed",
        DriverInstallOutcomeState.NoMatchingDevice => "No matching device",
        DriverInstallOutcomeState.Staged => "Staged but not activated",
        DriverInstallOutcomeState.SignatureVerificationFailed => "Signature verification failed",
        DriverInstallOutcomeState.BlockedBySecurity => "Blocked by security policy",
        DriverInstallOutcomeState.CancelledByUser => "Cancelled by user",
        DriverInstallOutcomeState.Skipped => "Skipped",
        DriverInstallOutcomeState.Failed => "Installation failed",
        _ => "Not started"
    };
}
