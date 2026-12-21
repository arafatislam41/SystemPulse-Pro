namespace SystemPulsePro.Core.Drivers;

public enum SdiTorrentTransferState
{
    Idle,
    Initializing,
    Downloading,
    Paused,
    Verifying,
    Completed,
    Cancelled,
    Failed
}

public sealed record SdiTorrentSelectivePlan(
    string RevisionLabel,
    string InfoHashHex,
    int SelectedFileCount,
    int ExcludedFileCount,
    long SelectedPayloadBytes,
    long PieceLengthBytes,
    int SelectedPieceCount,
    long EstimatedWireBytesWithBoundaryPieces,
    long BoundaryOverheadBytes,
    IReadOnlyList<string> SelectedRelativePaths);

public sealed record SdiTorrentTransferProgress(
    SdiTorrentTransferState State,
    long BytesDownloaded,
    long TotalSelectedBytes,
    double PercentComplete,
    long DownloadSpeedBytesPerSecond,
    long UploadSpeedBytesPerSecond,
    TimeSpan? EstimatedRemaining,
    int ConnectedPeers,
    int AvailablePeers,
    int HashFailCount,
    string StatusMessage);

public sealed record SdiTorrentDownloadOptions(
    bool UserExplicitlyConsentedP2p,
    long MaxDownloadBytesPerSecond = 0,
    long MaxUploadBytesPerSecond = 512 * 1024,
    int MaxRetries = 2,
    TimeSpan? PeerDiscoveryTimeout = null);

public sealed record SdiTorrentDownloadResult(
    bool Succeeded,
    bool WasCancelled,
    string RevisionLabel,
    IReadOnlyList<string> DownloadedFilePaths,
    long TotalBytesDownloaded,
    long TotalBytesUploaded,
    int HashFailCount,
    TimeSpan Duration,
    string Summary,
    string? ErrorMessage = null);

public interface ISdiTorrentDownloadService
{
    /// <summary>
    /// Computes the exact selective download plan (including shared torrent boundary pieces)
    /// without starting any network or P2P activity.
    /// </summary>
    SdiTorrentSelectivePlan PlanSelectiveDownload(
        byte[] torrentBytes,
        Func<string, bool> fileSelector);

    /// <summary>
    /// Downloads only the selected files from an official SDI torrent using an isolated,
    /// on-demand BitTorrent engine. Requires explicit informed P2P consent, never seeds
    /// after completion, and releases all sockets/handles immediately upon completion or cancellation.
    /// </summary>
    Task<SdiTorrentDownloadResult> DownloadSelectedFilesAsync(
        byte[] torrentBytes,
        string destinationDirectory,
        Func<string, bool> fileSelector,
        SdiTorrentDownloadOptions options,
        IProgress<SdiTorrentTransferProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task PauseActiveTransferAsync();
    Task ResumeActiveTransferAsync();
}
