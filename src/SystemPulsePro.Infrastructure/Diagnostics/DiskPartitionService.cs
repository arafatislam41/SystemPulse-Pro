using System.Management;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Parsers;
using SystemPulsePro.Infrastructure.Hardware;

namespace SystemPulsePro.Infrastructure.Diagnostics;

/// <summary>
/// Strictly read-only disk partition &amp; geometry inspector.
/// Never modifies partitions, initializes disks, or converts partition styles.
/// </summary>
public sealed class DiskPartitionService
{
    private readonly object _cacheLock = new();
    private Dictionary<int, DiskPartitionLayout>? _cachedLayouts;
    private DateTime _cacheTimestampUtc = DateTime.MinValue;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);

    public Dictionary<int, DiskPartitionLayout> ProbeAllDiskLayouts(bool forceRefresh = false)
    {
        lock (_cacheLock)
        {
            if (!forceRefresh && _cachedLayouts is not null && (DateTime.UtcNow - _cacheTimestampUtc) < CacheTtl)
                return new Dictionary<int, DiskPartitionLayout>(_cachedLayouts);
        }

        var bootMode = Win32NativeApi.GetFirmwareBootMode();
        var layouts = TryProbeViaWindowsStorageApi(bootMode);
        if (layouts.Count == 0)
            layouts = TryProbeViaCimv2Fallback(bootMode);

        lock (_cacheLock)
        {
            _cachedLayouts = layouts;
            _cacheTimestampUtc = DateTime.UtcNow;
        }

        return new Dictionary<int, DiskPartitionLayout>(layouts);
    }

    private static Dictionary<int, DiskPartitionLayout> TryProbeViaWindowsStorageApi(FirmwareBootMode bootMode)
    {
        var result = new Dictionary<int, DiskPartitionLayout>();
        try
        {
            // 1. Read-only volume lookup by drive letter & volume path
            var volumeByLetter = new Dictionary<string, (string Label, string FileSystem)>(StringComparer.OrdinalIgnoreCase);
            var volumeByPath = new Dictionary<string, (string Label, string FileSystem)>(StringComparer.OrdinalIgnoreCase);

            WmiHardwareInventoryService.QueryWmi(
                @"root\Microsoft\Windows\Storage",
                "SELECT DriveLetter, FileSystemLabel, FileSystem, Path FROM MSFT_Volume",
                obj =>
                {
                    var label = WmiHardwareInventoryService.Clean(obj["FileSystemLabel"]) ?? string.Empty;
                    var fs = WmiHardwareInventoryService.Clean(obj["FileSystem"]) ?? "N/A";
                    var path = WmiHardwareInventoryService.Clean(obj["Path"]);
                    if (!string.IsNullOrWhiteSpace(path))
                        volumeByPath[path] = (label, fs);

                    var rawLetter = obj["DriveLetter"]?.ToString()?.Trim('\0', ' ');
                    if (!string.IsNullOrWhiteSpace(rawLetter) && char.IsLetter(rawLetter[0]))
                    {
                        var key = $"{char.ToUpperInvariant(rawLetter[0])}:";
                        volumeByLetter[key] = (label, fs);
                    }
                });

            // 2. Read-only partitions grouped by DiskNumber
            var partitionsByDisk = new Dictionary<int, List<RawPartitionEntry>>();
            WmiHardwareInventoryService.QueryWmi(
                @"root\Microsoft\Windows\Storage",
                "SELECT DiskNumber, PartitionNumber, Offset, Size, DriveLetter, GptType, MbrType, IsBoot, IsSystem, IsActive, IsHidden, AccessPaths FROM MSFT_Partition",
                obj =>
                {
                    var diskNum = WmiHardwareInventoryService.TryGetInt(obj, "DiskNumber");
                    if (!diskNum.HasValue) return;

                    int partNum = WmiHardwareInventoryService.TryGetInt(obj, "PartitionNumber") ?? 0;
                    long offset = WmiHardwareInventoryService.TryGetLong(obj, "Offset") ?? 0;
                    long size = WmiHardwareInventoryService.TryGetLong(obj, "Size") ?? 0;
                    if (size <= 0) return;

                    string? letter = null;
                    var rawLetter = obj["DriveLetter"]?.ToString()?.Trim('\0', ' ');
                    if (!string.IsNullOrWhiteSpace(rawLetter) && char.IsLetter(rawLetter[0]))
                        letter = $"{char.ToUpperInvariant(rawLetter[0])}:";

                    string? volLabel = null;
                    string? fs = null;
                    if (letter is not null && volumeByLetter.TryGetValue(letter, out var vInfo))
                    {
                        volLabel = vInfo.Label;
                        fs = vInfo.FileSystem;
                    }
                    else if (obj["AccessPaths"] is string[] accessPaths)
                    {
                        foreach (var ap in accessPaths)
                        {
                            if (volumeByPath.TryGetValue(ap, out var vpInfo))
                            {
                                volLabel = vpInfo.Label;
                                fs = vpInfo.FileSystem;
                                break;
                            }
                        }
                    }

                    if (!partitionsByDisk.TryGetValue(diskNum.Value, out var list))
                    {
                        list = [];
                        partitionsByDisk[diskNum.Value] = list;
                    }

                    list.Add(new RawPartitionEntry(
                        partNum,
                        offset,
                        size,
                        letter,
                        volLabel,
                        fs,
                        WmiHardwareInventoryService.Clean(obj["GptType"]),
                        WmiHardwareInventoryService.TryGetInt(obj, "MbrType"),
                        WmiHardwareInventoryService.TryGetBool(obj, "IsBoot") ?? false,
                        WmiHardwareInventoryService.TryGetBool(obj, "IsSystem") ?? false,
                        WmiHardwareInventoryService.TryGetBool(obj, "IsActive") ?? false,
                        WmiHardwareInventoryService.TryGetBool(obj, "IsHidden") ?? false));
                });

            // 3. Read-only physical disk geometry & partition style from MSFT_Disk
            WmiHardwareInventoryService.QueryWmi(
                @"root\Microsoft\Windows\Storage",
                "SELECT Number, PartitionStyle, Size, LogicalSectorSize, PhysicalSectorSize FROM MSFT_Disk",
                obj =>
                {
                    var diskNum = WmiHardwareInventoryService.TryGetInt(obj, "Number");
                    if (!diskNum.HasValue) return;

                    var styleCode = WmiHardwareInventoryService.TryGetInt(obj, "PartitionStyle");
                    var style = styleCode switch
                    {
                        0 => PartitionStyle.Raw,
                        1 => PartitionStyle.Mbr,
                        2 => PartitionStyle.Gpt,
                        _ => PartitionStyle.Unknown
                    };

                    var cap = WmiHardwareInventoryService.TryGetLong(obj, "Size");
                    var logSector = WmiHardwareInventoryService.TryGetInt(obj, "LogicalSectorSize");
                    var phySector = WmiHardwareInventoryService.TryGetInt(obj, "PhysicalSectorSize");
                    partitionsByDisk.TryGetValue(diskNum.Value, out var parts);

                    result[diskNum.Value] = DiskPartitionLayoutBuilder.Build(
                        diskNum.Value,
                        style,
                        cap,
                        logSector is > 0 ? logSector : null,
                        phySector is > 0 ? phySector : null,
                        bootMode,
                        parts ?? [],
                        "Read-only layout via Windows Storage API (MSFT_Disk / MSFT_Partition)");
                });
        }
        catch
        {
            // Fall back to CIMV2 below
        }

        return result;
    }

    private static Dictionary<int, DiskPartitionLayout> TryProbeViaCimv2Fallback(FirmwareBootMode bootMode)
    {
        var result = new Dictionary<int, DiskPartitionLayout>();
        try
        {
            var partitionsByDisk = new Dictionary<int, List<RawPartitionEntry>>();
            WmiHardwareInventoryService.QueryWmi(
                @"root\CIMV2",
                "SELECT DiskIndex, Index, DeviceID, StartingOffset, Size, Type, BootPartition, Bootable FROM Win32_DiskPartition",
                obj =>
                {
                    var diskIdx = WmiHardwareInventoryService.TryGetInt(obj, "DiskIndex");
                    if (!diskIdx.HasValue) return;

                    int partIdx = (WmiHardwareInventoryService.TryGetInt(obj, "Index") ?? 0) + 1;
                    long offset = WmiHardwareInventoryService.TryGetLong(obj, "StartingOffset") ?? 0;
                    long size = WmiHardwareInventoryService.TryGetLong(obj, "Size") ?? 0;
                    var typeStr = WmiHardwareInventoryService.Clean(obj["Type"]) ?? string.Empty;
                    bool isBoot = WmiHardwareInventoryService.TryGetBool(obj, "BootPartition") ?? false;
                    bool isActive = WmiHardwareInventoryService.TryGetBool(obj, "Bootable") ?? false;

                    string? letter = null, label = null, fs = null;
                    var partDevId = WmiHardwareInventoryService.Clean(obj["DeviceID"]);
                    if (!string.IsNullOrWhiteSpace(partDevId))
                    {
                        try
                        {
                            using var logSearcher = new ManagementObjectSearcher(
                                $"ASSOCIATORS OF {{Win32_DiskPartition.DeviceID='{partDevId}'}} WHERE AssocClass = Win32_LogicalDiskToPartition");
                            using var logCollection = logSearcher.Get();
                            foreach (ManagementObject ld in logCollection)
                            {
                                using (ld)
                                {
                                    letter = WmiHardwareInventoryService.Clean(ld["DeviceID"]);
                                    label = WmiHardwareInventoryService.Clean(ld["VolumeName"]);
                                    fs = WmiHardwareInventoryService.Clean(ld["FileSystem"]);
                                }
                            }
                        }
                        catch { }
                    }

                    string? inferredGuid = typeStr.Contains("GPT: System", StringComparison.OrdinalIgnoreCase)
                        ? "{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}"
                        : typeStr.Contains("GPT: Basic Data", StringComparison.OrdinalIgnoreCase)
                            ? "{ebd0a0a2-b9e5-4433-87c0-68b6b72699c7}"
                            : typeStr.Contains("GPT: Unknown", StringComparison.OrdinalIgnoreCase) && size < 2L * 1024 * 1024 * 1024
                                ? "{de94bba4-06d1-4d40-a16a-bfd50179d6ac}"
                                : null;

                    if (!partitionsByDisk.TryGetValue(diskIdx.Value, out var list))
                    {
                        list = [];
                        partitionsByDisk[diskIdx.Value] = list;
                    }

                    list.Add(new RawPartitionEntry(
                        partIdx, offset, size, letter, label, fs, inferredGuid, null, isBoot, isBoot, isActive, false));
                });

            WmiHardwareInventoryService.QueryWmi(
                @"root\CIMV2",
                "SELECT Index, Size, BytesPerSector FROM Win32_DiskDrive",
                obj =>
                {
                    var diskIdx = WmiHardwareInventoryService.TryGetInt(obj, "Index");
                    if (!diskIdx.HasValue) return;
                    var cap = WmiHardwareInventoryService.TryGetLong(obj, "Size");
                    var bps = WmiHardwareInventoryService.TryGetInt(obj, "BytesPerSector");
                    partitionsByDisk.TryGetValue(diskIdx.Value, out var parts);

                    var style = parts?.Any(p => !string.IsNullOrWhiteSpace(p.GptTypeGuid)) == true
                        ? PartitionStyle.Gpt
                        : (parts?.Count > 0 ? PartitionStyle.Mbr : PartitionStyle.Unknown);

                    result[diskIdx.Value] = DiskPartitionLayoutBuilder.Build(
                        diskIdx.Value, style, cap, bps is > 0 ? bps : null, null, bootMode, parts ?? [],
                        "Read-only layout via WMI CIMV2 fallback (Win32_DiskPartition)");
                });
        }
        catch { }

        return result;
    }
}
