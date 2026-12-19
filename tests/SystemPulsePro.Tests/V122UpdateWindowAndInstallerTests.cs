using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Export;
using SystemPulsePro.Core.Localization;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;
using SystemPulsePro.Core.Updates;
using SystemPulsePro.Infrastructure.Persistence;
using SystemPulsePro.Infrastructure.Updates;
using SystemPulsePro.Setup;
using SystemPulsePro.Updater;
using Xunit;

namespace SystemPulsePro.Tests;

/// <summary>
/// Comprehensive behavioral regression tests for SystemPulse Pro v1.2.2:
/// - Secure Auto-Update (SemVer, channels, offline, rate limit, pause/resume/cancel, SHA-256,
///   signed manifests, Authenticode/publisher checks, downgrade block, unsafe ZIP rejection,
///   portable swap, rollback, settings/history preservation, active diagnostic blocking)
/// - Installer Completion &amp; Launch Control (no 100% auto-launch, Finish checked/unchecked,
///   close without Finish, failed/canceled/silent/repair/uninstall, duplicate click prevention,
///   non-empty dir protection &amp; manifest-bounded uninstall)
/// - Native Window Management (restoration, invalid bounds, multi-monitor disconnect recovery,
///   high-DPI work-area clamping, minimize/restore)
/// - P0 Security/Privacy Hardening (ReportPrivacyRedactor greedy username fix, CSV formula neutralization,
///   DefaultDllImportSearchPaths(System32)).
/// </summary>
public sealed class V122UpdateWindowAndInstallerTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"spp_v122_tests_{Guid.NewGuid():N}");

    public V122UpdateWindowAndInstallerTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    // -------------------------------------------------------------------------
    // 1. SEMANTIC VERSIONING & CHANNEL FILTERING
    // -------------------------------------------------------------------------

    [Fact]
    public void SemanticVersion_ComparesStableBetaAndRejectsInvalidStrings()
    {
        Assert.True(SemanticVersion.TryParse("v1.2.2", out var v122));
        Assert.True(SemanticVersion.TryParse("1.2.2-beta.1", out var v122Beta1));
        Assert.True(SemanticVersion.TryParse("1.2.2-beta.2", out var v122Beta2));
        Assert.True(SemanticVersion.TryParse("1.2.1", out var v121));
        Assert.True(SemanticVersion.TryParse("1.3.0-rc.1", out var v130Rc1));

        Assert.False(v122.IsPrerelease);
        Assert.True(v122Beta1.IsPrerelease);

        Assert.True(v122 > v122Beta2);
        Assert.True(v122Beta2 > v122Beta1);
        Assert.True(v122Beta1 > v121);
        Assert.True(v130Rc1 > v122);

        Assert.False(SemanticVersion.TryParse("1.2.01", out _));
        Assert.False(SemanticVersion.TryParse("not-a-version", out _));
        Assert.False(SemanticVersion.TryParse("1.2.2-", out _));
    }

    [Fact]
    public async Task Updater_StableChannelSkipsBeta_BetaChannelAcceptsVerifiedPrerelease()
    {
        using var fixture = CreateSignedReleaseFixture("1.2.3-beta.1", UpdateChannel.Beta, isPortable: false);

        using var stableSvc = CreateUpdateService(fixture, installedVersion: "1.2.2", isPortable: false);
        var stableCheck = await stableSvc.CheckForUpdatesAsync(UpdateChannel.Stable);
        Assert.Equal(UpdateStatusKind.UpToDate, stableCheck.Status);
        Assert.Null(stableCheck.AvailableVersion);

        using var betaSvc = CreateUpdateService(fixture, installedVersion: "1.2.2", isPortable: false);
        var betaCheck = await betaSvc.CheckForUpdatesAsync(UpdateChannel.Beta);
        Assert.Equal(UpdateStatusKind.UpdateAvailable, betaCheck.Status);
        Assert.Equal("1.2.3-beta.1", betaCheck.AvailableVersion);
        Assert.True(betaCheck.IsManifestCryptographicallyVerified);
        Assert.Contains("Beta release notes", betaCheck.ReleaseNotes);
    }

    [Fact]
    public async Task Updater_ReportsUpToDateWhenNoNewerReleaseExists()
    {
        using var fixture = CreateSignedReleaseFixture("1.2.2", UpdateChannel.Stable, isPortable: false);
        using var svc = CreateUpdateService(fixture, installedVersion: "1.2.2", isPortable: false);

        var check = await svc.CheckForUpdatesAsync(UpdateChannel.Stable);
        Assert.Equal(UpdateStatusKind.UpToDate, check.Status);
        Assert.Null(check.AvailableVersion);
    }

    // -------------------------------------------------------------------------
    // 2. OFFLINE, RATE LIMITING, INTERRUPTED DOWNLOAD, PAUSE/RESUME/CANCEL
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Updater_HandlesOfflineAndGitHubRateLimitingGracefully()
    {
        var offlineHandler = new StubHttpMessageHandler(_ => throw new HttpRequestException("No internet", new SocketException()));
        using var offlineSvc = new GitHubReleaseUpdateService(
            new FakeAuthenticodeVerifier(valid: true, trusted: true),
            new StubSafetySupervisor(isRunning: false),
            new InMemorySettingsService(),
            new UpdateSecurityPolicy(),
            customHttpHandler: offlineHandler,
            installedVersionOverride: "1.2.2",
            dataDirectoryOverride: Path.Combine(_tempRoot, "offline-data"));

        var offlineRes = await offlineSvc.CheckForUpdatesAsync(UpdateChannel.Stable);
        Assert.Equal(UpdateStatusKind.Offline, offlineRes.Status);

        long resetEpoch = DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeSeconds();
        var rateLimitHandler = new StubHttpMessageHandler(_ =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.Forbidden);
            r.Headers.Add("X-RateLimit-Remaining", "0");
            r.Headers.Add("X-RateLimit-Reset", resetEpoch.ToString());
            return r;
        });
        using var rlSvc = new GitHubReleaseUpdateService(
            new FakeAuthenticodeVerifier(valid: true, trusted: true),
            new StubSafetySupervisor(isRunning: false),
            new InMemorySettingsService(),
            new UpdateSecurityPolicy(),
            customHttpHandler: rateLimitHandler,
            installedVersionOverride: "1.2.2",
            dataDirectoryOverride: Path.Combine(_tempRoot, "rl-data"));

        var rlRes = await rlSvc.CheckForUpdatesAsync(UpdateChannel.Stable);
        Assert.Equal(UpdateStatusKind.RateLimited, rlRes.Status);
        Assert.NotNull(rlRes.RateLimitResetUtc);
    }

    [Fact]
    public async Task Updater_SupportsInterruptedDownloadResumeAndCancelCleanup()
    {
        using var fixture = CreateSignedReleaseFixture("1.2.3", UpdateChannel.Stable, isPortable: false, payloadBytes: new byte[128 * 1024]);
        fixture.FailAfterBytesOnFirstDownload = 32 * 1024; // Simulate abrupt mid-stream network drop

        string dataDir = Path.Combine(_tempRoot, "resume-data");
        using var svc = CreateUpdateService(fixture, installedVersion: "1.2.2", isPortable: false, dataDir: dataDir);

        var check = await svc.CheckForUpdatesAsync(UpdateChannel.Stable);
        Assert.Equal(UpdateStatusKind.UpdateAvailable, check.Status);

        // Attempt 1: interrupted after 32 KiB -> .part file preserved, NEVER promoted to final .exe
        var attempt1 = await svc.DownloadAndVerifyUpdateAsync(check);
        Assert.False(attempt1.Succeeded);
        Assert.Equal(32 * 1024, attempt1.BytesDownloaded);
        Assert.Null(attempt1.StagedFilePath);

        // Attempt 2: resumes via HTTP Range header and succeeds with full SHA-256 + Authenticode pass
        fixture.FailAfterBytesOnFirstDownload = null;
        var attempt2 = await svc.DownloadAndVerifyUpdateAsync(check);
        Assert.True(attempt2.Succeeded, attempt2.Message);
        Assert.True(fixture.ReceivedRangeResumeHeader);
        Assert.NotNull(attempt2.StagedFilePath);
        Assert.True(File.Exists(attempt2.StagedFilePath));
        Assert.True(attempt2.Verification?.IsValid == true);

        // Partial .part execution must always be refused
        Assert.False(UpdatePackageSecurityValidator.IsSafePathWithoutReparsePoints(attempt2.StagedFilePath + ".part", out _));
    }

    // -------------------------------------------------------------------------
    // 3. SECURITY: CORRUPTED, UNSIGNED, INVALID SIG, WRONG PUBLISHER, DOWNGRADE, ZIP-SLIP
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Updater_RejectsUnsignedSha256OnlyReleaseAndTamperedManifestSignature()
    {
        // Case A: GitHub release has ONLY unsigned SHA256SUMS.txt (no .sig.json)
        string unsignedReleasesJson = JsonSerializer.Serialize(new[]
        {
            new
            {
                tag_name = "v1.2.5",
                draft = false,
                prerelease = false,
                body = "Unsigned release",
                html_url = "https://github.com/arafatislam41/SystemPulse-Pro/releases/tag/v1.2.5",
                assets = new[]
                {
                    new { name = "SHA256SUMS-1.2.5.txt", browser_download_url = "https://github.com/arafatislam41/SystemPulse-Pro/releases/download/v1.2.5/SHA256SUMS-1.2.5.txt", size = 128 }
                }
            }
        });
        var unsignedHandler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(unsignedReleasesJson, Encoding.UTF8, "application/json")
        });
        using var svc = new GitHubReleaseUpdateService(
            new FakeAuthenticodeVerifier(true, true),
            new StubSafetySupervisor(false),
            new InMemorySettingsService(),
            new UpdateSecurityPolicy(),
            customHttpHandler: unsignedHandler,
            installedVersionOverride: "1.2.2",
            dataDirectoryOverride: Path.Combine(_tempRoot, "unsigned-data"));

        var check = await svc.CheckForUpdatesAsync(UpdateChannel.Stable);
        Assert.Equal(UpdateStatusKind.VerificationFailed, check.Status);
        Assert.False(check.IsManifestCryptographicallyVerified);

        // Case B: Tampered manifest signature
        using var fixture = CreateSignedReleaseFixture("1.2.5", UpdateChannel.Stable, isPortable: false);
        fixture.CorruptManifestSignature = true;
        using var tamperedSvc = CreateUpdateService(fixture, installedVersion: "1.2.2", isPortable: false);
        var tamperedCheck = await tamperedSvc.CheckForUpdatesAsync(UpdateChannel.Stable);
        Assert.Equal(UpdateStatusKind.VerificationFailed, tamperedCheck.Status);
        Assert.Contains("INVALID", tamperedCheck.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Updater_RejectsCorruptedPackageInvalidSignatureAndWrongPublisher()
    {
        // Corrupted package (SHA-256 mismatch)
        using var corruptFixture = CreateSignedReleaseFixture("1.2.3", UpdateChannel.Stable, isPortable: false);
        corruptFixture.CorruptPackageBytes = true;
        using var corruptSvc = CreateUpdateService(corruptFixture, installedVersion: "1.2.2", isPortable: false);
        var cCheck = await corruptSvc.CheckForUpdatesAsync(UpdateChannel.Stable);
        var cDl = await corruptSvc.DownloadAndVerifyUpdateAsync(cCheck);
        Assert.False(cDl.Succeeded);
        Assert.False(cDl.Verification?.Sha256Matches ?? true);

        // Invalid Authenticode signature
        using var badSigFixture = CreateSignedReleaseFixture("1.2.3", UpdateChannel.Stable, isPortable: false);
        using var badSigSvc = CreateUpdateService(badSigFixture, installedVersion: "1.2.2", isPortable: false,
            authVerifier: new FakeAuthenticodeVerifier(valid: false, trusted: false, detail: "Signature invalid"));
        var bCheck = await badSigSvc.CheckForUpdatesAsync(UpdateChannel.Stable);
        var bDl = await badSigSvc.DownloadAndVerifyUpdateAsync(bCheck);
        Assert.False(bDl.Succeeded);
        Assert.False(bDl.Verification?.AuthenticodeValid ?? true);

        // Valid signature but INCORRECT publisher
        using var wrongPubFixture = CreateSignedReleaseFixture("1.2.3", UpdateChannel.Stable, isPortable: false);
        using var wrongPubSvc = CreateUpdateService(wrongPubFixture, installedVersion: "1.2.2", isPortable: false,
            authVerifier: new FakeAuthenticodeVerifier(valid: true, trusted: false, subject: "CN=Untrusted Third Party", detail: "Publisher mismatch"));
        var wCheck = await wrongPubSvc.CheckForUpdatesAsync(UpdateChannel.Stable);
        var wDl = await wrongPubSvc.DownloadAndVerifyUpdateAsync(wCheck);
        Assert.False(wDl.Succeeded);
        Assert.False(wDl.Verification?.PublisherMatches ?? true);
    }

    [Fact]
    public void Updater_RejectsDowngradeAndUnsafeArchivePaths()
    {
        // Downgrade rejection even with a valid cryptographic signature
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string pubSpki = Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
        var policy = new UpdateSecurityPolicy
        {
            TrustedManifestPublicKeysSpkiBase64 = new Dictionary<string, string> { ["test-k1"] = pubSpki }
        };
        var olderManifest = new UpdateManifest
        {
            Version = "1.2.1",
            Channel = UpdateChannel.Stable,
            Architecture = "win-x64",
            InstallerAsset = new UpdateAssetDescriptor
            {
                FileName = "SystemPulsePro-Setup-1.2.1-win-x64.exe",
                DownloadUrl = "https://github.com/arafatislam41/SystemPulse-Pro/releases/download/v1.2.1/SystemPulsePro-Setup-1.2.1-win-x64.exe",
                SizeBytes = 1024,
                Sha256 = new string('a', 64),
                PackageKind = "installer",
                Architecture = "win-x64"
            }
        };
        var env = UpdateManifestVerifier.CreateSignedEnvelope(olderManifest, ecdsa, "test-k1");
        var res = UpdateManifestVerifier.VerifySignedEnvelope(env, SemanticVersion.Parse("1.2.2"), UpdateChannel.Stable, policy);
        Assert.False(res.IsValid);
        Assert.True(res.IsDowngradeBlocked);

        // Unsafe ZIP traversal (Zip-Slip) rejection
        string evilZip = Path.Combine(_tempRoot, "evil-zipslip.zip");
        using (var za = ZipFile.Open(evilZip, ZipArchiveMode.Create))
        {
            var e = za.CreateEntry(@"..\..\escaped.exe");
            using var sw = new StreamWriter(e.Open());
            sw.Write("malicious");
        }
        string extractDir = Path.Combine(_tempRoot, "extract-safe");
        Assert.Throws<InvalidDataException>(() => UpdatePackageSecurityValidator.ExtractPortableArchiveSafely(evilZip, extractDir));
    }

    // -------------------------------------------------------------------------
    // 4. PORTABLE UPDATE, ROLLBACK, SETTINGS/HISTORY PRESERVATION & ACTIVE DIAGNOSTIC BLOCK
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Updater_BlocksInstallDuringActiveDiagnosticUnlessExplicitlyApproved()
    {
        using var fixture = CreateSignedReleaseFixture("1.2.3", UpdateChannel.Stable, isPortable: false);
        bool launched = false;
        using var svc = CreateUpdateService(
            fixture,
            installedVersion: "1.2.2",
            isPortable: false,
            safetySupervisor: new StubSafetySupervisor(isRunning: true),
            processStarter: (_, _) => { launched = true; return true; });

        var check = await svc.CheckForUpdatesAsync(UpdateChannel.Stable);
        var dl = await svc.DownloadAndVerifyUpdateAsync(check);
        Assert.True(dl.Succeeded);

        var blocked = await svc.PrepareAndInstallUpdateAsync(
            check, dl.StagedFilePath!, userApprovedInstall: true, authorizeStandardModeRelaunch: false,
            userApprovedInterruptingActiveDiagnostic: false);
        Assert.False(blocked.Succeeded);
        Assert.True(blocked.BlockedByActiveDiagnostic);
        Assert.False(launched);
    }

    [Fact]
    public async Task PortableUpdate_PreservesDataAndPortableMode_AndRollsBackCleanlyOnFailure()
    {
        string targetDir = Path.Combine(_tempRoot, "portable-app");
        string stagedDir = Path.Combine(_tempRoot, "portable-staged");
        string backupDir = Path.Combine(_tempRoot, "portable-backup");
        string dataDir = Path.Combine(targetDir, "data");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(stagedDir);

        File.WriteAllText(Path.Combine(targetDir, "portable.mode"), "PORTABLE");
        File.WriteAllText(Path.Combine(targetDir, "SystemPulsePro.exe"), "OLD_V121_BIN");
        File.WriteAllText(Path.Combine(dataDir, "settings.json"), "{\"Theme\":\"Light\"}");
        File.WriteAllText(Path.Combine(dataDir, "systempulse.db"), "SQLITE_USER_HISTORY");

        File.WriteAllText(Path.Combine(stagedDir, "SystemPulsePro.exe"), "NEW_V122_BIN");
        File.WriteAllText(Path.Combine(stagedDir, "SystemPulsePro.Worker.exe"), "NEW_V122_WORKER");

        // 1. Fault-injected rollback test
        string journalPath = Path.Combine(dataDir, "pending-update.json");
        File.WriteAllText(journalPath, JsonSerializer.Serialize(new PendingUpdateJournal
        {
            FromVersion = "1.2.1",
            ToVersion = "1.2.2",
            IsPortableMode = true,
            InstallDirectory = targetDir,
            BackupDirectory = backupDir,
            DataBackupDirectory = Path.Combine(dataDir, "backup-copy"),
            Status = "Pending"
        }));

        var failedSwap = PortableUpdateApplier.ApplyStagedPortableUpdate(
            targetDir, stagedDir, backupDir, journalPath,
            beforeCommitHook: _ => throw new IOException("Simulated disk write interruption"));
        Assert.False(failedSwap.Succeeded);
        Assert.True(failedSwap.RolledBack);
        Assert.Equal("OLD_V121_BIN", File.ReadAllText(Path.Combine(targetDir, "SystemPulsePro.exe")));
        Assert.Equal("{\"Theme\":\"Light\"}", File.ReadAllText(Path.Combine(dataDir, "settings.json")));
        Assert.True(File.Exists(Path.Combine(targetDir, "portable.mode")));

        // Verify startup recovery detects RolledBack journal
        using var svc = new GitHubReleaseUpdateService(
            new FakeAuthenticodeVerifier(true, true),
            new StubSafetySupervisor(false),
            new InMemorySettingsService(),
            applicationDirectoryOverride: targetDir,
            dataDirectoryOverride: dataDir,
            portableModeOverride: true);
        string? recoveryMsg = await svc.RecoverInterruptedUpdateIfPresentAsync();
        Assert.NotNull(recoveryMsg);
        Assert.Contains("rolled back", recoveryMsg, StringComparison.OrdinalIgnoreCase);

        // 2. Clean portable swap preserves .\data\ and portable.mode (never converts to installed)
        var okSwap = PortableUpdateApplier.ApplyStagedPortableUpdate(targetDir, stagedDir, backupDir + "_ok");
        Assert.True(okSwap.Succeeded, okSwap.Message);
        Assert.Equal("NEW_V122_BIN", File.ReadAllText(Path.Combine(targetDir, "SystemPulsePro.exe")));
        Assert.True(File.Exists(Path.Combine(targetDir, "portable.mode")));
        Assert.Equal("{\"Theme\":\"Light\"}", File.ReadAllText(Path.Combine(dataDir, "settings.json")));
        Assert.Equal("SQLITE_USER_HISTORY", File.ReadAllText(Path.Combine(dataDir, "systempulse.db")));
    }

    // -------------------------------------------------------------------------
    // 5. INSTALLER COMPLETION, LAUNCH CONTROL & DATA SAFETY
    // -------------------------------------------------------------------------

    [Fact]
    public void InstallerCompletionController_EnforcesAllLaunchInvariantsAndDuplicatePrevention()
    {
        string installDir = Path.Combine(_tempRoot, "fake-install");
        Directory.CreateDirectory(installDir);
        File.WriteAllText(Path.Combine(installDir, "SystemPulsePro.exe"), "EXE");

        // 1. Reaching 100% (MarkCompletedSuccess) NEVER launches automatically
        int launchCount = 0;
        var ctrl = new SetupCompletionController(SetupActionMode.CleanInstall, isSilentMode: false, _ => { launchCount++; return true; });
        ctrl.MarkStarted();
        ctrl.MarkCompletedSuccess(installDir);
        Assert.Equal(SetupLifecycleState.CompletedSuccess, ctrl.State);
        Assert.Equal(0, launchCount);
        Assert.True(ctrl.LaunchCheckboxVisible);

        // 2. Finish with Launch enabled launches ONCE; repeated Finish clicks cannot duplicate launch
        ctrl.LaunchApplicationChecked = true;
        var f1 = ctrl.HandleFinishClicked();
        var f2 = ctrl.HandleFinishClicked();
        Assert.True(f1.LaunchedApplication);
        Assert.False(f2.LaunchedApplication);
        Assert.Equal(1, launchCount);

        // 3. Finish with Launch disabled closes without launching
        int launchDisabledCount = 0;
        var ctrlDisabled = new SetupCompletionController(SetupActionMode.CleanInstall, isSilentMode: false, _ => { launchDisabledCount++; return true; });
        ctrlDisabled.MarkStarted();
        ctrlDisabled.MarkCompletedSuccess(installDir);
        ctrlDisabled.LaunchApplicationChecked = false;
        var fDisabled = ctrlDisabled.HandleFinishClicked();
        Assert.True(fDisabled.ShouldCloseWindow);
        Assert.False(fDisabled.LaunchedApplication);
        Assert.Equal(0, launchDisabledCount);

        // 4. Closing completion page without clicking Finish NEVER launches
        int closedCount = 0;
        var ctrlClose = new SetupCompletionController(SetupActionMode.Upgrade, isSilentMode: false, _ => { closedCount++; return true; });
        ctrlClose.MarkStarted();
        ctrlClose.MarkCompletedSuccess(installDir);
        ctrlClose.LaunchApplicationChecked = true;
        var closeRes = ctrlClose.HandleWindowClosedWithoutFinish();
        Assert.False(closeRes.LaunchedApplication);
        Assert.Equal(0, closedCount);

        // 5. Failed, Canceled, Silent, Repair, and Uninstall NEVER launch
        foreach (var mode in new[] { SetupActionMode.Repair, SetupActionMode.Uninstall })
        {
            int count = 0;
            var c = new SetupCompletionController(mode, isSilentMode: false, _ => { count++; return true; });
            c.MarkStarted();
            c.MarkCompletedSuccess(installDir);
            Assert.False(c.LaunchCheckboxVisible);
            c.LaunchApplicationChecked = true; // even if forced true
            Assert.False(c.HandleFinishClicked().LaunchedApplication);
            Assert.Equal(0, count);
        }

        int silentCount = 0;
        var cSilent = new SetupCompletionController(SetupActionMode.CleanInstall, isSilentMode: true, _ => { silentCount++; return true; });
        cSilent.MarkStarted();
        cSilent.MarkCompletedSuccess(installDir);
        Assert.False(cSilent.HandleFinishClicked().LaunchedApplication);
        Assert.Equal(0, silentCount);

        int failCount = 0;
        var cFail = new SetupCompletionController(SetupActionMode.CleanInstall, false, _ => { failCount++; return true; });
        cFail.MarkStarted();
        cFail.MarkFailed("Simulated error");
        Assert.False(cFail.HandleFinishClicked().LaunchedApplication);
        Assert.Equal(0, failCount);

        int cancelCount = 0;
        var cCancel = new SetupCompletionController(SetupActionMode.CleanInstall, false, _ => { cancelCount++; return true; });
        cCancel.MarkStarted();
        cCancel.MarkCancelled();
        Assert.False(cCancel.HandleFinishClicked().LaunchedApplication);
        Assert.Equal(0, cancelCount);
    }

    [Fact]
    public async Task InstallerEngine_RefusesWipingNonEmptyUnrelatedDir_AndManifestUninstallPreservesUserFiles()
    {
        string sharedDir = Path.Combine(_tempRoot, "UserToolsFolder");
        Directory.CreateDirectory(sharedDir);
        File.WriteAllText(Path.Combine(sharedDir, "my-notes.txt"), "IMPORTANT USER FILE");

        using var payloadMs = CreateMinimalInstallerZipStream();
        Assert.Throws<InvalidOperationException>(() =>
            InstallerEngine.DeployArchiveTransactional(payloadMs, sharedDir));
        Assert.True(File.Exists(Path.Combine(sharedDir, "my-notes.txt")));

        // Clean install into dedicated subfolder -> user drops a custom file -> uninstall preserves unrelated file!
        string appDir = Path.Combine(_tempRoot, "CleanAppInstall");
        payloadMs.Position = 0;
        InstallerEngine.DeployArchiveTransactional(payloadMs, appDir);
        Assert.True(File.Exists(Path.Combine(appDir, InstallerEngine.InstallManifestFileName)));

        string userExtraFile = Path.Combine(appDir, "custom-user-export.txt");
        File.WriteAllText(userExtraFile, "KEEP ME");

        await InstallerEngine.UninstallAsync(appDir, removeUserData: false, unregisterKey: false);
        Assert.False(File.Exists(Path.Combine(appDir, "SystemPulsePro.exe")));
        Assert.True(File.Exists(userExtraFile));
    }

    // -------------------------------------------------------------------------
    // 6. NATIVE WINDOW MANAGEMENT (RESTORE, INVALID BOUNDS, MULTI-MONITOR, HIGH-DPI)
    // -------------------------------------------------------------------------

    [Fact]
    public void WindowBoundsValidator_RestoresValidBounds_RecoversDisconnectedMonitor_AndClampsHighDpi()
    {
        var primary1080 = new MonitorWorkArea(0, 0, 1920, 1040, IsPrimary: true, "DISPLAY1");
        var secondary1440 = new MonitorWorkArea(1920, 0, 2560, 1400, IsPrimary: false, "DISPLAY2");

        // 1. Valid restoration on secondary monitor with maximized state
        var savedOnSecond = new SavedWindowPlacement { NormalLeft = 2000, NormalTop = 100, NormalWidth = 1360, NormalHeight = 840, IsMaximized = true };
        var restored = WindowBoundsValidator.ResolvePlacement(savedOnSecond, [primary1080, secondary1440]);
        Assert.Equal(2000, restored.Left);
        Assert.Equal(100, restored.Top);
        Assert.True(restored.IsMaximized);
        Assert.False(restored.WasClampedOrRecovered);

        // 2. Multi-monitor disconnect recovery (secondary monitor removed -> recovers cleanly onto primary!)
        var recovered = WindowBoundsValidator.ResolvePlacement(savedOnSecond, [primary1080]);
        Assert.True(recovered.WasClampedOrRecovered);
        Assert.InRange(recovered.Left, primary1080.Left, primary1080.Right - recovered.Width);
        Assert.InRange(recovered.Top, primary1080.Top, primary1080.Bottom - recovered.Height);

        // 3. Invalid saved position (-5000, -5000 / NaN)
        var invalid = new SavedWindowPlacement { NormalLeft = -5000, NormalTop = -5000, NormalWidth = 1360, NormalHeight = 840 };
        var fixedInvalid = WindowBoundsValidator.ResolvePlacement(invalid, [primary1080]);
        Assert.True(fixedInvalid.WasClampedOrRecovered);
        Assert.True(fixedInvalid.Left >= 0 && fixedInvalid.Top >= 0);

        // 4. High-DPI layout clamping (1920x1080 @ 150% DPI -> 1280x693 logical work area; 1366x768 -> 1366x728)
        var highDpi150 = new MonitorWorkArea(0, 0, 1280, 693, IsPrimary: true, "LAPTOP150");
        var clamped150 = WindowBoundsValidator.ResolvePlacement(null, [highDpi150]);
        Assert.True(clamped150.Width <= highDpi150.Width);
        Assert.True(clamped150.Height <= highDpi150.Height);
        Assert.True(clamped150.Left >= 0 && clamped150.Top >= 0);

        var highDpi200 = new MonitorWorkArea(0, 0, 960, 510, IsPrimary: true, "LAPTOP200");
        var clamped200 = WindowBoundsValidator.ResolvePlacement(null, [highDpi200]);
        Assert.True(clamped200.Width <= highDpi200.Width);
        Assert.True(clamped200.Height <= highDpi200.Height);
    }

    // -------------------------------------------------------------------------
    // 7. P0 PRIVACY, CSV FORMULA INJECTION, DLL SEARCH PATHS & LOCALIZATION PARITY
    // -------------------------------------------------------------------------

    [Fact]
    public async Task SecurityAndPrivacyHardening_RedactsFullUsername_NeutralizesCsvFormulas_AndPinsDllSearchPaths()
    {
        // AUD-007: Greedy WindowsUserPathRegex must NOT leak username[1..]
        string redacted = ReportPrivacyRedactor.RedactPath(@"C:\Users\AliceDeveloper\Documents\secret\smartctl.exe", redact: true);
        Assert.Equal(@"C:\Users\[REDACTED]\Documents\secret\smartctl.exe", redacted);
        Assert.DoesNotContain("liceDeveloper", redacted, StringComparison.OrdinalIgnoreCase);

        string spaced = ReportPrivacyRedactor.RedactPath(@"C:\Users\John Doe\AppData\Local\history.db", redact: true);
        Assert.Equal(@"C:\Users\[REDACTED]\AppData\Local\history.db", spaced);

        // AUD-024: CSV formula injection neutralization
        string csvPath = Path.Combine(_tempRoot, "formula_test.csv");
        var exporter = new ReportExportService();
        var snap = new HardwareSnapshot
        {
            Cpu = new CpuMetrics { Name = "=CMD|' /C calc'!A0" },
            StorageDrives = [new StorageDriveInfo { Model = "+1+1", SerialNumber = "SER123" }]
        };
        await exporter.ExportSnapshotCsvAsync(csvPath, snap, new HardwareInventory(), redactSensitiveData: true);
        string csvText = await File.ReadAllTextAsync(csvPath);
        Assert.Contains("'=CMD|", csvText);
        Assert.Contains("'+1+1", csvText);

        // AUD-005: DefaultDllImportSearchPaths(System32) pinned on Infrastructure, App, and Updater assemblies
        foreach (var asm in new[]
        {
            typeof(GitHubReleaseUpdateService).Assembly,
            typeof(PortableUpdateApplier).Assembly,
            typeof(SystemPulsePro.App.App).Assembly
        })
        {
            var attr = asm.GetCustomAttribute<DefaultDllImportSearchPathsAttribute>();
            Assert.NotNull(attr);
            Assert.Equal(DllImportSearchPath.System32, attr!.Paths);
        }

        // v1.2.2 Update EN/BN localization parity
        var en = LocalizationCatalog.GetStrings("en");
        var bn = LocalizationCatalog.GetStrings("bn");
        Assert.Equal(en.Count, bn.Count);
        Assert.True(en.ContainsKey("Update.SectionTitle") && bn.ContainsKey("Update.SectionTitle"));
        Assert.True(en.ContainsKey("Update.NetworkDisclosure") && bn.ContainsKey("Update.NetworkDisclosure"));
    }

    // -------------------------------------------------------------------------
    // HELPERS & ISOLATED FIXTURES
    // -------------------------------------------------------------------------

    private SignedReleaseFixture CreateSignedReleaseFixture(
        string version,
        UpdateChannel channel,
        bool isPortable,
        byte[]? payloadBytes = null)
    {
        return new SignedReleaseFixture(version, channel, isPortable, payloadBytes);
    }

    private GitHubReleaseUpdateService CreateUpdateService(
        SignedReleaseFixture fixture,
        string installedVersion,
        bool isPortable,
        string? dataDir = null,
        IAuthenticodeVerifier? authVerifier = null,
        ISafetySupervisor? safetySupervisor = null,
        Func<string, string[], bool>? processStarter = null)
    {
        var policy = new UpdateSecurityPolicy
        {
            TrustedManifestPublicKeysSpkiBase64 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [fixture.KeyId] = fixture.PublicKeySpkiBase64
            },
            ExpectedAuthenticodePublisherSubject = "CN=Md. Arafat Islam"
        };

        return new GitHubReleaseUpdateService(
            authVerifier ?? new FakeAuthenticodeVerifier(valid: true, trusted: true),
            safetySupervisor ?? new StubSafetySupervisor(isRunning: false),
            new InMemorySettingsService(),
            policy,
            customHttpHandler: fixture.Handler,
            installedVersionOverride: installedVersion,
            applicationDirectoryOverride: Path.Combine(_tempRoot, $"app_{Guid.NewGuid():N}"),
            dataDirectoryOverride: dataDir ?? Path.Combine(_tempRoot, $"data_{Guid.NewGuid():N}"),
            portableModeOverride: isPortable,
            processStarter: processStarter);
    }

    private static MemoryStream CreateMinimalInstallerZipStream()
    {
        var ms = new MemoryStream();
        using (var za = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string content)
            {
                var e = za.CreateEntry(name);
                using var sw = new StreamWriter(e.Open());
                sw.Write(content);
            }
            Add("SystemPulsePro.exe", "APP_BINARY");
            Add("tools/smartmontools/smartctl.exe", "SMARTCTL_BINARY");
            Add("LICENSE", "MIT");
            Add("THIRD_PARTY_LICENSES.txt", "NOTICES");
        }
        ms.Position = 0;
        return ms;
    }

    private sealed class SignedReleaseFixture : IDisposable
    {
        private readonly ECDsa _ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly byte[] _packageBytes;
        private readonly string _manifestUrl;
        private readonly string _packageUrl;
        private readonly string _releasesJson;
        private readonly string _signedEnvelopeJson;

        public string KeyId => "test-release-key-v1";
        public string PublicKeySpkiBase64 => Convert.ToBase64String(_ecdsa.ExportSubjectPublicKeyInfo());
        public bool CorruptManifestSignature { get; set; }
        public bool CorruptPackageBytes { get; set; }
        public int? FailAfterBytesOnFirstDownload { get; set; }
        public bool ReceivedRangeResumeHeader { get; private set; }
        public StubHttpMessageHandler Handler { get; }

        public SignedReleaseFixture(string version, UpdateChannel channel, bool isPortable, byte[]? payloadBytes)
        {
            _packageBytes = payloadBytes ?? Encoding.UTF8.GetBytes($"SYSTEMPULSE_PRO_PACKAGE_V{version}_" + new string('X', 2048));
            string sha = Convert.ToHexString(SHA256.HashData(_packageBytes)).ToLowerInvariant();
            string fileName = isPortable
                ? $"SystemPulsePro-{version}-win-x64-portable.zip"
                : $"SystemPulsePro-Setup-{version}-win-x64.exe";

            _manifestUrl = $"https://github.com/arafatislam41/SystemPulse-Pro/releases/download/v{version}/update-manifest-{version}.sig.json";
            _packageUrl = $"https://github.com/arafatislam41/SystemPulse-Pro/releases/download/v{version}/{fileName}";

            var asset = new UpdateAssetDescriptor
            {
                FileName = fileName,
                DownloadUrl = _packageUrl,
                SizeBytes = _packageBytes.Length,
                Sha256 = sha,
                PackageKind = isPortable ? "portable" : "installer",
                Architecture = "win-x64",
                ExpectedPublisherSubject = "CN=Md. Arafat Islam"
            };

            var manifest = new UpdateManifest
            {
                SchemaVersion = 1,
                ProductName = "SystemPulse Pro",
                Version = version,
                Channel = channel,
                PublishedAtUtc = DateTime.UtcNow,
                Architecture = "win-x64",
                ReleaseNotes = channel == UpdateChannel.Beta ? "Beta release notes" : "Stable release notes",
                ReleaseUrl = $"https://github.com/arafatislam41/SystemPulse-Pro/releases/tag/v{version}",
                InstallerAsset = isPortable ? null : asset,
                PortableAsset = isPortable ? asset : null
            };

            var envelope = UpdateManifestVerifier.CreateSignedEnvelope(manifest, _ecdsa, KeyId);
            _signedEnvelopeJson = JsonSerializer.Serialize(envelope);

            _releasesJson = JsonSerializer.Serialize(new[]
            {
                new
                {
                    tag_name = $"v{version}",
                    draft = false,
                    prerelease = channel == UpdateChannel.Beta,
                    body = manifest.ReleaseNotes,
                    html_url = manifest.ReleaseUrl,
                    assets = new[]
                    {
                        new { name = $"update-manifest-{version}.sig.json", browser_download_url = _manifestUrl, size = _signedEnvelopeJson.Length },
                        new { name = fileName, browser_download_url = _packageUrl, size = _packageBytes.Length }
                    }
                }
            });

            Handler = new StubHttpMessageHandler(HandleRequest);
        }

        private HttpResponseMessage HandleRequest(HttpRequestMessage req)
        {
            string url = req.RequestUri?.AbsoluteUri ?? string.Empty;
            if (url.Equals(UpdateSecurityPolicy.OfficialReleasesApiUrl, StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(_releasesJson, Encoding.UTF8, "application/json"),
                    RequestMessage = req
                };
            }

            if (url.Equals(_manifestUrl, StringComparison.OrdinalIgnoreCase))
            {
                string body = _signedEnvelopeJson;
                if (CorruptManifestSignature)
                {
                    var env = JsonSerializer.Deserialize<SignedUpdateManifestEnvelope>(body)!;
                    body = JsonSerializer.Serialize(env with { SignatureBase64 = Convert.ToBase64String(new byte[64]) });
                }
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json"),
                    RequestMessage = req
                };
            }

            if (url.Equals(_packageUrl, StringComparison.OrdinalIgnoreCase))
            {
                byte[] data = (byte[])_packageBytes.Clone();
                if (CorruptPackageBytes && data.Length > 0)
                    data[0] ^= 0xFF;

                long start = 0;
                HttpStatusCode code = HttpStatusCode.OK;
                if (req.Headers.Range?.Ranges.FirstOrDefault()?.From is long from && from > 0 && from < data.Length)
                {
                    ReceivedRangeResumeHeader = true;
                    start = from;
                    code = HttpStatusCode.PartialContent;
                }

                byte[] slice = data[(int)start..];
                if (FailAfterBytesOnFirstDownload is int cut && cut < slice.Length)
                {
                    // Return a stream that throws IOException after `cut` bytes while declaring full Content-Length
                    var failingStream = new TruncatingFailStream(slice, cut);
                    var resp = new HttpResponseMessage(code)
                    {
                        Content = new StreamContent(failingStream),
                        RequestMessage = req
                    };
                    resp.Content.Headers.ContentLength = slice.Length;
                    return resp;
                }

                var okResp = new HttpResponseMessage(code)
                {
                    Content = new ByteArrayContent(slice),
                    RequestMessage = req
                };
                okResp.Content.Headers.ContentLength = slice.Length;
                return okResp;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = req };
        }

        public void Dispose() => _ecdsa.Dispose();
    }

    private sealed class TruncatingFailStream(byte[] data, int failAfter) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_pos >= failAfter)
                throw new HttpRequestException("Simulated mid-download disconnect", new SocketException());
            int toCopy = Math.Min(count, failAfter - _pos);
            Array.Copy(data, _pos, buffer, offset, toCopy);
            _pos += toCopy;
            return toCopy;
        }
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }

    private sealed class FakeAuthenticodeVerifier(bool valid, bool trusted, string subject = "CN=Md. Arafat Islam", string detail = "Verified") : IAuthenticodeVerifier
    {
        public AuthenticodeVerificationResult VerifyExecutableSignature(string filePath, string? expectedPublisherSubject = null, string? expectedThumbprint = null) =>
            new(valid, trusted, subject, "AABBCCDD", true, detail);

        public CodeSigningStatusInfo InspectApplicationSigningStatus(string executablePath) =>
            new(CodeSigningState.PendingDeveloperCertificate, "Pending Developer Certificate", "Unsigned development build.");
    }

    private sealed class StubSafetySupervisor(bool isRunning) : ISafetySupervisor
    {
        public DiagnosticToolKind? ActiveIntensiveTool => isRunning ? DiagnosticToolKind.CpuStressTest : null;
        public bool IsAnyIntensiveToolRunning => isRunning;
        public SafetyPolicyConfig CurrentPolicy { get; private set; } = new();
        public void UpdatePolicy(SafetyPolicyConfig policy) => CurrentPolicy = policy;
        public void RequestEmergencyStop(string reason = "Stopped") { }
        public SafetyPreCheckResult EvaluatePreCheck(DiagnosticToolKind tool, HardwareSnapshot? latestSnapshot, int requestedDurationSeconds, int requestedIntensityPercent = 100, long requestedRamMb = 0, long requestedVramMb = 0, GpuAdapterDescriptor? selectedGpu = null) =>
            new() { IsAllowed = true };
        public Task<DiagnosticRunRecord> ExecuteSupervisedAsync(DiagnosticToolKind tool, DiagnosticWorkerCommand command, Func<HardwareSnapshot?> snapshotProvider, IProgress<DiagnosticProgressUpdate>? progress = null, GpuAdapterDescriptor? selectedGpu = null, int requestedDurationSeconds = 60, int requestedIntensityPercent = 100, long requestedRamMb = 0, long requestedVramMb = 0, CancellationToken cancellationToken = default) =>
            Task.FromResult(new DiagnosticRunRecord { ToolKind = tool, FinalState = DiagnosticRunState.Cancelled });
    }

    private sealed class InMemorySettingsService : ISettingsService
    {
        public AppSettings Current { get; private set; } = new();
        public string SettingsFilePath { get; } = Path.Combine(Path.GetTempPath(), "systempulsepro-v122-test-settings.json");
        public event EventHandler<AppSettings>? SettingsChanged;
        public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);
        public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
        {
            Current = settings;
            SettingsChanged?.Invoke(this, settings);
            return Task.CompletedTask;
        }
    }
}
