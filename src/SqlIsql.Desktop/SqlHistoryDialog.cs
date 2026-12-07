using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SqlIsql.Desktop;

/// <summary>Browse the SQL history of the current connection plus shared SQL; shared entries are highlighted.</summary>
public sealed class SqlHistoryDialog : Window
{
    private sealed class Row(SqlHistoryEntry entry)
    {
        public SqlHistoryEntry Entry { get; } = entry;
        public string Mark => Entry.Everyone ? (string.IsNullOrEmpty(Entry.SharedBy) ? "All users" : $"All users: {Entry.SharedBy}") : Entry.Shared ? "My connections" : "";
        public string Time => Entry.LastUsed.ToString("yyyy-MM-dd HH:mm");
        public string Connection => Entry.Label;
        public string Duration => Entry.LastDurationMs is { } ms ? (ms >= 1000 ? $"{ms / 1000.0:0.##} s" : $"{ms} ms") : "";
        public string Rows => Entry.LastRowsReturned is null && Entry.LastRowsAffected is null ? ""
            : string.Join(", ", new[] { Entry.LastRowsReturned is > 0 ? $"{Entry.LastRowsReturned:N0} returned" : null, Entry.LastRowsAffected is > 0 ? $"{Entry.LastRowsAffected:N0} affected" : null }.Where(s => s is not null)) is { Length: > 0 } s2 ? s2 : "0";
        public string Text => string.Join(" ", Entry.Sql.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()));
        public string Icon => Entry.Everyone ? "\uE716" : Entry.Shared ? "\uE77B" : "";
        public bool IsShared => Entry.Everyone;
        public bool IsMine => Entry.Shared && !Entry.Everyone;
    }

    private readonly SqlHistory _history;
    private readonly string _key;
    private readonly TextBox _filter = new() { Margin = new Thickness(0, 0, 0, 6), Padding = new Thickness(2) };
    private readonly ListView _list = new() { Height = 300, SelectionMode = SelectionMode.Single };
    private readonly TextBox _preview = new()
    {
        IsReadOnly = true, Height = 130, Margin = new Thickness(0, 6, 0, 0), FontFamily = new FontFamily("Consolas"),
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, AcceptsReturn = true
    };
    private readonly Button _delete = new() { Content = "_Delete", Width = 90, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(0, 4, 0, 4) };
    private readonly Button _share = new() { Content = "_Share", Width = 90, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(0, 4, 0, 4) };

    /// <summary>SQL to insert into the editor when the user chooses Insert.</summary>
    public string? SelectedSql { get; private set; }

    public SqlHistoryDialog(SqlHistory history, string key, string label, int retentionDays, Action<int> retentionChanged)
    {
        _history = history;
        _key = key;
        var days = new TextBox { Text = retentionDays.ToString(), Width = 50, Padding = new Thickness(2), VerticalContentAlignment = VerticalAlignment.Center };
        days.LostFocus += (_, _) =>
        {
            if (!int.TryParse(days.Text, out var d) || d < 1) { days.Text = retentionDays.ToString(); return; }
            d = Math.Min(d, 3650);
            days.Text = d.ToString();
            if (d == retentionDays) return;
            retentionDays = d;
            retentionChanged(d);
        };
        var keep = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        keep.Children.Add(new TextBlock { Text = "Keep history for ", VerticalAlignment = VerticalAlignment.Center });
        keep.Children.Add(days);
        keep.Children.Add(new TextBlock { Text = " days (older, unshared SQL is removed when the app starts)", VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.DimGray });
        Title = $"SQL History - {label}";
        Width = 820;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var grid = new GridView();
        var icon = new FrameworkElementFactory(typeof(TextBlock));
        icon.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Row.Icon)));
        icon.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding(nameof(Row.Mark)));
        icon.SetValue(TextBlock.FontFamilyProperty, new FontFamily("Segoe MDL2 Assets"));
        icon.SetValue(TextBlock.FontSizeProperty, 14.0);
        icon.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        grid.Columns.Add(new GridViewColumn { Header = "Shared", CellTemplate = new DataTemplate { VisualTree = icon }, Width = 48 });
        grid.Columns.Add(new GridViewColumn { Header = "Last used", DisplayMemberBinding = new System.Windows.Data.Binding(nameof(Row.Time)), Width = 108 });
        grid.Columns.Add(new GridViewColumn { Header = "Connection", DisplayMemberBinding = new System.Windows.Data.Binding(nameof(Row.Connection)), Width = 79 });
        grid.Columns.Add(new GridViewColumn { Header = "Duration", DisplayMemberBinding = new System.Windows.Data.Binding(nameof(Row.Duration)), Width = 70 });
        grid.Columns.Add(new GridViewColumn { Header = "Rows", DisplayMemberBinding = new System.Windows.Data.Binding(nameof(Row.Rows)), Width = 80 });
        grid.Columns.Add(new GridViewColumn { Header = "SQL", DisplayMemberBinding = new System.Windows.Data.Binding(nameof(Row.Text)), Width = 311 });
        _list.View = grid;

        var itemStyle = new Style(typeof(ListViewItem), _list.ItemContainerStyle);
        itemStyle.Setters.Add(new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        var shared = new DataTrigger { Binding = new System.Windows.Data.Binding(nameof(Row.IsShared)), Value = true };
        shared.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromRgb(0xFF, 0xF1, 0xC2))));
        shared.Setters.Add(new Setter(ForegroundProperty, new SolidColorBrush(Color.FromRgb(0x8A, 0x4B, 0x00))));
        itemStyle.Triggers.Add(shared);
        var mine = new DataTrigger { Binding = new System.Windows.Data.Binding(nameof(Row.IsMine)), Value = true };
        mine.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromRgb(0xE3, 0xF0, 0xFF))));
        mine.Setters.Add(new Setter(ForegroundProperty, new SolidColorBrush(Color.FromRgb(0x0B, 0x3D, 0x91))));
        itemStyle.Triggers.Add(mine);
        _list.ItemContainerStyle = itemStyle;

        var insert = new Button { Content = "_Insert", IsDefault = true, Width = 90, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(0, 4, 0, 4) };
        var delete = _delete;
        var close = new Button { Content = "Close", IsCancel = true, Width = 90, Padding = new Thickness(0, 4, 0, 4) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        foreach (var b in new Button[] { insert, _share, delete, close }) buttons.Children.Add(b);

        var hint = new TextBlock
        {
            Text = "Click Share to make SQL available on all of your connections (blue) or to every Windows user on this machine (amber). Only the person who shared SQL with all users can change or delete it. Double-click or press Insert to add the SQL to the editor.",
            Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0)
        };
        var root = new StackPanel { Margin = new Thickness(12) };
        root.Children.Add(new TextBlock { Text = "Filter:", Margin = new Thickness(0, 0, 0, 2) });
        root.Children.Add(_filter);
        root.Children.Add(_list);
        root.Children.Add(_preview);
        root.Children.Add(hint);
        root.Children.Add(keep);
        root.Children.Add(buttons);
        Content = root;

        _filter.TextChanged += (_, _) => Reload();
        _list.SelectionChanged += (_, _) => UpdateSelection();
        _list.MouseDoubleClick += (_, _) => Accept();
        insert.Click += (_, _) => Accept();
        _share.Click += (_, _) =>
        {
            if (_list.SelectedItem is not Row r) return;
            var current = SqlHistory.ScopeOf(r.Entry);
            var menu = new ContextMenu { PlacementTarget = _share, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
            void Add(string header, ShareScope scope)
            {
                var item = new MenuItem { Header = header, IsChecked = current == scope };
                item.Click += (_, _) =>
                {
                    if (!_history.SetScope(r.Entry, scope))
                        MessageBox.Show(this, "The shared SQL store could not be updated.", "SQL History", MessageBoxButton.OK, MessageBoxImage.Warning);
                    Reload(r.Entry);
                };
                menu.Items.Add(item);
            }

            Add("Not shared (this connection only)", ShareScope.None);
            Add("Share with my other connections", ShareScope.Me);
            Add("Share with other users", ShareScope.Everyone);
            menu.IsOpen = true;
        };
        delete.Click += (_, _) =>
        {
            if (_list.SelectedItem is not Row r) return;
            if (MessageBox.Show(this, "Delete this SQL from the history?", "SQL History", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            if (!_history.Remove(r.Entry))
                MessageBox.Show(this, "The shared SQL store could not be updated.", "SQL History", MessageBoxButton.OK, MessageBoxImage.Warning);
            Reload();
        };
        Loaded += (_, _) => { Reload(); _filter.Focus(); };
    }

    private void Reload(SqlHistoryEntry? keep = null)
    {
        var filter = _filter.Text.Trim();
        var rows = _history.For(_key)
            .Where(e => filter.Length == 0 || e.Sql.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Select(e => new Row(e)).ToList();
        _list.ItemsSource = rows;
        if (keep is not null) _list.SelectedItem = rows.FirstOrDefault(r => r.Entry.Id == keep.Id);
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        var row = _list.SelectedItem as Row;
        _preview.Text = row?.Entry.Sql ?? "";
        _share.IsEnabled = row is not null && SqlHistory.CanModify(row.Entry);
        _share.Content = "_Share...";
        _delete.IsEnabled = row is not null && SqlHistory.CanModify(row.Entry);
    }

    private void Accept()
    {
        if (_list.SelectedItem is not Row r) return;
        SelectedSql = r.Entry.Sql;
        DialogResult = true;
    }
}
