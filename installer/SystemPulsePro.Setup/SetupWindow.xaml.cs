using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media;

namespace SystemPulsePro.Setup;

public partial class SetupWindow : Window
{
    private readonly SetupCompletionController _controller;
    private readonly ExistingInstallInfo _existing;
    private readonly string _targetDir;
    private CancellationTokenSource? _activeCts;
    private bool _isBengali;
    private bool _finishedViaButton;

    public SetupWindow(SetupActionMode requestedMode, string? customDir, bool preferBengali = false)
    {
        InitializeComponent();

        _isBengali = preferBengali;
        _existing = InstallerEngine.DetectExistingInstallation(customDir);
        _targetDir = customDir
                     ?? _existing.InstalledPath
                     ?? InstallerEngine.DefaultInstallDir;

        SetupActionMode resolvedMode = requestedMode;
        if (requestedMode == SetupActionMode.CleanInstall && _existing.IsInstalled)
        {
            bool sameVer = string.Equals(_existing.InstalledVersion, InstallerEngine.AppVersion, StringComparison.OrdinalIgnoreCase);
            resolvedMode = sameVer ? SetupActionMode.Repair : SetupActionMode.Upgrade;
        }

        _controller = new SetupCompletionController(resolvedMode, isSilentMode: false);
        InstallDirBox.Text = _targetDir;

        Loaded += (_, _) => ClampToWorkingArea();
        Closing += OnWindowClosing;

        ApplyModeAndLanguageUi();
    }

    private void ClampToWorkingArea()
    {
        var wa = SystemParameters.WorkArea;
        if (Width > wa.Width * 0.94) Width = Math.Max(MinWidth, wa.Width * 0.94);
        if (Height > wa.Height * 0.92) Height = Math.Max(MinHeight, wa.Height * 0.92);
        Left = wa.Left + Math.Max(0, (wa.Width - Width) / 2.0);
        Top = wa.Top + Math.Max(0, (wa.Height - Height) / 2.0);
    }

    private void OnToggleLanguageClick(object sender, RoutedEventArgs e)
    {
        _isBengali = !_isBengali;
        ApplyModeAndLanguageUi();
    }

    private void ApplyModeAndLanguageUi()
    {
        bool bn = _isBengali;
        LangToggleBtn.Content = bn ? "English" : "বাংলা";
        HeaderSubtitle.Text = bn
            ? "হার্ডওয়্যার মনিটরিং, ডায়াগনস্টিকস ও পারফরম্যান্স বিশ্লেষণ · ডেভেলপার: Md. Arafat Islam (সিএসই, ইউআইইউ · বাংলাদেশ)"
            : "Hardware Monitoring, Diagnostics & Performance Analysis · Developed by Md. Arafat Islam (CSE, UIU · Bangladesh)";
        InstallLocLabel.Text = bn
            ? "ইনস্টলেশন অবস্থান (পার-ইউজার — স্ট্যান্ডার্ড অনুমতি)"
            : "INSTALL LOCATION (PER-USER — STANDARD PRIVILEGES)";
        StartMenuCheck.Content = bn ? "স্টার্ট মেনু শর্টকাট তৈরি করুন" : "Create Start Menu shortcut";
        DesktopCheck.Content = bn ? "ডেস্কটপ শর্টকাট তৈরি করুন" : "Create Desktop shortcut";
        InstallFootNote.Text = bn
            ? "সেলফ-কন্টেইন্ড .NET 10 রানটাইম, বিচ্ছিন্ন ওয়ার্কার ও আপডেটার হেল্পার, Smartmontools 7.5 (GPLv2) ও লাইসেন্স নোটিশ অন্তর্ভুক্ত। আপনি 'সম্পন্ন (Finish)' ক্লিক না করা পর্যন্ত অ্যাপ চালু হবে না; কোনো কার্নেল ড্রাইভার নীরবে ইনস্টল হয় না।"
            : "Includes self-contained .NET 10 runtime, isolated worker & updater helpers, Smartmontools 7.5 (GPLv2), and license notices. Launches in Standard Mode only after you click Finish; never installs kernel drivers silently.";
        RemoveDataCheck.Content = bn
            ? "লোকাল সেটিংস ও SQLite ইতিহাসও মুছে ফেলুন (%LOCALAPPDATA%\\SystemPulsePro)"
            : "Also delete local settings and SQLite telemetry history (%LOCALAPPDATA%\\SystemPulsePro)";
        UninstallFootNote.Text = bn
            ? "কেবল SystemPulse Pro-এর ইনস্টলকৃত ফাইল, শর্টকাট এবং Apps & Features এন্ট্রি মুছে ফেলা হবে; অন্যান্য ফাইল অক্ষত থাকবে।"
            : "Only SystemPulse Pro installed files, shortcuts, and Apps & Features entries are removed; unrelated user files are preserved.";
        CompletionLaunchCheck.Content = bn ? "SystemPulse Pro চালু করুন" : "Launch SystemPulse Pro";
        CompletionStandardModeNote.Text = bn
            ? "SystemPulse Pro সাধারণ ব্যবহারকারীর অনুমতিতে স্ট্যান্ডার্ড মোডে চালু হবে। অ্যাডভান্সড মোড ও ঐচ্ছিক PawnIO ড্রাইভার ইনস্টলেশনের জন্য সর্বদা পৃথক অনুমোদন প্রয়োজন।"
            : "SystemPulse Pro opens in Standard Mode with normal user privileges. Advanced Mode elevation and optional PawnIO driver installation always require your separate explicit approval.";

        RepairBtn.Content = bn ? "মেরামত" : "Repair";
        SwitchUninstallBtn.Content = bn ? "আনইনস্টল..." : "Uninstall...";

        if (_controller.State == SetupLifecycleState.CompletedSuccess)
        {
            ShowCompletionPage();
            return;
        }

        CompletionPanel.Visibility = Visibility.Collapsed;
        CancelBtn.Content = _controller.State == SetupLifecycleState.Running
            ? (bn ? "বাতিল" : "Cancel")
            : (bn ? "বন্ধ করুন" : "Close");

        if (_controller.Mode == SetupActionMode.Uninstall)
        {
            Title = bn ? "SystemPulse Pro আনইনস্টল" : "Uninstall SystemPulse Pro";
            HeaderTitle.Text = bn ? "SystemPulse Pro আনইনস্টল করুন" : "Uninstall SystemPulse Pro";
            ExistingInstallBanner.Visibility = Visibility.Collapsed;
            InstallPanel.Visibility = Visibility.Collapsed;
            UninstallPanel.Visibility = Visibility.Visible;
            RepairBtn.Visibility = Visibility.Collapsed;
            SwitchUninstallBtn.Visibility = Visibility.Collapsed;
            UninstallPathText.Text = bn
                ? $"মুছে ফেলার জন্য ইনস্টলেশন ফোল্ডার:\n{_targetDir}"
                : $"Installation directory to remove:\n{_targetDir}";
            ActionBtn.Content = bn ? "আনইনস্টল" : "Uninstall";
            ActionBtn.Background = new SolidColorBrush(Color.FromRgb(185, 28, 28));
            return;
        }

        InstallPanel.Visibility = Visibility.Visible;
        UninstallPanel.Visibility = Visibility.Collapsed;
        ActionBtn.Background = new SolidColorBrush(Color.FromRgb(3, 105, 161));

        if (_controller.Mode == SetupActionMode.Repair)
        {
            Title = bn ? $"SystemPulse Pro v{InstallerEngine.AppVersion} মেরামত" : $"Repair SystemPulse Pro v{InstallerEngine.AppVersion}";
            HeaderTitle.Text = Title;
            ExistingInstallBanner.Visibility = Visibility.Visible;
            ExistingInstallText.Text = bn
                ? $"মেরামত মোড: আপনার সেটিংস ও SQLite ইতিহাস অক্ষত রেখে v{InstallerEngine.AppVersion} ফাইল পুনরায় যাচাই ও স্থাপন করবে।"
                : $"Repair mode: re-extracts intact v{InstallerEngine.AppVersion} binaries & notices while preserving your settings and telemetry history.";
            ActionBtn.Content = bn ? "মেরামত শুরু করুন" : "Repair Now";
            SwitchUninstallBtn.Visibility = Visibility.Visible;
            RepairBtn.Visibility = Visibility.Collapsed;
        }
        else if (_controller.Mode == SetupActionMode.Upgrade)
        {
            Title = bn ? $"SystemPulse Pro v{InstallerEngine.AppVersion} আপগ্রেড" : $"Upgrade SystemPulse Pro to v{InstallerEngine.AppVersion}";
            HeaderTitle.Text = Title;
            ExistingInstallBanner.Visibility = Visibility.Visible;
            ExistingInstallText.Text = bn
                ? $"পূর্বের সংস্করণ v{_existing.InstalledVersion} শনাক্ত হয়েছে। আপগ্রেড করলে আপনার সেটিংস ও ইতিহাস অক্ষত থাকবে।"
                : $"Existing SystemPulse Pro v{_existing.InstalledVersion} detected. Upgrading preserves your settings and SQLite telemetry history.";
            ActionBtn.Content = bn ? $"v{InstallerEngine.AppVersion}-এ আপগ্রেড" : $"Upgrade to v{InstallerEngine.AppVersion}";
            SwitchUninstallBtn.Visibility = Visibility.Visible;
            RepairBtn.Visibility = Visibility.Visible;
        }
        else
        {
            Title = bn ? $"SystemPulse Pro v{InstallerEngine.AppVersion} ইনস্টল" : $"Install SystemPulse Pro v{InstallerEngine.AppVersion}";
            HeaderTitle.Text = Title;
            ExistingInstallBanner.Visibility = Visibility.Collapsed;
            ActionBtn.Content = bn ? "ইনস্টল করুন" : "Install";
            SwitchUninstallBtn.Visibility = Visibility.Collapsed;
            RepairBtn.Visibility = Visibility.Collapsed;
        }

        if (_controller.State == SetupLifecycleState.Ready)
            StatusText.Text = bn ? "প্রস্তুত।" : "Ready.";
    }

    private void ShowCompletionPage()
    {
        bool bn = _isBengali;
        InstallPanel.Visibility = Visibility.Collapsed;
        UninstallPanel.Visibility = Visibility.Collapsed;
        ExistingInstallBanner.Visibility = Visibility.Collapsed;
        CompletionPanel.Visibility = Visibility.Visible;

        RepairBtn.Visibility = Visibility.Collapsed;
        SwitchUninstallBtn.Visibility = Visibility.Collapsed;
        CancelBtn.Visibility = Visibility.Collapsed;

        bool showLaunchCheckbox = _controller.LaunchCheckboxVisible;
        CompletionLaunchCheck.Visibility = showLaunchCheckbox ? Visibility.Visible : Visibility.Collapsed;
        CompletionStandardModeNote.Visibility = showLaunchCheckbox ? Visibility.Visible : Visibility.Collapsed;
        CompletionLaunchCheck.IsChecked = _controller.LaunchApplicationChecked;

        if (_controller.Mode == SetupActionMode.Uninstall)
        {
            CompletionHeading.Text = bn ? "আনইনস্টল সম্পন্ন হয়েছে" : "Uninstallation Complete";
            CompletionSummary.Text = bn
                ? "SystemPulse Pro নিরাপদে মুছে ফেলা হয়েছে। ইনস্টলার বন্ধ করতে 'সম্পন্ন' ক্লিক করুন।"
                : "SystemPulse Pro has been cleanly removed. Click Finish to close Setup.";
        }
        else if (_controller.Mode == SetupActionMode.Repair)
        {
            CompletionHeading.Text = bn ? "মেরামত সম্পন্ন হয়েছে" : "Repair Complete";
            CompletionSummary.Text = bn
                ? $"SystemPulse Pro v{InstallerEngine.AppVersion} সফলভাবে মেরামত ও যাচাই করা হয়েছে। আপনার সেটিংস ও ইতিহাস অক্ষত রয়েছে।"
                : $"SystemPulse Pro v{InstallerEngine.AppVersion} was repaired and verified. Settings and telemetry history were preserved.";
        }
        else
        {
            CompletionHeading.Text = _controller.Mode == SetupActionMode.Upgrade
                ? (bn ? "আপগ্রেড সম্পন্ন হয়েছে" : "Upgrade Complete")
                : (bn ? "ইনস্টলেশন সম্পন্ন হয়েছে" : "Installation Complete");
            CompletionSummary.Text = bn
                ? $"SystemPulse Pro v{InstallerEngine.AppVersion} সফলভাবে ইনস্টল ও যাচাই করা হয়েছে। প্রস্থান করতে 'সম্পন্ন' ক্লিক করুন।"
                : $"SystemPulse Pro v{InstallerEngine.AppVersion} has been installed and verified. Click Finish to exit Setup.";
        }

        ActionBtn.Content = bn ? "সম্পন্ন (Finish)" : "Finish";
        ActionBtn.Background = new SolidColorBrush(Color.FromRgb(3, 105, 161));
        ActionBtn.IsEnabled = true;
    }

    private void OnSwitchUninstallClick(object sender, RoutedEventArgs e)
    {
        if (_controller.State == SetupLifecycleState.Running) return;
        _controller.SetMode(SetupActionMode.Uninstall);
        ApplyModeAndLanguageUi();
    }

    private async void OnRepairClick(object sender, RoutedEventArgs e)
    {
        if (_controller.State == SetupLifecycleState.Running) return;
        _controller.SetMode(SetupActionMode.Repair);
        ApplyModeAndLanguageUi();
        await ExecuteActionAsync();
    }

    private async void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (_controller.State == SetupLifecycleState.CompletedSuccess)
        {
            // Explicit Finish click: disable button immediately & delegate to atomic SetupCompletionController
            ActionBtn.IsEnabled = false;
            _controller.LaunchApplicationChecked = CompletionLaunchCheck.IsChecked == true;
            _finishedViaButton = true;
            var outcome = _controller.HandleFinishClicked();
            StatusText.Text = outcome.StatusMessage;
            if (outcome.ShouldCloseWindow)
                Close();
            return;
        }

        if (_controller.State == SetupLifecycleState.Running)
            return;

        await ExecuteActionAsync();
    }

    private async Task ExecuteActionAsync()
    {
        _controller.MarkStarted();
        ActionBtn.IsEnabled = false;
        RepairBtn.IsEnabled = false;
        SwitchUninstallBtn.IsEnabled = false;
        InstallDirBox.IsEnabled = false;
        StartMenuCheck.IsEnabled = false;
        DesktopCheck.IsEnabled = false;
        RemoveDataCheck.IsEnabled = false;
        CancelBtn.Content = _isBengali ? "বাতিল" : "Cancel";
        CancelBtn.IsEnabled = true;

        _activeCts?.Dispose();
        _activeCts = new CancellationTokenSource();

        var progress = new Progress<(double Percent, string Status)>(p =>
        {
            SetupProgress.Value = p.Percent;
            StatusText.Text = p.Status;
        });

        try
        {
            string completedDir = _targetDir;
            if (_controller.Mode == SetupActionMode.Uninstall)
            {
                await InstallerEngine.UninstallAsync(_targetDir, RemoveDataCheck.IsChecked == true, unregisterKey: true, progress);
            }
            else
            {
                completedDir = InstallDirBox.Text.Trim();
                await InstallerEngine.InstallOrRepairAsync(
                    completedDir,
                    _controller.Mode,
                    StartMenuCheck.IsChecked == true,
                    DesktopCheck.IsChecked == true,
                    registerUninstallKey: true,
                    progress,
                    _activeCts.Token);
            }

            // NEVER launch the application automatically at 100%!
            // Transition to the Completion Page and wait for explicit Finish click.
            _controller.MarkCompletedSuccess(completedDir);
            SetupProgress.Value = 100;
            ShowCompletionPage();
        }
        catch (OperationCanceledException)
        {
            _controller.MarkCancelled();
            StatusText.Text = _isBengali
                ? "ইনস্টলেশন বাতিল করা হয়েছে। কোনো অ্যাপ্লিকেশন চালু করা হয়নি।"
                : "Installation was canceled. Application was not launched.";
            RestoreControlsAfterInterrupt();
        }
        catch (Exception ex)
        {
            _controller.MarkFailed(ex.Message);
            StatusText.Text = _isBengali ? $"ত্রুটি: {ex.Message}" : $"Error: {ex.Message}";
            RestoreControlsAfterInterrupt();
        }
        finally
        {
            _activeCts?.Dispose();
            _activeCts = null;
        }
    }

    private void RestoreControlsAfterInterrupt()
    {
        InstallDirBox.IsEnabled = true;
        StartMenuCheck.IsEnabled = true;
        DesktopCheck.IsEnabled = true;
        RemoveDataCheck.IsEnabled = true;
        ActionBtn.IsEnabled = true;
        RepairBtn.IsEnabled = true;
        SwitchUninstallBtn.IsEnabled = true;
        CancelBtn.Content = _isBengali ? "বন্ধ করুন" : "Close";
        CancelBtn.IsEnabled = true;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (_controller.State == SetupLifecycleState.Running)
        {
            try { _activeCts?.Cancel(); } catch { }
            CancelBtn.IsEnabled = false;
            return;
        }

        Close();
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_controller.State == SetupLifecycleState.Running)
        {
            try { _activeCts?.Cancel(); } catch { }
            e.Cancel = true;
            return;
        }

        if (!_finishedViaButton)
        {
            // Closing via X / Alt+F4 / Close without clicking Finish NEVER launches the application.
            _controller.HandleWindowClosedWithoutFinish();
        }
    }
}
