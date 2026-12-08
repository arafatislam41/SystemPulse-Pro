using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.App.Controls;

/// <summary>
/// Read-only visual, proportional disk partition map control.
/// Displays exact byte-proportional segments with guaranteed clickable slivers for small EFI/MSR/Recovery partitions.
/// </summary>
public sealed class DiskPartitionMapControl : FrameworkElement
{
    public static readonly DependencyProperty LayoutProperty =
        DependencyProperty.Register(nameof(Layout), typeof(DiskPartitionLayout), typeof(DiskPartitionMapControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public DiskPartitionLayout? Layout
    {
        get => (DiskPartitionLayout?)GetValue(LayoutProperty);
        set => SetValue(LayoutProperty, value);
    }

    private readonly List<(Rect Bounds, DiskPartitionInfo Partition)> _hitRegions = [];
    private int _hoveredIndex = -1;

    public DiskPartitionMapControl()
    {
        ClipToBounds = true;
        ToolTipService.SetInitialShowDelay(this, 120);
        ToolTipService.SetShowDuration(this, 12000);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pt = e.GetPosition(this);
        int found = -1;
        for (int i = 0; i < _hitRegions.Count; i++)
        {
            if (_hitRegions[i].Bounds.Contains(pt))
            {
                found = i;
                break;
            }
        }

        if (found != _hoveredIndex)
        {
            _hoveredIndex = found;
            if (found >= 0)
            {
                var p = _hitRegions[found].Partition;
                ToolTip = $"{p.DisplayTitle}\n" +
                          $"Role: {p.RoleLabel} ({p.FlagsDisplay})\n" +
                          $"File System: {p.FileSystem}\n" +
                          $"Size: {p.SizeDisplay} ({p.PercentOfDisk:F1}% of disk)\n" +
                          $"Start Offset: {p.OffsetDisplay}";
            }
            else
            {
                ToolTip = null;
            }

            InvalidateVisual();
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoveredIndex != -1)
        {
            _hoveredIndex = -1;
            ToolTip = null;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        _hitRegions.Clear();

        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 60 || h < 50) return;

        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var textPrimary = TryFindResource("TextPrimaryBrush") as Brush ?? Brushes.White;
        var textSecondary = TryFindResource("TextSecondaryBrush") as Brush ?? Brushes.Gray;
        var borderBrush = TryFindResource("BorderSubtleBrush") as Brush ?? Brushes.DimGray;
        var trackBrush = TryFindResource("GaugeTrackBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(30, 41, 59));

        const double barHeight = 46;
        const double barTop = 2;
        var barRect = new Rect(0, barTop, w, barHeight);

        var layout = Layout;
        if (layout is null || layout.Partitions.Count == 0)
        {
            dc.DrawRoundedRectangle(trackBrush, new Pen(borderBrush, 1), barRect, 8, 8);
            var emptyFt = new FormattedText(
                "No partition table metadata available (read-only)",
                CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 12, textSecondary, dpi);
            dc.DrawText(emptyFt, new Point((w - emptyFt.Width) / 2, barTop + (barHeight - emptyFt.Height) / 2));
            return;
        }

        // Compute visual proportional widths with minimum visible sliver for tiny system partitions
        var parts = layout.Partitions;
        long totalBytes = Math.Max(1, parts.Sum(p => p.SizeBytes));
        const double gap = 2.0;
        double usableW = Math.Max(10, w - gap * Math.Max(0, parts.Count - 1));
        double minSliver = Math.Min(18.0, usableW / Math.Max(1, parts.Count * 2.2));

        var rawWidths = parts.Select(p => (double)p.SizeBytes / totalBytes * usableW).ToArray();
        double deficit = 0;
        double flexibleTotal = 0;

        for (int i = 0; i < rawWidths.Length; i++)
        {
            if (rawWidths[i] < minSliver)
            {
                deficit += minSliver - rawWidths[i];
                rawWidths[i] = minSliver;
            }
            else
            {
                flexibleTotal += rawWidths[i] - minSliver;
            }
        }

        if (deficit > 0 && flexibleTotal > 0)
        {
            for (int i = 0; i < rawWidths.Length; i++)
            {
                double flex = rawWidths[i] - minSliver;
                if (flex > 0)
                    rawWidths[i] -= deficit * (flex / flexibleTotal);
            }
        }

        // Clip entire bar to crisp rounded corners
        var clipGeom = new RectangleGeometry(barRect, 8, 8);
        clipGeom.Freeze();
        dc.PushClip(clipGeom);

        var labelFont = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var subFont = new Typeface(new FontFamily("Cascadia Mono, Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        double x = 0;
        for (int i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            double segW = i == parts.Count - 1 ? Math.Max(2, w - x) : Math.Max(2, rawWidths[i]);
            var rect = new Rect(x, barTop, segW, barHeight);
            _hitRegions.Add((rect, p));

            var fillColor = GetRoleColor(p.Role);
            Brush fillBrush = p.Role == PartitionRole.Unallocated
                ? CreateHatchedBrush(fillColor)
                : new SolidColorBrush(Color.FromArgb(215, fillColor.R, fillColor.G, fillColor.B));

            Pen? segPen = i == _hoveredIndex
                ? new Pen(Brushes.White, 2.0)
                : new Pen(new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), 0.8);

            dc.DrawRectangle(fillBrush, segPen, rect);

            // Draw concise centered label when segment has enough width
            if (segW >= 54)
            {
                string topTxt = p.Role == PartitionRole.Unallocated
                    ? "Unallocated"
                    : (!string.IsNullOrWhiteSpace(p.DriveLetter) ? $"{p.DriveLetter} ({p.FileSystem})" : p.RoleLabel);
                string botTxt = p.SizeDisplay;

                var topFt = new FormattedText(topTxt, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, labelFont, 11, Brushes.White, dpi)
                {
                    MaxTextWidth = segW - 8,
                    Trimming = TextTrimming.CharacterEllipsis,
                    MaxLineCount = 1
                };
                var botFt = new FormattedText(botTxt, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, subFont, 10, new SolidColorBrush(Color.FromArgb(230, 255, 255, 255)), dpi)
                {
                    MaxTextWidth = segW - 8,
                    Trimming = TextTrimming.CharacterEllipsis,
                    MaxLineCount = 1
                };

                dc.DrawText(topFt, new Point(rect.X + (segW - topFt.Width) / 2, barTop + 8));
                dc.DrawText(botFt, new Point(rect.X + (segW - botFt.Width) / 2, barTop + 24));
            }
            else if (segW >= 24)
            {
                string shortLbl = p.Role switch
                {
                    PartitionRole.EfiSystem => "EFI",
                    PartitionRole.Recovery => "REC",
                    PartitionRole.MicrosoftReserved => "MSR",
                    PartitionRole.LinuxFilesystem => "LNX",
                    PartitionRole.LinuxSwap => "SWP",
                    PartitionRole.Unallocated => "RAW",
                    _ => p.DriveLetter ?? "#"
                };
                var ft = new FormattedText(shortLbl, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, labelFont, 9.5, Brushes.White, dpi);
                if (ft.Width <= segW - 2)
                    dc.DrawText(ft, new Point(rect.X + (segW - ft.Width) / 2, barTop + (barHeight - ft.Height) / 2));
            }

            x += segW + gap;
        }

        dc.Pop();
        dc.DrawRoundedRectangle(null, new Pen(borderBrush, 1), barRect, 8, 8);

        // Draw compact color legend strip below bar
        double legendY = barTop + barHeight + 10;
        double legendX = 2;
        var legendItems = new List<(PartitionRole Role, string Name)>
        {
            (PartitionRole.EfiSystem, "EFI System"),
            (PartitionRole.SystemBoot, "System / Boot"),
            (PartitionRole.BasicData, "Basic Data"),
            (PartitionRole.Recovery, "Recovery"),
            (PartitionRole.MicrosoftReserved, "MSR")
        };
        if (parts.Any(p => p.Role == PartitionRole.LinuxFilesystem))
            legendItems.Add((PartitionRole.LinuxFilesystem, "Linux FS"));
        if (parts.Any(p => p.Role == PartitionRole.LinuxSwap))
            legendItems.Add((PartitionRole.LinuxSwap, "Linux Swap"));
        legendItems.Add((PartitionRole.Unallocated, "Unallocated"));

        var legFont = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
        foreach (var (role, name) in legendItems)
        {
            var color = GetRoleColor(role);
            var ft = new FormattedText(name, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, legFont, 11, textSecondary, dpi);
            if (legendX + 16 + ft.Width > w) break;

            dc.DrawRoundedRectangle(new SolidColorBrush(color), null, new Rect(legendX, legendY + 2, 10, 10), 2.5, 2.5);
            dc.DrawText(ft, new Point(legendX + 14, legendY));
            legendX += 14 + ft.Width + 16;
        }
    }

    private static Color GetRoleColor(PartitionRole role) => role switch
    {
        PartitionRole.EfiSystem => Color.FromRgb(14, 165, 233),        // Cyan
        PartitionRole.SystemBoot => Color.FromRgb(99, 102, 241),       // Indigo
        PartitionRole.BasicData => Color.FromRgb(16, 185, 129),        // Emerald
        PartitionRole.Recovery => Color.FromRgb(245, 158, 11),         // Amber
        PartitionRole.MicrosoftReserved => Color.FromRgb(168, 85, 247),// Violet
        PartitionRole.LinuxFilesystem => Color.FromRgb(13, 148, 136),  // Teal
        PartitionRole.LinuxSwap => Color.FromRgb(236, 72, 153),        // Pink
        PartitionRole.Other => Color.FromRgb(20, 184, 166),            // Teal
        PartitionRole.Unallocated => Color.FromRgb(71, 85, 105),       // Slate
        _ => Color.FromRgb(100, 116, 139)
    };

    private static DrawingBrush CreateHatchedBrush(Color baseColor)
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(
            new SolidColorBrush(Color.FromArgb(130, baseColor.R, baseColor.G, baseColor.B)),
            null,
            new RectangleGeometry(new Rect(0, 0, 10, 10))));
        group.Children.Add(new GeometryDrawing(
            null,
            new Pen(new SolidColorBrush(Color.FromArgb(160, 148, 163, 184)), 1.2),
            new LineGeometry(new Point(0, 10), new Point(10, 0))));

        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 10, 10),
            ViewportUnits = BrushMappingMode.Absolute
        };
        brush.Freeze();
        return brush;
    }
}
