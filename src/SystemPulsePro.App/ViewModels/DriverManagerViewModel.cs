using System.Collections.ObjectModel;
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

    private List<DriverEvaluationResult> _allResults = [];
    private CancellationTokenSource? _activeOpCts;

    public override string ModuleKey => "driver-manager";
    public override string Title => _localization.Get("Page.driver-manager.Title");
    public override string Subtitle => _localization.Get("Page.driver-manager.Subtitle");

    public event Action<DriverHealthSummary>? DriverHealthUpdated;

    public ObservableCollection<DriverEvaluationResult> FilteredDrivers { get; } = [];
    public ObservableCollection<DriverEvaluationResult> AvailableUpdatesList { get; } = [];
    public ObservableCollection<DriverEvaluationResult> MissingDriversList { get; } = [];
    public ObservableCollection<DriverEvaluationResult> ProblemDriversList { get; } = [];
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
    [ObservableProperty] private string _cacheSizeDisplay = "0.0 MB";
    [ObservableProperty] private double _downloadProgressPercent;
    [ObservableProperty] private string _downloadStatusText = string.Empty;
    [ObservableProperty] private bool _isTransferActive;
    [ObservableProperty] private bool _isTransferPaused;
    [ObservableProperty] private string _lastScanDisplay = "Not scanned";
    [ObservableProperty] private bool _showFirstRunInitPanel;
    [ObservableProperty] private string _pendingDatabaseSizeDisplay = "Checking size...";
    [ObservableProperty] private string _pendingDatabaseRevisionDisplay = "Snappy Driver Installer";
    [ObservableProperty] private string _indexLastUpdatedDisplay = "Never";

    public string SelectedHardwareIdsText => SelectedDriver is null ? "N/A" : string.Join(Environment.NewLine, SelectedDriver.Device.HardwareIds);
    public string SelectedCompatibleIdsText => SelectedDriver is null || SelectedDriver.Device.CompatibleIds.Count == 0 ? "None" : string.Join(Environment.NewLine, SelectedDriver.Device.CompatibleIds);
    public string SelectedDownloadSizeText => SelectedDriver?.AvailablePackage is null
        ? "N/A"
        : $"{SelectedDriver.AvailablePackage.RequiredDownloadBytes / (1024.0 * 1024.0):F1} MB (Pack: {SelectedDriver.AvailablePackage.FullDriverPackBytes / (1024.0 * 1024.0):F1} MB)";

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
        LocalizationService localization)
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
        _localization.LanguageChanged += (_, _) => { OnPropertyChanged(nameof(Title)); OnPropertyChanged(nameof(Subtitle)); };
    }

    partial void OnSelectedDriverChanged(DriverEvaluationResult? value)
    {
        OnPropertyChanged(nameof(SelectedHardwareIdsText));
        OnPropertyChanged(nameof(SelectedCompatibleIdsText));
        OnPropertyChanged(nameof(SelectedDownloadSizeText));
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
                        PendingDatabaseSizeDisplay = $"{catalog.TotalIndexBytes / (1024.0 * 1024.0):F2} MB ({catalog.IndexFileCount} index files)";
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
            var ignored = await _historyService.GetIgnoredKeysAsync();

            StatusNotice = "Stage 3/5: Matching drivers...";
            var histMap = new Dictionary<string, IReadOnlyList<DriverVersionHistoryRecord>>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in devices)
            {
                var h = await _historyService.GetVersionHistoryAsync(d.DeviceInstanceId);
                if (h.Count > 0) histMap[d.DeviceInstanceId] = h;
            }

            StatusNotice = "Stage 4/5: Checking compatibility...";
            string arch = RuntimeInformation.OSArchitecture.ToString().Equals("Arm64", StringComparison.OrdinalIgnoreCase) ? "ARM64" : "x64";
            var (results, summary) = _matchingService.EvaluateInventory(
                devices,
                entries,
                histMap,
                ignored,
                isIndexAvailable: meta.IsAvailable,
                isScanIncomplete: false,
                osMajorVersion: Environment.OSVersion.Version.Major,
                osBuildNumber: Environment.OSVersion.Version.Build,
                osArchitecture: arch);

            StatusNotice = "Stage 5/5: Preparing results...";
            _allResults = results.ToList();
            HealthSummary = summary;
            LastScanDisplay = summary.LastSuccessfulScanUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "Not scanned";
            StatusNotice = summary.StatusHeadline;

            ApplyFilters();
            await LoadBackupsAndHistoryAsync();
            RefreshCacheSize();
            DriverHealthUpdated?.Invoke(summary);
        }
        catch (Exception ex)
        {
            HealthSummary = new DriverHealthSummary
            {
                HasCompletedScan = false,
                IsScanIncompleteOrFailed = true,
                StatusHeadline = $"Scan failed: {ex.Message}"
            };
            StatusNotice = HealthSummary.StatusHeadline;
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
        _activeOpCts?.Cancel();
        _activeOpCts?.Dispose();
        _activeOpCts = new CancellationTokenSource();
        IsTransferActive = true;
        IsTransferPaused = false;

        try
        {
            StatusNotice = "Checking for SDI driver database updates...";
            var prog = new Progress<DriverDownloadProgress>(p =>
            {
                DownloadStatusText = p.StatusText;
                DownloadProgressPercent = p.TotalBytes > 0 ? (p.BytesReceived * 100.0 / p.TotalBytes) : 0;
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

    [RelayCommand]
    private void ClearDownloadedCache()
    {
        _downloadService.ClearCache(Path.Combine(DefaultCacheDirectory, "downloads"));
        RefreshCacheSize();
        StatusNotice = "Cleared downloaded driver cache.";
    }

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
        if (_indexProvider is SystemPulsePro.Infrastructure.Drivers.SdiDriverIndexProvider sdi)
        {
            await sdi.PauseActiveTransferAsync();
            IsTransferPaused = true;
            DownloadStatusText = "Transfer paused.";
        }
    }

    [RelayCommand]
    private async Task ResumeTransferAsync()
    {
        if (_indexProvider is SystemPulsePro.Infrastructure.Drivers.SdiDriverIndexProvider sdi)
        {
            await sdi.ResumeActiveTransferAsync();
            IsTransferPaused = false;
            DownloadStatusText = "Resuming transfer...";
        }
    }

    [RelayCommand]
    private void CancelActiveOperation()
    {
        _activeOpCts?.Cancel();
        DownloadStatusText = "Cancelling...";
    }

    public async Task ExecuteInstallForDriverAsync(DriverEvaluationResult item, bool createBackup, bool userConfirmed, bool highRiskConfirmed)
    {
        if (item.AvailablePackage is null)
        {
            StatusNotice = "No compatible driver package available for this device.";
            return;
        }
        _activeOpCts?.Dispose();
        _activeOpCts = new CancellationTokenSource();
        IsTransferActive = true;
        IsTransferPaused = false;

        try
        {
            string? stagedInfPath = null;
            string dlMsg;

            if (item.AvailablePackage.RequiresPeerToPeerTransfer &&
                _indexProvider is SystemPulsePro.Infrastructure.Drivers.SdiDriverIndexProvider sdiProv)
            {
                string stageDir = Path.Combine(DefaultCacheDirectory, "staging", Guid.NewGuid().ToString("N"));
                var tProg = new Progress<SdiTorrentTransferProgress>(p =>
                {
                    DownloadProgressPercent = p.PercentComplete;
                    string eta = p.EstimatedRemaining.HasValue ? $" · ETA {p.EstimatedRemaining.Value:mm\\:ss}" : "";
                    DownloadStatusText = $"{p.StatusMessage} · {p.DownloadSpeedBytesPerSecond / 1024.0:F0} KB/s{eta}";
                });

                var (ok, infPath, msg) = await sdiProv.DownloadAndExtractDriverPackAsync(
                    item.AvailablePackage,
                    userExplicitlyConsentedP2p: AllowPeerToPeerOptIn || userConfirmed,
                    stageDir,
                    tProg,
                    _activeOpCts.Token);
                stagedInfPath = ok ? infPath : null;
                dlMsg = msg;
            }
            else
            {
                var prog = new Progress<DriverDownloadProgress>(p =>
                {
                    DownloadStatusText = p.StatusText;
                    DownloadProgressPercent = p.TotalBytes > 0 ? (p.BytesReceived * 100.0 / p.TotalBytes) : 0;
                });

                string downloadDir = Path.Combine(DefaultCacheDirectory, "downloads");
                var (dlOk, stagedPath, msg) = await _downloadService.DownloadOrStagePackageAsync(
                    item.AvailablePackage, downloadDir, userConfirmed, AllowPeerToPeerOptIn, prog, _activeOpCts.Token);
                stagedInfPath = dlOk ? stagedPath : null;
                dlMsg = msg;
            }

            if (string.IsNullOrWhiteSpace(stagedInfPath))
            {
                StatusNotice = dlMsg;
                return;
            }

            var result = await _installationService.InstallDriverAsync(
                new DriverInstallRequest(item, Path.GetDirectoryName(stagedInfPath)!, createBackup, CreateRestorePoint: true, userConfirmed, highRiskConfirmed),
                _activeOpCts.Token);

            StatusNotice = $"[{result.Outcome}] {result.Details}";
            await LoadBackupsAndHistoryAsync();
            await ScanDriversAsync();
        }
        finally
        {
            IsTransferActive = false;
            IsTransferPaused = false;
            RefreshCacheSize();
        }
    }

    private void ApplyFilters()
    {
        IEnumerable<DriverEvaluationResult> q = _allResults;

        if (!string.IsNullOrWhiteSpace(SelectedCategoryFilter) && SelectedCategoryFilter != "All Categories")
        {
            q = q.Where(r => CategoryDisplay(r.Device.Category).Equals(SelectedCategoryFilter, StringComparison.OrdinalIgnoreCase));
        }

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
        MissingDriversList.Clear();
        ProblemDriversList.Clear();

        foreach (var item in list)
        {
            FilteredDrivers.Add(item);
            if (item.Status is DriverStatus.UpdateAvailable or DriverStatus.RecommendedUpdate or DriverStatus.OptionalUpdate or DriverStatus.ReviewRequired or DriverStatus.Downgraded)
                AvailableUpdatesList.Add(item);
            if (item.Status == DriverStatus.MissingDriver)
                MissingDriversList.Add(item);
            if (item.Status is DriverStatus.DriverProblem or DriverStatus.Incompatible or DriverStatus.RestartRequired or DriverStatus.DisabledDevice)
                ProblemDriversList.Add(item);
        }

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
        CacheSizeDisplay = $"{bytes / (1024.0 * 1024.0):F1} MB";
    }

    private static string CategoryDisplay(DriverDeviceCategory c) => c switch
    {
        DriverDeviceCategory.WiFi => "Wi-Fi",
        DriverDeviceCategory.StorageControllers => "Storage Controllers",
        DriverDeviceCategory.Usb => "USB",
        DriverDeviceCategory.KeyboardAndMouse => "Keyboard & Mouse",
        DriverDeviceCategory.SystemDevices => "System Devices",
        DriverDeviceCategory.OtherDevices => "Other Devices",
        _ => c.ToString()
    };
}
