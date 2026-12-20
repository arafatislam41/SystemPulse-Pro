using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.App.Services;

/// <summary>
/// Manages native Windows window placement, multi-monitor work-area clamping,
/// Per-Monitor V2 DPI scaling conversion, monitor-disconnect recovery,
/// and reliable normal/maximized state persistence without custom title-bar hacks.
/// </summary>
public sealed class WindowPlacementService : IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly WindowShutdownCoordinator _shutdownCoordinator = new(TimeSpan.FromSeconds(2.5));
    private Window? _attachedWindow;
    private bool _isRestoring;
    private bool _disposed;

    /// <summary>
    /// Optional hook evaluated before real shutdown on Window.Closing.
    /// When it returns true, the window is hidden to the system tray instead of closing.
    /// </summary>
    public Func<bool>? ShouldInterceptCloseToTray { get; set; }

    public WindowPlacementService(ISettingsService settingsService)
    {
        _settingsService = settingsService;
    }

    public Task FlushPlacementAsync(CancellationToken cancellationToken = default)
    {
        PersistSnapshotToMemoryOnly();
        return _shutdownCoordinator.FlushOnceAsync(
            ct => _settingsService.SaveAsync(_settingsService.Current, ct),
            cancellationToken);
    }

    public void Attach(Window window, bool allowRestoreSavedPlacement = true)
    {
        ArgumentNullException.ThrowIfNull(window);
        _attachedWindow = window;

        // Keep native Windows chrome, Snap Layouts, taskbar presence, and system menu intact.
        window.WindowStyle = WindowStyle.SingleBorderWindow;
        window.ResizeMode = ResizeMode.CanResize;
        window.ShowInTaskbar = true;

        if (allowRestoreSavedPlacement)
            ApplySafePlacement(window, _settingsService.Current.MainWindowPlacement);

        window.LocationChanged += OnWindowBoundsChanged;
        window.SizeChanged += OnWindowBoundsChanged;
        window.StateChanged += OnWindowStateChanged;
        window.Closing += OnWindowClosing;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    public void ApplySafePlacement(Window window, SavedWindowPlacement? saved)
    {
        var monitors = EnumerateMonitorWorkAreas(window);
        var resolved = WindowBoundsValidator.ResolvePlacement(
            saved,
            monitors,
            window.MinWidth > 0 ? window.MinWidth : WindowBoundsValidator.DefaultMinWidth,
            window.MinHeight > 0 ? window.MinHeight : WindowBoundsValidator.DefaultMinHeight);

        _isRestoring = true;
        try
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = resolved.Left;
            window.Top = resolved.Top;
            window.Width = resolved.Width;
            window.Height = resolved.Height;
            window.WindowState = resolved.IsMaximized ? WindowState.Maximized : WindowState.Normal;
        }
        finally
        {
            _isRestoring = false;
        }
    }

    public void RecoverWindowIfOffScreen()
    {
        if (_attachedWindow is null || !_attachedWindow.IsLoaded) return;
        if (_attachedWindow.WindowState == WindowState.Minimized) return;

        var current = CaptureCurrentPlacement(_attachedWindow);
        var monitors = EnumerateMonitorWorkAreas(_attachedWindow);
        var resolved = WindowBoundsValidator.ResolvePlacement(
            current,
            monitors,
            _attachedWindow.MinWidth > 0 ? _attachedWindow.MinWidth : WindowBoundsValidator.DefaultMinWidth,
            _attachedWindow.MinHeight > 0 ? _attachedWindow.MinHeight : WindowBoundsValidator.DefaultMinHeight);

        if (resolved.WasClampedOrRecovered)
        {
            _isRestoring = true;
            try
            {
                if (_attachedWindow.WindowState == WindowState.Maximized)
                    _attachedWindow.WindowState = WindowState.Normal;

                _attachedWindow.Left = resolved.Left;
                _attachedWindow.Top = resolved.Top;
                _attachedWindow.Width = resolved.Width;
                _attachedWindow.Height = resolved.Height;
                if (resolved.IsMaximized)
                    _attachedWindow.WindowState = WindowState.Maximized;
            }
            finally
            {
                _isRestoring = false;
            }
        }
    }

    public SavedWindowPlacement CaptureCurrentPlacement(Window window)
    {
        Rect normalRect = window.WindowState == WindowState.Normal
            ? new Rect(window.Left, window.Top, window.ActualWidth > 0 ? window.ActualWidth : window.Width, window.ActualHeight > 0 ? window.ActualHeight : window.Height)
            : (window.RestoreBounds.Width > 0 && window.RestoreBounds.Height > 0
                ? window.RestoreBounds
                : new Rect(window.Left, window.Top, window.Width, window.Height));

        double dpiScale = 1.0;
        try
        {
            dpiScale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        }
        catch { }

        return new SavedWindowPlacement
        {
            NormalLeft = normalRect.Left,
            NormalTop = normalRect.Top,
            NormalWidth = normalRect.Width,
            NormalHeight = normalRect.Height,
            IsMaximized = window.WindowState == WindowState.Maximized,
            LastDpiScale = dpiScale
        };
    }

    public static IReadOnlyList<MonitorWorkArea> EnumerateMonitorWorkAreas(Window? referenceWindow = null)
    {
        var list = new List<MonitorWorkArea>();
        double scaleX = 1.0;
        double scaleY = 1.0;

        try
        {
            if (referenceWindow is not null)
            {
                var source = PresentationSource.FromVisual(referenceWindow);
                if (source?.CompositionTarget is not null)
                {
                    scaleX = source.CompositionTarget.TransformFromDevice.M11;
                    scaleY = source.CompositionTarget.TransformFromDevice.M22;
                }
                else
                {
                    var dpi = VisualTreeHelper.GetDpi(referenceWindow);
                    if (dpi.DpiScaleX > 0) scaleX = 1.0 / dpi.DpiScaleX;
                    if (dpi.DpiScaleY > 0) scaleY = 1.0 / dpi.DpiScaleY;
                }
            }
        }
        catch { }

        try
        {
            MonitorEnumProc callback = (IntPtr hMonitor, IntPtr _, ref NativeRect _, IntPtr _) =>
            {
                var info = new MonitorInfoEx { cbSize = Marshal.SizeOf<MonitorInfoEx>() };
                if (GetMonitorInfoW(hMonitor, ref info))
                {
                    // Per-monitor DPI where available for accurate multi-monitor DIP mapping
                    double monScaleX = scaleX;
                    double monScaleY = scaleY;
                    try
                    {
                        if (GetDpiForMonitor(hMonitor, MdtEffectiveDpi, out uint dpiX, out uint dpiY) == 0 && dpiX >= 96 && dpiY >= 96)
                        {
                            monScaleX = 96.0 / dpiX;
                            monScaleY = 96.0 / dpiY;
                        }
                    }
                    catch { }

                    double left = info.rcWork.Left * monScaleX;
                    double top = info.rcWork.Top * monScaleY;
                    double width = Math.Max(0, (info.rcWork.Right - info.rcWork.Left) * monScaleX);
                    double height = Math.Max(0, (info.rcWork.Bottom - info.rcWork.Top) * monScaleY);
                    bool isPrimary = (info.dwFlags & MonitorInfoPrimary) != 0;

                    if (width > 0 && height > 0)
                        list.Add(new MonitorWorkArea(left, top, width, height, isPrimary, info.szDevice ?? string.Empty));
                }
                return true;
            };

            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        }
        catch { }

        if (list.Count == 0)
        {
            var wa = SystemParameters.WorkArea;
            list.Add(new MonitorWorkArea(wa.Left, wa.Top, wa.Width, wa.Height, IsPrimary: true, "Primary"));
        }

        return list;
    }

    private void OnWindowBoundsChanged(object? sender, EventArgs e)
    {
        if (_isRestoring || _attachedWindow is null) return;
        if (_attachedWindow.WindowState != WindowState.Normal) return;
        PersistSnapshotToMemoryOnly();
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (_isRestoring || _attachedWindow is null) return;
        if (_attachedWindow.WindowState == WindowState.Minimized) return;
        PersistSnapshotToMemoryOnly();
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_attachedWindow is null) return;
        PersistSnapshotToMemoryOnly();

        if (ShouldInterceptCloseToTray?.Invoke() == true)
        {
            e.Cancel = true;
            return;
        }

        var window = _attachedWindow;
        bool shouldCancelForAsyncFlush = _shutdownCoordinator.TryBeginWindowClose(
            flushAsync: ct => _settingsService.SaveAsync(_settingsService.Current, ct),
            completeCloseOnUi: () =>
            {
                try
                {
                    _ = window.Dispatcher.BeginInvoke(() =>
                    {
                        try { window.Close(); } catch { }
                    });
                }
                catch { }
            });
        if (shouldCancelForAsyncFlush)
            e.Cancel = true;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_attachedWindow is null) return;
        try
        {
            _attachedWindow.Dispatcher.BeginInvoke(RecoverWindowIfOffScreen);
        }
        catch { }
    }

    private void PersistSnapshotToMemoryOnly()
    {
        if (_attachedWindow is null) return;
        var captured = CaptureCurrentPlacement(_attachedWindow);
        if (captured.HasValidPosition)
            _settingsService.Current.MainWindowPlacement = captured;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        if (_attachedWindow is not null)
        {
            _attachedWindow.LocationChanged -= OnWindowBoundsChanged;
            _attachedWindow.SizeChanged -= OnWindowBoundsChanged;
            _attachedWindow.StateChanged -= OnWindowStateChanged;
            _attachedWindow.Closing -= OnWindowClosing;
            _attachedWindow = null;
        }
    }

    private const uint MonitorInfoPrimary = 0x00000001;
    private const int MdtEffectiveDpi = 0;

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref NativeRect lprcMonitor, IntPtr dwData);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int cbSize;
        public NativeRect rcMonitor;
        public NativeRect rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MonitorInfoEx lpmi);

    [DllImport("shcore.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);
}
