namespace SystemPulsePro.Core.Models;

/// <summary>
/// Persisted window geometry & monitor placement for native Windows window management.
/// Always stores normal (restored) bounds separately from maximized state so un-maximizing
/// returns the window cleanly to its previous normal position and size.
/// </summary>
public sealed class SavedWindowPlacement
{
    public double NormalLeft { get; set; } = double.NaN;
    public double NormalTop { get; set; } = double.NaN;
    public double NormalWidth { get; set; } = 1360;
    public double NormalHeight { get; set; } = 840;
    public bool IsMaximized { get; set; }
    public string? MonitorDeviceName { get; set; }
    public double LastDpiScale { get; set; } = 1.0;

    public bool HasValidPosition =>
        !double.IsNaN(NormalLeft) && !double.IsInfinity(NormalLeft) &&
        !double.IsNaN(NormalTop) && !double.IsInfinity(NormalTop) &&
        !double.IsNaN(NormalWidth) && !double.IsInfinity(NormalWidth) && NormalWidth > 0 &&
        !double.IsNaN(NormalHeight) && !double.IsInfinity(NormalHeight) && NormalHeight > 0;
}

public readonly record struct MonitorWorkArea(
    double Left,
    double Top,
    double Width,
    double Height,
    bool IsPrimary,
    string DeviceName = "")
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
}

public readonly record struct ResolvedWindowPlacement(
    double Left,
    double Top,
    double Width,
    double Height,
    bool IsMaximized,
    bool WasClampedOrRecovered,
    string RecoveryReason);

/// <summary>
/// Pure, DPI-independent multi-monitor window bounds resolver.
/// Guarantees that windows never open larger than the active monitor working area
/// (never overlapping the Windows taskbar) and always recover cleanly onto a connected monitor
/// if a secondary monitor is disconnected or saved coordinates are corrupted/off-screen.
/// </summary>
public static class WindowBoundsValidator
{
    public const double DefaultWidth = 1360;
    public const double DefaultHeight = 840;
    public const double DefaultMinWidth = 880;
    public const double DefaultMinHeight = 520;

    public static ResolvedWindowPlacement ResolvePlacement(
        SavedWindowPlacement? saved,
        IReadOnlyList<MonitorWorkArea> monitors,
        double minWidth = DefaultMinWidth,
        double minHeight = DefaultMinHeight)
    {
        if (monitors is null || monitors.Count == 0)
        {
            var fallback = new MonitorWorkArea(0, 0, 1280, 720, true, "Primary");
            return CenterWithinWorkArea(fallback, DefaultWidth, DefaultHeight, minWidth, minHeight, isMaximized: false, recovered: true, "No monitor geometry available; centered in safe fallback work area.");
        }

        var primary = monitors.FirstOrDefault(m => m.IsPrimary);
        if (primary.Width <= 0 || primary.Height <= 0)
            primary = monitors[0];

        if (saved is null || !saved.HasValidPosition)
        {
            return CenterWithinWorkArea(primary, DefaultWidth, DefaultHeight, minWidth, minHeight, isMaximized: false, recovered: false, "Centered cleanly within primary monitor working area.");
        }

        // Find the connected monitor with largest overlap area with the saved normal rectangle.
        MonitorWorkArea? bestMonitor = null;
        double bestOverlapArea = 0;

        foreach (var mon in monitors)
        {
            if (mon.Width <= 0 || mon.Height <= 0) continue;

            double overlapLeft = Math.Max(saved.NormalLeft, mon.Left);
            double overlapTop = Math.Max(saved.NormalTop, mon.Top);
            double overlapRight = Math.Min(saved.NormalLeft + saved.NormalWidth, mon.Right);
            double overlapBottom = Math.Min(saved.NormalTop + saved.NormalHeight, mon.Bottom);

            double ow = overlapRight - overlapLeft;
            double oh = overlapBottom - overlapTop;
            if (ow > 0 && oh > 0)
            {
                double area = ow * oh;
                if (area > bestOverlapArea)
                {
                    bestOverlapArea = area;
                    bestMonitor = mon;
                }
            }
        }

        // Require meaningful visible overlap (at least 120x60 DIPs visible on a connected monitor)
        // AND ensure the window title bar top sits within a reachable monitor region.
        bool titleBarReachable = bestMonitor is MonitorWorkArea bm &&
                                 saved.NormalTop >= bm.Top - 8 &&
                                 saved.NormalTop <= bm.Bottom - 40 &&
                                 bestOverlapArea >= 120 * 60;

        if (bestMonitor is null || !titleBarReachable)
        {
            return CenterWithinWorkArea(
                primary,
                saved.NormalWidth,
                saved.NormalHeight,
                minWidth,
                minHeight,
                saved.IsMaximized,
                recovered: true,
                "Saved window coordinates were outside currently connected monitors; recovered onto primary monitor.");
        }

        var target = bestMonitor.Value;
        double effectiveMinW = Math.Min(minWidth, target.Width);
        double effectiveMinH = Math.Min(minHeight, target.Height);

        double width = Math.Clamp(saved.NormalWidth, effectiveMinW, target.Width);
        double height = Math.Clamp(saved.NormalHeight, effectiveMinH, target.Height);
        double left = Math.Clamp(saved.NormalLeft, target.Left, Math.Max(target.Left, target.Right - width));
        double top = Math.Clamp(saved.NormalTop, target.Top, Math.Max(target.Top, target.Bottom - height));

        bool clamped = Math.Abs(width - saved.NormalWidth) > 0.5 ||
                       Math.Abs(height - saved.NormalHeight) > 0.5 ||
                       Math.Abs(left - saved.NormalLeft) > 0.5 ||
                       Math.Abs(top - saved.NormalTop) > 0.5;

        return new ResolvedWindowPlacement(
            Left: Math.Round(left),
            Top: Math.Round(top),
            Width: Math.Round(width),
            Height: Math.Round(height),
            IsMaximized: saved.IsMaximized,
            WasClampedOrRecovered: clamped,
            RecoveryReason: clamped
                ? "Clamped saved window bounds to stay inside active monitor working area."
                : "Restored saved window bounds cleanly.");
    }

    private static ResolvedWindowPlacement CenterWithinWorkArea(
        MonitorWorkArea area,
        double preferredWidth,
        double preferredHeight,
        double minWidth,
        double minHeight,
        bool isMaximized,
        bool recovered,
        string reason)
    {
        double maxInitialW = area.Width <= preferredWidth ? area.Width * 0.96 : preferredWidth;
        double maxInitialH = area.Height <= preferredHeight ? area.Height * 0.94 : preferredHeight;

        double effectiveMinW = Math.Min(minWidth, area.Width);
        double effectiveMinH = Math.Min(minHeight, area.Height);

        double width = Math.Clamp(maxInitialW, effectiveMinW, area.Width);
        double height = Math.Clamp(maxInitialH, effectiveMinH, area.Height);

        double left = area.Left + Math.Max(0, (area.Width - width) / 2.0);
        double top = area.Top + Math.Max(0, (area.Height - height) / 2.0);

        return new ResolvedWindowPlacement(
            Left: Math.Round(left),
            Top: Math.Round(top),
            Width: Math.Round(width),
            Height: Math.Round(height),
            IsMaximized: isMaximized,
            WasClampedOrRecovered: recovered || width < preferredWidth - 0.5 || height < preferredHeight - 0.5,
            RecoveryReason: reason);
    }
}
