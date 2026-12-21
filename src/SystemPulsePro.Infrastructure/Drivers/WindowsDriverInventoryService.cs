using System.Management;
using System.Runtime.InteropServices;
using SystemPulsePro.Core.Drivers;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.Infrastructure.Drivers;

/// <summary>
/// Real read-only Windows Plug-and-Play driver inventory service using Win32_PnPEntity,
/// Win32_PnPSignedDriver, and native cfgmgr32.dll (CM_Locate_DevNodeW / CM_Get_DevNode_Status).
/// Distinguishes present vs hidden devices, disabled devices (CM_PROB_DISABLED = 22) vs missing drivers (28),
/// deduplicates by DeviceInstanceId, and never hardcodes host-specific hardware.
/// </summary>
public sealed class WindowsDriverInventoryService : IDriverInventoryService
{
    private const uint CR_SUCCESS = 0x00000000;
    private const uint CM_LOCATE_DEVNODE_NORMAL = 0x00000000;
    private const uint CM_LOCATE_DEVNODE_PHANTOM = 0x00000001;
    private const uint DN_NEED_RESTART = 0x00000100;
    private const uint DN_HAS_PROBLEM = 0x00000400;

    public Task<IReadOnlyList<InstalledDriverDevice>> EnumerateDevicesAsync(
        bool includeHiddenDevices = false,
        CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<InstalledDriverDevice>>(() =>
        {
            var signedByDeviceId = new Dictionary<string, SignedDriverRow>(StringComparer.OrdinalIgnoreCase);
            var activeNetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                using var netSearcher = new ManagementObjectSearcher("SELECT PNPDeviceID, NetEnabled FROM Win32_NetworkAdapter WHERE NetEnabled = True");
                foreach (ManagementObject obj in netSearcher.Get())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string? pnpId = obj["PNPDeviceID"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(pnpId))
                        activeNetIds.Add(pnpId);
                }
            }
            catch { }

            try
            {
                using var drvSearcher = new ManagementObjectSearcher(
                    "SELECT DeviceID, DeviceName, Manufacturer, DeviceClass, DriverProviderName, DriverVersion, DriverDate, InfName, Signer, IsSigned, CompatID, HardWareID FROM Win32_PnPSignedDriver");
                foreach (ManagementObject obj in drvSearcher.Get())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string? devId = obj["DeviceID"]?.ToString();
                    if (string.IsNullOrWhiteSpace(devId)) continue;

                    DateTime? drvDate = null;
                    string? rawDate = obj["DriverDate"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(rawDate) && rawDate.Length >= 8)
                    {
                        try { drvDate = ManagementDateTimeConverter.ToDateTime(rawDate).ToUniversalTime(); }
                        catch { }
                    }

                    signedByDeviceId[devId] = new SignedDriverRow(
                        DeviceName: obj["DeviceName"]?.ToString(),
                        Manufacturer: obj["Manufacturer"]?.ToString(),
                        DeviceClass: obj["DeviceClass"]?.ToString(),
                        Provider: obj["DriverProviderName"]?.ToString(),
                        Version: obj["DriverVersion"]?.ToString(),
                        DriverDateUtc: drvDate,
                        InfName: obj["InfName"]?.ToString(),
                        Signer: obj["Signer"]?.ToString(),
                        IsSigned: obj["IsSigned"] is bool b && b,
                        CompatId: obj["CompatID"]?.ToString(),
                        HardwareId: obj["HardWareID"]?.ToString());
                }
            }
            catch { }

            var results = new List<InstalledDriverDevice>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string arch = RuntimeInformation.OSArchitecture.ToString().Equals("Arm64", StringComparison.OrdinalIgnoreCase) ? "ARM64" : "x64";

            try
            {
                using var entitySearcher = new ManagementObjectSearcher(
                    "SELECT DeviceID, Name, Manufacturer, PNPClass, ConfigManagerErrorCode, HardwareID, CompatibleID, Present, Status FROM Win32_PnPEntity");
                foreach (ManagementObject obj in entitySearcher.Get())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string? devId = obj["DeviceID"]?.ToString();
                    if (string.IsNullOrWhiteSpace(devId) || !seenIds.Add(devId))
                        continue;

                    // Skip virtual software-only root enumerator noise unless it has a problem or signed driver
                    bool present = obj["Present"] is not bool p || p;
                    int cmErr = obj["ConfigManagerErrorCode"] is uint u ? (int)u : (obj["ConfigManagerErrorCode"] is int i ? i : 0);

                    // Probe live cfgmgr32 devnode status for accurate presence, problem code, and restart-required flag
                    bool needRestart = false;
                    if (CM_Locate_DevNodeW(out uint devInst, devId, includeHiddenDevices ? CM_LOCATE_DEVNODE_PHANTOM : CM_LOCATE_DEVNODE_NORMAL) == CR_SUCCESS)
                    {
                        if (CM_Get_DevNode_Status(out uint statusFlags, out uint probCode, devInst, 0) == CR_SUCCESS)
                        {
                            if ((statusFlags & DN_NEED_RESTART) != 0) needRestart = true;
                            if ((statusFlags & DN_HAS_PROBLEM) != 0 && probCode != 0) cmErr = (int)probCode;
                        }
                    }
                    else
                    {
                        present = false;
                    }

                    if (!present && !includeHiddenDevices)
                        continue;

                    signedByDeviceId.TryGetValue(devId, out var signed);

                    var hwIds = ExtractStringArray(obj["HardwareID"]);
                    if (hwIds.Count == 0 && !string.IsNullOrWhiteSpace(signed?.HardwareId))
                        hwIds.Add(signed.HardwareId);

                    var compIds = ExtractStringArray(obj["CompatibleID"]);
                    if (compIds.Count == 0 && !string.IsNullOrWhiteSpace(signed?.CompatId))
                        compIds.Add(signed.CompatId);

                    // Filter out non-hardware pure software root components without HWIDs unless they have a problem
                    if (hwIds.Count == 0 && compIds.Count == 0 && cmErr == 0)
                        continue;

                    string name = obj["Name"]?.ToString() ?? signed?.DeviceName ?? "Unknown Device";
                    string mfg = obj["Manufacturer"]?.ToString() ?? signed?.Manufacturer ?? "Unknown";
                    string cls = obj["PNPClass"]?.ToString() ?? signed?.DeviceClass ?? string.Empty;
                    string? provider = signed?.Provider;
                    string? version = signed?.Version;
                    string? infName = signed?.InfName;
                    bool hasDriver = !string.IsNullOrWhiteSpace(version) || !string.IsNullOrWhiteSpace(infName);
                    string rawStatus = obj["Status"]?.ToString() ?? "OK";
                    bool isStatusOk = rawStatus.Equals("OK", StringComparison.OrdinalIgnoreCase) && cmErr == 0;
                    bool isDisabled = cmErr == 22;
                    bool isInbox = string.Equals(provider, "Microsoft", StringComparison.OrdinalIgnoreCase)
                                || (!string.IsNullOrWhiteSpace(infName) && !infName.StartsWith("oem", StringComparison.OrdinalIgnoreCase));

                    var category = DriverCompatibilityEvaluator.ClassifyCategory(cls, name, hwIds);

                    results.Add(new InstalledDriverDevice
                    {
                        DeviceInstanceId = devId,
                        DeviceName = name,
                        Manufacturer = mfg,
                        DeviceClass = cls,
                        Category = category,
                        DriverProvider = provider,
                        DriverVersion = version,
                        DriverDateUtc = signed?.DriverDateUtc,
                        InfFileName = infName,
                        DriverPackageName = infName,
                        SignerName = signed?.Signer,
                        IsSigned = signed?.IsSigned ?? false,
                        IsInboxMicrosoftDriver = isInbox,
                        IsPresent = present,
                        IsStatusOk = isStatusOk,
                        IsDisabled = isDisabled,
                        ProblemCode = cmErr,
                        ProblemDescription = cmErr != 0 ? DescribeProblemCode(cmErr) : null,
                        HasDriverInstalled = hasDriver,
                        IsRestartRequired = needRestart,
                        HardwareIds = hwIds,
                        CompatibleIds = compIds,
                        Architecture = arch,
                        IsDchDriver = !isInbox && (signed?.IsSigned == true),
                        IsActiveNetworkAdapter = activeNetIds.Contains(devId)
                    });
                }
            }
            catch { }

            return results
                .OrderBy(d => d.Category)
                .ThenBy(d => d.DeviceName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }, cancellationToken);
    }

    private static List<string> ExtractStringArray(object? value)
    {
        var list = new List<string>();
        if (value is string[] arr)
        {
            foreach (var s in arr)
                if (!string.IsNullOrWhiteSpace(s)) list.Add(s.Trim());
        }
        else if (value is string single && !string.IsNullOrWhiteSpace(single))
        {
            list.Add(single.Trim());
        }
        return list;
    }

    public static string DescribeProblemCode(int code) => code switch
    {
        1 => "Device is not configured correctly (Code 1).",
        10 => "Device cannot start (Code 10).",
        12 => "Not enough free resources for this device (Code 12).",
        14 => "Restart required to finish installation (Code 14).",
        18 => "Reinstall the drivers for this device (Code 18).",
        22 => "Device is disabled in Device Manager (Code 22).",
        28 => "Drivers for this device are not installed (Code 28).",
        31 => "Device is not working properly because Windows cannot load required drivers (Code 31).",
        39 => "Windows cannot load the device driver (Code 39).",
        43 => "Windows has stopped this device because it reported problems (Code 43).",
        52 => "Windows cannot verify the digital signature for the drivers required (Code 52).",
        _ => $"Windows Configuration Manager Problem Code {code}."
    };

    private sealed record SignedDriverRow(
        string? DeviceName, string? Manufacturer, string? DeviceClass, string? Provider,
        string? Version, DateTime? DriverDateUtc, string? InfName, string? Signer,
        bool IsSigned, string? CompatId, string? HardwareId);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint CM_Get_DevNode_Status(out uint pulStatus, out uint pulProblemNumber, uint dnDevInst, uint ulFlags);
}
