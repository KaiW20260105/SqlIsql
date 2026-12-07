using System.Data.Common;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SqlIsql.Desktop;

/// <summary>F8 "Lookup Procedure Name" dialog for stored procedures and functions (SQL Server and SQL Anywhere). "More" shows the definition.</summary>
public sealed class LookupProcedureDialog : Window
{
    private sealed record Entry(string Schema, string Name)
    {
        public string Display(bool owner) => owner ? $"{Schema}.{Name}" : Name;
    }

    // SQL Anywhere (Sybase) system owners.
    private const string AsaSystemOwners = "('SYS','dbo','rs_systabgroup')";

    private readonly Func<string, DbCommand> _create;
    private readonly bool _asa;
    private readonly TextBox _prefix = new() { Margin = new Thickness(0, 4, 0, 12), Padding = new Thickness(2) };
    private readonly ComboBox _db = new() { Margin = new Thickness(0, 4, 0, 12), Padding = new Thickness(4, 3, 4, 3) };
    private readonly ListBox _list = new() { Height = 150, Margin = new Thickness(0, 4, 0, 10) };
    private readonly CheckBox _owner = new() { Content = "Show _owner names", Margin = new Thickness(0, 0, 24, 10) };
    private readonly CheckBox _system = new() { Content = "Show system o_bjects", Margin = new Thickness(0, 0, 0, 10) };
    private readonly TextBox _definition = new()
    {
        IsReadOnly = true, Height = 260, Margin = new Thickness(0, 10, 0, 0), FontFamily = new System.Windows.Media.FontFamily("Consolas"),
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Visibility = Visibility.Collapsed, AcceptsReturn = true, AcceptsTab = true
    };
    private readonly Button _more = new() { Content = "_More >>", Width = 80, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(0, 4, 0, 4) };
    private List<Entry> _all = [];
    private bool _loading;
    private int _defVersion;

    /// <summary>Text to insert into the editor when the dialog is accepted.</summary>
    public string? SelectedName { get; private set; }

    public LookupProcedureDialog(Func<string, DbCommand> createCommand, bool isSqlAnywhere, IReadOnlyList<string> databases, string currentDatabase, string initialPrefix)
    {
        _create = createCommand;
        _asa = isSqlAnywhere;
        Title = "Lookup Procedure Name";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;

        _prefix.Text = initialPrefix;
        foreach (var d in databases) _db.Items.Add(d);
        _db.SelectedItem = databases.FirstOrDefault(d => string.Equals(d, currentDatabase, StringComparison.OrdinalIgnoreCase)) ?? currentDatabase;

        var ok = new Button { Content = "OK", IsDefault = true, Width = 80, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(0, 4, 0, 4) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Width = 80, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(0, 4, 0, 4) };
        var help = new Button { Content = "_Help", Width = 80, Padding = new Thickness(0, 4, 0, 4) };
        ok.Click += (_, _) => Accept();
        _list.MouseDoubleClick += (_, _) => Accept();
        _more.Click += async (_, _) => await ToggleMoreAsync();
        help.Click += (_, _) => MessageBox.Show(this,
            "Type the first characters of a procedure or function name, choose a database, select it and click OK to insert the name into the editor. Click More to see its definition.",
            Title, MessageBoxButton.OK, MessageBoxImage.Information);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { _more, ok, cancel, help } };
        Content = new StackPanel
        {
            Margin = new Thickness(14),
            Children =
            {
                new TextBlock { Text = "1. Type the first few characters of the procedure you are looking for" },
                _prefix,
                new TextBlock { Text = "2. Select a database" },
                _db,
                new TextBlock { Text = "3. Click the procedure you want, then click OK" },
                _list,
                new WrapPanel { Children = { _owner, _system } },
                buttons,
                _definition
            }
        };

        _prefix.TextChanged += (_, _) => Refilter(selectFirst: true);
        _db.SelectionChanged += async (_, _) => await LoadAsync();
        _system.Checked += async (_, _) => await LoadAsync();
        _system.Unchecked += async (_, _) => await LoadAsync();
        _owner.Checked += (_, _) => Refilter(false);
        _owner.Unchecked += (_, _) => Refilter(false);
        _list.SelectionChanged += async (_, _) => { if (_definition.Visibility == Visibility.Visible) await ShowDefinitionAsync(); };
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

    private Entry? Selected => (_list.SelectedItem as ListBoxItem)?.Tag as Entry;

    private async Task LoadAsync()
    {
        if (_loading || _db.SelectedItem is not string db) return;
        _loading = true;
        try
        {
            var system = _system.IsChecked == true;
            var sql = _asa
                ? "SELECT u.user_name, p.proc_name FROM SYS.SYSPROCEDURE p JOIN SYS.SYSUSER u ON u.user_id = p.creator " +
                  (system ? "" : $"WHERE u.user_name NOT IN {AsaSystemOwners} ") + "ORDER BY p.proc_name, u.user_name"
                : $"SELECT s.name, o.name FROM {Quote(db)}.sys.all_objects o JOIN {Quote(db)}.sys.schemas s ON s.schema_id = o.schema_id " +
                  "WHERE o.type IN ('P','PC','RF','X','FN','IF','TF','FS','FT') " + (system ? "" : "AND o.is_ms_shipped = 0 ") + "ORDER BY o.name, s.name";
            _all = [];
            await using var cmd = _create(sql);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) _all.Add(new Entry(r.GetString(0), r.GetString(1)));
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
        var keep = Selected;
        _list.Items.Clear();
        foreach (var e in _all.Where(e => e.Name.StartsWith(p, StringComparison.OrdinalIgnoreCase) || e.Display(true).StartsWith(p, StringComparison.OrdinalIgnoreCase)))
            _list.Items.Add(new ListBoxItem { Content = e.Display(owner), Tag = e });
        var sel = _list.Items.OfType<ListBoxItem>().FirstOrDefault(i => !selectFirst && Equals(i.Tag, keep));
        if (sel is null && selectFirst && p.Length > 0 && _list.Items.Count > 0) sel = (ListBoxItem)_list.Items[0];
        _list.SelectedItem = sel;
    }

    private void Accept()
    {
        if (Selected is not { } e) return;
        var prefix = _owner.IsChecked == true ? e.Schema + "." : "";
        SelectedName = prefix + (System.Text.RegularExpressions.Regex.IsMatch(e.Name, @"^[A-Za-z_][A-Za-z0-9_@#$]*$") ? e.Name : Quote(e.Name));
        DialogResult = true;
    }

    private async Task ToggleMoreAsync()
    {
        if (_definition.Visibility == Visibility.Visible)
        {
            _definition.Visibility = Visibility.Collapsed;
            _more.Content = "_More >>";
            return;
        }

        _definition.Visibility = Visibility.Visible;
        _more.Content = "<< _Less";
        await ShowDefinitionAsync();
    }

    private async Task ShowDefinitionAsync()
    {
        var version = ++_defVersion;
        if (Selected is not { } e || _db.SelectedItem is not string db)
        {
            _definition.Text = "";
            return;
        }

        try
        {
            var sql = _asa
                ? $"SELECT p.proc_defn FROM SYS.SYSPROCEDURE p JOIN SYS.SYSUSER u ON u.user_id = p.creator WHERE p.proc_name = {Lit(e.Name)} AND u.user_name = {Lit(e.Schema)}"
                : $"SELECT m.definition FROM {Quote(db)}.sys.all_sql_modules m WHERE m.object_id = OBJECT_ID({Lit($"{Quote(db)}.{Quote(e.Schema)}.{Quote(e.Name)}")})";
            await using var cmd = _create(sql);
            var value = await cmd.ExecuteScalarAsync();
            if (version != _defVersion) return;
            var text = value is null or DBNull ? "(definition is not available - it may be encrypted or compiled)" : Convert.ToString(value) ?? "";
            _definition.Text = text.Replace("\r\n", "\n").Replace("\n", "\r\n");
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            if (version == _defVersion) _definition.Text = ex.Message;
        }
    }
}
