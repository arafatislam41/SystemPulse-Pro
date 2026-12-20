using System.Buffers.Binary;
using System.Text;

namespace SystemPulsePro.Core.Drivers;

public sealed record SdiBinaryIndexHeaderInfo(
    bool IsValid,
    int FormatVersion,
    bool IsLzma86Compressed,
    ulong UnpackedSizeBytes,
    string Summary);

/// <summary>
/// Clean-room MIT header validator for Snappy Driver Installer binary index files (DP_*.bin).
/// Validates the documented "SDW" magic bytes, schema version (0x204 / 0x205), and LZMA86 header.
/// Zero GPL v3 code copied from upstream SDI.
/// </summary>
public static class SdiBinaryIndexReader
{
    public const int SupportedVersion204 = 0x204;
    public const int SupportedVersion205 = 0x205;

    public static SdiBinaryIndexHeaderInfo InspectBinaryHeader(byte[] bytes)
    {
        if (bytes is null || bytes.Length < 21)
            return new(false, 0, false, 0, "File too small to be a valid SDI .bin index.");

        if (bytes[0] != (byte)'S' || bytes[1] != (byte)'D' || bytes[2] != (byte)'W')
            return new(false, 0, false, 0, "Invalid magic header (expected 'SDW').");

        int version = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(3, 4));
        if (version != SupportedVersion204 && version != SupportedVersion205)
            return new(false, version, false, 0, $"Unsupported SDI index version 0x{version:X} (expected 0x204 or 0x205).");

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
}
