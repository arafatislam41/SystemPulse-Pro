using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;
using SystemPulsePro.Core.Drivers;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.Infrastructure.Drivers;

public sealed record SdiIndexManifest(
    string RevisionLabel,
    string InfoHashHex,
    int IndexFileCount,
    DateTime UpdatedUtc,
    bool IsBundled = false,
    long TotalIndexBytes = 0,
    string? TorrentSha256 = null,
    Dictionary<string, string>? FileChecksums = null);

/// <summary>
/// Clean-room MIT Snappy Driver Installer (SDI) compatible index provider.
/// Supports a built-in offline SDI database under AppContext.BaseDirectory\data\driver-index for instant first-run
/// offline scanning, automatically compares local/bundled index_manifest.json InfoHash against official
/// https://sdi-tool.org/releases/SDI_Update.torrent over HTTPS (avoiding redundant P2P transfers),
/// selectively downloads updated Index/SDI/DP_*.bin or individual DP_*.7z packs via isolated MonoTorrent
/// only after explicit P2P consent, natively decodes SDW v0x204/v0x205/v0x206 LZMA86 binary indexes,
/// and preserves the last known working database if a refresh fails.
/// </summary>
public sealed class SdiDriverIndexProvider : IDriverIndexProvider
{
    static SdiDriverIndexProvider()
    {
        // Official SDI DP_*.7z archives use Ultra LZMA2 dictionaries (up to 256-512 MiB) for .sys/.dll solid blocks.
        // Raise SharpCompress's 64 MiB default cap to a bounded 512 MiB limit for trusted verified SDI archives.
        SharpCompress.Common.DictionarySizeLimits.Lzma2 = 512 * 1024 * 1024;
    }

    private readonly string _cacheRoot;
    private readonly string _indexDir;
    private readonly string _bundledIndexDir;
    private readonly string _driverPacksDir;
    private readonly HttpClient _http;
    private readonly Func<ISdiTorrentDownloadService> _torrentServiceFactory;
    private readonly SemaphoreSlim _extractionGate = new(1, 1);
    private ISdiTorrentDownloadService? _torrentService;
    private string? _externalSdiExecutablePath;

    public string ProviderName => "Snappy Driver Installer (SDI) Compatible Index";
    public string CacheRoot => _cacheRoot;
    public string IndexDirectory => _indexDir;
    public string BundledIndexDirectory => _bundledIndexDir;
    public string DriverPacksDirectory => _driverPacksDir;
    public SdiOfficialCatalogSummary? OfficialCatalog { get; private set; }
    public bool IsTorrentEngineInitialized => _torrentService is not null;

    /// <summary>
    /// Canonical application-relative directory for the built-in offline SDI driver index database.
    /// Never depends on Environment.CurrentDirectory or developer project directories.
    /// </summary>
    public static string CanonicalBundledIndexDirectory => Path.Combine(AppContext.BaseDirectory, "Data", "SdiIndexes");

    /// <summary>
    /// Fast HTTPS mirror URL for the verified SDI R2611 index archive (secondary to official SDI upstream metadata).
    /// Only used when explicitly requested or when a genuinely newer verified archive is available.
    /// </summary>
    public const string DefaultGoogleDriveMirrorUrl = "https://drive.google.com/uc?export=download&id=1-6zvz0p-pIUU2rIeciJkBeK5zGDg8h9C";
    public static readonly TimeSpan DefaultAutoUpdateCheckInterval = TimeSpan.FromHours(24);

    public SdiDriverIndexProvider(
        string? cacheRoot = null,
        string? externalSdiExecutablePath = null,
        HttpClient? httpClient = null,
        Func<ISdiTorrentDownloadService>? torrentServiceFactory = null,
        string? bundledIndexDirectory = null)
    {
        _cacheRoot = string.IsNullOrWhiteSpace(cacheRoot)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemPulsePro", "DriverCache")
            : cacheRoot;
        _indexDir = Path.Combine(_cacheRoot, "indexes", "SDI");
        _bundledIndexDir = string.IsNullOrWhiteSpace(bundledIndexDirectory)
            ? CanonicalBundledIndexDirectory
            : bundledIndexDirectory;
        _driverPacksDir = Path.Combine(_cacheRoot, "drivers");
        _externalSdiExecutablePath = externalSdiExecutablePath;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        _torrentServiceFactory = torrentServiceFactory ?? (() => new MonoTorrentSdiDownloadService());
    }

    private ISdiTorrentDownloadService GetOrCreateTorrentService()
        => _torrentService ??= _torrentServiceFactory();

    public Task PauseActiveTransferAsync()
        => _torrentService is not null ? _torrentService.PauseActiveTransferAsync() : Task.CompletedTask;

    public Task ResumeActiveTransferAsync()
        => _torrentService is not null ? _torrentService.ResumeActiveTransferAsync() : Task.CompletedTask;

    public static bool IsIndexBinaryPath(string normalizedPath)
    {
        string fileName = Path.GetFileName(normalizedPath);
        return (normalizedPath.Contains("Index/SDI/", StringComparison.OrdinalIgnoreCase)
                || normalizedPath.Contains("indexes/", StringComparison.OrdinalIgnoreCase)
                || fileName.StartsWith("DP_", StringComparison.OrdinalIgnoreCase))
               && fileName.EndsWith(".bin", StringComparison.OrdinalIgnoreCase);
    }

    public static int ParseNumericRevision(string? revisionLabel)
    {
        if (string.IsNullOrWhiteSpace(revisionLabel)) return 0;
        var m = Regex.Match(revisionLabel, @"[Rr](\d{3,6})");
        if (m.Success && int.TryParse(m.Groups[1].Value, out int rev))
            return rev;
        return 0;
    }

    private (string? ActiveDir, bool IsBundled) ResolveActiveIndexDirectory()
    {
        bool cacheHas = DirectoryHasIndexFiles(_indexDir);
        bool bundledHas = DirectoryHasIndexFiles(_bundledIndexDir);

        if (cacheHas && !bundledHas) return (_indexDir, false);
        if (bundledHas && !cacheHas) return (_bundledIndexDir, true);
        if (!cacheHas && !bundledHas) return (null, false);

        // Both exist: pick the NEWEST COMPLETE valid local database (never let an incomplete or older cache shadow a complete bundled DB!)
        int cacheBins = CountValidBinaryIndexes(_indexDir);
        int bundledBins = CountValidBinaryIndexes(_bundledIndexDir);
        var cacheManifest = ReadManifest(_indexDir);
        var bundledManifest = ReadManifest(_bundledIndexDir);

        // Guard against incomplete cache (e.g., partial/interrupted download with fewer files than bundled complete DB)
        int expectedBundled = bundledManifest?.IndexFileCount ?? bundledBins;
        if (bundledBins > 0 && cacheBins > 0 && cacheBins < expectedBundled && cacheManifest is null)
            return (_bundledIndexDir, true);
        if (cacheManifest is not null && cacheManifest.IndexFileCount > 0 && cacheBins < cacheManifest.IndexFileCount && bundledBins >= expectedBundled)
            return (_bundledIndexDir, true);

        int cacheRev = ParseNumericRevision(cacheManifest?.RevisionLabel);
        int bundledRev = ParseNumericRevision(bundledManifest?.RevisionLabel);

        if (cacheRev > bundledRev) return (_indexDir, false);
        if (bundledRev > cacheRev) return (_bundledIndexDir, true);

        // Same revision or non-numeric custom test index: prefer cache if newer or has equal/more valid files
        if (cacheManifest is not null && bundledManifest is not null && cacheManifest.UpdatedUtc > bundledManifest.UpdatedUtc && cacheBins >= bundledBins)
            return (_indexDir, false);
        if (bundledBins > cacheBins)
            return (_bundledIndexDir, true);

        return (_indexDir, false);
    }

    private static int CountValidBinaryIndexes(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return 0;
        int valid = 0;
        foreach (var bf in Directory.EnumerateFiles(dir, "DP_*.bin", SearchOption.AllDirectories))
        {
            try
            {
                byte[] hdr = new byte[21];
                using var fs = File.OpenRead(bf);
                if (fs.Read(hdr, 0, hdr.Length) == hdr.Length && SdiBinaryIndexReader.InspectBinaryHeader(hdr).IsValid)
                    valid++;
            }
            catch { }
        }
        return valid;
    }

    public static SdiIndexManifest GenerateManifestForDirectory(string directory, byte[]? torrentBytes, bool isBundled)
    {
        string rev = "SDI-Local";
        string infoHash = string.Empty;
        string? torrentSha256 = null;
        if (torrentBytes is not null && torrentBytes.Length > 0)
        {
            torrentSha256 = Convert.ToHexString(SHA256.HashData(torrentBytes)).ToLowerInvariant();
            var (cat, _) = SdiTorrentCatalogParser.ParseTorrentBytes(torrentBytes);
            if (cat is not null)
            {
                rev = cat.RevisionLabel;
                infoHash = cat.InfoHashHex;
            }
        }

        var checksums = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;
        foreach (var bf in Directory.EnumerateFiles(directory, "DP_*.bin", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            byte[] raw = File.ReadAllBytes(bf);
            if (!SdiBinaryIndexReader.InspectBinaryHeader(raw).IsValid) continue;
            totalBytes += raw.Length;
            checksums[Path.GetFileName(bf)] = Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant();
        }

        var manifest = new SdiIndexManifest(
            RevisionLabel: rev,
            InfoHashHex: infoHash,
            IndexFileCount: checksums.Count,
            UpdatedUtc: DateTime.UtcNow,
            IsBundled: isBundled,
            TotalIndexBytes: totalBytes,
            TorrentSha256: torrentSha256,
            FileChecksums: checksums);

        File.WriteAllText(
            Path.Combine(directory, "index_manifest.json"),
            JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));

        return manifest;
    }

    private static bool DirectoryHasIndexFiles(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return false;
        return Directory.EnumerateFiles(dir, "DP_*.bin", SearchOption.AllDirectories).Any()
               || Directory.EnumerateFiles(dir, "DP_*.txt", SearchOption.AllDirectories).Any()
               || Directory.EnumerateFiles(dir, "*.json", SearchOption.AllDirectories)
                   .Any(f => !Path.GetFileName(f).Equals("index_manifest.json", StringComparison.OrdinalIgnoreCase));
    }

    private SdiIndexManifest? ReadManifest(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return null;
        string path = Path.Combine(dir, "index_manifest.json");
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<SdiIndexManifest>(File.ReadAllText(path));
        }
        catch
        {
            return null;
        }
    }

    private void EnsureOfflineTorrentCatalogLoaded()
    {
        if (OfficialCatalog is not null) return;
        string[] candidates =
        [
            Path.Combine(_cacheRoot, "SDI_Update.torrent"),
            Path.Combine(_bundledIndexDir, "SDI_Update.torrent")
        ];
        foreach (string path in candidates)
        {
            if (!File.Exists(path)) continue;
            try
            {
                var (cat, _) = SdiTorrentCatalogParser.ParseTorrentBytes(File.ReadAllBytes(path), File.GetLastWriteTimeUtc(path));
                if (cat is not null)
                {
                    OfficialCatalog = cat;
                    return;
                }
            }
            catch { }
        }
    }

    public async Task<(SdiOfficialCatalogSummary? Catalog, string StatusMessage)> FetchOfficialCatalogMetadataAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            Directory.CreateDirectory(_cacheRoot);
            string cachedTorrent = Path.Combine(_cacheRoot, "SDI_Update.torrent");
            byte[] bytes = await _http.GetByteArrayAsync(SdiTorrentCatalogParser.OfficialUpdateTorrentUrl, cancellationToken).ConfigureAwait(false);
            await File.WriteAllBytesAsync(cachedTorrent, bytes, cancellationToken).ConfigureAwait(false);

            var (catalog, err) = SdiTorrentCatalogParser.ParseTorrentBytes(bytes, DateTime.UtcNow);
            if (catalog is null)
                return (null, err ?? "Invalid SDI_Update.torrent metadata.");

            OfficialCatalog = catalog;
            double idxMb = catalog.TotalIndexBytes / (1024.0 * 1024.0);
            double packsGb = catalog.TotalDriverPackBytes / (1024.0 * 1024.0 * 1024.0);
            return (catalog, $"Official SDI catalog ({catalog.RevisionLabel}): {catalog.IndexFileCount} index files ({idxMb:F1} MB index-only; {catalog.DriverPackCount} packs totaling {packsGb:F1} GB via selective download).");
        }
        catch (Exception ex)
        {
            EnsureOfflineTorrentCatalogLoaded();
            if (OfficialCatalog is not null)
            {
                return (OfficialCatalog, $"Using offline SDI catalog ({OfficialCatalog.RevisionLabel}, {OfficialCatalog.IndexFileCount} indexes, {OfficialCatalog.TotalIndexBytes / (1024.0 * 1024.0):F1} MB). Online fetch unavailable: {ex.Message}");
            }
            return (null, $"Could not reach official SDI catalog over HTTPS: {ex.Message}");
        }
    }

    public async Task<(bool UpdateAvailable, SdiOfficialCatalogSummary? RemoteCatalog, string StatusMessage)> CheckForIndexUpdateAsync(CancellationToken cancellationToken = default)
    {
        var (remote, msg) = await FetchOfficialCatalogMetadataAsync(cancellationToken).ConfigureAwait(false);
        if (remote is null)
            return (false, null, msg);

        var (activeDir, _) = ResolveActiveIndexDirectory();
        var localManifest = ReadManifest(activeDir);

        // Fallback: if manifest is missing in activeDir, compare against bundled/local SDI_Update.torrent InfoHash
        string? localInfoHash = localManifest?.InfoHashHex;
        string? localRevLabel = localManifest?.RevisionLabel;
        if (string.IsNullOrWhiteSpace(localInfoHash) && activeDir is not null)
        {
            string localTorrent = Path.Combine(activeDir, "SDI_Update.torrent");
            if (File.Exists(localTorrent))
            {
                try
                {
                    var (localCat, _) = SdiTorrentCatalogParser.ParseTorrentBytes(File.ReadAllBytes(localTorrent));
                    localInfoHash = localCat?.InfoHashHex;
                    localRevLabel ??= localCat?.RevisionLabel;
                }
                catch { }
            }
        }

        if (activeDir is not null &&
            !string.IsNullOrWhiteSpace(localInfoHash) &&
            localInfoHash.Equals(remote.InfoHashHex, StringComparison.OrdinalIgnoreCase))
        {
            return (false, remote, $"Driver database is up to date ({remote.RevisionLabel}, {remote.IndexFileCount} index files).");
        }

        // Anti-downgrade guard: never replace a newer local revision with an older remote revision
        int localRev = ParseNumericRevision(localRevLabel);
        int remoteRev = ParseNumericRevision(remote.RevisionLabel);
        if (localRev > 0 && remoteRev > 0 && remoteRev < localRev)
        {
            return (false, remote, $"Local driver database ({localRevLabel}) is newer than upstream ({remote.RevisionLabel}); keeping local database.");
        }

        double idxMb = remote.TotalIndexBytes / (1024.0 * 1024.0);
        return (true, remote, $"Newer SDI driver database available ({remote.RevisionLabel}, {remote.IndexFileCount} index files, {idxMb:F2} MB).");
    }

    /// <summary>
    /// Throttled asynchronous check (once every 24 hours by default) against official SDI upstream metadata.
    /// Performs ZERO network calls when within the 24-hour window, never blocks startup, and never initializes P2P.
    /// </summary>
    public async Task<(bool CheckedNow, bool UpdateAvailable, SdiOfficialCatalogSummary? RemoteCatalog, string StatusMessage)> CheckForDailyIndexUpdateAsync(
        TimeSpan? minInterval = null,
        CancellationToken cancellationToken = default)
    {
        TimeSpan interval = minInterval ?? DefaultAutoUpdateCheckInterval;
        string stampFile = Path.Combine(_cacheRoot, "last_index_check_utc.txt");
        try
        {
            if (File.Exists(stampFile) &&
                DateTime.TryParse(File.ReadAllText(stampFile).Trim(), null, global::System.Globalization.DateTimeStyles.RoundtripKind, out DateTime lastCheckUtc) &&
                (DateTime.UtcNow - lastCheckUtc) < interval)
            {
                return (false, false, OfficialCatalog, "Skipped background index check (checked within the last 24 hours).");
            }
        }
        catch { }

        var (updateAvail, remote, msg) = await CheckForIndexUpdateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_cacheRoot);
            await File.WriteAllTextAsync(stampFile, DateTime.UtcNow.ToString("O"), cancellationToken).ConfigureAwait(false);
        }
        catch { }

        return (true, updateAvail, remote, msg);
    }

    /// <summary>
    /// Downloads a verified ZIP/7z index snapshot from a fast HTTPS mirror (e.g., Google Drive mirror)
    /// when a genuinely newer verified database exists, validating SHA-256 and SDW headers before atomic swap,
    /// while preserving the previous working database in indexes/SDI.prev for recovery.
    /// </summary>
    public async Task<(bool Succeeded, string Summary)> ApplyVerifiedIndexMirrorZipAsync(
        string mirrorUrl,
        string expectedSha256Hex,
        byte[]? expectedTorrentBytes = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(mirrorUrl) || string.IsNullOrWhiteSpace(expectedSha256Hex))
            return (false, "Mirror URL and expected SHA-256 are required.");

        string tmpDir = Path.Combine(_cacheRoot, $"mirror_staging_{Guid.NewGuid():N}");
        string tmpZip = Path.Combine(tmpDir, "sdi_indexes.zip");
        string extractDir = Path.Combine(tmpDir, "extracted");
        Directory.CreateDirectory(tmpDir);
        try
        {
            byte[] zipBytes = await _http.GetByteArrayAsync(mirrorUrl, cancellationToken).ConfigureAwait(false);
            string actualSha = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
            if (!actualSha.Equals(expectedSha256Hex.Trim(), StringComparison.OrdinalIgnoreCase))
                return (false, $"Mirror archive SHA-256 mismatch (expected {expectedSha256Hex[..12]}..., got {actualSha[..12]}...). Previous database preserved.");

            await File.WriteAllBytesAsync(tmpZip, zipBytes, cancellationToken).ConfigureAwait(false);
            ZipFile.ExtractToDirectory(tmpZip, extractDir, overwriteFiles: true);

            var validBins = new List<string>();
            foreach (var bf in Directory.EnumerateFiles(extractDir, "DP_*.bin", SearchOption.AllDirectories))
            {
                byte[] raw = await File.ReadAllBytesAsync(bf, cancellationToken).ConfigureAwait(false);
                if (SdiBinaryIndexReader.InspectBinaryHeader(raw).IsValid)
                    validBins.Add(bf);
            }
            if (validBins.Count == 0)
                return (false, "Mirror archive contained no valid SDW binary index files. Previous database preserved.");

            SwapVerifiedIndexesWithRecoveryBackup(validBins, expectedTorrentBytes);
            return (true, $"Updated and verified {validBins.Count} SDI index file(s) from fast HTTPS mirror.");
        }
        catch (Exception ex)
        {
            return (false, $"Mirror index update failed: {ex.Message}. Previous database preserved.");
        }
        finally
        {
            try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true); } catch { }
        }
    }

    private void SwapVerifiedIndexesWithRecoveryBackup(IReadOnlyList<string> verifiedBinFiles, byte[]? torrentBytes)
    {
        Directory.CreateDirectory(_indexDir);
        string prevDir = Path.Combine(_cacheRoot, "indexes", "SDI.prev");
        try
        {
            if (DirectoryHasIndexFiles(_indexDir))
            {
                if (Directory.Exists(prevDir)) Directory.Delete(prevDir, recursive: true);
                Directory.CreateDirectory(prevDir);
                foreach (var f in Directory.EnumerateFiles(_indexDir, "*.*", SearchOption.TopDirectoryOnly))
                    File.Copy(f, Path.Combine(prevDir, Path.GetFileName(f)), overwrite: true);
            }
        }
        catch { }

        foreach (var src in verifiedBinFiles)
            File.Copy(src, Path.Combine(_indexDir, Path.GetFileName(src)), overwrite: true);

        if (torrentBytes is not null && torrentBytes.Length > 0)
            File.WriteAllBytes(Path.Combine(_indexDir, "SDI_Update.torrent"), torrentBytes);

        GenerateManifestForDirectory(_indexDir, torrentBytes, isBundled: false);
    }

    public void SetExternalSdiExecutable(string? exePath) => _externalSdiExecutablePath = exePath;

    public Task<DriverIndexMetadata> GetMetadataAsync(CancellationToken cancellationToken = default)
        => Task.Run(() => BuildCurrentMetadata(), cancellationToken);

    public Task<IReadOnlyList<DriverIndexEntry>> LoadEntriesAsync(CancellationToken cancellationToken = default)
        => LoadEntriesForHwidsAsync(targetHwidFilter: null, cancellationToken);

    public Task<IReadOnlyList<DriverIndexEntry>> LoadEntriesForHwidsAsync(
        IReadOnlySet<string>? targetHwidFilter,
        CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<DriverIndexEntry>>(() =>
        {
            var all = new List<DriverIndexEntry>();
            var (activeDir, _) = ResolveActiveIndexDirectory();
            if (activeDir is null)
                return all;

            EnsureOfflineTorrentCatalogLoaded();
            var packSizes = OfficialCatalog?.DriverPacks
                .ToDictionary(p => Path.GetFileName(p.RelativePath), p => p.LengthBytes, StringComparer.OrdinalIgnoreCase);

            // 1. Natively decode genuine SDI binary index files (DP_*.bin — SDW v0x204/v0x205/v0x206 LZMA86)
            foreach (var binFile in Directory.EnumerateFiles(activeDir, "DP_*.bin", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    byte[] raw = File.ReadAllBytes(binFile);
                    string packName = Path.GetFileNameWithoutExtension(binFile) + ".7z";
                    long? knownPackBytes = packSizes is not null && packSizes.TryGetValue(packName, out long sz) ? sz : null;
                    var decoded = SdiBinaryIndexReader.DecodeBinaryIndex(raw, packName, knownPackBytes, targetHwidFilter, cancellationToken);
                    if (decoded.Succeeded)
                        all.AddRange(decoded.Entries);
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }

            // 2. Load SDI-compatible JSON index manifests (excluding index_manifest.json metadata)
            foreach (var jsonFile in Directory.EnumerateFiles(activeDir, "*.json", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Path.GetFileName(jsonFile).Equals("index_manifest.json", StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    string text = File.ReadAllText(jsonFile);
                    var (entries, _) = SdiTextIndexParser.ParseJsonIndex(text);
                    all.AddRange(entries);
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }

            // 3. Load SDI human-readable text index dumps (indexes\SDI\txt\DP_*.txt)
            foreach (var txtFile in Directory.EnumerateFiles(activeDir, "DP_*.txt", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    string packName = Path.GetFileNameWithoutExtension(txtFile) + ".7z";
                    string text = File.ReadAllText(txtFile);
                    all.AddRange(SdiTextIndexParser.ParseSdiTextDump(text, packName));
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }

            return all;
        }, cancellationToken);
    }

    public async Task<DriverIndexMetadata> RefreshIndexAsync(
        bool allowPeerToPeerOptIn = false,
        IProgress<DriverDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_indexDir);
        Directory.CreateDirectory(_driverPacksDir);

        // Step 1: Fetch official SDI_Update.torrent over plain HTTPS (zero P2P) and compare against local/bundled manifest
        var (updateAvailable, cat, statusMsg) = await CheckForIndexUpdateAsync(cancellationToken).ConfigureAwait(false);
        if (cat is not null && !updateAvailable)
            return BuildCurrentMetadata($"{statusMsg} No P2P download needed.");

        string cachedTorrentPath = Path.Combine(_cacheRoot, "SDI_Update.torrent");
        if (!allowPeerToPeerOptIn)
            return BuildCurrentMetadata($"{statusMsg} Peer-to-peer index download requires explicit user approval.");

        // Step 2: Integrated isolated MonoTorrent selective download (Index/SDI/DP_*.bin ONLY — never DP_*.7z)
        if (File.Exists(cachedTorrentPath))
        {
            byte[] torrentBytes = await File.ReadAllBytesAsync(cachedTorrentPath, cancellationToken).ConfigureAwait(false);
            string stagingDir = Path.Combine(_cacheRoot, $"index_staging_{Guid.NewGuid():N}");
            Directory.CreateDirectory(stagingDir);

            try
            {
                var torrentSvc = GetOrCreateTorrentService();
                var bridgedProgress = progress is null ? null : new Progress<SdiTorrentTransferProgress>(p =>
                    progress.Report(new DriverDownloadProgress(
                        "sdi-index", p.BytesDownloaded, p.TotalSelectedBytes, p.DownloadSpeedBytesPerSecond, p.EstimatedRemaining, p.StatusMessage)));

                var dlResult = await torrentSvc.DownloadSelectedFilesAsync(
                    torrentBytes,
                    stagingDir,
                    IsIndexBinaryPath,
                    new SdiTorrentDownloadOptions(UserExplicitlyConsentedP2p: true),
                    bridgedProgress,
                    cancellationToken).ConfigureAwait(false);

                if (dlResult.Succeeded && dlResult.DownloadedFilePaths.Count > 0)
                {
                    int validCount = 0;
                    var validatedFiles = new List<string>();
                    foreach (var binPath in dlResult.DownloadedFilePaths)
                    {
                        byte[] raw = await File.ReadAllBytesAsync(binPath, cancellationToken).ConfigureAwait(false);
                        if (SdiBinaryIndexReader.InspectBinaryHeader(raw).IsValid)
                        {
                            validatedFiles.Add(binPath);
                            validCount++;
                        }
                    }

                    // Atomic swap: only replace cached .bin files if valid SDW binary indexes were verified.
                    // Preserves the previous working database in indexes/SDI.prev for recovery.
                    if (validCount > 0)
                    {
                        SwapVerifiedIndexesWithRecoveryBackup(validatedFiles, torrentBytes);
                        var manifest = ReadManifest(_indexDir);
                        return BuildCurrentMetadata($"Updated and verified {validCount} SDI binary index file(s) ({manifest?.RevisionLabel ?? cat?.RevisionLabel ?? dlResult.RevisionLabel}). P2P session closed.");
                    }

                    return BuildCurrentMetadata("Downloaded index files failed SDW header verification; preserved previous local database.");
                }

                return BuildCurrentMetadata($"{dlResult.Summary} Previous local database preserved.");
            }
            finally
            {
                try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true); } catch { }
            }
        }

        // Optional fallback: external official SDI Lite CLI if configured
        if (!string.IsNullOrWhiteSpace(_externalSdiExecutablePath) && File.Exists(_externalSdiExecutablePath))
        {
            progress?.Report(new DriverDownloadProgress("sdi-index", 0, cat?.TotalIndexBytes ?? 0, 0, null, "Exporting human-readable SDI indexes via external SDI Lite (-index_hr)..."));
            string txtOut = Path.Combine(_indexDir, "txt");
            Directory.CreateDirectory(txtOut);

            var psi = new ProcessStartInfo
            {
                FileName = _externalSdiExecutablePath,
                Arguments = $"-nogui -license -disableinstall -norestorepnt -nologfile -nosnapshot -index_hr -index_dir:\"{_indexDir}\" -drp_dir:\"{_driverPacksDir}\" -output_dir:\"{txtOut}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            };

            try
            {
                using var proc = Process.Start(psi);
                if (proc is not null)
                {
                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeoutCts.CancelAfter(TimeSpan.FromMinutes(3));
                    await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                return BuildCurrentMetadata($"External SDI Lite index export failed: {ex.Message}");
            }
        }

        return BuildCurrentMetadata(cat is not null ? statusMsg : null);
    }

    /// <summary>
    /// Selectively downloads ONLY the single required DP_*.7z driverpack (if not cached) and extracts
    /// ONLY the target INF's directory + payload files into a protected staging directory with path-traversal guards.
    /// </summary>
    public async Task<(bool Succeeded, string? StagedInfPath, string Summary)> DownloadAndExtractDriverPackAsync(
        DriverIndexEntry entry,
        bool userExplicitlyConsentedP2p,
        string stagingDirectory,
        IProgress<SdiTorrentTransferProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(entry.DriverPackName))
            return (false, null, "Driver entry does not specify a source driverpack.");

        Directory.CreateDirectory(_driverPacksDir);
        string targetPackFile = Path.GetFileName(entry.DriverPackName);
        string localPackPath = Path.Combine(_driverPacksDir, targetPackFile);

        byte[]? officialTorrentBytes = LoadCachedOrBundledTorrentBytes();
        bool cachedValid = File.Exists(localPackPath)
                           && IsValidSevenZipArchiveFile(localPackPath)
                           && (officialTorrentBytes is null || SdiTorrentPieceVerifier.VerifyFileAgainstTorrent(localPackPath, officialTorrentBytes, cancellationToken).IsVerified);

        if (!cachedValid)
        {
            if (!userExplicitlyConsentedP2p)
                return (false, null, $"Downloading {entry.DriverPackName} requires explicit peer-to-peer consent.");

            if (officialTorrentBytes is null)
            {
                await FetchOfficialCatalogMetadataAsync(cancellationToken).ConfigureAwait(false);
                officialTorrentBytes = LoadCachedOrBundledTorrentBytes();
            }
            if (officialTorrentBytes is null)
                return (false, null, "Official SDI torrent metadata unavailable; cannot download driverpack.");

            var torrentSvc = GetOrCreateTorrentService();

            // Isolate P2P download in a temp dir so unrequested shared-boundary neighbor files are cleaned up
            // and the verified pack is MOVED (not copied) into _driverPacksDir, preventing 2x disk bloat.
            string isolatedDlDir = Path.Combine(_cacheRoot, ".dl_tmp", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(isolatedDlDir);
            try
            {
                var dl = await torrentSvc.DownloadSelectedFilesAsync(
                    officialTorrentBytes,
                    isolatedDlDir,
                    relPath => Path.GetFileName(relPath).Equals(targetPackFile, StringComparison.OrdinalIgnoreCase),
                    new SdiTorrentDownloadOptions(UserExplicitlyConsentedP2p: true),
                    progress,
                    cancellationToken).ConfigureAwait(false);

                if (!dl.Succeeded || dl.DownloadedFilePaths.Count == 0)
                    return (false, null, dl.Summary);

                string downloaded = dl.DownloadedFilePaths[0];
                // Verify 100% of torrent SHA-1 pieces (interior + boundary using MonoTorrent's adjacent slices in isolatedDlDir) BEFORE moving!
                var pieceCheck = SdiTorrentPieceVerifier.VerifyFileAgainstTorrent(downloaded, officialTorrentBytes, cancellationToken, isolatedDlDir);
                if (!pieceCheck.IsVerified)
                    return (false, null, $"Downloaded archive '{targetPackFile}' failed torrent SHA-1 piece verification: {pieceCheck.Summary}");

                if (!IsValidSevenZipArchiveFile(downloaded))
                    return (false, null, $"Downloaded archive '{targetPackFile}' failed 7-Zip archive integrity validation.");

                File.Move(downloaded, localPackPath, overwrite: true);
                WritePackVerifiedSidecar(localPackPath, OfficialCatalog?.InfoHashHex ?? dl.RevisionLabel);
            }
            finally
            {
                try { if (Directory.Exists(isolatedDlDir)) Directory.Delete(isolatedDlDir, recursive: true); } catch { }
            }
        }

        // Serialize 7-Zip solid-block extraction to bound peak memory and prevent UI freezes
        await _extractionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var extractProgress = progress is null
                ? null
                : new Progress<SevenZipExtractionProgress>(p =>
                {
                    progress.Report(new SdiTorrentTransferProgress(
                        SdiTorrentTransferState.Verifying,
                        (long)Math.Round(p.Percent),
                        100,
                        p.Percent,
                        0,
                        0,
                        p.EstimatedRemaining,
                        0,
                        0,
                        0,
                        p.StatusMessage));
                });

            var nativeRes = await NativeSevenZipExtractor.ExtractInfFolderAsync(
                localPackPath, entry.InfRelativePath, stagingDirectory, extractProgress, cancellationToken).ConfigureAwait(false);

            if (nativeRes.Succeeded)
                return (true, nativeRes.StagedInfPath, nativeRes.Summary);

            // Preserve SharpCompress as a compatible fallback ONLY if 7zr.exe binary is unavailable (never bypass security rejections!)
            if (string.Equals(nativeRes.BackendUsed, "Unavailable", StringComparison.OrdinalIgnoreCase))
            {
                return await Task.Run(() => ExtractSelectiveInfPackage(localPackPath, entry.InfRelativePath, stagingDirectory, cancellationToken), cancellationToken).ConfigureAwait(false);
            }

            return (false, null, nativeRes.Summary);
        }
        finally
        {
            _extractionGate.Release();
        }
    }

    /// <summary>
    /// Extracts multiple INF driver packages sharing the same local .7z DriverPack in a SINGLE native 7zr.exe pass,
    /// avoiding redundant multi-GB solid-block decompression (e.g., AMD GPIO + PSP + SMBUS from DP_Chipset).
    /// </summary>
    public async Task<Dictionary<string, SevenZipExtractionResult>> ExtractSharedPackPackagesAsync(
        string localPackPath,
        IReadOnlyList<SevenZipMultiInfTarget> targets,
        IProgress<SevenZipExtractionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await _extractionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await NativeSevenZipExtractor.ExtractMultipleInfFoldersAsync(
                localPackPath, targets, progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _extractionGate.Release();
        }
    }

    public byte[]? LoadCachedOrBundledTorrentBytes()
    {
        string cached = Path.Combine(_cacheRoot, "SDI_Update.torrent");
        if (File.Exists(cached)) return File.ReadAllBytes(cached);
        string bundled = Path.Combine(_bundledIndexDir, "SDI_Update.torrent");
        if (File.Exists(bundled)) return File.ReadAllBytes(bundled);
        return null;
    }

    public static bool IsValidSevenZipArchiveFile(string filePath)
    {
        try
        {
            var fi = new FileInfo(filePath);
            if (!fi.Exists || fi.Length < 32) return false;
            byte[] sig = new byte[6];
            using (var fs = File.OpenRead(filePath))
            {
                if (fs.Read(sig, 0, 6) != 6) return false;
            }
            if (sig[0] != 0x37 || sig[1] != 0x7A || sig[2] != 0xBC || sig[3] != 0xAF || sig[4] != 0x27 || sig[5] != 0x1C)
                return false;

            // Validate full 7z end-header structure (catches preallocated sparse/incomplete torrent files!)
            using var archive = SevenZipArchive.OpenArchive(filePath);
            return archive.Entries.Any();
        }
        catch
        {
            return false;
        }
    }

    private static void WritePackVerifiedSidecar(string packPath, string revisionOrHash)
    {
        try
        {
            var fi = new FileInfo(packPath);
            var sidecar = new { FileName = fi.Name, LengthBytes = fi.Length, Revision = revisionOrHash, VerifiedUtc = DateTime.UtcNow };
            File.WriteAllText(packPath + ".verified.json", JsonSerializer.Serialize(sidecar));
        }
        catch { }
    }

    public static (bool Succeeded, string? StagedInfPath, string Summary) ExtractSelectiveInfPackage(
        string sevenZipPath,
        string infRelativePath,
        string stagingDirectory,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(sevenZipPath))
            return (false, null, $"Driverpack archive not found: {Path.GetFileName(sevenZipPath)}");

        string normalizedInf = infRelativePath.Replace('/', '\\').TrimStart('\\');
        string infFolderPrefix = Path.GetDirectoryName(normalizedInf)?.Replace('/', '\\') ?? string.Empty;
        string normalizedPrefix = string.IsNullOrEmpty(infFolderPrefix) ? string.Empty : infFolderPrefix.TrimEnd('\\') + "\\";

        Directory.CreateDirectory(stagingDirectory);
        string fullStagingRoot = Path.GetFullPath(stagingDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        int extractedCount = 0;
        string? stagedInf = null;

        try
        {
            using var archive = SevenZipArchive.OpenArchive(sevenZipPath);
            // Pre-count matching files from 7z header metadata (instant) so we break out of solid-block decompression
            // the moment all target INF + payload files are extracted instead of decompressing the rest of a 1-2 GB pack!
            int expectedMatches = 0;
            foreach (var metaEntry in archive.Entries)
            {
                if (metaEntry.IsDirectory || string.IsNullOrWhiteSpace(metaEntry.Key)) continue;
                string k = metaEntry.Key.Replace('/', '\\').TrimStart('\\');
                bool m = string.IsNullOrEmpty(normalizedPrefix)
                    ? k.Equals(normalizedInf, StringComparison.OrdinalIgnoreCase)
                    : k.StartsWith(normalizedPrefix, StringComparison.OrdinalIgnoreCase);
                if (m) expectedMatches++;
            }

            if (expectedMatches == 0)
                return (false, null, $"Target INF '{infRelativePath}' was not found inside {Path.GetFileName(sevenZipPath)}.");

            using var reader = archive.ExtractAllEntries();
            while (reader.MoveToNextEntry())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var archiveEntry = reader.Entry;
                if (archiveEntry.IsDirectory || string.IsNullOrWhiteSpace(archiveEntry.Key))
                    continue;

                string key = archiveEntry.Key.Replace('/', '\\').TrimStart('\\');
                bool matches = string.IsNullOrEmpty(normalizedPrefix)
                    ? key.Equals(normalizedInf, StringComparison.OrdinalIgnoreCase)
                    : key.StartsWith(normalizedPrefix, StringComparison.OrdinalIgnoreCase);

                if (!matches)
                    continue;

                string relOut = string.IsNullOrEmpty(normalizedPrefix) ? Path.GetFileName(key) : key.Substring(normalizedPrefix.Length);
                string destPath = Path.GetFullPath(Path.Combine(stagingDirectory, relOut));

                if (!destPath.StartsWith(fullStagingRoot, StringComparison.OrdinalIgnoreCase))
                    return (false, null, $"Blocked unsafe archive path traversal entry: {archiveEntry.Key}");

                Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                using var entryStream = reader.OpenEntryStream();
                using var outStream = File.Create(destPath);
                entryStream.CopyTo(outStream);
                extractedCount++;

                if (key.Equals(normalizedInf, StringComparison.OrdinalIgnoreCase))
                    stagedInf = destPath;

                if (extractedCount >= expectedMatches)
                    break;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return (false, null, $"Selective 7z extraction failed: {ex.Message}");
        }

        if (stagedInf is null || !File.Exists(stagedInf))
            return (false, null, $"Target INF '{infRelativePath}' was not found inside {Path.GetFileName(sevenZipPath)}.");

        return (true, stagedInf, $"Extracted {extractedCount} file(s) for {Path.GetFileName(stagedInf)} into protected staging directory.");
    }

    public Task<DriverIndexMetadata> ImportLocalDriverPacksAsync(string folderPath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
                return BuildCurrentMetadata("Selected import folder does not exist.");

            Directory.CreateDirectory(_indexDir);
            Directory.CreateDirectory(_driverPacksDir);
            int importedIndexes = 0;
            int importedPacks = 0;

            foreach (var file in Directory.EnumerateFiles(folderPath, "*.*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string name = Path.GetFileName(file);
                if (name.StartsWith("DP_", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] raw = File.ReadAllBytes(file);
                    if (SdiBinaryIndexReader.InspectBinaryHeader(raw).IsValid)
                    {
                        File.Copy(file, Path.Combine(_indexDir, name), overwrite: true);
                        importedIndexes++;
                    }
                }
                else if ((name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && !name.Equals("index_manifest.json", StringComparison.OrdinalIgnoreCase))
                         || (name.StartsWith("DP_", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)))
                {
                    File.Copy(file, Path.Combine(_indexDir, name), overwrite: true);
                    importedIndexes++;
                }
                else if (name.StartsWith("DP_", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(file, Path.Combine(_driverPacksDir, name), overwrite: true);
                    importedPacks++;
                }
            }

            return BuildCurrentMetadata($"Imported {importedIndexes} index file(s) and {importedPacks} driverpack(s).");
        }, cancellationToken);
    }

    private DriverIndexMetadata BuildCurrentMetadata(string? overrideMessage = null)
    {
        EnsureOfflineTorrentCatalogLoaded();
        var (activeDir, isBundled) = ResolveActiveIndexDirectory();
        int packCount = Directory.Exists(_driverPacksDir) ? Directory.EnumerateFiles(_driverPacksDir, "DP_*.7z", SearchOption.AllDirectories).Count() : 0;

        if (activeDir is null)
        {
            return new DriverIndexMetadata
            {
                ProviderName = ProviderName,
                IndexVersion = "Unavailable",
                LastUpdatedUtc = null,
                EntryCount = 0,
                DriverPackCount = packCount,
                IsAvailable = false,
                IsOfflineCache = true,
                StatusMessage = overrideMessage ?? "No local SDI index loaded. Click Check for Updates to initialize the SDI driver database."
            };
        }

        int validBinCount = 0;
        foreach (var bf in Directory.EnumerateFiles(activeDir, "DP_*.bin", SearchOption.AllDirectories))
        {
            try
            {
                byte[] hdr = new byte[21];
                using var fs = File.OpenRead(bf);
                if (fs.Read(hdr, 0, hdr.Length) == hdr.Length && SdiBinaryIndexReader.InspectBinaryHeader(hdr).IsValid)
                    validBinCount++;
            }
            catch { }
        }

        int jsonCount = Directory.EnumerateFiles(activeDir, "*.json", SearchOption.AllDirectories)
            .Count(f => !Path.GetFileName(f).Equals("index_manifest.json", StringComparison.OrdinalIgnoreCase));
        int txtCount = Directory.EnumerateFiles(activeDir, "DP_*.txt", SearchOption.AllDirectories).Count();
        int totalIndexFiles = validBinCount + jsonCount + txtCount;

        // Avoid decoding 2.86M binary entries just for metadata checks; count exact entries only for small JSON/TXT files
        int quickEntryCount = validBinCount > 0 ? validBinCount : 0;
        if (validBinCount == 0 && (jsonCount > 0 || txtCount > 0))
            quickEntryCount = LoadEntriesAsync().GetAwaiter().GetResult().Count;

        var manifest = ReadManifest(activeDir);
        DateTime? latestWrite = manifest?.UpdatedUtc;
        if (latestWrite is null)
        {
            var files = Directory.EnumerateFiles(activeDir, "*.*", SearchOption.AllDirectories).ToList();
            if (files.Count > 0)
                latestWrite = files.Max(f => File.GetLastWriteTimeUtc(f));
        }

        bool available = totalIndexFiles > 0 && (validBinCount > 0 || quickEntryCount > 0);
        string revLabel = manifest?.RevisionLabel ?? OfficialCatalog?.RevisionLabel ?? $"SDI-Local-{latestWrite?.ToString("yyyyMMdd") ?? "Cache"}";
        string origin = isBundled ? "Built-in offline SDI database" : "Local SDI database";
        string statusMsg = overrideMessage ?? (available
            ? $"{origin} ({revLabel}) ready — {totalIndexFiles} index file(s), {packCount} cached driverpack(s)."
            : "No local SDI index loaded. Click Check for Updates to initialize the SDI driver database.");

        return new DriverIndexMetadata
        {
            ProviderName = ProviderName,
            IndexVersion = available ? revLabel : "Unavailable",
            LastUpdatedUtc = latestWrite,
            EntryCount = quickEntryCount,
            DriverPackCount = packCount,
            IsAvailable = available,
            IsOfflineCache = true,
            StatusMessage = statusMsg
        };
    }
}
