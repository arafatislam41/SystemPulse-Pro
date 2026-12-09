using System.Windows;
using System.Windows.Media;

namespace SystemPulsePro.App.Controls;

public sealed class SparklineControl : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty =
        DependencyProperty.Register(nameof(Values), typeof(IReadOnlyList<double?>), typeof(SparklineControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeColorProperty =
        DependencyProperty.Register(nameof(StrokeColor), typeof(Color), typeof(SparklineControl),
            new FrameworkPropertyMetadata(Color.FromRgb(56, 189, 248), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FixedMaxProperty =
        DependencyProperty.Register(nameof(FixedMax), typeof(double?), typeof(SparklineControl),
            new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double?>? Values { get => (IReadOnlyList<double?>?)GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public Color StrokeColor { get => (Color)GetValue(StrokeColorProperty); set => SetValue(StrokeColorProperty, value); }
    public double? FixedMax { get => (double?)GetValue(FixedMaxProperty); set => SetValue(FixedMaxProperty, value); }

    private static readonly Dictionary<Color, (LinearGradientBrush Fill, Pen LinePen)> PaintCache = new();

    public SparklineControl()
    {
        ClipToBounds = true;
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true) InvalidateVisual();
        };
    }

    private static (LinearGradientBrush Fill, Pen LinePen) GetPaint(Color color)
    {
        if (PaintCache.TryGetValue(color, out var cached))
            return cached;

        var fill = new LinearGradientBrush(
            Color.FromArgb(46, color.R, color.G, color.B),
            Color.FromArgb(0, color.R, color.G, color.B), 90);
        fill.Freeze();

        var solid = new SolidColorBrush(color);
        solid.Freeze();

        var pen = new Pen(solid, 1.6) { LineJoin = PenLineJoin.Round };
        pen.Freeze();

        var entry = (fill, pen);
        PaintCache[color] = entry;
        return entry;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (Visibility != Visibility.Visible || (IsLoaded && !IsVisible)) return;
        var ownerWin = Window.GetWindow(this);
        if (ownerWin is not null && ownerWin.WindowState == WindowState.Minimized) return;

        double w = ActualWidth, h = ActualHeight;
        var values = Values;
        if (w < 10 || h < 8 || values is null || values.Count < 2) return;

        int validCount = 0;
        double observedMax = double.MinValue;
        int count = values.Count;
        for (int i = 0; i < count; i++)
        {
            var v = values[i];
            if (!v.HasValue || double.IsNaN(v.Value)) continue;
            validCount++;
            if (v.Value > observedMax) observedMax = v.Value;
        }
        if (validCount < 2) return;

        double max = FixedMax ?? Math.Max(observedMax * 1.15, 10.0);
        double min = 0;

        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using var lCtx = line.Open();
        using var aCtx = area.Open();

        bool drawing = false;
        Point firstValid = default, lastValid = default;

        // Break segments cleanly on missing/null values so sparklines never fabricate data across gaps
        for (int i = 0; i < count; i++)
        {
            var v = values[i];
            if (!v.HasValue || double.IsNaN(v.Value))
            {
                if (drawing)
                {
                    aCtx.LineTo(new Point(lastValid.X, h), false, false);
                    aCtx.LineTo(new Point(firstValid.X, h), false, false);
                    drawing = false;
                }
                continue;
            }

            double x = ((double)i / (count - 1)) * w;
            double norm = Math.Clamp((v.Value - min) / (max - min), 0, 1);
            double y = h - 2 - norm * (h - 4);
            var pt = new Point(x, y);

            if (!drawing)
            {
                lCtx.BeginFigure(pt, false, false);
                aCtx.BeginFigure(new Point(x, h), true, true);
                aCtx.LineTo(pt, false, false);
                firstValid = pt;
                drawing = true;
            }
            else
            {
                lCtx.LineTo(pt, true, true);
                aCtx.LineTo(pt, false, false);
            }
            lastValid = pt;
        }

        if (drawing)
            aCtx.LineTo(new Point(lastValid.X, h), false, false);

        line.Freeze();
        area.Freeze();

        var (fill, pen) = GetPaint(StrokeColor);
        dc.DrawGeometry(fill, null, area);
        dc.DrawGeometry(null, pen, line);
    }
}
