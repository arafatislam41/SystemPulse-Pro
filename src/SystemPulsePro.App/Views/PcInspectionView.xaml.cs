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
        PromptManualCheck("mouse", "Mouse / Touchpad Check", "Did left click, right click, pointer movement, and scroll wheel work properly?");
    }

    private void OnAudioCheckClick(object sender, RoutedEventArgs e)
    {
        try { SystemSounds.Asterisk.Play(); } catch { }
        PromptManualCheck("audio", "Audio Output Check", "A standard low-volume Windows notification tone was played. Did you hear clear audio output?");
    }

    private void OnMicCheckClick(object sender, RoutedEventArgs e)
    {
        PromptManualCheck("mic", "Microphone Check", "Did you verify microphone input in Windows Sound Settings (no background capture performed)?");
    }

    private void OnWebcamCheckClick(object sender, RoutedEventArgs e)
    {
        PromptManualCheck("webcam", "Webcam Check", "Did you verify webcam operation (opt-in manual confirmation only)?");
    }

    private void OnUsbCheckClick(object sender, RoutedEventArgs e)
    {
        PromptManualCheck("usb", "USB Ports Check", "Did all tested USB ports detect connected devices cleanly?");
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
