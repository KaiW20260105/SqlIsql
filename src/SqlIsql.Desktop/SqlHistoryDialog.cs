using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SqlIsql.Desktop;

/// <summary>Two tabs: the execution history of the current connection, and reusable bookmarked / shared scripts.</summary>
public sealed class SqlHistoryDialog : Window
{
    private static string OneLine(string sql) => string.Join(" ", sql.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()));

    private sealed class HistoryRow(SqlHistoryEntry entry)
    {
        public SqlHistoryEntry Entry { get; } = entry;
        public string Time => Entry.LastUsed.ToString("yyyy-MM-dd HH:mm");
        public string Connection => Entry.Label;
        public string Database
        {
            get
            {
                var platform = Entry.Platform ?? (Entry.Key.StartsWith("ASA:") ? "Sybase" : Entry.Key.StartsWith("SQL Server:") ? "SQL Server" : null);
                return platform is null ? Entry.Database ?? "" : string.IsNullOrEmpty(Entry.Database) ? platform : $"{platform}: {Entry.Database}";
            }
        }
        public string Duration => Entry.LastDurationMs is { } ms ? (ms >= 1000 ? $"{ms / 1000.0:0.##} s" : $"{ms} ms") : "";
        public string Rows => Entry.LastRowsReturned is null && Entry.LastRowsAffected is null ? ""
            : string.Join(", ", new[] { Entry.LastRowsReturned is > 0 ? $"{Entry.LastRowsReturned:N0} returned" : null, Entry.LastRowsAffected is > 0 ? $"{Entry.LastRowsAffected:N0} affected" : null }.Where(s => s is not null)) is { Length: > 0 } s2 ? s2 : "0";
        public string Text => OneLine(Entry.Sql);
    }

    private sealed class BookmarkRow(SqlBookmark bookmark)
    {
        public SqlBookmark Bookmark { get; } = bookmark;
        public string Icon => Bookmark.Everyone ? "\uE716" : "\uE734";
        public string Kind => Bookmark.Everyone ? (string.IsNullOrEmpty(Bookmark.SharedBy) ? "Shared with all users" : $"Shared with all users by {Bookmark.SharedBy}") : "My bookmark";
        public string SharedBy => Bookmark.Everyone ? Bookmark.SharedBy ?? "" : "";
        public string Description => Bookmark.Description;
        public string Text => OneLine(Bookmark.Sql);
        public bool IsShared => Bookmark.Everyone;
    }

    private readonly SqlHistory _history;
    private readonly string _key;
    private readonly string _label;
    private readonly TextBox _filter = new() { Margin = new Thickness(0, 0, 0, 6), Padding = new Thickness(2) };
    private readonly ListView _historyList = new() { SelectionMode = SelectionMode.Single };
    private readonly ListView _bookmarkList = new() { SelectionMode = SelectionMode.Single };
    private readonly TabControl _tabs = new();
    private readonly CheckBox _allConnections = new() { Content = "Show history from all connections / PIDs run by me on this machine", Margin = new Thickness(0, 0, 0, 6) };
    private readonly TextBox _preview = new()
    {
        IsReadOnly = true, MinHeight = 40, FontFamily = new FontFamily("Consolas"),
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, AcceptsReturn = true
    };
    private readonly Button _insert = Btn("_Insert");
    private readonly Button _addBookmark = Btn("_Bookmark");
    private readonly Button _describe = Btn("De_scribe...");
    private readonly Button _share = Btn("_Share...");
    private readonly Button _save = Btn("Sa_ve SQL");
    private readonly Button _delete = Btn("_Delete");
    private BookmarkRow? _shown;
    private ListView? _shownList;
    private bool _loading;
    private bool _reverting;
    private readonly TextBlock _hint = new() { Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };

    private static Button Btn(string text) => new() { Content = text, Width = 90, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(0, 4, 0, 4) };

    private bool OnBookmarks => _tabs.SelectedIndex == 0;
    private ListView Active => OnBookmarks ? _bookmarkList : _historyList;

    /// <summary>SQL to insert into the editor when the user chooses Insert.</summary>
    public string? SelectedSql { get; private set; }

    public SqlHistoryDialog(SqlHistory history, string key, string label, int retentionDays, Action<int> retentionChanged)
    {
        _history = history;
        _key = key;
        _label = label;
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
        keep.Children.Add(new TextBlock { Text = " days (older history is removed when the app starts; bookmarks are never removed)", VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.DimGray });
        Title = $"SQL History - {label}";
        Width = 920;
        Height = 700;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        BuildHistoryView();
        BuildBookmarkView();
        _tabs.Items.Add(new TabItem { Header = "Bookmarks", Content = _bookmarkList });
        _tabs.Items.Add(new TabItem { Header = "History", Content = _historyList });
        _tabs.SelectedIndex = 0;

        var close = new Button { Content = "Close", IsCancel = true, Width = 90, Padding = new Thickness(0, 4, 0, 4) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        _insert.IsDefault = true;
        foreach (var b in new Button[] { _insert, _addBookmark, _describe, _save, _share, _delete, close }) buttons.Children.Add(b);

        // The list (top) and SQL editor (bottom) share the window height; drag the splitter between them to resize.
        var root = new Grid { Margin = new Thickness(12) };
        foreach (var h in new[] { GridLength.Auto, new GridLength(3, GridUnitType.Star), GridLength.Auto, new GridLength(2, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto })
            root.RowDefinitions.Add(new RowDefinition { Height = h });
        root.RowDefinitions[1].MinHeight = 80;
        root.RowDefinitions[3].MinHeight = 60;
        var filterPanel = new StackPanel();
        filterPanel.Children.Add(new TextBlock { Text = "Filter:", Margin = new Thickness(0, 0, 0, 2) });
        filterPanel.Children.Add(_filter);
        filterPanel.Children.Add(_allConnections);
        _allConnections.Click += (_, _) => Reload();
        var splitter = new System.Windows.Controls.GridSplitter
        {
            Height = 6, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
            ResizeDirection = GridResizeDirection.Rows, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Background = Brushes.LightGray, Margin = new Thickness(0, 2, 0, 2), ToolTip = "Drag to resize the list and the SQL pane"
        };
        void Place(UIElement e, int row) { Grid.SetRow(e, row); root.Children.Add(e); }
        Place(filterPanel, 0);
        Place(_tabs, 1);
        Place(splitter, 2);
        Place(_preview, 3);
        Place(_hint, 4);
        Place(keep, 5);
        Place(buttons, 6);
        Content = root;
        _preview.TextChanged += (_, _) => { if (!_loading) UpdateSelection(); };
        _save.Click += (_, _) => SavePending(confirm: false);
        Closing += (_, e) => { if (!SavePending(confirm: true)) e.Cancel = true; };

        _filter.TextChanged += (_, _) => Reload();
        _tabs.SelectionChanged += (_, e) =>
        {
            if (e.OriginalSource != _tabs) return;
            Reload();
        };
        _historyList.SelectionChanged += (_, _) => { if (!_reverting && SavePending(confirm: true)) UpdateSelection(); };
        _bookmarkList.SelectionChanged += (_, _) => { if (!_reverting && SavePending(confirm: true)) UpdateSelection(); };
        _historyList.MouseDoubleClick += (_, _) => Accept();
        _bookmarkList.MouseDoubleClick += (_, _) => Accept();
        _insert.Click += (_, _) => Accept();

        _addBookmark.Click += (_, _) =>
        {
            if (_historyList.SelectedItem is not HistoryRow r) return;
            var b = _history.AddBookmark(r.Entry.Sql, r.Entry.Label);
            _tabs.SelectedIndex = 0;
            Reload(b);
        };
        _describe.Click += (_, _) =>
        {
            if (_bookmarkList.SelectedItem is not BookmarkRow r) return;
            var text = PromptDescription(this, r.Bookmark.Description);
            if (text is null) return;
            if (!_history.SetDescription(r.Bookmark, text)) Warn("The description could not be saved.");
            Reload(r.Bookmark);
        };
        _share.Click += (_, _) =>
        {
            if (_bookmarkList.SelectedItem is not BookmarkRow r) return;
            var menu = new ContextMenu { PlacementTarget = _share, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
            void Add(string header, bool shared)
            {
                var item = new MenuItem { Header = header, IsChecked = r.Bookmark.Everyone == shared };
                item.Click += (_, _) =>
                {
                    if (!_history.SetShared(r.Bookmark, shared)) Warn("The shared SQL store could not be updated.");
                    Reload(r.Bookmark);
                };
                menu.Items.Add(item);
            }

            Add("Private (only me)", false);
            Add("Share with other users (read-only for them)", true);
            menu.IsOpen = true;
        };
        _delete.Click += (_, _) =>
        {
            if (OnBookmarks)
            {
                if (_bookmarkList.SelectedItem is not BookmarkRow r) return;
                if (MessageBox.Show(this, "Delete this bookmarked script?", "SQL History", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                if (!_history.RemoveBookmark(r.Bookmark)) Warn("The shared SQL store could not be updated.");
            }
            else
            {
                if (_historyList.SelectedItem is not HistoryRow r) return;
                if (MessageBox.Show(this, "Delete this SQL from the history?", "SQL History", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                _history.Remove(r.Entry);
            }

            Reload();
        };
        Loaded += (_, _) => { Reload(); _filter.Focus(); };
    }

    private void Warn(string text) => MessageBox.Show(this, text, "SQL History", MessageBoxButton.OK, MessageBoxImage.Warning);

    private static System.Windows.Data.Binding B(string path) => new(path);

    private void BuildHistoryView()
    {
        var grid = new GridView();
        grid.Columns.Add(new GridViewColumn { Header = "Last used", DisplayMemberBinding = B(nameof(HistoryRow.Time)), Width = 120 });
        grid.Columns.Add(new GridViewColumn { Header = "Connection / PID", DisplayMemberBinding = B(nameof(HistoryRow.Connection)), Width = 170 });
        grid.Columns.Add(new GridViewColumn { Header = "Database", DisplayMemberBinding = B(nameof(HistoryRow.Database)), Width = 160 });
        grid.Columns.Add(new GridViewColumn { Header = "Duration", DisplayMemberBinding = B(nameof(HistoryRow.Duration)), Width = 70 });
        grid.Columns.Add(new GridViewColumn { Header = "Rows", DisplayMemberBinding = B(nameof(HistoryRow.Rows)), Width = 110 });
        grid.Columns.Add(new GridViewColumn { Header = "SQL", DisplayMemberBinding = B(nameof(HistoryRow.Text)), Width = 330 });
        _historyList.View = grid;
    }

    private void BuildBookmarkView()
    {
        var icon = new FrameworkElementFactory(typeof(TextBlock));
        icon.SetBinding(TextBlock.TextProperty, B(nameof(BookmarkRow.Icon)));
        icon.SetBinding(FrameworkElement.ToolTipProperty, B(nameof(BookmarkRow.Kind)));
        icon.SetValue(TextBlock.FontFamilyProperty, new FontFamily("Segoe MDL2 Assets"));
        icon.SetValue(TextBlock.FontSizeProperty, 14.0);
        icon.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        var grid = new GridView();
        grid.Columns.Add(new GridViewColumn { Header = "Kind", CellTemplate = new DataTemplate { VisualTree = icon }, Width = 48 });
        grid.Columns.Add(new GridViewColumn { Header = "Shared by", DisplayMemberBinding = B(nameof(BookmarkRow.SharedBy)), Width = 100 });
        grid.Columns.Add(new GridViewColumn { Header = "Description", DisplayMemberBinding = B(nameof(BookmarkRow.Description)), Width = 250 });
        grid.Columns.Add(new GridViewColumn { Header = "SQL", DisplayMemberBinding = B(nameof(BookmarkRow.Text)), Width = 420 });
        _bookmarkList.View = grid;

        var style = new Style(typeof(ListViewItem), _bookmarkList.ItemContainerStyle);
        style.Setters.Add(new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        var shared = new DataTrigger { Binding = B(nameof(BookmarkRow.IsShared)), Value = true };
        shared.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromRgb(0xFF, 0xF1, 0xC2))));
        shared.Setters.Add(new Setter(ForegroundProperty, new SolidColorBrush(Color.FromRgb(0x8A, 0x4B, 0x00))));
        style.Triggers.Add(shared);
        _bookmarkList.ItemContainerStyle = style;
    }

    private void Reload(object? select = null)
    {
        SavePending(confirm: true);
        _shown = null;
        _shownList = null;
        var filter = _filter.Text.Trim();
        bool Match(string sql, string description = "") =>
            filter.Length == 0 || sql.Contains(filter, StringComparison.OrdinalIgnoreCase) || description.Contains(filter, StringComparison.OrdinalIgnoreCase);

        if (OnBookmarks)
        {
            var rows = _history.Bookmarks().Where(b => Match(b.Sql, b.Description)).Select(b => new BookmarkRow(b)).ToList();
            _bookmarkList.ItemsSource = rows;
            if (select is SqlBookmark sel) _bookmarkList.SelectedItem = rows.FirstOrDefault(r => r.Bookmark.Id == sel.Id);
        }
        else
        {
            _historyList.ItemsSource = (_allConnections.IsChecked == true ? _history.All() : _history.For(_key)).Where(e => Match(e.Sql)).Select(e => new HistoryRow(e)).ToList();
        }

        _hint.Text = OnBookmarks
            ? "Reusable scripts, available on every connection and never removed automatically. Describe adds a note. Edit the SQL in the lower pane and click Save SQL (drag the bar between the panes to resize them). Share with other users lets everyone on this machine use a script, but only the person who shared it can change or delete it. Double-click or press Insert to add the SQL to the editor."
            : "Every SQL statement run on this connection, with when it ran, how long it took and the rows returned or affected. Click Bookmark to copy a statement into the Bookmarks tab. Double-click or press Insert to add the SQL to the editor.";
        _addBookmark.Visibility = OnBookmarks ? Visibility.Collapsed : Visibility.Visible;
        _allConnections.Visibility = OnBookmarks ? Visibility.Collapsed : Visibility.Visible;
        _describe.Visibility = _share.Visibility = OnBookmarks ? Visibility.Visible : Visibility.Collapsed;
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        var row = Active.SelectedItem;
        var editable = row is BookmarkRow br && SqlHistory.CanModify(br.Bookmark);
        if (!ReferenceEquals(row as BookmarkRow, _shown) || !ReferenceEquals(_shownList, Active))
        {
            _loading = true;
            _preview.Text = row switch { HistoryRow h => h.Entry.Sql, BookmarkRow b => b.Bookmark.Sql, _ => "" };
            _loading = false;
            _shown = row as BookmarkRow;
            _shownList = Active;
        }

        _preview.IsReadOnly = !editable;
        _save.Visibility = OnBookmarks ? Visibility.Visible : Visibility.Collapsed;
        _save.IsEnabled = IsDirty();
        _insert.IsEnabled = _addBookmark.IsEnabled = row is not null;
        _describe.IsEnabled = _share.IsEnabled = editable;
        _delete.IsEnabled = OnBookmarks ? editable : row is not null;
    }

    private bool IsDirty() =>
        _shown is { } s && SqlHistory.CanModify(s.Bookmark) && _preview.Text.Trim().Length > 0 && _preview.Text.Trim() != s.Bookmark.Sql;

    /// <summary>Saves edits made to the shown bookmark. Returns false when the user cancels or the save fails.</summary>
    private bool SavePending(bool confirm)
    {
        if (!IsDirty()) return true;
        var shown = _shown!;
        if (confirm)
        {
            var answer = MessageBox.Show(this, "Save your changes to this bookmarked SQL?", "SQL History", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.No) return true;
            if (answer == MessageBoxResult.Cancel)
            {
                _reverting = true;
                try { if (!ReferenceEquals(_bookmarkList.SelectedItem, shown) && _bookmarkList.Items.Contains(shown)) _bookmarkList.SelectedItem = shown; }
                finally { _reverting = false; }
                return false;
            }
        }

        if (!_history.SetSql(shown.Bookmark, _preview.Text)) { Warn("The SQL could not be saved."); return false; }
        _shown = null;
        Reload(shown.Bookmark);
        return true;
    }

    internal static string? PromptDescription(Window owner, string current)
    {
        var box = new TextBox { Text = current, Padding = new Thickness(2), Margin = new Thickness(0, 4, 0, 10) };
        var ok = new Button { Content = "OK", IsDefault = true, Width = 80, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(0, 4, 0, 4) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Width = 80, Padding = new Thickness(0, 4, 0, 4) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(new TextBlock { Text = "Describe what this SQL does:" });
        panel.Children.Add(box);
        panel.Children.Add(buttons);
        var dlg = new Window
        {
            Title = "Describe SQL", Width = 440, SizeToContent = SizeToContent.Height, Owner = owner, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel
        };
        ok.Click += (_, _) => dlg.DialogResult = true;
        dlg.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return dlg.ShowDialog() == true ? box.Text : null;
    }

    private void Accept()
    {
        if (!SavePending(confirm: true)) return;
        SelectedSql = Active.SelectedItem switch { HistoryRow h => h.Entry.Sql, BookmarkRow b => b.Bookmark.Sql, _ => null };
        if (SelectedSql is not null) DialogResult = true;
    }
}
