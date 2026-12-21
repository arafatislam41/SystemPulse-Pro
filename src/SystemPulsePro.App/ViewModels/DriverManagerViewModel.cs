using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemPulsePro.App.Services;
using SystemPulsePro.Core.Drivers;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.App.ViewModels;

public sealed partial class DriverManagerViewModel : ModuleViewModelBase
{
    private readonly IDriverInventoryService _inventoryService;
    private readonly IDriverIndexProvider _indexProvider;
    private readonly DriverMatchingService _matchingService;
    private readonly IDriverDownloadService _downloadService;
    private readonly IDriverBackupService _backupService;
    private readonly IDriverInstallationService _installationService;
    private readonly IDriverRollbackService _rollbackService;
    private readonly IDriverHistoryService _historyService;
    private readonly LocalizationService _localization;
    private readonly IDriverSignatureVerifier _signatureVerifier;

    private List<DriverEvaluationResult> _allResults = [];
    private CancellationTokenSource? _activeOpCts;
    private readonly SemaphoreSlim _operationGate = new(1, 1);

    public override string ModuleKey => "driver-manager";
    public override string Title => _localization.Get("Page.driver-manager.Title");
    public override string Subtitle => _localization.Get("Page.driver-manager.Subtitle");

    public event Action<DriverHealthSummary>? DriverHealthUpdated;
    public event Action<string?>? ActiveDownloadStatusChanged;

    public ObservableCollection<DriverEvaluationResult> FilteredDrivers { get; } = [];
    public ObservableCollection<DriverEvaluationResult> AvailableUpdatesList { get; } = [];
    public ObservableCollection<DriverEvaluationResult> ManualReviewList { get; } = [];
    public ObservableCollection<DriverEvaluationResult> MissingDriversList { get; } = [];
    public ObservableCollection<DriverEvaluationResult> ProblemDriversList { get; } = [];
    public ObservableCollection<DriverDownloadQueueRow> DownloadQueue { get; } = [];
    public ObservableCollection<DriverDownloadQueueRow> ReadyToInstallItems { get; } = [];
    public ObservableCollection<DriverBackupRecord> Backups { get; } = [];
    public ObservableCollection<DriverInstallHistoryRecord> InstallHistory { get; } = [];

    public string[] CategoryFilterOptions { get; } =
    [
        "All Categories",
        "Graphics", "Audio", "Network", "Wi-Fi", "Bluetooth", "Chipset",
        "Storage Controllers", "USB", "Camera", "Keyboard & Mouse",
        "Touchpad", "Printers", "System Devices", "Other Devices"
    ];

    public DriverIndexCheckSchedule[] ScheduleOptions { get; } = Enum.GetValues<DriverIndexCheckSchedule>();

    [ObservableProperty] private int _selectedTabIndex;
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _selectedCategoryFilter = "All Categories";
    [ObservableProperty] private bool _showHiddenDevices;
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private bool _allowPeerToPeerOptIn;
    [ObservableProperty] private DriverIndexCheckSchedule _indexCheckSchedule = DriverIndexCheckSchedule.Never;
    [ObservableProperty] private DriverEvaluationResult? _selectedDriver;
    [ObservableProperty] private DriverBackupRecord? _selectedBackup;
    [ObservableProperty] private DriverHealthSummary _healthSummary = new();
    [ObservableProperty] private DriverIndexMetadata _indexMetadata = new();
    [ObservableProperty] private string _statusNotice = "Ready — click Check for Updates to scan local hardware drivers.";
    [ObservableProperty] private string _cacheSizeDisplay = "0.0 MiB";
    [ObservableProperty] private DriverCacheAuditReport _cacheAudit = new(0, 0, 0, 0, 0, 0, 0, 0, 0, [], []);
    [ObservableProperty] private string _lastScanDisplay = "Not scanned";
    [ObservableProperty] private bool _showFirstRunInitPanel;
    [ObservableProperty] private string _pendingDatabaseSizeDisplay = "Checking size...";
    [ObservableProperty] private string _pendingDatabaseRevisionDisplay = "Snappy Driver Installer";
    [ObservableProperty] private string _indexLastUpdatedDisplay = "Never";

    // Compact Active Download Manager & Queue State Machine
    [ObservableProperty] private double _downloadProgressPercent;
    [ObservableProperty] private string _downloadStatusText = string.Empty;
    [ObservableProperty] private bool _isTransferActive;
    [ObservableProperty] private bool _isTransferPaused;
    [ObservableProperty] private bool _isTransferIndeterminate;
    [ObservableProperty] private DriverQueueItemState _activeOperationState = DriverQueueItemState.Queued;
    [ObservableProperty] private string _activeTransferHeadline = string.Empty;
    [ObservableProperty] private string _activeTransferSizeSummary = string.Empty;
    [ObservableProperty] private string _activeTransferPercentDisplay = "0.0%";
    [ObservableProperty] private string _activeTransferMetaLine = string.Empty;
    [ObservableProperty] private bool _isTransferDetailsExpanded;
    [ObservableProperty] private bool _isQueueExpanded;
    [ObservableProperty] private bool _isTechnicalDetailsExpanded;
    [ObservableProperty] private bool _showReadyToInstallPanel;
    [ObservableProperty] private string _readyToInstallSummary = string.Empty;
    [ObservableProperty] private string? _activeTrayDownloadSummary;

    // Expandable Transfer Technical Details
    [ObservableProperty] private string _transferRevisionDisplay = "N/A";
    [ObservableProperty] private string _transferPackFileDisplay = "N/A";
    [ObservableProperty] private string _transferPeersDisplay = "0 / 0";
    [ObservableProperty] private string _transferUploadSpeedDisplay = "0.0 KiB/s";
    [ObservableProperty] private string _transferUploadedDisplay = "0 B";
    [ObservableProperty] private string _transferPayloadDisplay = "0 B";
    [ObservableProperty] private string _transferBoundaryOverheadDisplay = "0 B";
    [ObservableProperty] private string _transferDurationDisplay = "00:00";
    [ObservableProperty] private string _transferHashFailsDisplay = "0";

    // Optional Table Columns (remembered in session)
    [ObservableProperty] private bool _showManufacturerColumn;
    [ObservableProperty] private bool _showProviderColumn;
    [ObservableProperty] private bool _showInstalledDateColumn;
    [ObservableProperty] private bool _showAvailableDateColumn;
    [ObservableProperty] private bool _showCategoryColumn;
    [ObservableProperty] private bool _showMatchTypeColumn;
    [ObservableProperty] private bool _showSignatureColumn;

    // Intelligent Mutually-Exclusive Button States
    public bool ShowPauseButton => IsTransferActive && !IsTransferPaused && ActiveOperationState is DriverQueueItemState.Downloading or DriverQueueItemState.Connecting or DriverQueueItemState.WaitingForPeers;
    public bool ShowResumeButton => IsTransferActive && IsTransferPaused && ActiveOperationState == DriverQueueItemState.Paused;
    public bool CanCancelTransfer => IsTransferActive && ActiveOperationState != DriverQueueItemState.Installing;
    public bool CanStartBatchOperation => !IsTransferActive && !IsScanning && ActiveOperationState != DriverQueueItemState.Installing;
    public bool HasManualReviewItems => ManualReviewList.Count > 0;
    public bool HasDownloadQueueItems => DownloadQueue.Count > 0;

    public string SelectedHardwareIdsText => SelectedDriver is null ? "N/A" : string.Join(Environment.NewLine, SelectedDriver.Device.HardwareIds);
    public string SelectedCompatibleIdsText => SelectedDriver is null || SelectedDriver.Device.CompatibleIds.Count == 0 ? "None" : string.Join(Environment.NewLine, SelectedDriver.Device.CompatibleIds);
    public string SelectedDownloadSizeText => SelectedDriver?.AvailablePackage is null
        ? "N/A"
        : $"{DriverDisplayFormatting.FormatIecBytes(SelectedDriver.AvailablePackage.FullDriverPackBytes > 0 ? SelectedDriver.AvailablePackage.FullDriverPackBytes : SelectedDriver.AvailablePackage.RequiredDownloadBytes)} ({SelectedDriver.AvailablePackage.DriverPackName})";

    public string DefaultCacheDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemPulsePro", "DriverCache");
    public string DefaultBackupDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemPulsePro", "DriverBackups");

    public DriverManagerViewModel(
        IDriverInventoryService inventoryService,
        IDriverIndexProvider indexProvider,
        DriverMatchingService matchingService,
        IDriverDownloadService downloadService,
        IDriverBackupService backupService,
        IDriverInstallationService installationService,
        IDriverRollbackService rollbackService,
        IDriverHistoryService historyService,
        LocalizationService localization,
        IDriverSignatureVerifier? signatureVerifier = null)
    {
        _inventoryService = inventoryService;
        _indexProvider = indexProvider;
        _matchingService = matchingService;
        _downloadService = downloadService;
        _backupService = backupService;
        _installationService = installationService;
        _rollbackService = rollbackService;
        _historyService = historyService;
        _localization = localization;
        _signatureVerifier = signatureVerifier ?? new SystemPulsePro.Infrastructure.Drivers.DriverSignatureVerifier();
        _localization.LanguageChanged += (_, _) => { OnPropertyChanged(nameof(Title)); OnPropertyChanged(nameof(Subtitle)); };
    }

    partial void OnSelectedDriverChanged(DriverEvaluationResult? value)
    {
        OnPropertyChanged(nameof(SelectedHardwareIdsText));
        OnPropertyChanged(nameof(SelectedCompatibleIdsText));
        OnPropertyChanged(nameof(SelectedDownloadSizeText));
    }

    partial void OnIsTransferActiveChanged(bool value) => NotifyTransferButtonStates();
    partial void OnIsTransferPausedChanged(bool value) => NotifyTransferButtonStates();
    partial void OnActiveOperationStateChanged(DriverQueueItemState value) => NotifyTransferButtonStates();
    partial void OnIsScanningChanged(bool value) => NotifyTransferButtonStates();

    private void NotifyTransferButtonStates()
    {
        OnPropertyChanged(nameof(ShowPauseButton));
        OnPropertyChanged(nameof(ShowResumeButton));
        OnPropertyChanged(nameof(CanCancelTransfer));
        OnPropertyChanged(nameof(CanStartBatchOperation));
        OnPropertyChanged(nameof(HasDownloadQueueItems));
    }

    partial void OnSearchQueryChanged(string value) => ApplyFilters();
    partial void OnSelectedCategoryFilterChanged(string value) => ApplyFilters();
    partial void OnShowHiddenDevicesChanged(bool value) => _ = ScanDriversAsync();

    public void OpenFilteredTab(int tabIndex)
    {
        SelectedTabIndex = Math.Clamp(tabIndex, 0, 6);
    }

    public override async Task OnActivatedAsync()
    {
        RefreshCacheSize();
        await LoadBackupsAndHistoryAsync();
        if (!HealthSummary.HasCompletedScan && !IsScanning)
            await ScanDriversAsync();
    }

    // Selection Commands — strictly excluding Manual Review / High-Risk / Incompatible from bulk selection
    [RelayCommand]
    private void SelectRecommended()
    {
        foreach (var item in AvailableUpdatesList)
            item.IsSelectedForInstall = item.Status == DriverStatus.RecommendedUpdate && item.IsEligibleForBulkSelect;
        foreach (var item in ManualReviewList)
            item.IsSelectedForInstall = false;
        RefreshListSelections();
    }

    [RelayCommand]
    private void SelectEligibleUpdates()
    {
        foreach (var item in AvailableUpdatesList)
            item.IsSelectedForInstall = item.IsEligibleForBulkSelect;
        foreach (var item in ManualReviewList)
            item.IsSelectedForInstall = false;
        RefreshListSelections();
    }

    [RelayCommand]
    private void SelectNone()
    {
        foreach (var item in _allResults)
            item.IsSelectedForInstall = false;
        RefreshListSelections();
    }

    private void RefreshListSelections()
    {
        // Trigger UI refresh on ObservableCollections without clearing scroll state
        int selectedCount = GetAllSelectedDrivers().Count;
        StatusNotice = selectedCount == 0
            ? "Selection cleared."
            : $"{selectedCount} driver(s) selected.";
    }

    public IReadOnlyList<DriverEvaluationResult> GetAllSelectedDrivers()
        => _allResults.Where(r => r.IsSelectedForInstall && r.AvailablePackage is not null).ToList();

    public DriverBatchTransferPlan BuildBatchPlanForSelection(IReadOnlyList<DriverEvaluationResult> selected)
    {
        string rev = IndexMetadata.IndexVersion;
        string packsDir = _indexProvider is SystemPulsePro.Infrastructure.Drivers.SdiDriverIndexProvider sdi
            ? sdi.DriverPacksDirectory
            : Path.Combine(DefaultCacheDirectory, "drivers");
        return DriverPackDeduplicator.BuildBatchPlan(selected, rev, packsDir);
    }

    [RelayCommand]
    private void OpenTechnicalDetails(DriverEvaluationResult? item)
    {
        if (item is not null)
            SelectedDriver = item;
        IsTechnicalDetailsExpanded = true;
    }

    [RelayCommand]
    private void ToggleTransferDetails() => IsTransferDetailsExpanded = !IsTransferDetailsExpanded;

    [RelayCommand]
    private void ToggleQueueExpanded() => IsQueueExpanded = !IsQueueExpanded;

    [RelayCommand]
    public async Task ScanDriversAsync()
    {
        if (IsScanning) return;
        IsScanning = true;
        try
        {
            StatusNotice = "Stage 1/5: Reading devices...";
            var devices = await _inventoryService.EnumerateDevicesAsync(ShowHiddenDevices);
            await _historyService.RecordDeviceVersionsAsync(devices, "LocalScan");
            await _historyService.ReconcilePendingRestartsAsync(devices);

            StatusNotice = "Stage 2/5: Checking driver database...";
            var meta = await _indexProvider.GetMetadataAsync();
            IndexMetadata = meta;
            IndexLastUpdatedDisplay = meta.LastUpdatedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "Never";

            IReadOnlyList<DriverIndexEntry> entries = [];
            if (meta.IsAvailable)
            {
                if (_indexProvider is SystemPulsePro.Infrastructure.Drivers.SdiDriverIndexProvider sdiFast)
                {
                    var localHwids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var d in devices)
                    {
                        foreach (var h in d.HardwareIds) if (!string.IsNullOrWhiteSpace(h)) localHwids.Add(h.Trim().ToUpperInvariant());
                        foreach (var c in d.CompatibleIds) if (!string.IsNullOrWhiteSpace(c)) localHwids.Add(c.Trim().ToUpperInvariant());
                    }
                    entries = await sdiFast.LoadEntriesForHwidsAsync(localHwids);
                }
                else
                {
                    entries = await _indexProvider.LoadEntriesAsync();
                }
            }

            if (!meta.IsAvailable)
            {
                ShowFirstRunInitPanel = true;
                if (_indexProvider is SystemPulsePro.Infrastructure.Drivers.SdiDriverIndexProvider sdiProvider)
                {
                    var (catalog, _) = await sdiProvider.FetchOfficialCatalogMetadataAsync();
                    if (catalog is not null)
                    {
                        PendingDatabaseSizeDisplay = $"{DriverDisplayFormatting.FormatIecBytes(catalog.TotalIndexBytes)} ({catalog.IndexFileCount} index files)";
                        PendingDatabaseRevisionDisplay = $"Snappy Driver Installer ({catalog.RevisionLabel})";
                    }
                    else
                    {
                        PendingDatabaseSizeDisplay = "Unavailable offline (import local SDI index files)";
                    }
                }
            }
            else
            {
                ShowFirstRunInitPanel = false;
            }

            StatusNotice = "Stage 3/5: Matching drivers...";
            var ignored = await _historyService.GetIgnoredKeysAsync();
            var versionHist = new Dictionary<string, IReadOnlyList<DriverVersionHistoryRecord>>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in devices)
            {
                var h = await _historyService.GetVersionHistoryAsync(d.DeviceInstanceId);
                if (h.Count > 0) versionHist[d.DeviceInstanceId] = h;
            }

            StatusNotice = "Stage 4/5: Checking compatibility...";
            int osMajor = Environment.OSVersion.Version.Major;
            int osBuild = Environment.OSVersion.Version.Build;
            string osArch = RuntimeInformation.OSArchitecture switch
            {
                Architecture.Arm64 => "arm64",
                Architecture.X86 => "x86",
                _ => "x64"
            };

            var (results, summary) = _matchingService.EvaluateInventory(
                devices, entries, versionHist, ignored,
                isIndexAvailable: meta.IsAvailable,
                isScanIncomplete: false,
                osMajorVersion: osMajor,
                osBuildNumber: osBuild,
                osArchitecture: osArch);

            StatusNotice = "Stage 5/5: Preparing results...";
            _allResults = results.ToList();
            HealthSummary = summary;
            LastScanDisplay = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            StatusNotice = summary.StatusHeadline;
            ApplyFilters();
            DriverHealthUpdated?.Invoke(summary);

            // Non-blocking 24-hour background check for newer verified SDI database (never blocks UI, never starts P2P)
            if (meta.IsAvailable && _indexProvider is SystemPulsePro.Infrastructure.Drivers.SdiDriverIndexProvider sdiBg)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var (checkedNow, updateAvail, remote, _) = await sdiBg.CheckForDailyIndexUpdateAsync();
                        if (checkedNow && updateAvail && remote is not null)
                        {
                            System.Windows.Application.Current?.Dispatcher?.BeginInvoke(() =>
                            {
                                StatusNotice = $"{HealthSummary.StatusHeadline} · Newer SDI index available ({remote.RevisionLabel}). Click Refresh Index to update.";
                            });
                        }
                    }
                    catch { }
                });
            }
        }
        catch (Exception ex)
        {
            HealthSummary = new DriverHealthSummary
            {
                HasCompletedScan = false,
                IsScanIncompleteOrFailed = true,
                StatusHeadline = $"Scan failed: {ex.Message}"
            };
            StatusNotice = $"Driver scan failed: {ex.Message}";
            DriverHealthUpdated?.Invoke(HealthSummary);
        }
        finally
        {
            IsScanning = false;
        }
    }

    [RelayCommand]
    private async Task ApproveAndDownloadIndexAsync()
    {
        AllowPeerToPeerOptIn = true;
        ShowFirstRunInitPanel = false;
        await RefreshIndexAsync();
    }

    [RelayCommand]
    private void DismissFirstRunInit()
    {
        ShowFirstRunInitPanel = false;
        StatusNotice = "Index download cancelled. Local read-only driver inventory remains available.";
    }

    [RelayCommand]
    private async Task RefreshIndexAsync()
    {
        if (!await _operationGate.WaitAsync(0)) return;
        _activeOpCts?.Cancel();
        _activeOpCts?.Dispose();
        _activeOpCts = new CancellationTokenSource();
        IsTransferActive = true;
        IsTransferPaused = false;
        ActiveOperationState = DriverQueueItemState.Connecting;
        ActiveTransferHeadline = "Checking SDI Driver Database";
        ActiveTransferMetaLine = "Checking official SDI catalog...";
        IsTransferIndeterminate = true;

        try
        {
            StatusNotice = "Checking for SDI driver database updates...";
            var prog = new Progress<DriverDownloadProgress>(p =>
            {
                IsTransferIndeterminate = p.TotalBytes <= 0;
                DownloadProgressPercent = p.TotalBytes > 0 ? Math.Clamp(p.BytesReceived * 100.0 / p.TotalBytes, 0, 100) : 0;
                ActiveTransferPercentDisplay = $"{DownloadProgressPercent:F1}%";
                ActiveTransferSizeSummary = p.TotalBytes > 0
                    ? $"{DriverDisplayFormatting.FormatIecBytes(p.BytesReceived)} / {DriverDisplayFormatting.FormatIecBytes(p.TotalBytes)}"
                    : DriverDisplayFormatting.FormatIecBytes(p.BytesReceived);
                ActiveTransferMetaLine = $"{DriverDisplayFormatting.FormatIecSpeed((long)p.BytesPerSecond)} · {DriverDisplayFormatting.FormatEta(p.EstimatedRemaining)}";
                DownloadStatusText = p.StatusText;
                ActiveOperationState = DriverQueueItemState.Downloading;
                UpdateTrayDownloadStatus($"Downloading SDI Index: {DownloadProgressPercent:F0}% ({DriverDisplayFormatting.FormatIecSpeed((long)p.BytesPerSecond)})");
            });
            IndexMetadata = await _indexProvider.RefreshIndexAsync(AllowPeerToPeerOptIn, prog, _activeOpCts.Token);
            IndexLastUpdatedDisplay = IndexMetadata.LastUpdatedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "Never";
            StatusNotice = IndexMetadata.StatusMessage;
            RefreshCacheSize();
            await ScanDriversAsync();
        }
        finally
        {
            IsTransferActive = false;
            IsTransferPaused = false;
            IsTransferIndeterminate = false;
            ActiveOperationState = DriverQueueItemState.Completed;
            UpdateTrayDownloadStatus(null);
            _operationGate.Release();
        }
    }

    public async Task ImportLocalDriverPacksAsync(string folderPath)
    {
        StatusNotice = "Importing compatible SDI index files and driverpacks...";
        IndexMetadata = await _indexProvider.ImportLocalDriverPacksAsync(folderPath);
        StatusNotice = IndexMetadata.StatusMessage;
        RefreshCacheSize();
        await ScanDriversAsync();
    }

    public void ExecuteCleanTemporaryFiles()
    {
        if (IsTransferActive) { StatusNotice = "Cannot clean temporary files while a transfer is active."; return; }
        var (cnt, bytes) = DriverCacheManager.CleanTemporaryFiles(DefaultCacheDirectory, IsTransferActive);
        RefreshCacheSize();
        StatusNotice = $"Cleaned {cnt} temporary file(s) ({DriverDisplayFormatting.FormatIecBytes(bytes)} reclaimed; driver backups preserved).";
    }

    public void ExecuteRemoveVerifiedDuplicates()
    {
        if (IsTransferActive) { StatusNotice = "Cannot remove duplicates while a transfer is active."; return; }
        byte[]? torrentBytes = _indexProvider is SystemPulsePro.Infrastructure.Drivers.SdiDriverIndexProvider sdi ? sdi.LoadCachedOrBundledTorrentBytes() : null;
        var (cnt, bytes) = DriverCacheManager.RemoveVerifiedDuplicates(DefaultCacheDirectory, IsTransferActive, torrentBytes);
        RefreshCacheSize();
        StatusNotice = $"Removed {cnt} verified duplicate archive(s) ({DriverDisplayFormatting.FormatIecBytes(bytes)} reclaimed; driver backups preserved).";
    }

    public void ExecuteClearAllDownloadCache()
    {
        if (IsTransferActive) { StatusNotice = "Cannot clear download cache while a transfer is active."; return; }
        var (cnt, bytes) = DriverCacheManager.ClearDownloadCache(DefaultCacheDirectory, IsTransferActive);
        RefreshCacheSize();
        StatusNotice = $"Cleared {cnt} cached download file(s) ({DriverDisplayFormatting.FormatIecBytes(bytes)} reclaimed; driver backups and indexes preserved).";
    }

    [RelayCommand]
    private void ClearDownloadedCache() => ExecuteCleanTemporaryFiles();

    [RelayCommand]
    private async Task BackupSelectedDriverAsync()
    {
        if (SelectedDriver is null)
        {
            StatusNotice = "Select an installed third-party driver first.";
            return;
        }
        StatusNotice = $"Backing up {SelectedDriver.Device.DeviceName}...";
        var (ok, rec, msg) = await _backupService.BackupDriverAsync(SelectedDriver.Device, DefaultBackupDirectory);
        if (ok && rec is not null)
        {
            await _historyService.SaveBackupRecordAsync(rec);
            await LoadBackupsAndHistoryAsync();
        }
        StatusNotice = msg;
    }

    [RelayCommand]
    private async Task IgnoreSelectedVersionAsync()
    {
        if (SelectedDriver?.AvailablePackage is null)
        {
            StatusNotice = "No available update version selected to ignore.";
            return;
        }
        await _historyService.IgnoreVersionAsync(SelectedDriver.Device.DeviceInstanceId, SelectedDriver.AvailablePackage.Version);
        StatusNotice = $"Ignored version {SelectedDriver.AvailablePackage.Version} for {SelectedDriver.Device.DeviceName}.";
        await ScanDriversAsync();
    }

    [RelayCommand]
    private async Task DeleteSelectedBackupAsync()
    {
        if (SelectedBackup is null) return;
        var target = SelectedBackup;
        await _backupService.DeleteBackupAsync(target);
        await _historyService.DeleteBackupRecordAsync(target.BackupId);
        await LoadBackupsAndHistoryAsync();
        StatusNotice = $"Deleted backup {target.BackupId}.";
    }

    [RelayCommand]
    private async Task RestoreSelectedBackupAsync()
    {
        if (SelectedBackup is null) return;
        var rec = await _rollbackService.RestoreBackupAsync(SelectedBackup, userExplicitlyConfirmed: true);
        StatusNotice = $"Restore ({rec.Outcome}): {rec.Details}";
        await LoadBackupsAndHistoryAsync();
    }

    [RelayCommand]
    private async Task PauseTransferAsync()
    {
        if (!ShowPauseButton) return;
        if (_indexProvider is SystemPulsePro.Infrastructure.Drivers.SdiDriverIndexProvider sdi)
            await sdi.PauseActiveTransferAsync();
        IsTransferPaused = true;
        ActiveOperationState = DriverQueueItemState.Paused;
        foreach (var q in DownloadQueue.Where(x => x.State is DriverQueueItemState.Downloading or DriverQueueItemState.Connecting))
            q.State = DriverQueueItemState.Paused;
        ActiveTransferMetaLine = "Paused · Click Resume to continue";
        UpdateTrayDownloadStatus($"Driver download paused ({ActiveTransferPercentDisplay})");
    }

    [RelayCommand]
    private async Task ResumeTransferAsync()
    {
        if (!ShowResumeButton) return;
        if (_indexProvider is SystemPulsePro.Infrastructure.Drivers.SdiDriverIndexProvider sdi)
            await sdi.ResumeActiveTransferAsync();
        IsTransferPaused = false;
        ActiveOperationState = DriverQueueItemState.Downloading;
        foreach (var q in DownloadQueue.Where(x => x.State == DriverQueueItemState.Paused))
            q.State = DriverQueueItemState.Downloading;
        ActiveTransferMetaLine = "Resuming transfer...";
    }

    [RelayCommand]
    private void CancelActiveOperation()
    {
        if (!CanCancelTransfer) return;
        _activeOpCts?.Cancel();
        ActiveTransferMetaLine = "Cancelling transfer and closing P2P session...";
        DownloadStatusText = "Cancelling...";
    }

    [RelayCommand]
    private void RemoveQueuedItem(DriverDownloadQueueRow? row)
    {
        if (row is null || !row.CanRemove) return;
        DownloadQueue.Remove(row);
        ReadyToInstallItems.Remove(row);
        ShowReadyToInstallPanel = ReadyToInstallItems.Count > 0 && !IsTransferActive;
        NotifyTransferButtonStates();
    }

    [RelayCommand]
    private void ClearCompletedQueue()
    {
        var toRemove = DownloadQueue.Where(q => q.State is DriverQueueItemState.Completed or DriverQueueItemState.Cancelled or DriverQueueItemState.Failed).ToList();
        foreach (var r in toRemove) DownloadQueue.Remove(r);
        NotifyTransferButtonStates();
    }

    [RelayCommand]
    private void CancelAllQueue()
    {
        CancelActiveOperation();
        foreach (var q in DownloadQueue.Where(x => x.State == DriverQueueItemState.Queued))
            q.State = DriverQueueItemState.Cancelled;
    }

    [RelayCommand]
    private void InstallLater()
    {
        ShowReadyToInstallPanel = false;
        StatusNotice = $"{ReadyToInstallItems.Count} verified driver package(s) staged and ready to install later.";
    }

    [RelayCommand]
    private void CancelReadyToInstall()
    {
        ReadyToInstallItems.Clear();
        ShowReadyToInstallPanel = false;
        StatusNotice = "Installation cancelled. Downloaded packages remain cached.";
    }

    /// <summary>
    /// Deduplicated batch download + extraction + verification pipeline.
    /// - When prepareForInstall == false ("Download Selected"): downloads & verifies ONLY; NEVER triggers installation.
    /// - When prepareForInstall == true ("Download & Install"): downloads & verifies, then displays Ready to Install
    ///   panel requiring explicit user approval via InstallVerifiedDriversAsync (NEVER auto-installs at 100%).
    /// </summary>
    public async Task StartBatchDownloadAsync(
        IReadOnlyList<DriverEvaluationResult> selectedDrivers,
        bool prepareForInstall,
        bool userExplicitlyConsentedP2p)
    {
        if (selectedDrivers.Count == 0)
        {
            StatusNotice = "Select at least one driver first.";
            return;
        }
        if (!await _operationGate.WaitAsync(0))
        {
            StatusNotice = "Another driver transfer or installation is already in progress.";
            return;
        }

        var plan = BuildBatchPlanForSelection(selectedDrivers);
        if (!plan.HasSufficientDiskSpace)
        {
            _operationGate.Release();
            StatusNotice = $"Insufficient disk space: {DriverDisplayFormatting.FormatIecBytes(plan.EstimatedRequiredTempDiskBytes)} required, {DriverDisplayFormatting.FormatIecBytes(plan.AvailableDiskBytes)} available.";
            return;
        }

        _activeOpCts?.Dispose();
        _activeOpCts = new CancellationTokenSource();
        IsTransferActive = true;
        IsTransferPaused = false;
        ShowReadyToInstallPanel = false;
        ReadyToInstallItems.Clear();
        DownloadQueue.Clear();

        foreach (var packGroup in plan.UniquePackages)
        {
            foreach (var drv in packGroup.Drivers)
            {
                DownloadQueue.Add(new DriverDownloadQueueRow(
                    drv, packGroup.PackageIdentityKey, packGroup.DriverPackName,
                    packGroup.ExpectedSizeBytes, packGroup.IsAlreadyCached));
            }
        }
        PersistDownloadQueueSnapshot();
        NotifyTransferButtonStates();

        var batchSw = Stopwatch.StartNew();
        int packIdx = 0;
        int verifiedReadyCount = 0;

        try
        {
            foreach (var packGroup in plan.UniquePackages)
            {
                _activeOpCts.Token.ThrowIfCancellationRequested();
                packIdx++;
                var packRows = DownloadQueue.Where(r => r.PackageIdentityKey == packGroup.PackageIdentityKey).ToList();
                string primaryDevice = packRows.Count == 1 ? packRows[0].DeviceName : $"{packRows[0].DeviceName} (+{packRows.Count - 1} more)";

                TransferRevisionDisplay = packGroup.CatalogRevision;
                TransferPackFileDisplay = packGroup.DriverPackName;
                TransferPayloadDisplay = DriverDisplayFormatting.FormatIecBytes(packGroup.ExpectedSizeBytes);
                ActiveTransferHeadline = packGroup.IsAlreadyCached
                    ? $"Verifying cached package for {primaryDevice}"
                    : $"Downloading {primaryDevice}";
                ActiveOperationState = packGroup.IsAlreadyCached ? DriverQueueItemState.Extracting : DriverQueueItemState.Connecting;

                foreach (var row in packRows)
                    row.State = ActiveOperationState;

                // Single-pass shared DriverPack extraction when multiple selected drivers share an already-cached .7z pack
                Dictionary<string, SystemPulsePro.Infrastructure.Drivers.SevenZipExtractionResult>? sharedExtractions = null;
                if (packGroup.IsAlreadyCached && !string.IsNullOrWhiteSpace(packGroup.CachedFilePath) &&
                    packRows.Count > 1 && _indexProvider is SystemPulsePro.Infrastructure.Drivers.SdiDriverIndexProvider sdiShared)
                {
                    var multiTargets = packRows
                        .Select(r => new SystemPulsePro.Infrastructure.Drivers.SevenZipMultiInfTarget(
                            r.QueueId,
                            r.Evaluation.AvailablePackage!.InfRelativePath,
                            Path.Combine(DefaultCacheDirectory, "staging", r.QueueId)))
                        .ToList();
                    var sharedProg = new Progress<SystemPulsePro.Infrastructure.Drivers.SevenZipExtractionProgress>(p =>
                    {
                        IsTransferIndeterminate = false;
                        DownloadProgressPercent = p.Percent;
                        ActiveTransferPercentDisplay = $"{p.Percent:F1}%";
                        ActiveTransferMetaLine = $"{p.StatusMessage} · {DriverDisplayFormatting.FormatEta(p.EstimatedRemaining)} · Shared Package {packIdx} of {plan.UniquePackageCount}";
                        foreach (var pr in packRows)
                        {
                            pr.ProgressPercent = p.Percent;
                            pr.State = DriverQueueItemState.Extracting;
                        }
                    });
                    sharedExtractions = await sdiShared.ExtractSharedPackPackagesAsync(
                        packGroup.CachedFilePath, multiTargets, sharedProg, _activeOpCts.Token);
                }

                foreach (var row in packRows)
                {
                    _activeOpCts.Token.ThrowIfCancellationRequested();
                    var pkg = row.Evaluation.AvailablePackage!;
                    string stageDir = Path.Combine(DefaultCacheDirectory, "staging", $"{row.QueueId}");
                    string? stagedInfPath = null;
                    string dlMsg;

                    if (sharedExtractions is not null && sharedExtractions.TryGetValue(row.QueueId, out var sharedRes))
                    {
                        stagedInfPath = sharedRes.Succeeded ? sharedRes.StagedInfPath : null;
                        dlMsg = sharedRes.Summary;
                    }
                    else if (pkg.RequiresPeerToPeerTransfer &&
                        _indexProvider is SystemPulsePro.Infrastructure.Drivers.SdiDriverIndexProvider sdiProv)
                    {
                        var tProg = new Progress<SdiTorrentTransferProgress>(p =>
                        {
                            IsTransferIndeterminate = p.TotalSelectedBytes <= 0;
                            DownloadProgressPercent = p.PercentComplete;
                            ActiveTransferPercentDisplay = $"{p.PercentComplete:F1}%";
                            ActiveTransferSizeSummary = p.TotalSelectedBytes > 0
                                ? $"{DriverDisplayFormatting.FormatIecBytes(p.BytesDownloaded)} / {DriverDisplayFormatting.FormatIecBytes(p.TotalSelectedBytes)}"
                                : DriverDisplayFormatting.FormatIecBytes(p.BytesDownloaded);
                            ActiveTransferMetaLine = $"{DriverDisplayFormatting.FormatIecSpeed(p.DownloadSpeedBytesPerSecond)} · {DriverDisplayFormatting.FormatEta(p.EstimatedRemaining)} · Package {packIdx} of {plan.UniquePackageCount}";
                            TransferPeersDisplay = $"{p.ConnectedPeers} connected / {p.AvailablePeers} discovered";
                            TransferUploadSpeedDisplay = DriverDisplayFormatting.FormatIecSpeed(p.UploadSpeedBytesPerSecond);
                            TransferDurationDisplay = batchSw.Elapsed.ToString(@"mm\:ss");
                            TransferHashFailsDisplay = p.HashFailCount.ToString();

                            var mappedState = p.State switch
                            {
                                SdiTorrentTransferState.Paused => DriverQueueItemState.Paused,
                                SdiTorrentTransferState.Verifying => DriverQueueItemState.Verifying,
                                SdiTorrentTransferState.Downloading => p.ConnectedPeers == 0 && p.BytesDownloaded == 0 ? DriverQueueItemState.WaitingForPeers : DriverQueueItemState.Downloading,
                                _ => DriverQueueItemState.Connecting
                            };
                            ActiveOperationState = mappedState;
                            foreach (var pr in packRows)
                            {
                                pr.ProgressPercent = p.PercentComplete;
                                pr.State = mappedState;
                            }
                            UpdateTrayDownloadStatus($"Downloading {primaryDevice}: {p.PercentComplete:F0}% ({DriverDisplayFormatting.FormatIecSpeed(p.DownloadSpeedBytesPerSecond)})");
                        });

                        var (ok, infPath, msg) = await sdiProv.DownloadAndExtractDriverPackAsync(
                            pkg,
                            userExplicitlyConsentedP2p: AllowPeerToPeerOptIn || userExplicitlyConsentedP2p,
                            stageDir,
                            tProg,
                            _activeOpCts.Token);
                        stagedInfPath = ok ? infPath : null;
                        dlMsg = msg;
                    }
                    else
                    {
                        var hProg = new Progress<DriverDownloadProgress>(p =>
                        {
                            IsTransferIndeterminate = p.TotalBytes <= 0;
                            double pct = p.TotalBytes > 0 ? Math.Clamp(p.BytesReceived * 100.0 / p.TotalBytes, 0, 100) : 0;
                            DownloadProgressPercent = pct;
                            ActiveTransferPercentDisplay = $"{pct:F1}%";
                            ActiveTransferSizeSummary = p.TotalBytes > 0
                                ? $"{DriverDisplayFormatting.FormatIecBytes(p.BytesReceived)} / {DriverDisplayFormatting.FormatIecBytes(p.TotalBytes)}"
                                : DriverDisplayFormatting.FormatIecBytes(p.BytesReceived);
                            ActiveTransferMetaLine = $"{DriverDisplayFormatting.FormatIecSpeed((long)p.BytesPerSecond)} · {DriverDisplayFormatting.FormatEta(p.EstimatedRemaining)} · Package {packIdx} of {plan.UniquePackageCount}";
                            ActiveOperationState = DriverQueueItemState.Downloading;
                            row.ProgressPercent = pct;
                            row.State = DriverQueueItemState.Downloading;
                        });

                        string downloadDir = Path.Combine(DefaultCacheDirectory, "downloads");
                        var (ok, path, msg) = await _downloadService.DownloadOrStagePackageAsync(
                            pkg, downloadDir, userExplicitlyConsentedP2p, AllowPeerToPeerOptIn, hProg, _activeOpCts.Token);
                        stagedInfPath = ok ? path : null;
                        dlMsg = msg;
                    }

                    if (string.IsNullOrWhiteSpace(stagedInfPath))
                    {
                        row.State = DriverQueueItemState.Failed;
                        row.DetailMessage = dlMsg;
                        continue;
                    }

                    // Genuine post-download Windows Authenticode + Catalog + [SourceDisksFiles] verification
                    ActiveOperationState = DriverQueueItemState.Verifying;
                    row.State = DriverQueueItemState.Verifying;
                    string stagedDir = Path.GetDirectoryName(stagedInfPath)!;
                    string infName = Path.GetFileName(stagedInfPath);
                    var sig = _signatureVerifier.VerifyStagedPackage(stagedDir, infName);
                    row.SignatureVerification = sig;
                    row.Evaluation.DownloadedPackageVerification = sig;
                    row.StagedInfPath = stagedInfPath;
                    row.ProgressPercent = 100;

                    if (!sig.IsValid)
                    {
                        row.State = DriverQueueItemState.Failed;
                        row.DetailMessage = $"Blocked — Signature verification failed: {sig.Summary}";
                        continue;
                    }

                    if (prepareForInstall)
                    {
                        row.State = DriverQueueItemState.ReadyToInstall;
                        row.DetailMessage = $"Verified ({sig.SignerName}) — ready for installation";
                        ReadyToInstallItems.Add(row);
                        verifiedReadyCount++;
                    }
                    else
                    {
                        row.State = DriverQueueItemState.Completed;
                        row.DetailMessage = $"Downloaded & verified ({sig.SignerName}) — not installed";
                        verifiedReadyCount++;
                    }
                }
            }

            if (prepareForInstall && verifiedReadyCount > 0)
            {
                ReadyToInstallSummary = $"{verifiedReadyCount} driver package(s) downloaded and signature-verified. Review and click Install Verified Drivers to proceed.";
                ShowReadyToInstallPanel = true;
                StatusNotice = ReadyToInstallSummary;
            }
            else if (!prepareForInstall)
            {
                StatusNotice = $"Download complete: {verifiedReadyCount} package(s) verified and staged. No drivers were installed.";
            }
            else
            {
                StatusNotice = "Transfer finished, but no packages passed signature verification.";
            }
        }
        catch (OperationCanceledException)
        {
            foreach (var q in DownloadQueue.Where(x => x.State is DriverQueueItemState.Queued or DriverQueueItemState.Connecting or DriverQueueItemState.Downloading or DriverQueueItemState.Paused))
                q.State = DriverQueueItemState.Cancelled;
            StatusNotice = "Driver download cancelled. P2P session closed.";
        }
        finally
        {
            IsTransferActive = false;
            IsTransferPaused = false;
            IsTransferIndeterminate = false;
            ActiveOperationState = DriverQueueItemState.Completed;
            UpdateTrayDownloadStatus(null);
            PersistDownloadQueueSnapshot();
            RefreshCacheSize();
            _operationGate.Release();
        }
    }

    private string QueueStateFilePath => Path.Combine(DefaultCacheDirectory, "driver_queue_state.json");

    private void PersistDownloadQueueSnapshot()
    {
        try
        {
            var items = DownloadQueue.Select(r => new PersistedDriverQueueItem(
                r.PackageIdentityKey,
                r.DriverPackName,
                r.DeviceName,
                r.Evaluation.Device.DeviceInstanceId,
                r.Evaluation.AvailablePackage?.InfRelativePath ?? string.Empty,
                r.Evaluation.AvailablePackage?.Version ?? string.Empty,
                r.PackageSizeBytes,
                (long)Math.Round(r.PackageSizeBytes * Math.Clamp(r.ProgressPercent, 0, 100) / 100.0),
                r.State,
                r.DetailMessage,
                DateTime.UtcNow));
            DriverDownloadQueuePersistence.SaveQueueAtomic(QueueStateFilePath, items);
        }
        catch { }
    }

    [RelayCommand]
    public async Task InstallVerifiedDriversAsync(bool highRiskConfirmed = false)
    {
        if (ReadyToInstallItems.Count == 0) return;
        if (!await _operationGate.WaitAsync(0))
        {
            StatusNotice = "An installation is already in progress.";
            return;
        }

        ShowReadyToInstallPanel = false;
        IsTransferActive = true;
        ActiveOperationState = DriverQueueItemState.Installing;
        var items = ReadyToInstallItems.ToList();
        int succeeded = 0, restartReq = 0, failed = 0;

        try
        {
            foreach (var row in items)
            {
                if (string.IsNullOrWhiteSpace(row.StagedInfPath)) continue;
                ActiveTransferHeadline = $"Installing {row.DeviceName}";
                ActiveTransferMetaLine = "Backing up current driver and invoking Windows pnputil...";
                row.State = DriverQueueItemState.BackingUp;
                row.State = DriverQueueItemState.Installing;

                var result = await _installationService.InstallDriverAsync(
                    new DriverInstallRequest(
                        row.Evaluation,
                        Path.GetDirectoryName(row.StagedInfPath)!,
                        CreateBackup: true,
                        CreateRestorePoint: true,
                        UserExplicitlyConfirmed: true,
                        HighRiskExplicitlyConfirmed: highRiskConfirmed || !row.Evaluation.IsHighRisk),
                    CancellationToken.None);

                row.State = DriverQueueItemState.VerifyingInstallation;
                if (result.Outcome == DriverInstallOutcomeState.RestartPending)
                {
                    row.State = DriverQueueItemState.RestartRequired;
                    restartReq++;
                }
                else if (result.Outcome == DriverInstallOutcomeState.AlreadyCurrent)
                {
                    row.State = DriverQueueItemState.AlreadyCurrent;
                }
                else if (result.Outcome is DriverInstallOutcomeState.Skipped
                    or DriverInstallOutcomeState.BetterDriverAlreadyInstalled
                    or DriverInstallOutcomeState.NoMatchingDevice)
                {
                    row.State = DriverQueueItemState.Skipped;
                }
                else if (result.Outcome is DriverInstallOutcomeState.Active or DriverInstallOutcomeState.Staged)
                {
                    row.State = DriverQueueItemState.Installed;
                    succeeded++;
                }
                else
                {
                    row.State = DriverQueueItemState.Failed;
                    failed++;
                }
                row.DetailMessage = $"[{result.Outcome}] {result.Details}";
            }

            ReadyToInstallItems.Clear();
            StatusNotice = $"Installation complete: {succeeded} updated, {restartReq} restart required, {failed} failed.";
            await LoadBackupsAndHistoryAsync();
            await ScanDriversAsync();
        }
        finally
        {
            IsTransferActive = false;
            ActiveOperationState = DriverQueueItemState.Completed;
            _operationGate.Release();
        }
    }

    public Task ExecuteInstallForDriverAsync(DriverEvaluationResult item, bool createBackup, bool userConfirmed, bool highRiskConfirmed)
        => StartBatchDownloadAsync([item], prepareForInstall: true, userExplicitlyConsentedP2p: userConfirmed);

    private void UpdateTrayDownloadStatus(string? text)
    {
        ActiveTrayDownloadSummary = text;
        ActiveDownloadStatusChanged?.Invoke(text);
    }

    private void ApplyFilters()
    {
        IEnumerable<DriverEvaluationResult> q = _allResults;

        if (!string.IsNullOrWhiteSpace(SelectedCategoryFilter) && SelectedCategoryFilter != "All Categories")
            q = q.Where(r => CategoryDisplay(r.Device.Category).Equals(SelectedCategoryFilter, StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            string s = SearchQuery.Trim();
            q = q.Where(r =>
                r.Device.DeviceName.Contains(s, StringComparison.OrdinalIgnoreCase)
                || r.Device.Manufacturer.Contains(s, StringComparison.OrdinalIgnoreCase)
                || (r.Device.DriverProvider?.Contains(s, StringComparison.OrdinalIgnoreCase) == true)
                || (r.Device.InfFileName?.Contains(s, StringComparison.OrdinalIgnoreCase) == true));
        }

        var list = q.ToList();
        FilteredDrivers.Clear();
        AvailableUpdatesList.Clear();
        ManualReviewList.Clear();
        MissingDriversList.Clear();
        ProblemDriversList.Clear();

        foreach (var item in list)
        {
            FilteredDrivers.Add(item);
            if (item.Status is DriverStatus.RecommendedUpdate or DriverStatus.UpdateAvailable or DriverStatus.OptionalUpdate or DriverStatus.Downgraded)
                AvailableUpdatesList.Add(item);
            else if (item.Status == DriverStatus.ReviewRequired)
                ManualReviewList.Add(item);
            if (item.Status == DriverStatus.MissingDriver)
                MissingDriversList.Add(item);
            if (item.Status is DriverStatus.DriverProblem or DriverStatus.Incompatible or DriverStatus.RestartRequired or DriverStatus.DisabledDevice)
                ProblemDriversList.Add(item);
        }

        OnPropertyChanged(nameof(HasManualReviewItems));
        if (SelectedDriver is null && FilteredDrivers.Count > 0)
            SelectedDriver = FilteredDrivers[0];
    }

    private async Task LoadBackupsAndHistoryAsync()
    {
        var bkps = await _historyService.GetBackupRecordsAsync();
        Backups.Clear();
        foreach (var b in bkps) Backups.Add(b);

        var hist = await _historyService.GetInstallHistoryAsync(150);
        InstallHistory.Clear();
        foreach (var h in hist) InstallHistory.Add(h);
    }

    private void RefreshCacheSize()
    {
        long bytes = _downloadService.GetCacheSizeBytes(DefaultCacheDirectory);
        CacheSizeDisplay = DriverDisplayFormatting.FormatIecBytes(bytes);
        CacheAudit = DriverCacheManager.InspectCache(DefaultCacheDirectory);
    }

    private static string CategoryDisplay(DriverDeviceCategory cat) => cat switch
    {
        DriverDeviceCategory.WiFi => "Wi-Fi",
        DriverDeviceCategory.StorageControllers => "Storage Controllers",
        DriverDeviceCategory.Usb => "USB",
        DriverDeviceCategory.KeyboardAndMouse => "Keyboard & Mouse",
        DriverDeviceCategory.SystemDevices => "System Devices",
        DriverDeviceCategory.OtherDevices => "Other Devices",
        _ => cat.ToString()
    };
}
