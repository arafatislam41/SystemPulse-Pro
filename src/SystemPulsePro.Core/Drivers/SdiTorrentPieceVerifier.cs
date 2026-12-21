using System.Security.Cryptography;
using System.Text;

namespace SystemPulsePro.Core.Drivers;

public enum SdiVerificationLevel
{
    Failed,
    InteriorPiecesOnly,
    InteriorSha1WithArchiveCrc,
    CompleteTorrentSha1
}

public sealed record SdiTorrentPieceVerificationResult(
    bool IsVerified,
    long ExpectedLengthBytes,
    long ActualLengthBytes,
    int InteriorPiecesChecked,
    int InteriorPiecesPassed,
    int InteriorPiecesFailed,
    string Summary,
    int BoundaryPiecesCount = 0,
    SdiVerificationLevel VerificationLevel = SdiVerificationLevel.Failed,
    int BoundaryPiecesVerified = 0,
    int BoundaryPiecesFailed = 0)
{
    public int TotalPiecesInFile => InteriorPiecesChecked + BoundaryPiecesCount;
    public int TotalPiecesSha1Verified => InteriorPiecesPassed + BoundaryPiecesVerified;
    public bool HasUnverifiedBoundaryPieces => BoundaryPiecesVerified < BoundaryPiecesCount;
    public bool IsCompleteTorrentSha1Verified =>
        IsVerified &&
        VerificationLevel == SdiVerificationLevel.CompleteTorrentSha1 &&
        InteriorPiecesFailed == 0 &&
        BoundaryPiecesFailed == 0 &&
        BoundaryPiecesVerified == BoundaryPiecesCount;
}

/// <summary>
/// Clean-room MIT BitTorrent SHA-1 piece verifier for SDI DriverPacks (DP_*.7z) and indexes (DP_*.bin).
/// Verifies BOTH interior pieces and (when the torrent layout directory with adjacent boundary slices is available)
/// shared boundary pieces directly against the official SDI_Update.torrent SHA-1 pieces table.
/// Never treats 7-Zip CRC32 as equivalent to complete BitTorrent SHA-1 piece verification.
/// </summary>
public static class SdiTorrentPieceVerifier
{
    private sealed record TorrentFileSpan(string RelativePath, string FileName, long StartOffset, long Length)
    {
        public long EndOffset => StartOffset + Length;
    }

    public static SdiTorrentPieceVerificationResult VerifyFileAgainstTorrent(
        string filePath,
        byte[] torrentBytes,
        CancellationToken cancellationToken = default,
        string? torrentLayoutRootDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return new(false, 0, 0, 0, 0, 0, "Target file does not exist.");

        string targetName = Path.GetFileName(filePath);
        if (!TryExtractTorrentLayout(torrentBytes, targetName, out var targetSpan, out var allSpans, out long pieceLen, out long totalTorrentLen, out byte[]? piecesConcat, out string? err) ||
            targetSpan is null || allSpans is null)
        {
            return new(false, 0, new FileInfo(filePath).Length, 0, 0, 0, err ?? "Could not locate file in torrent metadata.");
        }

        long expectedLen = targetSpan.Length;
        long actualLen = new FileInfo(filePath).Length;
        if (actualLen != expectedLen)
            return new(false, expectedLen, actualLen, 0, 0, 0, $"File length mismatch: expected {expectedLen:N0} bytes, found {actualLen:N0} bytes (incomplete download).");

        if (pieceLen <= 0 || piecesConcat is null || piecesConcat.Length % 20 != 0)
            return new(false, expectedLen, actualLen, 0, 0, 0, "Torrent metadata contains invalid piece length or SHA-1 piece table.");

        long fileStart = targetSpan.StartOffset;
        long fileEnd = targetSpan.EndOffset;
        int firstPiece = (int)(fileStart / pieceLen);
        int lastPiece = (int)((fileEnd - 1) / pieceLen);
        int totalTorrentPieces = piecesConcat.Length / 20;

        int interiorChecked = 0, interiorPassed = 0, interiorFailed = 0;
        int boundaryTotal = 0, boundaryVerified = 0, boundaryFailed = 0;
        byte[] buffer = new byte[pieceLen];

        using var fs = File.OpenRead(filePath);
        for (int p = firstPiece; p <= lastPiece; p++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (p < 0 || p >= totalTorrentPieces) break;

            long pStart = (long)p * pieceLen;
            long pEnd = Math.Min(totalTorrentLen, pStart + pieceLen);
            int expectedPieceBytes = (int)(pEnd - pStart);
            ReadOnlySpan<byte> expectedSha1 = piecesConcat.AsSpan(p * 20, 20);

            bool isInterior = pStart >= fileStart && pEnd <= fileEnd;
            if (isInterior)
            {
                long localOffset = pStart - fileStart;
                fs.Position = localOffset;
                int read = ReadExact(fs, buffer, 0, expectedPieceBytes);
                interiorChecked++;
                if (read != expectedPieceBytes)
                {
                    interiorFailed++;
                    continue;
                }

                byte[] actualSha1 = SHA1.HashData(buffer.AsSpan(0, expectedPieceBytes));
                if (actualSha1.AsSpan().SequenceEqual(expectedSha1))
                    interiorPassed++;
                else
                    interiorFailed++;
            }
            else
            {
                boundaryTotal++;
                if (string.IsNullOrWhiteSpace(torrentLayoutRootDirectory) || !Directory.Exists(torrentLayoutRootDirectory))
                    continue;

                // Assemble complete boundary piece across target file + adjacent neighbor slices in torrentLayoutRootDirectory
                if (TryAssembleBoundaryPiece(pStart, pEnd, targetSpan, filePath, fs, allSpans, torrentLayoutRootDirectory, buffer))
                {
                    byte[] actualSha1 = SHA1.HashData(buffer.AsSpan(0, expectedPieceBytes));
                    if (actualSha1.AsSpan().SequenceEqual(expectedSha1))
                        boundaryVerified++;
                    else
                        boundaryFailed++;
                }
            }
        }

        if (interiorFailed > 0 || boundaryFailed > 0)
        {
            return new(false, expectedLen, actualLen, interiorChecked, interiorPassed, interiorFailed,
                $"Torrent SHA-1 piece verification FAILED: {interiorFailed}/{interiorChecked} interior failed, {boundaryFailed}/{boundaryTotal} boundary failed.",
                boundaryTotal, SdiVerificationLevel.Failed, boundaryVerified, boundaryFailed);
        }

        bool allBoundariesVerified = boundaryVerified == boundaryTotal;
        if (allBoundariesVerified && (interiorChecked + boundaryTotal) > 0)
        {
            return new(true, expectedLen, actualLen, interiorChecked, interiorPassed, 0,
                $"Complete BitTorrent SHA-1 verification passed: {interiorPassed}/{interiorChecked} interior + {boundaryVerified}/{boundaryTotal} boundary piece(s) verified.",
                boundaryTotal, SdiVerificationLevel.CompleteTorrentSha1, boundaryVerified, 0);
        }

        int unverifiedBoundaries = boundaryTotal - boundaryVerified;
        string partialMsg = interiorChecked == 0
            ? $"Exact length matched ({actualLen:N0} B), but all {unverifiedBoundaries} shared boundary piece(s) require adjacent torrent slices for complete SHA-1 verification."
            : $"Partial torrent SHA-1 verification: {interiorPassed}/{interiorChecked} interior piece(s) verified, but {unverifiedBoundaries} of {boundaryTotal} shared boundary piece(s) could not be SHA-1 verified without adjacent torrent files.";

        return new(true, expectedLen, actualLen, interiorChecked, interiorPassed, 0,
            partialMsg, boundaryTotal, SdiVerificationLevel.InteriorPiecesOnly, boundaryVerified, 0);
    }

    /// <summary>
    /// Combines partial interior SHA-1 verification with a 7-Zip CRC32 integrity test.
    /// Explicitly NEVER promotes CRC32 to CompleteTorrentSha1 — preserves InteriorSha1WithArchiveCrc
    /// whenever boundary torrent pieces were not cryptographically SHA-1 verified.
    /// </summary>
    public static SdiTorrentPieceVerificationResult CombineWithArchiveCrcTest(
        SdiTorrentPieceVerificationResult pieceResult,
        bool archiveCrcPassed,
        string archiveCrcSummary)
    {
        if (!pieceResult.IsVerified || !archiveCrcPassed)
        {
            return pieceResult with
            {
                IsVerified = false,
                VerificationLevel = SdiVerificationLevel.Failed,
                Summary = $"{pieceResult.Summary} Archive CRC32 check failed: {archiveCrcSummary}"
            };
        }

        if (pieceResult.IsCompleteTorrentSha1Verified)
        {
            return pieceResult with
            {
                VerificationLevel = SdiVerificationLevel.CompleteTorrentSha1,
                Summary = $"{pieceResult.Summary} Archive CRC32 also passed."
            };
        }

        int unverifiedBoundaries = pieceResult.BoundaryPiecesCount - pieceResult.BoundaryPiecesVerified;
        return pieceResult with
        {
            IsVerified = true,
            VerificationLevel = SdiVerificationLevel.InteriorSha1WithArchiveCrc,
            Summary = $"Interior SHA-1 ({pieceResult.InteriorPiecesPassed}/{pieceResult.InteriorPiecesChecked}) + 7-Zip CRC32 passed; {unverifiedBoundaries} shared boundary piece(s) NOT SHA-1 verified (CRC32 does not replace BitTorrent SHA-1)."
        };
    }

    private static bool TryAssembleBoundaryPiece(
        long pieceStart,
        long pieceEnd,
        TorrentFileSpan targetSpan,
        string targetFilePath,
        FileStream targetFs,
        IReadOnlyList<TorrentFileSpan> allSpans,
        string layoutRoot,
        byte[] pieceBuffer)
    {
        int pieceOffset = 0;
        long cursor = pieceStart;

        foreach (var span in allSpans)
        {
            if (span.EndOffset <= cursor) continue;
            if (span.StartOffset >= pieceEnd) break;

            long overlapStart = Math.Max(cursor, span.StartOffset);
            long overlapEnd = Math.Min(pieceEnd, span.EndOffset);
            int bytesNeeded = (int)(overlapEnd - overlapStart);
            if (bytesNeeded <= 0) continue;

            long localFileOffset = overlapStart - span.StartOffset;
            if (ReferenceEquals(span, targetSpan))
            {
                targetFs.Position = localFileOffset;
                if (ReadExact(targetFs, pieceBuffer, pieceOffset, bytesNeeded) != bytesNeeded)
                    return false;
            }
            else
            {
                string? neighborPath = ResolveNeighborPath(layoutRoot, span.RelativePath, span.FileName, targetFilePath);
                if (neighborPath is null || !File.Exists(neighborPath))
                    return false;

                using var nfs = File.OpenRead(neighborPath);
                if (nfs.Length < localFileOffset + bytesNeeded)
                    return false;
                nfs.Position = localFileOffset;
                if (ReadExact(nfs, pieceBuffer, pieceOffset, bytesNeeded) != bytesNeeded)
                    return false;
            }

            pieceOffset += bytesNeeded;
            cursor = overlapEnd;
        }

        return cursor == pieceEnd;
    }

    private static string? ResolveNeighborPath(string layoutRoot, string relativePath, string fileName, string targetFilePath)
    {
        // Try exact relative path inside torrent layout root, then with torrent top folder, then sibling of targetFilePath
        string direct = Path.Combine(layoutRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(direct)) return direct;

        string? targetDir = Path.GetDirectoryName(targetFilePath);
        if (!string.IsNullOrWhiteSpace(targetDir))
        {
            string sibling = Path.Combine(targetDir, fileName);
            if (File.Exists(sibling)) return sibling;
        }

        // Check one level down (MonoTorrent often creates <layoutRoot>/<torrentName>/<relativePath>)
        try
        {
            foreach (var sub in Directory.EnumerateDirectories(layoutRoot))
            {
                string nested = Path.Combine(sub, relativePath.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(nested)) return nested;
            }
        }
        catch { }

        return null;
    }

    private static int ReadExact(FileStream fs, byte[] buffer, int offset, int count)
    {
        int total = 0;
        while (total < count)
        {
            int n = fs.Read(buffer, offset + total, count - total);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }

    private static bool TryExtractTorrentLayout(
        byte[] data,
        string targetFileName,
        out TorrentFileSpan? targetSpan,
        out List<TorrentFileSpan>? allSpans,
        out long pieceLength,
        out long totalTorrentLength,
        out byte[]? piecesTable,
        out string? error)
    {
        targetSpan = null;
        allSpans = null;
        pieceLength = 0;
        totalTorrentLength = 0;
        piecesTable = null;
        error = null;

        try
        {
            int pos = 0;
            if (ReadBencode(data, ref pos) is not Dictionary<string, object?> root ||
                !root.TryGetValue("info", out var infoObj) ||
                infoObj is not Dictionary<string, object?> info)
            {
                error = "Invalid torrent root dictionary.";
                return false;
            }

            if (!info.TryGetValue("piece length", out var plObj) || plObj is not long pl ||
                !info.TryGetValue("pieces", out var pcObj) || pcObj is not byte[] pc ||
                !info.TryGetValue("files", out var filesObj) || filesObj is not List<object?> files)
            {
                error = "Torrent missing piece length, pieces table, or files list.";
                return false;
            }

            pieceLength = pl;
            piecesTable = pc;
            var spans = new List<TorrentFileSpan>(files.Count);
            long runningOffset = 0;

            foreach (var item in files)
            {
                if (item is not Dictionary<string, object?> fDict) continue;
                long len = fDict.TryGetValue("length", out var lObj) && lObj is long l ? l : 0;
                string relPath = string.Empty;
                string fileName = string.Empty;
                if (fDict.TryGetValue("path", out var pObj) && pObj is List<object?> parts)
                {
                    var segs = parts.OfType<byte[]>().Select(b => Encoding.UTF8.GetString(b)).ToArray();
                    relPath = string.Join("/", segs);
                    fileName = segs.LastOrDefault() ?? string.Empty;
                }

                var span = new TorrentFileSpan(relPath, fileName, runningOffset, len);
                spans.Add(span);
                if (targetSpan is null && fileName.Equals(targetFileName, StringComparison.OrdinalIgnoreCase))
                    targetSpan = span;

                runningOffset += len;
            }

            totalTorrentLength = runningOffset;
            allSpans = spans;

            if (targetSpan is null)
            {
                error = $"File '{targetFileName}' not found in SDI torrent metadata.";
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            error = $"Failed to parse torrent piece layout: {ex.Message}";
            return false;
        }
    }

    private static object? ReadBencode(byte[] data, ref int pos)
    {
        if (pos >= data.Length) return null;
        byte b = data[pos];
        if (b == (byte)'i')
        {
            pos++;
            int end = Array.IndexOf(data, (byte)'e', pos);
            if (end < 0) throw new InvalidDataException("Unterminated integer.");
            long val = long.Parse(Encoding.ASCII.GetString(data, pos, end - pos));
            pos = end + 1;
            return val;
        }
        if (b == (byte)'l')
        {
            pos++;
            var list = new List<object?>();
            while (pos < data.Length && data[pos] != (byte)'e')
                list.Add(ReadBencode(data, ref pos));
            pos++;
            return list;
        }
        if (b == (byte)'d')
        {
            pos++;
            var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
            while (pos < data.Length && data[pos] != (byte)'e')
            {
                if (ReadBencode(data, ref pos) is not byte[] kb) throw new InvalidDataException("Invalid dict key.");
                string k = Encoding.UTF8.GetString(kb);
                dict[k] = ReadBencode(data, ref pos);
            }
            pos++;
            return dict;
        }
        if (b is >= (byte)'0' and <= (byte)'9')
        {
            int colon = Array.IndexOf(data, (byte)':', pos);
            if (colon < 0) throw new InvalidDataException("Invalid byte string.");
            int len = int.Parse(Encoding.ASCII.GetString(data, pos, colon - pos));
            pos = colon + 1;
            byte[] slice = new byte[len];
            Buffer.BlockCopy(data, pos, slice, 0, len);
            pos += len;
            return slice;
        }
        throw new InvalidDataException($"Unexpected token 0x{b:X2}.");
    }
}
