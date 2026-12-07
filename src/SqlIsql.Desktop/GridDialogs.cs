using System.Windows;
using System.Windows.Controls;
using SqlIsql.Execution;

namespace SqlIsql.Desktop;

/// <summary>Small modal prompts used by the editable results grid.</summary>
public static class GridDialogs
{
    public static int? AskCount(Window owner, string title, string label, int max)
    {
        var box = new TextBox { Text = "2", MinWidth = 120 };
        var win = Build(owner, title, [new TextBlock { Text = label }, box], out var ok);
        int? result = null;
        ok.Click += (_, _) =>
        {
            if (int.TryParse(box.Text.Trim(), out var n) && n >= 1 && n <= max) { result = n; win.DialogResult = true; }
            else MessageBox.Show(win, $"Enter a whole number from 1 to {max}.", title);
        };
        box.SelectAll();
        box.Focus();
        win.ShowDialog();
        return result;
    }

    /// <summary>Returns the chosen column ordinal and typed text (null text = set NULL), or null when cancelled.</summary>
    public static (int Column, string? Text)? AskBulkUpdate(Window owner, int rowCount, IReadOnlyList<ColumnMetadata> columns, IEnumerable<int> editable)
    {
        var cols = editable.Select(o => columns[o]).ToList();
        var combo = new ComboBox { ItemsSource = cols.Select(c => c.Name).ToList(), SelectedIndex = 0, MinWidth = 220 };
        var value = new TextBox { MinWidth = 220 };
        var isNull = new CheckBox { Content = "Set to NULL", Margin = new Thickness(0, 4, 0, 0) };
        isNull.Checked += (_, _) => value.IsEnabled = false;
        isNull.Unchecked += (_, _) => value.IsEnabled = true;
        var win = Build(owner, $"Update {rowCount} selected rows",
        [
            new TextBlock { Text = "Column" }, combo,
            new TextBlock { Text = "New value", Margin = new Thickness(0, 8, 0, 0) }, value, isNull
        ], out var ok);
        (int, string?)? result = null;
        ok.Click += (_, _) =>
        {
            if (combo.SelectedIndex < 0) return;
            result = (cols[combo.SelectedIndex].Ordinal, isNull.IsChecked == true ? null : value.Text);
            win.DialogResult = true;
        };
        win.ShowDialog();
        return result;
    }

    private static Window Build(Window owner, string title, IEnumerable<UIElement> content, out Button ok)
    {
        var panel = new StackPanel { Margin = new Thickness(12) };
        foreach (var c in content) panel.Children.Add(c);
        ok = new Button { Content = "OK", IsDefault = true, Width = 80, Margin = new Thickness(0, 12, 8, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Width = 80, Margin = new Thickness(0, 12, 0, 0) };
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } });
        return new Window
        {
            Title = title, Content = panel, Owner = owner, SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize
        };
    }
}
