namespace SystemPulsePro.Core.Services;

public enum TrayWindowAction
{
    AllowRealClose,
    HideToTray,
    KeepInTaskbar
}

public sealed record TrayCloseContext(
    bool CloseToSystemTray,
    bool IsExplicitExitRequested,
    bool IsSystemSessionEnding,
    bool IsUpdateOrInstallerExit,
    bool IsAutomatedRun,
    bool IsActiveDiagnosticRunning,
    bool ShowBackgroundNotifications,
    bool HasShownBackgroundTrayNotice);

public sealed record TrayCloseDecision(
    TrayWindowAction Action,
    bool ShouldShowOneTimeBackgroundNotice,
    bool ShouldShowActiveWorkloadNotice);

/// <summary>
/// Pure, deterministic policy evaluator governing Close-to-Tray, Minimize-to-Tray,
/// safe OS shutdown / updater bypass, and background polling interval preservation during active workloads.
/// </summary>
public static class TrayClosePolicyEvaluator
{
    public const int MinBackgroundRefreshMs = 2000;
    public const int MaxBackgroundRefreshMs = 60000;

    public static TrayCloseDecision EvaluateWindowClose(TrayCloseContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        // NEVER intercept explicit exit, Windows shutdown/logoff/restart, updater/installer exit, or automated CLI runs.
        if (ctx.IsExplicitExitRequested ||
            ctx.IsSystemSessionEnding ||
            ctx.IsUpdateOrInstallerExit ||
            ctx.IsAutomatedRun ||
            !ctx.CloseToSystemTray)
        {
            return new TrayCloseDecision(
                TrayWindowAction.AllowRealClose,
                ShouldShowOneTimeBackgroundNotice: false,
                ShouldShowActiveWorkloadNotice: false);
        }

        bool showWorkloadNotice = ctx.IsActiveDiagnosticRunning && ctx.ShowBackgroundNotifications;
        bool showOneTimeNotice = !ctx.IsActiveDiagnosticRunning &&
                                 ctx.ShowBackgroundNotifications &&
                                 !ctx.HasShownBackgroundTrayNotice;

        return new TrayCloseDecision(
            TrayWindowAction.HideToTray,
            ShouldShowOneTimeBackgroundNotice: showOneTimeNotice,
            ShouldShowActiveWorkloadNotice: showWorkloadNotice);
    }

    public static TrayWindowAction EvaluateWindowMinimize(bool minimizeToSystemTray, bool isAutomatedRun)
    {
        if (isAutomatedRun || !minimizeToSystemTray)
            return TrayWindowAction.KeepInTaskbar;

        return TrayWindowAction.HideToTray;
    }

    /// <summary>
    /// Computes the effective telemetry polling interval.
    /// NEVER slows down safety monitoring while an active stress test or benchmark workload is running.
    /// </summary>
    public static int ResolveEffectivePollingIntervalMs(
        int foregroundIntervalMs,
        int backgroundIntervalMs,
        bool isHiddenInTray,
        bool isActiveDiagnosticRunning)
    {
        int fg = Math.Clamp(foregroundIntervalMs, 1000, 10000);
        if (isActiveDiagnosticRunning)
            return Math.Min(fg, 2000);

        if (!isHiddenInTray)
            return fg;

        int bg = Math.Clamp(backgroundIntervalMs, MinBackgroundRefreshMs, MaxBackgroundRefreshMs);
        return Math.Max(fg, bg);
    }
}
