using System.Windows;
using System.Windows.Controls;
using SqlIsql.Connections;
using SqlIsql.SqlAnywhere;

namespace SqlIsql.Desktop;

/// <summary>Collects connection details, pre-filled from the last successful-or-attempted connection saved in <see cref="UserSettings"/>.</summary>
public sealed class ConnectDialog : Window
{
    private readonly TextBox _server = new();
    private readonly TextBox _database = new();
    private readonly ComboBox _auth = new() { ItemsSource = new[] { "Windows Authentication", "SQL Server Authentication" }, SelectedIndex = 0 };
    private readonly ComboBox _user = new() { IsEditable = true };
    private readonly PasswordBox _password = new();
    private readonly CheckBox _trust = new() { Content = "Trust server certificate", IsChecked = true };
    private readonly CheckBox _encrypt = new() { Content = "Encrypt connection", IsChecked = false };

    public ConnectionProfile? Profile { get; private set; }
    public string? Password => _password.Password;

    private readonly CheckBox _remember = new() { Content = "Remember password (encrypted for this Windows user)", Margin = new Thickness(0, 6, 0, 0) };
    private readonly UserSettings _settings;

    private readonly ComboBox _dbType = new() { ItemsSource = new[] { "SQL Server", "SQL Anywhere / Sybase ASA (ODBC)" } };
    private readonly ComboBox _asaDsn = new() { IsEditable = true, ItemsSource = AsaDsnCatalog.ListNames() };
    private readonly TextBox _asaDsnFile = new() { IsEnabled = false };
    private readonly RadioButton _asaUseName = new() { Content = "ODBC Data Source name", IsChecked = true, GroupName = "dsn" };
    private readonly RadioButton _asaUseFile = new() { Content = "ODBC Data Source file", GroupName = "dsn" };
    private readonly RadioButton _asaUseHost = new() { Content = "Server host (direct, no data source)", GroupName = "dsn" };
    private readonly TextBox _asaHost = new();
    private readonly TextBox _asaServerName = new();
    private readonly TextBox _asaDbName = new();
    private readonly TextBox _asaExtra = new();
    private readonly TextBox _asaInit = new() { TextWrapping = TextWrapping.Wrap, AcceptsReturn = false, MaxHeight = 60, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Button _asaBrowse = new() { Content = "Browse...", IsEnabled = false, Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(6, 0, 0, 0) };
    private readonly ComboBox _asaUser = new() { IsEditable = true };
    private readonly PasswordBox _asaPassword = new();
    private readonly CheckBox _asaRemember = new() { Content = "Remember password (encrypted for this Windows user)", Margin = new Thickness(0, 6, 0, 0) };
    private StackPanel _asaPanelRef = new();

    public AsaConnectionInfo? AsaInfo { get; private set; }

    private bool IsAsa => _dbType.SelectedIndex == 1;

    /// <summary>Lists the remembered users in the combo box and fills in (or clears) the password when one is picked or typed.</summary>
    private void WireLogins(ComboBox user, PasswordBox password, CheckBox remember, string kind)
    {
        user.ItemsSource = _settings.LoginUsers(kind);
        void Fill(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            if (_settings.GetLoginPassword(kind, name.Trim()) is { } saved)
            {
                password.Password = saved;
                remember.IsChecked = true;
            }
            else
            {
                password.Password = "";
                remember.IsChecked = false;
            }
        }

        user.SelectionChanged += (_, _) => { if (user.SelectedItem is string s) Fill(s); };
        user.LostKeyboardFocus += (_, _) => Fill(user.Text);
    }

    private StackPanel BuildAsaPanel(UserSettings s)
    {
        var p = _asaPanelRef;
        void Add(string label, UIElement control)
        {
            p.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 6, 0, 2) });
            p.Children.Add(control);
        }

        Add("Authentication", new ComboBox { ItemsSource = new[] { "Database" }, SelectedIndex = 0 });
        Add("User ID", _asaUser);
        Add("Password", _asaPassword);
        p.Children.Add(_asaRemember);
        p.Children.Add(new TextBlock { Text = "Action: Connect with an ODBC Data Source", Margin = new Thickness(0, 10, 0, 4), FontWeight = FontWeights.SemiBold });
        p.Children.Add(_asaUseName);
        p.Children.Add(_asaDsn);
        p.Children.Add(new Border { Height = 6 });
        p.Children.Add(_asaUseFile);
        var fileRow = new DockPanel();
        DockPanel.SetDock(_asaBrowse, Dock.Right);
        fileRow.Children.Add(_asaBrowse);
        fileRow.Children.Add(_asaDsnFile);
        p.Children.Add(fileRow);
        p.Children.Add(new Border { Height = 6 });
        p.Children.Add(_asaUseHost);
        p.Children.Add(new TextBlock { Text = "Host / IP address", Margin = new Thickness(0, 4, 0, 2) });
        p.Children.Add(_asaHost);
        p.Children.Add(new TextBlock { Text = "Server name (optional)", Margin = new Thickness(0, 4, 0, 2) });
        p.Children.Add(_asaServerName);
        p.Children.Add(new TextBlock { Text = "Database name (optional)", Margin = new Thickness(0, 4, 0, 2) });
        p.Children.Add(_asaDbName);
        p.Children.Add(new TextBlock { Text = "Extra connection parameters (optional, e.g. AUTH=...;APP=...)", Margin = new Thickness(0, 10, 0, 2) });
        p.Children.Add(_asaExtra);
        p.Children.Add(new TextBlock { Text = "Init SQL run after connect (optional, e.g. SET TEMPORARY OPTION CONNECTION_AUTHENTICATION='...')", Margin = new Thickness(0, 10, 0, 2) });
        p.Children.Add(_asaInit);
        p.Children.Add(new TextBlock
        {
            Text = "Uses the 64-bit ODBC data sources on this PC (SQL Anywhere / Sybase ASA driver). Nothing is committed until you click Commit.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Foreground = System.Windows.Media.Brushes.DimGray
        });

        _asaUseName.Checked += (_, _) => SyncAsaSource();
        _asaUseFile.Checked += (_, _) => SyncAsaSource();
        _asaUseHost.Checked += (_, _) => SyncAsaSource();
        _asaBrowse.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "ODBC data source files (*.dsn)|*.dsn|All files|*.*" };
            if (dlg.ShowDialog(this) == true) _asaDsnFile.Text = dlg.FileName;
        };

        _asaDsn.Text = s.AsaDsnName ?? "";
        _asaDsnFile.Text = s.AsaDsnFile ?? "";
        _asaUseFile.IsChecked = s.AsaUseFile && !s.AsaUseHost;
        _asaUseHost.IsChecked = s.AsaUseHost;
        _asaUseName.IsChecked = !s.AsaUseFile && !s.AsaUseHost;
        _asaHost.Text = s.AsaHost ?? "";
        _asaServerName.Text = s.AsaServerName ?? "";
        _asaDbName.Text = s.AsaDatabaseName ?? "";
        _asaExtra.Text = s.AsaExtraParams ?? "";
        _asaInit.Text = s.AsaInitSql ?? "";
        _asaUser.Text = s.AsaUserId ?? "";
        _asaRemember.IsChecked = s.AsaRememberPassword;
        if (s.GetAsaPassword() is { } saved) _asaPassword.Password = saved;
        WireLogins(_asaUser, _asaPassword, _asaRemember, "Asa");
        SyncAsaSource();
        return p;
    }

    private void SyncAsaSource()
    {
        var file = _asaUseFile.IsChecked == true;
        var host = _asaUseHost.IsChecked == true;
        _asaDsn.IsEnabled = !file && !host;
        _asaDsnFile.IsEnabled = file;
        _asaBrowse.IsEnabled = file;
        _asaHost.IsEnabled = host;
        _asaServerName.IsEnabled = host;
        _asaDbName.IsEnabled = host;
    }

    private void ShowPanels(StackPanel sqlPanel)
    {
        sqlPanel.Visibility = IsAsa ? Visibility.Collapsed : Visibility.Visible;
        _asaPanelRef.Visibility = IsAsa ? Visibility.Visible : Visibility.Collapsed;
        Title = IsAsa ? "Connect to a SQL Anywhere Database" : "Connect";
    }

    private bool AcceptAsa()
    {
        var useHost = _asaUseHost.IsChecked == true;
        var useFile = _asaUseFile.IsChecked == true;
        var dsn = _asaDsn.Text.Trim();
        var file = _asaDsnFile.Text.Trim();
        var host = _asaHost.Text.Trim();
        if (useHost)
        {
            if (host.Length == 0) { MessageBox.Show(this, "Enter the server host name or IP address.", Title); return false; }
            var driver = AsaDsnCatalog.FindDriver();
            if (driver is null) { MessageBox.Show(this, "No 64-bit SQL Anywhere ODBC driver is installed on this PC, so a direct host connection is not possible. Use an ODBC data source instead.", Title); return false; }
            AsaInfo = new AsaConnectionInfo(null, null, _asaUser.Text.Trim(), _asaPassword.Password)
            {
                Host = host, ServerName = _asaServerName.Text.Trim(), DatabaseName = _asaDbName.Text.Trim(), DriverName = driver
            };
            _settings.AsaUseHost = true;
            _settings.AsaHost = host;
            _settings.AsaServerName = _asaServerName.Text.Trim();
            _settings.AsaDatabaseName = _asaDbName.Text.Trim();
        }
        else
        {
            if (!useFile && dsn.Length == 0) { MessageBox.Show(this, "Choose or enter an ODBC data source name.", Title); return false; }
            if (useFile && file.Length == 0) { MessageBox.Show(this, "Choose an ODBC data source file.", Title); return false; }
            AsaInfo = new AsaConnectionInfo(useFile ? null : dsn, useFile ? file : null, _asaUser.Text.Trim(), _asaPassword.Password);
            _settings.AsaUseHost = false;
        }

        AsaInfo = AsaInfo! with { ExtraParams = _asaExtra.Text.Trim(), InitSql = _asaInit.Text.Trim() };
        _settings.AsaExtraParams = _asaExtra.Text.Trim();
        _settings.AsaInitSql = _asaInit.Text.Trim();

        _settings.DatabaseType = "Asa";
        _settings.AsaUseFile = useFile;
        _settings.AsaDsnName = dsn.Length > 0 ? dsn : _settings.AsaDsnName;
        _settings.AsaDsnFile = file.Length > 0 ? file : _settings.AsaDsnFile;
        _settings.AsaUserId = _asaUser.Text.Trim();
        _settings.AsaRememberPassword = _asaRemember.IsChecked == true;
        _settings.SetAsaPassword(_asaPassword.Password);
        _settings.SetLogin("Asa", _asaUser.Text.Trim(), _asaPassword.Password, _asaRemember.IsChecked == true);
        _settings.Save();
        DialogResult = true;
        return true;
    }

    public ConnectDialog(UserSettings settings, bool startWithStorePicker = false)
    {
        _settings = settings;
        Title = "Connect";
        Width = 380;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;

        var panel = new StackPanel { Margin = new Thickness(12) };
        var storeFile = StoreDirectory.FindExport();
        var storeButton = new Button { Content = "Connect by Store PID...", Padding = new Thickness(10, 3, 10, 3), HorizontalAlignment = HorizontalAlignment.Stretch };
        var storeRow = new StackPanel { Margin = new Thickness(0, 0, 0, 10), Children = { storeButton }, Visibility = storeFile is null ? Visibility.Collapsed : Visibility.Visible };
        storeButton.Click += (_, _) => PickStore(storeFile!);
        var sqlPanel = new StackPanel();
        void Add(string label, UIElement control)
        {
            sqlPanel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 6, 0, 2) });
            sqlPanel.Children.Add(control);
        }

        panel.Children.Add(storeRow);
        panel.Children.Add(new TextBlock { Text = "Database type", Margin = new Thickness(0, 0, 0, 2) });
        panel.Children.Add(_dbType);
        panel.Children.Add(sqlPanel);
        panel.Children.Add(BuildAsaPanel(settings));
        _dbType.SelectionChanged += (_, _) => ShowPanels(sqlPanel);
        _dbType.SelectedIndex = settings.DatabaseType == "Asa" ? 1 : 0;

        Add("Server (host\\instance)", _server);
        Add("Database (optional; default Nexxsys, else master)", _database);
        Add("Authentication", _auth);
        Add("User name", _user);
        Add("Password", _password);
        sqlPanel.Children.Add(_trust);
        sqlPanel.Children.Add(_encrypt);
        sqlPanel.Children.Add(_remember);
        _auth.SelectionChanged += (_, _) =>
        {
            var sql = _auth.SelectedIndex == 1;
            _user.IsEnabled = sql;
            _password.IsEnabled = sql;
            _remember.IsEnabled = sql;
        };

        _server.Text = settings.Server ?? "";
        _database.Text = settings.Database ?? "";
        _auth.SelectedIndex = settings.SqlAuthentication ? 1 : 0;
        _user.Text = settings.UserName ?? "";
        _trust.IsChecked = settings.TrustServerCertificate;
        _encrypt.IsChecked = settings.Encrypt;
        _remember.IsChecked = settings.RememberPassword;
        if (settings.GetPassword() is { } saved) _password.Password = saved;
        WireLogins(_user, _password, _remember, "Sql");
        var isSql = _auth.SelectedIndex == 1;
        _user.IsEnabled = isSql;
        _password.IsEnabled = isSql;
        _remember.IsEnabled = isSql;

        var ok = new Button { Content = "Connect", IsDefault = true, Width = 80, Margin = new Thickness(0, 12, 8, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Width = 80, Margin = new Thickness(0, 12, 0, 0) };
        ok.Click += (_, _) => Accept();
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } });
        Content = panel;

        // With a PID spreadsheet present, open the store picker straight away; cancelling it closes the dialog.
        if (startWithStorePicker && storeFile is not null)
            ContentRendered += (_, _) =>
            {
                PickStore(storeFile);
                if (_store is null) DialogResult = false;
            };
    }

    private StoreServer? _store;

    /// <summary>The picked store PID, only while the host / server fields still hold that store's IP address.</summary>
    public const string DefaultSqlPort = "57343";

    public string? StorePid => _store is { } s && (IsAsa ? _asaUseHost.IsChecked == true && _asaHost.Text.Trim() == s.IpAddress : _server.Text.Trim() == $"{s.IpAddress},{DefaultSqlPort}") ? s.Pid : null;
    public string? StoreName => StorePid is null ? null : _store!.StoreName;

    /// <summary>Fills the dialog from a store server; the database type decides which panel is used, credentials are never taken from the file.</summary>
    private void PickStore(string file)
    {
        var picker = new StorePickerDialog(file) { Owner = this };
        if (picker.ShowDialog() != true || picker.Selected is not { } s) return;
        _store = s;

        Title = $"Connect - PID {s.Pid} {s.StoreName} ({s.MachineName})";
        if (s.DbType == StoreDbType.Sybase)
        {
            _dbType.SelectedIndex = 1;
            _asaUseHost.IsChecked = true;
            _asaHost.Text = s.IpAddress;
            _asaServerName.Text = "";
            _asaDbName.Text = "";
            SyncAsaSource();
            _asaUser.Focus();
        }
        else
        {
            _dbType.SelectedIndex = 0;
            _server.Text = $"{s.IpAddress},{DefaultSqlPort}";
            _database.Text = "";
            _user.Focus();
        }

        if (s.DbType == StoreDbType.Unknown)
            MessageBox.Show(this, $"The export does not say whether PID {s.Pid} uses Sybase or MSSQL. SQL Server is selected; change the database type if that is wrong.", "Connect by Store PID");
    }

    private void Accept()
    {
        if (IsAsa) { AcceptAsa(); return; }
        _settings.DatabaseType = "SqlServer";
        if (string.IsNullOrWhiteSpace(_server.Text))
        {
            MessageBox.Show(this, "Enter a server name.", Title);
            return;
        }

        var sql = _auth.SelectedIndex == 1;
        if (sql && string.IsNullOrWhiteSpace(_user.Text))
        {
            MessageBox.Show(this, "Enter a user name.", Title);
            return;
        }

        Profile = new ConnectionProfile
        {
            Id = ProfileId.New(),
            Name = _server.Text.Trim(),
            Server = _server.Text.Trim(),
            Database = string.IsNullOrWhiteSpace(_database.Text) ? null : _database.Text.Trim(),
            Authentication = sql ? AuthenticationMode.SqlServer : AuthenticationMode.WindowsIntegrated,
            UserName = sql ? _user.Text.Trim() : null,
            TrustServerCertificate = _trust.IsChecked == true,
            Encrypt = _encrypt.IsChecked == true
        };
        _settings.Server = Profile.Server;
        _settings.Database = Profile.Database;
        _settings.SqlAuthentication = sql;
        _settings.UserName = sql ? Profile.UserName : _settings.UserName;
        _settings.TrustServerCertificate = Profile.TrustServerCertificate;
        _settings.Encrypt = Profile.Encrypt;
        _settings.RememberPassword = sql && _remember.IsChecked == true;
        _settings.SetPassword(_password.Password);
        if (sql) _settings.SetLogin("Sql", Profile.UserName!, _password.Password, _remember.IsChecked == true);
        _settings.Save();
        DialogResult = true;
    }
}
