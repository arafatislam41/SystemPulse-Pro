using System.Collections;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace SystemPulsePro.App.Controls;

/// <summary>
/// Universal attached behaviors for technical DataGrids:
/// - Right-click context menu: Copy Cell Value, Copy Selected Row, Copy Entire Table (TSV)
/// - Smooth parent ScrollViewer wheel forwarding so nested tables never trap vertical scrolling
/// </summary>
public static class DataGridEnhancements
{
    public static readonly DependencyProperty EnableEnhancementsProperty =
        DependencyProperty.RegisterAttached(
            "EnableEnhancements",
            typeof(bool),
            typeof(DataGridEnhancements),
            new PropertyMetadata(false, OnEnableEnhancementsChanged));

    public static bool GetEnableEnhancements(DependencyObject obj) => (bool)obj.GetValue(EnableEnhancementsProperty);
    public static void SetEnableEnhancements(DependencyObject obj, bool value) => obj.SetValue(EnableEnhancementsProperty, value);

    private static void OnEnableEnhancementsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid)
            return;

        if ((bool)e.NewValue)
        {
            grid.PreviewMouseWheel += OnPreviewMouseWheel;
            grid.ContextMenuOpening += OnContextMenuOpening;
            EnsureContextMenu(grid);
        }
        else
        {
            grid.PreviewMouseWheel -= OnPreviewMouseWheel;
            grid.ContextMenuOpening -= OnContextMenuOpening;
        }
    }

    private static void EnsureContextMenu(DataGrid grid)
    {
        if (grid.ContextMenu is not null)
            return;

        var menu = new ContextMenu();

        var copyCell = new MenuItem { Header = "Copy Cell Value" };
        copyCell.Click += (_, _) => CopyCurrentCell(grid);

        var copyRow = new MenuItem { Header = "Copy Selected Row" };
        copyRow.Click += (_, _) => CopySelectedRow(grid);

        var copyTable = new MenuItem { Header = "Copy Entire Table (TSV)" };
        copyTable.Click += (_, _) => CopyEntireTable(grid);

        menu.Items.Add(copyCell);
        menu.Items.Add(copyRow);
        menu.Items.Add(new Separator());
        menu.Items.Add(copyTable);
        grid.ContextMenu = menu;
    }

    private static void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not DataGrid grid)
            return;

        EnsureContextMenu(grid);
        if (e.OriginalSource is DependencyObject dep)
        {
            var cell = FindAncestor<DataGridCell>(dep);
            if (cell is not null)
            {
                var row = FindAncestor<DataGridRow>(cell);
                if (row is not null)
                {
                    grid.SelectedItem = row.Item;
                    grid.CurrentCell = new DataGridCellInfo(row.Item, cell.Column);
                }
            }
        }
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not DataGrid grid || e.Handled)
            return;

        // Only forward wheel events to outer ScrollViewer when the DataGrid itself cannot scroll further in that direction
        var innerScroll = FindDescendant<ScrollViewer>(grid);
        if (innerScroll is not null && innerScroll.ScrollableHeight > 0.5)
        {
            bool scrollingUp = e.Delta > 0;
            bool atTop = innerScroll.VerticalOffset <= 0.5;
            bool atBottom = innerScroll.VerticalOffset >= innerScroll.ScrollableHeight - 0.5;
            if ((!scrollingUp && !atBottom) || (scrollingUp && !atTop))
                return;
        }

        var parentScroll = FindAncestor<ScrollViewer>(VisualTreeHelper.GetParent(grid));
        if (parentScroll is not null)
        {
            e.Handled = true;
            var forwarded = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = UIElement.MouseWheelEvent,
                Source = sender
            };
            parentScroll.RaiseEvent(forwarded);
        }
    }

    public static void CopyCurrentCell(DataGrid grid)
    {
        if (grid.CurrentCell.Item is null || grid.CurrentCell.Column is null)
        {
            CopySelectedRow(grid);
            return;
        }

        string text = ExtractCellText(grid.CurrentCell.Item, grid.CurrentCell.Column);
        TryClipboardSet(text);
    }

    public static void CopySelectedRow(DataGrid grid)
    {
        if (grid.SelectedItem is null)
            return;

        var values = grid.Columns
            .Where(c => c.Visibility == Visibility.Visible)
            .Select(c => ExtractCellText(grid.SelectedItem, c));
        TryClipboardSet(string.Join('\t', values));
    }

    public static void CopyEntireTable(DataGrid grid)
    {
        var text = ExportGridToTsv(grid);
        if (!string.IsNullOrEmpty(text))
            TryClipboardSet(text);
    }

    public static string ExportGridToTsv(DataGrid grid)
    {
        var visibleCols = grid.Columns.Where(c => c.Visibility == Visibility.Visible).ToList();
        if (visibleCols.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine(string.Join('\t', visibleCols.Select(c => Sanitize(c.Header?.ToString()))));

        IEnumerable source = grid.Items;
        foreach (var item in source)
        {
            if (item is null || item == CollectionView.NewItemPlaceholder)
                continue;
            sb.AppendLine(string.Join('\t', visibleCols.Select(c => Sanitize(ExtractCellText(item, c)))));
        }

        return sb.ToString();
    }

    private static string ExtractCellText(object item, DataGridColumn column)
    {
        if (column is DataGridBoundColumn boundCol && boundCol.Binding is Binding binding)
        {
            string? path = binding.Path?.Path;
            if (!string.IsNullOrWhiteSpace(path))
            {
                object? val = ResolvePropertyPath(item, path);
                if (val is null)
                    return "N/A";
                if (!string.IsNullOrWhiteSpace(binding.StringFormat))
                {
                    try { return string.Format(binding.StringFormat, val); }
                    catch { }
                }
                return val.ToString() ?? string.Empty;
            }
        }

        if (column.GetCellContent(item) is FrameworkElement el)
        {
            var texts = new List<string>();
            CollectTextBlocks(el, texts);
            if (texts.Count > 0)
                return string.Join(" ", texts);
        }

        return item.ToString() ?? string.Empty;
    }

    private static object? ResolvePropertyPath(object root, string path)
    {
        object? current = root;
        foreach (var part in path.Split('.'))
        {
            if (current is null) return null;
            var prop = current.GetType().GetProperty(part, BindingFlags.Public | BindingFlags.Instance);
            if (prop is null) return null;
            current = prop.GetValue(current);
        }
        return current;
    }

    private static void CollectTextBlocks(DependencyObject node, List<string> acc)
    {
        if (node is TextBlock tb && !string.IsNullOrWhiteSpace(tb.Text))
        {
            acc.Add(tb.Text.Trim());
            return;
        }
        int count = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < count; i++)
            CollectTextBlocks(VisualTreeHelper.GetChild(node, i), acc);
    }

    public static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match)
                return match;
            // ContentElement (e.g. Run, Hyperlink inside DataGridCell) is not a Visual and throws on VisualTreeHelper.GetParent (AUD-031)
            if (current is ContentElement ce)
                current = ContentOperations.GetParent(ce) ?? LogicalTreeHelper.GetParent(ce);
            else if (current is Visual || current is System.Windows.Media.Media3D.Visual3D)
                current = VisualTreeHelper.GetParent(current);
            else
                current = LogicalTreeHelper.GetParent(current);
        }
        return null;
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
                return match;
            var nested = FindDescendant<T>(child);
            if (nested is not null)
                return nested;
        }
        return null;
    }

    private static string Sanitize(string? value) =>
        Services.UiStateService.SanitizeTsv(value);

    private static void TryClipboardSet(string text)
    {
        try { Clipboard.SetText(text); } catch { }
    }
}
