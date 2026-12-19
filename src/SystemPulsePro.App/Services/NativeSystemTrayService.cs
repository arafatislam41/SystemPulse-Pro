using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using SystemPulsePro.Core.Analytics;

namespace SystemPulsePro.App.Services;

/// <summary>
/// Pure native Win32 Shell_NotifyIconW system tray integration (zero WinForms dependency).
/// Supports high-DPI app icons, live telemetry tooltips (&lt;= 127 chars), localized Dark/Light context menu,
/// one-time background balloon notifications, automatic Explorer.exe restart recovery (TaskbarCreated),
/// and guaranteed NIM_DELETE cleanup with zero orphaned icons.
/// </summary>
public sealed class NativeSystemTrayService : IDisposable
{
    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NimSetVersion = 0x00000004;
    private const uint NotifyIconVersion4 = 4;

    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint NifInfo = 0x00000010;
    private const uint NifShowTip = 0x00000080;

    private const uint NiifInfo = 0x00000001;
    private const uint NiifWarning = 0x00000002;

    private const int WmAppTrayCallback = 0x8000 + 0x42;
    private const int WmLButtonUp = 0x0202;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonUp = 0x0205;
    private const int WmContextMenu = 0x007B;
    private const uint TrayIconUid = 0x53505001;

    private readonly LocalizationService _localization;
    private HwndSource? _messageWindow;
    private IntPtr _iconHandle;
    private bool _ownsIconHandle;
    private uint _taskbarCreatedMsg;
    private bool _isAdded;
    private bool _disposed;
    private string _lastTooltip = "SystemPulse Pro";
    private ContextMenu? _activeContextMenu;

    public Func<bool>? IsMonitoringPausedProvider { get; set; }
    public Func<bool>? AreNotificationsEnabledProvider { get; set; }
    public Func<bool>? IsActiveWorkloadRunningProvider { get; set; }

    public event Action? OpenRequested;
    public event Action? QuickOverviewRequested;
    public event Action? TogglePauseMonitoringRequested;
    public event Action? ToggleNotificationsRequested;
    public event Action? OpenSettingsRequested;
    public event Action? EmergencyStopRequested;
    public event Action? ExitRequested;

    public bool IsIconRegistered => _isAdded && !_disposed;

    public NativeSystemTrayService(LocalizationService localization)
    {
        _localization = localization;
    }

    public bool Initialize()
    {
        if (_disposed || _isAdded) return _isAdded;

        try
        {
            var parameters = new HwndSourceParameters("SystemPulsePro_TrayMessageHost")
            {
                Width = 0,
                Height = 0,
                PositionX = 0,
                PositionY = 0,
                WindowStyle = 0
            };

            _messageWindow = new HwndSource(parameters);
            _messageWindow.AddHook(WndProc);
            _taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");

            (_iconHandle, _ownsIconHandle) = LoadBestTrayIconHandle();
            return AddOrRestoreTrayIcon();
        }
        catch
        {
            return false;
        }
    }

    public void UpdateTooltip(string tooltip)
    {
        if (_disposed || !_isAdded || _messageWindow is null) return;

        string safeTip = string.IsNullOrWhiteSpace(tooltip) ? "SystemPulse Pro" : tooltip;
        if (safeTip.Length > SystemTrayTooltipFormatter.MaxWin32TooltipLength)
            safeTip = safeTip[..(SystemTrayTooltipFormatter.MaxWin32TooltipLength - 1)] + "…";

        if (string.Equals(_lastTooltip, safeTip, StringComparison.Ordinal))
            return;

        _lastTooltip = safeTip;

        var data = CreateBaseData(NifTip | NifShowTip);
        data.szTip = safeTip;
        Shell_NotifyIconW(NimModify, ref data);
    }

    public void ShowBalloonNotification(string title, string message, bool isWarning = false)
    {
        if (_disposed || !_isAdded || _messageWindow is null) return;

        string safeTitle = Truncate(title, 63);
        string safeMsg = Truncate(message, 255);

        var data = CreateBaseData(NifInfo | NifShowTip);
        data.szInfoTitle = safeTitle;
        data.szInfo = safeMsg;
        data.dwInfoFlags = isWarning ? NiifWarning : NiifInfo;
        data.uTimeoutOrVersion = 6000;
        Shell_NotifyIconW(NimModify, ref data);
    }

    /// <summary>
    /// Re-registers the tray icon when Windows Explorer restarts (TaskbarCreated broadcast).
    /// </summary>
    public bool HandleExplorerRestart()
    {
        if (_disposed || _messageWindow is null) return false;
        _isAdded = false;
        return AddOrRestoreTrayIcon();
    }

    private bool AddOrRestoreTrayIcon()
    {
        if (_disposed || _messageWindow is null) return false;

        var data = CreateBaseData(NifMessage | NifIcon | NifTip | NifShowTip);
        data.uCallbackMessage = WmAppTrayCallback;
        data.hIcon = _iconHandle;
        data.szTip = _lastTooltip;

        // Prevent duplicate icons if Explorer already holds an entry
        Shell_NotifyIconW(NimDelete, ref data);
        bool added = Shell_NotifyIconW(NimAdd, ref data);
        if (added)
        {
            data.uTimeoutOrVersion = NotifyIconVersion4;
            Shell_NotifyIconW(NimSetVersion, ref data);
            _isAdded = true;
        }
        return added;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_taskbarCreatedMsg != 0 && (uint)msg == _taskbarCreatedMsg)
        {
            HandleExplorerRestart();
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == WmAppTrayCallback)
        {
            int mouseEvent = unchecked((int)(lParam.ToInt64() & 0xFFFF));
            if (mouseEvent == WmLButtonDblClk)
            {
                OpenRequested?.Invoke();
                handled = true;
            }
            else if (mouseEvent == WmLButtonUp)
            {
                QuickOverviewRequested?.Invoke();
                handled = true;
            }
            else if (mouseEvent == WmRButtonUp || mouseEvent == WmContextMenu)
            {
                ShowLocalizedContextMenu();
                handled = true;
            }
        }

        return IntPtr.Zero;
    }

    private void ShowLocalizedContextMenu()
    {
        if (_disposed || _messageWindow is null) return;

        try
        {
            if (_activeContextMenu is not null)
                _activeContextMenu.IsOpen = false;

            bool isPaused = IsMonitoringPausedProvider?.Invoke() ?? false;
            bool notifEnabled = AreNotificationsEnabledProvider?.Invoke() ?? true;
            bool workloadRunning = IsActiveWorkloadRunningProvider?.Invoke() ?? false;

            var menu = new ContextMenu
            {
                Placement = PlacementMode.MousePoint,
                StaysOpen = false
            };

            menu.Items.Add(CreateMenuItem(_localization.Get("Tray.Menu.Open"), () => OpenRequested?.Invoke(), isBold: true));
            menu.Items.Add(CreateMenuItem(_localization.Get("Tray.Menu.QuickOverview"), () => QuickOverviewRequested?.Invoke()));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem(
                _localization.Get(isPaused ? "Tray.Menu.ResumeMonitoring" : "Tray.Menu.PauseMonitoring"),
                () => TogglePauseMonitoringRequested?.Invoke()));
            menu.Items.Add(CreateMenuItem(
                _localization.Get(notifEnabled ? "Tray.Menu.DisableNotifications" : "Tray.Menu.EnableNotifications"),
                () => ToggleNotificationsRequested?.Invoke()));
            menu.Items.Add(CreateMenuItem(_localization.Get("Tray.Menu.Settings"), () => OpenSettingsRequested?.Invoke()));

            if (workloadRunning)
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(CreateMenuItem(_localization.Get("Tray.Menu.EmergencyStop"), () => EmergencyStopRequested?.Invoke(), isBold: true));
            }

            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem(_localization.Get("Tray.Menu.Exit"), () => ExitRequested?.Invoke()));

            _activeContextMenu = menu;
            SetForegroundWindow(_messageWindow.Handle);
            menu.IsOpen = true;
        }
        catch { }
    }

    private static MenuItem CreateMenuItem(string header, Action onClick, bool isBold = false)
    {
        var item = new MenuItem { Header = header };
        if (isBold)
            item.FontWeight = FontWeights.SemiBold;
        item.Click += (_, _) => onClick();
        return item;
    }

    private NOTIFYICONDATAW CreateBaseData(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _messageWindow?.Handle ?? IntPtr.Zero,
        uID = TrayIconUid,
        uFlags = flags
    };

    private static (IntPtr Handle, bool OwnsHandle) LoadBestTrayIconHandle()
    {
        try
        {
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath) || !exePath.EndsWith("SystemPulsePro.exe", StringComparison.OrdinalIgnoreCase))
            {
                string localExe = Path.Combine(AppContext.BaseDirectory, "SystemPulsePro.exe");
                if (File.Exists(localExe))
                    exePath = localExe;
            }

            if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
            {
                var smallIcons = new IntPtr[1];
                uint extracted = ExtractIconExW(exePath!, 0, null, smallIcons, 1);
                if (extracted > 0 && smallIcons[0] != IntPtr.Zero)
                    return (smallIcons[0], true);
            }
        }
        catch { }

        // Fallback to standard Windows application icon (shared handle — do not destroy)
        return (LoadIconW(IntPtr.Zero, (IntPtr)32512), false);
    }

    private static string Truncate(string? value, int maxLen)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.Length <= maxLen ? value : value[..(maxLen - 1)] + "…";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            if (_activeContextMenu is not null)
            {
                _activeContextMenu.IsOpen = false;
                _activeContextMenu = null;
            }
        }
        catch { }

        try
        {
            if (_isAdded && _messageWindow is not null)
            {
                var data = CreateBaseData(0);
                Shell_NotifyIconW(NimDelete, ref data);
                _isAdded = false;
            }
        }
        catch { }

        try
        {
            if (_ownsIconHandle && _iconHandle != IntPtr.Zero)
            {
                DestroyIcon(_iconHandle);
                _iconHandle = IntPtr.Zero;
            }
        }
        catch { }

        try
        {
            if (_messageWindow is not null)
            {
                _messageWindow.RemoveHook(WndProc);
                _messageWindow.Dispose();
                _messageWindow = null;
            }
        }
        catch { }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(string lpszFile, int nIconIndex, IntPtr[]? phiconLarge, IntPtr[]? phiconSmall, uint nIcons);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
