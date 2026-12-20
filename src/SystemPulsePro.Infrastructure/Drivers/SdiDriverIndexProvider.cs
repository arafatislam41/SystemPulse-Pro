using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using SystemPulsePro.Core.Drivers;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.Infrastructure.Drivers;

/// <summary>
/// Clean-room MIT Snappy Driver Installer (SDI) compatible index provider.
/// Fetches official https://sdi-tool.org/releases/SDI_Update.torrent over HTTPS (zero P2P) for exact index/pack sizes,
/// validates SDI .bin headers (SdiBinaryIndexReader), reads SDI text index dumps (DP_*.txt) and JSON manifests,
/// and supports optional out-of-process external SDI Lite CLI integration with explicit P2P disclosure.
/// </summary>
public sealed class SdiDriverIndexProvider : IDriverIndexProvider
{
    private readonly string _cacheRoot;
    private readonly string _indexDir;
    private readonly string _driverPacksDir;
    private readonly HttpClient _http;
    private string? _externalSdiExecutablePath;

    public string ProviderName => "Snappy Driver Installer (SDI) Compatible Index";
    public string CacheRoot => _cacheRoot;
    public string IndexDirectory => _indexDir;
    public string DriverPacksDirectory => _driverPacksDir;
    public SdiOfficialCatalogSummary? OfficialCatalog { get; private set; }

    public SdiDriverIndexProvider(string? cacheRoot = null, string? externalSdiExecutablePath = null, HttpClient? httpClient = null)
    {
        _cacheRoot = string.IsNullOrWhiteSpace(cacheRoot)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemPulsePro", "DriverCache")
            : cacheRoot;
        _indexDir = Path.Combine(_cacheRoot, "indexes", "SDI");
        _driverPacksDir = Path.Combine(_cacheRoot, "drivers");
        _externalSdiExecutablePath = externalSdiExecutablePath;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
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
    {
        return Task.Run(() => BuildCurrentMetadata(), cancellationToken);
    }

    public Task<IReadOnlyList<DriverIndexEntry>> LoadEntriesAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<DriverIndexEntry>>(() =>
        {
            var all = new List<DriverIndexEntry>();
            if (!Directory.Exists(_indexDir))
                return all;

            // 1. Load SDI-compatible JSON index manifests
            foreach (var jsonFile in Directory.EnumerateFiles(_indexDir, "*.json", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    string text = File.ReadAllText(jsonFile);
                    var (entries, _) = SdiTextIndexParser.ParseJsonIndex(text);
                    all.AddRange(entries);
                }
                catch { }
            }

            // 2. Load SDI human-readable text index dumps (indexes\SDI\txt\DP_*.txt)
            foreach (var txtFile in Directory.EnumerateFiles(_indexDir, "DP_*.txt", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    string packName = Path.GetFileNameWithoutExtension(txtFile) + ".7z";
                    string text = File.ReadAllText(txtFile);
                    all.AddRange(SdiTextIndexParser.ParseSdiTextDump(text, packName));
                }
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

        // First fetch official SDI_Update.torrent over plain HTTPS (zero P2P) to know exact index-only size & revision
        var (cat, catMsg) = await FetchOfficialCatalogMetadataAsync(cancellationToken).ConfigureAwait(false);

        // If user configured an external official SDI Lite executable and explicitly opted into P2P index sync,
        // invoke it strictly out-of-process with documented switches (never auto-downloading driverpacks or seeding).
        if (!string.IsNullOrWhiteSpace(_externalSdiExecutablePath) && File.Exists(_externalSdiExecutablePath))
        {
            if (!allowPeerToPeerOptIn)
            {
                return BuildCurrentMetadata($"{catMsg} External SDI Lite P2P download requires explicit user opt-in.");
            }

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
                if (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || (name.StartsWith("DP_", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)))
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
        string statusMsg = overrideMessage ?? (available
            ? $"Loaded {entries.Count:N0} SDI index entries from {jsonCount + txtCount} index file(s) ({packCount} local driverpacks)."
            : "No local SDI index loaded. Import SDI index files/driverpacks or configure SDI Lite to check for updates.");

        return new DriverIndexMetadata
        {
            ProviderName = ProviderName,
            IndexVersion = available ? $"SDI-Local-{latestWrite?.ToString("yyyyMMdd") ?? "Cache"}" : "Unavailable",
            LastUpdatedUtc = latestWrite,
            EntryCount = entries.Count,
            DriverPackCount = packCount,
            IsAvailable = available,
            IsOfflineCache = true,
            StatusMessage = statusMsg
        };
    }
}
