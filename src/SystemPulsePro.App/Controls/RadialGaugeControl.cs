using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace SystemPulsePro.App.Controls;

public sealed class RadialGaugeControl : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(double?), typeof(RadialGaugeControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MinimumProperty =
        DependencyProperty.Register(nameof(Minimum), typeof(double), typeof(RadialGaugeControl),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty =
        DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(RadialGaugeControl),
            new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty UnitProperty =
        DependencyProperty.Register(nameof(Unit), typeof(string), typeof(RadialGaugeControl),
            new FrameworkPropertyMetadata("%", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.Register(nameof(Label), typeof(string), typeof(RadialGaugeControl),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AccentBrushProperty =
        DependencyProperty.Register(nameof(AccentBrush), typeof(Brush), typeof(RadialGaugeControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ValueFormatProperty =
        DependencyProperty.Register(nameof(ValueFormat), typeof(string), typeof(RadialGaugeControl),
            new FrameworkPropertyMetadata("F0", FrameworkPropertyMetadataOptions.AffectsRender));

    public double? Value { get => (double?)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public Brush? AccentBrush { get => (Brush?)GetValue(AccentBrushProperty); set => SetValue(AccentBrushProperty, value); }
    public string ValueFormat { get => (string)GetValue(ValueFormatProperty); set => SetValue(ValueFormatProperty, value); }

    private static readonly Typeface ValueTypeface = new(new FontFamily("Cascadia Mono, Consolas"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface UnitTypeface = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
    private static readonly Typeface LabelTypeface = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size < 36) return;

        double thickness = Math.Max(6, size * 0.09);
        double radius = (size - thickness) / 2.0 - 2;
        Point center = new(ActualWidth / 2.0, ActualHeight / 2.0);

        var trackBrush = TryFindResource("GaugeTrackBrush") as Brush ?? Brushes.DimGray;
        var accentBrush = AccentBrush ?? TryFindResource("AccentPrimaryBrush") as Brush ?? Brushes.DeepSkyBlue;
        var textPrimary = TryFindResource("TextPrimaryBrush") as Brush ?? Brushes.White;
        var textSecondary = TryFindResource("TextSecondaryBrush") as Brush ?? Brushes.LightGray;

        const double startAngle = 150.0; // bottom-left
        const double sweepTotal = 240.0; // 240-degree arc

        var trackPen = new Pen(trackBrush, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        trackPen.Freeze();
        DrawArc(dc, center, radius, startAngle, sweepTotal, trackPen);

        if (Value.HasValue && !double.IsNaN(Value.Value) && Maximum > Minimum)
        {
            double ratio = Math.Clamp((Value.Value - Minimum) / (Maximum - Minimum), 0.0, 1.0);
            if (ratio > 0.005)
            {
                var accentPen = new Pen(accentBrush, thickness)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round
                };
                accentPen.Freeze();
                DrawArc(dc, center, radius, startAngle, sweepTotal * ratio, accentPen);
            }
        }

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        string displayVal = Value.HasValue && !double.IsNaN(Value.Value)
            ? Value.Value.ToString(ValueFormat, CultureInfo.InvariantCulture)
            : "N/A";

        var valText = new FormattedText(displayVal, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            ValueTypeface, Math.Max(14, size * 0.21), Value.HasValue ? textPrimary : textSecondary, dpi);

        dc.DrawText(valText, new Point(center.X - valText.Width / 2.0, center.Y - valText.Height * 0.62));

        if (!string.IsNullOrWhiteSpace(Unit) && Value.HasValue)
        {
            var unitText = new FormattedText(Unit, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                UnitTypeface, Math.Max(10, size * 0.10), textSecondary, dpi);
            dc.DrawText(unitText, new Point(center.X - unitText.Width / 2.0, center.Y + valText.Height * 0.24));
        }

        if (!string.IsNullOrWhiteSpace(Label))
        {
            var lblText = new FormattedText(Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                LabelTypeface, Math.Max(9.5, size * 0.095), textSecondary, dpi);
            dc.DrawText(lblText, new Point(center.X - lblText.Width / 2.0, center.Y + radius * 0.64));
        }
    }

    private static void DrawArc(DrawingContext dc, Point center, double radius, double startDeg, double sweepDeg, Pen pen)
    {
        double startRad = startDeg * Math.PI / 180.0;
        double endRad = (startDeg + sweepDeg) * Math.PI / 180.0;

        Point startPt = new(center.X + radius * Math.Cos(startRad), center.Y + radius * Math.Sin(startRad));
        Point endPt = new(center.X + radius * Math.Cos(endRad), center.Y + radius * Math.Sin(endRad));

        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(startPt, false, false);
            ctx.ArcTo(endPt, new Size(radius, radius), 0, sweepDeg > 180.0, SweepDirection.Clockwise, true, false);
        }
        geom.Freeze();
        dc.DrawGeometry(null, pen, geom);
    }
}
