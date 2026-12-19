using System.Globalization;
using System.Management;
using System.Xml.Linq;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Infrastructure.Hardware;

namespace SystemPulsePro.Infrastructure.System;

public sealed class ComputerAgeAndUsageService
{
    public const string BootShutdownXPath =
        "*[System[" +
        "(Provider[@Name='Microsoft-Windows-Kernel-General'] and (EventID=12 or EventID=13)) or " +
        "(Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41) or " +
        "(Provider[@Name='User32'] and EventID=1074) or " +
        "(Provider[@Name='EventLog'] and (EventID=6005 or EventID=6006 or EventID=6008))" +
        "]]";

    private DateTime? _cachedBiosDateUtc;
    private DateTime? _cachedWindowsInstallDateUtc;
    private DateTime? _cachedLastBootUtc;
    private FirmwareBootMode _cachedBootMode = FirmwareBootMode.Unknown;
    private IReadOnlyList<HardwareManufactureDateInfo> _cachedHardwareDates = [];
    private IReadOnlyList<BootShutdownEvent> _cachedRecentEvents = [];
    private int? _cachedBootCount;
    private int? _cachedCleanShutdownCount;
    private int? _cachedUnexpectedShutdownCount;
    private DateTime? _cachedEarliestEventUtc;
    private string _cachedEventLogNote = "Not yet queried.";
    private bool _hasLoadedStaticData;

    public void RefreshStaticData()
    {
        _cachedBootMode = Win32NativeApi.GetFirmwareBootMode();
        _cachedBiosDateUtc = QueryBiosReleaseDateUtc();

        var wmiInstall = QueryWindowsInstallDateUtc();
        var regInstall = Win32NativeApi.TryGetWindowsInstallDateFromRegistry();
        _cachedWindowsInstallDateUtc = (wmiInstall, regInstall) switch
        {
            (DateTime a, DateTime b) => a <= b ? a : b,
            (DateTime a, null) => a,
            (null, DateTime b) => b,
            _ => null
        };

        _cachedLastBootUtc = QueryLastBootTimeUtc()
            ?? DateTime.UtcNow - TimeSpan.FromMilliseconds(Win32NativeApi.GetTickCount64());

        _cachedHardwareDates = QueryHardwareManufactureDates();
        LoadBootShutdownHistory();
        _hasLoadedStaticData = true;
    }

    public ComputerAgeAndUsageInfo BuildCurrentInfo(IReadOnlyList<StorageDriveInfo>? drives = null)
    {
        if (!_hasLoadedStaticData)
            RefreshStaticData();

        var uptime = TimeSpan.FromMilliseconds(Win32NativeApi.GetTickCount64());
        var lastBoot = _cachedLastBootUtc ?? (DateTime.UtcNow - uptime);

        return ComputerAgeEstimator.Estimate(
            _cachedBiosDateUtc,
            _cachedWindowsInstallDateUtc,
            lastBoot,
            uptime,
            _cachedBootMode,
            _cachedHardwareDates,
            _cachedRecentEvents,
            _cachedBootCount,
            _cachedCleanShutdownCount,
            _cachedUnexpectedShutdownCount,
            _cachedEarliestEventUtc,
            _cachedEventLogNote,
            drives);
    }

    public FirmwareBootMode GetBootMode()
    {
        if (!_hasLoadedStaticData)
            _cachedBootMode = Win32NativeApi.GetFirmwareBootMode();
        return _cachedBootMode;
    }

    private void LoadBootShutdownHistory()
    {
        var xmlList = Win32NativeApi.TryReadSystemEventLogXml(BootShutdownXPath, maxEvents: 600);
        if (xmlList.Count == 0)
        {
            _cachedRecentEvents = [];
            _cachedBootCount = null;
            _cachedCleanShutdownCount = null;
            _cachedUnexpectedShutdownCount = null;
            _cachedEarliestEventUtc = null;
            _cachedEventLogNote = "Windows System Event Log returned no boot/shutdown records or access was restricted.";
            return;
        }

        var parsed = new List<BootShutdownEvent>();
        var bootTimes = new List<DateTime>();
        var cleanShutdownTimes = new List<DateTime>();
        var unexpectedShutdownTimes = new List<DateTime>();
        DateTime? earliest = null;

        foreach (var xml in xmlList)
        {
            var ev = ParseEventXml(xml);
            if (ev is null) continue;

            if (!earliest.HasValue || ev.TimestampUtc < earliest.Value)
                earliest = ev.TimestampUtc;

            // Deduplicate paired Windows events logged during the same boot/shutdown transition
            // (e.g. EventID 12 + 6005 on boot; 13 + 6006 + 1074 on clean shutdown; 41 + 6008 on unexpected shutdown)
            switch (ev.EventId)
            {
                case 6005:
                case 12:
                    AddDistinctTimestamp(bootTimes, ev.TimestampUtc, windowSeconds: 90);
                    break;
                case 6006:
                case 13:
                case 1074:
                    AddDistinctTimestamp(cleanShutdownTimes, ev.TimestampUtc, windowSeconds: 90);
                    break;
                case 6008:
                case 41:
                    AddDistinctTimestamp(unexpectedShutdownTimes, ev.TimestampUtc, windowSeconds: 180);
                    break;
            }

            if (parsed.Count < 45)
                parsed.Add(ev);
        }

        _cachedRecentEvents = parsed;
        _cachedBootCount = bootTimes.Count;
        _cachedCleanShutdownCount = cleanShutdownTimes.Count;
        _cachedUnexpectedShutdownCount = unexpectedShutdownTimes.Count;
        _cachedEarliestEventUtc = earliest;
        _cachedEventLogNote = earliest.HasValue
            ? $"Analyzed {xmlList.Count} Windows System Event Log records back to {earliest.Value.ToLocalTime():yyyy-MM-dd} (deduplicated paired boot/shutdown events)."
            : $"Analyzed {xmlList.Count} Windows System Event Log records.";
    }

    private static void AddDistinctTimestamp(List<DateTime> list, DateTime ts, int windowSeconds)
    {
        foreach (var existing in list)
        {
            if (Math.Abs((existing - ts).TotalSeconds) <= windowSeconds)
                return;
        }
        list.Add(ts);
    }

    public static BootShutdownEvent? ParseEventXml(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return null;
        try
        {
            var doc = XDocument.Parse(xml);
            XNamespace ns = doc.Root?.Name.Namespace ?? XNamespace.None;
            var sys = doc.Root?.Element(ns + "System");
            if (sys is null) return null;

            if (!int.TryParse(sys.Element(ns + "EventID")?.Value, out int eventId))
                return null;

            var provider = sys.Element(ns + "Provider")?.Attribute("Name")?.Value ?? "System";
            var timeStr = sys.Element(ns + "TimeCreated")?.Attribute("SystemTime")?.Value;
            if (string.IsNullOrWhiteSpace(timeStr) ||
                !DateTime.TryParse(timeStr, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var tsUtc))
                return null;

            var (type, summary) = eventId switch
            {
                12 => ("Boot", "Operating system started (Kernel-General)"),
                13 => ("Clean Shutdown", "Operating system shutting down (Kernel-General)"),
                41 => ("Unexpected Shutdown", "System rebooted without cleanly shutting down first (Kernel-Power 41)"),
                1074 => ("Planned Restart/Shutdown", "System shutdown or restart initiated cleanly (User32 1074)"),
                6005 => ("Boot", "Event Log service started during boot (EventLog 6005)"),
                6006 => ("Clean Shutdown", "Event Log service stopped cleanly during shutdown (EventLog 6006)"),
                6008 => ("Unexpected Shutdown", "Previous system shutdown was unexpected (EventLog 6008)"),
                _ => ("System Event", $"System Event ID {eventId}")
            };

            return new BootShutdownEvent(tsUtc, type, eventId, provider, summary);
        }
        catch
        {
            return null;
        }
    }

    private static DateTime? QueryBiosReleaseDateUtc()
    {
        DateTime? result = null;
        WmiHardwareInventoryService.QueryWmi("root\\CIMV2", "SELECT ReleaseDate FROM Win32_BIOS", obj =>
        {
            result ??= ParseWmiTimestamp(obj["ReleaseDate"]?.ToString());
        });
        return result;
    }

    private static DateTime? QueryWindowsInstallDateUtc()
    {
        DateTime? result = null;
        WmiHardwareInventoryService.QueryWmi("root\\CIMV2", "SELECT InstallDate FROM Win32_OperatingSystem", obj =>
        {
            result ??= ParseWmiTimestamp(obj["InstallDate"]?.ToString());
        });
        return result;
    }

    private static DateTime? QueryLastBootTimeUtc()
    {
        DateTime? result = null;
        WmiHardwareInventoryService.QueryWmi("root\\CIMV2", "SELECT LastBootUpTime FROM Win32_OperatingSystem", obj =>
        {
            result ??= ParseWmiTimestamp(obj["LastBootUpTime"]?.ToString());
        });
        return result;
    }

    private static IReadOnlyList<HardwareManufactureDateInfo> QueryHardwareManufactureDates()
    {
        var list = new List<HardwareManufactureDateInfo>();

        // 1. Internal ACPI Battery manufacture date (when exposed by smart battery firmware)
        WmiHardwareInventoryService.QueryWmi("root\\WMI", "SELECT DeviceName, ManufactureDate FROM BatteryStaticData", obj =>
        {
            var devName = WmiHardwareInventoryService.Clean(obj["DeviceName"]) ?? "Internal Battery";
            var rawDate = WmiHardwareInventoryService.Clean(obj["ManufactureDate"]);
            var parsed = ParseWmiTimestamp(rawDate);
            if (parsed.HasValue && parsed.Value.Year >= 2005 && parsed.Value <= DateTime.UtcNow.AddDays(2))
            {
                list.Add(new HardwareManufactureDateInfo(
                    "Internal Battery",
                    devName,
                    parsed,
                    parsed.Value.ToString("yyyy-MM-dd"),
                    "ACPI WMI BatteryStaticData"));
            }
        });

        // 2. Display / Monitor EDID manufacture week & year (root\WMI WmiMonitorID)
        WmiHardwareInventoryService.QueryWmi("root\\WMI", "SELECT InstanceName, UserFriendlyName, WeekOfManufacture, YearOfManufacture FROM WmiMonitorID", obj =>
        {
            var year = WmiHardwareInventoryService.TryGetInt(obj, "YearOfManufacture");
            var week = WmiHardwareInventoryService.TryGetInt(obj, "WeekOfManufacture");
            if (!year.HasValue || year.Value < 2000 || year.Value > DateTime.UtcNow.Year + 1)
                return;

            string friendly = DecodeUInt16String(obj["UserFriendlyName"]) ?? "Display Panel";
            string instance = WmiHardwareInventoryService.Clean(obj["InstanceName"]) ?? string.Empty;
            bool likelyInternal = instance.Contains("LGD", StringComparison.OrdinalIgnoreCase)
                                  || instance.Contains("BOE", StringComparison.OrdinalIgnoreCase)
                                  || instance.Contains("AUO", StringComparison.OrdinalIgnoreCase)
                                  || instance.Contains("CMN", StringComparison.OrdinalIgnoreCase)
                                  || instance.Contains("SHP", StringComparison.OrdinalIgnoreCase)
                                  || friendly.Contains("Internal", StringComparison.OrdinalIgnoreCase);

            int clampedWeek = week is >= 1 and <= 53 ? week.Value : 1;
            var approxDate = new DateTime(year.Value, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays((clampedWeek - 1) * 7);
            var displayStr = week is >= 1 and <= 53 ? $"{year.Value} (Week {week.Value:D2})" : $"{year.Value}";

            list.Add(new HardwareManufactureDateInfo(
                likelyInternal ? "Display Panel (EDID)" : "External Monitor (EDID)",
                friendly,
                approxDate,
                displayStr,
                "Windows WMI EDID (WmiMonitorID)"));
        });

        return list;
    }

    private static string? DecodeUInt16String(object? raw)
    {
        if (raw is not ushort[] arr || arr.Length == 0) return null;
        var chars = arr.TakeWhile(c => c != 0).Select(c => (char)c).ToArray();
        var s = new string(chars).Trim();
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }

    private static DateTime? ParseWmiTimestamp(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try
        {
            var dt = ManagementDateTimeConverter.ToDateTime(raw);
            return dt.ToUniversalTime();
        }
        catch { }

        if (raw.Length >= 8 &&
            int.TryParse(raw[..4], out int y) &&
            int.TryParse(raw[4..6], out int m) &&
            int.TryParse(raw[6..8], out int d) &&
            y is >= 1995 and <= 2100 && m is >= 1 and <= 12 && d is >= 1 and <= 31)
        {
            return new DateTime(y, m, d, 0, 0, 0, DateTimeKind.Utc);
        }

        return null;
    }
}
