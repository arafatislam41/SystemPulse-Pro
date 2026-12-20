using System.Security.Cryptography;
using System.Text;

namespace SystemPulsePro.Core.Drivers;

public sealed record SdiTorrentFileEntry(
    string RelativePath,
    long LengthBytes,
    bool IsIndexFile,
    bool IsDriverPack);

public sealed record SdiOfficialCatalogSummary(
    string RevisionLabel,
    string InfoHashHex,
    int IndexFileCount,
    long TotalIndexBytes,
    int DriverPackCount,
    long TotalDriverPackBytes,
    IReadOnlyList<SdiTorrentFileEntry> IndexFiles,
    IReadOnlyList<SdiTorrentFileEntry> DriverPacks,
    IReadOnlyList<string> Trackers,
    DateTime FetchedUtc);

/// <summary>
/// Clean-room MIT Bencode parser for official Snappy Driver Installer metadata torrents
/// (https://sdi-tool.org/releases/SDI_Update.torrent).
/// Extracts exact index-only download size, individual DP_*.7z pack sizes, revision, and info-hash
/// over plain HTTPS without initiating any BitTorrent/P2P connections.
/// </summary>
public static class SdiTorrentCatalogParser
{
    public const string OfficialUpdateTorrentUrl = "https://sdi-tool.org/releases/SDI_Update.torrent";
    public const string OfficialSdiLiteArchiveUrl = "https://DriverOff.net/sdi/SDI_R2601.7z";

    public static (SdiOfficialCatalogSummary? Catalog, string? Error) ParseTorrentBytes(byte[] data, DateTime? fetchedUtc = null)
    {
        if (data is null || data.Length < 32 || data[0] != (byte)'d')
            return (null, "Invalid or corrupted SDI torrent metadata (not a bencoded dictionary).");

        try
        {
            int pos = 0;
            int infoStart = -1, infoEnd = -1;
            var root = ReadValue(data, ref pos, ref infoStart, ref infoEnd, captureInfoRange: true) as Dictionary<string, object?>;
            if (root is null)
                return (null, "Failed to parse root bencoded dictionary.");

            string infoHash = string.Empty;
            if (infoStart >= 0 && infoEnd > infoStart && infoEnd <= data.Length)
            {
                byte[] sha1 = SHA1.HashData(data.AsSpan(infoStart, infoEnd - infoStart));
                infoHash = Convert.ToHexString(sha1).ToLowerInvariant();
            }

            var trackers = new List<string>();
            if (root.TryGetValue("announce", out var ann) && ann is byte[] annBytes)
                trackers.Add(Encoding.UTF8.GetString(annBytes));

            var indexFiles = new List<SdiTorrentFileEntry>();
            var driverPacks = new List<SdiTorrentFileEntry>();
            string revision = "SDI-Official";

            if (root.TryGetValue("info", out var infoObj) && infoObj is Dictionary<string, object?> infoDict
                && infoDict.TryGetValue("files", out var filesObj) && filesObj is List<object?> filesList)
            {
                foreach (var item in filesList)
                {
                    if (item is not Dictionary<string, object?> fDict) continue;
                    long len = fDict.TryGetValue("length", out var lObj) && lObj is long l ? l : 0;
                    if (!fDict.TryGetValue("path", out var pObj) || pObj is not List<object?> pathParts) continue;

                    var segments = pathParts.OfType<byte[]>().Select(b => Encoding.UTF8.GetString(b)).ToList();
                    string relPath = string.Join("/", segments);
                    string fileName = segments.LastOrDefault() ?? string.Empty;

                    if (fileName.StartsWith("SDI_x64_R", StringComparison.OrdinalIgnoreCase) && fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        revision = Path.GetFileNameWithoutExtension(fileName);

                    bool isIdx = (relPath.Contains("indexes/", StringComparison.OrdinalIgnoreCase)
                                  || fileName.StartsWith("DP_", StringComparison.OrdinalIgnoreCase))
                                 && fileName.EndsWith(".bin", StringComparison.OrdinalIgnoreCase);
                    bool isPack = fileName.StartsWith("DP_", StringComparison.OrdinalIgnoreCase) && fileName.EndsWith(".7z", StringComparison.OrdinalIgnoreCase);

                    if (isIdx) indexFiles.Add(new SdiTorrentFileEntry(relPath, len, true, false));
                    else if (isPack) driverPacks.Add(new SdiTorrentFileEntry(relPath, len, false, true));
                }
            }

            if (indexFiles.Count == 0 && driverPacks.Count == 0)
                return (null, "Torrent metadata contained no SDI index or driverpack entries.");

            var summary = new SdiOfficialCatalogSummary(
                RevisionLabel: revision,
                InfoHashHex: infoHash,
                IndexFileCount: indexFiles.Count,
                TotalIndexBytes: indexFiles.Sum(f => f.LengthBytes),
                DriverPackCount: driverPacks.Count,
                TotalDriverPackBytes: driverPacks.Sum(f => f.LengthBytes),
                IndexFiles: indexFiles,
                DriverPacks: driverPacks,
                Trackers: trackers,
                FetchedUtc: fetchedUtc ?? DateTime.UtcNow);

            return (summary, null);
        }
        catch (Exception ex)
        {
            return (null, $"Failed to decode SDI torrent metadata: {ex.Message}");
        }
    }

    private static object? ReadValue(byte[] data, ref int pos, ref int infoStart, ref int infoEnd, bool captureInfoRange)
    {
        if (pos >= data.Length) throw new FormatException("Unexpected end of bencode stream.");
        byte b = data[pos];

        if (b == (byte)'i')
        {
            pos++;
            int end = Array.IndexOf(data, (byte)'e', pos);
            if (end < 0) throw new FormatException("Unterminated bencode integer.");
            string numStr = Encoding.ASCII.GetString(data, pos, end - pos);
            pos = end + 1;
            return long.Parse(numStr);
        }

        if (b == (byte)'l')
        {
            pos++;
            var list = new List<object?>();
            while (pos < data.Length && data[pos] != (byte)'e')
                list.Add(ReadValue(data, ref pos, ref infoStart, ref infoEnd, false));
            pos++;
            return list;
        }

        if (b == (byte)'d')
        {
            pos++;
            var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
            while (pos < data.Length && data[pos] != (byte)'e')
            {
                var keyBytes = (byte[])ReadValue(data, ref pos, ref infoStart, ref infoEnd, false)!;
                string key = Encoding.UTF8.GetString(keyBytes);
                int valStart = pos;
                bool isInfo = captureInfoRange && key == "info";
                var val = ReadValue(data, ref pos, ref infoStart, ref infoEnd, false);
                if (isInfo)
                {
                    infoStart = valStart;
                    infoEnd = pos;
                }
                dict[key] = val;
            }
            pos++;
            return dict;
        }

        if (b >= (byte)'0' && b <= (byte)'9')
        {
            int colon = Array.IndexOf(data, (byte)':', pos);
            if (colon < 0) throw new FormatException("Invalid bencode string length.");
            int len = int.Parse(Encoding.ASCII.GetString(data, pos, colon - pos));
            pos = colon + 1;
            if (pos + len > data.Length) throw new FormatException("Bencode string out of bounds.");
            var slice = new byte[len];
            Buffer.BlockCopy(data, pos, slice, 0, len);
            pos += len;
            return slice;
        }

        throw new FormatException($"Unexpected bencode token 0x{b:X2} at offset {pos}.");
    }
}
