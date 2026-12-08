using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.Core.Analytics;

/// <summary>
/// Dynamically evaluates current privilege level, signed PawnIO driver state, and live sensor
/// availability to determine the exact header PermissionStatusKind and per-capability status
/// for the Advanced Hardware Access panel.
/// Never marks an already-available sensor as unavailable, and never guarantees that elevation
/// unlocks hardware-unsupported sensors.
/// </summary>
public static class HardwareAccessCapabilityEvaluator
{
    public static HardwareAccessEvaluation Evaluate(
        HardwareSnapshot snapshot,
        EnvironmentDiagnosticStatus env,
        AppSettings? settings = null)
    {
        settings ??= new AppSettings();

        bool isAdmin = env.IsAdministrator;
        var pawnState = env.PawnIoDiagnostics?.State ?? (env.IsPawnIoInstalled
            ? (isAdmin ? PawnIoDriverState.RunningAccessible : PawnIoDriverState.RunningInsufficientPermissions)
            : PawnIoDriverState.NotInstalled);

        bool hasCpuTemp = snapshot.Cpu.PackageTemperatureC.HasValue || snapshot.Cpu.CcdTemperatures.Count > 0;
        bool hasCpuPower = snapshot.Cpu.PackagePowerWatts.HasValue || snapshot.Cpu.CorePowerWatts.HasValue;
        bool hasCpuClockOrVolt = snapshot.Cpu.CoreVoltageV.HasValue
                                 || snapshot.Cpu.CoreClockAverageMhz.HasValue
                                 || snapshot.Cpu.EffectiveClockAverageMhz.HasValue;
        bool hasBoardTempOrVolt = snapshot.Motherboard.Temperatures.Count > 0
                                  || snapshot.Motherboard.Voltages.Count > 0
                                  || snapshot.Motherboard.MotherboardTempC.HasValue;
        bool hasBoardFans = snapshot.Motherboard.Fans.Count > 0
                            || snapshot.Motherboard.CpuFanRpm.HasValue;
        bool hasSmartPermissionDenied = snapshot.SmartCtlStatus?.PermissionDenied == true
                                        || snapshot.SensorDiagnostics.Any(d =>
                                            d.Domain.Contains("Storage", StringComparison.OrdinalIgnoreCase) &&
                                            d.Status == SensorAvailabilityReason.InsufficientPermissions);
        bool hasLowLevelDiagnostics = isAdmin && !hasSmartPermissionDenied
                                      && (pawnState == PawnIoDriverState.RunningAccessible || snapshot.ActiveSensorCount > 0);
        bool hasAdditionalSensors = snapshot.Cpu.PptWatts.HasValue
                                    || snapshot.Cpu.TdcAmps.HasValue
                                    || snapshot.Cpu.EdcAmps.HasValue
                                    || snapshot.Ram.TemperatureC.HasValue
                                    || snapshot.Power.DramWatts.HasValue
                                    || (isAdmin && (snapshot.Cpu.AdvancedSensors.Count > 4 || snapshot.Motherboard.IsSuperIoDetected));

        // 1. With Administrator Access (7 dynamically evaluated items)
        var advancedItems = new List<HardwareCapabilityItem>(7)
        {
            BuildKernelItem(
                key: "adv.cpu_temp",
                titleKey: "AccessPanel.Adv.CpuTemp",
                isAvailable: hasCpuTemp,
                availableDetail: snapshot.Cpu.PackageTemperatureC.HasValue
                    ? MetricFormatter.FormatTemperature(snapshot.Cpu.PackageTemperatureC)
                    : $"{snapshot.Cpu.CcdTemperatures.Count} CCD sensor(s)",
                isAdmin: isAdmin,
                pawnState: pawnState),

            BuildKernelItem(
                key: "adv.cpu_power",
                titleKey: "AccessPanel.Adv.CpuPower",
                isAvailable: hasCpuPower,
                availableDetail: snapshot.Cpu.PackagePowerWatts.HasValue
                    ? MetricFormatter.FormatNullable(snapshot.Cpu.PackagePowerWatts, "W")
                    : MetricFormatter.FormatNullable(snapshot.Cpu.CorePowerWatts, "W"),
                isAdmin: isAdmin,
                pawnState: pawnState),

            BuildKernelItem(
                key: "adv.cpu_volt_clock",
                titleKey: "AccessPanel.Adv.CpuVoltClock",
                isAvailable: hasCpuClockOrVolt,
                availableDetail: $"{MetricFormatter.FormatNullable(snapshot.Cpu.CoreClockAverageMhz, "MHz", "F0")} · {MetricFormatter.FormatNullable(snapshot.Cpu.CoreVoltageV, "V", "F3")}",
                isAdmin: isAdmin,
                pawnState: pawnState),

            BuildKernelItem(
                key: "adv.mb_temp_volt",
                titleKey: "AccessPanel.Adv.MbTempVolt",
                isAvailable: hasBoardTempOrVolt,
                availableDetail: $"{snapshot.Motherboard.Temperatures.Count} temp · {snapshot.Motherboard.Voltages.Count} volt",
                isAdmin: isAdmin,
                pawnState: pawnState),

            BuildKernelItem(
                key: "adv.fans",
                titleKey: "AccessPanel.Adv.Fans",
                isAvailable: hasBoardFans,
                availableDetail: $"{snapshot.Motherboard.Fans.Count} fan channel(s)",
                isAdmin: isAdmin,
                pawnState: pawnState),

            BuildDiagnosticsItem(isAdmin, pawnState, hasLowLevelDiagnostics, hasSmartPermissionDenied, snapshot),

            BuildKernelItem(
                key: "adv.additional",
                titleKey: "AccessPanel.Adv.Additional",
                isAvailable: hasAdditionalSensors,
                availableDetail: $"{snapshot.ActiveSensorCount} active sensor(s)",
                isAdmin: isAdmin,
                pawnState: pawnState,
                hardwareDependentHint: "Depends on motherboard & CPU firmware exposure")
        };

        // 2. Without Administrator Access (6 dynamically evaluated items)
        bool hasBasicCompute = snapshot.Cpu.TotalLoadPercent.HasValue || snapshot.Ram.TotalPhysicalGb > 0 || snapshot.Gpus.Count > 0;
        int totalDrives = snapshot.StorageDrives.Count;
        int smartDrives = snapshot.StorageDrives.Count(d => d.HealthState != HealthState.Unknown || d.SmartAttributes.Count > 0 || d.SmartSource.Contains("smartctl", StringComparison.OrdinalIgnoreCase));
        int pohDrives = snapshot.StorageDrives.Count(d => d.PowerOnHours.HasValue || d.PowerCycleCount.HasValue);
        int partitionDrives = snapshot.StorageDrives.Count(d => d.PartitionLayout is not null);
        bool hasAgeEstimate = snapshot.ComputerAge.Confidence != AgeConfidenceLevel.Unavailable;

        var standardItems = new List<HardwareCapabilityItem>(6)
        {
            new(
                "std.compute",
                "AccessPanel.Std.Compute",
                IsAdvancedGroup: false,
                State: hasBasicCompute ? CapabilityAccessState.Available : CapabilityAccessState.PartialAvailable,
                StatusBadgeKey: hasBasicCompute ? "AccessPanel.Badge.Active" : "AccessPanel.Badge.Partial",
                DetailText: $"CPU · {snapshot.Gpus.Count} GPU · {snapshot.Ram.TotalPhysicalGb:F0} GB RAM"),

            new(
                "std.smart",
                "AccessPanel.Std.Smart",
                IsAdvancedGroup: false,
                State: totalDrives > 0 && smartDrives >= totalDrives
                    ? CapabilityAccessState.Available
                    : (smartDrives > 0 ? CapabilityAccessState.PartialAvailable : (hasSmartPermissionDenied ? CapabilityAccessState.RequiresAdmin : CapabilityAccessState.HardwareDependent)),
                StatusBadgeKey: totalDrives > 0 && smartDrives >= totalDrives
                    ? "AccessPanel.Badge.Active"
                    : (smartDrives > 0 ? "AccessPanel.Badge.Partial" : (hasSmartPermissionDenied ? "AccessPanel.Badge.RequiresAdmin" : "AccessPanel.Badge.HwDependent")),
                DetailText: totalDrives > 0 ? $"{smartDrives}/{totalDrives} drive(s)" : "No drives reported"),

            new(
                "std.poh_cycles",
                "AccessPanel.Std.PohCycles",
                IsAdvancedGroup: false,
                State: totalDrives > 0 && pohDrives >= totalDrives
                    ? CapabilityAccessState.Available
                    : (pohDrives > 0 ? CapabilityAccessState.PartialAvailable : (isAdmin ? CapabilityAccessState.HardwareDependent : CapabilityAccessState.RequiresAdmin)),
                StatusBadgeKey: totalDrives > 0 && pohDrives >= totalDrives
                    ? "AccessPanel.Badge.Active"
                    : (pohDrives > 0 ? "AccessPanel.Badge.Partial" : (isAdmin ? "AccessPanel.Badge.HwDependent" : "AccessPanel.Badge.RequiresAdmin")),
                DetailText: totalDrives > 0 ? $"{pohDrives}/{totalDrives} drive(s)" : "N/A"),

            new(
                "std.partitions",
                "AccessPanel.Std.Partitions",
                IsAdvancedGroup: false,
                State: partitionDrives > 0 ? CapabilityAccessState.Available : CapabilityAccessState.HardwareDependent,
                StatusBadgeKey: partitionDrives > 0 ? "AccessPanel.Badge.Active" : "AccessPanel.Badge.HwDependent",
                DetailText: partitionDrives > 0 ? $"{partitionDrives} disk layout(s)" : "Pending / N/A"),

            new(
                "std.age",
                "AccessPanel.Std.Age",
                IsAdvancedGroup: false,
                State: hasAgeEstimate ? CapabilityAccessState.Available : CapabilityAccessState.HardwareDependent,
                StatusBadgeKey: hasAgeEstimate ? "AccessPanel.Badge.Active" : "AccessPanel.Badge.HwDependent",
                DetailText: hasAgeEstimate ? snapshot.ComputerAge.ConfidenceLabel : "Limited artifacts"),

            new(
                "std.reports",
                "AccessPanel.Std.Reports",
                IsAdvancedGroup: false,
                State: CapabilityAccessState.Available,
                StatusBadgeKey: "AccessPanel.Badge.Active",
                DetailText: "HTML/CSV · SQLite · Alerts")
        };

        // 3. Determine overall PermissionStatusKind across all 6 defined header statuses
        bool hasDriverBlocked = pawnState == PawnIoDriverState.BlockedOrIncompatible
                                || snapshot.SensorDiagnostics.Any(d => d.Status == SensorAvailabilityReason.DriverBlocked);
        bool hasAnyKernelSensor = hasCpuTemp || hasCpuPower || hasCpuClockOrVolt || hasBoardTempOrVolt || hasBoardFans;
        bool hasCoreKernelTelemetry = (hasCpuTemp || hasCpuPower || hasCpuClockOrVolt) && (hasBoardTempOrVolt || hasBoardFans || !snapshot.Motherboard.IsSuperIoDetected);
        bool hasKernelOrSmartFailure = snapshot.SensorDiagnostics.Any(d =>
            !d.Domain.Equals("Benchmark", StringComparison.OrdinalIgnoreCase) &&
            d.Status is SensorAvailabilityReason.SensorReadFailure or SensorAvailabilityReason.InsufficientPermissions);

        PermissionStatusKind statusKind;
        if (hasDriverBlocked || (isAdmin && pawnState == PawnIoDriverState.InstalledStopped && !hasAnyKernelSensor))
        {
            statusKind = PermissionStatusKind.DriverBlockedOrUnavailable;
        }
        else if (isAdmin && pawnState == PawnIoDriverState.NotInstalled)
        {
            statusKind = PermissionStatusKind.OptionalDriverMissing;
        }
        else if (isAdmin && pawnState == PawnIoDriverState.RunningAccessible)
        {
            statusKind = (hasCoreKernelTelemetry && !hasKernelOrSmartFailure)
                ? PermissionStatusKind.AdvancedModeActive
                : PermissionStatusKind.PartialHardwareAccess;
        }
        else if (isAdmin)
        {
            // Elevated with partial access (e.g. InstalledStopped yet some sensors read, or partial SMART)
            statusKind = hasAnyKernelSensor
                ? PermissionStatusKind.PartialHardwareAccess
                : PermissionStatusKind.DriverBlockedOrUnavailable;
        }
        else
        {
            // Non-elevated process
            if (settings.PreferredAccessMode == HardwareAccessMode.Advanced)
            {
                statusKind = pawnState == PawnIoDriverState.NotInstalled
                    ? PermissionStatusKind.OptionalDriverMissing
                    : PermissionStatusKind.AdministratorAccessRequired;
            }
            else if (hasSmartPermissionDenied)
            {
                statusKind = PermissionStatusKind.AdministratorAccessRequired;
            }
            else if (hasAnyKernelSensor)
            {
                // Unusual non-admin partial kernel exposure
                statusKind = PermissionStatusKind.PartialHardwareAccess;
            }
            else
            {
                statusKind = PermissionStatusKind.StandardMode;
            }
        }

        bool isAdvancedActiveAndFunctioning = statusKind == PermissionStatusKind.AdvancedModeActive;

        int activeCount = advancedItems.Count(i => i.State == CapabilityAccessState.Available)
                          + standardItems.Count(i => i.State == CapabilityAccessState.Available);
        int restrictedCount = advancedItems.Count(i => i.State is CapabilityAccessState.RequiresAdmin or CapabilityAccessState.RequiresDriver or CapabilityAccessState.RequiresAdminAndDriver or CapabilityAccessState.DriverBlocked)
                              + standardItems.Count(i => i.State is CapabilityAccessState.RequiresAdmin or CapabilityAccessState.RequiresDriver or CapabilityAccessState.RequiresAdminAndDriver or CapabilityAccessState.DriverBlocked);
        int hwDepCount = advancedItems.Count(i => i.State == CapabilityAccessState.HardwareDependent)
                         + standardItems.Count(i => i.State == CapabilityAccessState.HardwareDependent);

        var (titleKey, tooltipKey) = GetStatusLocalizationKeys(statusKind);
        string dynamicSummary = $"{activeCount} active · {restrictedCount} restricted" +
                                (hwDepCount > 0 ? $" · {hwDepCount} hardware-dependent" : string.Empty);

        return new HardwareAccessEvaluation(
            StatusKind: statusKind,
            StatusTitleKey: titleKey,
            StatusTooltipKey: tooltipKey,
            DynamicSummaryLine: dynamicSummary,
            IsAdministrator: isAdmin,
            PawnIoState: pawnState,
            IsAdvancedModeActiveAndFunctioning: isAdvancedActiveAndFunctioning,
            ActiveCapabilityCount: activeCount,
            RestrictedCapabilityCount: restrictedCount,
            HardwareDependentCount: hwDepCount,
            AdvancedAccessCapabilities: advancedItems,
            StandardAccessCapabilities: standardItems);
    }

    public static (string TitleKey, string TooltipKey) GetStatusLocalizationKeys(PermissionStatusKind status) => status switch
    {
        PermissionStatusKind.AdvancedModeActive => ("PermStatus.AdvancedModeActive", "PermStatus.Tooltip.AdvancedModeActive"),
        PermissionStatusKind.AdministratorAccessRequired => ("PermStatus.AdministratorAccessRequired", "PermStatus.Tooltip.AdministratorAccessRequired"),
        PermissionStatusKind.OptionalDriverMissing => ("PermStatus.OptionalDriverMissing", "PermStatus.Tooltip.OptionalDriverMissing"),
        PermissionStatusKind.PartialHardwareAccess => ("PermStatus.PartialHardwareAccess", "PermStatus.Tooltip.PartialHardwareAccess"),
        PermissionStatusKind.DriverBlockedOrUnavailable => ("PermStatus.DriverBlockedOrUnavailable", "PermStatus.Tooltip.DriverBlockedOrUnavailable"),
        _ => ("PermStatus.StandardMode", "PermStatus.Tooltip.StandardMode")
    };

    private static HardwareCapabilityItem BuildKernelItem(
        string key,
        string titleKey,
        bool isAvailable,
        string availableDetail,
        bool isAdmin,
        PawnIoDriverState pawnState,
        string? hardwareDependentHint = null)
    {
        if (isAvailable)
        {
            return new HardwareCapabilityItem(
                key, titleKey, IsAdvancedGroup: true,
                CapabilityAccessState.Available,
                "AccessPanel.Badge.Active",
                availableDetail);
        }

        if (pawnState == PawnIoDriverState.BlockedOrIncompatible)
        {
            return new HardwareCapabilityItem(
                key, titleKey, IsAdvancedGroup: true,
                CapabilityAccessState.DriverBlocked,
                "AccessPanel.Badge.DriverBlocked",
                "PawnIO driver blocked or unavailable");
        }

        if (!isAdmin && pawnState == PawnIoDriverState.NotInstalled)
        {
            return new HardwareCapabilityItem(
                key, titleKey, IsAdvancedGroup: true,
                CapabilityAccessState.RequiresAdminAndDriver,
                "AccessPanel.Badge.NeedsAdminDriver",
                "Requires Administrator + signed PawnIO");
        }

        if (!isAdmin)
        {
            return new HardwareCapabilityItem(
                key, titleKey, IsAdvancedGroup: true,
                CapabilityAccessState.RequiresAdmin,
                "AccessPanel.Badge.RequiresAdmin",
                "PawnIO installed · requires Admin");
        }

        if (pawnState == PawnIoDriverState.NotInstalled)
        {
            return new HardwareCapabilityItem(
                key, titleKey, IsAdvancedGroup: true,
                CapabilityAccessState.RequiresDriver,
                "AccessPanel.Badge.DriverMissing",
                "Signed PawnIO driver not installed");
        }

        if (pawnState == PawnIoDriverState.InstalledStopped)
        {
            return new HardwareCapabilityItem(
                key, titleKey, IsAdvancedGroup: true,
                CapabilityAccessState.DriverBlocked,
                "AccessPanel.Badge.DriverBlocked",
                "PawnIO driver service is stopped");
        }

        return new HardwareCapabilityItem(
            key, titleKey, IsAdvancedGroup: true,
            CapabilityAccessState.HardwareDependent,
            "AccessPanel.Badge.HwDependent",
            hardwareDependentHint ?? "Not exposed by current board/CPU firmware");
    }

    private static HardwareCapabilityItem BuildDiagnosticsItem(
        bool isAdmin,
        PawnIoDriverState pawnState,
        bool hasLowLevelDiagnostics,
        bool hasSmartPermissionDenied,
        HardwareSnapshot snapshot)
    {
        if (hasLowLevelDiagnostics)
        {
            return new HardwareCapabilityItem(
                "adv.low_level_diag",
                "AccessPanel.Adv.LowLevelDiag",
                IsAdvancedGroup: true,
                CapabilityAccessState.Available,
                "AccessPanel.Badge.Active",
                $"Admin + {snapshot.ActiveSensorCount} sensor probes");
        }

        if (pawnState == PawnIoDriverState.BlockedOrIncompatible)
        {
            return new HardwareCapabilityItem(
                "adv.low_level_diag",
                "AccessPanel.Adv.LowLevelDiag",
                IsAdvancedGroup: true,
                CapabilityAccessState.DriverBlocked,
                "AccessPanel.Badge.DriverBlocked",
                "Driver blocked or unavailable");
        }

        if (!isAdmin)
        {
            var badge = pawnState == PawnIoDriverState.NotInstalled
                ? "AccessPanel.Badge.NeedsAdminDriver"
                : "AccessPanel.Badge.RequiresAdmin";
            var state = pawnState == PawnIoDriverState.NotInstalled
                ? CapabilityAccessState.RequiresAdminAndDriver
                : CapabilityAccessState.RequiresAdmin;
            return new HardwareCapabilityItem(
                "adv.low_level_diag",
                "AccessPanel.Adv.LowLevelDiag",
                IsAdvancedGroup: true,
                state,
                badge,
                hasSmartPermissionDenied ? "Raw SMART & kernel probes require Admin" : "Kernel probes require Admin");
        }

        return new HardwareCapabilityItem(
            "adv.low_level_diag",
            "AccessPanel.Adv.LowLevelDiag",
            IsAdvancedGroup: true,
            pawnState == PawnIoDriverState.NotInstalled ? CapabilityAccessState.RequiresDriver : CapabilityAccessState.PartialAvailable,
            pawnState == PawnIoDriverState.NotInstalled ? "AccessPanel.Badge.DriverMissing" : "AccessPanel.Badge.Partial",
            pawnState == PawnIoDriverState.NotInstalled ? "PawnIO missing (raw SMART still active)" : "Partial kernel probe coverage");
    }
}

/// <summary>
/// Pure workflow controller for the first-run / right-side Advanced Hardware Access panel,
/// ensuring clean testable handling of startup visibility, session dismissal, Don't Show Again
/// persistence, UAC approval, UAC cancellation, and safe elevated relaunch arguments.
/// </summary>
public static class HardwareAccessWorkflow
{
    public static bool ShouldAutoShowAccessPanel(
        HardwareAccessEvaluation evaluation,
        AppSettings settings,
        bool dismissedInCurrentSession)
    {
        // Never show promotional upgrade prompts when Advanced Mode is already active and functioning
        if (evaluation.IsAdvancedModeActiveAndFunctioning)
            return false;

        if (settings.SuppressAdvancedAccessPrompt)
            return false;

        if (dismissedInCurrentSession)
            return false;

        return true;
    }

    public static string BuildRelaunchArguments(
        int currentProcessId,
        string? preserveModuleKey,
        bool isPortableMode,
        string? pendingVerifiedPawnIoPath = null)
    {
        var args = new List<string>(4) { $"--wait-for-pid {currentProcessId}" };
        if (!string.IsNullOrWhiteSpace(preserveModuleKey))
        {
            var sanitized = preserveModuleKey.Replace("\"", string.Empty).Trim();
            if (!string.IsNullOrWhiteSpace(sanitized))
                args.Add($"--page \"{sanitized}\"");
        }
        if (isPortableMode)
            args.Add("--portable");
        if (!string.IsNullOrWhiteSpace(pendingVerifiedPawnIoPath))
        {
            var sanitizedPath = pendingVerifiedPawnIoPath.Replace("\"", string.Empty).Trim();
            if (!string.IsNullOrWhiteSpace(sanitizedPath))
                args.Add($"--install-pawnio \"{sanitizedPath}\"");
        }
        return string.Join(" ", args);
    }

    public static async Task DismissForSessionAsync(ISettingsService settingsService)
    {
        var s = settingsService.Current;
        if (s.PreferredAccessMode != HardwareAccessMode.Standard)
        {
            s.PreferredAccessMode = HardwareAccessMode.Standard;
            await settingsService.SaveAsync(s);
        }
    }

    public static async Task PersistDontShowAgainAsync(ISettingsService settingsService)
    {
        var s = settingsService.Current;
        s.SuppressAdvancedAccessPrompt = true;
        await settingsService.SaveAsync(s);
    }

    public static async Task<ElevationRelaunchOutcome> RequestAdministratorElevationAsync(
        ISettingsService settingsService,
        ISystemPrivilegeService privilegeService,
        string? activeModuleKey,
        bool isAlreadyAdministrator,
        string? pendingVerifiedPawnIoPath = null)
    {
        if (isAlreadyAdministrator)
            return ElevationRelaunchOutcome.AlreadyElevated;

        var s = settingsService.Current;
        string? previousModuleKey = s.LastSelectedModuleKey;
        var previousPreferred = s.PreferredAccessMode;

        // Persist active page & current settings BEFORE requesting UAC so elevated instance restores cleanly
        if (!string.IsNullOrWhiteSpace(activeModuleKey))
            s.LastSelectedModuleKey = activeModuleKey;

        try { await settingsService.SaveAsync(s); } catch { }

        var outcome = privilegeService.RelaunchAsAdministrator(activeModuleKey, pendingVerifiedPawnIoPath);
        if (outcome == ElevationRelaunchOutcome.LaunchedElevated)
        {
            s.PreferredAccessMode = HardwareAccessMode.Advanced;
            try { await settingsService.SaveAsync(s); } catch { }
            return outcome;
        }

        // UAC cancelled/denied or launch failed: remain cleanly in Standard Mode without repeated prompts
        s.PreferredAccessMode = previousPreferred == HardwareAccessMode.Advanced
            ? HardwareAccessMode.Standard
            : previousPreferred;
        if (string.IsNullOrWhiteSpace(activeModuleKey))
            s.LastSelectedModuleKey = previousModuleKey;
        try { await settingsService.SaveAsync(s); } catch { }

        return outcome;
    }

    /// <summary>
    /// Executes the seamless integrated PawnIO setup workflow strictly AFTER explicit informed user approval:
    /// 1) Verifies platform architecture compatibility dynamically (no hardcoded host specs),
    /// 2) Obtains & verifies official signed PawnIO package (exact SHA-256 + Windows Authenticode),
    /// 3) Either hands off cleanly via a single UAC elevation (--install-pawnio) when currently Standard User,
    ///    or installs silently in the background when already elevated, verifies driver accessibility, and activates Advanced Mode.
    /// Gracefully returns to Standard Mode on cancellation, UAC denial, or verification/installation failure.
    /// </summary>
    public static async Task<PawnIoIntegratedSetupOutcome> ExecuteApprovedPawnIoSetupAsync(
        ISettingsService settingsService,
        ISystemPrivilegeService privilegeService,
        string? activeModuleKey,
        bool isCurrentlyElevated,
        IProgress<PawnIoSetupProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        progress?.Report(new(PawnIoSetupStage.CheckingCompatibility, 8, "Checking platform compatibility and driver status..."));
        var compat = privilegeService.CheckPawnIoPlatformCompatibility();
        if (!compat.IsSupported)
        {
            progress?.Report(new(PawnIoSetupStage.Failed, 0, compat.Summary));
            return new PawnIoIntegratedSetupOutcome(
                Succeeded: false,
                RequiresElevatedHandoff: false,
                UserCancelledOrDenied: false,
                VerifiedPackagePath: null,
                ResultingDriverState: PawnIoDriverState.NotInstalled,
                Summary: compat.Summary);
        }

        // Obtain & cryptographically verify the official signed package (SHA-256 + WinVerifyTrust Authenticode)
        progress?.Report(new(PawnIoSetupStage.ObtainingPackage, 15, "Obtaining official compatible PawnIO package..."));
        var verify = await privilegeService.DownloadAndVerifyOfficialPawnIoAsync(progress, cancellationToken);
        if (!verify.IsValid || !verify.SignatureValid || string.IsNullOrWhiteSpace(verify.FilePath))
        {
            bool cancelled = cancellationToken.IsCancellationRequested;
            progress?.Report(new(cancelled ? PawnIoSetupStage.CancelledOrDenied : PawnIoSetupStage.Failed, 0, verify.Summary));
            return new PawnIoIntegratedSetupOutcome(
                Succeeded: false,
                RequiresElevatedHandoff: false,
                UserCancelledOrDenied: cancelled,
                VerifiedPackagePath: null,
                ResultingDriverState: PawnIoDriverState.NotInstalled,
                Summary: verify.Summary);
        }

        progress?.Report(new(PawnIoSetupStage.VerifyingPackage, 62, verify.Summary));

        if (!isCurrentlyElevated)
        {
            // Single-UAC seamless handoff: elevate SystemPulse Pro once and let the elevated instance finish
            // the silent verified background driver installation with in-app progress and activate Advanced Mode.
            progress?.Report(new(PawnIoSetupStage.InstallingDriver, 68, "Requesting Windows UAC approval to install verified driver and activate Advanced Mode..."));
            var relaunch = await RequestAdministratorElevationAsync(
                settingsService,
                privilegeService,
                activeModuleKey,
                isAlreadyAdministrator: false,
                pendingVerifiedPawnIoPath: verify.FilePath);

            if (relaunch == ElevationRelaunchOutcome.LaunchedElevated)
            {
                return new PawnIoIntegratedSetupOutcome(
                    Succeeded: true,
                    RequiresElevatedHandoff: true,
                    UserCancelledOrDenied: false,
                    VerifiedPackagePath: verify.FilePath,
                    ResultingDriverState: PawnIoDriverState.NotInstalled,
                    Summary: "Launching elevated SystemPulse Pro to complete silent verified driver installation...");
            }

            bool denied = relaunch == ElevationRelaunchOutcome.CancelledOrDenied;
            string msg = denied
                ? "Windows UAC permission was declined or cancelled. Continuing gracefully in Standard Mode."
                : "Could not launch elevated session. Continuing gracefully in Standard Mode.";
            progress?.Report(new(denied ? PawnIoSetupStage.CancelledOrDenied : PawnIoSetupStage.Failed, 0, msg));
            return new PawnIoIntegratedSetupOutcome(
                Succeeded: false,
                RequiresElevatedHandoff: false,
                UserCancelledOrDenied: denied,
                VerifiedPackagePath: verify.FilePath,
                ResultingDriverState: PawnIoDriverState.NotInstalled,
                Summary: msg);
        }

        // Already running as Administrator: perform silent background install right here inside SystemPulse Pro
        return await CompleteVerifiedDriverInstallElevatedAsync(
            privilegeService,
            verify.FilePath,
            expectedSha256Hex: verify.Sha256Hex,
            progress,
            cancellationToken);
    }

    /// <summary>
    /// Completes silent background PawnIO driver installation inside an already-elevated SystemPulse Pro session,
    /// re-verifying cryptographic integrity before execution and verifying live \\.\PawnIO accessibility afterward.
    /// </summary>
    public static async Task<PawnIoIntegratedSetupOutcome> CompleteVerifiedDriverInstallElevatedAsync(
        ISystemPrivilegeService privilegeService,
        string packagePath,
        string? expectedSha256Hex,
        IProgress<PawnIoSetupProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        progress?.Report(new(PawnIoSetupStage.VerifyingPackage, 70, "Verifying official signed PawnIO package integrity (SHA-256 & Authenticode)..."));
        var check = privilegeService.VerifyPawnIoPackage(packagePath, expectedSha256Hex);
        if (!check.IsValid || !check.SignatureValid)
        {
            progress?.Report(new(PawnIoSetupStage.Failed, 0, check.Summary));
            return new PawnIoIntegratedSetupOutcome(
                Succeeded: false,
                RequiresElevatedHandoff: false,
                UserCancelledOrDenied: false,
                VerifiedPackagePath: null,
                ResultingDriverState: PawnIoDriverState.NotInstalled,
                Summary: check.Summary);
        }

        progress?.Report(new(PawnIoSetupStage.InstallingDriver, 78, "Staging verified package in protected directory and installing PawnIO silently..."));
        var install = await privilegeService.LaunchVerifiedPawnIoInstallerAsync(
            packagePath,
            automatedInstall: true,
            expectedSha256Hex: expectedSha256Hex,
            cancellationToken: cancellationToken);
        if (!install.Succeeded)
        {
            progress?.Report(new(install.UserCancelled ? PawnIoSetupStage.CancelledOrDenied : PawnIoSetupStage.Failed, 0, install.Summary));
            return new PawnIoIntegratedSetupOutcome(
                Succeeded: false,
                RequiresElevatedHandoff: false,
                UserCancelledOrDenied: install.UserCancelled,
                VerifiedPackagePath: packagePath,
                ResultingDriverState: privilegeService.ProbePawnIoDiagnostics().State,
                Summary: install.Summary);
        }

        progress?.Report(new(PawnIoSetupStage.VerifyingDriverAccess, 90, "Verifying PawnIO kernel driver service and device accessibility..."));
        var diag = await privilegeService.WaitForPawnIoAccessibleAsync(
            requireDeviceHandle: true,
            TimeSpan.FromSeconds(6),
            cancellationToken);

        if (diag.State == PawnIoDriverState.RunningAccessible)
        {
            progress?.Report(new(PawnIoSetupStage.ActivatingAdvancedMode, 96, "PawnIO driver verified and accessible. Activating Advanced Mode..."));
            return new PawnIoIntegratedSetupOutcome(
                Succeeded: true,
                RequiresElevatedHandoff: false,
                UserCancelledOrDenied: false,
                VerifiedPackagePath: packagePath,
                ResultingDriverState: diag.State,
                Summary: $"Official signed PawnIO driver ({diag.DriverVersion ?? "verified"}) is running and accessible. Advanced Mode is now active.");
        }

        string postMsg = diag.State == PawnIoDriverState.BlockedOrIncompatible
            ? $"Driver installation finished, but Windows security policy or signature enforcement blocked PawnIO ({diag.Detail}). Security settings remain untouched."
            : $"Driver installation finished, but PawnIO is currently '{diag.StatusLabel}'. Continuing safely.";
        progress?.Report(new(PawnIoSetupStage.Failed, 0, postMsg));
        return new PawnIoIntegratedSetupOutcome(
            Succeeded: false,
            RequiresElevatedHandoff: false,
            UserCancelledOrDenied: false,
            VerifiedPackagePath: packagePath,
            ResultingDriverState: diag.State,
            Summary: postMsg);
    }
}
