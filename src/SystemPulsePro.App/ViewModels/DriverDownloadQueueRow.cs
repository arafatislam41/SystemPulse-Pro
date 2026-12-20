using CommunityToolkit.Mvvm.ComponentModel;
using SystemPulsePro.Core.Drivers;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.App.ViewModels;

public sealed partial class DriverDownloadQueueRow : ObservableObject
{
    public string QueueId { get; } = Guid.NewGuid().ToString("N")[..10];
    public DriverEvaluationResult Evaluation { get; }
    public string PackageIdentityKey { get; }
    public string DeviceName => Evaluation.Device.DeviceName;
    public string DriverPackName { get; }
    public long PackageSizeBytes { get; }
    public string PackageSizeDisplay => IsCached ? $"Cached ({DriverDisplayFormatting.FormatIecBytes(PackageSizeBytes)})" : DriverDisplayFormatting.FormatIecBytes(PackageSizeBytes);

    [ObservableProperty] private bool _isCached;
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private DriverQueueItemState _state = DriverQueueItemState.Queued;
    [ObservableProperty] private string? _stagedInfPath;
    [ObservableProperty] private DriverSignatureVerificationResult? _signatureVerification;
    [ObservableProperty] private string _detailMessage = "Waiting in queue";

    public string StateDisplay => State switch
    {
        DriverQueueItemState.Queued => "Queued",
        DriverQueueItemState.Connecting => "Connecting",
        DriverQueueItemState.WaitingForPeers => "Waiting for Peers",
        DriverQueueItemState.Downloading => "Downloading",
        DriverQueueItemState.Paused => "Paused",
        DriverQueueItemState.Verifying => "Verifying",
        DriverQueueItemState.Extracting => "Extracting",
        DriverQueueItemState.BackingUp => "Backing Up",
        DriverQueueItemState.ReadyToInstall => "Ready to Install",
        DriverQueueItemState.Installing => "Installing",
        DriverQueueItemState.VerifyingInstallation => "Verifying Installation",
        DriverQueueItemState.Installed => "Installed",
        DriverQueueItemState.Completed => "Installed",
        DriverQueueItemState.AlreadyCurrent => "Already Current",
        DriverQueueItemState.Skipped => "Skipped",
        DriverQueueItemState.RestartRequired => "Restart Required",
        DriverQueueItemState.Failed => "Failed",
        DriverQueueItemState.Cancelled => "Cancelled",
        _ => State.ToString()
    };

    public bool CanRemove => State is DriverQueueItemState.Queued or DriverQueueItemState.Failed or DriverQueueItemState.Cancelled or DriverQueueItemState.Completed or DriverQueueItemState.Installed or DriverQueueItemState.AlreadyCurrent or DriverQueueItemState.Skipped;
    public bool CanRetry => State is DriverQueueItemState.Failed or DriverQueueItemState.Cancelled;

    partial void OnStateChanged(DriverQueueItemState value)
    {
        OnPropertyChanged(nameof(StateDisplay));
        OnPropertyChanged(nameof(CanRemove));
        OnPropertyChanged(nameof(CanRetry));
    }

    partial void OnIsCachedChanged(bool value) => OnPropertyChanged(nameof(PackageSizeDisplay));

    public DriverDownloadQueueRow(DriverEvaluationResult evaluation, string packageIdentityKey, string driverPackName, long packageSizeBytes, bool isCached)
    {
        Evaluation = evaluation;
        PackageIdentityKey = packageIdentityKey;
        DriverPackName = driverPackName;
        PackageSizeBytes = packageSizeBytes;
        _isCached = isCached;
    }
}
