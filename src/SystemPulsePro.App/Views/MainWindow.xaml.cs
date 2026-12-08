using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using SystemPulsePro.App.ViewModels;

namespace SystemPulsePro.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        SizeChanged += (_, _) => UpdateResponsiveAccessPanelLayout();
        Loaded += (_, _) => UpdateResponsiveAccessPanelLayout();
    }

    public void UpdateResponsiveAccessPanelLayout()
    {
        if (RightAccessPanel is null) return;

        // Dock side-by-side on wide displays (>= 1520 DIPs);
        // Use a non-blocking right-aligned drawer on standard & compact screens / high-DPI (< 1520 DIPs)
        // so Dashboard cards remain full-width & unclipped while sidebar, header, and left content stay interactive.
        bool useCompactOverlay = ActualWidth > 0 && ActualWidth < 1520;
        if (useCompactOverlay)
        {
            Grid.SetColumn(RightAccessPanel, 0);
            RightAccessPanel.HorizontalAlignment = HorizontalAlignment.Right;
            RightAccessPanel.Width = ActualWidth < 1120 ? 332 : 368;
            RightAccessPanel.Effect = new DropShadowEffect
            {
                BlurRadius = 24,
                ShadowDepth = 0,
                Opacity = 0.38,
                Color = Colors.Black
            };
        }
        else
        {
            Grid.SetColumn(RightAccessPanel, 1);
            RightAccessPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
            RightAccessPanel.Width = 368;
            RightAccessPanel.Effect = null;
        }

        // Preserve readable page title on compact / high-DPI widths (< 1160 DIPs)
        bool compactHeader = ActualWidth > 0 && ActualWidth < 1160;
        if (LiveTelemetryPill is not null)
            LiveTelemetryPill.Visibility = compactHeader ? Visibility.Collapsed : Visibility.Visible;
        if (ResetStatsButton is not null)
            ResetStatsButton.Visibility = ActualWidth > 0 && ActualWidth < 1080 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is INotifyPropertyChanged oldVm)
            oldVm.PropertyChanged -= OnViewModelPropertyChanged;
        if (e.NewValue is INotifyPropertyChanged newVm)
            newVm.PropertyChanged += OnViewModelPropertyChanged;
    }

    public bool SuppressAnimations { get; set; }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.CurrentModule))
        {
            ContentScrollViewer?.ScrollToTop();
            if (SuppressAnimations)
            {
                SnapEntranceAnimationToEnd();
            }
            else
            {
                AnimateModuleEntrance();
            }
        }
    }

    public void SnapEntranceAnimationToEnd()
    {
        ModuleHost.BeginAnimation(OpacityProperty, null);
        ModuleHost.Opacity = 1.0;
        ModuleHost.RenderTransform = Transform.Identity;
    }

    private void AnimateModuleEntrance()
    {
        var transform = new TranslateTransform(0, 8);
        ModuleHost.RenderTransform = transform;
        ModuleHost.Opacity = 0;

        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var slide = new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(170))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        ModuleHost.BeginAnimation(OpacityProperty, fade);
        transform.BeginAnimation(TranslateTransform.YProperty, slide);
    }
}
