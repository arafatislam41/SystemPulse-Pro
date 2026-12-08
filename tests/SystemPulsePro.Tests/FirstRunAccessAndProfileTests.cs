using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Export;
using SystemPulsePro.Core.Localization;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;
using SystemPulsePro.Infrastructure.Persistence;
using SystemPulsePro.Infrastructure.System;
using SystemPulsePro.Setup;
using Xunit;

namespace SystemPulsePro.Tests;

/// <summary>
/// Regression tests for SystemPulse Pro v1.1.2:
/// - Dynamic privilege & hardware capability detection across all 6 header permission statuses
/// - Administrator approval, UAC cancellation, and safe elevated relaunch handoff
/// - Driver availability states (PawnIO running, missing, stopped, blocked, package verification)
/// - Session prompt dismissal ("Continue in Standard Mode") vs persisted "Don't Show Again"
/// - Suppression of promotional prompts when Advanced Mode is active & functioning
/// - Official Developer Profile metadata, affiliation distinction, privacy-safe mailto workflow, and EN/BN parity
/// </summary>
public sealed class FirstRunAccessAndProfileTests
{
    private sealed class FakePrivilegeService : ISystemPrivilegeService
    {
        public ElevationRelaunchOutcome NextRelaunchOutcome { get; set; } = ElevationRelaunchOutcome.LaunchedElevated;
        public PawnIoCompatibilityCheck NextCompat { get; set; } = new(true, "X64", null, "Windows x64 compatible.");
        public PawnIoVerificationResult NextVerify { get; set; } = new(true, @"C:\Temp\PawnIO_setup.exe", "ABCDEF1234", true, "namazso", "Verified signed package.");
        public PawnIoInstallResult NextInstall { get; set; } = new(true, false, 0, "Installed silently.");
        public PawnIoDriverState NextPostInstallState { get; set; } = PawnIoDriverState.RunningAccessible;

        public string? LastPreservedModuleKey { get; private set; }
        public string? LastPendingPawnIoPath { get; private set; }
        public int RelaunchCalls { get; private set; }
        public int SilentInstallCalls { get; private set; }
        public bool? LastAutomatedInstallFlag { get; private set; }

        public EnvironmentDiagnosticStatus GetDiagnosticStatus(AppSettings settings) =>
            new(false, true, true, @"tools\smartmontools\smartctl.exe", false, null, "history.db", "settings.json");

        public PawnIoDiagnosticInfo ProbePawnIoDiagnostics() =>
            new(NextPostInstallState, NextPostInstallState != PawnIoDriverState.NotInstalled,
                NextPostInstallState is PawnIoDriverState.RunningAccessible or PawnIoDriverState.RunningInsufficientPermissions,
                NextPostInstallState == PawnIoDriverState.RunningAccessible,
                NextPostInstallState == PawnIoDriverState.RunningAccessible ? "RUNNING" : "STOPPED",
                "2.2.0", null, null, "Test", "Test");

        public bool TryRelaunchAsAdministrator(string? preserveModuleKey = null) =>
            RelaunchAsAdministrator(preserveModuleKey, null) == ElevationRelaunchOutcome.LaunchedElevated;

        public ElevationRelaunchOutcome RelaunchAsAdministrator(string? preserveModuleKey = null, string? pendingVerifiedPawnIoPath = null)
        {
            RelaunchCalls++;
            LastPreservedModuleKey = preserveModuleKey;
            LastPendingPawnIoPath = pendingVerifiedPawnIoPath;
            return NextRelaunchOutcome;
        }

        public bool TryOpenOfficialUrl(string url) => true;
        public bool TryOpenMailto(string mailtoUri) => SystemPrivilegeService.IsSafeMailtoUri(mailtoUri);
        public bool TryLaunchApprovedInstaller(string installerPath) => false;
        public PawnIoCompatibilityCheck CheckPawnIoPlatformCompatibility() => NextCompat;
        public PawnIoVerificationResult VerifyPawnIoPackage(string installerPath, string? expectedSha256Hex = null) => NextVerify;
        public Task<PawnIoVerificationResult> DownloadAndVerifyOfficialPawnIoAsync(
            IProgress<PawnIoSetupProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            progress?.Report(new(PawnIoSetupStage.ObtainingPackage, 35, "Downloading..."));
            progress?.Report(new(PawnIoSetupStage.VerifyingPackage, 58, "Verifying..."));
            return Task.FromResult(NextVerify);
        }

        public Task<PawnIoInstallResult> LaunchVerifiedPawnIoInstallerAsync(
            string verifiedInstallerPath,
            bool automatedInstall = true,
            string? expectedSha256Hex = null,
            CancellationToken cancellationToken = default)
        {
            SilentInstallCalls++;
            LastAutomatedInstallFlag = automatedInstall;
            return Task.FromResult(NextInstall);
        }

        public Task<PawnIoDiagnosticInfo> WaitForPawnIoAccessibleAsync(
            bool requireDeviceHandle,
            TimeSpan timeout,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(ProbePawnIoDiagnostics());
    }

    [Fact]
    public async Task AdministratorApproval_SavesActivePageAndSettingsAndRelaunchesElevated()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"SPP_AdminApprove_{Guid.NewGuid():N}.json");
        try
        {
            var settingsSvc = new JsonSettingsService(tempFile);
            await settingsSvc.LoadAsync();
            var fakePriv = new FakePrivilegeService { NextRelaunchOutcome = ElevationRelaunchOutcome.LaunchedElevated };

            var outcome = await HardwareAccessWorkflow.RequestAdministratorElevationAsync(
                settingsSvc, fakePriv, activeModuleKey: "thermal", isAlreadyAdministrator: false);

            Assert.Equal(ElevationRelaunchOutcome.LaunchedElevated, outcome);
            Assert.Equal(1, fakePriv.RelaunchCalls);
            Assert.Equal("thermal", fakePriv.LastPreservedModuleKey);

            // Reload from disk to confirm active page & Advanced preference persisted for elevated handoff
            var reloaded = new JsonSettingsService(tempFile);
            await reloaded.LoadAsync();
            Assert.Equal("thermal", reloaded.Current.LastSelectedModuleKey);
            Assert.Equal(HardwareAccessMode.Advanced, reloaded.Current.PreferredAccessMode);

            // Already elevated must never trigger another relaunch
            var alreadyOutcome = await HardwareAccessWorkflow.RequestAdministratorElevationAsync(
                settingsSvc, fakePriv, activeModuleKey: "thermal", isAlreadyAdministrator: true);
            Assert.Equal(ElevationRelaunchOutcome.AlreadyElevated, alreadyOutcome);
            Assert.Equal(1, fakePriv.RelaunchCalls);
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    [Fact]
    public async Task UacCancellation_ContinuesNormallyInStandardModeWithoutForcingAdvancedPreference()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"SPP_UacCancel_{Guid.NewGuid():N}.json");
        try
        {
            var settingsSvc = new JsonSettingsService(tempFile);
            await settingsSvc.LoadAsync();
            settingsSvc.Current.PreferredAccessMode = HardwareAccessMode.Standard;
            await settingsSvc.SaveAsync(settingsSvc.Current);

            var fakePriv = new FakePrivilegeService { NextRelaunchOutcome = ElevationRelaunchOutcome.CancelledOrDenied };

            var outcome = await HardwareAccessWorkflow.RequestAdministratorElevationAsync(
                settingsSvc, fakePriv, activeModuleKey: "dashboard", isAlreadyAdministrator: false);

            Assert.Equal(ElevationRelaunchOutcome.CancelledOrDenied, outcome);
            Assert.Equal(1, fakePriv.RelaunchCalls);

            // Must remain cleanly in Standard Mode so repeated prompts are never triggered
            var reloaded = new JsonSettingsService(tempFile);
            await reloaded.LoadAsync();
            Assert.Equal(HardwareAccessMode.Standard, reloaded.Current.PreferredAccessMode);
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    [Fact]
    public async Task PromptDismissalVsDontShowAgain_PersistsCorrectlyAcrossRestarts()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"SPP_PromptPersist_{Guid.NewGuid():N}.json");
        try
        {
            var settingsSvc = new JsonSettingsService(tempFile);
            await settingsSvc.LoadAsync();

            var stdEval = HardwareAccessCapabilityEvaluator.Evaluate(
                CreateStandardSnapshot(),
                CreateEnv(isAdmin: false, pawnState: PawnIoDriverState.RunningInsufficientPermissions),
                settingsSvc.Current);

            // Clean first launch in Standard Mode -> auto-shows right-side access panel after Dashboard loads
            Assert.False(settingsSvc.Current.SuppressAdvancedAccessPrompt);
            Assert.True(HardwareAccessWorkflow.ShouldAutoShowAccessPanel(stdEval, settingsSvc.Current, dismissedInCurrentSession: false));

            // "Continue in Standard Mode" dismisses only for current session (does NOT persist Don't Show Again)
            await HardwareAccessWorkflow.DismissForSessionAsync(settingsSvc);
            Assert.False(settingsSvc.Current.SuppressAdvancedAccessPrompt);
            Assert.False(HardwareAccessWorkflow.ShouldAutoShowAccessPanel(stdEval, settingsSvc.Current, dismissedInCurrentSession: true));
            Assert.True(HardwareAccessWorkflow.ShouldAutoShowAccessPanel(stdEval, settingsSvc.Current, dismissedInCurrentSession: false));

            // "Don't Show Again" persists across restarts
            await HardwareAccessWorkflow.PersistDontShowAgainAsync(settingsSvc);
            Assert.True(settingsSvc.Current.SuppressAdvancedAccessPrompt);

            var reloaded = new JsonSettingsService(tempFile);
            await reloaded.LoadAsync();
            Assert.True(reloaded.Current.SuppressAdvancedAccessPrompt);
            Assert.False(HardwareAccessWorkflow.ShouldAutoShowAccessPanel(stdEval, reloaded.Current, dismissedInCurrentSession: false));
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    [Fact]
    public void PermissionStatusEvaluator_AccuratelyClassifiesAllSixHeaderStatusesAndDynamicCapabilities()
    {
        // 1. Standard Mode (default non-admin startup; available sensors stay Available, kernel sensors marked RequiresAdmin)
        var stdSnap = CreateStandardSnapshot();
        var stdEnv = CreateEnv(isAdmin: false, pawnState: PawnIoDriverState.RunningInsufficientPermissions);
        var stdEval = HardwareAccessCapabilityEvaluator.Evaluate(stdSnap, stdEnv, new AppSettings { PreferredAccessMode = HardwareAccessMode.Standard });
        Assert.Equal(PermissionStatusKind.StandardMode, stdEval.StatusKind);
        Assert.False(stdEval.IsAdvancedModeActiveAndFunctioning);
        Assert.Equal(CapabilityAccessState.Available, stdEval.StandardAccessCapabilities.Single(c => c.Key == "std.compute").State);
        Assert.Equal(CapabilityAccessState.Available, stdEval.StandardAccessCapabilities.Single(c => c.Key == "std.smart").State);
        Assert.Equal(CapabilityAccessState.RequiresAdmin, stdEval.AdvancedAccessCapabilities.Single(c => c.Key == "adv.cpu_temp").State);

        // 2. Advanced Mode Active (Admin + PawnIO RunningAccessible + core sensors active; NEVER shows promotional startup prompt)
        var advSnap = CreateAdvancedSnapshot();
        var advEnv = CreateEnv(isAdmin: true, pawnState: PawnIoDriverState.RunningAccessible);
        var advEval = HardwareAccessCapabilityEvaluator.Evaluate(advSnap, advEnv, new AppSettings { PreferredAccessMode = HardwareAccessMode.Advanced });
        Assert.Equal(PermissionStatusKind.AdvancedModeActive, advEval.StatusKind);
        Assert.True(advEval.IsAdvancedModeActiveAndFunctioning);
        Assert.False(HardwareAccessWorkflow.ShouldAutoShowAccessPanel(advEval, new AppSettings { SuppressAdvancedAccessPrompt = false }, dismissedInCurrentSession: false));
        Assert.Equal(CapabilityAccessState.Available, advEval.AdvancedAccessCapabilities.Single(c => c.Key == "adv.cpu_temp").State);
        Assert.Equal(CapabilityAccessState.Available, advEval.AdvancedAccessCapabilities.Single(c => c.Key == "adv.cpu_power").State);
        Assert.Equal(CapabilityAccessState.Available, advEval.AdvancedAccessCapabilities.Single(c => c.Key == "adv.fans").State);

        // 3. Administrator Access Required (non-admin when Advanced Mode requested or SMART permission denied)
        var adminReqEval = HardwareAccessCapabilityEvaluator.Evaluate(stdSnap, stdEnv, new AppSettings { PreferredAccessMode = HardwareAccessMode.Advanced });
        Assert.Equal(PermissionStatusKind.AdministratorAccessRequired, adminReqEval.StatusKind);

        // 4. Optional Driver Missing (Admin without PawnIO installed)
        var missingDriverEnv = CreateEnv(isAdmin: true, pawnState: PawnIoDriverState.NotInstalled);
        var missingDriverEval = HardwareAccessCapabilityEvaluator.Evaluate(stdSnap, missingDriverEnv, new AppSettings());
        Assert.Equal(PermissionStatusKind.OptionalDriverMissing, missingDriverEval.StatusKind);
        Assert.Equal(CapabilityAccessState.RequiresDriver, missingDriverEval.AdvancedAccessCapabilities.Single(c => c.Key == "adv.cpu_temp").State);

        // Also check non-admin + PawnIO missing -> items show RequiresAdminAndDriver honestly
        var nonAdminMissing = HardwareAccessCapabilityEvaluator.Evaluate(stdSnap, CreateEnv(isAdmin: false, pawnState: PawnIoDriverState.NotInstalled), new AppSettings());
        Assert.Equal(CapabilityAccessState.RequiresAdminAndDriver, nonAdminMissing.AdvancedAccessCapabilities.Single(c => c.Key == "adv.cpu_temp").State);

        // 5. Partial Hardware Access (Admin + PawnIO RunningAccessible, but sensor read failure / partial coverage)
        var partialSnap = advSnap with
        {
            Motherboard = new MotherboardMetrics { IsSuperIoDetected = true, Temperatures = [], Fans = [], Voltages = [] },
            SensorDiagnostics =
            [
                new SensorDiagnosticEntry("CPU", "CPU Package Temperature", "44.0 °C", SensorAvailabilityReason.Available, "OK", "None"),
                new SensorDiagnosticEntry("Motherboard", "SuperIO", "N/A", SensorAvailabilityReason.SensorReadFailure, "Read failure", "Retry")
            ]
        };
        var partialEval = HardwareAccessCapabilityEvaluator.Evaluate(partialSnap, advEnv, new AppSettings());
        Assert.Equal(PermissionStatusKind.PartialHardwareAccess, partialEval.StatusKind);
        Assert.Equal(CapabilityAccessState.HardwareDependent, partialEval.AdvancedAccessCapabilities.Single(c => c.Key == "adv.fans").State);

        // 6. Driver Blocked or Unavailable (PawnIO BlockedOrIncompatible)
        var blockedEnv = CreateEnv(isAdmin: true, pawnState: PawnIoDriverState.BlockedOrIncompatible);
        var blockedEval = HardwareAccessCapabilityEvaluator.Evaluate(stdSnap, blockedEnv, new AppSettings());
        Assert.Equal(PermissionStatusKind.DriverBlockedOrUnavailable, blockedEval.StatusKind);
        Assert.Equal(CapabilityAccessState.DriverBlocked, blockedEval.AdvancedAccessCapabilities.Single(c => c.Key == "adv.cpu_temp").State);
    }

    [Fact]
    public void ElevatedRelaunchArguments_PreservesPidPageAndPortableMode()
    {
        var standardArgs = HardwareAccessWorkflow.BuildRelaunchArguments(4321, "diagnostics", isPortableMode: false);
        Assert.Contains("--wait-for-pid 4321", standardArgs);
        Assert.Contains("--page \"diagnostics\"", standardArgs);
        Assert.DoesNotContain("--portable", standardArgs);

        var portableArgs = HardwareAccessWorkflow.BuildRelaunchArguments(9876, "about", isPortableMode: true);
        Assert.Contains("--wait-for-pid 9876", portableArgs);
        Assert.Contains("--page \"about\"", portableArgs);
        Assert.Contains("--portable", portableArgs);

        var handoffArgs = HardwareAccessWorkflow.BuildRelaunchArguments(5555, "dashboard", isPortableMode: false, pendingVerifiedPawnIoPath: @"C:\Temp\PawnIO_setup_2.2.0.exe");
        Assert.Contains("--wait-for-pid 5555", handoffArgs);
        Assert.Contains("--page \"dashboard\"", handoffArgs);
        Assert.Contains("--install-pawnio \"C:\\Temp\\PawnIO_setup_2.2.0.exe\"", handoffArgs);
    }

    [Fact]
    public async Task IntegratedPawnIoSetup_StandardUserObtainsVerifiesAndHandsOffViaSingleUac()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"SPP_IntPawnStd_{Guid.NewGuid():N}.json");
        try
        {
            var settingsSvc = new JsonSettingsService(tempFile);
            await settingsSvc.LoadAsync();
            var fakePriv = new FakePrivilegeService { NextRelaunchOutcome = ElevationRelaunchOutcome.LaunchedElevated };
            var stages = new List<PawnIoSetupStage>();
            var progress = new Progress<PawnIoSetupProgress>(p => stages.Add(p.Stage));

            var result = await HardwareAccessWorkflow.ExecuteApprovedPawnIoSetupAsync(
                settingsSvc, fakePriv, activeModuleKey: "cpu", isCurrentlyElevated: false, progress: progress);

            Assert.True(result.Succeeded);
            Assert.True(result.RequiresElevatedHandoff);
            Assert.False(result.UserCancelledOrDenied);
            Assert.Equal(1, fakePriv.RelaunchCalls);
            Assert.Equal("cpu", fakePriv.LastPreservedModuleKey);
            Assert.Equal(fakePriv.NextVerify.FilePath, fakePriv.LastPendingPawnIoPath);
            Assert.Equal(0, fakePriv.SilentInstallCalls); // Deferred cleanly to single-UAC elevated session

            // If user declines UAC during handoff, continues gracefully in Standard Mode
            fakePriv.NextRelaunchOutcome = ElevationRelaunchOutcome.CancelledOrDenied;
            var denied = await HardwareAccessWorkflow.ExecuteApprovedPawnIoSetupAsync(
                settingsSvc, fakePriv, activeModuleKey: "cpu", isCurrentlyElevated: false);
            Assert.False(denied.Succeeded);
            Assert.True(denied.UserCancelledOrDenied);
            Assert.Equal(HardwareAccessMode.Standard, settingsSvc.Current.PreferredAccessMode);
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    [Fact]
    public async Task IntegratedPawnIoSetup_ElevatedInstallsSilentlyVerifiesAccessibilityAndActivatesAdvancedMode()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"SPP_IntPawnElev_{Guid.NewGuid():N}.json");
        try
        {
            var settingsSvc = new JsonSettingsService(tempFile);
            await settingsSvc.LoadAsync();
            var fakePriv = new FakePrivilegeService
            {
                NextPostInstallState = PawnIoDriverState.RunningAccessible
            };
            var observedStages = new List<PawnIoSetupStage>();
            var progress = new SyncProgress<PawnIoSetupProgress>(p => observedStages.Add(p.Stage));

            var result = await HardwareAccessWorkflow.ExecuteApprovedPawnIoSetupAsync(
                settingsSvc, fakePriv, activeModuleKey: "dashboard", isCurrentlyElevated: true, progress: progress);

            Assert.True(result.Succeeded);
            Assert.False(result.RequiresElevatedHandoff);
            Assert.Equal(PawnIoDriverState.RunningAccessible, result.ResultingDriverState);
            Assert.Equal(1, fakePriv.SilentInstallCalls);
            Assert.True(fakePriv.LastAutomatedInstallFlag);
            Assert.Contains(PawnIoSetupStage.VerifyingPackage, observedStages);
            Assert.Contains(PawnIoSetupStage.InstallingDriver, observedStages);
            Assert.Contains(PawnIoSetupStage.VerifyingDriverAccess, observedStages);
            Assert.Contains(PawnIoSetupStage.ActivatingAdvancedMode, observedStages);
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    [Fact]
    public async Task IntegratedPawnIoSetup_RejectsUnsupportedArchTamperedSignatureOrBlockedDriverGracefully()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"SPP_IntPawnFail_{Guid.NewGuid():N}.json");
        try
        {
            var settingsSvc = new JsonSettingsService(tempFile);
            await settingsSvc.LoadAsync();

            // 1) Unsupported architecture (e.g. Windows ARM64)
            var armPriv = new FakePrivilegeService
            {
                NextCompat = new PawnIoCompatibilityCheck(false, "Arm64", null, "PawnIO x64 is not compatible with Arm64.")
            };
            var armRes = await HardwareAccessWorkflow.ExecuteApprovedPawnIoSetupAsync(settingsSvc, armPriv, "dashboard", isCurrentlyElevated: false);
            Assert.False(armRes.Succeeded);
            Assert.Equal(0, armPriv.SilentInstallCalls);
            Assert.Equal(0, armPriv.RelaunchCalls);

            // 2) Tampered / unsigned package MUST NEVER execute
            var badSigPriv = new FakePrivilegeService
            {
                NextVerify = new PawnIoVerificationResult(false, @"C:\Temp\bad.exe", "0000", false, null, "Authenticode verification failed.")
            };
            var sigRes = await HardwareAccessWorkflow.CompleteVerifiedDriverInstallElevatedAsync(badSigPriv, @"C:\Temp\bad.exe", "EXPECTED");
            Assert.False(sigRes.Succeeded);
            Assert.Equal(0, badSigPriv.SilentInstallCalls);

            // 3) Driver blocked by OS security policy after install -> reports honestly without bypassing security
            var blockedPriv = new FakePrivilegeService
            {
                NextPostInstallState = PawnIoDriverState.BlockedOrIncompatible
            };
            var blkRes = await HardwareAccessWorkflow.CompleteVerifiedDriverInstallElevatedAsync(blockedPriv, @"C:\Temp\PawnIO_setup.exe", "ABCDEF1234");
            Assert.False(blkRes.Succeeded);
            Assert.Equal(PawnIoDriverState.BlockedOrIncompatible, blkRes.ResultingDriverState);
            Assert.Contains("blocked", blkRes.Summary, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    [Fact]
    public void PawnIoPackageVerifier_RejectsUnsignedOrTamperedExecutables()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"SPP_UnsignedStub_{Guid.NewGuid():N}.exe");
        try
        {
            File.WriteAllText(tempFile, "NOT_A_SIGNED_PE_BINARY");
            var svc = CreateRealPrivilegeService();

            var unsignedCheck = svc.VerifyPawnIoPackage(tempFile);
            Assert.False(unsignedCheck.IsValid);
            Assert.False(unsignedCheck.SignatureValid);

            var hashMismatchCheck = svc.VerifyPawnIoPackage(tempFile, expectedSha256Hex: new string('0', 64));
            Assert.False(hashMismatchCheck.IsValid);
            Assert.Contains("SHA-256", hashMismatchCheck.Summary);

            // Security hardening: reject UNC paths, device namespace paths, relative paths, and non-exe targets
            Assert.False(SystemPrivilegeService.IsSafeLocalInstallerPath(@"\\evil-server\share\PawnIO_setup.exe", out _));
            Assert.False(SystemPrivilegeService.IsSafeLocalInstallerPath(@"\\.\PhysicalDrive0", out _));
            Assert.False(SystemPrivilegeService.IsSafeLocalInstallerPath(@"..\PawnIO_setup.exe", out _));
            Assert.False(SystemPrivilegeService.IsSafeLocalInstallerPath(@"C:\Windows\System32\drivers\etc\hosts", out _));
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    [Fact]
    public async Task OfficialDeveloperProfile_MetadataMailtoAndExportsMatchExactSpecificationWithoutFabrication()
    {
        Assert.Equal("SystemPulse Pro", AppIdentity.ProductName);
        Assert.Equal("Md. Arafat Islam", AppIdentity.DeveloperName);
        Assert.Equal("iamarafatislam41@gmail.com", AppIdentity.DeveloperEmail);
        Assert.Equal("Bangladesh", AppIdentity.DeveloperCountry);
        Assert.Equal("United International University (UIU)", AppIdentity.DeveloperUniversity);
        Assert.Equal("Computer Science and Engineering (CSE)", AppIdentity.DeveloperAcademicDepartment);
        Assert.Equal("Student", AppIdentity.DeveloperAcademicStatus);
        Assert.Equal(
            "Developed by Md. Arafat Islam, a Computer Science and Engineering student at United International University, Bangladesh.",
            AppIdentity.DeveloperDescription);
        Assert.Equal("© 2026 Md. Arafat Islam", AppIdentity.Copyright);
        Assert.Equal("1.1.2", AppIdentity.Version);

        // Installer metadata matches centralized branding exactly
        Assert.Equal(AppIdentity.ProductName, InstallerEngine.AppName);
        Assert.Equal(AppIdentity.Version, InstallerEngine.AppVersion);
        Assert.Equal(AppIdentity.DeveloperName, InstallerEngine.Publisher);
        Assert.Equal(AppIdentity.DeveloperEmail, InstallerEngine.DeveloperEmail);
        Assert.Equal(AppIdentity.DeveloperCountry, InstallerEngine.DeveloperCountry);
        Assert.Equal(AppIdentity.DeveloperUniversity, InstallerEngine.DeveloperUniversity);
        Assert.Equal(AppIdentity.DeveloperAcademicDepartment, InstallerEngine.DeveloperAcademicDepartment);
        Assert.Equal(AppIdentity.DeveloperAcademicStatus, InstallerEngine.DeveloperAcademicStatus);
        Assert.Equal(AppIdentity.DeveloperDescription, InstallerEngine.DeveloperDescription);
        Assert.Equal(AppIdentity.Copyright, InstallerEngine.Copyright);

        // Institutional affiliation is clearly distinguished from ownership/endorsement/sponsorship
        Assert.Contains("United International University (UIU)", AppIdentity.InstitutionalAffiliationNotice);
        Assert.Contains("does not own, sponsor", AppIdentity.InstitutionalAffiliationNotice, StringComparison.OrdinalIgnoreCase);

        // Privacy-safe mailto link contains ONLY developer email and generic subject (never hardware data or attachments)
        var mailto = AppIdentity.BuildContactDeveloperMailtoUri();
        Assert.StartsWith("mailto:iamarafatislam41@gmail.com", mailto);
        Assert.True(SystemPrivilegeService.IsSafeMailtoUri(mailto));
        Assert.False(SystemPrivilegeService.IsSafeMailtoUri("mailto:iamarafatislam41@gmail.com?body=SN12345"));
        Assert.False(SystemPrivilegeService.IsSafeMailtoUri("mailto:iamarafatislam41@gmail.com?attachment=report.html"));
        Assert.False(SystemPrivilegeService.IsSafeMailtoUri("https://example.com"));

        // Zero fabricated website, GitHub, or social links
        var profile = new AppSettings().GetDeveloperProfile();
        Assert.Equal(AppIdentity.DeveloperEmail, profile.Email);
        Assert.Equal(string.Empty, profile.Website);
        Assert.Equal(string.Empty, profile.GitHub);
        Assert.Equal(string.Empty, profile.SocialLinks);

        // Verify HTML report branding footer includes official description, email, copyright, and affiliation distinction
        var tempHtml = Path.Combine(Path.GetTempPath(), $"SPP_BrandReport_{Guid.NewGuid():N}.html");
        try
        {
            var exporter = new ReportExportService();
            await exporter.ExportHtmlReportAsync(tempHtml, CreateStandardSnapshot(), new HardwareInventory(), [], [], [], TemperatureUnit.Celsius);
            var html = await File.ReadAllTextAsync(tempHtml);
            Assert.Contains(AppIdentity.DeveloperDescription, html);
            Assert.Contains(AppIdentity.DeveloperEmail, html);
            Assert.Contains("United International University (UIU)", html);
            Assert.Contains("does not own, sponsor", html);
        }
        finally
        {
            try { if (File.Exists(tempHtml)) File.Delete(tempHtml); } catch { }
        }
    }

    [Fact]
    public void LocalizationCatalog_CoversAllPermissionStatusesAccessPanelSafetyAndDeveloperProfileInEnAndBn()
    {
        var requiredKeys = new[]
        {
            "PermStatus.StandardMode",
            "PermStatus.AdvancedModeActive",
            "PermStatus.AdministratorAccessRequired",
            "PermStatus.OptionalDriverMissing",
            "PermStatus.PartialHardwareAccess",
            "PermStatus.DriverBlockedOrUnavailable",
            "PermStatus.Tooltip.StandardMode",
            "PermStatus.Tooltip.AdvancedModeActive",
            "PermStatus.Tooltip.AdministratorAccessRequired",
            "PermStatus.Tooltip.OptionalDriverMissing",
            "PermStatus.Tooltip.PartialHardwareAccess",
            "PermStatus.Tooltip.DriverBlockedOrUnavailable",
            "AccessPanel.Title",
            "AccessPanel.Intro",
            "AccessPanel.GroupAdvancedTitle",
            "AccessPanel.GroupStandardTitle",
            "AccessPanel.SafetyTitle",
            "AccessPanel.Safety.ReadOnly",
            "AccessPanel.Safety.NoModify",
            "AccessPanel.Safety.NoUpload",
            "AccessPanel.Safety.RiskCaveat",
            "AccessPanel.Btn.EnableAdvanced",
            "AccessPanel.Btn.ContinueStandard",
            "AccessPanel.Btn.LearnMore",
            "AccessPanel.Btn.DontShowAgain",
            "DevProfile.CardTitle",
            "DevProfile.CopyEmailBtn",
            "DevProfile.ContactBtn",
            "DevProfile.AffiliationNotice",
            "DriverSetup.ApprovalTitle",
            "DriverSetup.ApprovalSubtitle",
            "DriverSetup.DetailVerify",
            "DriverSetup.DetailSilent",
            "DriverSetup.DetailSecurity",
            "DriverSetup.BtnApproveInstall",
            "DriverSetup.BtnCancel",
            "DriverSetup.ProgressTitle",
            "DriverSetup.NoticeSuccess"
        };

        var en = LocalizationCatalog.GetStrings("en");
        var bn = LocalizationCatalog.GetStrings("bn");
        Assert.Equal(en.Count, bn.Count);

        foreach (var key in requiredKeys)
        {
            Assert.True(en.ContainsKey(key), $"Missing English key: {key}");
            Assert.True(bn.ContainsKey(key), $"Missing Bengali key: {key}");
            Assert.True(bn[key].Any(c => c is >= '\u0980' and <= '\u09FF'), $"Expected Bengali script in '{key}' = '{bn[key]}'");
        }

        // Exact English status strings required by specification
        Assert.Equal("Standard Mode", en["PermStatus.StandardMode"]);
        Assert.Equal("Advanced Mode Active", en["PermStatus.AdvancedModeActive"]);
        Assert.Equal("Administrator Access Required", en["PermStatus.AdministratorAccessRequired"]);
        Assert.Equal("Optional Driver Missing", en["PermStatus.OptionalDriverMissing"]);
        Assert.Equal("Partial Hardware Access", en["PermStatus.PartialHardwareAccess"]);
        Assert.Equal("Driver Blocked or Unavailable", en["PermStatus.DriverBlockedOrUnavailable"]);
        Assert.Equal("Unlock Advanced Hardware Monitoring", en["AccessPanel.Title"]);
    }

    private static HardwareSnapshot CreateStandardSnapshot() => new()
    {
        ActiveAccessMode = HardwareAccessMode.Standard,
        IsElevated = false,
        ActiveSensorCount = 24,
        Cpu = new CpuMetrics { Name = "AMD Ryzen 5 5600", TotalLoadPercent = 12.5 },
        Gpus = [new GpuMetrics { Name = "NVIDIA GeForce GTX 960", TemperatureC = 35.0, PowerWatts = 17.5 }],
        Ram = new RamMetrics { TotalPhysicalGb = 32.0, UsedPhysicalGb = 11.2, UsagePercent = 35.0 },
        StorageDrives =
        [
            new StorageDriveInfo
            {
                Model = "Samsung PM9A1",
                HealthState = HealthState.Healthy,
                SmartSource = "smartctl 7.5",
                PowerOnHours = 2440,
                PowerCycleCount = 4047,
                PartitionLayout = new DiskPartitionLayout { PartitionStyle = PartitionStyle.Gpt }
            }
        ],
        ComputerAge = new ComputerAgeAndUsageInfo { Confidence = AgeConfidenceLevel.Low }
    };

    private static HardwareSnapshot CreateAdvancedSnapshot() => new()
    {
        ActiveAccessMode = HardwareAccessMode.Advanced,
        IsElevated = true,
        IsPawnIoInstalled = true,
        ActiveSensorCount = 349,
        Cpu = new CpuMetrics
        {
            Name = "AMD Ryzen 5 5600",
            TotalLoadPercent = 8.4,
            PackageTemperatureC = 43.8,
            PackagePowerWatts = 31.6,
            CorePowerWatts = 11.2,
            CoreClockAverageMhz = 3700,
            EffectiveClockAverageMhz = 420,
            CoreVoltageV = 1.294,
            CcdTemperatures = [new NamedSensorStat("CCD1 (Tdie)", "Temperature", 40.8, 40.8, 46.0, 42.1, "°C", "LHM")],
            AdvancedSensors =
            [
                new("Core #1", "Clock", 3700, 3600, 4450, 3700, "MHz", "LHM"),
                new("Core #2", "Clock", 3700, 3600, 4450, 3700, "MHz", "LHM"),
                new("Core #3", "Clock", 3700, 3600, 4450, 3700, "MHz", "LHM"),
                new("Core #4", "Clock", 3700, 3600, 4450, 3700, "MHz", "LHM"),
                new("Core #5", "Clock", 3700, 3600, 4450, 3700, "MHz", "LHM")
            ]
        },
        Gpus = [new GpuMetrics { Name = "NVIDIA GeForce GTX 960", TemperatureC = 34.0, PowerWatts = 17.3 }],
        Ram = new RamMetrics { TotalPhysicalGb = 32.0, UsedPhysicalGb = 10.8, UsagePercent = 33.7 },
        Motherboard = new MotherboardMetrics
        {
            BoardName = "ASUS PRIME B550M-K ARGB",
            SuperIoChipName = "Nuvoton NCT6798D",
            IsSuperIoDetected = true,
            MotherboardTempC = 35.5,
            Temperatures = [new("Board", "Motherboard", "Temperature #1", 35.5, 35.0, 36.0, HealthState.Healthy)],
            Fans = [new("Board", "Fan #1", 1709, 65, HealthState.Healthy)],
            Voltages = [new("Board", "+3.3V", "+3.3V Rail", 3.376, 3.36, 3.39, 3.37, "LHM", "Direct", HealthState.Healthy)]
        },
        StorageDrives =
        [
            new StorageDriveInfo
            {
                Model = "Samsung PM9A1",
                HealthState = HealthState.Healthy,
                SmartSource = "smartctl 7.5",
                PowerOnHours = 2440,
                PowerCycleCount = 4047,
                PartitionLayout = new DiskPartitionLayout { PartitionStyle = PartitionStyle.Gpt }
            }
        ],
        ComputerAge = new ComputerAgeAndUsageInfo { Confidence = AgeConfidenceLevel.Low }
    };

    private static EnvironmentDiagnosticStatus CreateEnv(bool isAdmin, PawnIoDriverState pawnState) => new(
        IsAdministrator: isAdmin,
        IsPawnIoInstalled: pawnState != PawnIoDriverState.NotInstalled,
        IsSmartCtlAvailable: true,
        SmartCtlPath: @"tools\smartmontools\smartctl.exe",
        IsDiskSpdAvailable: false,
        DiskSpdPath: null,
        DatabasePath: @"data\history.db",
        SettingsPath: @"data\settings.json",
        SmartCtlVersion: "smartctl 7.5",
        IsSmartCtlBundled: true,
        PawnIoDiagnostics: new PawnIoDiagnosticInfo(
            pawnState,
            IsInstalled: pawnState != PawnIoDriverState.NotInstalled,
            IsRunning: pawnState is PawnIoDriverState.RunningAccessible or PawnIoDriverState.RunningInsufficientPermissions,
            IsDeviceAccessible: pawnState == PawnIoDriverState.RunningAccessible,
            ServiceStatus: pawnState is PawnIoDriverState.RunningAccessible or PawnIoDriverState.RunningInsufficientPermissions ? "RUNNING" : "STOPPED",
            DriverVersion: pawnState != PawnIoDriverState.NotInstalled ? "2.2.0" : null,
            DriverPath: null,
            LastWin32Error: pawnState == PawnIoDriverState.BlockedOrIncompatible ? 577 : null,
            Detail: "Test state",
            Recommendation: "Test"));

    private static SystemPrivilegeService CreateRealPrivilegeService()
    {
        var tempDb = Path.Combine(Path.GetTempPath(), $"SPP_TestDb_{Guid.NewGuid():N}.db");
        var tempSettings = Path.Combine(Path.GetTempPath(), $"SPP_TestSettings_{Guid.NewGuid():N}.json");
        return new SystemPrivilegeService(
            new Infrastructure.Diagnostics.SmartCtlDiagnosticsService(),
            new Infrastructure.Diagnostics.DiskSpdBenchmarkService(),
            new SqliteHistoryRepository(tempDb),
            new JsonSettingsService(tempSettings));
    }
}
