using System.Text.RegularExpressions;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Drivers;

/// <summary>
/// Evaluates Windows driver compatibility, numeric version ordering, OEM specificity,
/// Windows driver ranking, high-risk driver protection, and confirmed downgrade detection.
/// </summary>
public static partial class DriverCompatibilityEvaluator
{
    public static int CompareNumericVersions(string? left, string? right)
    {
        var l = ParseNumericVersion(left);
        var r = ParseNumericVersion(right);
        if (l is null && r is null) return 0;
        if (l is null) return -1;
        if (r is null) return 1;

        for (int i = 0; i < 4; i++)
        {
            int cmp = l[i].CompareTo(r[i]);
            if (cmp != 0) return cmp;
        }
        return 0;
    }

    public static long[]? ParseNumericVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return null;
        var match = NumericVersionRegex().Match(version.Trim());
        if (!match.Success) return null;

        var parts = match.Value.Split('.');
        var result = new long[4];
        for (int i = 0; i < Math.Min(4, parts.Length); i++)
        {
            if (!long.TryParse(parts[i], out result[i]))
                return null;
        }
        return result;
    }

    public static DriverDeviceCategory ClassifyCategory(string? deviceClass, string? deviceName, IReadOnlyList<string>? hardwareIds = null)
    {
        string cls = (deviceClass ?? string.Empty).Trim();
        string name = (deviceName ?? string.Empty).Trim();
        string hw = hardwareIds is { Count: > 0 } ? string.Join(" ", hardwareIds) : string.Empty;

        if (cls.Equals("Display", StringComparison.OrdinalIgnoreCase))
            return DriverDeviceCategory.Graphics;
        if (cls.Equals("MEDIA", StringComparison.OrdinalIgnoreCase) || cls.Equals("AudioEndpoint", StringComparison.OrdinalIgnoreCase))
            return DriverDeviceCategory.Audio;
        if (cls.Equals("Bluetooth", StringComparison.OrdinalIgnoreCase) || name.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase))
            return DriverDeviceCategory.Bluetooth;
        if (cls.Equals("Net", StringComparison.OrdinalIgnoreCase))
        {
            if (name.Contains("Wi-Fi", StringComparison.OrdinalIgnoreCase) || name.Contains("Wireless", StringComparison.OrdinalIgnoreCase) || name.Contains("802.11", StringComparison.OrdinalIgnoreCase) || name.Contains("WLAN", StringComparison.OrdinalIgnoreCase))
                return DriverDeviceCategory.WiFi;
            return DriverDeviceCategory.Network;
        }
        if (cls.Equals("SCSIAdapter", StringComparison.OrdinalIgnoreCase) || cls.Equals("HDC", StringComparison.OrdinalIgnoreCase) || name.Contains("NVMe", StringComparison.OrdinalIgnoreCase) || name.Contains("AHCI", StringComparison.OrdinalIgnoreCase) || name.Contains("RAID", StringComparison.OrdinalIgnoreCase))
            return DriverDeviceCategory.StorageControllers;
        if (cls.Equals("USB", StringComparison.OrdinalIgnoreCase) || cls.Equals("USBDevice", StringComparison.OrdinalIgnoreCase))
            return DriverDeviceCategory.Usb;
        if (cls.Equals("Camera", StringComparison.OrdinalIgnoreCase) || cls.Equals("Image", StringComparison.OrdinalIgnoreCase))
            return DriverDeviceCategory.Camera;
        if (name.Contains("Touchpad", StringComparison.OrdinalIgnoreCase) || name.Contains("Synaptics", StringComparison.OrdinalIgnoreCase) || name.Contains("ELAN", StringComparison.OrdinalIgnoreCase) || name.Contains("Precision Touch", StringComparison.OrdinalIgnoreCase))
            return DriverDeviceCategory.Touchpad;
        if (cls.Equals("Keyboard", StringComparison.OrdinalIgnoreCase) || cls.Equals("Mouse", StringComparison.OrdinalIgnoreCase) || cls.Equals("HIDClass", StringComparison.OrdinalIgnoreCase))
            return DriverDeviceCategory.KeyboardAndMouse;
        if (cls.Equals("Printer", StringComparison.OrdinalIgnoreCase) || cls.Equals("PrintQueue", StringComparison.OrdinalIgnoreCase))
            return DriverDeviceCategory.Printers;
        if (name.Contains("Chipset", StringComparison.OrdinalIgnoreCase) || name.Contains("SMBus", StringComparison.OrdinalIgnoreCase) || name.Contains("PCI Express Root", StringComparison.OrdinalIgnoreCase) || name.Contains("LPC Controller", StringComparison.OrdinalIgnoreCase) || name.Contains("Management Engine", StringComparison.OrdinalIgnoreCase) || name.Contains("PSP", StringComparison.OrdinalIgnoreCase))
            return DriverDeviceCategory.Chipset;
        if (cls.Equals("System", StringComparison.OrdinalIgnoreCase) || cls.Equals("Firmware", StringComparison.OrdinalIgnoreCase) || cls.Equals("SecurityDevices", StringComparison.OrdinalIgnoreCase) || hw.StartsWith("ACPI\\", StringComparison.OrdinalIgnoreCase))
            return DriverDeviceCategory.SystemDevices;

        return DriverDeviceCategory.OtherDevices;
    }

    /// <summary>
    /// Identifies high-risk devices that MUST be excluded from ordinary bulk installation
    /// and presented as Advanced Review items.
    /// </summary>
    public static (bool IsHighRisk, string? Reason) EvaluateHighRisk(InstalledDriverDevice device)
    {
        string cls = device.DeviceClass ?? string.Empty;
        string name = device.DeviceName ?? string.Empty;

        if (cls.Equals("Firmware", StringComparison.OrdinalIgnoreCase) || name.Contains("UEFI", StringComparison.OrdinalIgnoreCase) || name.Contains("BIOS", StringComparison.OrdinalIgnoreCase) || name.Contains("System Firmware", StringComparison.OrdinalIgnoreCase))
            return (true, "Firmware / BIOS / UEFI component — firmware flashing is not performed by SystemPulse Pro.");

        if (device.Category == DriverDeviceCategory.StorageControllers || cls.Equals("SCSIAdapter", StringComparison.OrdinalIgnoreCase) || cls.Equals("HDC", StringComparison.OrdinalIgnoreCase) || name.Contains("NVMe", StringComparison.OrdinalIgnoreCase) || name.Contains("SATA", StringComparison.OrdinalIgnoreCase) || name.Contains("RAID", StringComparison.OrdinalIgnoreCase))
            return (true, "Boot-critical storage controller (NVMe/SATA/RAID) — excluded from bulk installation.");

        if (cls.Equals("SecurityDevices", StringComparison.OrdinalIgnoreCase) || name.Contains("TPM", StringComparison.OrdinalIgnoreCase) || name.Contains("Trusted Platform", StringComparison.OrdinalIgnoreCase) || name.Contains("Security Processor", StringComparison.OrdinalIgnoreCase))
            return (true, "Security processor / TPM component — requires advanced manual review.");

        if (device.Category == DriverDeviceCategory.Chipset || name.Contains("PCI Bus", StringComparison.OrdinalIgnoreCase) || name.Contains("ACPI", StringComparison.OrdinalIgnoreCase) || name.Contains("Power Management", StringComparison.OrdinalIgnoreCase))
            return (true, "Critical chipset, system bus, or power-management driver — excluded from bulk installation.");

        return (false, null);
    }

    /// <summary>
    /// Computes Windows-style driver match tier and rank score (lower rank = better match).
    /// Returns (MatchTier.None, int.MaxValue) if incompatible on architecture, OS build, or hardware IDs.
    /// </summary>
    public static (DriverMatchTier Tier, int Rank, string Reason) EvaluateMatch(
        InstalledDriverDevice device,
        DriverIndexEntry candidate,
        int osMajorVersion = 10,
        int osBuildNumber = 22631,
        string osArchitecture = "x64")
    {
        // 1. Architecture check (strict)
        if (!string.Equals(candidate.Architecture, osArchitecture, StringComparison.OrdinalIgnoreCase))
            return (DriverMatchTier.None, int.MaxValue, $"Architecture mismatch ({candidate.Architecture} vs {osArchitecture}).");

        // 2. OS version & build check
        if (osMajorVersion < candidate.MinWindowsMajor || osBuildNumber < candidate.MinWindowsBuild)
            return (DriverMatchTier.None, int.MaxValue, $"Requires Windows {candidate.MinWindowsMajor} build {candidate.MinWindowsBuild}+.");
        if (candidate.MaxWindowsBuild.HasValue && osBuildNumber > candidate.MaxWindowsBuild.Value)
            return (DriverMatchTier.None, int.MaxValue, $"Not validated above Windows build {candidate.MaxWindowsBuild.Value}.");

        // 3. Signature check
        if (!candidate.IsSignedWhql)
            return (DriverMatchTier.None, int.MaxValue, "Package is unsigned or lacks Windows-trusted catalog signature.");

        // 4. Hardware ID & Compatible ID matching (Windows PnP ranking rules)
        var candHwSet = new HashSet<string>(candidate.HardwareIds.Select(NormalizeId), StringComparer.OrdinalIgnoreCase);
        var candCompSet = new HashSet<string>(candidate.CompatibleIds.Select(NormalizeId), StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < device.HardwareIds.Count; i++)
        {
            string norm = NormalizeId(device.HardwareIds[i]);
            if (candHwSet.Contains(norm))
            {
                bool hasSubsys = norm.Contains("SUBSYS_", StringComparison.OrdinalIgnoreCase);
                bool hasRev = norm.Contains("REV_", StringComparison.OrdinalIgnoreCase);
                var tier = (hasSubsys && hasRev) ? DriverMatchTier.ExactHardwareId
                    : (hasSubsys ? DriverMatchTier.HardwareIdSubsystem : DriverMatchTier.HardwareIdBase);
                int rank = tier switch
                {
                    DriverMatchTier.ExactHardwareId => 0x0000 + i,
                    DriverMatchTier.HardwareIdSubsystem => 0x0010 + i,
                    _ => 0x0020 + i
                };
                return (tier, rank, $"Matched Hardware ID '{device.HardwareIds[i]}' ({tier}).");
            }
        }

        // Fallback: Compatible ID match (higher rank number = lower priority)
        for (int i = 0; i < device.CompatibleIds.Count; i++)
        {
            string norm = NormalizeId(device.CompatibleIds[i]);
            if (candHwSet.Contains(norm) || candCompSet.Contains(norm))
            {
                int rank = 0x2000 + i;
                return (DriverMatchTier.CompatibleId, rank, $"Matched Compatible ID '{device.CompatibleIds[i]}' (generic match).");
            }
        }

        return (DriverMatchTier.None, int.MaxValue, "No matching Hardware ID or Compatible ID.");
    }

    /// <summary>
    /// Enforces OEM customization safety: do not recommend a generic Compatible-ID or non-OEM driver
    /// over an already-installed OEM-specific driver merely because the generic driver has a newer version.
    /// </summary>
    public static bool IsBlockedByOemSpecificityGuard(InstalledDriverDevice device, DriverIndexEntry candidate, DriverMatchTier matchTier)
    {
        if (!device.HasDriverInstalled || device.IsInboxMicrosoftDriver)
            return false;

        bool installedLooksOem = !string.IsNullOrWhiteSpace(device.DriverProvider)
            && !device.DriverProvider.Equals("Microsoft", StringComparison.OrdinalIgnoreCase)
            && device.HardwareIds.Any(h => h.Contains("SUBSYS_", StringComparison.OrdinalIgnoreCase));

        // If the installed driver is vendor/OEM-specific and the candidate is only a generic Compatible ID match -> block auto-recommend
        if (installedLooksOem && matchTier == DriverMatchTier.CompatibleId && !candidate.IsOemSpecific)
            return true;

        return false;
    }

    /// <summary>
    /// Confirms a genuine downgrade ONLY when local SQLite installation history records a previously installed
    /// newer comparable driver from the same provider/device that was replaced by an older version.
    /// </summary>
    public static string? DetectConfirmedDowngrade(
        InstalledDriverDevice device,
        IReadOnlyList<DriverVersionHistoryRecord> localHistory)
    {
        if (!device.HasDriverInstalled || string.IsNullOrWhiteSpace(device.DriverVersion) || localHistory.Count == 0)
            return null;

        string? highestPrevious = null;
        foreach (var hist in localHistory)
        {
            if (string.IsNullOrWhiteSpace(hist.Version)) continue;
            // Must be comparable provider (or non-empty matching provider)
            if (!string.IsNullOrWhiteSpace(device.DriverProvider)
                && !string.IsNullOrWhiteSpace(hist.Provider)
                && !hist.Provider.Equals(device.DriverProvider, StringComparison.OrdinalIgnoreCase))
                continue;

            if (CompareNumericVersions(hist.Version, device.DriverVersion) > 0)
            {
                if (highestPrevious is null || CompareNumericVersions(hist.Version, highestPrevious) > 0)
                    highestPrevious = hist.Version;
            }
        }
        return highestPrevious;
    }

    public static string NormalizeId(string id) => (id ?? string.Empty).Trim().ToUpperInvariant();

    [GeneratedRegex(@"\d+(?:\.\d+){1,3}")]
    private static partial Regex NumericVersionRegex();
}
