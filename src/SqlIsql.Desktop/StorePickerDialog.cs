using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SqlIsql.Desktop;

/// <summary>Lists the active database servers from the Command Centre export so a store can be picked by PID.</summary>
public sealed class StorePickerDialog : Window
{
    private readonly string _file;
    private readonly TextBox _search = new();
    private readonly DataGrid _grid;
    private readonly TextBlock _status = new() { Foreground = System.Windows.Media.Brushes.DimGray, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
    private List<StoreServer> _all = [];

    public StoreServer? Selected { get; private set; }

    public StorePickerDialog(string file)
    {
        _file = file;
        Title = "Connect by Store PID";
        Width = 760;
        Height = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _grid = new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single,
            SelectionUnit = DataGridSelectionUnit.FullRow, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal
        };
        _grid.Resources[System.Windows.SystemColors.InactiveSelectionHighlightBrushKey] = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x99, 0xC9, 0xEF));
        _grid.Resources[System.Windows.SystemColors.InactiveSelectionHighlightTextBrushKey] = System.Windows.Media.Brushes.Black;
        void Col(string header, string path, double width) =>
            _grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new System.Windows.Data.Binding(path), Width = width });
        Col("PID", nameof(StoreServer.Pid), 60);
        Col("Store", nameof(StoreServer.StoreName), 260);
        Col("Server", nameof(StoreServer.MachineName), 90);
        Col("Province", nameof(StoreServer.Province), 70);
        Col("IP address", nameof(StoreServer.IpAddress), 110);
        Col("Database", nameof(StoreServer.DbTypeText), 80);
        var factory = new FrameworkElementFactory(typeof(Button));
        factory.SetValue(ContentControl.ContentProperty, "...");
        factory.SetValue(ToolTipService.ToolTipProperty, "Show all machines of this PID");
        factory.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 0, 2, 0));
        factory.SetValue(Control.PaddingProperty, new Thickness(6, 0, 6, 0));
        factory.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((s, _) =>
        {
            if (((FrameworkElement)s).DataContext is StoreServer row)
                new StoreMachinesWindow(_file, row.Pid, row.StoreName) { Owner = this }.ShowDialog();
        }));
        _grid.Columns.Add(new DataGridTemplateColumn { Header = "", Width = 36, CellTemplate = new DataTemplate { VisualTree = factory } });

        var ok = new Button { Content = "Select", IsDefault = true, Width = 80, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Width = 80 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0), Children = { ok, cancel } };

        var top = new StackPanel();
        top.Children.Add(new TextBlock { Text = "Source: " + Path.GetFileName(file), Foreground = System.Windows.Media.Brushes.DimGray, Margin = new Thickness(0, 0, 0, 8) });
        top.Children.Add(new TextBlock { Text = "Search PID, store, server or IP", Margin = new Thickness(0, 0, 0, 2) });
        top.Children.Add(_search);
        var bottom = new StackPanel();
        bottom.Children.Add(_status);
        bottom.Children.Add(buttons);

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(bottom);
        _grid.Margin = new Thickness(0, 8, 0, 0);
        root.Children.Add(_grid);
        Content = root;

        _search.TextChanged += (_, _) => ApplyFilter();
        _grid.MouseDoubleClick += (_, e) => { if (e.OriginalSource is DependencyObject d && FindRow(d) is not null && !IsInButton(d)) Accept(); };
        ok.Click += (_, _) => Accept();

        Loaded += (_, _) => { LoadFile(); _search.Focus(); };
    }

    private static bool IsInButton(DependencyObject? d)
    {
        for (; d is not null; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
            if (d is Button) return true;
        return false;
    }

    private static DataGridRow? FindRow(DependencyObject? d)
    {
        for (; d is not null; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
            if (d is DataGridRow r) return r;
        return null;
    }

    private void LoadFile()
    {
        var path = _file;
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            _all = StoreDirectory.LoadActiveServers(path);
            ApplyFilter();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            _all = [];
            _grid.ItemsSource = null;
            _status.Text = "Could not read the file: " + ex.Message;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
    }

    private void ApplyFilter()
    {
        var terms = _search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shown = _all.Where(s => terms.All(t =>
            s.Pid.Contains(t, StringComparison.OrdinalIgnoreCase) || s.StoreName.Contains(t, StringComparison.OrdinalIgnoreCase)
            || s.MachineName.Contains(t, StringComparison.OrdinalIgnoreCase) || s.IpAddress.Contains(t, StringComparison.OrdinalIgnoreCase))).ToList();
        _grid.ItemsSource = shown;
        if (shown.Count > 0) _grid.SelectedIndex = 0;
        _status.Text = $"{shown.Count} of {_all.Count} active database servers.";
    }

    private void Accept()
    {
        if (_grid.SelectedItem is not StoreServer s) return;
        if (s.IpAddress.Length == 0)
        {
            MessageBox.Show(this, $"PID {s.Pid} has no IP address in the export.", Title);
            return;
        }

        Selected = s;
        DialogResult = true;
    }
}
