using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SystemPulsePro.App.ViewModels;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.App.Views;

public partial class PcInspectionView : UserControl
{
    public PcInspectionView()
    {
        InitializeComponent();
    }

    private PcInspectionViewModel? Vm => DataContext as PcInspectionViewModel;

    private void OnDisplayPixelTestClick(object sender, RoutedEventArgs e)
    {
        var colors = new (string Name, Color Color)[]
        {
            ("White", Colors.White),
            ("Black", Colors.Black),
            ("Red", Color.FromRgb(220, 38, 38)),
            ("Green", Color.FromRgb(22, 163, 74)),
            ("Blue", Color.FromRgb(37, 99, 235)),
            ("Gray", Color.FromRgb(128, 128, 128))
        };

        int index = 0;
        var win = new Window
        {
            Title = "Display Pixel Test",
            WindowStyle = WindowStyle.None,
            WindowState = WindowState.Maximized,
            Topmost = true,
            Background = new SolidColorBrush(colors[0].Color),
            Cursor = Cursors.Hand
        };

        var hint = new TextBlock
        {
            Text = "Display Pixel Test: White (1/6) — Click or press Space/Right for next color · Esc to exit",
            Foreground = Brushes.Black,
            Background = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)),
            Padding = new Thickness(12, 6, 12, 6),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 18, 0, 0),
            FontSize = 13
        };
        win.Content = hint;

        void Advance()
        {
            index++;
            if (index >= colors.Length)
            {
                win.Close();
                return;
            }
            win.Background = new SolidColorBrush(colors[index].Color);
            hint.Text = $"Display Pixel Test: {colors[index].Name} ({index + 1}/{colors.Length}) — Click or Space for next · Esc to exit";
        }

        win.MouseLeftButtonDown += (_, _) => Advance();
        win.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape) win.Close();
            else if (args.Key is Key.Space or Key.Right or Key.Enter) Advance();
        };

        win.ShowDialog();

        var confirm = MessageBox.Show(
            "Did the display pass the pixel and uniformity check without dead pixels or visible defects?",
            "Display Pixel Test Confirmation",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);

        if (confirm == MessageBoxResult.Yes)
            Vm?.RecordManualCheckResult("display", InspectionComponentStatus.Pass, "User confirmed solid color screens passed.");
        else if (confirm == MessageBoxResult.No)
            Vm?.RecordManualCheckResult("display", InspectionComponentStatus.Attention, "User reported display pixel or uniformity defect.");
    }

    private void OnKeyboardTestClick(object sender, RoutedEventArgs e)
    {
        var pressedKeys = new HashSet<Key>();
        var statusText = new TextBlock
        {
            Text = "Press keys while this window is focused. Unique keys detected: 0\n(No global hook; typed text is never logged or stored.)",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(16),
            FontSize = 13
        };

        var lastKeyText = new TextBlock
        {
            Text = "Last key: None",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(16, 0, 16, 12),
            FontSize = 14
        };

        var closeBtn = new Button
        {
            Content = "Finish Keyboard Test",
            Width = 160,
            Height = 32,
            Margin = new Thickness(16, 0, 16, 16),
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var panel = new StackPanel();
        panel.Children.Add(statusText);
        panel.Children.Add(lastKeyText);
        panel.Children.Add(closeBtn);

        var win = new Window
        {
            Title = "Focused Keyboard Test (Privacy-Safe)",
            Width = 460,
            Height = 200,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this),
            ResizeMode = ResizeMode.NoResize,
            Content = panel
        };

        closeBtn.Click += (_, _) => win.Close();
        win.PreviewKeyDown += (_, args) =>
        {
            pressedKeys.Add(args.Key);
            statusText.Text = $"Press keys while this window is focused. Unique keys detected: {pressedKeys.Count}\n(No global hook; typed text is never logged or stored.)";
            lastKeyText.Text = $"Last key detected: {args.Key}";
            args.Handled = args.Key != Key.Escape;
            if (args.Key == Key.Escape) win.Close();
        };

        win.ShowDialog();

        int count = pressedKeys.Count;
        pressedKeys.Clear();

        var confirm = MessageBox.Show(
            $"Keyboard test detected {count} unique key(s) while focused. Did all tested keys respond properly?",
            "Keyboard Test Confirmation",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);

        if (confirm == MessageBoxResult.Yes)
            Vm?.RecordManualCheckResult("keyboard", InspectionComponentStatus.Pass, $"User confirmed {count} unique key(s) responded properly.");
        else if (confirm == MessageBoxResult.No)
            Vm?.RecordManualCheckResult("keyboard", InspectionComponentStatus.Attention, $"User reported keyboard issue ({count} unique keys tested).");
    }

    private void OnMouseCheckClick(object sender, RoutedEventArgs e)
    {
        int leftClicks = 0, rightClicks = 0, middleClicks = 0, wheelEvents = 0;
        var statsText = new TextBlock
        {
            Text = "Click inside the box below and scroll the wheel:\nLeft: 0  ·  Right: 0  ·  Middle: 0  ·  Wheel: 0",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(14),
            FontSize = 13
        };

        void UpdateStats() => statsText.Text = $"Click inside the box below and scroll the wheel:\nLeft: {leftClicks}  ·  Right: {rightClicks}  ·  Middle: {middleClicks}  ·  Wheel: {wheelEvents}";

        var pad = new Border
        {
            Height = 100,
            Margin = new Thickness(14, 0, 14, 12),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = Brushes.SlateGray,
            Background = new SolidColorBrush(Color.FromArgb(40, 100, 116, 139)),
            Child = new TextBlock
            {
                Text = "Test Area — Left Click · Right Click · Middle Click · Scroll",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12
            }
        };

        pad.MouseLeftButtonDown += (_, _) => { leftClicks++; UpdateStats(); };
        pad.MouseRightButtonDown += (_, _) => { rightClicks++; UpdateStats(); };
        pad.MouseDown += (_, args) => { if (args.ChangedButton == MouseButton.Middle) { middleClicks++; UpdateStats(); } };
        pad.MouseWheel += (_, _) => { wheelEvents++; UpdateStats(); };

        var doneBtn = new Button { Content = "Finish Mouse Test", Width = 140, Height = 30, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(14, 0, 14, 14) };
        var panel = new StackPanel();
        panel.Children.Add(statsText);
        panel.Children.Add(pad);
        panel.Children.Add(doneBtn);

        var win = new Window
        {
            Title = "Mouse / Touchpad Test",
            Width = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this),
            ResizeMode = ResizeMode.NoResize,
            Content = panel
        };
        doneBtn.Click += (_, _) => win.Close();
        win.ShowDialog();

        PromptManualCheck("mouse", "Mouse / Touchpad Check",
            $"Recorded Left={leftClicks}, Right={rightClicks}, Middle={middleClicks}, Wheel={wheelEvents}. Did mouse/touchpad input work properly?");
    }

    private void OnAudioCheckClick(object sender, RoutedEventArgs e)
    {
        var leftBtn = new Button { Content = "Play Left Channel (440 Hz)", Width = 185, Height = 32, Margin = new Thickness(0, 0, 8, 0) };
        var rightBtn = new Button { Content = "Play Right Channel (523 Hz)", Width = 185, Height = 32 };
        var doneBtn = new Button { Content = "Finish Audio Test", Width = 140, Height = 30, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(14, 12, 14, 14) };

        leftBtn.Click += (_, _) => PlayStereoChannelTone(leftEnabled: true, rightEnabled: false, frequencyHz: 440.0);
        rightBtn.Click += (_, _) => PlayStereoChannelTone(leftEnabled: false, rightEnabled: true, frequencyHz: 523.25);

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(14, 8, 14, 4) };
        btnRow.Children.Add(leftBtn);
        btnRow.Children.Add(rightBtn);

        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = "Test left and right audio channels separately at a safe low volume:",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(14, 14, 14, 6),
            FontSize = 13
        });
        panel.Children.Add(btnRow);
        panel.Children.Add(doneBtn);

        var win = new Window
        {
            Title = "Left / Right Stereo Speaker Test",
            Width = 430,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this),
            ResizeMode = ResizeMode.NoResize,
            Content = panel
        };
        doneBtn.Click += (_, _) => win.Close();
        win.ShowDialog();

        PromptManualCheck("audio", "Audio Output Check", "Did both Left and Right audio channels play clearly without distortion?");
    }

    private static void PlayStereoChannelTone(bool leftEnabled, bool rightEnabled, double frequencyHz)
    {
        try
        {
            const int sampleRate = 44100;
            const short channels = 2;
            const short bitsPerSample = 16;
            int totalSamples = (int)(sampleRate * 0.45);
            int dataBytes = totalSamples * channels * (bitsPerSample / 8);

            using var ms = new MemoryStream(44 + dataBytes);
            using var bw = new BinaryWriter(ms);
            bw.Write("RIFF"u8.ToArray());
            bw.Write(36 + dataBytes);
            bw.Write("WAVE"u8.ToArray());
            bw.Write("fmt "u8.ToArray());
            bw.Write(16);
            bw.Write((short)1);
            bw.Write(channels);
            bw.Write(sampleRate);
            bw.Write(sampleRate * channels * (bitsPerSample / 8));
            bw.Write((short)(channels * (bitsPerSample / 8)));
            bw.Write(bitsPerSample);
            bw.Write("data"u8.ToArray());
            bw.Write(dataBytes);

            const double amplitude = 0.14 * short.MaxValue; // Safe low volume
            for (int i = 0; i < totalSamples; i++)
            {
                double env = Math.Min(1.0, Math.Min(i / 400.0, (totalSamples - i) / 400.0));
                short sample = (short)(Math.Sin(2.0 * Math.PI * frequencyHz * i / sampleRate) * amplitude * env);
                bw.Write(leftEnabled ? sample : (short)0);
                bw.Write(rightEnabled ? sample : (short)0);
            }

            ms.Position = 0;
            using var player = new SoundPlayer(ms);
            player.PlaySync();
        }
        catch
        {
            try { SystemSounds.Asterisk.Play(); } catch { }
        }
    }

    private void OnMicCheckClick(object sender, RoutedEventArgs e)
    {
        var r = InteractivePeripheralTestDialogs.RunMicrophoneTest(Window.GetWindow(this));
        if (r.Confirmed)
            Vm?.RecordManualCheckResult("mic", r.Passed ? InspectionComponentStatus.Pass : InspectionComponentStatus.Attention, r.Notes);
    }

    private void OnWebcamCheckClick(object sender, RoutedEventArgs e)
    {
        var r = InteractivePeripheralTestDialogs.RunWebcamTest(Window.GetWindow(this));
        if (r.Confirmed)
            Vm?.RecordManualCheckResult("webcam", r.Passed ? InspectionComponentStatus.Pass : InspectionComponentStatus.Attention, r.Notes);
    }

    private void OnUsbCheckClick(object sender, RoutedEventArgs e)
    {
        var r = InteractivePeripheralTestDialogs.RunUsbPortTest(Window.GetWindow(this));
        if (r.Confirmed)
            Vm?.RecordManualCheckResult("usb", r.Passed ? InspectionComponentStatus.Pass : InspectionComponentStatus.Attention, r.Notes);
    }

    private void PromptManualCheck(string key, string title, string question)
    {
        var result = MessageBox.Show(question, title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (result == MessageBoxResult.Yes)
            Vm?.RecordManualCheckResult(key, InspectionComponentStatus.Pass, $"User confirmed {title} passed.");
        else if (result == MessageBoxResult.No)
            Vm?.RecordManualCheckResult(key, InspectionComponentStatus.Attention, $"User reported issue during {title}.");
    }
}
