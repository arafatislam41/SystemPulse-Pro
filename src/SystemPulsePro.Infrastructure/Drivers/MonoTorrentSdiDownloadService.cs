using System.Diagnostics;
using MonoTorrent;
using MonoTorrent.Client;
using SystemPulsePro.Core.Drivers;

namespace SystemPulsePro.Infrastructure.Drivers;

/// <summary>
/// Isolated, lazy-loaded MonoTorrent (MIT) provider for selective SDI index (.bin)
/// and driverpack (.7z) acquisition. Never initialized at startup, requires explicit
/// informed P2P consent, stops immediately on completion (no post-completion seeding),
/// and disposes all sockets, file handles, and workers upon exit.
/// </summary>
public sealed class MonoTorrentSdiDownloadService : ISdiTorrentDownloadService
{
    private readonly SemaphoreSlim _activeLock = new(1, 1);
    private TorrentManager? _activeManager;
    private volatile bool _isPaused;

    public SdiTorrentSelectivePlan PlanSelectiveDownload(
        byte[] torrentBytes,
        Func<string, bool> fileSelector)
    {
        ArgumentNullException.ThrowIfNull(torrentBytes);
        ArgumentNullException.ThrowIfNull(fileSelector);

        var torrent = Torrent.Load(torrentBytes);
        string revision = "SDI-Official";
        var selectedPaths = new List<string>();
        var selectedPieces = new HashSet<int>();
        long selectedPayloadBytes = 0;
        int excludedCount = 0;

        foreach (var file in torrent.Files)
        {
            string normalized = file.Path.Replace('\\', '/');
            string fileName = Path.GetFileName(normalized);
            if (fileName.StartsWith("SDI_x64_R", StringComparison.OrdinalIgnoreCase) &&
                fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                revision = Path.GetFileNameWithoutExtension(fileName);
            }

            if (fileSelector(normalized))
            {
                selectedPaths.Add(normalized);
                selectedPayloadBytes += file.Length;
                for (int p = file.StartPieceIndex; p <= file.EndPieceIndex; p++)
                    selectedPieces.Add(p);
            }
            else
            {
                excludedCount++;
            }
        }

        long pieceLength = torrent.PieceLength;
        long wireBytes = (long)selectedPieces.Count * pieceLength;
        if (wireBytes > torrent.Size)
            wireBytes = torrent.Size;
        long boundaryOverhead = Math.Max(0, wireBytes - selectedPayloadBytes);

        return new SdiTorrentSelectivePlan(
            RevisionLabel: revision,
            InfoHashHex: torrent.InfoHashes.V1OrV2.ToHex().ToLowerInvariant(),
            SelectedFileCount: selectedPaths.Count,
            ExcludedFileCount: excludedCount,
            SelectedPayloadBytes: selectedPayloadBytes,
            PieceLengthBytes: pieceLength,
            SelectedPieceCount: selectedPieces.Count,
            EstimatedWireBytesWithBoundaryPieces: wireBytes,
            BoundaryOverheadBytes: boundaryOverhead,
            SelectedRelativePaths: selectedPaths);
    }

    public async Task<SdiTorrentDownloadResult> DownloadSelectedFilesAsync(
        byte[] torrentBytes,
        string destinationDirectory,
        Func<string, bool> fileSelector,
        SdiTorrentDownloadOptions options,
        IProgress<SdiTorrentTransferProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        if (!options.UserExplicitlyConsentedP2p)
        {
            return new SdiTorrentDownloadResult(
                false, false, "Unavailable", [], 0, 0, 0, sw.Elapsed,
                "Peer-to-peer transfer blocked: explicit informed P2P consent is required.",
                "Explicit informed P2P consent was not granted.");
        }

        SdiTorrentSelectivePlan plan;
        Torrent torrent;
        try
        {
            plan = PlanSelectiveDownload(torrentBytes, fileSelector);
            torrent = Torrent.Load(torrentBytes);
        }
        catch (Exception ex)
        {
            return new SdiTorrentDownloadResult(
                false, false, "Invalid", [], 0, 0, 0, sw.Elapsed,
                $"Failed to parse SDI torrent metadata: {ex.Message}", ex.Message);
        }

        if (plan.SelectedFileCount == 0)
        {
            return new SdiTorrentDownloadResult(
                false, false, plan.RevisionLabel, [], 0, 0, 0, sw.Elapsed,
                "No files matched the selective download filter.",
                "Selective filter matched zero torrent files.");
        }

        Directory.CreateDirectory(destinationDirectory);
        string cacheDir = Path.Combine(destinationDirectory, ".mt-cache");
        Directory.CreateDirectory(cacheDir);

        int maxAttempts = Math.Max(1, options.MaxRetries + 1);
        Exception? lastError = null;

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ClientEngine? engine = null;
            TorrentManager? manager = null;
            int hashFails = 0;

            try
            {
                progress?.Report(new SdiTorrentTransferProgress(
                    SdiTorrentTransferState.Initializing, 0, plan.SelectedPayloadBytes, 0, 0, 0, null, 0, 0, 0,
                    $"Initializing isolated BitTorrent session (attempt {attempt}/{maxAttempts})..."));

                var settingsBuilder = new EngineSettingsBuilder
                {
                    AllowPortForwarding = false,
                    AllowLocalPeerDiscovery = false,
                    AutoSaveLoadDhtCache = false,
                    AutoSaveLoadFastResume = false,
                    AutoSaveLoadMagnetLinkMetadata = false,
                    CacheDirectory = cacheDir,
                    MaximumDownloadRate = (int)Math.Clamp(options.MaxDownloadBytesPerSecond, 0, int.MaxValue),
                    MaximumUploadRate = (int)Math.Clamp(options.MaxUploadBytesPerSecond, 0, int.MaxValue),
                    MaximumConnections = 40
                };

                engine = new ClientEngine(settingsBuilder.ToSettings());
                var torrentSettings = new TorrentSettingsBuilder
                {
                    MaximumDownloadRate = (int)Math.Clamp(options.MaxDownloadBytesPerSecond, 0, int.MaxValue),
                    MaximumUploadRate = (int)Math.Clamp(options.MaxUploadBytesPerSecond, 0, int.MaxValue),
                    AllowDht = true,
                    AllowPeerExchange = true
                }.ToSettings();

                manager = await engine.AddAsync(torrent, destinationDirectory, torrentSettings);
                manager.PieceHashed += (_, e) =>
                {
                    if (!e.HashPassed && manager.State == TorrentState.Downloading)
                        Interlocked.Increment(ref hashFails);
                };

                // Configure strict selective file priorities BEFORE starting network activity
                var selectedSet = new HashSet<string>(plan.SelectedRelativePaths, StringComparer.OrdinalIgnoreCase);
                foreach (var file in manager.Files)
                {
                    string normalized = file.Path.Replace('\\', '/');
                    var priority = selectedSet.Contains(normalized) ? Priority.Normal : Priority.DoNotDownload;
                    await manager.SetFilePriorityAsync(file, priority);
                }

                await _activeLock.WaitAsync(cancellationToken);
                try
                {
                    _activeManager = manager;
                    _isPaused = false;
                }
                finally { _activeLock.Release(); }

                await manager.StartAsync();

                TimeSpan peerTimeout = options.PeerDiscoveryTimeout ?? TimeSpan.FromSeconds(45);
                var noPeerStopwatch = Stopwatch.StartNew();

                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    long downloadedSelected = 0;
                    bool allSelectedComplete = true;
                    foreach (var file in manager.Files)
                    {
                        if (file.Priority == Priority.DoNotDownload) continue;
                        long fileDone = file.BytesDownloaded();
                        downloadedSelected += Math.Min(fileDone, file.Length);
                        if (fileDone < file.Length)
                            allSelectedComplete = false;
                    }

                    double pct = plan.SelectedPayloadBytes > 0
                        ? Math.Clamp(downloadedSelected * 100.0 / plan.SelectedPayloadBytes, 0, 100)
                        : 100;
                    long dlRate = manager.Monitor.DownloadRate;
                    long ulRate = manager.Monitor.UploadRate;
                    int connectedPeers = manager.OpenConnections;
                    int availablePeers = manager.Peers.Available;

                    if (connectedPeers > 0 || downloadedSelected > 0)
                        noPeerStopwatch.Reset();
                    else if (noPeerStopwatch.Elapsed >= peerTimeout)
                        throw new TimeoutException($"No active SDI BitTorrent peers found within {peerTimeout.TotalSeconds:F0}s.");

                    TimeSpan? eta = dlRate > 0 && plan.SelectedPayloadBytes > downloadedSelected
                        ? TimeSpan.FromSeconds((plan.SelectedPayloadBytes - downloadedSelected) / (double)dlRate)
                        : null;

                    progress?.Report(new SdiTorrentTransferProgress(
                        _isPaused ? SdiTorrentTransferState.Paused : SdiTorrentTransferState.Downloading,
                        downloadedSelected,
                        plan.SelectedPayloadBytes,
                        pct,
                        dlRate,
                        ulRate,
                        eta,
                        connectedPeers,
                        availablePeers,
                        Volatile.Read(ref hashFails),
                        _isPaused
                            ? "Download paused."
                            : $"Downloading SDI files ({pct:F1}%) · Peers: {connectedPeers}/{availablePeers}"));

                    if (allSelectedComplete)
                        break;

                    await Task.Delay(500, cancellationToken);
                }

                // Immediately stop torrent activity — NEVER seed after completion
                progress?.Report(new SdiTorrentTransferProgress(
                    SdiTorrentTransferState.Verifying, plan.SelectedPayloadBytes, plan.SelectedPayloadBytes, 100,
                    0, 0, TimeSpan.Zero, 0, 0, Volatile.Read(ref hashFails),
                    "Stopping P2P session and verifying downloaded files..."));

                long totalDl = manager.Monitor.DataBytesReceived;
                long totalUl = manager.Monitor.DataBytesSent;
                var downloadedPaths = manager.Files
                    .Where(f => f.Priority != Priority.DoNotDownload && File.Exists(f.FullPath))
                    .Select(f => f.FullPath)
                    .ToList();

                await manager.StopAsync();
                await engine.StopAllAsync();
                engine.Dispose();
                engine = null;
                TryDeleteDirectory(cacheDir);

                progress?.Report(new SdiTorrentTransferProgress(
                    SdiTorrentTransferState.Completed, plan.SelectedPayloadBytes, plan.SelectedPayloadBytes, 100,
                    0, 0, TimeSpan.Zero, 0, 0, Volatile.Read(ref hashFails),
                    $"Downloaded {downloadedPaths.Count} SDI file(s) and closed P2P session."));

                return new SdiTorrentDownloadResult(
                    true, false, plan.RevisionLabel, downloadedPaths, totalDl, totalUl,
                    Volatile.Read(ref hashFails), sw.Elapsed,
                    $"Downloaded {downloadedPaths.Count} file(s) from {plan.RevisionLabel} (P2P session closed, seeding disabled).");
            }
            catch (OperationCanceledException)
            {
                await CleanupEngineAsync(engine, manager, cacheDir);
                progress?.Report(new SdiTorrentTransferProgress(
                    SdiTorrentTransferState.Cancelled, 0, plan.SelectedPayloadBytes, 0, 0, 0, null, 0, 0,
                    Volatile.Read(ref hashFails), "P2P download cancelled and session closed."));
                return new SdiTorrentDownloadResult(
                    false, true, plan.RevisionLabel, [], 0, 0, Volatile.Read(ref hashFails), sw.Elapsed,
                    "P2P download cancelled by user.");
            }
            catch (Exception ex)
            {
                lastError = ex;
                await CleanupEngineAsync(engine, manager, cacheDir);
                if (attempt < maxAttempts && !cancellationToken.IsCancellationRequested)
                    await Task.Delay(TimeSpan.FromSeconds(2 * attempt), cancellationToken);
            }
            finally
            {
                await _activeLock.WaitAsync(CancellationToken.None);
                try { _activeManager = null; _isPaused = false; }
                finally { _activeLock.Release(); }
            }
        }

        progress?.Report(new SdiTorrentTransferProgress(
            SdiTorrentTransferState.Failed, 0, plan.SelectedPayloadBytes, 0, 0, 0, null, 0, 0, 0,
            $"P2P download failed: {lastError?.Message}"));

        return new SdiTorrentDownloadResult(
            false, false, plan.RevisionLabel, [], 0, 0, 0, sw.Elapsed,
            $"SDI P2P download failed: {lastError?.Message}",
            lastError?.Message);
    }

    public async Task PauseActiveTransferAsync()
    {
        await _activeLock.WaitAsync();
        try
        {
            if (_activeManager is not null && !_isPaused)
            {
                await _activeManager.PauseAsync();
                _isPaused = true;
            }
        }
        finally { _activeLock.Release(); }
    }

    public async Task ResumeActiveTransferAsync()
    {
        await _activeLock.WaitAsync();
        try
        {
            if (_activeManager is not null && _isPaused)
            {
                await _activeManager.StartAsync();
                _isPaused = false;
            }
        }
        finally { _activeLock.Release(); }
    }

    private static async Task CleanupEngineAsync(ClientEngine? engine, TorrentManager? manager, string cacheDir)
    {
        try { if (manager is not null) await manager.StopAsync(); } catch { }
        try { if (engine is not null) await engine.StopAllAsync(); } catch { }
        try { engine?.Dispose(); } catch { }
        TryDeleteDirectory(cacheDir);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch { }
    }
}
