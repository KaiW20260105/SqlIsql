using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SqlIsql.Desktop;

/// <summary>Lets the user choose the font family and size of the menu/toolbar, the SQL editor and the results area.</summary>
public sealed class FontDialog : Window
{
    private readonly UserSettings _settings;
    private readonly (ComboBox Family, TextBox Size)[] _rows = new (ComboBox, TextBox)[3];

    public FontDialog(UserSettings settings)
    {
        _settings = settings;
        Title = "Fonts";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;

        var families = Fonts.SystemFontFamilies.Select(f => f.Source).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        var grid = new Grid { Margin = new Thickness(12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });

        string[] labels = ["Menu / toolbar / tabs", "SQL editor", "Results"];
        (string Family, double Size)[] values =
        [
            (settings.MenuFontFamily, settings.MenuFontSize),
            (settings.EditorFontFamily, settings.EditorFontSize),
            (settings.ResultFontFamily, settings.ResultFontSize)
        ];
        for (var i = 0; i < 3; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = labels[i], VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 10, 4) };
            var family = new ComboBox { ItemsSource = families, IsEditable = true, Text = values[i].Family, Margin = new Thickness(0, 4, 6, 4) };
            var size = new TextBox { Text = values[i].Size.ToString("0.#"), Margin = new Thickness(0, 4, 0, 4), VerticalContentAlignment = VerticalAlignment.Center };
            Grid.SetRow(label, i); Grid.SetColumn(label, 0);
            Grid.SetRow(family, i); Grid.SetColumn(family, 1);
            Grid.SetRow(size, i); Grid.SetColumn(size, 2);
            grid.Children.Add(label);
            grid.Children.Add(family);
            grid.Children.Add(size);
            _rows[i] = (family, size);
        }

        var hint = new TextBlock
        {
            Text = $"Size {UserSettings.MinFontSize}-{UserSettings.MaxFontSize}. In the editor or results area, hold Ctrl and roll the mouse wheel to change that area's size.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0)
        };
        var ok = new Button { Content = "OK", IsDefault = true, Width = 80, Margin = new Thickness(0, 12, 8, 0), Padding = new Thickness(0, 3, 0, 3) };
        var reset = new Button { Content = "Defaults", Width = 80, Margin = new Thickness(0, 12, 8, 0), Padding = new Thickness(0, 3, 0, 3) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Width = 80, Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(0, 3, 0, 3) };
        ok.Click += (_, _) => Accept();
        reset.Click += (_, _) => Fill(new UserSettings());

        var panel = new StackPanel();
        panel.Children.Add(grid);
        panel.Children.Add(hint);
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { reset, ok, cancel } });
        Content = panel;
    }

    private void Fill(UserSettings d)
    {
        (string, double)[] v = [(d.MenuFontFamily, d.MenuFontSize), (d.EditorFontFamily, d.EditorFontSize), (d.ResultFontFamily, d.ResultFontSize)];
        for (var i = 0; i < 3; i++)
        {
            _rows[i].Family.Text = v[i].Item1;
            _rows[i].Size.Text = v[i].Item2.ToString("0.#");
        }
    }

    private void Accept()
    {
        var sizes = new double[3];
        var names = new string[3];
        for (var i = 0; i < 3; i++)
        {
            names[i] = _rows[i].Family.Text.Trim();
            if (!double.TryParse(_rows[i].Size.Text, out sizes[i]) || sizes[i] < UserSettings.MinFontSize || sizes[i] > UserSettings.MaxFontSize)
            {
                MessageBox.Show(this, $"Font size must be a number between {UserSettings.MinFontSize} and {UserSettings.MaxFontSize}.", Title);
                return;
            }

            if (!Fonts.SystemFontFamilies.Any(f => f.Source.Equals(names[i], StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show(this, $"Font '{names[i]}' is not installed.", Title);
                return;
            }
        }

        _settings.MenuFontFamily = names[0]; _settings.MenuFontSize = sizes[0];
        _settings.EditorFontFamily = names[1]; _settings.EditorFontSize = sizes[1];
        _settings.ResultFontFamily = names[2]; _settings.ResultFontSize = sizes[2];
        _settings.Save();
        DialogResult = true;
    }
}
