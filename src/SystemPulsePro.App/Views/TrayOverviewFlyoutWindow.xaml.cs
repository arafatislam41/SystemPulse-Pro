using System.Windows;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.App.Views;

/// <summary>
/// Lightweight, work-area-clamped Quick Hardware Overview flyout anchored near the Windows notification area.
/// Closes automatically when focus is lost and performs zero background rendering when hidden.
/// </summary>
public partial class TrayOverviewFlyoutWindow : Window
{
    private readonly Action _onOpenDashboard;

    public TrayOverviewFlyoutWindow(Action onOpenDashboard)
    {
        InitializeComponent();
        _onOpenDashboard = onOpenDashboard;
        Deactivated += (_, _) =>
        {
            try { Hide(); } catch { }
        };
    }

    public void UpdateAndShowNearTray(
        HardwareSnapshot? snapshot,
        TemperatureUnit unit,
        bool isPaused,
        bool isWorkloadActive,
        string? activeWorkloadName,
        string? criticalAlertSummary = null)
    {
        ModeBadgeText.Text = snapshot?.ActiveAccessMode == HardwareAccessMode.Advanced
            ? "Advanced Mode"
            : "Standard Mode";

        SummaryText.Text = SystemTrayTooltipFormatter.FormatQuickHardwareOverview(
            snapshot, unit, isPaused, isWorkloadActive, activeWorkloadName);

        if (!string.IsNullOrWhiteSpace(criticalAlertSummary))
        {
            AlertLineText.Text = criticalAlertSummary;
            AlertLineText.Visibility = Visibility.Visible;
        }
        else
        {
            AlertLineText.Visibility = Visibility.Collapsed;
        }

        UpdateLayout();
        PositionWithinWorkArea();
        Show();
        Activate();
    }

    private void PositionWithinWorkArea()
    {
        var wa = SystemParameters.WorkArea;
        double h = ActualHeight > 40 ? ActualHeight : 230;
        double w = Width;
        Left = Math.Max(wa.Left + 8, wa.Right - w - 8);
        Top = Math.Max(wa.Top + 8, wa.Bottom - h - 8);
    }

    private void OnOpenDashboardClick(object sender, RoutedEventArgs e)
    {
        Hide();
        _onOpenDashboard();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Hide();
}
