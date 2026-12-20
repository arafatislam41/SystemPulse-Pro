using System.Buffers.Binary;
using System.Text;
using SharpCompress.Compressors.LZMA;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Drivers;

public sealed record SdiBinaryIndexHeaderInfo(
    bool IsValid,
    int FormatVersion,
    bool IsLzma86Compressed,
    ulong UnpackedSizeBytes,
    string Summary);

public sealed record SdiBinaryDecodeResult(
    bool Succeeded,
    int FormatVersion,
    int InfFileCount,
    int DescriptionCount,
    int HwidCount,
    IReadOnlyList<DriverIndexEntry> Entries,
    string Summary,
    string? ErrorMessage = null);

/// <summary>
/// Clean-room MIT binary index decoder for Snappy Driver Installer (SDI) DP_*.bin files.
/// Decodes the documented "SDW" (v0x204 / v0x205) header, LZMA86 (LZMA1 + optional x86 BCJ
/// executable filter) stream via SharpCompress (MIT), and the five relational payload blocks:
/// inffile (132B), manufacturer_list (16B), desc_list (24B), HWID_list (12B), and text_ind.
/// Zero GPL v3 source code copied from upstream SDI.
/// </summary>
public static class SdiBinaryIndexReader
{
    public const int SupportedVersion204 = 0x204;
    public const int SupportedVersion205 = 0x205;
    public const int SupportedVersion206 = 0x206;

    /// <summary>Hard cap (128 MiB) to protect against decompression bombs and excessive allocations.</summary>
    public const ulong MaxAllowedUnpackedBytes = 128UL * 1024UL * 1024UL;

    private const int InfFileRecordSize205 = 132;
    private const int InfFileRecordSize206 = 148;
    private const int ManufacturerRecordSize = 16;
    private const int DescRecordSize = 24;
    private const int HwidRecordSize = 12;

    // Field indices in data_inffile_t.fields[NUM_VER_NAMES] (11 in v0x204/0x205; 13 in v0x206 with ntarm/ntarm64)
    private const int FieldClass = 1;
    private const int FieldProvider = 2;
    private const int FieldCatalogFile = 3;
    private const int FieldCatalogFileNt = 4;
    private const int FieldCatalogFileNtX86 = 5;
    private const int FieldCatalogFileNtAmd64 = 7;

    public static SdiBinaryIndexHeaderInfo InspectBinaryHeader(byte[] bytes)
    {
        if (bytes is null || bytes.Length < 21)
            return new(false, 0, false, 0, "File too small to be a valid SDI .bin index.");

        if (bytes[0] != (byte)'S' || bytes[1] != (byte)'D' || bytes[2] != (byte)'W')
            return new(false, 0, false, 0, "Invalid magic header (expected 'SDW').");

        int version = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(3, 4));
        if (version != SupportedVersion204 && version != SupportedVersion205 && version != SupportedVersion206)
            return new(false, version, false, 0, $"Unsupported SDI index version 0x{version:X} (expected 0x204, 0x205, or 0x206).");

        // LZMA86 header at offset 7: 1-byte filter flag (0 or 1), 5-byte LZMA props, 8-byte uint64 unpack size
        byte filterFlag = bytes[7];
        bool looksLzma86 = filterFlag is 0 or 1;
        ulong unpackSize = looksLzma86 ? BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(13, 8)) : (ulong)(bytes.Length - 7);

        return new(
            IsValid: true,
            FormatVersion: version,
            IsLzma86Compressed: looksLzma86,
            UnpackedSizeBytes: unpackSize,
            Summary: $"Valid SDI binary index (v0x{version:X}, {(looksLzma86 ? "LZMA86" : "Raw")}, unpacked {unpackSize / 1024.0:F1} KB).");
    }

    public static async Task<SdiBinaryDecodeResult> DecodeBinaryIndexFileAsync(
        string binFilePath,
        long? knownDriverPackBytes = null,
        IReadOnlySet<string>? targetHwidFilter = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(binFilePath) || !File.Exists(binFilePath))
            return Fail("SDI binary index file does not exist.");

        byte[] raw = await File.ReadAllBytesAsync(binFilePath, cancellationToken);
        string packName = Path.GetFileNameWithoutExtension(binFilePath) + ".7z";
        return DecodeBinaryIndex(raw, packName, knownDriverPackBytes, targetHwidFilter, cancellationToken);
    }

    public static SdiBinaryDecodeResult DecodeBinaryIndex(
        byte[] bytes,
        string driverPackName,
        long? knownDriverPackBytes = null,
        IReadOnlySet<string>? targetHwidFilter = null,
        CancellationToken cancellationToken = default)
    {
        var header = InspectBinaryHeader(bytes);
        if (!header.IsValid)
            return Fail(header.Summary, header.FormatVersion);

        if (header.UnpackedSizeBytes == 0 || header.UnpackedSizeBytes > MaxAllowedUnpackedBytes)
            return Fail($"Unpacked index size ({header.UnpackedSizeBytes} bytes) exceeds safety limit ({MaxAllowedUnpackedBytes} bytes).", header.FormatVersion);

        byte[] unpacked;
        try
        {
            unpacked = header.IsLzma86Compressed
                ? DecompressLzma86(bytes.AsSpan(7), header.UnpackedSizeBytes, cancellationToken)
                : bytes.AsSpan(7).ToArray();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail($"Failed to decompress LZMA86 payload: {ex.Message}", header.FormatVersion);
        }

        return ParseUnpackedBlocks(unpacked, header.FormatVersion, driverPackName, knownDriverPackBytes, targetHwidFilter, cancellationToken);
    }

    private static byte[] DecompressLzma86(ReadOnlySpan<byte> payload, ulong expectedUnpackedSize, CancellationToken ct)
    {
        if (payload.Length < 14)
            throw new InvalidDataException("Truncated LZMA86 header.");

        byte filterFlag = payload[0];
        if (filterFlag is not (0 or 1))
            throw new InvalidDataException($"Unsupported LZMA86 filter flag: {filterFlag}.");

        byte[] props = payload.Slice(1, 5).ToArray();
        int targetLen = checked((int)expectedUnpackedSize);
        byte[] output = new byte[targetLen];

        using var inputStream = new MemoryStream(payload.Slice(14).ToArray(), writable: false);
        using var lzma = LzmaStream.Create(props, inputStream, inputStream.Length, targetLen);

        int totalRead = 0;
        while (totalRead < targetLen)
        {
            ct.ThrowIfCancellationRequested();
            int read = lzma.Read(output, totalRead, targetLen - totalRead);
            if (read <= 0)
                break;
            totalRead += read;
        }

        if (totalRead != targetLen)
            throw new InvalidDataException($"Truncated LZMA86 stream: expected {targetLen} bytes, decoded {totalRead} bytes.");

        if (filterFlag == 1)
            ApplyX86BcjDecode(output);

        return output;
    }

    /// <summary>
    /// Standard x86 BCJ (Branch/Call/Jump) reverse filter for E8/E9 32-bit relative displacements.
    /// </summary>
    private static void ApplyX86BcjDecode(byte[] data)
    {
        if (data.Length < 5) return;
        uint prevMask = 0;
        int prevPos = -5;
        int limit = data.Length - 4;
        int pos = 0;

        while (pos < limit)
        {
            byte b = data[pos];
            if (b != 0xE8 && b != 0xE9)
            {
                pos++;
                continue;
            }

            int offset = pos - prevPos;
            prevPos = pos;
            if (offset > 3)
            {
                prevMask = 0;
            }
            else
            {
                prevMask = (prevMask << (offset - 1)) & 7;
                if (prevMask != 0)
                {
                    int checkByteIdx = pos + 4 - GetMaskShift(prevMask);
                    if (checkByteIdx < data.Length && IsMsByte(data[checkByteIdx]))
                    {
                        prevMask = (prevMask << 1) | 1;
                        pos++;
                        continue;
                    }
                }
            }

            if (IsMsByte(data[pos + 4]))
            {
                uint src = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 1, 4));
                while (true)
                {
                    uint dest = src - (uint)(pos + 5);
                    if (prevMask == 0)
                    {
                        src = dest;
                        break;
                    }

                    int shiftBits = GetMaskShift(prevMask) * 8;
                    byte top = (byte)(dest >> (24 - shiftBits));
                    if (!IsMsByte(top))
                    {
                        src = dest;
                        break;
                    }

                    src = dest ^ ((1u << (32 - shiftBits)) - 1u);
                }

                uint masked = (src & 0x00FFFFFFu) | (0u - ((src >> 24) & 1u) << 24);
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(pos + 1, 4), masked);
                pos += 5;
                prevMask = 0;
            }
            else
            {
                prevMask = (prevMask << 1) | 1;
                pos++;
            }
        }
    }

    private static bool IsMsByte(byte b) => b is 0x00 or 0xFF;

    private static int GetMaskShift(uint mask) => mask switch
    {
        1 => 1,
        2 => 2,
        4 => 3,
        _ => 0
    };

    private static SdiBinaryDecodeResult ParseUnpackedBlocks(
        byte[] data,
        int version,
        string driverPackName,
        long? knownDriverPackBytes,
        IReadOnlySet<string>? targetHwidFilter,
        CancellationToken ct)
    {
        int cursor = 0;
        if (!TryReadVectorBlock(data, ref cursor, out var infBlock, out string? err))
            return Fail($"Invalid inffile block: {err}", version);
        if (!TryReadVectorBlock(data, ref cursor, out var mfgBlock, out err))
            return Fail($"Invalid manufacturer block: {err}", version);
        if (!TryReadVectorBlock(data, ref cursor, out var descBlock, out err))
            return Fail($"Invalid desc block: {err}", version);
        if (!TryReadVectorBlock(data, ref cursor, out var hwidBlock, out err))
            return Fail($"Invalid HWID block: {err}", version);
        if (!TryReadVectorBlock(data, ref cursor, out var textBlock, out err))
            return Fail($"Invalid text pool block: {err}", version);

        int infRecordSize = version >= SupportedVersion206 ? InfFileRecordSize206 : InfFileRecordSize205;
        int versionFieldOffset = version >= SupportedVersion206 ? 112 : 96;

        if (infBlock.Length % infRecordSize != 0)
            return Fail($"Malformed inffile block length ({infBlock.Length} is not a multiple of {infRecordSize}).", version);
        if (mfgBlock.Length % ManufacturerRecordSize != 0)
            return Fail($"Malformed manufacturer block length ({mfgBlock.Length} is not a multiple of {ManufacturerRecordSize}).", version);
        if (descBlock.Length % DescRecordSize != 0)
            return Fail($"Malformed desc block length ({descBlock.Length} is not a multiple of {DescRecordSize}).", version);
        if (hwidBlock.Length % HwidRecordSize != 0)
            return Fail($"Malformed HWID block length ({hwidBlock.Length} is not a multiple of {HwidRecordSize}).", version);

        int infCount = infBlock.Length / infRecordSize;
        int mfgCount = mfgBlock.Length / ManufacturerRecordSize;
        int descCount = descBlock.Length / DescRecordSize;
        int hwidCount = hwidBlock.Length / HwidRecordSize;

        // Group HWIDs and Compatible IDs by desc_index
        var primaryHwidsByDesc = new Dictionary<uint, List<string>>();
        var compatHwidsByDesc = new Dictionary<uint, List<string>>();

        for (int i = 0; i < hwidCount; i++)
        {
            if ((i & 0x3FF) == 0) ct.ThrowIfCancellationRequested();
            int off = i * HwidRecordSize;
            uint descIdx = BinaryPrimitives.ReadUInt32LittleEndian(hwidBlock.Slice(off, 4));
            int infPos = BinaryPrimitives.ReadInt32LittleEndian(hwidBlock.Slice(off + 4, 4));
            uint hwidOfst = BinaryPrimitives.ReadUInt32LittleEndian(hwidBlock.Slice(off + 8, 4));

            if (descIdx >= (uint)descCount)
                continue;

            string hwid = ReadNullTerminatedString(textBlock, hwidOfst).Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(hwid))
                continue;

            // Streaming HWID filter: skip unrelated devices without allocating DriverIndexEntry records
            if (targetHwidFilter is not null && !targetHwidFilter.Contains(hwid))
                continue;

            var targetMap = infPos == 0 ? primaryHwidsByDesc : compatHwidsByDesc;
            if (!targetMap.TryGetValue(descIdx, out var list))
            {
                list = [];
                targetMap[descIdx] = list;
            }
            if (!list.Contains(hwid, StringComparer.OrdinalIgnoreCase))
                list.Add(hwid);
        }

        var entries = new List<DriverIndexEntry>(descCount);
        long packBytes = knownDriverPackBytes ?? 0;

        for (int d = 0; d < descCount; d++)
        {
            if ((d & 0x3FF) == 0) ct.ThrowIfCancellationRequested();
            uint descIdx = (uint)d;
            primaryHwidsByDesc.TryGetValue(descIdx, out var hwids);
            compatHwidsByDesc.TryGetValue(descIdx, out var compats);
            if ((hwids is null || hwids.Count == 0) && (compats is null || compats.Count == 0))
                continue;

            int descOff = d * DescRecordSize;
            uint mfgIdx = BinaryPrimitives.ReadUInt32LittleEndian(descBlock.Slice(descOff, 4));
            uint descStrOfst = BinaryPrimitives.ReadUInt32LittleEndian(descBlock.Slice(descOff + 8, 4));
            uint installPickedOfst = BinaryPrimitives.ReadUInt32LittleEndian(descBlock.Slice(descOff + 16, 4));
            if (mfgIdx >= (uint)mfgCount)
                continue;

            int mfgOff = checked((int)mfgIdx * ManufacturerRecordSize);
            uint infIdx = BinaryPrimitives.ReadUInt32LittleEndian(mfgBlock.Slice(mfgOff, 4));
            uint mfgStrOfst = BinaryPrimitives.ReadUInt32LittleEndian(mfgBlock.Slice(mfgOff + 4, 4));
            uint sectionsOfst = BinaryPrimitives.ReadUInt32LittleEndian(mfgBlock.Slice(mfgOff + 8, 4));
            if (infIdx >= (uint)infCount)
                continue;

            int infOff = checked((int)infIdx * infRecordSize);
            uint infPathOfst = BinaryPrimitives.ReadUInt32LittleEndian(infBlock.Slice(infOff, 4));
            uint infFileOfst = BinaryPrimitives.ReadUInt32LittleEndian(infBlock.Slice(infOff + 4, 4));

            uint providerOfst = BinaryPrimitives.ReadUInt32LittleEndian(infBlock.Slice(infOff + 8 + FieldProvider * 4, 4));
            uint catDefaultOfst = BinaryPrimitives.ReadUInt32LittleEndian(infBlock.Slice(infOff + 8 + FieldCatalogFile * 4, 4));
            uint catNtOfst = BinaryPrimitives.ReadUInt32LittleEndian(infBlock.Slice(infOff + 8 + FieldCatalogFileNt * 4, 4));
            uint catX86Ofst = BinaryPrimitives.ReadUInt32LittleEndian(infBlock.Slice(infOff + 8 + FieldCatalogFileNtX86 * 4, 4));
            uint catAmd64Ofst = BinaryPrimitives.ReadUInt32LittleEndian(infBlock.Slice(infOff + 8 + FieldCatalogFileNtAmd64 * 4, 4));

            int day = BinaryPrimitives.ReadInt32LittleEndian(infBlock.Slice(infOff + versionFieldOffset, 4));
            int month = BinaryPrimitives.ReadInt32LittleEndian(infBlock.Slice(infOff + versionFieldOffset + 4, 4));
            int year = BinaryPrimitives.ReadInt32LittleEndian(infBlock.Slice(infOff + versionFieldOffset + 8, 4));
            int v1 = BinaryPrimitives.ReadInt32LittleEndian(infBlock.Slice(infOff + versionFieldOffset + 12, 4));
            int v2 = BinaryPrimitives.ReadInt32LittleEndian(infBlock.Slice(infOff + versionFieldOffset + 16, 4));
            int v3 = BinaryPrimitives.ReadInt32LittleEndian(infBlock.Slice(infOff + versionFieldOffset + 20, 4));
            int v4 = BinaryPrimitives.ReadInt32LittleEndian(infBlock.Slice(infOff + versionFieldOffset + 24, 4));

            string infPath = ReadNullTerminatedString(textBlock, infPathOfst);
            string infFile = ReadNullTerminatedString(textBlock, infFileOfst);
            string relInf = CombineInfPath(infPath, infFile);
            string provider = ReadNullTerminatedString(textBlock, providerOfst);
            if (string.IsNullOrWhiteSpace(provider))
                provider = ReadNullTerminatedString(textBlock, mfgStrOfst);
            string desc = ReadNullTerminatedString(textBlock, descStrOfst);
            string sections = ReadNullTerminatedString(textBlock, sectionsOfst);
            string picked = ReadNullTerminatedString(textBlock, installPickedOfst);

            string? catFile = FirstNonEmpty(
                ReadNullTerminatedString(textBlock, catAmd64Ofst),
                ReadNullTerminatedString(textBlock, catNtOfst),
                ReadNullTerminatedString(textBlock, catDefaultOfst),
                ReadNullTerminatedString(textBlock, catX86Ofst));

            string arch = DetectArchitecture(sections, picked, catAmd64Ofst, catX86Ofst, textBlock);
            (int minMajor, int minBuild) = DetectMinWindowsVersion(sections, picked);
            string versionStr = v1 >= 0 ? $"{v1}.{Math.Max(0, v2)}.{Math.Max(0, v3)}.{Math.Max(0, v4)}" : "0.0.0.0";
            DateTime? releaseDate = TryBuildDate(year, month, day);

            entries.Add(new DriverIndexEntry
            {
                PackageId = $"{driverPackName}:{infIdx}:{d}",
                DriverPackName = driverPackName,
                InfRelativePath = relInf,
                CatalogFileName = catFile,
                Provider = string.IsNullOrWhiteSpace(provider) ? "Unknown" : provider,
                DeviceDescription = string.IsNullOrWhiteSpace(desc) ? relInf : desc,
                Version = versionStr,
                ReleaseDateUtc = releaseDate,
                Architecture = arch,
                MinWindowsMajor = minMajor,
                MinWindowsBuild = minBuild,
                IsSignedWhql = !string.IsNullOrWhiteSpace(catFile),
                IsDchCompatible = true,
                FullDriverPackBytes = packBytes,
                RequiredDownloadBytes = packBytes,
                RequiresPeerToPeerTransfer = true,
                HardwareIds = hwids ?? [],
                CompatibleIds = compats ?? [],
                SourceName = $"SDI Binary Index ({driverPackName})"
            });
        }

        return new SdiBinaryDecodeResult(
            Succeeded: true,
            FormatVersion: version,
            InfFileCount: infCount,
            DescriptionCount: descCount,
            HwidCount: hwidCount,
            Entries: entries,
            Summary: $"Decoded {entries.Count} driver entries ({infCount} INFs, {hwidCount} HWIDs) from {driverPackName} (SDW v0x{version:X}).");
    }

    private static bool TryReadVectorBlock(byte[] data, ref int cursor, out ReadOnlySpan<byte> slice, out string? error)
    {
        slice = default;
        if (cursor < 0 || cursor > data.Length - 8)
        {
            error = "Unexpected end of stream reading vector header.";
            return false;
        }

        int byteSize = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(cursor, 4));
        // Second int32 is reserved capacity/num; payload occupies exactly byteSize bytes
        cursor += 8;

        if (byteSize < 0 || (long)cursor + byteSize > data.Length)
        {
            error = $"Block byte size {byteSize} exceeds remaining payload ({data.Length - cursor} bytes).";
            return false;
        }

        slice = data.AsSpan(cursor, byteSize);
        cursor += byteSize;
        error = null;
        return true;
    }

    private static string ReadNullTerminatedString(ReadOnlySpan<byte> textPool, uint offset)
    {
        if (offset >= (uint)textPool.Length)
            return string.Empty;

        int start = (int)offset;
        int zero = textPool.Slice(start).IndexOf((byte)0);
        int len = zero >= 0 ? zero : Math.Min(textPool.Length - start, 512);
        if (len <= 0)
            return string.Empty;

        return Encoding.UTF8.GetString(textPool.Slice(start, len)).Trim();
    }

    private static string CombineInfPath(string dir, string file)
    {
        if (string.IsNullOrWhiteSpace(dir)) return file;
        if (string.IsNullOrWhiteSpace(file)) return dir;
        return dir.TrimEnd('\\', '/') + "\\" + file.TrimStart('\\', '/');
    }

    private static string? FirstNonEmpty(params string[] values)
    {
        foreach (string v in values)
        {
            if (!string.IsNullOrWhiteSpace(v))
                return v;
        }
        return null;
    }

    private static string DetectArchitecture(string sections, string picked, uint catAmd64Ofst, uint catX86Ofst, ReadOnlySpan<byte> textPool)
    {
        string combined = $"{sections} {picked}";
        if (combined.Contains("NTamd64", StringComparison.OrdinalIgnoreCase) || combined.Contains("amd64", StringComparison.OrdinalIgnoreCase))
            return "x64";
        if (combined.Contains("NTarm64", StringComparison.OrdinalIgnoreCase) || combined.Contains("arm64", StringComparison.OrdinalIgnoreCase))
            return "arm64";
        if (combined.Contains("NTx86", StringComparison.OrdinalIgnoreCase))
            return "x86";
        if (!string.IsNullOrWhiteSpace(ReadNullTerminatedString(textPool, catAmd64Ofst)))
            return "x64";
        if (!string.IsNullOrWhiteSpace(ReadNullTerminatedString(textPool, catX86Ofst)))
            return "x86";
        return "x64";
    }

    private static (int MinMajor, int MinBuild) DetectMinWindowsVersion(string sections, string picked)
    {
        string combined = $"{sections} {picked}";
        if (combined.Contains(".10.0", StringComparison.OrdinalIgnoreCase))
            return (10, 10240);
        if (combined.Contains(".6.3", StringComparison.OrdinalIgnoreCase))
            return (6, 9600);
        if (combined.Contains(".6.1", StringComparison.OrdinalIgnoreCase))
            return (6, 7600);
        return (6, 0);
    }

    private static DateTime? TryBuildDate(int year, int month, int day)
    {
        if (year is < 1995 or > 2100 || month is < 1 or > 12 || day is < 1 or > 31)
            return null;
        try
        {
            return new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc);
        }
        catch
        {
            return null;
        }
    }

    private static SdiBinaryDecodeResult Fail(string message, int version = 0)
        => new(false, version, 0, 0, 0, [], message, message);
}
