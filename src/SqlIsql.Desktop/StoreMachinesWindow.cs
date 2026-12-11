using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SqlIsql.Desktop;

/// <summary>Shows every machine (server and workstations) of one store PID, with an easy way to copy IP addresses.</summary>
public sealed class StoreMachinesWindow : Window
{
    private readonly DataGrid _grid;

    public StoreMachinesWindow(string file, string pid, string storeName)
    {
        Title = $"PID {pid} - {storeName}";
        Width = 1050;
        Height = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _grid = new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Extended,
            SelectionUnit = DataGridSelectionUnit.FullRow, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, ClipboardCopyMode = DataGridClipboardCopyMode.IncludeHeader
        };
        _grid.Resources[System.Windows.SystemColors.InactiveSelectionHighlightBrushKey] = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x99, 0xC9, 0xEF));
        _grid.Resources[System.Windows.SystemColors.InactiveSelectionHighlightTextBrushKey] = System.Windows.Media.Brushes.Black;
        void Col(string header, string path, double width) =>
            _grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new System.Windows.Data.Binding(path), Width = width });
        Col("Machine", nameof(StoreMachine.MachineName), 90);
        Col("IP address", nameof(StoreMachine.IpAddress), 130);
        Col("Memory", nameof(StoreMachine.Memory), 70);
        Col("Free space", nameof(StoreMachine.FreeSpace), 80);
        Col("Hardware", nameof(StoreMachine.Hardware), 200);
        Col("Serial #", nameof(StoreMachine.Serial), 100);
        Col("Operating system", nameof(StoreMachine.Os), 240);
        Col("Rx version", nameof(StoreMachine.RxVersion), 90);

        var status = new TextBlock { Foreground = System.Windows.Media.Brushes.DimGray, VerticalAlignment = VerticalAlignment.Center };
        var copyIp = new Button { Content = "Copy IP", Width = 90, Margin = new Thickness(0, 0, 8, 0) };
        var drives = new ComboBox { Width = 56, Margin = new Thickness(0, 0, 4, 0), ToolTip = "Free local drive letter" };
        var map = new Button { Content = new TextBlock { Text = "Map C_Drive" }, Width = 100, Margin = new Thickness(0, 0, 16, 0), ToolTip = "Map the selected machine's C_Drive share to the chosen drive letter" };
        void LoadLetters()
        {
            var free = NetworkDrive.FreeLetters();
            drives.ItemsSource = free;
            drives.SelectedItem = free.Contains("V:") ? "V:" : free.FirstOrDefault();
        }

        LoadLetters();
        var close = new Button { Content = "Close", IsCancel = true, Width = 80 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0), Children = { drives, map, copyIp, close } };
        map.Click += (_, _) =>
        {
            if (_grid.SelectedItem is not StoreMachine m || m.IpAddress.Length == 0) { status.Text = "Select a machine with an IP address."; return; }
            if (drives.SelectedItem is not string letter) { status.Text = "No free drive letter is available."; return; }
            var host = StoreDirectory.FirstIp(m.IpAddress.Replace(", ", ","));
            var name = m.MachineName.StartsWith("P" + m.Pid, StringComparison.OrdinalIgnoreCase) ? m.MachineName : $"P{m.Pid}-{m.MachineName}";
            var label = $"{name} ({host})";
            NetworkDrive.SetLabel(host, label);
            Mouse.OverrideCursor = Cursors.Wait;
            string? error;
            try { error = NetworkDrive.Map(letter, host); }
            finally { Mouse.OverrideCursor = null; }
            if (error is null)
            {
                // Explorer creates its own entry for a new mapping, so set the label again and ask it to refresh.
                NetworkDrive.SetLabel(host, label);
                NetworkDrive.RenameViaShell(letter, label);
                NetworkDrive.RefreshExplorer(letter);
                status.Text = $"{letter} is now mapped to {NetworkDrive.SharePath(host)} as {label}.";
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(letter + "\\") { UseShellExecute = true }); }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            }
            else status.Text = $"Could not map {NetworkDrive.SharePath(host)}: {error}";
            LoadLetters();
        };
        var bottom = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        bottom.Children.Add(buttons);
        bottom.Children.Add(status);

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);
        root.Children.Add(_grid);
        Content = root;

        var menu = new ContextMenu();
        var copyItem = new MenuItem { Header = "Copy IP address" };
        copyItem.Click += (_, _) => CopyIp(status);
        menu.Items.Add(copyItem);
        _grid.ContextMenu = menu;
        copyIp.Click += (_, _) => CopyIp(status);
        _grid.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) { CopyIp(status); e.Handled = true; }
        };

        Loaded += (_, _) =>
        {
            try
            {
                var machines = StoreDirectory.LoadMachines(file, pid);
                _grid.ItemsSource = machines;
                if (machines.Count > 0) _grid.SelectedIndex = 0;
                status.Text = $"{machines.Count} machines. Ctrl+C or Copy IP copies the selected IP address(es).";
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Xml.XmlException)
            {
                status.Text = "Could not read the file: " + ex.Message;
            }
        };
    }

    private void CopyIp(TextBlock status)
    {
        var ips = _grid.SelectedItems.OfType<StoreMachine>().Select(m => m.IpAddress).Where(i => i.Length > 0).ToList();
        if (ips.Count == 0) return;
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, ips));
            status.Text = "Copied: " + string.Join("; ", ips);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            status.Text = "The clipboard is busy; try again.";
        }
    }
}
