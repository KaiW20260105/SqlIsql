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
        public string Mark => Entry.Shared ? "Shared" : "";
        public string Time => Entry.LastUsed.ToString("yyyy-MM-dd HH:mm");
        public string Connection => Entry.Label;
        public string Duration => Entry.LastDurationMs is { } ms ? (ms >= 1000 ? $"{ms / 1000.0:0.##} s" : $"{ms} ms") : "";
        public string Rows => Entry.LastRowsReturned is null && Entry.LastRowsAffected is null ? ""
            : string.Join(", ", new[] { Entry.LastRowsReturned is > 0 ? $"{Entry.LastRowsReturned:N0} returned" : null, Entry.LastRowsAffected is > 0 ? $"{Entry.LastRowsAffected:N0} affected" : null }.Where(s => s is not null)) is { Length: > 0 } s2 ? s2 : "0";
        public string Text => string.Join(" ", Entry.Sql.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()));
        public bool IsShared => Entry.Shared;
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
        grid.Columns.Add(new GridViewColumn { Header = "", DisplayMemberBinding = new System.Windows.Data.Binding(nameof(Row.Mark)), Width = 60 });
        grid.Columns.Add(new GridViewColumn { Header = "Last used", DisplayMemberBinding = new System.Windows.Data.Binding(nameof(Row.Time)), Width = 120 });
        grid.Columns.Add(new GridViewColumn { Header = "Connection", DisplayMemberBinding = new System.Windows.Data.Binding(nameof(Row.Connection)), Width = 130 });
        grid.Columns.Add(new GridViewColumn { Header = "Duration", DisplayMemberBinding = new System.Windows.Data.Binding(nameof(Row.Duration)), Width = 70 });
        grid.Columns.Add(new GridViewColumn { Header = "Rows", DisplayMemberBinding = new System.Windows.Data.Binding(nameof(Row.Rows)), Width = 110 });
        grid.Columns.Add(new GridViewColumn { Header = "SQL", DisplayMemberBinding = new System.Windows.Data.Binding(nameof(Row.Text)), Width = 310 });
        _list.View = grid;

        var itemStyle = new Style(typeof(ListViewItem), _list.ItemContainerStyle);
        itemStyle.Setters.Add(new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        var shared = new DataTrigger { Binding = new System.Windows.Data.Binding(nameof(Row.IsShared)), Value = true };
        shared.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromRgb(0xFF, 0xF1, 0xC2))));
        shared.Setters.Add(new Setter(ForegroundProperty, new SolidColorBrush(Color.FromRgb(0x8A, 0x4B, 0x00))));
        itemStyle.Triggers.Add(shared);
        _list.ItemContainerStyle = itemStyle;

        var insert = new Button { Content = "_Insert", IsDefault = true, Width = 90, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(0, 4, 0, 4) };
        var delete = new Button { Content = "_Delete", Width = 90, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(0, 4, 0, 4) };
        var close = new Button { Content = "Close", IsCancel = true, Width = 90, Padding = new Thickness(0, 4, 0, 4) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        foreach (var b in new Button[] { insert, _share, delete, close }) buttons.Children.Add(b);

        var hint = new TextBlock
        {
            Text = "Shared SQL (highlighted) is available on every connection. Double-click or press Insert to add the SQL to the editor.",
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
            _history.SetShared(r.Entry, !r.Entry.Shared);
            Reload(r.Entry);
        };
        delete.Click += (_, _) =>
        {
            if (_list.SelectedItem is not Row r) return;
            if (MessageBox.Show(this, "Delete this SQL from the history?", "SQL History", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            _history.Remove(r.Entry);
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
        if (keep is not null) _list.SelectedItem = rows.FirstOrDefault(r => r.Entry == keep);
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        var row = _list.SelectedItem as Row;
        _preview.Text = row?.Entry.Sql ?? "";
        _share.IsEnabled = row is not null;
        _share.Content = row?.Entry.Shared == true ? "Un_share" : "_Share";
    }

    private void Accept()
    {
        if (_list.SelectedItem is not Row r) return;
        SelectedSql = r.Entry.Sql;
        DialogResult = true;
    }
}
