using System.Diagnostics;
using System.Text.Json;
using SystemPulsePro.Core.Drivers;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.Infrastructure.Drivers;

/// <summary>
/// Clean-room MIT Snappy Driver Installer (SDI) compatible index provider.
/// Reads SDI text index dumps (indexes\SDI\txt\DP_*.txt), SDI-compatible JSON manifests,
/// and scans locally imported DP_*.7z driverpacks without copying any GPL v3 SDI source code.
/// Optional external SDI Lite CLI integration runs strictly out-of-process with explicit user P2P disclosure.
/// </summary>
public sealed class SdiDriverIndexProvider : IDriverIndexProvider
{
    private readonly string _cacheRoot;
    private readonly string _indexDir;
    private readonly string _driverPacksDir;
    private string? _externalSdiExecutablePath;

    public string ProviderName => "Snappy Driver Installer (SDI) Compatible Index";
    public string CacheRoot => _cacheRoot;
    public string IndexDirectory => _indexDir;
    public string DriverPacksDirectory => _driverPacksDir;

    public SdiDriverIndexProvider(string? cacheRoot = null, string? externalSdiExecutablePath = null)
    {
        _cacheRoot = string.IsNullOrWhiteSpace(cacheRoot)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemPulsePro", "DriverCache")
            : cacheRoot;
        _indexDir = Path.Combine(_cacheRoot, "indexes", "SDI");
        _driverPacksDir = Path.Combine(_cacheRoot, "drivers");
        _externalSdiExecutablePath = externalSdiExecutablePath;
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

        // If user configured an external official SDI Lite executable and explicitly opted into P2P index sync,
        // invoke it strictly out-of-process with documented switches (never auto-downloading driverpacks or seeding).
        if (!string.IsNullOrWhiteSpace(_externalSdiExecutablePath) && File.Exists(_externalSdiExecutablePath))
        {
            if (!allowPeerToPeerOptIn)
            {
                return BuildCurrentMetadata("External SDI Lite requires explicit BitTorrent/P2P network opt-in before refreshing online indexes.");
            }

            progress?.Report(new DriverDownloadProgress("sdi-index", 0, 0, 0, null, "Invoking external SDI Lite to export local text indexes..."));
            string txtOut = Path.Combine(_indexDir, "txt");
            Directory.CreateDirectory(txtOut);

            var psi = new ProcessStartInfo
            {
                FileName = _externalSdiExecutablePath,
                Arguments = $"-nogui -license -nologfile -nosnapshot -index_dir:\"{_indexDir}\" -drp_dir:\"{_driverPacksDir}\" -output_dir:\"{txtOut}\"",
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
                return BuildCurrentMetadata($"External SDI Lite index refresh failed: {ex.Message}");
            }
        }

        return BuildCurrentMetadata();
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
