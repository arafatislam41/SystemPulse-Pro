using System.Security.Cryptography;
using System.Text;

namespace SystemPulsePro.Core.Drivers;

public enum SdiVerificationLevel
{
    Failed,
    InteriorPiecesOnly,
    FullyVerified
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
    SdiVerificationLevel VerificationLevel = SdiVerificationLevel.Failed)
{
    public bool HasUnverifiedBoundaryPieces => BoundaryPiecesCount > 0 && VerificationLevel != SdiVerificationLevel.FullyVerified;
}

/// <summary>
/// Clean-room MIT SHA-1 torrent piece verifier for downloaded SDI DriverPacks (DP_*.7z) and indexes (DP_*.bin).
/// Verifies actual interior torrent piece SHA-1 hashes directly against the official SDI_Update.torrent pieces table
/// instead of relying on file size, 7z headers, or sidecar files alone.
/// </summary>
public static class SdiTorrentPieceVerifier
{
    public static SdiTorrentPieceVerificationResult VerifyFileAgainstTorrent(
        string filePath,
        byte[] torrentBytes,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return new(false, 0, 0, 0, 0, 0, "Target file does not exist.");

        string targetName = Path.GetFileName(filePath);
        if (!TryExtractFilePieceLayout(torrentBytes, targetName, out long fileStart, out long expectedLen, out long pieceLen, out byte[]? piecesConcat, out string? err))
            return new(false, 0, new FileInfo(filePath).Length, 0, 0, 0, err ?? "Could not locate file in torrent metadata.");

        long actualLen = new FileInfo(filePath).Length;
        if (actualLen != expectedLen)
            return new(false, expectedLen, actualLen, 0, 0, 0, $"File length mismatch: expected {expectedLen:N0} bytes, found {actualLen:N0} bytes (incomplete download).");

        if (pieceLen <= 0 || piecesConcat is null || piecesConcat.Length % 20 != 0)
            return new(false, expectedLen, actualLen, 0, 0, 0, "Torrent metadata contains invalid piece length or SHA-1 piece table.");

        long fileEnd = fileStart + expectedLen;
        int firstPiece = (int)(fileStart / pieceLen);
        int lastPiece = (int)((fileEnd - 1) / pieceLen);
        int totalTorrentPieces = piecesConcat.Length / 20;

        int checkedCount = 0;
        int passedCount = 0;
        int failedCount = 0;
        int boundaryCount = 0;
        byte[] buffer = new byte[pieceLen];

        using var fs = File.OpenRead(filePath);
        for (int p = firstPiece; p <= lastPiece; p++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (p < 0 || p >= totalTorrentPieces) break;

            long pStart = (long)p * pieceLen;
            long pEnd = pStart + pieceLen;
            // Count boundary pieces overlapping adjacent files; never pretend interior SHA-1 covers boundary bytes
            if (pStart < fileStart || pEnd > fileEnd)
            {
                boundaryCount++;
                continue;
            }

            long localOffset = pStart - fileStart;
            fs.Position = localOffset;
            int read = 0;
            while (read < pieceLen)
            {
                int n = fs.Read(buffer, read, (int)pieceLen - read);
                if (n <= 0) break;
                read += n;
            }
            if (read != pieceLen)
            {
                failedCount++;
                checkedCount++;
                continue;
            }

            byte[] actualSha1 = SHA1.HashData(buffer);
            ReadOnlySpan<byte> expectedSha1 = piecesConcat.AsSpan(p * 20, 20);
            checkedCount++;
            if (actualSha1.AsSpan().SequenceEqual(expectedSha1))
                passedCount++;
            else
                failedCount++;
        }

        if (failedCount > 0)
            return new(false, expectedLen, actualLen, checkedCount, passedCount, failedCount,
                $"Torrent SHA-1 piece verification FAILED: {failedCount} of {checkedCount} interior piece(s) corrupted or incomplete.",
                boundaryCount, SdiVerificationLevel.Failed);

        if (checkedCount == 0)
            return new(true, expectedLen, actualLen, 0, 0, 0,
                $"File falls within {boundaryCount} shared torrent boundary piece(s) ({pieceLen:N0} B piece size); exact length matched ({actualLen:N0} B). Full 7-Zip CRC32 test required.",
                boundaryCount, SdiVerificationLevel.InteriorPiecesOnly);

        var level = boundaryCount == 0 ? SdiVerificationLevel.FullyVerified : SdiVerificationLevel.InteriorPiecesOnly;
        string msg = boundaryCount == 0
            ? $"Fully verified all {passedCount}/{checkedCount} torrent SHA-1 piece(s) (0 shared boundary pieces)."
            : $"Verified {passedCount}/{checkedCount} interior torrent SHA-1 piece(s); {boundaryCount} shared boundary piece(s) require full 7-Zip CRC32 check for complete byte verification.";

        return new(true, expectedLen, actualLen, checkedCount, passedCount, 0, msg, boundaryCount, level);
    }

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
                Summary = $"{pieceResult.Summary} Archive CRC check failed: {archiveCrcSummary}"
            };
        }

        return pieceResult with
        {
            IsVerified = true,
            VerificationLevel = SdiVerificationLevel.FullyVerified,
            Summary = $"Fully verified: {pieceResult.InteriorPiecesPassed}/{pieceResult.InteriorPiecesChecked} interior SHA-1 piece(s) + full 7-Zip CRC32 test covering {pieceResult.BoundaryPiecesCount} boundary piece(s)."
        };
    }

    private static bool TryExtractFilePieceLayout(
        byte[] data,
        string targetFileName,
        out long fileStartOffset,
        out long expectedLength,
        out long pieceLength,
        out byte[]? piecesTable,
        out string? error)
    {
        fileStartOffset = 0;
        expectedLength = 0;
        pieceLength = 0;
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
            long runningOffset = 0;

            foreach (var item in files)
            {
                if (item is not Dictionary<string, object?> fDict) continue;
                long len = fDict.TryGetValue("length", out var lObj) && lObj is long l ? l : 0;
                if (fDict.TryGetValue("path", out var pObj) && pObj is List<object?> parts)
                {
                    string fileName = parts.OfType<byte[]>().Select(b => Encoding.UTF8.GetString(b)).LastOrDefault() ?? string.Empty;
                    if (fileName.Equals(targetFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        fileStartOffset = runningOffset;
                        expectedLength = len;
                        return true;
                    }
                }
                runningOffset += len;
            }

            error = $"File '{targetFileName}' not found in SDI torrent metadata.";
            return false;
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
