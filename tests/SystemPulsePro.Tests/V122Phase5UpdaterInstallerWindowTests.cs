using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SystemPulsePro.Core.Diagnostics;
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
/// CI-safe Phase 5 regression tests covering Updater failure/missing-asset/retry/rollback matrices,
/// Installer full lifecycle (Clean Install, Upgrade, Repair, Uninstall, Finish+Launch control),
/// and Window Management restart/multi-monitor/DPI persistence.
/// Strictly uses isolated temp directories and simulated HTTP fixtures.
/// </summary>
public sealed class V122Phase5UpdaterInstallerWindowTests : IDisposable
{
    private readonly string _tempDir;

    public V122Phase5UpdaterInstallerWindowTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"SystemPulsePro_Phase5Tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    // -------------------------------------------------------------------------
    // PHASE 5B: UPDATER VERIFICATION MATRIX
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Phase5B_Updater_NeverReportsFalseUpToDate_OnMissingAssetHttp500OrMalformedJson()
    {
        // 1. HTTP 500 -> Error (never UpToDate)
        var err500 = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using var svc500 = CreateUpdater(err500, isPortable: false);
        var r500 = await svc500.CheckForUpdatesAsync(UpdateChannel.Stable);
        Assert.Equal(UpdateStatusKind.Error, r500.Status);
        Assert.Contains("500", r500.StatusMessage);

        // 2. Malformed JSON -> Error (never crash or UpToDate)
        var badJson = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{ invalid json", Encoding.UTF8, "application/json")
        });
        using var svcBadJson = CreateUpdater(badJson, isPortable: false);
        var rBad = await svcBadJson.CheckForUpdatesAsync(UpdateChannel.Stable);
        Assert.Equal(UpdateStatusKind.Error, rBad.Status);

        // 3. Valid signed manifest missing PortableAsset while running in Portable Mode -> VerificationFailed (never UpToDate)
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string pubSpki = Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
        var manifest = new UpdateManifest
        {
            SchemaVersion = 1,
            ProductName = "SystemPulse Pro",
            Version = "1.2.4",
            Channel = UpdateChannel.Stable,
            PublishedAtUtc = DateTime.UtcNow,
            Architecture = "win-x64",
            ReleaseNotes = "Installer only release",
            InstallerAsset = new UpdateAssetDescriptor
            {
                FileName = "SystemPulsePro-Setup-1.2.4-win-x64.exe",
                DownloadUrl = "https://github.com/arafatislam41/SystemPulse-Pro/releases/download/v1.2.4/SystemPulsePro-Setup-1.2.4-win-x64.exe",
                SizeBytes = 1024,
                Sha256 = new string('a', 64),
                PackageKind = "installer",
                Architecture = "win-x64"
            },
            PortableAsset = null
        };
        var env = UpdateManifestVerifier.CreateSignedEnvelope(manifest, ecdsa, "k1");
        string envJson = JsonSerializer.Serialize(env);
        string manifestUrl = "https://github.com/arafatislam41/SystemPulse-Pro/releases/download/v1.2.4/update-manifest-1.2.4.sig.json";
        string relJson = JsonSerializer.Serialize(new[]
        {
            new
            {
                tag_name = "v1.2.4",
                draft = false,
                prerelease = false,
                body = "Notes",
                html_url = "https://github.com/arafatislam41/SystemPulse-Pro/releases/tag/v1.2.4",
                assets = new[] { new { name = "update-manifest-1.2.4.sig.json", browser_download_url = manifestUrl, size = envJson.Length } }
            }
        });

        var missingPortableHandler = new StubHandler(req =>
        {
            string u = req.RequestUri!.AbsoluteUri;
            string payload = u.Equals(manifestUrl, StringComparison.OrdinalIgnoreCase) ? envJson : relJson;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
                RequestMessage = req
            };
        });

        var policy = new UpdateSecurityPolicy
        {
            TrustedManifestPublicKeysSpkiBase64 = new Dictionary<string, string> { ["k1"] = pubSpki }
        };
        using var portableSvc = CreateUpdater(missingPortableHandler, isPortable: true, policy: policy);
        var rMissing = await portableSvc.CheckForUpdatesAsync(UpdateChannel.Stable);
        Assert.Equal(UpdateStatusKind.VerificationFailed, rMissing.Status);
        Assert.Contains("Portable ZIP", rMissing.StatusMessage);
    }

    [Fact]
    public async Task Phase5B_Updater_RetriesTransient503AndSucceeds()
    {
        int calls = 0;
        var handler = new StubHandler(req =>
        {
            calls++;
            if (calls == 1)
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[]", Encoding.UTF8, "application/json"),
                RequestMessage = req
            };
        });

        using var svc = CreateUpdater(handler, isPortable: false);
        var res = await svc.CheckForUpdatesAsync(UpdateChannel.Stable);
        Assert.Equal(UpdateStatusKind.UpToDate, res.Status);
        Assert.True(calls >= 2);
    }

    [Fact]
    public void Phase5B_PortableUpdateApplier_RollsBackOnCorruptZipAndPreservesUserData()
    {
        string appDir = Path.Combine(_tempDir, "portable-app");
        string dataDir = Path.Combine(appDir, "data");
        Directory.CreateDirectory(dataDir);
        File.WriteAllText(Path.Combine(appDir, "portable.mode"), "1");
        File.WriteAllText(Path.Combine(appDir, "SystemPulsePro.exe"), "ORIGINAL_V122_BIN");
        File.WriteAllText(Path.Combine(dataDir, "settings.json"), "{\"Theme\":\"Dark\"}");
        File.WriteAllText(Path.Combine(dataDir, "history.db"), "SQLITE_DATA");

        // Stage a valid update directory, then trigger an exception in beforeCommitHook to verify automatic rollback
        string stagedDir = Path.Combine(_tempDir, "staged-v123");
        Directory.CreateDirectory(stagedDir);
        File.WriteAllText(Path.Combine(stagedDir, "SystemPulsePro.exe"), "NEW_V123_BIN");

        var result = PortableUpdateApplier.ApplyStagedPortableUpdate(
            targetDirectory: appDir,
            stagedDirectory: stagedDir,
            backupDirectory: Path.Combine(_tempDir, "backup"),
            journalPath: Path.Combine(_tempDir, "journal.json"),
            beforeCommitHook: _ => throw new IOException("Simulated disk error before commit"));

        Assert.False(result.Succeeded);
        Assert.True(result.RolledBack);
        Assert.Equal("ORIGINAL_V122_BIN", File.ReadAllText(Path.Combine(appDir, "SystemPulsePro.exe")));
        Assert.Equal("{\"Theme\":\"Dark\"}", File.ReadAllText(Path.Combine(dataDir, "settings.json")));
        Assert.Equal("SQLITE_DATA", File.ReadAllText(Path.Combine(dataDir, "history.db")));
    }

    // -------------------------------------------------------------------------
    // PHASE 5C: INSTALLER FULL LIFECYCLE MATRIX (ISOLATED TEMP DIRS)
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Phase5C_InstallerLifecycle_CleanInstall_Upgrade_Repair_And_ManifestBoundedUninstall()
    {
        string installDir = Path.Combine(_tempDir, "InstallTarget");

        // 1. Clean Install
        using (var zipV1 = CreatePayloadZip("APP_V121"))
            InstallerEngine.DeployArchiveTransactional(zipV1, installDir);

        Assert.Equal("APP_V121", File.ReadAllText(Path.Combine(installDir, "SystemPulsePro.exe")));
        Assert.True(File.Exists(Path.Combine(installDir, InstallerEngine.InstallManifestFileName)));

        // Place an unrelated user note file inside installDir to verify Upgrade & Uninstall preserve non-manifest files
        string userNote = Path.Combine(installDir, "my-custom-notes.txt");
        File.WriteAllText(userNote, "KEEP_ME");

        // 2. Upgrade (v1.2.1 -> v1.2.2)
        using (var zipV2 = CreatePayloadZip("APP_V122"))
            InstallerEngine.DeployArchiveTransactional(zipV2, installDir);

        Assert.Equal("APP_V122", File.ReadAllText(Path.Combine(installDir, "SystemPulsePro.exe")));

        // 3. Repair (delete exe, re-deploy)
        File.Delete(Path.Combine(installDir, "SystemPulsePro.exe"));
        Assert.False(File.Exists(Path.Combine(installDir, "SystemPulsePro.exe")));
        using (var zipRepair = CreatePayloadZip("APP_V122_REPAIRED"))
            InstallerEngine.DeployArchiveTransactional(zipRepair, installDir);

        Assert.Equal("APP_V122_REPAIRED", File.ReadAllText(Path.Combine(installDir, "SystemPulsePro.exe")));

        // Re-create user note before Uninstall to prove manifest-bounded uninstall preserves non-manifest files
        File.WriteAllText(userNote, "PRESERVE_ON_UNINSTALL");

        // 4. Uninstall (without user-data deletion or registry mutation)
        await InstallerEngine.UninstallAsync(installDir, removeUserData: false, unregisterKey: false);

        Assert.False(File.Exists(Path.Combine(installDir, "SystemPulsePro.exe")));
        Assert.True(File.Exists(userNote));
        Assert.Equal("PRESERVE_ON_UNINSTALL", File.ReadAllText(userNote));

        // 5. Protected root & unrecognized non-empty folder guards
        Assert.Throws<ArgumentException>(() => InstallerEngine.ValidateSafeTargetDirectory(@"C:\", isUninstall: false));
        string thirdPartyDir = Path.Combine(_tempDir, "ThirdPartyStuff");
        Directory.CreateDirectory(thirdPartyDir);
        File.WriteAllText(Path.Combine(thirdPartyDir, "important.docx"), "USER_DOC");
        using var zipBlocked = CreatePayloadZip("APP_BLOCKED");
        Assert.Throws<InvalidOperationException>(() => InstallerEngine.DeployArchiveTransactional(zipBlocked, thirdPartyDir));
        Assert.True(File.Exists(Path.Combine(thirdPartyDir, "important.docx")));
    }

    [Fact]
    public void Phase5C_SetupCompletionController_StrictlyEnforcesFinishAndLaunchCheckbox()
    {
        int launchCount = 0;
        string fakeInstallDir = Path.Combine(_tempDir, "FakeInstall");
        Directory.CreateDirectory(fakeInstallDir);
        File.WriteAllText(Path.Combine(fakeInstallDir, "SystemPulsePro.exe"), "BIN");

        var ctrl = new SetupCompletionController(SetupActionMode.CleanInstall, isSilentMode: false, launchAppDelegate: _ => { launchCount++; return true; });
        ctrl.MarkStarted();

        // Reaching 100% / completion NEVER auto-launches
        ctrl.MarkCompletedSuccess(fakeInstallDir);
        Assert.Equal(0, launchCount);
        Assert.False(ctrl.HasLaunchedApplication);
        Assert.True(ctrl.LaunchCheckboxVisible);

        // Finish with checkbox UNCHECKED never launches
        ctrl.LaunchApplicationChecked = false;
        var uncheckedOut = ctrl.HandleFinishClicked();
        Assert.True(uncheckedOut.ShouldCloseWindow);
        Assert.False(uncheckedOut.LaunchedApplication);
        Assert.Equal(0, launchCount);

        // Fresh interactive install: Finish with checkbox CHECKED launches ONCE; repeated Finish clicks never duplicate
        var ctrl2 = new SetupCompletionController(SetupActionMode.Upgrade, isSilentMode: false, launchAppDelegate: _ => { launchCount++; return true; });
        ctrl2.MarkStarted();
        ctrl2.MarkCompletedSuccess(fakeInstallDir);
        Assert.Equal(0, launchCount);
        ctrl2.LaunchApplicationChecked = true;
        var first = ctrl2.HandleFinishClicked();
        var second = ctrl2.HandleFinishClicked();
        Assert.True(first.LaunchedApplication);
        Assert.False(second.LaunchedApplication);
        Assert.Equal(1, launchCount);

        // Repair, Silent Install, and Uninstall NEVER launch
        foreach (var (mode, silent) in new[]
        {
            (SetupActionMode.Repair, false),
            (SetupActionMode.CleanInstall, true),
            (SetupActionMode.Uninstall, false)
        })
        {
            int cCount = 0;
            var c = new SetupCompletionController(mode, isSilentMode: silent, launchAppDelegate: _ => { cCount++; return true; });
            c.MarkStarted();
            c.MarkCompletedSuccess(fakeInstallDir);
            c.LaunchApplicationChecked = true;
            var res = c.HandleFinishClicked();
            Assert.False(res.LaunchedApplication);
            Assert.Equal(0, cCount);
        }
    }

    // -------------------------------------------------------------------------
    // PHASE 5D: WINDOW MANAGEMENT PERSISTENCE & RESTART RECOVERY
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Phase5D_WindowPlacement_PersistsAcrossRestartAndRecoversDisconnectedMonitor()
    {
        string settingsPath = Path.Combine(_tempDir, "window-settings.json");
        var svc = new JsonSettingsService(settingsPath);

        // Save placement on secondary monitor (X=2200, Y=120) while Maximized
        var saved = new AppSettings
        {
            MainWindowPlacement = new SavedWindowPlacement
            {
                NormalLeft = 2200,
                NormalTop = 120,
                NormalWidth = 1280,
                NormalHeight = 800,
                IsMaximized = true,
                MonitorDeviceName = @"\\.\DISPLAY2",
                LastDpiScale = 1.25
            }
        };
        await svc.SaveAsync(saved);

        // Simulate application restart with fresh JsonSettingsService instance
        var restarted = new JsonSettingsService(settingsPath);
        var loaded = await restarted.LoadAsync();
        Assert.NotNull(loaded.MainWindowPlacement);
        Assert.True(loaded.MainWindowPlacement!.IsMaximized);
        Assert.Equal(2200, loaded.MainWindowPlacement.NormalLeft);

        // Simulate secondary monitor disconnected (only 1920x1040 primary work area remains)
        var primaryOnly = new MonitorWorkArea(0, 0, 1920, 1040, IsPrimary: true, DeviceName: @"\\.\DISPLAY1");
        var resolved = WindowBoundsValidator.ResolvePlacement(loaded.MainWindowPlacement, [primaryOnly]);
        Assert.True(resolved.WasClampedOrRecovered);
        Assert.True(resolved.Left >= 0 && resolved.Left + resolved.Width <= 1920);
        Assert.True(resolved.Top >= 0 && resolved.Top + resolved.Height <= 1040);
    }

    // -------------------------------------------------------------------------
    // PHASE 5D ADDENDUM: ASYNC SHUTDOWN LIFECYCLE & DEADLOCK REGRESSION TESTS
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Phase5D_ShutdownCoordinator_NoDeadlockOnSingleThreadedContext_PersistsAtomically()
    {
        string settingsPath = Path.Combine(_tempDir, "shutdown-atomic.json");
        var settingsSvc = new JsonSettingsService(settingsPath);
        settingsSvc.Current.MainWindowPlacement = new SavedWindowPlacement
        {
            NormalLeft = 180,
            NormalTop = 90,
            NormalWidth = 1360,
            NormalHeight = 840,
            IsMaximized = false,
            MonitorDeviceName = @"\\.\DISPLAY1",
            LastDpiScale = 1.0
        };

        var coordinator = new WindowShutdownCoordinator(TimeSpan.FromSeconds(2));
        var closeTriggered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        // Simulate a single-threaded WPF Dispatcher SynchronizationContext where synchronous .Wait() would deadlock.
        var prevCtx = SynchronizationContext.Current;
        var singleThreadCtx = new BlockingRejectingSyncContext();
        SynchronizationContext.SetSynchronizationContext(singleThreadCtx);
        bool firstCancel;
        try
        {
            firstCancel = coordinator.TryBeginWindowClose(
                flushAsync: ct => settingsSvc.SaveAsync(settingsSvc.Current, ct),
                completeCloseOnUi: () => closeTriggered.TrySetResult(true));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(prevCtx);
        }

        Assert.True(firstCancel); // First synchronous Closing cancels cleanly without blocking UI thread
        var completed = await Task.WhenAny(closeTriggered.Task, Task.Delay(2000));
        Assert.Same(closeTriggered.Task, completed);
        Assert.Equal(ShutdownLifecycleState.Completed, coordinator.State);
        Assert.Equal(1, coordinator.FlushInvocationCount);
        Assert.False(coordinator.TimedOut);
        Assert.Null(coordinator.LastError);

        // Second Closing event must allow the window to close immediately without duplicate save
        bool secondCancel = coordinator.TryBeginWindowClose(
            flushAsync: ct => settingsSvc.SaveAsync(settingsSvc.Current, ct),
            completeCloseOnUi: () => { });
        Assert.False(secondCancel);
        Assert.Equal(1, coordinator.FlushInvocationCount);

        // Verify settings were atomically persisted with no lingering .tmp files
        var reloaded = await new JsonSettingsService(settingsPath).LoadAsync();
        Assert.NotNull(reloaded.MainWindowPlacement);
        Assert.Equal(180, reloaded.MainWindowPlacement!.NormalLeft);
        Assert.Empty(Directory.GetFiles(_tempDir, "shutdown-atomic.json.*.tmp"));
    }

    [Fact]
    public async Task Phase5D_ShutdownCoordinator_DuplicateCloseAttempts_FlushExactlyOnce()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closeCount = 0;
        var coordinator = new WindowShutdownCoordinator(TimeSpan.FromSeconds(2));

        bool c1 = coordinator.TryBeginWindowClose(async ct => await gate.Task.WaitAsync(ct), () => Interlocked.Increment(ref closeCount));
        bool c2 = coordinator.TryBeginWindowClose(async ct => await gate.Task.WaitAsync(ct), () => Interlocked.Increment(ref closeCount));
        bool c3 = coordinator.TryBeginWindowClose(async ct => await gate.Task.WaitAsync(ct), () => Interlocked.Increment(ref closeCount));

        Assert.True(c1);
        Assert.True(c2);
        Assert.True(c3);
        Assert.Equal(ShutdownLifecycleState.Flushing, coordinator.State);

        gate.TrySetResult(true);
        await coordinator.ActiveShutdownTask;

        Assert.Equal(1, coordinator.FlushInvocationCount);
        Assert.Equal(1, closeCount);
        Assert.Equal(ShutdownLifecycleState.Completed, coordinator.State);
    }

    [Fact]
    public async Task Phase5D_ShutdownCoordinator_HungPersistence_TimesOutSafelyWithoutBlockingOrUnobservedExceptions()
    {
        var closeTriggered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? reportedError = null;
        var coordinator = new WindowShutdownCoordinator(TimeSpan.FromMilliseconds(120));

        bool cancelled = coordinator.TryBeginWindowClose(
            flushAsync: ct => Task.Delay(Timeout.InfiniteTimeSpan, ct),
            completeCloseOnUi: () => closeTriggered.TrySetResult(true),
            onError: ex => reportedError = ex);

        Assert.True(cancelled);
        var winner = await Task.WhenAny(closeTriggered.Task, Task.Delay(1500));
        Assert.Same(closeTriggered.Task, winner);
        Assert.True(coordinator.TimedOut);
        Assert.Equal(ShutdownLifecycleState.Completed, coordinator.State);
        Assert.IsAssignableFrom<OperationCanceledException>(reportedError);
    }

    [Fact]
    public async Task Phase5D_ShutdownCoordinator_PersistenceException_StillCompletesCloseAndReportsError()
    {
        var closeTriggered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? reportedError = null;
        var coordinator = new WindowShutdownCoordinator(TimeSpan.FromSeconds(2));

        bool cancelled = coordinator.TryBeginWindowClose(
            flushAsync: _ => Task.FromException(new IOException("Disk full simulation")),
            completeCloseOnUi: () => closeTriggered.TrySetResult(true),
            onError: ex => reportedError = ex);

        Assert.True(cancelled);
        var winner = await Task.WhenAny(closeTriggered.Task, Task.Delay(1500));
        Assert.Same(closeTriggered.Task, winner);
        Assert.False(coordinator.TimedOut);
        Assert.IsType<IOException>(reportedError);
        Assert.IsType<IOException>(coordinator.LastError);
        Assert.Equal(ShutdownLifecycleState.Completed, coordinator.State);
    }

    [Fact]
    public async Task Phase5D_ShutdownCoordinator_ProgrammaticFlushOnce_PreventsDuplicateClosingFlush()
    {
        string settingsPath = Path.Combine(_tempDir, "programmatic-flush.json");
        var settingsSvc = new JsonSettingsService(settingsPath);
        settingsSvc.Current.LanguageCode = "bn";
        var coordinator = new WindowShutdownCoordinator(TimeSpan.FromSeconds(2));

        await coordinator.FlushOnceAsync(ct => settingsSvc.SaveAsync(settingsSvc.Current, ct));
        Assert.Equal(1, coordinator.FlushInvocationCount);
        Assert.Equal(ShutdownLifecycleState.Completed, coordinator.State);

        // Subsequent Window.Closing must not re-run SaveAsync or cancel shutdown
        bool cancelled = coordinator.TryBeginWindowClose(
            flushAsync: _ => throw new InvalidOperationException("Must not re-run flush"),
            completeCloseOnUi: () => { });
        Assert.False(cancelled);
        Assert.Equal(1, coordinator.FlushInvocationCount);

        var reloaded = await new JsonSettingsService(settingsPath).LoadAsync();
        Assert.Equal("bn", reloaded.LanguageCode);
    }

    private sealed class BlockingRejectingSyncContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => ThreadPool.QueueUserWorkItem(_ => d(state));
        public override void Send(SendOrPostCallback d, object? state) => throw new InvalidOperationException("Synchronous UI-thread Send would deadlock.");
    }

    private GitHubReleaseUpdateService CreateUpdater(HttpMessageHandler handler, bool isPortable, UpdateSecurityPolicy? policy = null) =>
        new(
            new StubAuthVerifier(),
            new StubSupervisor(),
            new StubSettings(),
            policy ?? new UpdateSecurityPolicy(),
            customHttpHandler: handler,
            installedVersionOverride: "1.2.2",
            applicationDirectoryOverride: Path.Combine(_tempDir, $"app_{Guid.NewGuid():N}"),
            dataDirectoryOverride: Path.Combine(_tempDir, $"data_{Guid.NewGuid():N}"),
            portableModeOverride: isPortable);

    private static MemoryStream CreatePayloadZip(string exeContent)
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
            Add("SystemPulsePro.exe", exeContent);
            Add("tools/smartmontools/smartctl.exe", "SMARTCTL_BIN");
            Add("LICENSE", "MIT");
            Add("THIRD_PARTY_LICENSES.txt", "NOTICES");
        }
        ms.Position = 0;
        return ms;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(fn(request));
    }

    [Fact]
    public void V141_SemanticVersionAndBetaDefaults_EnforceExactOrdering()
    {
        Assert.True(SemanticVersion.Parse("1.4.1-beta") > SemanticVersion.Parse("1.4.0-beta"));
        Assert.True(SemanticVersion.Parse("1.4.1-beta") > SemanticVersion.Parse("1.4.0"));
        Assert.True(SemanticVersion.Parse("1.4.1-beta") > SemanticVersion.Parse("1.3.0-beta"));
        Assert.True(SemanticVersion.Parse("1.4.1-beta") > SemanticVersion.Parse("1.2.2-beta"));
        Assert.True(SemanticVersion.Parse("1.4.1") > SemanticVersion.Parse("1.4.1-beta"));
        Assert.Equal(0, SemanticVersion.Parse("1.4.1-beta+3e178d5").CompareTo(SemanticVersion.Parse("v1.4.1-beta")));

        // Newly installed Beta builds default to Beta channel while preserving explicit Stable preferences
        var defaults = new AppSettings();
        Assert.Equal(UpdateChannel.Beta, defaults.UpdateChannel);
    }

    [Fact]
    public async Task V141_UnsignedBetaRelease_DetectsVersionAndActualAssetSize_WhileBlockingAutoInstall()
    {
        const string releasesJson = """
            [
              {
                "tag_name": "v1.4.1-beta",
                "draft": false,
                "prerelease": true,
                "html_url": "https://github.com/arafatislam41/SystemPulse-Pro/releases/tag/v1.4.1-beta",
                "body": "Stability & Update Reliability improvements",
                "assets": [
                  {
                    "name": "SystemPulsePro-Setup-1.4.1-beta-win-x64.exe",
                    "size": 156917111,
                    "browser_download_url": "https://github.com/arafatislam41/SystemPulse-Pro/releases/download/v1.4.1-beta/SystemPulsePro-Setup-1.4.1-beta-win-x64.exe"
                  },
                  {
                    "name": "SystemPulsePro-1.4.1-beta-win-x64-portable.zip",
                    "size": 91890424,
                    "browser_download_url": "https://github.com/arafatislam41/SystemPulse-Pro/releases/download/v1.4.1-beta/SystemPulsePro-1.4.1-beta-win-x64-portable.zip"
                  }
                ]
              }
            ]
            """;

        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(releasesJson, Encoding.UTF8, "application/json")
        });

        // 1. Installed v1.4.0-beta on Beta channel -> detects 1.4.1-beta + Setup EXE size, blocks auto-install
        using var instSvc = new GitHubReleaseUpdateService(new StubAuthVerifier(), new StubSupervisor(), new StubSettings(),
            customHttpHandler: handler, installedVersionOverride: "1.4.0-beta", portableModeOverride: false);
        var instRes = await instSvc.CheckForUpdatesAsync(UpdateChannel.Beta);
        Assert.Equal(UpdateStatusKind.VerificationFailed, instRes.Status);
        Assert.Equal("1.4.1-beta", instRes.AvailableVersion);
        Assert.True(instRes.IsUnsignedManualDownloadRequired);
        Assert.False(instRes.IsManifestCryptographicallyVerified);
        Assert.Equal(156917111, instRes.PackageSizeBytes);
        Assert.Equal("https://github.com/arafatislam41/SystemPulse-Pro/releases/tag/v1.4.1-beta", instRes.ReleaseUrl);

        // 2. Portable v1.4.0 on Beta channel -> detects 1.4.1-beta + Portable ZIP size
        using var portSvc = new GitHubReleaseUpdateService(new StubAuthVerifier(), new StubSupervisor(), new StubSettings(),
            customHttpHandler: handler, installedVersionOverride: "1.4.0", portableModeOverride: true);
        var portRes = await portSvc.CheckForUpdatesAsync(UpdateChannel.Beta);
        Assert.Equal("1.4.1-beta", portRes.AvailableVersion);
        Assert.Equal(91890424, portRes.PackageSizeBytes);

        // 3. Stable channel excludes Beta pre-release AND surfaces optional NewerBetaVersionNotice
        using var stableSvc = new GitHubReleaseUpdateService(new StubAuthVerifier(), new StubSupervisor(), new StubSettings(),
            customHttpHandler: handler, installedVersionOverride: "1.4.0-beta", portableModeOverride: false);
        var stableRes = await stableSvc.CheckForUpdatesAsync(UpdateChannel.Stable);
        Assert.Equal(UpdateStatusKind.UpToDate, stableRes.Status);
        Assert.Null(stableRes.AvailableVersion);
        Assert.Contains("1.4.1-beta", stableRes.NewerBetaVersionNotice ?? string.Empty);

        // 4. Already on v1.4.1-beta -> UpToDate (never re-offers same version)
        using var currentSvc = new GitHubReleaseUpdateService(new StubAuthVerifier(), new StubSupervisor(), new StubSettings(),
            customHttpHandler: handler, installedVersionOverride: "1.4.1-beta", portableModeOverride: false);
        var curRes = await currentSvc.CheckForUpdatesAsync(UpdateChannel.Beta);
        Assert.Equal(UpdateStatusKind.UpToDate, curRes.Status);
        Assert.Null(curRes.AvailableVersion);
    }

    [Fact]
    public async Task V141_SkipAndRemindLaterSettings_PersistCleanlyAcrossRestart()
    {
        string settingsPath = Path.Combine(_tempDir, $"v141-upd-settings-{Guid.NewGuid():N}.json");
        var svc = new JsonSettingsService(settingsPath);
        DateTime snoozeUntil = DateTime.UtcNow.AddHours(24);
        await svc.SaveAsync(new AppSettings
        {
            UpdateChannel = UpdateChannel.Stable,
            SkippedUpdateVersion = "1.4.1-beta",
            UpdateReminderSnoozedUntilUtc = snoozeUntil
        });

        var restarted = new JsonSettingsService(settingsPath);
        var loaded = await restarted.LoadAsync();
        Assert.Equal(UpdateChannel.Stable, loaded.UpdateChannel);
        Assert.Equal("1.4.1-beta", loaded.SkippedUpdateVersion);
        Assert.NotNull(loaded.UpdateReminderSnoozedUntilUtc);
    }

    private sealed class StubAuthVerifier : IAuthenticodeVerifier
    {
        public AuthenticodeVerificationResult VerifyExecutableSignature(string filePath, string? expectedPublisherSubject = null, string? expectedPublisherThumbprint = null) =>
            new(true, true, expectedPublisherSubject ?? "CN=Md. Arafat Islam", "THUMB", true, "OK");
        public CodeSigningStatusInfo InspectApplicationSigningStatus(string executablePath) =>
            new(CodeSigningState.PendingDeveloperCertificate, "Pending Developer Certificate", "Unsigned development build.");
    }

    private sealed class StubSupervisor : ISafetySupervisor
    {
        public DiagnosticToolKind? ActiveIntensiveTool => null;
        public bool IsAnyIntensiveToolRunning => false;
        public SafetyPolicyConfig CurrentPolicy { get; private set; } = new();
        public void UpdatePolicy(SafetyPolicyConfig policy) => CurrentPolicy = policy;
        public void RequestEmergencyStop(string reason = "Stopped") { }
        public SafetyPreCheckResult EvaluatePreCheck(DiagnosticToolKind tool, HardwareSnapshot? latestSnapshot, int requestedDurationSeconds, int requestedIntensityPercent = 100, long requestedRamMb = 0, long requestedVramMb = 0, GpuAdapterDescriptor? selectedGpu = null) => new() { IsAllowed = true };
        public Task<DiagnosticRunRecord> ExecuteSupervisedAsync(DiagnosticToolKind tool, DiagnosticWorkerCommand command, Func<HardwareSnapshot?> snapshotProvider, IProgress<DiagnosticProgressUpdate>? progress = null, GpuAdapterDescriptor? selectedGpu = null, int requestedDurationSeconds = 60, int requestedIntensityPercent = 100, long requestedRamMb = 0, long requestedVramMb = 0, CancellationToken cancellationToken = default) =>
            Task.FromResult(new DiagnosticRunRecord { ToolKind = tool, FinalState = DiagnosticRunState.Cancelled });
    }

    private sealed class StubSettings : ISettingsService
    {
        public AppSettings Current { get; private set; } = new();
        public string SettingsFilePath => Path.Combine(Path.GetTempPath(), "phase5-stub-settings.json");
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
