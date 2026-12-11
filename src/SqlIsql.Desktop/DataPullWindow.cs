using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace SqlIsql.Desktop;

/// <summary>Hidden tool: runs one script on a list of stores (one at a time) and saves each result as a CSV file.</summary>
public sealed class DataPullWindow : Window
{
    private readonly UserSettings _settings;
    private readonly TextBox _pids = new() { AcceptsReturn = true, Height = 56, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _sql = new()
    {
        AcceptsReturn = true, AcceptsTab = true, Height = 150, FontFamily = new System.Windows.Media.FontFamily("Consolas"),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private readonly TextBox _folder = new();
    private readonly TextBox _description = new();
    private readonly ComboBox _sqlAuth = new() { ItemsSource = new[] { "Windows Authentication", "SQL Server Authentication" }, SelectedIndex = 1 };
    private readonly TextBox _sqlUser = new();
    private readonly PasswordBox _sqlPassword = new();
    private readonly TextBox _asaUser = new();
    private readonly PasswordBox _asaPassword = new();
    private readonly TextBox _log = new()
    {
        IsReadOnly = true, Height = 130, FontFamily = new System.Windows.Media.FontFamily("Consolas"),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.NoWrap, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private readonly Button _start = new() { Content = "_Start", IsDefault = true, Width = 90, Padding = new Thickness(0, 4, 0, 4), Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _stop = new() { Content = "S_top", Width = 90, Padding = new Thickness(0, 4, 0, 4), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
    private readonly Button _close = new() { Content = "Close", IsCancel = true, Width = 90, Padding = new Thickness(0, 4, 0, 4) };
    private CancellationTokenSource? _cts;

    public DataPullWindow(UserSettings settings)
    {
        _settings = settings;
        Title = "Data pull";
        Width = 760;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _sqlAuth.SelectedIndex = settings.SqlAuthentication ? 1 : 0;
        _sqlUser.Text = settings.UserName ?? "";
        _sqlPassword.Password = settings.GetPassword() ?? "";
        _asaUser.Text = settings.AsaUserId ?? "";
        _asaPassword.Password = settings.GetAsaPassword() ?? "";
        _sqlAuth.SelectionChanged += (_, _) => _sqlUser.IsEnabled = _sqlPassword.IsEnabled = _sqlAuth.SelectedIndex == 1;
        _sqlUser.IsEnabled = _sqlPassword.IsEnabled = _sqlAuth.SelectedIndex == 1;

        var root = new StackPanel { Margin = new Thickness(12) };
        void Label(string text) => root.Children.Add(new TextBlock { Text = text, Margin = new Thickness(0, 8, 0, 2) });

        Label("Store PIDs (separated by spaces, commas or new lines; padded to 4 digits)");
        _pids.LostFocus += (_, _) => _pids.Text = string.Join(", ", DataPullRunner.ParsePids(_pids.Text));
        root.Children.Add(_pids);

        Label("Script (run as a whole on each store; every result set is saved)");
        root.Children.Add(_sql);
        var load = new Button { Content = "Load .sql file...", Padding = new Thickness(10, 2, 10, 2), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        load.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "SQL scripts (*.sql)|*.sql|Text files (*.txt)|*.txt|All files|*.*" };
            if (dlg.ShowDialog(this) == true) _sql.Text = File.ReadAllText(dlg.FileName);
        };
        root.Children.Add(load);

        Label("Result folder");
        var browse = new Button { Content = "Browse...", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(6, 0, 0, 0) };
        browse.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Folder for the result files" };
            if (dlg.ShowDialog(this) == true) _folder.Text = dlg.FolderName;
        };
        var folderRow = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        folderRow.Children.Add(browse);
        folderRow.Children.Add(_folder);
        root.Children.Add(folderRow);

        Label("Result file name description (files are named PID<store PID>_<description>.csv)");
        root.Children.Add(_description);

        var creds = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        creds.ColumnDefinitions.Add(new ColumnDefinition());
        creds.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        creds.ColumnDefinitions.Add(new ColumnDefinition());
        var sqlBox = new GroupBox { Header = "MSSQL stores", Content = new StackPanel { Margin = new Thickness(6), Children = { _sqlAuth, new TextBlock { Text = "User name", Margin = new Thickness(0, 4, 0, 2) }, _sqlUser, new TextBlock { Text = "Password", Margin = new Thickness(0, 4, 0, 2) }, _sqlPassword } } };
        var asaBox = new GroupBox { Header = "Sybase stores", Content = new StackPanel { Margin = new Thickness(6), Children = { new TextBlock { Text = "User ID" }, _asaUser, new TextBlock { Text = "Password", Margin = new Thickness(0, 4, 0, 2) }, _asaPassword } } };
        Grid.SetColumn(asaBox, 2);
        creds.Children.Add(sqlBox);
        creds.Children.Add(asaBox);
        root.Children.Add(creds);

        Label("Progress");
        root.Children.Add(_log);
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0),
            Children = { _start, _stop, _close }
        });
        Content = root;

        _start.Click += async (_, _) => await RunAsync();
        _stop.Click += (_, _) => _cts?.Cancel();
        Closing += (_, e) =>
        {
            if (_cts is null) return;
            e.Cancel = true;
            MessageBox.Show(this, "A data pull is running. Click Stop first.", Title);
        };
    }

    private void Log(string text)
    {
        _log.AppendText(text + Environment.NewLine);
        _log.ScrollToEnd();
    }

    private async Task RunAsync()
    {
        var pids = DataPullRunner.ParsePids(_pids.Text);
        var sql = _sql.Text;
        var folder = _folder.Text.Trim();
        if (pids.Count == 0) { MessageBox.Show(this, "Enter at least one store PID.", Title); return; }
        if (string.IsNullOrWhiteSpace(sql)) { MessageBox.Show(this, "Enter the script to run.", Title); return; }
        if (folder.Length == 0) { MessageBox.Show(this, "Choose the folder for the result files.", Title); return; }
        if (string.IsNullOrWhiteSpace(_description.Text)) { MessageBox.Show(this, "Enter the result file name description.", Title); return; }
        var file = StoreDirectory.FindExport();
        if (file is null) { MessageBox.Show(this, "The store export (Store Exports*.xlsx) was not found next to the application.", Title); return; }

        List<StoreServer> servers;
        try
        {
            Directory.CreateDirectory(folder);
            servers = StoreDirectory.LoadActiveServers(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException or ArgumentException or NotSupportedException)
        {
            MessageBox.Show(this, ex.Message, Title);
            return;
        }

        var credentials = new DataPullCredentials(_sqlAuth.SelectedIndex == 0, _sqlUser.Text.Trim(), _sqlPassword.Password, _asaUser.Text.Trim(), _asaPassword.Password, _settings.Encrypt);
        var runner = new DataPullRunner();
        _cts = new CancellationTokenSource();
        _start.IsEnabled = false;
        _stop.IsEnabled = true;
        _log.Clear();
        var done = 0;
        var failed = 0;
        var n = 0;
        foreach (var pid in pids)
        {
            if (_cts.IsCancellationRequested) { Log("Stopped."); break; }
            n++;
            var store = servers.FirstOrDefault(s => s.Pid.Equals(pid, StringComparison.OrdinalIgnoreCase));
            Log($"[{n}/{pids.Count}] PID {pid}{(store is null ? "" : " " + store.StoreName)} ({store?.DbTypeText}) ...");
            var r = await runner.RunStoreAsync(store, pid, sql, folder, _description.Text, credentials, _cts.Token);
            Log($"    {r.Outcome}: {r.Message}");
            if (r.Outcome == DataPullOutcome.Done) done++; else failed++;
        }

        Log($"Finished: {done} done, {failed} not done of {pids.Count}.");
        _cts.Dispose();
        _cts = null;
        _start.IsEnabled = true;
        _stop.IsEnabled = false;
    }
}
