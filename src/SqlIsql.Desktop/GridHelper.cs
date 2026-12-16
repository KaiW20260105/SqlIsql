using System.Collections.Specialized;
using System.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SqlIsql.Desktop;

/// <summary>Behaviour shared by all result grids: line numbers and copying of selected cells/rows.</summary>
internal static class GridHelper
{
    private static Style? _nullStyle;

    public static bool AutoRowHeight { get; set; }

    private static Style? _wrapStyle;

    /// <summary>Shows (Null) cells in grey italics so a database NULL is not mistaken for text.</summary>
    public static void StyleNullCells(DataGridColumn column)
    {
        if (column is not DataGridTextColumn text) return;
        if (_nullStyle is null)
        {
            var style = new Style(typeof(TextBlock));
            var trigger = new DataTrigger { Binding = new System.Windows.Data.Binding("Text") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.Self) }, Value = QueryTab.NullText };
            trigger.Setters.Add(new Setter(TextBlock.FontStyleProperty, FontStyles.Italic));
            trigger.Setters.Add(new Setter(TextBlock.ForegroundProperty, Brushes.Gray));
            style.Triggers.Add(trigger);
            style.Seal();
            _nullStyle = style;

            var wrap = new Style(typeof(TextBlock), style);
            wrap.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
            wrap.Seal();
            _wrapStyle = wrap;

            var single = new Style(typeof(TextBlock), style);
            var h = new System.Windows.Data.MultiBinding { Converter = new LineHeightConverter() };
            h.Bindings.Add(new System.Windows.Data.Binding("FontSize") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.Self) });
            h.Bindings.Add(new System.Windows.Data.Binding("FontFamily") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.Self) });
            single.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, h));
            single.Setters.Add(new Setter(UIElement.ClipToBoundsProperty, true));
            single.Seal();
            _singleLineStyle = single;
        }

        text.MaxWidth = MaxColumnWidth;
        ApplyAutoHeight(text);
    }

    private static Style? _singleLineStyle;

    /// <summary>Hidden per-row column listing the edited cells so modified fields can be drawn in dark blue.</summary>
    public const string ModCol = "__mod";

    public static string ModKey(string columnName) => "\u0001" + columnName + "\u0001";

    public static string ModList(IEnumerable<string> columnNames) => string.Concat(columnNames.Select(ModKey));

    private sealed class ContainsConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            value is string s && parameter is string p && s.Contains(p, StringComparison.Ordinal);

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
    }

    /// <summary>Draws the cell's text in dark blue while that field has an unsaved edit.</summary>
    public static void StyleModifiedCells(DataGridColumn column, string columnName)
    {
        var style = new Style(typeof(DataGridCell), Application.Current?.TryFindResource(typeof(DataGridCell)) as Style);
        var t = new MultiDataTrigger();
        t.Conditions.Add(new Condition(new System.Windows.Data.Binding("[" + ModCol + "]") { Converter = new ContainsConverter(), ConverterParameter = ModKey(columnName) }, true));
        t.Conditions.Add(new Condition(new System.Windows.Data.Binding("IsSelected") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.Self) }, false));
        t.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(EditColors.ModifiedFieldKey)));
        t.Setters.Add(new Setter(Control.FontWeightProperty, new DynamicResourceExtension(EditColors.ModifiedWeightKey)));
        t.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Triggers.Add(t);
        column.CellStyle = style;
    }

    // Caps a cell at one text line so values containing line breaks don't make rows taller.
    private sealed class LineHeightConverter : System.Windows.Data.IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            values is [double size, System.Windows.Media.FontFamily family] ? Math.Ceiling(size * family.LineSpacing) : double.PositiveInfinity;

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
    }

    /// <summary>Wraps long cell text so rows grow to fit it; off by default.</summary>
    public static void ApplyAutoHeight(DataGridTextColumn column)
    {
        column.ElementStyle = AutoRowHeight ? _wrapStyle : _singleLineStyle;
    }

    public const double MaxColumnWidth = 400;

    // Header text is a Run (a ContentElement, not a Visual), so VisualTreeHelper alone would throw.
    private static DependencyObject? Parent(DependencyObject d) =>
        d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
            ? System.Windows.Media.VisualTreeHelper.GetParent(d)
            : d is ContentElement ce ? ContentOperations.GetParent(ce) ?? LogicalTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

    /// <summary>
    /// Lets the user drag a column header out of the header row (down into the editor) to drop the column name as text.
    /// Horizontal drags inside the header row still reorder columns.
    /// </summary>
    /// <summary>Raised when the user Ctrl+clicks a result column header; the main window inserts the name into the editor.</summary>
    public static event Action<string>? ColumnNameClicked;

    private static void AttachHeaderDrag(DataGrid grid)
    {
        System.Windows.Controls.Primitives.DataGridColumnHeader? pressed = null;
        Point start = default;

        grid.PreviewMouseLeftButtonDown += (_, e) =>
        {
            pressed = null;
            if (e.OriginalSource is not DependencyObject src) return;
            for (var d = src; d is not null && d != grid; d = Parent(d))
            {
                if (d is System.Windows.Controls.Primitives.Thumb) return;
                if (d is System.Windows.Controls.Primitives.DataGridColumnHeader h)
                {
                    if (Keyboard.Modifiers == ModifierKeys.Control && h.Column is { } col)
                    {
                        var clicked = !string.IsNullOrEmpty(col.SortMemberPath) ? col.SortMemberPath : (col.Header as string)?.Replace("__", "_");
                        if (!string.IsNullOrEmpty(clicked)) { ColumnNameClicked?.Invoke(clicked); e.Handled = true; return; }
                    }
                    pressed = h; start = e.GetPosition(grid); return;
                }
            }
        };
        grid.PreviewMouseLeftButtonUp += (_, _) => pressed = null;
        grid.PreviewMouseMove += (_, e) =>
        {
            if (pressed is null) return;
            if (e.LeftButton != System.Windows.Input.MouseButtonState.Pressed) { pressed = null; return; }
            var pos = e.GetPosition(pressed);
            var outside = pos.Y > pressed.ActualHeight + 6 || pos.Y < -6;
            if (!outside || Math.Abs(e.GetPosition(grid).Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;

            var column = pressed.Column;
            pressed = null;
            var name = column is null ? null : !string.IsNullOrEmpty(column.SortMemberPath) ? column.SortMemberPath : (column.Header as string)?.Replace("__", "_");
            if (!string.IsNullOrEmpty(name)) DragDrop.DoDragDrop(grid, name, DragDropEffects.Copy);
        };
    }

    /// <summary>Caps auto-sized columns at <see cref="MaxColumnWidth"/> on first display, then frees them so the user can resize.</summary>
    private static void LimitColumnWidths(DataGrid grid)
    {
        void OnLoaded(object? s, RoutedEventArgs e)
        {
            grid.Loaded -= OnLoaded;
            grid.Dispatcher.BeginInvoke(() =>
            {
                foreach (var c in grid.Columns)
                {
                    if (c.ActualWidth >= MaxColumnWidth - 0.5) c.Width = new DataGridLength(MaxColumnWidth);
                    c.MaxWidth = double.PositiveInfinity;
                }
            }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        }

        grid.Loaded += OnLoaded;
    }

    /// <summary>Applies the current auto-height setting to the grid inside a result tab's content.</summary>
    public static void ApplyAutoHeight(object? content)
    {
        var grid = content as DataGrid ?? (content as Panel)?.Children.OfType<DataGrid>().FirstOrDefault();
        if (grid is null) return;
        foreach (var c in grid.Columns.OfType<DataGridTextColumn>()) ApplyAutoHeight(c);
    }

    /// <summary>Shows a 1-based line number in the row header; it follows sorting, inserts and removals.</summary>
    public static void AttachRowNumbers(DataGrid grid)
    {
        AttachWheelScroll(grid);
        AttachHeaderDrag(grid);
        LimitColumnWidths(grid);
        grid.HeadersVisibility = DataGridHeadersVisibility.All;
        grid.RowHeaderWidth = double.NaN;
        var headerStyle = new Style(typeof(System.Windows.Controls.Primitives.DataGridRowHeader), grid.RowHeaderStyle);
        headerStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Right));
        headerStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 0, 6, 0)));
        headerStyle.Setters.Add(new Setter(Control.MinWidthProperty, 36.0));
        headerStyle.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.DimGray));
        grid.RowHeaderStyle = headerStyle;
        grid.LoadingRow += (_, e) => e.Row.Header = (e.Row.GetIndex() + 1).ToString();
        if (grid.Items is INotifyCollectionChanged incc)
            incc.CollectionChanged += (_, _) => grid.Dispatcher.BeginInvoke(new Action(() => Renumber(grid)), System.Windows.Threading.DispatcherPriority.Background);
        grid.Sorting += SortNumeric;
        grid.Sorting += (_, _) => grid.Dispatcher.BeginInvoke(new Action(() => Renumber(grid)), System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>Hidden numeric twin of a numeric column (cells hold text), so sorting follows the value instead of the characters.</summary>
    public const string SortPrefix = "__sort_";

    public static bool IsSortShadow(string name) => name.StartsWith(SortPrefix, StringComparison.Ordinal);

    private static readonly System.Text.RegularExpressions.Regex NumericType = new(
        @"^\s*((unsigned\s+)?(tiny|small|big)?int(eger)?|dec(imal)?|numeric|number|(small)?money|float|real|double(\s+precision)?)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Adds a hidden decimal column for each numeric SQL column and keeps it in step with the text cell. Call before filling the table.</summary>
    public static void AddNumericSortColumns(DataTable table, IEnumerable<(string Column, string SqlType)> types)
    {
        var map = new Dictionary<string, DataColumn>();
        foreach (var (name, type) in types)
            if (NumericType.IsMatch(type ?? "") && table.Columns.Contains(name) && !map.ContainsKey(name))
                map[name] = table.Columns.Add(SortPrefix + name, typeof(decimal));
        if (map.Count == 0) return;

        table.ColumnChanged += (_, e) =>
        {
            if (e.Column is { } col && map.TryGetValue(col.ColumnName, out var shadow)) e.Row[shadow] = ParseNumber(e.Row[col] as string);
        };
    }

    private static object ParseNumber(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text == QueryTab.NullText) return DBNull.Value;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        if (decimal.TryParse(text, System.Globalization.NumberStyles.Float, inv, out var d)) return d;
        return double.TryParse(text, System.Globalization.NumberStyles.Float, inv, out var f) && Math.Abs(f) < 7.9e28 ? (decimal)f : DBNull.Value;
    }

    private static void SortNumeric(object? sender, DataGridSortingEventArgs e)
    {
        var grid = (DataGrid)sender!;
        var name = e.Column.SortMemberPath;
        if (string.IsNullOrEmpty(name) || grid.ItemsSource is not DataView { Table: { } table } || !table.Columns.Contains(SortPrefix + name)) return;

        e.Handled = true;
        var dir = e.Column.SortDirection == System.ComponentModel.ListSortDirection.Ascending
            ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending;
        var view = System.Windows.Data.CollectionViewSource.GetDefaultView(grid.ItemsSource);
        using (view.DeferRefresh())
        {
            view.SortDescriptions.Clear();
            view.SortDescriptions.Add(new System.ComponentModel.SortDescription(SortPrefix + name, dir));
        }

        foreach (var c in grid.Columns) c.SortDirection = null;
        e.Column.SortDirection = dir;
    }

    /// <summary>Shift+wheel always scrolls sideways; plain wheel scrolls sideways when all rows fit vertically, otherwise up/down. Ctrl+wheel (zoom) is left alone.</summary>
    private static void AttachWheelScroll(DataGrid grid)
    {
        grid.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
            var sv = FindScrollViewer(grid);
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                if (sv is null) return;
                sv.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta);
                e.Handled = true;
                return;
            }

            if (sv is null || sv.ScrollableHeight > 0 || sv.ScrollableWidth <= 0) return;
            sv.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta);
            e.Handled = true;
        };
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject d)
    {
        if (d is ScrollViewer s) return s;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            if (FindScrollViewer(VisualTreeHelper.GetChild(d, i)) is { } found) return found;
        return null;
    }

    private static void Renumber(DataGrid grid)
    {
        for (var i = 0; i < grid.Items.Count; i++)
            if (grid.ItemContainerGenerator.ContainerFromIndex(i) is DataGridRow row) row.Header = (i + 1).ToString();
    }

    /// <summary>Right-click selection: a row header selects the whole row; a cell that is not already selected becomes the only selected cell.</summary>
    public static void SelectAt(DataGrid grid, object? originalSource)
    {
        for (var d = originalSource as DependencyObject; d is not null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is System.Windows.Controls.Primitives.DataGridRowHeader && FindRow(d) is { } hr)
            {
                if (!hr.IsSelected) { grid.UnselectAllCells(); grid.SelectedItems.Clear(); hr.IsSelected = true; }
                return;
            }

            if (d is DataGridCell cell)
            {
                var info = new DataGridCellInfo(cell);
                if (!grid.SelectedCells.Contains(info)) { grid.UnselectAllCells(); grid.SelectedCells.Add(info); }
                return;
            }
        }
    }

    private static DataGridRow? FindRow(DependencyObject? d)
    {
        for (; d is not null; d = VisualTreeHelper.GetParent(d))
            if (d is DataGridRow r) return r;
        return null;
    }

    /// <summary>Rows touched by the selection (whole rows or any selected cell), in display order.</summary>
    public static List<DataRowView> SelectedRowViews(DataGrid grid)
    {
        var set = new HashSet<object>(grid.SelectedItems.Cast<object>());
        foreach (var c in grid.SelectedCells)
            if (c.Item is not null) set.Add(c.Item);
        return grid.Items.Cast<object>().Where(set.Contains).OfType<DataRowView>().ToList();
    }

    /// <summary>Selects one row's first cell (used after inserting or duplicating rows).</summary>
    public static void SelectOnly(DataGrid grid, DataRowView view)
    {
        grid.UnselectAllCells();
        if (grid.Columns.Count > 0) grid.SelectedCells.Add(new DataGridCellInfo(view, grid.Columns[0]));
        grid.ScrollIntoView(view);
    }

    private static readonly HashSet<string> NumericTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "int", "integer", "bigint", "smallint", "tinyint", "decimal", "numeric", "float", "real", "double", "money", "smallmoney", "bit",
        "unsigned int", "unsigned bigint", "unsigned smallint", "unsigned tinyint"
    };

    private static readonly HashSet<string> BinaryTypes = new(StringComparer.OrdinalIgnoreCase)
        { "binary", "varbinary", "image", "long binary", "timestamp", "rowversion", "varbit", "bit varying", "long varbit" };

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DataGrid, Dictionary<string, string>> ColumnTypes = new();

    /// <summary>Records each grid column's SQL type so copied text can quote strings and dates.</summary>
    public static void SetColumnTypes(DataGrid grid, IEnumerable<(string Column, string SqlType)> types) =>
        ColumnTypes.AddOrUpdate(grid, types.GroupBy(t => t.Column).ToDictionary(g => g.Key, g => g.First().SqlType));

    private static string? TypeOf(DataGrid grid, string column) =>
        ColumnTypes.TryGetValue(grid, out var d) && d.TryGetValue(column, out var t) ? t : null;

    /// <summary>One cell as a SQL-style literal: NULL, bare numbers/binary, everything else single-quoted.</summary>
    public static string Literal(string? text, string? sqlType)
    {
        if (text is null || text == QueryTab.NullText) return "NULL";
        var t = sqlType?.Trim();
        if (t is not null && NumericTypes.Contains(t))
            return t.Equals("bit", StringComparison.OrdinalIgnoreCase) ? (text.Equals("True", StringComparison.OrdinalIgnoreCase) ? "1" : text.Equals("False", StringComparison.OrdinalIgnoreCase) ? "0" : text) : text;
        if (t is not null && BinaryTypes.Contains(t)) return text;
        if (t is null && double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)) return text;
        return "'" + text.Replace("'", "''") + "'";
    }

    /// <summary>Exactly the selected cells: one line per row, comma-separated in display order, strings single-quoted.</summary>
    public static string CopyCells(DataGrid grid)
    {
        var rows = grid.SelectedCells.Where(c => c.Item is DataRowView && c.Column is not null)
            .GroupBy(c => grid.Items.IndexOf(c.Item)).OrderBy(g => g.Key).ToList();
        // A single column over several rows becomes a comma-separated list (handy for IN (...)).
        var separator = rows.Count > 1 && rows.All(g => g.Count() == 1) && rows.Select(g => g.First().Column).Distinct().Count() == 1 ? "," + Environment.NewLine : Environment.NewLine;
        return string.Join(separator, rows.Select(g =>
            string.Join(',', g.OrderBy(c => c.Column.DisplayIndex).Select(c =>
            {
                var name = c.Column.SortMemberPath;
                return Literal(((DataRowView)c.Item)[name] as string, TypeOf(grid, name));
            }))));
    }

    public static string CopyRows(DataGrid grid, bool withHeaders)
    {
        var cols = grid.Columns.OrderBy(c => c.DisplayIndex).Select(c => c.SortMemberPath).Where(n => !string.IsNullOrEmpty(n)).ToList();
        var lines = new List<string>();
        if (withHeaders) lines.Add(string.Join(',', cols));
        lines.AddRange(SelectedRowViews(grid).Select(v => string.Join(',', cols.Select(c => Literal(v[c] as string, TypeOf(grid, c))))));
        return string.Join(cols.Count == 1 && !withHeaders && lines.Count > 1 ? "," + Environment.NewLine : Environment.NewLine, lines);
    }

    /// <summary>Ctrl+C / Ctrl+Insert copy the selected cells in the same comma-delimited, quoted format as the menu.</summary>
    public static void AttachCopyKey(DataGrid grid) =>
        grid.PreviewKeyDown += (_, e) =>
        {
            var copy = (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.C or Key.Insert);
            if (!copy || e.OriginalSource is TextBox || grid.SelectedCells.Count == 0) return;
            e.Handled = true;
            SetClipboard(CopyCells(grid));
        };

    public static void SetClipboard(string text)
    {
        if (text.Length == 0) return;
        try { Clipboard.SetText(text); }
        catch (System.Runtime.InteropServices.ExternalException) { }
    }

    public static MenuItem CopyCellsItem(DataGrid grid) =>
        MakeItem("Copy Cell(s)", grid.SelectedCells.Count > 0, () => SetClipboard(CopyCells(grid)));

    public static IEnumerable<Control> CopyItems(DataGrid grid)
    {
        yield return CopyCellsItem(grid);
        yield return MakeItem("Copy Row(s)", SelectedRowViews(grid).Count > 0, () => SetClipboard(CopyRows(grid, false)));
        yield return MakeItem("Copy Row(s) with Headers", SelectedRowViews(grid).Count > 0, () => SetClipboard(CopyRows(grid, true)));
    }

    private static MenuItem MakeItem(string header, bool enabled, Action run)
    {
        var mi = new MenuItem { Header = header, IsEnabled = enabled };
        mi.Click += (_, _) => run();
        return mi;
    }

    /// <summary>Right-click menu for the read-only grids.</summary>
    public static void AttachReadOnlyMenu(DataGrid grid, ScriptContext? script = null)
    {
        grid.PreviewMouseRightButtonDown += (_, e) => SelectAt(grid, e.OriginalSource);
        grid.PreviewMouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var menu = new ContextMenu { PlacementTarget = grid };
            foreach (var item in CopyItems(grid)) menu.Items.Add(item);
            menu.Items.Add(new Separator());
            menu.Items.Add(ScriptGenerator.Menu(grid, script));
            menu.IsOpen = true;
        };
    }
}
