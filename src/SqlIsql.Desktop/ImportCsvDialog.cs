using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace SqlIsql.Desktop;

/// <summary>Asks for a CSV file and a target table, then builds an INSERT script (nothing is executed here).</summary>
public sealed class ImportCsvDialog : Window
{
    private readonly TextBox _file = new() { IsReadOnly = true };
    private readonly TextBox _table = new();
    private readonly CheckBox _header = new() { Content = "First row contains the column names", IsChecked = true, Margin = new Thickness(0, 8, 0, 0) };
    private readonly CheckBox _emptyNull = new() { Content = "Treat empty values as NULL", IsChecked = true, Margin = new Thickness(0, 4, 0, 0) };
    private readonly bool _unicode;

    public string? Script { get; private set; }

    public ImportCsvDialog(bool sqlServer)
    {
        _unicode = sqlServer;
        Title = "Import CSV into Script";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var browse = new Button { Content = "Browse...", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(6, 0, 0, 0) };
        var fileRow = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        fileRow.Children.Add(browse);
        fileRow.Children.Add(_file);
        browse.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "CSV files (*.csv;*.txt)|*.csv;*.txt|All files|*.*" };
            if (dlg.ShowDialog(this) != true) return;
            _file.Text = dlg.FileName;
            if (_table.Text.Length == 0) _table.Text = Path.GetFileNameWithoutExtension(dlg.FileName);
        };

        var ok = new Button { Content = "Create Script", IsDefault = true, Width = 100, Margin = new Thickness(0, 12, 8, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Width = 80, Margin = new Thickness(0, 12, 0, 0) };
        ok.Click += (_, _) => Build();

        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(new TextBlock { Text = "CSV file", Margin = new Thickness(0, 0, 0, 2) });
        panel.Children.Add(fileRow);
        panel.Children.Add(new TextBlock { Text = "Target table (for example dbo.Customers)", Margin = new Thickness(0, 8, 0, 2) });
        panel.Children.Add(_table);
        panel.Children.Add(_header);
        panel.Children.Add(_emptyNull);
        panel.Children.Add(new TextBlock
        {
            Text = $"This writes one INSERT per row into the editor so you can review it. Nothing runs until you press F5, and nothing is committed until you Commit. Header names must match the table's column names. Up to {CsvTools.MaxImportRows:N0} rows.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Foreground = System.Windows.Media.Brushes.DimGray
        });
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } });
        Content = panel;
    }

    private void Build()
    {
        if (_file.Text.Length == 0) { MessageBox.Show(this, "Choose a CSV file.", Title); return; }
        if (string.IsNullOrWhiteSpace(_table.Text)) { MessageBox.Show(this, "Enter the target table name.", Title); return; }
        try
        {
            var text = File.ReadAllText(_file.Text);
            var rows = CsvTools.Parse(text, CsvTools.DetectDelimiter(text));
            Script = CsvTools.BuildInsertScript(_table.Text, rows, _header.IsChecked == true, _emptyNull.IsChecked == true, _unicode, Path.GetFileName(_file.Text));
            DialogResult = true;
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, "Import CSV", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
