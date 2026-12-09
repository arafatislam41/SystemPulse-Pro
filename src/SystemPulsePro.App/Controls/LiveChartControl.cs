using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace SystemPulsePro.App.Controls;

public sealed record ChartSeries(string Name, Color StrokeColor, IReadOnlyList<double?> Values, string Unit = "");

public sealed class LiveChartControl : FrameworkElement
{
    public static readonly DependencyProperty SeriesProperty =
        DependencyProperty.Register(nameof(Series), typeof(IReadOnlyList<ChartSeries>), typeof(LiveChartControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TimestampsProperty =
        DependencyProperty.Register(nameof(Timestamps), typeof(IReadOnlyList<DateTime>), typeof(LiveChartControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty YMinProperty =
        DependencyProperty.Register(nameof(YMin), typeof(double?), typeof(LiveChartControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty YMaxProperty =
        DependencyProperty.Register(nameof(YMax), typeof(double?), typeof(LiveChartControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty UnitSuffixProperty =
        DependencyProperty.Register(nameof(UnitSuffix), typeof(string), typeof(LiveChartControl),
            new FrameworkPropertyMetadata("%", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty EmptyMessageProperty =
        DependencyProperty.Register(nameof(EmptyMessage), typeof(string), typeof(LiveChartControl),
            new FrameworkPropertyMetadata("Waiting for real hardware samples...", FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<ChartSeries>? Series { get => (IReadOnlyList<ChartSeries>?)GetValue(SeriesProperty); set => SetValue(SeriesProperty, value); }
    public IReadOnlyList<DateTime>? Timestamps { get => (IReadOnlyList<DateTime>?)GetValue(TimestampsProperty); set => SetValue(TimestampsProperty, value); }
    public double? YMin { get => (double?)GetValue(YMinProperty); set => SetValue(YMinProperty, value); }
    public double? YMax { get => (double?)GetValue(YMaxProperty); set => SetValue(YMaxProperty, value); }
    public string UnitSuffix { get => (string)GetValue(UnitSuffixProperty); set => SetValue(UnitSuffixProperty, value); }
    public string EmptyMessage { get => (string)GetValue(EmptyMessageProperty); set => SetValue(EmptyMessageProperty, value); }

    private static readonly Typeface LegendTypeface = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface AxisTypeface = new(new FontFamily("Cascadia Mono, Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface EmptyTypeface = new("Segoe UI");
    private static readonly SolidColorBrush FallbackGridBrush = CreateFrozenBrush(Color.FromRgb(40, 50, 70));
    private static readonly SolidColorBrush FallbackCardBgBrush = CreateFrozenBrush(Color.FromArgb(230, 20, 28, 43));
    private static readonly Pen WhiteDotBorderPen = CreateFrozenPen(Brushes.White, 1.5);
    private static readonly Dictionary<Color, (SolidColorBrush Solid, LinearGradientBrush Fill, Pen LinePen)> SeriesRenderCache = new();
    private Brush? _cachedGridBrush;
    private Pen? _cachedGridPen;
    private Brush? _cachedBorderBrush;
    private Pen? _cachedCrossPen;
    private Pen? _cachedTipBorderPen;

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    private Pen GetGridPen(Brush brush)
    {
        if (ReferenceEquals(_cachedGridBrush, brush) && _cachedGridPen is not null)
            return _cachedGridPen;
        _cachedGridBrush = brush;
        _cachedGridPen = CreateFrozenPen(brush, 1);
        return _cachedGridPen;
    }

    private (Pen CrossPen, Pen BorderPen) GetHoverPens(Brush brush)
    {
        if (ReferenceEquals(_cachedBorderBrush, brush) && _cachedCrossPen is not null && _cachedTipBorderPen is not null)
            return (_cachedCrossPen, _cachedTipBorderPen);
        _cachedBorderBrush = brush;
        var cp = new Pen(brush, 1) { DashStyle = DashStyles.Dash };
        cp.Freeze();
        _cachedCrossPen = cp;
        _cachedTipBorderPen = CreateFrozenPen(brush, 1);
        return (_cachedCrossPen, _cachedTipBorderPen);
    }

    private static Pen CreateFrozenPen(Brush brush, double thickness)
    {
        var p = new Pen(brush, thickness);
        p.Freeze();
        return p;
    }

    private static (SolidColorBrush Solid, LinearGradientBrush Fill, Pen LinePen) GetSeriesPaint(Color color)
    {
        if (SeriesRenderCache.TryGetValue(color, out var cached))
            return cached;

        var solid = new SolidColorBrush(color);
        solid.Freeze();

        var fill = new LinearGradientBrush(
            Color.FromArgb(64, color.R, color.G, color.B),
            Color.FromArgb(4, color.R, color.G, color.B),
            90);
        fill.Freeze();

        var pen = new Pen(solid, 2.0)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        pen.Freeze();

        var entry = (solid, fill, pen);
        SeriesRenderCache[color] = entry;
        return entry;
    }

    private Point? _hoverPoint;
    private int _lastHoverIndex = -1;

    public LiveChartControl()
    {
        ClipToBounds = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pt = e.GetPosition(this);
        _hoverPoint = pt;

        // Only trigger visual redraw when the snapped data point index changes
        double plotW = Math.Max(10, ActualWidth - 46 - 14);
        var seriesList = Series;
        int maxCount = (seriesList is not null && seriesList.Count > 0) ? seriesList.Max(s => s.Values.Count) : 0;
        int nextIdx = -1;
        if (maxCount >= 2 && pt.X >= 46 && pt.X <= 46 + plotW)
        {
            double ratio = (pt.X - 46) / plotW;
            nextIdx = Math.Clamp((int)Math.Round(ratio * (maxCount - 1)), 0, maxCount - 1);
        }

        if (nextIdx != _lastHoverIndex)
        {
            _lastHoverIndex = nextIdx;
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverPoint.HasValue || _lastHoverIndex != -1)
        {
            _hoverPoint = null;
            _lastHoverIndex = -1;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 60 || h < 50) return;

        // Transparent hit-test surface for mouse hover crosshair
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var gridBrush = TryFindResource("ChartGridBrush") as Brush ?? FallbackGridBrush;
        var textSecondary = TryFindResource("TextSecondaryBrush") as Brush ?? Brushes.Gray;
        var textPrimary = TryFindResource("TextPrimaryBrush") as Brush ?? Brushes.White;
        var cardBg = TryFindResource("CardElevatedBrush") as Brush ?? FallbackCardBgBrush;
        var borderBrush = TryFindResource("BorderStrongBrush") as Brush ?? Brushes.Gray;

        const double padLeft = 46;
        const double padRight = 14;
        const double padTop = 26;
        const double padBottom = 24;

        double plotW = Math.Max(10, w - padLeft - padRight);
        double plotH = Math.Max(10, h - padTop - padBottom);

        var seriesList = Series;
        int maxCount = (seriesList is not null && seriesList.Count > 0) ? seriesList.Max(s => s.Values.Count) : 0;
        bool hasAnyData = seriesList is not null && seriesList.Count > 0 && seriesList.Any(s => s.Values.Any(v => v.HasValue));

        // Draw legend at top-left
        double legendX = padLeft;
        if (seriesList is not null)
        {
            foreach (var s in seriesList)
            {
                var paint = GetSeriesPaint(s.StrokeColor);
                dc.DrawRoundedRectangle(paint.Solid, null, new Rect(legendX, 7, 10, 10), 3, 3);
                legendX += 15;
                double? lastVal = null;
                for (int vi = s.Values.Count - 1; vi >= 0; vi--)
                {
                    if (s.Values[vi].HasValue)
                    {
                        lastVal = s.Values[vi];
                        break;
                    }
                }
                string txt = lastVal.HasValue
                    ? $"{s.Name}: {lastVal.Value:F1}{(string.IsNullOrEmpty(s.Unit) ? UnitSuffix : s.Unit)}"
                    : $"{s.Name}: N/A";
                var ft = new FormattedText(txt, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LegendTypeface, 11.5, textSecondary, dpi);
                dc.DrawText(ft, new Point(legendX, 4));
                legendX += ft.Width + 18;
            }
        }

        if (!hasAnyData || maxCount < 2)
        {
            var emptyFt = new FormattedText(EmptyMessage, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                EmptyTypeface, 12.5, textSecondary, dpi);
            dc.DrawText(emptyFt, new Point(padLeft + (plotW - emptyFt.Width) / 2, padTop + (plotH - emptyFt.Height) / 2));
            return;
        }

        // Compute Y range
        double dataMin = double.MaxValue, dataMax = double.MinValue;
        foreach (var s in seriesList!)
        {
            foreach (var v in s.Values)
            {
                if (!v.HasValue || double.IsNaN(v.Value)) continue;
                if (v.Value < dataMin) dataMin = v.Value;
                if (v.Value > dataMax) dataMax = v.Value;
            }
        }

        double yMin = YMin ?? Math.Max(0, Math.Floor(dataMin * 0.9));
        double yMax = YMax ?? Math.Ceiling(Math.Max(dataMax * 1.12, yMin + 10));
        if (yMax <= yMin) yMax = yMin + 10;

        // Horizontal grid & Y labels
        var gridPen = GetGridPen(gridBrush);
        const int gridLines = 4;
        for (int i = 0; i <= gridLines; i++)
        {
            double frac = (double)i / gridLines;
            double y = padTop + plotH - frac * plotH;
            dc.DrawLine(gridPen, new Point(padLeft, y), new Point(padLeft + plotW, y));

            double val = yMin + frac * (yMax - yMin);
            var ft = new FormattedText($"{val:F0}{UnitSuffix}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, AxisTypeface, 10, textSecondary, dpi);
            dc.DrawText(ft, new Point(Math.Max(2, padLeft - ft.Width - 6), y - ft.Height / 2));
        }

        // X-axis start/mid/end timestamps (include date on multi-day windows >= 18h)
        if (Timestamps is not null && Timestamps.Count >= 2)
        {
            bool multiDaySpan = (Timestamps[^1] - Timestamps[0]).TotalHours >= 18.0;
            string timeFormat = multiDaySpan ? "MM-dd HH:mm" : "HH:mm:ss";
            int[] idxSet = [0, Timestamps.Count / 2, Timestamps.Count - 1];
            int prevIdx = -1;
            foreach (var ti in idxSet)
            {
                if (ti == prevIdx) continue;
                prevIdx = ti;
                double x = padLeft + ((double)ti / (Timestamps.Count - 1)) * plotW;
                var ft = new FormattedText(Timestamps[ti].ToLocalTime().ToString(timeFormat, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, AxisTypeface, 10, textSecondary, dpi);
                double drawX = Math.Clamp(x - ft.Width / 2, padLeft, padLeft + plotW - ft.Width);
                dc.DrawText(ft, new Point(drawX, padTop + plotH + 6));
            }
        }

        // Render each series line + soft gradient fill
        foreach (var s in seriesList!)
        {
            if (s.Values.Count < 2) continue;

            var lineGeom = new StreamGeometry();
            var areaGeom = new StreamGeometry();
            using var lineCtx = lineGeom.Open();
            using var areaCtx = areaGeom.Open();

            bool drawing = false;
            Point firstValid = default, lastValid = default;
            int n = s.Values.Count;

            for (int i = 0; i < n; i++)
            {
                var v = s.Values[i];
                if (!v.HasValue || double.IsNaN(v.Value))
                {
                    if (drawing)
                    {
                        areaCtx.LineTo(new Point(lastValid.X, padTop + plotH), false, false);
                        areaCtx.LineTo(new Point(firstValid.X, padTop + plotH), false, false);
                        drawing = false;
                    }
                    continue;
                }

                double x = padLeft + ((double)i / (n - 1)) * plotW;
                double normY = Math.Clamp((v.Value - yMin) / (yMax - yMin), 0, 1);
                double y = padTop + plotH - normY * plotH;
                var pt = new Point(x, y);

                if (!drawing)
                {
                    lineCtx.BeginFigure(pt, false, false);
                    areaCtx.BeginFigure(new Point(x, padTop + plotH), true, true);
                    areaCtx.LineTo(pt, false, false);
                    firstValid = pt;
                    drawing = true;
                }
                else
                {
                    lineCtx.LineTo(pt, true, true);
                    areaCtx.LineTo(pt, false, false);
                }

                lastValid = pt;
            }

            if (drawing)
            {
                areaCtx.LineTo(new Point(lastValid.X, padTop + plotH), false, false);
            }

            lineGeom.Freeze();
            areaGeom.Freeze();

            var paint = GetSeriesPaint(s.StrokeColor);
            dc.DrawGeometry(paint.Fill, null, areaGeom);
            dc.DrawGeometry(null, paint.LinePen, lineGeom);
        }

        // Hover crosshair + compact tooltip card
        if (_hoverPoint.HasValue && _hoverPoint.Value.X >= padLeft && _hoverPoint.Value.X <= padLeft + plotW)
        {
            double ratio = (_hoverPoint.Value.X - padLeft) / plotW;
            int idx = Math.Clamp((int)Math.Round(ratio * (maxCount - 1)), 0, maxCount - 1);
            double snapX = padLeft + ((double)idx / (maxCount - 1)) * plotW;

            var (crossPen, tipBorderPen) = GetHoverPens(borderBrush);
            dc.DrawLine(crossPen, new Point(snapX, padTop), new Point(snapX, padTop + plotH));

            var lines = new List<string>(seriesList!.Count + 1);
            if (Timestamps is not null && idx < Timestamps.Count)
                lines.Add(Timestamps[idx].ToLocalTime().ToString("HH:mm:ss"));

            foreach (var s in seriesList!)
            {
                if (idx >= s.Values.Count) continue;
                var val = s.Values[idx];
                if (val.HasValue)
                {
                    double normY = Math.Clamp((val.Value - yMin) / (yMax - yMin), 0, 1);
                    double py = padTop + plotH - normY * plotH;
                    var paint = GetSeriesPaint(s.StrokeColor);
                    dc.DrawEllipse(paint.Solid, WhiteDotBorderPen, new Point(snapX, py), 4, 4);
                }
                lines.Add($"{s.Name}: {(val.HasValue ? $"{val.Value:F1}{(string.IsNullOrEmpty(s.Unit) ? UnitSuffix : s.Unit)}" : "N/A")}");
            }

            string tipText = string.Join("\n", lines);
            var tipFt = new FormattedText(tipText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, AxisTypeface, 11, textPrimary, dpi);
            double boxW = tipFt.Width + 16;
            double boxH = tipFt.Height + 12;
            double boxX = snapX + 12 + boxW > padLeft + plotW ? snapX - boxW - 12 : snapX + 12;
            double boxY = padTop + 8;

            dc.DrawRoundedRectangle(cardBg, tipBorderPen, new Rect(boxX, boxY, boxW, boxH), 6, 6);
            dc.DrawText(tipFt, new Point(boxX + 8, boxY + 6));
        }
    }
}
