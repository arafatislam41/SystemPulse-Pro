using System.Diagnostics;
using System.Net.Http;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;
using SystemPulsePro.Core.Drivers;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.Infrastructure.Drivers;

/// <summary>
/// Clean-room MIT Snappy Driver Installer (SDI) compatible index provider.
/// Fetches official https://sdi-tool.org/releases/SDI_Update.torrent over HTTPS (zero P2P) for exact index/pack sizes,
/// selectively downloads Index/SDI/DP_*.bin via an isolated, lazy-loaded MonoTorrent engine ONLY after explicit P2P consent,
/// natively decodes SDW v0x204/v0x205 LZMA86 binary indexes via SdiBinaryIndexReader (MIT + SharpCompress),
/// selectively extracts required driver packages from DP_*.7z archives with path-traversal protection,
/// and preserves the last known working database if a refresh fails.
/// </summary>
public sealed class SdiDriverIndexProvider : IDriverIndexProvider
{
    private readonly string _cacheRoot;
    private readonly string _indexDir;
    private readonly string _driverPacksDir;
    private readonly HttpClient _http;
    private readonly Func<ISdiTorrentDownloadService> _torrentServiceFactory;
    private ISdiTorrentDownloadService? _torrentService;
    private string? _externalSdiExecutablePath;

    public string ProviderName => "Snappy Driver Installer (SDI) Compatible Index";
    public string CacheRoot => _cacheRoot;
    public string IndexDirectory => _indexDir;
    public string DriverPacksDirectory => _driverPacksDir;
    public SdiOfficialCatalogSummary? OfficialCatalog { get; private set; }
    public bool IsTorrentEngineInitialized => _torrentService is not null;

    public SdiDriverIndexProvider(
        string? cacheRoot = null,
        string? externalSdiExecutablePath = null,
        HttpClient? httpClient = null,
        Func<ISdiTorrentDownloadService>? torrentServiceFactory = null)
    {
        _cacheRoot = string.IsNullOrWhiteSpace(cacheRoot)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemPulsePro", "DriverCache")
            : cacheRoot;
        _indexDir = Path.Combine(_cacheRoot, "indexes", "SDI");
        _driverPacksDir = Path.Combine(_cacheRoot, "drivers");
        _externalSdiExecutablePath = externalSdiExecutablePath;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        _torrentServiceFactory = torrentServiceFactory ?? (() => new MonoTorrentSdiDownloadService());
    }

    private ISdiTorrentDownloadService GetOrCreateTorrentService()
        => _torrentService ??= _torrentServiceFactory();

    public static bool IsIndexBinaryPath(string normalizedPath)
    {
        string fileName = Path.GetFileName(normalizedPath);
        return (normalizedPath.Contains("Index/SDI/", StringComparison.OrdinalIgnoreCase)
                || normalizedPath.Contains("indexes/", StringComparison.OrdinalIgnoreCase)
                || fileName.StartsWith("DP_", StringComparison.OrdinalIgnoreCase))
               && fileName.EndsWith(".bin", StringComparison.OrdinalIgnoreCase);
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
            string cachedTorrent = Path.Combine(_cacheRoot, "SDI_Update.torrent");
            if (File.Exists(cachedTorrent))
            {
                var (cached, _) = SdiTorrentCatalogParser.ParseTorrentBytes(await File.ReadAllBytesAsync(cachedTorrent, cancellationToken).ConfigureAwait(false), File.GetLastWriteTimeUtc(cachedTorrent));
                if (cached is not null)
                {
                    OfficialCatalog = cached;
                    return (cached, $"Using cached SDI catalog ({cached.RevisionLabel}, {cached.IndexFileCount} indexes, {cached.TotalIndexBytes / (1024.0 * 1024.0):F1} MB). Online fetch unavailable: {ex.Message}");
                }
            }
            return (null, $"Could not reach official SDI catalog over HTTPS: {ex.Message}");
        }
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
            if (!Directory.Exists(_indexDir))
                return all;

            var packSizes = OfficialCatalog?.DriverPacks
                .ToDictionary(p => Path.GetFileName(p.RelativePath), p => p.LengthBytes, StringComparer.OrdinalIgnoreCase);

            // 1. Natively decode genuine SDI binary index files (DP_*.bin — SDW v0x204/v0x205/v0x206 LZMA86)
            foreach (var binFile in Directory.EnumerateFiles(_indexDir, "DP_*.bin", SearchOption.AllDirectories))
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

            // 2. Load SDI-compatible JSON index manifests
            foreach (var jsonFile in Directory.EnumerateFiles(_indexDir, "*.json", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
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
            foreach (var txtFile in Directory.EnumerateFiles(_indexDir, "DP_*.txt", SearchOption.AllDirectories))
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

        // Step 1: Fetch official SDI_Update.torrent over plain HTTPS (zero P2P) to discover exact index-only size & revision
        var (cat, catMsg) = await FetchOfficialCatalogMetadataAsync(cancellationToken).ConfigureAwait(false);
        string cachedTorrentPath = Path.Combine(_cacheRoot, "SDI_Update.torrent");

        if (!allowPeerToPeerOptIn)
            return BuildCurrentMetadata($"{catMsg} Peer-to-peer index download requires explicit user approval.");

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

                    // Atomic swap: only replace cached .bin files if at least one valid SDW binary index was verified.
                    // Preserves the last known working database intact if verification fails.
                    if (validCount > 0)
                    {
                        foreach (var src in validatedFiles)
                            File.Copy(src, Path.Combine(_indexDir, Path.GetFileName(src)), overwrite: true);

                        return BuildCurrentMetadata($"Downloaded and verified {validCount} SDI binary index file(s) ({dlResult.RevisionLabel}). P2P session closed.");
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

        return BuildCurrentMetadata(cat is not null ? catMsg : null);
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
        string localPackPath = Path.Combine(_driverPacksDir, Path.GetFileName(entry.DriverPackName));

        if (!File.Exists(localPackPath))
        {
            if (!userExplicitlyConsentedP2p)
                return (false, null, $"Downloading {entry.DriverPackName} requires explicit peer-to-peer consent.");

            string cachedTorrentPath = Path.Combine(_cacheRoot, "SDI_Update.torrent");
            if (!File.Exists(cachedTorrentPath))
                await FetchOfficialCatalogMetadataAsync(cancellationToken).ConfigureAwait(false);
            if (!File.Exists(cachedTorrentPath))
                return (false, null, "Official SDI torrent metadata unavailable; cannot download driverpack.");

            byte[] torrentBytes = await File.ReadAllBytesAsync(cachedTorrentPath, cancellationToken).ConfigureAwait(false);
            string targetPackFile = Path.GetFileName(entry.DriverPackName);
            var torrentSvc = GetOrCreateTorrentService();
            var dl = await torrentSvc.DownloadSelectedFilesAsync(
                torrentBytes,
                _cacheRoot,
                relPath => Path.GetFileName(relPath).Equals(targetPackFile, StringComparison.OrdinalIgnoreCase),
                new SdiTorrentDownloadOptions(UserExplicitlyConsentedP2p: true),
                progress,
                cancellationToken).ConfigureAwait(false);

            if (!dl.Succeeded || dl.DownloadedFilePaths.Count == 0)
                return (false, null, dl.Summary);

            string downloaded = dl.DownloadedFilePaths[0];
            if (!downloaded.Equals(localPackPath, StringComparison.OrdinalIgnoreCase))
                File.Copy(downloaded, localPackPath, overwrite: true);
        }

        return await Task.Run(() => ExtractSelectiveInfPackage(localPackPath, entry.InfRelativePath, stagingDirectory, cancellationToken), cancellationToken).ConfigureAwait(false);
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
            foreach (var archiveEntry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (archiveEntry.IsDirectory || string.IsNullOrWhiteSpace(archiveEntry.Key))
                    continue;

                string key = archiveEntry.Key.Replace('/', '\\').TrimStart('\\');
                bool matches = string.IsNullOrEmpty(normalizedPrefix)
                    ? key.Equals(normalizedInf, StringComparison.OrdinalIgnoreCase)
                    : key.StartsWith(normalizedPrefix, StringComparison.OrdinalIgnoreCase);

                if (!matches)
                    continue;

                // Strip leading folder prefix so the extracted INF sits cleanly inside stagingDirectory
                string relOut = string.IsNullOrEmpty(normalizedPrefix) ? Path.GetFileName(key) : key.Substring(normalizedPrefix.Length);
                string destPath = Path.GetFullPath(Path.Combine(stagingDirectory, relOut));

                // Strict Zip-Slip / path-traversal protection
                if (!destPath.StartsWith(fullStagingRoot, StringComparison.OrdinalIgnoreCase))
                    return (false, null, $"Blocked unsafe archive path traversal entry: {archiveEntry.Key}");

                Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                using var entryStream = archiveEntry.OpenEntryStream();
                using var outStream = File.Create(destPath);
                entryStream.CopyTo(outStream);
                extractedCount++;

                if (key.Equals(normalizedInf, StringComparison.OrdinalIgnoreCase))
                    stagedInf = destPath;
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
                else if (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || (name.StartsWith("DP_", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)))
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
        int binCount = Directory.Exists(_indexDir) ? Directory.EnumerateFiles(_indexDir, "DP_*.bin", SearchOption.AllDirectories).Count() : 0;
        int jsonCount = Directory.Exists(_indexDir) ? Directory.EnumerateFiles(_indexDir, "*.json", SearchOption.AllDirectories).Count() : 0;
        int txtCount = Directory.Exists(_indexDir) ? Directory.EnumerateFiles(_indexDir, "DP_*.txt", SearchOption.AllDirectories).Count() : 0;
        int packCount = Directory.Exists(_driverPacksDir) ? Directory.EnumerateFiles(_driverPacksDir, "DP_*.7z", SearchOption.AllDirectories).Count() : 0;

        var entries = LoadEntriesAsync().GetAwaiter().GetResult();
        DateTime? latestWrite = null;
        if (Directory.Exists(_indexDir))
        {
            var files = Directory.EnumerateFiles(_indexDir, "*.*", SearchOption.AllDirectories).ToList();
            if (files.Count > 0)
                latestWrite = files.Max(f => File.GetLastWriteTimeUtc(f));
        }

        bool available = entries.Count > 0;
        int totalIndexFiles = binCount + jsonCount + txtCount;
        string revLabel = OfficialCatalog?.RevisionLabel ?? $"SDI-Local-{latestWrite?.ToString("yyyyMMdd") ?? "Cache"}";
        string statusMsg = overrideMessage ?? (available
            ? $"Loaded {entries.Count:N0} SDI index entries from {totalIndexFiles} index file(s) ({packCount} local driverpacks)."
            : "No local SDI index loaded. Click Check for Updates to initialize the SDI driver database.");

        return new DriverIndexMetadata
        {
            ProviderName = ProviderName,
            IndexVersion = available ? revLabel : "Unavailable",
            LastUpdatedUtc = latestWrite,
            EntryCount = entries.Count,
            DriverPackCount = packCount,
            IsAvailable = available,
            IsOfflineCache = true,
            StatusMessage = statusMsg
        };
    }
}
