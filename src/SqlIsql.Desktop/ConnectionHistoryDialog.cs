using System.Windows;
using System.Windows.Controls;

namespace SqlIsql.Desktop;

/// <summary>Shows the connection history, newest first.</summary>
public sealed class ConnectionHistoryDialog : Window
{
    private readonly ConnectionLog _log;
    private readonly Func<ISet<Guid>> _active;
    private readonly DataGrid _grid = new()
    {
        AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, SelectionUnit = DataGridSelectionUnit.CellOrRowHeader,
        SelectionMode = DataGridSelectionMode.Extended, ClipboardCopyMode = DataGridClipboardCopyMode.IncludeHeader
    };
    private readonly TextBlock _status = new() { Foreground = System.Windows.Media.Brushes.DimGray, Margin = new Thickness(0, 6, 0, 0) };

    public sealed record Row(string Connected, string Disconnected, string Duration, string OsUser, string DbLogin, string Pid, string Store, string Type, string Server, string Database);

    public ConnectionHistoryDialog(ConnectionLog log, Func<ISet<Guid>> active)
    {
        _log = log;
        _active = active;
        Title = "Connection History";
        Width = 1000;
        Height = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        void Col(string header, string path, double width) =>
            _grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new System.Windows.Data.Binding(path), Width = width });
        Col("Connected", nameof(Row.Connected), 140);
        Col("Disconnected", nameof(Row.Disconnected), 140);
        Col("Duration", nameof(Row.Duration), 70);
        Col("OS user", nameof(Row.OsUser), 140);
        Col("DB login", nameof(Row.DbLogin), 130);
        Col("PID", nameof(Row.Pid), 50);
        Col("Store", nameof(Row.Store), 150);
        Col("Type", nameof(Row.Type), 90);
        Col("Server", nameof(Row.Server), 110);
        Col("Database", nameof(Row.Database), 90);

        var refresh = new Button { Content = "Refresh", Width = 80, Margin = new Thickness(0, 0, 8, 0) };
        var close = new Button { Content = "Close", IsCancel = true, IsDefault = true, Width = 80 };
        refresh.Click += (_, _) => Reload();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0), Children = { refresh, close } };
        var bottom = new StackPanel { Children = { _status, buttons } };
        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);
        root.Children.Add(_grid);
        Content = root;
        Loaded += (_, _) => Reload();
    }

    private void Reload()
    {
        var active = _active();
        string Time(DateTimeOffset t) => t.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        var entries = _log.Read();
        _grid.ItemsSource = entries.Select(e => new Row(
            Time(e.ConnectedAt),
            e.DisconnectedAt is { } d ? Time(d) : active.Contains(e.Id) ? "(connected)" : "(not recorded)",
            e.Duration is { } t ? $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}" : "",
            e.OsUser, e.DbLogin, e.Pid ?? "", e.StoreName ?? "", e.DbType, e.Server, e.Database ?? "")).ToList();
        _status.Text = $"{entries.Count} connection(s). \"(not recorded)\" means the app ended before the disconnect was logged.";
    }
}
