using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SqlIsql.Connections;
using SqlIsql.Execution;
using SqlIsql.GridEngine;
using SqlIsql.SqlAnywhere;
using SqlIsql.Transactions;

namespace SqlIsql.Desktop;

/// <summary>Session-only credential store (nothing is written to disk).</summary>
internal sealed class InMemoryCredentialStore : ICredentialStore
{
    private readonly Dictionary<ProfileId, ConnectionCredentials> _items = [];
    public Task SaveAsync(ProfileId id, ConnectionCredentials credentials, CancellationToken cancellationToken = default) { _items[id] = credentials; return Task.CompletedTask; }
    public Task<ConnectionCredentials?> GetAsync(ProfileId id, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(id));
    public Task DeleteAsync(ProfileId id, CancellationToken cancellationToken = default) { _items.Remove(id); return Task.CompletedTask; }
}

internal sealed class MessageBoxPrompt : ICloseConfirmationPrompt
{
    public Task<CloseDecision> AskUnsavedGridEditsAsync(int editCount, CancellationToken cancellationToken = default) =>
        Task.FromResult(MessageBox.Show($"{editCount} grid edit(s) have not been applied. Discard them?", "Unsaved grid edits", MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK
            ? CloseDecision.DiscardGridEdits : CloseDecision.Cancel);

    public Task<CloseDecision> AskUncommittedTransactionAsync(SessionTransactionState state, CancellationToken cancellationToken = default)
    {
        var r = MessageBox.Show("This connection has an uncommitted transaction.\n\nYes = COMMIT\nNo = ROLLBACK\nCancel = keep the tab open",
            "Uncommitted transaction", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
        return Task.FromResult(r switch { MessageBoxResult.Yes => CloseDecision.Commit, MessageBoxResult.No => CloseDecision.Rollback, _ => CloseDecision.Cancel });
    }
}

public partial class MainWindow : Window
{
    private readonly InMemoryCredentialStore _credentials = new();
    private readonly SqlServerSessionManager _sessions;
    private readonly QueryCancellationService _cancellation = new();
    private readonly TransactionManager _transactions = new(new SessionTransactionFactory(new TransactionStateProbe()));
    private readonly ISqlExecutor _executor;
    private readonly ITransactionLifecycleCoordinator _coordinator;
    private readonly UserSettings _settings = UserSettings.Load();
    private readonly ConnectionLog _connLog = new(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(UserSettings.FilePath)!, "connection-history.jsonl"));

    private void LogDisconnect(QueryTab tab)
    {
        if (tab.ConnectionLogId is { } id) _connLog.Closed(id);
        tab.ConnectionLogId = null;
        tab.StorePid = null;
        tab.StoreName = null;
    }

    private void History_Click(object sender, RoutedEventArgs e) =>
        new ConnectionHistoryDialog(_connLog, () => Tabs.Items.OfType<QueryTab>().Where(t => t.ConnectionLogId is not null).Select(t => t.ConnectionLogId!.Value).ToHashSet()) { Owner = this }.ShowDialog();
    private readonly SqlServerConnectionStringFactory _csFactory;
    private readonly IAuthenticationProvider[] _authProviders;
    private int _tabCounter;

    private GridEditService CreateGridService()
    {
        var sb = new StatementBuilder();
        return new GridEditService(new EditabilityAnalyzer(new AuxiliaryConnectionProvider(_csFactory, _authProviders)),
            sb, new ApplyCoordinator(new SavepointService(), new ConcurrencyClassifier()), new BulkUpdatePreviewBuilder(sb));
    }

    private GridContext GridContextFor(QueryTab tab, ISqlSession session) => new(
        session,
        CreateGridService,
        async () =>
        {
            if (_transactions.Find(session.Id) is { } tx) await tx.RefreshAsync();
            RefreshStatus();
        },
        () => tab.Running is not null,
        text => ExecutionStatus.Text = text,
        this);

    public MainWindow()
    {
        InitializeComponent();
        EditColors.Apply(_settings);
        CodeCompletionItem.IsChecked = _settings.CodeCompletion;
        RowLimitBox.Text = _settings.RowLimit;
        ApplyAllFonts();
        _csFactory = new SqlServerConnectionStringFactory();
        _authProviders = [new WindowsAuthenticationProvider(), new SqlServerAuthenticationProvider(_credentials)];
        _sessions = new SqlServerSessionManager(_csFactory, _authProviders);
        _executor = new SqlExecutor(new ScriptSplitter(), new RowLimitPolicy(), new TruncationPlanner(), new SqlErrorTranslator(),
            new ExecutionStatisticsCollector(), _cancellation);
        _coordinator = new TransactionLifecycleCoordinator(_transactions, new TransactionStatementAnalyzer(),
            new CloseGuard(_transactions, new MessageBoxPrompt()));

        CommandBindings.Add(new CommandBinding(ApplicationCommands.New, (_, _) => NewBlankTab()));
        InputBindings.Add(new KeyBinding(ApplicationCommands.New, Key.T, ModifierKeys.Control));
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F5) { e.Handled = true; _ = ExecuteAsync(selectedOnly: false); }
            else if (e.Key == Key.F1) { e.Handled = true; HelpWindow.ShowHelp(this); }
            else if (e.Key == Key.F7) { e.Handled = true; _ = LookupTableAsync(); }
            else if (e.Key == Key.F4) { e.Handled = true; ShowSqlHistory(); }
            else if (e.Key == Key.F8) { e.Handled = true; _ = LookupAsync(procedure: true); }
            else if (e.Key == Key.F11) { e.Handled = true; Connect_Click(this, e); }
            else if (e.Key == Key.F12) { e.Handled = true; Disconnect_Click(this, e); }
            else if (e.Key == Key.F9) { e.Handled = true; _ = ExecuteAsync(selectedOnly: true); }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.O) { e.Handled = true; OpenScript_Click(this, e); }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.S) { e.Handled = true; SaveScript(Current, false); }
            else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.C) { e.Handled = true; Commit_Click(this, e); }
            else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.R) { e.Handled = true; Rollback_Click(this, e); }
        };
        _plusTab.AllowDrop = true;
        _plusTab.Drop += PlusTab_Drop;
        Tabs.Items.Add(_plusTab);
        AddTab();
        RestoreWindowPlacement();
        _history.Purge(_settings.HistoryRetentionDays);
        ContentRendered += (_, _) =>
        {
            if (_startupConnectShown) return;
            _startupConnectShown = true;
            Connect_Click(this, new RoutedEventArgs());
        };
    }

    private bool _startupConnectShown;

    private QueryTab? Current => Tabs.SelectedItem as QueryTab;

    private void OpenScript_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "SQL scripts (*.sql)|*.sql|Text files (*.txt)|*.txt|All files|*.*" };
        if (dlg.ShowDialog(this) != true) return;
        string text;
        try { text = System.IO.File.ReadAllText(dlg.FileName); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, "Open Script", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        // Never overwrite work: only an untouched scratch tab is reused, otherwise the script opens in a new tab.
        var tab = Current is { ScriptPath: null } c && c.Editor.Text.Length == 0 ? c : AddTab();
        tab.SetScript(text, dlg.FileName);
        UpdateTabHeader(tab);
        ExecutionStatus.Text = "Opened " + dlg.FileName;
    }

    private void SaveScript_Click(object sender, RoutedEventArgs e) => SaveScript(Current, false);

    private void SaveScriptAs_Click(object sender, RoutedEventArgs e) => SaveScript(Current, true);

    private bool SaveScript(QueryTab? tab, bool saveAs)
    {
        if (tab is null) return false;
        var path = tab.ScriptPath;
        if (saveAs || path is null)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "SQL scripts (*.sql)|*.sql|Text files (*.txt)|*.txt|All files|*.*", DefaultExt = ".sql", AddExtension = true,
                FileName = tab.ScriptPath is null ? $"Query{tab.Number}.sql" : System.IO.Path.GetFileName(tab.ScriptPath)
            };
            if (dlg.ShowDialog(this) != true) return false;
            path = dlg.FileName;
        }

        try { System.IO.File.WriteAllText(path, tab.Editor.Text, new System.Text.UTF8Encoding(false)); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, "Save Script", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }

        tab.MarkSaved(path);
        UpdateTabHeader(tab);
        ExecutionStatus.Text = "Saved " + path;
        return true;
    }

    /// <summary>Asks to save a modified script file; false means the user cancelled.</summary>
    private bool ConfirmScriptSaved(QueryTab tab)
    {
        if (tab.ScriptPath is null || !tab.ScriptModified) return true;
        Tabs.SelectedItem = tab;
        var answer = MessageBox.Show(this, $"Save changes to {tab.Label}?", "Unsaved script", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return answer switch { MessageBoxResult.Yes => SaveScript(tab, false), MessageBoxResult.No => true, _ => false };
    }

    private void ImportCsv_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } tab) return;
        var dlg = new ImportCsvDialog(sqlServer: tab.Asa is null) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Script is not { } script) return;
        var existing = tab.Editor.Text;
        tab.Editor.Text = existing.Length == 0 ? script : existing.TrimEnd() + Environment.NewLine + Environment.NewLine + script;
        tab.Editor.CaretOffset = tab.Editor.Text.Length;
        tab.Editor.ScrollToEnd();
        ExecutionStatus.Text = "CSV import script added to the editor. Review it, then press F5.";
    }

    private async void ExportCsv_Click(object sender, RoutedEventArgs e) => await ExportAsync(xlsx: false);

    private async void ExportExcel_Click(object sender, RoutedEventArgs e) => await ExportAsync(xlsx: true);

    private async Task ExportAsync(bool xlsx)
    {
        if (Current?.SelectedResultSet is not { } rs)
        {
            MessageBox.Show(this, "Select a result tab that contains rows (run a query first).", "Export Results", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = xlsx ? "Excel workbook (*.xlsx)|*.xlsx" : "CSV files (*.csv)|*.csv", DefaultExt = xlsx ? ".xlsx" : ".csv", AddExtension = true,
            FileName = $"Result{rs.Index + 1}"
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            ExecutionStatus.Text = "Exporting...";
            await Task.Run(() => { if (xlsx) ResultExporter.WriteXlsx(dlg.FileName, rs); else ResultExporter.WriteCsv(dlg.FileName, rs); });
            ExecutionStatus.Text = $"Exported {rs.Rows.RowCount:N0} row(s) to {dlg.FileName}{(rs.IsTruncated ? " (result was truncated by the row limit)" : "")}";
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ExecutionStatus.Text = "Export failed";
            MessageBox.Show(this, ex.Message, "Export Results", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void MenuNewTab_Click(object sender, RoutedEventArgs e) => NewBlankTab();

    /// <summary>A new empty tab offers the Connect window straight away.</summary>
    private void NewBlankTab()
    {
        AddTab();
        Dispatcher.BeginInvoke(new Action(() => Connect_Click(this, new RoutedEventArgs())), System.Windows.Threading.DispatcherPriority.Background);
    }

    private async void MenuCloseTab_Click(object sender, RoutedEventArgs e)
    {
        if (Current is { } t) await CloseTabAsync(t);
    }

    private void MenuExit_Click(object sender, RoutedEventArgs e) => Close();

    private void MenuHelp_Click(object sender, RoutedEventArgs e) => HelpWindow.ShowHelp(this);

    private void MenuAbout_Click(object sender, RoutedEventArgs e)
    {
        var asm = System.Reflection.Assembly.GetExecutingAssembly();
        var version = asm.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion
            ?? asm.GetName().Version?.ToString() ?? "unknown";
        MessageBox.Show(this, $"SqlIsql - SQL Server and SQL Anywhere query tool.\nVersion {version}\n\nNothing is committed until you Commit.\n\nNot production-ready.", "About", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void ApplyAllFonts()
    {
        var family = new System.Windows.Media.FontFamily(_settings.MenuFontFamily);
        var size = UserSettings.ClampFontSize(_settings.MenuFontSize);
        foreach (Control c in new Control[] { Tabs, MainStatusBar, MainMenu })
        {
            c.FontFamily = family;
            c.FontSize = size;
        }

        ToolbarBorder.SetValue(System.Windows.Documents.TextElement.FontFamilyProperty, family);
        ToolbarBorder.SetValue(System.Windows.Documents.TextElement.FontSizeProperty, size);
        foreach (var t in Tabs.Items.OfType<QueryTab>()) t.ApplyFonts(_settings);
    }

    private void ZoomFont(bool editor, int delta)
    {
        var step = delta > 0 ? 1 : -1;
        if (editor) _settings.EditorFontSize = UserSettings.ClampFontSize(_settings.EditorFontSize + step);
        else _settings.ResultFontSize = UserSettings.ClampFontSize(_settings.ResultFontSize + step);
        foreach (var t in Tabs.Items.OfType<QueryTab>()) t.ApplyFonts(_settings);
        _settings.Save();
    }

    private void Fonts_Click(object sender, RoutedEventArgs e)
    {
        if (new FontDialog(_settings) { Owner = this }.ShowDialog() == true) ApplyAllFonts();
    }

    private void EditColors_Click(object sender, RoutedEventArgs e) => new EditColorsDialog(_settings) { Owner = this }.ShowDialog();

    private void AutoRowHeight_Click(object sender, RoutedEventArgs e)
    {
        GridHelper.AutoRowHeight = ((MenuItem)sender).IsChecked;
        foreach (var t in Tabs.Items.OfType<QueryTab>()) t.ApplyAutoRowHeight();
    }

    private void CodeCompletion_Click(object sender, RoutedEventArgs e)
    {
        _settings.CodeCompletion = ((MenuItem)sender).IsChecked;
        _settings.Save();
    }

    private QueryTab AddTab()
    {
        var tab = new QueryTab(++_tabCounter);
        tab.Completion = new CodeCompletion(tab, () => _settings.CodeCompletion);
        tab.ApplyFonts(_settings);
        tab.ZoomRequested += (editor, delta) => ZoomFont(editor, delta);
        tab.ScriptModifiedChanged += () => UpdateTabHeader(tab);
        var close = new Button { Content = "X", ToolTip = "Close tab", FontWeight = FontWeights.Bold, Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(6, 0, 0, 0), BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent };
        close.Click += async (_, _) => await CloseTabAsync(tab);
        tab.Padding = new Thickness(0);
        tab.Header = new StackPanel { Orientation = Orientation.Horizontal, Children = { new Image { Width = 16, Height = 16, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed }, new TextBlock { Text = "", Margin = new Thickness(8, 3, 0, 3), VerticalAlignment = VerticalAlignment.Center }, close } };
        UpdateTabHeader(tab);
        EnableTabDrag(tab);
        Tabs.Items.Insert(Tabs.Items.Count - 1, tab);
        Tabs.SelectedItem = tab;
        return tab;
    }

    private void EnableTabDrag(QueryTab tab)
    {
        tab.AllowDrop = true;
        tab.DragOver += (_, e) =>
        {
            if (!e.Data.GetDataPresent(typeof(QueryTab))) return;
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        };
        tab.Drop += (_, e) =>
        {
            if (!e.Data.GetDataPresent(typeof(QueryTab)) || e.Data.GetData(typeof(QueryTab)) is not QueryTab src || src == tab) return;
            e.Handled = true;
            MoveTab(src, tab);
        };
        Point? start = null;
        var header = (StackPanel)tab.Header;
        header.PreviewMouseLeftButtonDown += (_, e) => start = e.OriginalSource is DependencyObject d && d is not Button && !IsInsideButton(d) ? e.GetPosition(this) : null;
        header.PreviewMouseLeftButtonUp += (_, _) => start = null;
        header.PreviewMouseMove += (_, e) =>
        {
            if (start is not { } s || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - s.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(p.Y - s.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            start = null;
            DragDrop.DoDragDrop(header, new DataObject(typeof(QueryTab), tab), DragDropEffects.Copy | DragDropEffects.Move);
        };
    }

    /// <summary>Moves <paramref name="src"/> to where <paramref name="target"/> is; the "+" tab always stays last.</summary>
    private void MoveTab(QueryTab src, QueryTab target)
    {
        var from = Tabs.Items.IndexOf(src);
        var to = Tabs.Items.IndexOf(target);
        if (from < 0 || to < 0 || from == to) return;
        var selected = Tabs.SelectedItem;
        _suppressPlus = true;
        try
        {
            Tabs.Items.Remove(src);
            Tabs.Items.Insert(Math.Min(to, Tabs.Items.Count - 1), src);
            Tabs.SelectedItem = src == selected || selected is not QueryTab ? src : selected;
        }
        finally { _suppressPlus = false; }
    }

    private static bool IsInsideButton(DependencyObject d)
    {
        for (; d is not null; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
            if (d is Button) return true;
        return false;
    }

    // Dropping a connected tab on "+" opens a new tab connected to the same database.
    private async void PlusTab_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(QueryTab)) || e.Data.GetData(typeof(QueryTab)) is not QueryTab source) return;
        e.Handled = true;
        if (source.Asa is null && source.Session is null)
        {
            ExecutionStatus.Text = "Drag a connected tab onto + to open a new tab on the same database.";
            return;
        }

        var tab = AddTab();
        try
        {
            if (source.Asa is { } asa)
            {
                await ConnectAsaAsync(tab, asa.Info);
                return;
            }

            var profile = source.Session!.Profile with { Id = ProfileId.New() };
            if (profile.Authentication == AuthenticationMode.SqlServer)
            {
                var creds = await _credentials.GetAsync(source.Session.Profile.Id);
                if (creds is null) { ExecutionStatus.Text = "Credentials are no longer available; use Connect."; return; }
                await _credentials.SaveAsync(profile.Id, creds);
            }

            ExecutionStatus.Text = "Connecting...";
            try
            {
                // Follow the source tab's current database (it may have changed with USE).
                var current = source.Session.CurrentDatabase;
                tab.Session = await _sessions.CreateSessionAsync(string.IsNullOrEmpty(current) ? profile : profile with { Database = current });
                await _coordinator.OnSessionOpenedAsync(tab.Session);
                tab.StorePid = source.StorePid;
                tab.StoreName = source.StoreName;
                tab.ConnectionLogId = _connLog.Opened(
                    profile.Authentication == AuthenticationMode.SqlServer ? profile.UserName! : ConnectionLog.CurrentOsUser + " (Windows)",
                    "SQL Server", profile.Server, tab.Session.CurrentDatabase ?? profile.Database, tab.StorePid, tab.StoreName);
                ExecutionStatus.Text = "Connected";
            }
            catch (Exception ex)
            {
                tab.Session = null;
                await _credentials.DeleteAsync(profile.Id);
                ExecutionStatus.Text = "Connection failed";
                MessageBox.Show(this, ex.Message, "Connection failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        finally
        {
            UpdateTabHeader(tab);
            RefreshStatus();
        }
    }

    private static readonly System.Windows.Media.ImageSource? AsaIcon = LoadIcon("sybase.png");
    private static readonly System.Windows.Media.ImageSource? SqlServerIcon = LoadIcon("mssql.png");

    private static System.Windows.Media.ImageSource? LoadIcon(string name)
    {
        try
        {
            var img = new System.Windows.Media.Imaging.BitmapImage(new Uri($"pack://application:,,,/Images/{name}"));
            img.Freeze();
            return img;
        }
        catch (Exception)
        {
            return null; // a missing icon must never break connecting
        }
    }

    private static readonly string[] TabPalette =
    [
        "#CFE8FF", "#D6F5D6", "#FFE5C2", "#EBD9FF", "#FFD9E4", "#D3F3F0", "#FFF6B8", "#E1E8C9", "#FFD6CC", "#D9DDF7", "#F0DCC8", "#DDEFD2"
    ];
    private readonly Dictionary<string, System.Windows.Media.Brush> _dbColors = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>One light colour per distinct database, so tabs on the same database always share a colour.</summary>
    private System.Windows.Media.Brush TabBrushFor(string key)
    {
        if (_dbColors.TryGetValue(key, out var b)) return b;
        var n = _dbColors.Count;
        var baseColor = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(TabPalette[n % TabPalette.Length]);
        // After the palette is used up, lighten the repeats slightly so they differ a little from the first round.
        var round = n / TabPalette.Length;
        byte Mix(byte c) => (byte)(c + (255 - c) * Math.Min(round, 3) / 6);
        b = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(Mix(baseColor.R), Mix(baseColor.G), Mix(baseColor.B)));
        b.Freeze();
        _dbColors[key] = b;
        return b;
    }

    private void UpdateTabHeader(QueryTab tab)
    {
        var tx = tab.Session is null ? null : _transactions.Find(tab.Session.Id)?.State;
        tab.UpdateHeader(tx);
        if (tab.Header is StackPanel p && p.Children[0] is Image icon && p.Children[1] is TextBlock t)
        {
            var colorKey = tab.Asa is not null ? "asa|" + tab.Asa.Info.DisplayName
                : tab.Session is not null ? $"sql|{tab.Session.Profile.Server}|{tab.Session.CurrentDatabase}"
                : null;
            p.Background = colorKey is null ? System.Windows.Media.Brushes.Transparent : TabBrushFor(colorKey);
            // Sybase lightning bolt = SQL Anywhere / Sybase ASA, red database = SQL Server, no icon = not connected.
            icon.Source = tab.Asa is not null ? AsaIcon : tab.Session is not null ? SqlServerIcon : null;
            icon.Visibility = icon.Source is null ? Visibility.Collapsed : Visibility.Visible;
            p.Margin = new Thickness(0, 0, 0, 0);
            var db = tab.Asa is not null ? $"ASA: {tab.Asa.Info.DisplayName}" : tab.Session is null ? "not connected" : tab.Session.CurrentDatabase ?? tab.Session.Profile.Server;
            t.Text = $"{(tab.StorePid is null ? "" : $"[PID {tab.StorePid}] ")}{(tab.ScriptModified && tab.ScriptPath is not null ? "● " : "")}{tab.Label} [{db}]{(tx?.IsPending == true || tab.Asa?.HasPendingChanges == true ? " *" : "")}";
        }
    }

    private bool _suppressDb;

    private void UpdateDbBox(QueryTab tab)
    {
        if (DbBox.IsDropDownOpen) return;
        _suppressDb = true;
        try
        {
            var current = tab.Session?.CurrentDatabase;
            DbBox.IsEnabled = current is not null && tab.Asa is null;
            if (current is null) { DbBox.Items.Clear(); return; }
            if (DbBox.Items.Count != 1 || !Equals(DbBox.Items[0], current))
            {
                DbBox.Items.Clear();
                DbBox.Items.Add(current);
            }

            DbBox.SelectedItem = current;
        }
        finally { _suppressDb = false; }
    }

    private Task LookupTableAsync() => LookupAsync(procedure: false);

    /// <summary>The identifier touching the caret (before, inside or right after it), or empty.</summary>
    private static string WordAtCaret(ICSharpCode.AvalonEdit.TextEditor editor)
    {
        static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '@' or '#' or '$' or '.';
        var doc = editor.Document;
        var line = doc.GetLineByOffset(editor.CaretOffset);
        var text = doc.GetText(line.Offset, line.Length);
        var pos = editor.CaretOffset - line.Offset;
        int start = pos, end = pos;
        while (start > 0 && IsWord(text[start - 1])) start--;
        while (end < text.Length && IsWord(text[end])) end++;
        var word = text[start..end];
        if (word.Length == 0 || word.Trim('.').Length == 0) return "";
        // Select the word so the chosen name replaces it.
        editor.Select(line.Offset + start, end - start);
        return word;
    }

    private async Task LookupAsync(bool procedure)
    {
        if (Current is not { } tab || (tab.Session is null && tab.Asa is null))
        {
            ExecutionStatus.Text = "Lookup requires a connected tab.";
            return;
        }

        if (tab.Running is not null) return;
        try
        {
            var seed = tab.Editor.SelectedText.Trim();
            if (seed.Length == 0) seed = WordAtCaret(tab.Editor);
            Func<string, System.Data.Common.DbCommand> create;
            bool isAsa;
            IReadOnlyList<string> dbs;
            string current;
            if (tab.Asa is { } asa)
            {
                var db = asa.Info.DatabaseName;
                if (string.IsNullOrWhiteSpace(db)) db = asa.DisplayName;
                create = asa.CreateLookupCommand; isAsa = true; dbs = [db]; current = db;
            }
            else
            {
                var s = tab.Session!;
                dbs = await DatabaseChooser.ListAsync(s.UnderlyingConnection);
                create = sql => new Microsoft.Data.SqlClient.SqlCommand(sql, s.UnderlyingConnection);
                isAsa = false; current = s.CurrentDatabase ?? "";
            }

            string? name;
            if (procedure)
            {
                var dlg = new LookupProcedureDialog(create, isAsa, dbs, current, seed) { Owner = this };
                name = dlg.ShowDialog() == true ? dlg.SelectedName : null;
            }
            else
            {
                var dlg = new LookupTableDialog(create, isAsa, dbs, current, seed) { Owner = this };
                name = dlg.ShowDialog() == true ? dlg.SelectedName : null;
            }

            if (name is not null)
            {
                var editor = tab.Editor;
                editor.Document.Replace(editor.SelectionStart, editor.SelectionLength, name);
                editor.Focus();
            }
        }
        catch (Exception ex) when (ex is System.Data.Common.DbException or InvalidOperationException)
        {
            ExecutionStatus.Text = "Lookup failed: " + ex.Message;
        }
    }

    private void LookupProcedure_Click(object sender, RoutedEventArgs e) => _ = LookupAsync(procedure: true);

    private readonly SqlHistory _history = new(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(UserSettings.FilePath)!, "sql-history.json"));

    private static (string Key, string Label)? HistoryKey(QueryTab tab) =>
        tab.StorePid is { } pid ? ($"PID {pid}", tab.PidLabel ?? $"PID {pid}")
        : tab.Asa is { } asa ? ($"ASA: {asa.Info.DisplayName}", $"ASA: {asa.Info.DisplayName}")
        : tab.Session is { } s ? ($"SQL Server: {s.Profile.Server}", s.Profile.Server)
        : null;

    private SqlHistoryEntry? RecordHistory(QueryTab tab, string sql) =>
        HistoryKey(tab) is { } k ? _history.Record(k.Key, k.Label, sql) : null;

    private void RecordHistoryStats(SqlHistoryEntry? entry, ExecutionResult result)
    {
        if (entry is null || result.WasCancelled) return;
        _history.SetStats(entry, (long)result.Statistics.TotalDuration.TotalMilliseconds, result.Statistics.RowsReturned, result.Statistics.RowsAffected);
    }

    private void SqlHistory_Click(object sender, RoutedEventArgs e) => ShowSqlHistory();

    private void ShowSqlHistory()
    {
        if (Current is not { } tab) return;
        if (HistoryKey(tab) is not { } k)
        {
            MessageBox.Show(this, "Connect this tab first; SQL history is kept per connection.", "SQL History");
            return;
        }

        var dlg = new SqlHistoryDialog(_history, k.Key, k.Label, _settings.HistoryRetentionDays, d => { _settings.HistoryRetentionDays = d; _settings.Save(); }) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.SelectedSql is not { } sql) return;
        var ed = tab.Editor;
        ed.Document.Replace(ed.SelectionStart, ed.SelectionLength, sql);
        ed.Focus();
    }

    private void LookupTable_Click(object sender, RoutedEventArgs e) => _ = LookupTableAsync();

    private async void DbBox_DropDownOpened(object? sender, EventArgs e)
    {
        if (Current is not { Session: { } s } tab || tab.Running is not null) return;
        try
        {
            var names = await DatabaseChooser.ListAsync(s.UnderlyingConnection);

            _suppressDb = true;
            try
            {
                DbBox.Items.Clear();
                foreach (var n in names) DbBox.Items.Add(n);
                DbBox.SelectedItem = names.FirstOrDefault(n => string.Equals(n, s.CurrentDatabase, StringComparison.OrdinalIgnoreCase));
            }
            finally { _suppressDb = false; }
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException)
        {
            ExecutionStatus.Text = "Could not list databases: " + ex.Message;
        }
    }

    private async void DbBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressDb || DbBox.SelectedItem is not string name || Current is not { Session: { } s } tab) return;
        if (string.Equals(name, s.CurrentDatabase, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            if (tab.Running is not null) throw new InvalidOperationException("A query is still running on this tab.");
            await s.UnderlyingConnection.ChangeDatabaseAsync(name);
            ExecutionStatus.Text = "Database changed to " + name;
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException)
        {
            MessageBox.Show(this, ex.Message, "Change database", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        UpdateTabHeader(tab);
        RefreshStatus();
    }

    // With no database given, use Nexxsys when it exists and is accessible, otherwise master.
    private static async Task UseDefaultDatabaseAsync(ISqlSession session)
    {
        try
        {
            await DatabaseChooser.UseDefaultAsync(session.UnderlyingConnection);
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException)
        {
            // Stay on the login's default database.
        }
    }

    private void UpdateConnectButtons(QueryTab? tab)
    {
        var connected = tab is not null && (tab.Session is not null || tab.Asa is not null);
        var canChange = tab is not null && tab.Running is null;
        ConnectButton.IsEnabled = MenuConnect.IsEnabled = canChange && !connected;
        DisconnectButton.IsEnabled = MenuDisconnect.IsEnabled = canChange && connected;
    }

    private void RefreshStatus()
    {
        UpdateConnectButtons(Current);
        var hasPending = Current is { } cur && (cur.Asa is { } a0
            ? a0.HasPendingChanges
            : cur.Session is { } s0 && _transactions.Find(s0.Id)?.State.IsPending == true);
        CommitButton.IsEnabled = RollbackButton.IsEnabled = CommitItem.IsEnabled = RollbackItem.IsEnabled = hasPending;
        var pid = Current?.PidLabel;
        PidBadge.Visibility = pid is null ? Visibility.Collapsed : Visibility.Visible;
        PidSeparator.Visibility = PidBadge.Visibility;
        PidBadgeText.Text = pid ?? "";
        Title = pid is null ? "SqlIsql" : $"SqlIsql - {pid}";
        if (Current is not { } tab)
        {
            ConnectionStatus.Text = "No tab";
            return;
        }

        UpdateDbBox(tab);
        if (tab.Asa is { } asa)
        {
            ConnectionStatus.Text = $"Connected (SQL Anywhere ODBC): {asa.Info.DisplayName}";
            TransactionStatus.Text = asa.HasPendingChanges ? "UNCOMMITTED (inferred from executed statements)" : "No pending changes (inferred)";
            UpdateTabHeader(tab);
            return;
        }

        if (tab.Session is null)
        {
            ConnectionStatus.Text = "Not connected";
            TransactionStatus.Text = "No transaction";
            return;
        }

        ConnectionStatus.Text = $"{tab.Session.Health}: {tab.Session.Profile.Server} / {tab.Session.CurrentDatabase}";
        var tx = _transactions.Find(tab.Session.Id)?.State;
        TransactionStatus.Text = tx is null ? "No transaction"
            : tx.IsPending ? $"UNCOMMITTED ({tx.Status}, @@TRANCOUNT={tx.TranCount})" : $"No pending changes ({tx.Status})";
        UpdateTabHeader(tab);
    }

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource != Tabs) return;
        if (Tabs.SelectedItem == _plusTab && !_suppressPlus)
        {
            NewBlankTab();
            return;
        }

        RefreshStatus();
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } tab) return;
        if (tab.Session is not null || tab.Asa is not null) return;

        var dlg = new ConnectDialog(_settings) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        if (dlg.AsaInfo is { } asaInfo)
        {
            await ConnectAsaAsync(tab, asaInfo, dlg.StorePid, dlg.StoreName);
            return;
        }

        if (dlg.Profile is not { } profile) return;

        try
        {
            ExecutionStatus.Text = "Connecting...";
            if (profile.Authentication == AuthenticationMode.SqlServer)
                await _credentials.SaveAsync(profile.Id, new ConnectionCredentials(profile.UserName!, dlg.Password ?? ""));
            tab.Session = await _sessions.CreateSessionAsync(profile);
            if (string.IsNullOrWhiteSpace(profile.Database)) await UseDefaultDatabaseAsync(tab.Session);
            await _coordinator.OnSessionOpenedAsync(tab.Session);
            tab.StorePid = dlg.StorePid;
            tab.StoreName = dlg.StoreName;
            tab.ConnectionLogId = _connLog.Opened(
                profile.Authentication == AuthenticationMode.SqlServer ? profile.UserName! : ConnectionLog.CurrentOsUser + " (Windows)",
                "SQL Server", profile.Server, tab.Session.CurrentDatabase ?? profile.Database, tab.StorePid, tab.StoreName);
            ExecutionStatus.Text = "Connected";
        }
        catch (Exception ex)
        {
            tab.Session = null;
            await _credentials.DeleteAsync(profile.Id);
            ExecutionStatus.Text = "Connection failed";
            MessageBox.Show(this, ex.Message, "Connection failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        UpdateTabHeader(tab);
        RefreshStatus();
        FocusEditor(tab);
    }

    private void FocusEditor(QueryTab tab)
    {
        if (tab.Session is null && tab.Asa is null) return;
        Dispatcher.BeginInvoke(new Action(() => { tab.Editor.Focus(); System.Windows.Input.Keyboard.Focus(tab.Editor.TextArea); }), System.Windows.Threading.DispatcherPriority.Input);
    }

    private async void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        if (Current is { } c && c.Running is null && (c.Session is not null || c.Asa is not null)) await CloseSessionAsync(c);
        RefreshStatus();
    }

    private async Task ConnectAsaAsync(QueryTab tab, AsaConnectionInfo info, string? pid = null, string? storeName = null)
    {
        var session = new AsaSession(info);
        try
        {
            ExecutionStatus.Text = "Connecting...";
            await session.OpenAsync();
            tab.Asa = session;
            tab.StorePid = pid;
            tab.StoreName = storeName;
            tab.ConnectionLogId = _connLog.Opened(info.UserId, "SQL Anywhere", info.DisplayName,
                string.IsNullOrWhiteSpace(info.DatabaseName) ? null : info.DatabaseName, pid, storeName);
            ExecutionStatus.Text = "Connected";
        }
        catch (Exception ex)
        {
            await session.DisposeAsync();
            ExecutionStatus.Text = "Connection failed";
            MessageBox.Show(this, ex.Message, "Connection failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        UpdateTabHeader(tab);
        RefreshStatus();
        FocusEditor(tab);
    }

    private async Task<bool> ConfirmAsaCloseAsync(AsaSession asa)
    {
        if (!asa.HasPendingChanges) return true;
        var answer = MessageBox.Show(this,
            "This SQL Anywhere connection has uncommitted changes.\n\nYes = COMMIT, No = ROLLBACK, Cancel = keep the tab open.",
            "Uncommitted changes", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
        if (answer == MessageBoxResult.Cancel) return false;
        try
        {
            if (answer == MessageBoxResult.Yes) await asa.CommitAsync(); else await asa.RollbackAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not end transaction", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }

        return true;
    }

    private async Task<bool> CloseSessionAsync(QueryTab tab)
    {
        if (tab.Asa is { } asa)
        {
            if (tab.HasUnsavedGridEdits &&
                MessageBox.Show(this, $"{tab.UnsavedGridEditCount} grid edit(s) have not been applied and will be lost. Close anyway?",
                    "Unsaved grid edits", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return false;
            if (!await ConfirmAsaCloseAsync(asa)) return false;
            tab.DiscardGridEdits();
            tab.Asa = null;
            try { await asa.DisposeAsync(); }
            catch (Exception ex) { ExecutionStatus.Text = "Disconnect warning: " + ex.Message; }
            LogDisconnect(tab);
            UpdateTabHeader(tab);
            return true;
        }

        if (tab.Session is not { } s) return true;
        if (!await _coordinator.OnTabClosingAsync(s.Id, tab.GridEdits)) return false;
        try { await _sessions.CloseSessionAsync(s.Id); }
        catch (Exception ex) { ExecutionStatus.Text = "Disconnect warning: " + ex.Message; }
        LogDisconnect(tab);
        await _credentials.DeleteAsync(s.Profile.Id);
        tab.Session = null;
        UpdateTabHeader(tab);
        return true;
    }

    private async Task CloseTabAsync(QueryTab tab)
    {
        if (tab.Running is not null) return;
        if (!ConfirmScriptSaved(tab)) return;
        if (!await CloseSessionAsync(tab)) return;
        var index = Tabs.Items.IndexOf(tab);
        _suppressPlus = true;
        try
        {
            Tabs.Items.Remove(tab);
            var remaining = Tabs.Items.OfType<QueryTab>().ToList();
            if (remaining.Count == 0) AddTab();
            else Tabs.SelectedItem = remaining[Math.Min(index, remaining.Count - 1)];
        }
        finally
        {
            _suppressPlus = false;
        }
        RefreshStatus();
    }

    private RowLimit SelectedLimit()
    {
        var text = (RowLimitBox.Text ?? "").Trim();
        if (text.Equals("Unlimited", StringComparison.OrdinalIgnoreCase)) return RowLimit.Unlimited;
        return int.TryParse(text, out var n) && n > 0 ? new RowLimit(RowLimitKind.Fixed, n) : RowLimit.Rows1000;
    }

    /// <summary>Normalises the typed row limit; returns false (and resets to the last good value) when it is invalid.</summary>
    private bool ValidateRowLimit()
    {
        var text = (RowLimitBox.Text ?? "").Trim();
        if (text.Equals("Unlimited", StringComparison.OrdinalIgnoreCase)) { RowLimitBox.Text = "Unlimited"; return true; }
        if (int.TryParse(text, out var n) && n > 0) { RowLimitBox.Text = n.ToString(); return true; }
        MessageBox.Show(this, "Row limit must be a positive whole number or 'Unlimited'.", "Invalid row limit", MessageBoxButton.OK, MessageBoxImage.Warning);
        RowLimitBox.Text = _settings.RowLimit;
        return false;
    }

    private async void Execute_Click(object sender, RoutedEventArgs e) => await ExecuteAsync(selectedOnly: false);

    private async void ExecuteSelected_Click(object sender, RoutedEventArgs e) => await ExecuteAsync(selectedOnly: true);

    private async Task ExecuteAsync(bool selectedOnly, bool rerun = false)
    {
        if (Current is not { } tab) return;
        if (!rerun && selectedOnly && tab.Editor.SelectionLength == 0)
        {
            MessageBox.Show(this, "Select the SQL text to run, then press F9.", "Nothing selected");
            return;
        }

        if (tab.Asa is { } asaSession)
        {
            await ExecuteAsaAsync(tab, asaSession, selectedOnly, rerun);
            return;
        }

        if (tab.Session is not { } session)
        {
            MessageBox.Show(this, "Connect this tab first.", "Not connected");
            return;
        }

        if (tab.Completion is { } completion) await completion.WhenIdle;
        if (tab.Running is not null) return;
        if (!ValidateRowLimit()) return;
        _settings.RowLimit = RowLimitBox.Text;
        _settings.Save();
        var (sql, scope) = rerun ? tab.LastRun ?? ("", ExecutionScope.AllText) : tab.GetSql(selectedOnly);
        if (string.IsNullOrWhiteSpace(sql)) return;
        if (!rerun && !ConfirmDiscardGridEdits(tab)) return;
        if (rerun) tab.DiscardGridEdits();
        tab.LastRun = (sql, scope);
        var histEntry = rerun ? null : RecordHistory(tab, sql);

        tab.Running = new CancellationTokenSource();
        CancelButton.IsEnabled = true;
        ExecuteButton.IsEnabled = false;
        ExecutionStatus.Text = "Executing...";
        UpdateConnectButtons(tab);
        try
        {
            var result = await _executor.ExecuteAsync(session, new ExecutionRequest(sql, scope, SelectedLimit()), null, tab.Running.Token);
            RecordHistoryStats(histEntry, result);
            await _coordinator.OnBatchCompletedAsync(session, sql);
            tab.ShowResult(result, GridContextFor(tab, session));
            ExecutionStatus.Text = $"{(result.WasCancelled ? "Cancelled" : "Done")} in {result.Statistics.TotalDuration.TotalMilliseconds:N0} ms";
        }
        catch (Exception ex)
        {
            ExecutionStatus.Text = "Execution failed";
            MessageBox.Show(this, ex.Message, "Execution failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            tab.Running.Dispose();
            tab.Running = null;
            tab.Completion?.MarkStale(sql);
            CancelButton.IsEnabled = false;
            ExecuteButton.IsEnabled = true;
            RefreshStatus();
        }
    }

    private async Task ExecuteAsaAsync(QueryTab tab, AsaSession asa, bool selectedOnly, bool rerun = false)
    {
        if (tab.Completion is { } cc) await cc.WhenIdle;
        if (tab.Running is not null) return;
        if (!ValidateRowLimit()) return;
        _settings.RowLimit = RowLimitBox.Text;
        _settings.Save();
        var (sql, scope) = rerun ? tab.LastRun ?? ("", ExecutionScope.AllText) : tab.GetSql(selectedOnly);
        if (string.IsNullOrWhiteSpace(sql)) return;
        if (!rerun && !ConfirmDiscardGridEdits(tab)) return;
        if (rerun) tab.DiscardGridEdits();
        tab.LastRun = (sql, scope);
        var histEntry = rerun ? null : RecordHistory(tab, sql);

        tab.Running = new CancellationTokenSource();
        CancelButton.IsEnabled = true;
        ExecuteButton.IsEnabled = false;
        ExecutionStatus.Text = "Executing...";
        UpdateConnectButtons(tab);
        try
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var result = await new AsaExecutor().ExecuteAsync(asa, new ExecutionRequest(sql, scope, SelectedLimit()), tab.Running.Token);
            RecordHistoryStats(histEntry, result);
            var queryMs = timer.ElapsedMilliseconds;
            timer.Restart();
            tab.ShowResult(result, null, new AsaGridContext(asa,
                () => { RefreshStatus(); return Task.CompletedTask; },
                () => tab.Running is not null,
                text => ExecutionStatus.Text = text,
                this));
            ExecutionStatus.Text = $"{(result.WasCancelled ? "Cancelled" : "Done")} in {result.Statistics.TotalDuration.TotalMilliseconds:N0} ms (query+fetch {queryMs:N0} ms, grid build {timer.ElapsedMilliseconds:N0} ms)";
        }
        catch (Exception ex)
        {
            ExecutionStatus.Text = "Execution failed";
            MessageBox.Show(this, ex.Message, "Execution failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            tab.Running.Dispose();
            tab.Running = null;
            tab.Completion?.MarkStale(sql);
            CancelButton.IsEnabled = false;
            ExecuteButton.IsEnabled = true;
            RefreshStatus();
        }
    }

    private bool ConfirmDiscardGridEdits(QueryTab tab)
    {
        if (!tab.HasUnsavedGridEdits) return true;
        var ok = MessageBox.Show(this, $"{tab.UnsavedGridEditCount} grid edit(s) have not been applied and will be lost when the results are replaced. Discard them?",
            "Unsaved grid edits", MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;
        if (ok) tab.DiscardGridEdits();
        return ok;
    }

    private async void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (Current is { Asa: { } a }) { a.Cancel(); return; }
        if (Current is { Session: { } s }) await _cancellation.CancelAsync(s.Id);
    }

    private async void Commit_Click(object sender, RoutedEventArgs e) => await EndTransactionAsync(commit: true);
    private async void Rollback_Click(object sender, RoutedEventArgs e) => await EndTransactionAsync(commit: false);

    private async Task EndTransactionAsync(bool commit)
    {
        var rolledBack = false;
        if (Current is { Asa: { } asa })
        {
            try
            {
                if (commit) await asa.CommitAsync(); else await asa.RollbackAsync();
                ExecutionStatus.Text = commit ? "Committed" : "Rolled back";
                rolledBack = !commit;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, commit ? "Commit failed" : "Rollback failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }

            RefreshStatus();
            if (rolledBack) await ExecuteAsync(selectedOnly: false, rerun: true);
            return;
        }

        if (Current is not { Session: { } s }) return;
        var tx = _transactions.Find(s.Id);
        if (tx is null) return;
        try
        {
            if (commit) await tx.CommitAllAsync(); else await tx.RollbackAllAsync();
            ExecutionStatus.Text = commit ? "Committed" : "Rolled back";
            rolledBack = !commit;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, commit ? "Commit failed" : "Rollback failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        RefreshStatus();
        // Reload the data: run the last executed script again now that the changes are gone.
        if (rolledBack) await ExecuteAsync(selectedOnly: false, rerun: true);
    }

    private readonly TabItem _plusTab = new() { Header = "+", ToolTip = "New query tab (Ctrl+T)", Padding = new Thickness(8, 2, 8, 2) };
    private bool _suppressPlus;

    private bool _closing;

    private void RestoreWindowPlacement()
    {
        if (_settings.WindowWidth is > 0 and var w && _settings.WindowHeight is > 0 and var h
            && _settings.WindowLeft is { } l && _settings.WindowTop is { } t)
        {
            var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (screen.IntersectsWith(new Rect(l, t, w, h)))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = l; Top = t; Width = Math.Max(w, MinWidth); Height = Math.Max(h, MinHeight);
            }
        }

        WindowState = _settings.WindowMaximized ? WindowState.Maximized : WindowState.Normal;
    }

    private void SaveWindowPlacement()
    {
        var b = RestoreBounds;
        if (!b.IsEmpty)
        {
            _settings.WindowLeft = b.Left; _settings.WindowTop = b.Top;
            _settings.WindowWidth = b.Width; _settings.WindowHeight = b.Height;
        }

        _settings.WindowMaximized = WindowState == WindowState.Maximized;
        _settings.Save();
    }

    private async void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_closing) return;
        e.Cancel = true;
        await System.Windows.Threading.Dispatcher.Yield(); // Close() must not run inside the Closing event itself
        foreach (var t in Tabs.Items.OfType<QueryTab>().ToList())
            if (!ConfirmScriptSaved(t)) return;
        foreach (var t in Tabs.Items.OfType<QueryTab>().Where(t => t.Asa is not null).ToList())
            if (!await CloseSessionAsync(t)) { Tabs.SelectedItem = t; return; }
        foreach (var t in Tabs.Items.OfType<QueryTab>().Where(t => t.HasUnsavedGridEdits).ToList())
        {
            Tabs.SelectedItem = t;
            if (!ConfirmDiscardGridEdits(t)) return;
        }
        if (!await _coordinator.OnApplicationExitingAsync()) return;
        _closing = true;
        SaveWindowPlacement();
        foreach (var s in _sessions.Sessions.ToArray()) await _sessions.CloseSessionAsync(s.Id);
        Close();
    }
}
