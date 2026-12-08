using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Parsers;

public sealed record RawPartitionEntry(
    int PartitionNumber,
    long OffsetBytes,
    long SizeBytes,
    string? DriveLetter,
    string? VolumeLabel,
    string? FileSystem,
    string? GptTypeGuid,
    int? MbrType,
    bool IsBoot,
    bool IsSystem,
    bool IsActive,
    bool IsHidden);

public static class DiskPartitionLayoutBuilder
{
    private const string EfiSystemGuid = "{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}";
    private const string MicrosoftReservedGuid = "{e3c9e316-0b5c-4db8-817d-f92df00215ae}";
    private const string WindowsRecoveryGuid = "{de94bba4-06d1-4d40-a16a-bfd50179d6ac}";
    private const string BasicDataGuid = "{ebd0a0a2-b9e5-4433-87c0-68b6b72699c7}";
    private const string LinuxFilesystemGuid = "{0fc63daf-8483-4772-8e79-3d69d8477de4}";
    private const string LinuxSwapGuid = "{0657fd6d-a4ab-43c4-84e5-0933c84b4f4f}";
    private const string LinuxHomeGuid = "{933ac7e1-2eb4-4f13-b844-0e14e2aef915}";
    private const string LinuxLvmGuid = "{e6d6d379-f507-44c2-a23c-238f2a3df928}";
    private const long MinSignificantUnallocatedBytes = 16L * 1024 * 1024; // Ignore <16 MiB GPT/MBR alignment padding

    public static DiskPartitionLayout Build(
        int diskIndex,
        PartitionStyle style,
        long? capacityBytes,
        int? logicalSectorSize,
        int? physicalSectorSize,
        FirmwareBootMode bootMode,
        IReadOnlyList<RawPartitionEntry> rawPartitions,
        string? diagnosticNotes = null)
    {
        var ordered = rawPartitions
            .Where(p => p.SizeBytes > 0)
            .OrderBy(p => p.OffsetBytes)
            .ToList();

        long allocated = ordered.Sum(p => p.SizeBytes);
        long totalCap = capacityBytes is > 0 ? Math.Max(capacityBytes.Value, allocated) : allocated;
        long unallocatedTotal = totalCap > allocated ? totalCap - allocated : 0;

        var segments = new List<DiskPartitionInfo>();
        long cursor = 0;

        foreach (var raw in ordered)
        {
            // Insert visual unallocated gap if a real unallocated region (>16 MiB) precedes this partition
            if (raw.OffsetBytes > cursor && (raw.OffsetBytes - cursor) >= MinSignificantUnallocatedBytes && totalCap > 0)
            {
                long gap = raw.OffsetBytes - cursor;
                segments.Add(CreateUnallocated(cursor, gap, totalCap));
            }

            var (role, isEfi, isRecovery) = ClassifyRole(raw);
            double pct = totalCap > 0 ? Math.Round((double)raw.SizeBytes / totalCap * 100.0, 2) : 0;

            segments.Add(new DiskPartitionInfo
            {
                PartitionNumber = raw.PartitionNumber,
                OffsetBytes = raw.OffsetBytes,
                SizeBytes = raw.SizeBytes,
                DriveLetter = string.IsNullOrWhiteSpace(raw.DriveLetter) ? null : NormalizeDriveLetter(raw.DriveLetter),
                VolumeLabel = raw.VolumeLabel?.Trim() ?? string.Empty,
                FileSystem = string.IsNullOrWhiteSpace(raw.FileSystem)
                    ? role switch
                    {
                        PartitionRole.MicrosoftReserved => "MSR (Unformatted)",
                        PartitionRole.EfiSystem => "FAT32 (EFI)",
                        PartitionRole.LinuxFilesystem => "Linux FS",
                        PartitionRole.LinuxSwap => "Linux Swap",
                        _ => "N/A"
                    }
                    : raw.FileSystem.Trim(),
                Role = role,
                GptTypeGuid = raw.GptTypeGuid,
                MbrType = raw.MbrType,
                IsBoot = raw.IsBoot,
                IsSystem = raw.IsSystem,
                IsActive = raw.IsActive,
                IsHidden = raw.IsHidden,
                IsEfi = isEfi,
                IsRecovery = isRecovery,
                PercentOfDisk = pct
            });

            cursor = Math.Max(cursor, raw.OffsetBytes + raw.SizeBytes);
        }

        // Trailing unallocated space on disk
        if (totalCap > cursor && (totalCap - cursor) >= MinSignificantUnallocatedBytes)
        {
            segments.Add(CreateUnallocated(cursor, totalCap - cursor, totalCap));
        }
        else if (ordered.Count == 0 && totalCap > 0)
        {
            segments.Add(CreateUnallocated(0, totalCap, totalCap));
        }

        return new DiskPartitionLayout
        {
            DiskIndex = diskIndex,
            PartitionStyle = style,
            CapacityBytes = capacityBytes,
            AllocatedBytes = capacityBytes.HasValue || ordered.Count > 0 ? allocated : null,
            UnallocatedBytes = capacityBytes.HasValue ? unallocatedTotal : null,
            PartitionCount = ordered.Count,
            LogicalSectorSizeBytes = logicalSectorSize,
            PhysicalSectorSizeBytes = physicalSectorSize,
            FirmwareBootMode = bootMode,
            Partitions = segments,
            DiagnosticNotes = diagnosticNotes
        };
    }

    public static (PartitionRole Role, bool IsEfi, bool IsRecovery) ClassifyRole(RawPartitionEntry p)
    {
        var guid = NormalizeGuid(p.GptTypeGuid);

        bool isEfi = string.Equals(guid, EfiSystemGuid, StringComparison.OrdinalIgnoreCase)
                     || p.MbrType == 0xEF;

        bool isRecovery = string.Equals(guid, WindowsRecoveryGuid, StringComparison.OrdinalIgnoreCase)
                          || p.MbrType == 0x27
                          || (p.VolumeLabel?.Contains("Recovery", StringComparison.OrdinalIgnoreCase) == true);

        if (isEfi)
            return (PartitionRole.EfiSystem, true, false);
        if (isRecovery)
            return (PartitionRole.Recovery, false, true);
        if (string.Equals(guid, MicrosoftReservedGuid, StringComparison.OrdinalIgnoreCase))
            return (PartitionRole.MicrosoftReserved, false, false);
        if (string.Equals(guid, LinuxFilesystemGuid, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(guid, LinuxHomeGuid, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(guid, LinuxLvmGuid, StringComparison.OrdinalIgnoreCase) ||
            p.MbrType == 0x83)
            return (PartitionRole.LinuxFilesystem, false, false);
        if (string.Equals(guid, LinuxSwapGuid, StringComparison.OrdinalIgnoreCase) ||
            p.MbrType == 0x82)
            return (PartitionRole.LinuxSwap, false, false);
        if (p.IsBoot || p.IsSystem || p.IsActive)
            return (PartitionRole.SystemBoot, false, false);
        if (string.Equals(guid, BasicDataGuid, StringComparison.OrdinalIgnoreCase) ||
            p.MbrType is 0x07 or 0x0B or 0x0C or 0x06 or 0x0E ||
            !string.IsNullOrWhiteSpace(p.DriveLetter))
            return (PartitionRole.BasicData, false, false);

        return (PartitionRole.Other, false, false);
    }

    private static DiskPartitionInfo CreateUnallocated(long offset, long size, long totalCap) => new()
    {
        PartitionNumber = null,
        OffsetBytes = offset,
        SizeBytes = size,
        DriveLetter = null,
        VolumeLabel = "Unallocated Space",
        FileSystem = "Unallocated",
        Role = PartitionRole.Unallocated,
        PercentOfDisk = totalCap > 0 ? Math.Round((double)size / totalCap * 100.0, 2) : 0
    };

    private static string? NormalizeGuid(string? guid)
    {
        if (string.IsNullOrWhiteSpace(guid)) return null;
        var trimmed = guid.Trim().ToLowerInvariant();
        return trimmed.StartsWith('{') ? trimmed : "{" + trimmed + "}";
    }

    private static string NormalizeDriveLetter(string raw)
    {
        var t = raw.Trim().TrimEnd('\\');
        return t.Length == 1 ? $"{char.ToUpperInvariant(t[0])}:" : t;
    }
}
