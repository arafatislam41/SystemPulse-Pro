using System.Collections.ObjectModel;
using System.Management;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace SystemPulsePro.App.Views;

/// <summary>
/// Genuine interactive hardware test dialogs for Microphone (Win32 winmm waveIn live RMS meter),
/// Webcam (Win32 avicap32 HwndHost live local preview), and USB (Win32 WM_DEVICECHANGE arrival/removal + WMI speed).
/// All capture requires explicit user activation, never records to disk, and disposes native handles on close.
/// </summary>
internal static class InteractivePeripheralTestDialogs
{
    public sealed record PeripheralDialogResult(bool Confirmed, bool Passed, string Notes);

    // =========================================================================
    // 1. MICROPHONE LIVE LEVEL METER (Native Win32 winmm.dll waveIn)
    // =========================================================================
    public static PeripheralDialogResult RunMicrophoneTest(Window? owner)
    {
        var devices = EnumerateWaveInDevices();
        var deviceCombo = new ComboBox { ItemsSource = devices, Margin = new Thickness(0, 4, 0, 10) };
        if (devices.Count > 0) deviceCombo.SelectedIndex = 0;

        var statusText = new TextBlock
        {
            Text = devices.Count == 0
                ? "No audio input (microphone) devices detected by Windows."
                : $"Detected {devices.Count} input device(s). Click Start Capture to test live microphone input level (audio is never recorded or saved).",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Margin = new Thickness(0, 0, 0, 10)
        };

        var levelBar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 18, Value = 0, Margin = new Thickness(0, 0, 0, 6) };
        var peakText = new TextBlock { Text = "Live Level: 0% (Peak: 0%)", FontSize = 12, Margin = new Thickness(0, 0, 0, 12) };

        var startBtn = new Button { Content = "Start Capture", Width = 115, Height = 30, Margin = new Thickness(0, 0, 8, 0), IsEnabled = devices.Count > 0 };
        var stopBtn = new Button { Content = "Stop Capture", Width = 110, Height = 30, Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
        var passBtn = new Button { Content = "Mark Pass", Width = 95, Height = 30, Margin = new Thickness(0, 0, 8, 0) };
        var issueBtn = new Button { Content = "Report Issue", Width = 105, Height = 30 };

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        btnRow.Children.Add(startBtn);
        btnRow.Children.Add(stopBtn);
        btnRow.Children.Add(passBtn);
        btnRow.Children.Add(issueBtn);

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(new TextBlock { Text = "Microphone Input Device:", FontWeight = FontWeights.SemiBold, FontSize = 12 });
        root.Children.Add(deviceCombo);
        root.Children.Add(statusText);
        root.Children.Add(levelBar);
        root.Children.Add(peakText);
        root.Children.Add(btnRow);

        var win = new Window
        {
            Title = "Microphone Live Level Test",
            Width = 480,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
            ResizeMode = ResizeMode.NoResize,
            Content = root
        };

        IntPtr hWaveIn = IntPtr.Zero;
        GCHandle bufPin = default;
        GCHandle hdrPin = default;
        byte[]? pcmBuf = null;
        double peakObserved = 0;
        bool isCapturing = false;
        var pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };

        void StopCapture()
        {
            pollTimer.Stop();
            isCapturing = false;
            if (hWaveIn != IntPtr.Zero)
            {
                try { waveInStop(hWaveIn); } catch { }
                try { waveInReset(hWaveIn); } catch { }
                if (hdrPin.IsAllocated)
                {
                    try { waveInUnprepareHeader(hWaveIn, hdrPin.AddrOfPinnedObject(), Marshal.SizeOf<WaveHdr>()); } catch { }
                }
                try { waveInClose(hWaveIn); } catch { }
                hWaveIn = IntPtr.Zero;
            }
            if (hdrPin.IsAllocated) hdrPin.Free();
            if (bufPin.IsAllocated) bufPin.Free();
            pcmBuf = null;
            startBtn.IsEnabled = devices.Count > 0;
            stopBtn.IsEnabled = false;
        }

        pollTimer.Tick += (_, _) =>
        {
            if (!isCapturing || hWaveIn == IntPtr.Zero || pcmBuf is null || !hdrPin.IsAllocated) return;
            var hdr = Marshal.PtrToStructure<WaveHdr>(hdrPin.AddrOfPinnedObject());
            if ((hdr.dwFlags & 0x00000001) != 0) // WHDR_DONE
            {
                int bytes = (int)Math.Min(hdr.dwBytesRecorded, pcmBuf.Length);
                double sumSq = 0;
                int samples = bytes / 2;
                for (int i = 0; i + 1 < bytes; i += 2)
                {
                    short s = BitConverter.ToInt16(pcmBuf, i);
                    double norm = s / 32768.0;
                    sumSq += norm * norm;
                }
                double rms = samples > 0 ? Math.Sqrt(sumSq / samples) : 0;
                double pct = Math.Clamp(rms * 280.0, 0, 100);
                if (pct > peakObserved) peakObserved = pct;
                levelBar.Value = pct;
                peakText.Text = $"Live Level: {pct:F0}% (Peak: {peakObserved:F0}%)";

                // Re-queue buffer cleanly
                hdr.dwFlags &= ~0x00000001u;
                hdr.dwBytesRecorded = 0;
                Marshal.StructureToPtr(hdr, hdrPin.AddrOfPinnedObject(), false);
                waveInAddBuffer(hWaveIn, hdrPin.AddrOfPinnedObject(), Marshal.SizeOf<WaveHdr>());
            }
        };

        startBtn.Click += (_, _) =>
        {
            StopCapture();
            uint devId = (uint)Math.Max(0, deviceCombo.SelectedIndex);
            var fmt = new WaveFormatEx
            {
                wFormatTag = 1,
                nChannels = 1,
                nSamplesPerSec = 16000,
                wBitsPerSample = 16,
                nBlockAlign = 2,
                nAvgBytesPerSec = 32000,
                cbSize = 0
            };

            int rc = waveInOpen(out hWaveIn, devId, ref fmt, IntPtr.Zero, IntPtr.Zero, 0);
            if (rc != 0 || hWaveIn == IntPtr.Zero)
            {
                statusText.Text = $"Unable to open microphone device (WinMM error {rc}). Check Windows Privacy > Microphone settings.";
                return;
            }

            pcmBuf = new byte[3200]; // 100ms @ 16kHz 16-bit mono
            bufPin = GCHandle.Alloc(pcmBuf, GCHandleType.Pinned);
            var hdr = new WaveHdr
            {
                lpData = bufPin.AddrOfPinnedObject(),
                dwBufferLength = (uint)pcmBuf.Length
            };
            hdrPin = GCHandle.Alloc(hdr, GCHandleType.Pinned);

            waveInPrepareHeader(hWaveIn, hdrPin.AddrOfPinnedObject(), Marshal.SizeOf<WaveHdr>());
            waveInAddBuffer(hWaveIn, hdrPin.AddrOfPinnedObject(), Marshal.SizeOf<WaveHdr>());
            waveInStart(hWaveIn);

            isCapturing = true;
            startBtn.IsEnabled = false;
            stopBtn.IsEnabled = true;
            statusText.Text = "Microphone capture active — speak normally to verify the live level meter.";
            pollTimer.Start();
        };

        stopBtn.Click += (_, _) =>
        {
            StopCapture();
            statusText.Text = "Capture stopped and audio device released.";
        };

        PeripheralDialogResult result = new(false, false, string.Empty);
        passBtn.Click += (_, _) =>
        {
            string dev = deviceCombo.SelectedItem?.ToString() ?? "Detected Mic";
            result = new(true, true, $"User confirmed microphone '{dev}' passed (peak level {peakObserved:F0}%).");
            win.Close();
        };
        issueBtn.Click += (_, _) =>
        {
            string dev = deviceCombo.SelectedItem?.ToString() ?? "No Mic";
            result = new(true, false, $"User reported microphone issue on '{dev}' (peak level {peakObserved:F0}%).");
            win.Close();
        };
        win.Closed += (_, _) => StopCapture();

        win.ShowDialog();
        return result;
    }

    // =========================================================================
    // 2. WEBCAM LIVE LOCAL PREVIEW (Native Win32 avicap32.dll + WMI)
    // =========================================================================
    public static PeripheralDialogResult RunWebcamTest(Window? owner)
    {
        var cameras = EnumerateCameraDevices();
        var camCombo = new ComboBox { ItemsSource = cameras, Margin = new Thickness(0, 4, 0, 8) };
        if (cameras.Count > 0) camCombo.SelectedIndex = 0;

        var statusText = new TextBlock
        {
            Text = cameras.Count == 0
                ? "No local camera devices detected by Windows."
                : $"Detected {cameras.Count} camera device(s). Click Start Preview to activate local camera preview (video is never recorded).",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Margin = new Thickness(0, 0, 0, 8)
        };

        var resolutionText = new TextBlock { Text = "Resolution: Inactive", FontSize = 11.5, Margin = new Thickness(0, 0, 0, 8) };
        var previewBorder = new Border
        {
            Height = 240,
            Background = Brushes.Black,
            BorderBrush = Brushes.SlateGray,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 10),
            Child = new TextBlock
            {
                Text = "Camera Preview Inactive (Requires Explicit Activation)",
                Foreground = Brushes.LightGray,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        var startBtn = new Button { Content = "Start Preview", Width = 115, Height = 30, Margin = new Thickness(0, 0, 8, 0), IsEnabled = cameras.Count > 0 };
        var stopBtn = new Button { Content = "Stop Preview", Width = 110, Height = 30, Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
        var passBtn = new Button { Content = "Mark Pass", Width = 95, Height = 30, Margin = new Thickness(0, 0, 8, 0) };
        var issueBtn = new Button { Content = "Report Issue", Width = 105, Height = 30 };

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        btnRow.Children.Add(startBtn);
        btnRow.Children.Add(stopBtn);
        btnRow.Children.Add(passBtn);
        btnRow.Children.Add(issueBtn);

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(new TextBlock { Text = "Camera Device:", FontWeight = FontWeights.SemiBold, FontSize = 12 });
        root.Children.Add(camCombo);
        root.Children.Add(statusText);
        root.Children.Add(resolutionText);
        root.Children.Add(previewBorder);
        root.Children.Add(btnRow);

        var win = new Window
        {
            Title = "Webcam Local Preview Test",
            Width = 520,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
            ResizeMode = ResizeMode.NoResize,
            Content = root
        };

        AviCapPreviewHost? host = null;
        string lastResolution = "N/A";

        void StopPreview()
        {
            if (host is not null)
            {
                try { host.DisconnectAndDispose(); } catch { }
                host = null;
            }
            previewBorder.Child = new TextBlock
            {
                Text = "Camera Preview Stopped — Device Released",
                Foreground = Brushes.LightGray,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            startBtn.IsEnabled = cameras.Count > 0;
            stopBtn.IsEnabled = false;
        }

        startBtn.Click += (_, _) =>
        {
            StopPreview();
            int driverIdx = Math.Max(0, camCombo.SelectedIndex);
            host = new AviCapPreviewHost(driverIdx);
            previewBorder.Child = host;
            host.Loaded += (_, _) =>
            {
                if (host.TryConnect(out string resText))
                {
                    lastResolution = resText;
                    resolutionText.Text = $"Resolution: {resText}";
                    statusText.Text = "Live local camera preview active.";
                    startBtn.IsEnabled = false;
                    stopBtn.IsEnabled = true;
                }
                else
                {
                    statusText.Text = "Could not connect to camera via legacy VFW capture (camera may be in use or restricted by Windows Camera Privacy settings).";
                    StopPreview();
                }
            };
        };

        stopBtn.Click += (_, _) => StopPreview();

        PeripheralDialogResult result = new(false, false, string.Empty);
        passBtn.Click += (_, _) =>
        {
            string cam = camCombo.SelectedItem?.ToString() ?? "Camera";
            result = new(true, true, $"User confirmed webcam '{cam}' passed (Resolution: {lastResolution}).");
            win.Close();
        };
        issueBtn.Click += (_, _) =>
        {
            string cam = camCombo.SelectedItem?.ToString() ?? "No Camera";
            result = new(true, false, $"User reported webcam issue on '{cam}'.");
            win.Close();
        };
        win.Closed += (_, _) => StopPreview();

        win.ShowDialog();
        return result;
    }

    // =========================================================================
    // 3. USB LIVE ARRIVAL / REMOVAL & SPEED CHECK (WM_DEVICECHANGE + WMI)
    // =========================================================================
    public static PeripheralDialogResult RunUsbPortTest(Window? owner)
    {
        var events = new ObservableCollection<string>();
        var currentDevices = EnumerateUsbDevices();
        int arrivals = 0, removals = 0;

        var summaryText = new TextBlock
        {
            Text = $"Currently detected USB devices: {currentDevices.Count}. Plug or unplug a USB device into each port you want to verify. Untested ports are NOT automatically marked as passing.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Margin = new Thickness(0, 0, 0, 8)
        };

        var counterText = new TextBlock { Text = "Live Events — Arrivals: 0 · Removals: 0", FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(0, 0, 0, 8) };
        var eventList = new ListBox { ItemsSource = events, Height = 190, Margin = new Thickness(0, 0, 0, 12), FontFamily = new FontFamily("Consolas"), FontSize = 11 };

        events.Add($"[{DateTime.Now:HH:mm:ss}] Baseline USB devices ({currentDevices.Count}):");
        foreach (var d in currentDevices.Take(12))
            events.Add($"  • {d}");

        var passBtn = new Button { Content = "Mark Tested Ports Pass", Width = 155, Height = 30, Margin = new Thickness(0, 0, 8, 0) };
        var issueBtn = new Button { Content = "Report Port Issue", Width = 125, Height = 30 };

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        btnRow.Children.Add(passBtn);
        btnRow.Children.Add(issueBtn);

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(summaryText);
        root.Children.Add(counterText);
        root.Children.Add(eventList);
        root.Children.Add(btnRow);

        var win = new Window
        {
            Title = "USB Port Arrival & Removal Test",
            Width = 560,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
            ResizeMode = ResizeMode.NoResize,
            Content = root
        };

        HwndSource? hwndSrc = null;
        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_DEVICECHANGE = 0x0219;
            const int DBT_DEVICEARRIVAL = 0x8000;
            const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
            const int DBT_DEVNODES_CHANGED = 0x0007;

            if (msg == WM_DEVICECHANGE)
            {
                int ev = wParam.ToInt32();
                if (ev is DBT_DEVICEARRIVAL or DBT_DEVICEREMOVECOMPLETE or DBT_DEVNODES_CHANGED)
                {
                    var latest = EnumerateUsbDevices();
                    var added = latest.Except(currentDevices, StringComparer.OrdinalIgnoreCase).ToList();
                    var removed = currentDevices.Except(latest, StringComparer.OrdinalIgnoreCase).ToList();
                    currentDevices = latest;

                    foreach (var a in added)
                    {
                        arrivals++;
                        events.Insert(0, $"[{DateTime.Now:HH:mm:ss}] CONNECTED: {a}");
                    }
                    foreach (var r in removed)
                    {
                        removals++;
                        events.Insert(0, $"[{DateTime.Now:HH:mm:ss}] REMOVED: {r}");
                    }
                    if (added.Count == 0 && removed.Count == 0 && ev == DBT_DEVICEARRIVAL)
                    {
                        arrivals++;
                        events.Insert(0, $"[{DateTime.Now:HH:mm:ss}] USB device arrival signaled by Windows.");
                    }
                    else if (added.Count == 0 && removed.Count == 0 && ev == DBT_DEVICEREMOVECOMPLETE)
                    {
                        removals++;
                        events.Insert(0, $"[{DateTime.Now:HH:mm:ss}] USB device removal signaled by Windows.");
                    }
                    counterText.Text = $"Live Events — Arrivals: {arrivals} · Removals: {removals}";
                }
            }
            return IntPtr.Zero;
        }

        win.SourceInitialized += (_, _) =>
        {
            hwndSrc = HwndSource.FromHwnd(new WindowInteropHelper(win).Handle);
            hwndSrc?.AddHook(WndProc);
        };
        win.Closed += (_, _) => hwndSrc?.RemoveHook(WndProc);

        PeripheralDialogResult result = new(false, false, string.Empty);
        passBtn.Click += (_, _) =>
        {
            result = new(true, true, $"User verified tested USB port(s) (live events: {arrivals} arrival(s), {removals} removal(s)).");
            win.Close();
        };
        issueBtn.Click += (_, _) =>
        {
            result = new(true, false, $"User reported USB port issue (live events: {arrivals} arrival(s), {removals} removal(s)).");
            win.Close();
        };

        win.ShowDialog();
        return result;
    }

    // =========================================================================
    // HELPERS & NATIVE P/INVOKE
    // =========================================================================
    private static List<string> EnumerateWaveInDevices()
    {
        var list = new List<string>();
        try
        {
            uint count = waveInGetNumDevs();
            for (uint i = 0; i < count; i++)
            {
                if (waveInGetDevCapsW(i, out var caps, (uint)Marshal.SizeOf<WaveInCapsW>()) == 0)
                    list.Add(string.IsNullOrWhiteSpace(caps.szPname) ? $"Audio Input #{i + 1}" : caps.szPname.Trim());
            }
        }
        catch { }
        return list;
    }

    private static List<string> EnumerateCameraDevices()
    {
        var list = new List<string>();
        try
        {
            for (short i = 0; i < 10; i++)
            {
                var name = new char[128];
                var ver = new char[128];
                if (capGetDriverDescriptionW(i, name, name.Length, ver, ver.Length))
                {
                    string n = new string(name).TrimEnd('\0').Trim();
                    if (!string.IsNullOrWhiteSpace(n))
                        list.Add(n);
                }
            }
        }
        catch { }

        if (list.Count == 0)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_PnPEntity WHERE PNPClass='Camera' OR PNPClass='Image'");
                foreach (var obj in searcher.Get())
                {
                    string? n = obj["Name"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(n)) list.Add(n);
                }
            }
            catch { }
        }
        return list;
    }

    private static List<string> EnumerateUsbDevices()
    {
        var list = new List<string>();
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, DeviceID FROM Win32_PnPEntity WHERE DeviceID LIKE 'USB\\%' AND Status='OK'");
            foreach (var obj in searcher.Get())
            {
                string name = obj["Name"]?.ToString() ?? "USB Device";
                string speedHint = name.Contains("3.2", StringComparison.OrdinalIgnoreCase) || name.Contains("3.1", StringComparison.OrdinalIgnoreCase) || name.Contains("3.0", StringComparison.OrdinalIgnoreCase) || name.Contains("SuperSpeed", StringComparison.OrdinalIgnoreCase)
                    ? " [USB 3.x]"
                    : (name.Contains("2.0", StringComparison.OrdinalIgnoreCase) || name.Contains("Enhanced", StringComparison.OrdinalIgnoreCase) ? " [USB 2.0]" : string.Empty);
                list.Add($"{name}{speedHint}");
            }
        }
        catch { }
        return list;
    }

    private sealed class AviCapPreviewHost : HwndHost
    {
        private readonly int _driverIndex;
        private IntPtr _capHwnd = IntPtr.Zero;

        public AviCapPreviewHost(int driverIndex) => _driverIndex = driverIndex;

        protected override HandleRef BuildWindowCore(HandleRef hwndParent)
        {
            const uint WS_CHILD = 0x40000000;
            const uint WS_VISIBLE = 0x10000000;
            _capHwnd = capCreateCaptureWindowW("SysPulseCam", WS_CHILD | WS_VISIBLE, 0, 0, 480, 240, hwndParent.Handle, 0);
            return new HandleRef(this, _capHwnd);
        }

        public bool TryConnect(out string resolution)
        {
            resolution = "N/A";
            if (_capHwnd == IntPtr.Zero) return false;
            const uint WM_CAP_DRIVER_CONNECT = 0x040A;
            const uint WM_CAP_SET_SCALE = 0x0435;
            const uint WM_CAP_SET_PREVIEWRATE = 0x0434;
            const uint WM_CAP_SET_PREVIEW = 0x0432;
            const uint WM_CAP_GET_VIDEOFORMAT = 0x042C;

            if (SendMessage(_capHwnd, WM_CAP_DRIVER_CONNECT, new IntPtr(_driverIndex), IntPtr.Zero) == IntPtr.Zero)
                return false;

            SendMessage(_capHwnd, WM_CAP_SET_SCALE, new IntPtr(1), IntPtr.Zero);
            SendMessage(_capHwnd, WM_CAP_SET_PREVIEWRATE, new IntPtr(33), IntPtr.Zero);
            SendMessage(_capHwnd, WM_CAP_SET_PREVIEW, new IntPtr(1), IntPtr.Zero);

            try
            {
                int size = SendMessage(_capHwnd, WM_CAP_GET_VIDEOFORMAT, IntPtr.Zero, IntPtr.Zero).ToInt32();
                if (size >= 40)
                {
                    IntPtr ptr = Marshal.AllocHGlobal(size);
                    try
                    {
                        SendMessage(_capHwnd, WM_CAP_GET_VIDEOFORMAT, new IntPtr(size), ptr);
                        int w = Marshal.ReadInt32(ptr, 4);
                        int h = Math.Abs(Marshal.ReadInt32(ptr, 8));
                        if (w > 0 && h > 0) resolution = $"{w}x{h}";
                    }
                    finally { Marshal.FreeHGlobal(ptr); }
                }
            }
            catch { }

            return true;
        }

        public void DisconnectAndDispose()
        {
            if (_capHwnd != IntPtr.Zero)
            {
                const uint WM_CAP_SET_PREVIEW = 0x0432;
                const uint WM_CAP_DRIVER_DISCONNECT = 0x040B;
                SendMessage(_capHwnd, WM_CAP_SET_PREVIEW, IntPtr.Zero, IntPtr.Zero);
                SendMessage(_capHwnd, WM_CAP_DRIVER_DISCONNECT, IntPtr.Zero, IntPtr.Zero);
            }
            Dispose();
        }

        protected override void DestroyWindowCore(HandleRef hwnd)
        {
            if (hwnd.Handle != IntPtr.Zero)
                DestroyWindow(hwnd.Handle);
            _capHwnd = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WaveInCapsW
    {
        public ushort wMid;
        public ushort wPid;
        public uint vDriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szPname;
        public uint dwFormats;
        public ushort wChannels;
        public ushort wReserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveFormatEx
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHdr
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    [DllImport("winmm.dll")] private static extern uint waveInGetNumDevs();
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] private static extern int waveInGetDevCapsW(uint uDeviceID, out WaveInCapsW pwic, uint cbwic);
    [DllImport("winmm.dll")] private static extern int waveInOpen(out IntPtr phwi, uint uDeviceID, ref WaveFormatEx pwfx, IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);
    [DllImport("winmm.dll")] private static extern int waveInPrepareHeader(IntPtr hwi, IntPtr pwh, int cbwh);
    [DllImport("winmm.dll")] private static extern int waveInUnprepareHeader(IntPtr hwi, IntPtr pwh, int cbwh);
    [DllImport("winmm.dll")] private static extern int waveInAddBuffer(IntPtr hwi, IntPtr pwh, int cbwh);
    [DllImport("winmm.dll")] private static extern int waveInStart(IntPtr hwi);
    [DllImport("winmm.dll")] private static extern int waveInStop(IntPtr hwi);
    [DllImport("winmm.dll")] private static extern int waveInReset(IntPtr hwi);
    [DllImport("winmm.dll")] private static extern int waveInClose(IntPtr hwi);

    [DllImport("avicap32.dll", CharSet = CharSet.Unicode)] private static extern bool capGetDriverDescriptionW(short wDriverIndex, [Out] char[] lpszName, int cbName, [Out] char[] lpszVer, int cbVer);
    [DllImport("avicap32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr capCreateCaptureWindowW(string lpszWindowName, uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hwndParent, int nID);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hWnd);
}
