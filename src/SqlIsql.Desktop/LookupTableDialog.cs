using System.Data.Common;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SqlIsql.Desktop;

/// <summary>F7 "Lookup Table Name" dialog: find a table/view by its first characters, optionally in another database. Works for SQL Server and SQL Anywhere (Sybase).</summary>
public sealed class LookupTableDialog : Window
{
    private sealed record Entry(string Schema, string Name)
    {
        public string Display(bool owner) => owner ? $"{Schema}.{Name}" : Name;
    }

    private readonly Func<string, DbCommand> _create;
    private readonly bool _asa;
    private readonly TextBox _prefix = new() { Margin = new Thickness(0, 4, 0, 12), Padding = new Thickness(2) };
    private readonly ComboBox _db = new() { Margin = new Thickness(0, 4, 0, 12), Padding = new Thickness(4, 3, 4, 3) };
    private readonly ListBox _list = new() { Height = 150, Margin = new Thickness(0, 4, 0, 10) };
    private readonly CheckBox _tables = new() { Content = "Show _tables", IsChecked = true, Margin = new Thickness(0, 0, 24, 6) };
    private readonly CheckBox _system = new() { Content = "Show _system tables", Margin = new Thickness(0, 0, 24, 6) };
    private readonly CheckBox _views = new() { Content = "Show _views", Margin = new Thickness(0, 0, 0, 6) };
    private readonly CheckBox _owner = new() { Content = "Show _owner names", Margin = new Thickness(0, 0, 0, 10) };
    private List<Entry> _all = [];
    private bool _loading;

    /// <summary>Text to insert into the editor when the dialog is accepted.</summary>
    public string? SelectedName { get; private set; }

    public LookupTableDialog(Func<string, DbCommand> createCommand, bool isSqlAnywhere, IReadOnlyList<string> databases, string currentDatabase, string initialPrefix)
    {
        _create = createCommand;
        _asa = isSqlAnywhere;
        Title = "Lookup Table Name";
        Width = 450;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;

        _prefix.Text = initialPrefix;
        foreach (var d in databases) _db.Items.Add(d);
        _db.SelectedItem = databases.FirstOrDefault(d => string.Equals(d, currentDatabase, StringComparison.OrdinalIgnoreCase)) ?? currentDatabase;

        var showCols = new Button { Content = "Show _Columns...", Width = 110, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(0, 4, 0, 4) };
        var ok = new Button { Content = "OK", IsDefault = true, Width = 80, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(0, 4, 0, 4) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Width = 80, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(0, 4, 0, 4) };
        var help = new Button { Content = "_Help", Width = 80, Padding = new Thickness(0, 4, 0, 4) };
        help.Click += (_, _) => MessageBox.Show(this,
            "Type the first characters of a table name, choose a database, select a table and click OK to insert its name into the editor, or Show Columns to list its columns.",
            Title, MessageBoxButton.OK, MessageBoxImage.Information);
        showCols.Click += async (_, _) => await ShowColumnsAsync();
        ok.Click += (_, _) => Accept();
        _list.MouseDoubleClick += (_, _) => Accept();

        var checks = new WrapPanel { Children = { _tables, _system, _views, _owner } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { showCols, ok, cancel, help } };
        Content = new StackPanel
        {
            Margin = new Thickness(14),
            Children =
            {
                new TextBlock { Text = "1. Type the first few characters of the table you are looking for" },
                _prefix,
                new TextBlock { Text = "2. Select a database" },
                _db,
                new TextBlock { Text = "3. Click the table you want, then click OK or Show Columns" },
                _list,
                checks,
                buttons
            }
        };

        _prefix.TextChanged += (_, _) => Refilter(selectFirst: true);
        _db.SelectionChanged += async (_, _) => await LoadAsync();
        foreach (var c in new[] { _tables, _system, _views })
        {
            c.Checked += async (_, _) => await LoadAsync();
            c.Unchecked += async (_, _) => await LoadAsync();
        }

        _owner.Checked += (_, _) => Refilter(false);
        _owner.Unchecked += (_, _) => Refilter(false);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Down or Key.Up && _prefix.IsKeyboardFocused)
            {
                _list.Focus();
                if (_list.SelectedIndex < 0 && _list.Items.Count > 0) _list.SelectedIndex = 0;
            }
        };
        Loaded += async (_, _) =>
        {
            await LoadAsync();
            _prefix.Focus();
            _prefix.CaretIndex = _prefix.Text.Length;
        };
    }

    private string Quote(string name) => _asa ? "\"" + name.Replace("\"", "\"\"") + "\"" : "[" + name.Replace("]", "]]") + "]";

    private static string Lit(string s) => "'" + s.Replace("'", "''") + "'";

    // SQL Anywhere (Sybase) catalog: owners SYS/dbo/rs_systabgroup hold the system objects.
    private const string AsaSystemOwners = "('SYS','dbo','rs_systabgroup')";

    private async Task LoadAsync()
    {
        if (_loading || _db.SelectedItem is not string db) return;
        _loading = true;
        try
        {
            bool t = _tables.IsChecked == true, s = _system.IsChecked == true, v = _views.IsChecked == true;
            _all = [];
            if (t || s || v)
            {
                string sql;
                if (_asa)
                {
                    var conds = new List<string>();
                    if (t) conds.Add($"(t.table_type = 'BASE' AND u.user_name NOT IN {AsaSystemOwners})");
                    if (s) conds.Add($"(t.table_type IN ('BASE','VIEW') AND u.user_name IN {AsaSystemOwners})");
                    if (v) conds.Add($"(t.table_type = 'VIEW' AND u.user_name NOT IN {AsaSystemOwners})");
                    sql = "SELECT u.user_name, t.table_name FROM SYS.SYSTABLE t JOIN SYS.SYSUSER u ON u.user_id = t.creator " +
                          $"WHERE {string.Join(" OR ", conds)} ORDER BY t.table_name, u.user_name";
                }
                else
                {
                    var types = new List<string>();
                    if (t) types.Add("'U'");
                    if (s) types.Add("'S'");
                    if (v) types.Add("'V'");
                    sql = $"SELECT s.name, o.name FROM {Quote(db)}.sys.objects o JOIN {Quote(db)}.sys.schemas s ON s.schema_id = o.schema_id " +
                          $"WHERE o.type IN ({string.Join(",", types)}) ORDER BY o.name, s.name";
                }

                await using var cmd = _create(sql);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync()) _all.Add(new Entry(r.GetString(0), r.GetString(1)));
            }

            Refilter(selectFirst: true);
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _loading = false; }
    }

    private void Refilter(bool selectFirst)
    {
        var owner = _owner.IsChecked == true;
        var p = _prefix.Text.Trim();
        var keep = (_list.SelectedItem as Entry);
        _list.Items.Clear();
        foreach (var e in _all.Where(e => e.Name.StartsWith(p, StringComparison.OrdinalIgnoreCase) || e.Display(true).StartsWith(p, StringComparison.OrdinalIgnoreCase)))
            _list.Items.Add(new ListBoxItem { Content = e.Display(owner), Tag = e });
        var sel = _list.Items.OfType<ListBoxItem>().FirstOrDefault(i => !selectFirst && Equals(i.Tag, keep));
        if (sel is null && _list.Items.Count > 0 && selectFirst && p.Length > 0) sel = (ListBoxItem)_list.Items[0];
        _list.SelectedItem = sel;
    }

    private Entry? Selected => (_list.SelectedItem as ListBoxItem)?.Tag as Entry;

    private void Accept()
    {
        if (Selected is not { } e) return;
        var name = (_owner.IsChecked == true ? e.Schema + "." : "") + e.Name;
        SelectedName = System.Text.RegularExpressions.Regex.IsMatch(e.Name, @"^[A-Za-z_][A-Za-z0-9_@#$]*$") ? name : (_owner.IsChecked == true ? e.Schema + "." : "") + Quote(e.Name);
        DialogResult = true;
    }

    private async Task ShowColumnsAsync()
    {
        if (Selected is not { } e || _db.SelectedItem is not string db) return;
        try
        {
            var table = new System.Data.DataTable();
            foreach (var h in new[] { "Column", "Type", "Length", "Nullable" }) table.Columns.Add(h, typeof(string));
            var sql = _asa
                ? "SELECT c.column_name, d.domain_name, c.width, CASE WHEN c.nulls = 'Y' THEN 1 ELSE 0 END FROM SYS.SYSCOLUMN c " +
                  "JOIN SYS.SYSDOMAIN d ON d.domain_id = c.domain_id JOIN SYS.SYSTABLE t ON t.table_id = c.table_id " +
                  $"JOIN SYS.SYSUSER u ON u.user_id = t.creator WHERE t.table_name = {Lit(e.Name)} AND u.user_name = {Lit(e.Schema)} ORDER BY c.column_id"
                : $"SELECT c.name, t.name, c.max_length, c.is_nullable FROM {Quote(db)}.sys.columns c " +
                  $"JOIN {Quote(db)}.sys.types t ON t.user_type_id = c.user_type_id " +
                  $"WHERE c.object_id = OBJECT_ID({Lit($"{Quote(db)}.{Quote(e.Schema)}.{Quote(e.Name)}")}) ORDER BY c.column_id";
            await using var cmd = _create(sql);
            await using (var r = await cmd.ExecuteReaderAsync())
                while (await r.ReadAsync())
                    table.Rows.Add(r.GetString(0), r.GetString(1), Convert.ToInt32(r.GetValue(2)).ToString(), Convert.ToInt32(r.GetValue(3)) != 0 ? "Yes" : "No");

            var list = new DataGrid
            {
                ItemsSource = table.DefaultView, IsReadOnly = true, AutoGenerateColumns = true, Margin = new Thickness(10),
                SelectionUnit = DataGridSelectionUnit.CellOrRowHeader, GridLinesVisibility = DataGridGridLinesVisibility.All,
                HeadersVisibility = DataGridHeadersVisibility.Column
            };
            var close = new Button { Content = "Close", IsCancel = true, IsDefault = true, Width = 80, Margin = new Thickness(10, 0, 10, 10), HorizontalAlignment = HorizontalAlignment.Right };
            var panel = new DockPanel();
            DockPanel.SetDock(close, Dock.Bottom);
            panel.Children.Add(close);
            panel.Children.Add(list);
            new Window
            {
                Title = $"Columns - {e.Schema}.{e.Name}", Width = 460, Height = 360, Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, Content = panel
            }.ShowDialog();
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
