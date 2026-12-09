using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace SystemPulsePro.App.Controls;

public sealed record BarChartItem(
    string Label,
    double Value,
    double MaxValue,
    string ValueDisplay,
    Color BarColor,
    string? SubLabel = null);

/// <summary>
/// Lightweight, high-DPI native WPF horizontal comparison bar visualization.
/// Used for per-core CPU utilization/clocks, physical memory distribution, and disk benchmark comparisons.
/// Skips rendering automatically when hidden or minimized.
/// </summary>
public sealed class CompactBarChartControl : FrameworkElement
{
    public static readonly DependencyProperty ItemsProperty =
        DependencyProperty.Register(nameof(Items), typeof(IReadOnlyList<BarChartItem>), typeof(CompactBarChartControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty EmptyMessageProperty =
        DependencyProperty.Register(nameof(EmptyMessage), typeof(string), typeof(CompactBarChartControl),
            new FrameworkPropertyMetadata("No data available", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RowHeightProperty =
        DependencyProperty.Register(nameof(RowHeight), typeof(double), typeof(CompactBarChartControl),
            new FrameworkPropertyMetadata(26.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<BarChartItem>? Items { get => (IReadOnlyList<BarChartItem>?)GetValue(ItemsProperty); set => SetValue(ItemsProperty, value); }
    public string EmptyMessage { get => (string)GetValue(EmptyMessageProperty); set => SetValue(EmptyMessageProperty, value); }
    public double RowHeight { get => (double)GetValue(RowHeightProperty); set => SetValue(RowHeightProperty, value); }

    private static readonly Typeface LabelTypeface = new(new FontFamily("Segoe UI Variable Text, Segoe UI, Nirmala UI"), FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
    private static readonly Typeface ValueTypeface = new(new FontFamily("Cascadia Mono, Consolas"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Dictionary<Color, SolidColorBrush> BrushCache = new();
    private static readonly SolidColorBrush FallbackTrackBrush = CreateFrozen(Color.FromRgb(34, 48, 71));

    public CompactBarChartControl()
    {
        ClipToBounds = true;
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true) InvalidateVisual();
        };
    }

    private static SolidColorBrush CreateFrozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static SolidColorBrush GetBarBrush(Color c)
    {
        if (BrushCache.TryGetValue(c, out var b)) return b;
        b = CreateFrozen(c);
        BrushCache[c] = b;
        return b;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        int count = Items?.Count ?? 0;
        double desiredH = count == 0 ? 34 : Math.Max(34, count * RowHeight + 6);
        double desiredW = double.IsInfinity(availableSize.Width) ? 420 : availableSize.Width;
        return new Size(desiredW, desiredH);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (Visibility != Visibility.Visible || (IsLoaded && !IsVisible)) return;
        var ownerWin = Window.GetWindow(this);
        if (ownerWin is not null && ownerWin.WindowState == WindowState.Minimized) return;

        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 80 || h < 20) return;

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var textPrimary = TryFindResource("TextPrimaryBrush") as Brush ?? Brushes.White;
        var textSecondary = TryFindResource("TextSecondaryBrush") as Brush ?? Brushes.Gray;
        var trackBrush = TryFindResource("GaugeTrackBrush") as Brush ?? FallbackTrackBrush;

        var items = Items;
        if (items is null || items.Count == 0)
        {
            var emptyFt = new FormattedText(EmptyMessage, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LabelTypeface, 11.5, textSecondary, dpi);
            dc.DrawText(emptyFt, new Point(4, (h - emptyFt.Height) / 2));
            return;
        }

        double labelColW = Math.Clamp(w * 0.24, 92, 165);
        double valueColW = Math.Clamp(w * 0.22, 86, 155);
        double barStartX = labelColW + 8;
        double barW = Math.Max(24, w - barStartX - valueColW - 10);
        double rowH = RowHeight;

        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            double yTop = i * rowH + 3;
            double centerY = yTop + (rowH - 6) / 2.0;

            var lblFt = new FormattedText(item.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LabelTypeface, 11.5, textPrimary, dpi)
            {
                MaxTextWidth = labelColW,
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis
            };
            dc.DrawText(lblFt, new Point(0, centerY - lblFt.Height / 2));

            // Background track
            const double barH = 9;
            double barY = centerY - barH / 2;
            dc.DrawRoundedRectangle(trackBrush, null, new Rect(barStartX, barY, barW, barH), 3, 3);

            // Proportional filled bar
            double denom = item.MaxValue > 0 ? item.MaxValue : 100.0;
            double ratio = Math.Clamp(item.Value / denom, 0.0, 1.0);
            if (ratio > 0)
            {
                double fillW = Math.Max(3, barW * ratio);
                dc.DrawRoundedRectangle(GetBarBrush(item.BarColor), null, new Rect(barStartX, barY, fillW, barH), 3, 3);
            }

            // Right-aligned tabular value label
            string valText = string.IsNullOrEmpty(item.SubLabel) ? item.ValueDisplay : $"{item.ValueDisplay} · {item.SubLabel}";
            var valFt = new FormattedText(valText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, ValueTypeface, 11, textSecondary, dpi)
            {
                MaxTextWidth = valueColW,
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis
            };
            dc.DrawText(valFt, new Point(w - valFt.Width, centerY - valFt.Height / 2));
        }
    }
}
