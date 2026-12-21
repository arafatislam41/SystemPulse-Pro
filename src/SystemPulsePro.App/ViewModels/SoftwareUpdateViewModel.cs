using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemPulsePro.App.Services;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;
using SystemPulsePro.Core.Updates;

namespace SystemPulsePro.App.ViewModels;

/// <summary>
/// Single centralized Software Update ViewModel shared by Settings, About, and non-blocking startup checks.
/// Enforces explicit user approval before installation and never silently installs kernel drivers.
/// </summary>
public sealed partial class SoftwareUpdateViewModel : ObservableObject, IDisposable
{
    private readonly IApplicationUpdateService _updateService;
    private readonly ISettingsService _settingsService;
    private readonly LocalizationService _localization;
    private readonly Func<Task>? _prepareAppShutdownAsync;
    private readonly Action? _requestAppShutdown;

    private CancellationTokenSource? _activeOpCts;
    private UpdateCheckResult? _latestCheck;
    private string? _verifiedStagedPath;

    public string InstalledVersionDisplay => $"v{AppIdentity.Version}";
    public string DeploymentModeDisplay => _updateService.IsPortableMode ? "Portable Mode" : "Installed Edition";

    [ObservableProperty] private UpdateStatusKind _statusKind = UpdateStatusKind.Idle;
    [ObservableProperty] private string _statusSummary = "Ready to check for updates.";
    [ObservableProperty] private string _availableVersionDisplay = "—";
    [ObservableProperty] private string _packageSizeDisplay = "—";
    [ObservableProperty] private string _lastCheckedDisplay = "Never";
    [ObservableProperty] private string _signingStatusLabel = "Pending Developer Certificate";
    [ObservableProperty] private string _signingStatusDetail = string.Empty;
    [ObservableProperty] private string _verificationStatusText = "No update package staged.";
    [ObservableProperty] private string _releaseNotes = string.Empty;
    [ObservableProperty] private bool _hasReleaseNotes;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isDownloading;
    [ObservableProperty] private bool _isPaused;
    [ObservableProperty] private bool _canDownload;
    [ObservableProperty] private bool _canRetry;
    [ObservableProperty] private bool _canInstall;
    [ObservableProperty] private bool _hasManualDownloadUrl;
    [ObservableProperty] private string _manualDownloadUrl = string.Empty;
    [ObservableProperty] private bool _hasDetectedUpdate;
    [ObservableProperty] private string _newerBetaNotice = string.Empty;
    [ObservableProperty] private bool _hasNewerBetaNotice;
    [ObservableProperty] private double _downloadPercent;
    [ObservableProperty] private string _downloadMetricsText = string.Empty;
    [ObservableProperty] private bool _authorizeStandardModeRelaunch = true;

    // User-configurable update preferences (bound in Settings -> Software Update)
    [ObservableProperty] private bool _automaticUpdateChecksEnabled = true;
    [ObservableProperty] private UpdateCheckFrequency _checkFrequency = UpdateCheckFrequency.Daily;
    [ObservableProperty] private UpdateChannel _selectedChannel = UpdateChannel.Beta;
    [ObservableProperty] private bool _automaticDownloadEnabled;

    public bool IncludeBetaUpdates
    {
        get => SelectedChannel == UpdateChannel.Beta;
        set
        {
            var next = value ? UpdateChannel.Beta : UpdateChannel.Stable;
            if (SelectedChannel != next)
            {
                SelectedChannel = next;
                OnPropertyChanged();
            }
        }
    }

    partial void OnSelectedChannelChanged(UpdateChannel value) => OnPropertyChanged(nameof(IncludeBetaUpdates));

    public ObservableCollection<UpdateChannel> ChannelOptions { get; } = [UpdateChannel.Stable, UpdateChannel.Beta];
    public ObservableCollection<UpdateCheckFrequency> FrequencyOptions { get; } =
    [
        UpdateCheckFrequency.OnStartup,
        UpdateCheckFrequency.Daily,
        UpdateCheckFrequency.Weekly,
        UpdateCheckFrequency.ManualOnly
    ];

    public SoftwareUpdateViewModel(
        IApplicationUpdateService updateService,
        ISettingsService settingsService,
        LocalizationService localization,
        Func<Task>? prepareAppShutdownAsync = null,
        Action? requestAppShutdown = null)
    {
        _updateService = updateService;
        _settingsService = settingsService;
        _localization = localization;
        _prepareAppShutdownAsync = prepareAppShutdownAsync;
        _requestAppShutdown = requestAppShutdown;

        LoadPreferencesFromSettings();
        RefreshSigningStatus();
    }

    public void LoadPreferencesFromSettings()
    {
        var s = _settingsService.Current;
        AutomaticUpdateChecksEnabled = s.AutomaticUpdateChecksEnabled;
        CheckFrequency = s.UpdateCheckFrequency;
        SelectedChannel = s.UpdateChannel;
        AutomaticDownloadEnabled = s.AutomaticDownloadEnabled;
        LastCheckedDisplay = s.LastUpdateCheckUtc.HasValue
            ? s.LastUpdateCheckUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : _localization.Get("Update.Status.NeverChecked");
    }

    public void ApplyPreferencesToSettings(AppSettings settings)
    {
        settings.AutomaticUpdateChecksEnabled = AutomaticUpdateChecksEnabled;
        settings.UpdateCheckFrequency = CheckFrequency;
        settings.UpdateChannel = SelectedChannel;
        settings.AutomaticDownloadEnabled = AutomaticDownloadEnabled;
    }

    public void RefreshSigningStatus()
    {
        var info = _updateService.GetCurrentApplicationSigningStatus();
        SigningStatusLabel = info.StatusLabel;
        SigningStatusDetail = info.Detail;
    }

    public async Task InitializeStartupAsync(CancellationToken ct = default)
    {
        LoadPreferencesFromSettings();
        RefreshSigningStatus();

        // 1. Recover cleanly from any interrupted or rolled-back previous update transaction.
        string? recoveryNotice = await _updateService.RecoverInterruptedUpdateIfPresentAsync(ct);
        if (!string.IsNullOrWhiteSpace(recoveryNotice))
        {
            StatusKind = UpdateStatusKind.RollbackRecovered;
            StatusSummary = recoveryNotice;
        }

        // 2. Non-blocking automatic startup check according to user schedule.
        var s = _settingsService.Current;
        if (_updateService.ShouldPerformAutomaticStartupCheck(
                s.LastUpdateCheckUtc,
                s.UpdateCheckFrequency,
                s.AutomaticUpdateChecksEnabled,
                DateTime.UtcNow))
        {
            await CheckForUpdatesInternalAsync(isAutomatic: true, ct);
        }
    }

    [RelayCommand]
    public Task CheckForUpdatesAsync() => CheckForUpdatesInternalAsync(isAutomatic: false, CancellationToken.None);

    private async Task CheckForUpdatesInternalAsync(bool isAutomatic, CancellationToken externalCt)
    {
        if (IsBusy) return;

        IsBusy = true;
        CanDownload = false;
        CanRetry = false;
        CanInstall = false;
        HasManualDownloadUrl = false;
        ManualDownloadUrl = string.Empty;
        HasDetectedUpdate = false;
        NewerBetaNotice = string.Empty;
        HasNewerBetaNotice = false;
        IsPaused = false;
        StatusKind = UpdateStatusKind.Checking;
        StatusSummary = _localization.Get("Update.Status.Checking");

        _activeOpCts?.Dispose();
        _activeOpCts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);

        try
        {
            var result = await _updateService.CheckForUpdatesAsync(SelectedChannel, _activeOpCts.Token);
            _latestCheck = result;
            StatusKind = result.Status;
            StatusSummary = result.StatusMessage;
            AvailableVersionDisplay = string.IsNullOrWhiteSpace(result.AvailableVersion) ? "—" : $"v{result.AvailableVersion}";
            PackageSizeDisplay = result.PackageSizeBytes.HasValue
                ? FormatSize(result.PackageSizeBytes.Value)
                : "—";
            ReleaseNotes = result.ReleaseNotes ?? string.Empty;
            HasReleaseNotes = !string.IsNullOrWhiteSpace(ReleaseNotes);

            var s = _settingsService.Current;
            s.LastUpdateCheckUtc = result.CheckedAtUtc;
            LastCheckedDisplay = result.CheckedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            try { await _settingsService.SaveAsync(s, CancellationToken.None); } catch { }

            if (result.Status == UpdateStatusKind.UpdateAvailable && result.IsManifestCryptographicallyVerified)
            {
                bool suppressed = isAutomatic && IsUpdateSuppressedByUser(s, result.AvailableVersion);
                HasDetectedUpdate = !suppressed;
                VerificationStatusText = $"Signed manifest verified ({result.VerifiedKeyId}). Package not yet downloaded.";
                CanDownload = true;

                if (isAutomatic && !suppressed && AutomaticDownloadEnabled)
                {
                    IsBusy = false;
                    await DownloadUpdateAsync();
                    return;
                }
            }
            else if (result.Status == UpdateStatusKind.VerificationFailed)
            {
                VerificationStatusText = result.StatusMessage;
                CanRetry = true;
                bool suppressed = isAutomatic && IsUpdateSuppressedByUser(s, result.AvailableVersion);
                if (result.IsUnsignedManualDownloadRequired && !string.IsNullOrWhiteSpace(result.AvailableVersion))
                    HasDetectedUpdate = !suppressed;
                if (!string.IsNullOrWhiteSpace(result.ReleaseUrl) &&
                    result.ReleaseUrl.StartsWith("https://github.com/arafatislam41/SystemPulse-Pro/releases/", StringComparison.OrdinalIgnoreCase))
                {
                    ManualDownloadUrl = result.ReleaseUrl;
                    HasManualDownloadUrl = true;
                }
            }
            else if (result.Status is UpdateStatusKind.Offline or UpdateStatusKind.Error or UpdateStatusKind.RateLimited)
            {
                VerificationStatusText = "Awaiting verified release metadata.";
                CanRetry = true;
            }
            else
            {
                VerificationStatusText = "Current installation is up to date.";
                if (!string.IsNullOrWhiteSpace(result.NewerBetaVersionNotice))
                {
                    NewerBetaNotice = result.NewerBetaVersionNotice;
                    HasNewerBetaNotice = true;
                }
            }
        }
        catch (OperationCanceledException)
        {
            StatusKind = UpdateStatusKind.Idle;
            StatusSummary = "Update check canceled.";
            CanRetry = true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static bool IsUpdateSuppressedByUser(AppSettings s, string? availableVersion)
    {
        if (!string.IsNullOrWhiteSpace(availableVersion) &&
            !string.IsNullOrWhiteSpace(s.SkippedUpdateVersion) &&
            string.Equals(s.SkippedUpdateVersion.Trim().TrimStart('v', 'V'), availableVersion.Trim().TrimStart('v', 'V'), StringComparison.OrdinalIgnoreCase))
            return true;

        if (s.UpdateReminderSnoozedUntilUtc.HasValue && DateTime.UtcNow < s.UpdateReminderSnoozedUntilUtc.Value)
            return true;

        return false;
    }

    [RelayCommand]
    public async Task RemindMeLaterAsync()
    {
        var s = _settingsService.Current;
        s.UpdateReminderSnoozedUntilUtc = DateTime.UtcNow.AddHours(24);
        HasDetectedUpdate = false;
        StatusSummary = "Update reminder snoozed for 24 hours.";
        try { await _settingsService.SaveAsync(s, CancellationToken.None); } catch { }
    }

    [RelayCommand]
    public async Task SkipThisVersionAsync()
    {
        string? ver = _latestCheck?.AvailableVersion;
        if (string.IsNullOrWhiteSpace(ver)) return;
        var s = _settingsService.Current;
        s.SkippedUpdateVersion = ver;
        HasDetectedUpdate = false;
        StatusSummary = $"Skipped version v{ver}. You can still check manually anytime.";
        try { await _settingsService.SaveAsync(s, CancellationToken.None); } catch { }
    }

    [RelayCommand]
    public void OpenOfficialReleasePage()
    {
        if (string.IsNullOrWhiteSpace(ManualDownloadUrl) ||
            !ManualDownloadUrl.StartsWith("https://github.com/arafatislam41/SystemPulse-Pro/releases/", StringComparison.OrdinalIgnoreCase))
            return;

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = ManualDownloadUrl,
                UseShellExecute = true
            });
        }
        catch { }
    }

    [RelayCommand]
    public async Task DownloadUpdateAsync()
    {
        if (IsDownloading || _latestCheck is null || !_latestCheck.IsManifestCryptographicallyVerified)
            return;

        IsBusy = true;
        IsDownloading = true;
        IsPaused = false;
        CanDownload = false;
        CanRetry = false;
        CanInstall = false;
        HasManualDownloadUrl = false;
        ManualDownloadUrl = string.Empty;
        HasDetectedUpdate = false;
        NewerBetaNotice = string.Empty;
        HasNewerBetaNotice = false;
        StatusKind = UpdateStatusKind.Downloading;

        _activeOpCts?.Dispose();
        _activeOpCts = new CancellationTokenSource();

        var progress = new Progress<UpdateDownloadProgress>(p =>
        {
            DownloadPercent = p.PercentComplete;
            string speedStr = p.BytesPerSecond.HasValue ? $"{FormatSize((long)p.BytesPerSecond.Value)}/s" : "—";
            string etaStr = p.EstimatedRemaining.HasValue
                ? p.EstimatedRemaining.Value.TotalMinutes >= 1
                    ? $"{(int)p.EstimatedRemaining.Value.TotalMinutes}m {p.EstimatedRemaining.Value.Seconds}s"
                    : $"{Math.Max(1, (int)Math.Ceiling(p.EstimatedRemaining.Value.TotalSeconds))}s"
                : "—";
            DownloadMetricsText = $"{FormatSize(p.BytesReceived)} / {FormatSize(p.TotalBytes)} · {speedStr} · ETA {etaStr}";
            StatusSummary = p.StatusText;
        });

        try
        {
            var res = await _updateService.DownloadAndVerifyUpdateAsync(_latestCheck, progress, _activeOpCts.Token);
            if (res.WasPaused)
            {
                IsPaused = true;
                StatusKind = UpdateStatusKind.Paused;
                StatusSummary = res.Message;
                CanRetry = true;
            }
            else if (res.WasCancelled)
            {
                DownloadPercent = 0;
                DownloadMetricsText = string.Empty;
                StatusKind = UpdateStatusKind.UpdateAvailable;
                StatusSummary = res.Message;
                CanDownload = true;
            }
            else if (res.Succeeded && !string.IsNullOrWhiteSpace(res.StagedFilePath))
            {
                _verifiedStagedPath = res.StagedFilePath;
                DownloadPercent = 100;
                StatusKind = UpdateStatusKind.ReadyToInstall;
                VerificationStatusText = res.Verification?.Summary ?? "Package cryptographically verified.";
                StatusSummary = $"Update v{_latestCheck.AvailableVersion} verified and ready. Explicit approval is required to install.";
                CanInstall = true;
            }
            else
            {
                _verifiedStagedPath = null;
                StatusKind = res.Verification is not null && !res.Verification.IsValid
                    ? UpdateStatusKind.VerificationFailed
                    : UpdateStatusKind.Error;
                VerificationStatusText = res.Verification?.FailureReason ?? res.Message;
                StatusSummary = res.Message;
                CanRetry = true;
            }
        }
        finally
        {
            IsDownloading = false;
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void PauseDownload()
    {
        if (!IsDownloading) return;
        _updateService.PauseActiveDownload();
    }

    [RelayCommand]
    private Task ResumeOrRetryAsync()
    {
        if (_latestCheck is not null && _latestCheck.IsManifestCryptographicallyVerified)
            return DownloadUpdateAsync();
        return CheckForUpdatesAsync();
    }

    [RelayCommand]
    private void CancelUpdateOperation()
    {
        try { _activeOpCts?.Cancel(); } catch { }
    }

    [RelayCommand]
    public async Task InstallVerifiedUpdateAsync()
    {
        if (_latestCheck is null || string.IsNullOrWhiteSpace(_verifiedStagedPath))
            return;

        // Explicit user approval confirmation before applying update
        var confirm = MessageBox.Show(
            $"Install verified SystemPulse Pro v{_latestCheck.AvailableVersion} ({DeploymentModeDisplay})?\n\n" +
            $"• Settings, theme, language, and SQLite telemetry history are preserved and backed up.\n" +
            $"• Background monitoring will stop cleanly before updating.\n" +
            $"• Kernel drivers are never installed silently.\n" +
            $"• {(AuthorizeStandardModeRelaunch ? "App will relaunch in Standard Mode after update." : "App will exit without relaunching.")}",
            "Confirm Verified Update Installation",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
            return;

        await ExecuteInstallWithDiagnosticCheckAsync(interruptActiveDiagnostic: false);
    }

    public async Task<UpdateInstallResult> ExecuteInstallWithDiagnosticCheckAsync(bool interruptActiveDiagnostic)
    {
        if (_latestCheck is null || string.IsNullOrWhiteSpace(_verifiedStagedPath))
            return new UpdateInstallResult(false, false, false, false, "No verified update is staged.");

        IsBusy = true;
        StatusKind = UpdateStatusKind.Installing;
        try
        {
            var result = await _updateService.PrepareAndInstallUpdateAsync(
                _latestCheck,
                _verifiedStagedPath,
                userApprovedInstall: true,
                authorizeStandardModeRelaunch: AuthorizeStandardModeRelaunch,
                userApprovedInterruptingActiveDiagnostic: interruptActiveDiagnostic,
                prepareForShutdownAsync: _prepareAppShutdownAsync);

            if (result.BlockedByActiveDiagnostic && !interruptActiveDiagnostic)
            {
                StatusKind = UpdateStatusKind.BlockedByActiveDiagnostic;
                StatusSummary = result.Message;
                var overrideConfirm = MessageBox.Show(
                    "An active benchmark or stress test is currently running.\n\n" +
                    "Do you want to stop the active diagnostic cleanly and proceed with the update?",
                    "Active Diagnostic Running",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (overrideConfirm == MessageBoxResult.Yes)
                    return await ExecuteInstallWithDiagnosticCheckAsync(interruptActiveDiagnostic: true);
                return result;
            }

            StatusSummary = result.Message;
            if (result.Succeeded && result.RequiresApplicationExit)
            {
                _requestAppShutdown?.Invoke();
            }
            else if (!result.Succeeded)
            {
                StatusKind = UpdateStatusKind.Error;
            }

            return result;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F2} MB";
    }

    public void Dispose()
    {
        _activeOpCts?.Dispose();
        _activeOpCts = null;
    }
}
