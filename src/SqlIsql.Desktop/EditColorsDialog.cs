using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SqlIsql.Desktop;

/// <summary>Lets the user choose how edited and new rows are marked in result grids.</summary>
public sealed class EditColorsDialog : Window
{
    private readonly UserSettings _settings;
    private readonly (TextBox Text, Border Swatch)[] _rows = new (TextBox, Border)[4];
    private readonly CheckBox _bold = new() { Content = "Bold font for the modified field", Margin = new Thickness(0, 8, 0, 0) };

    public EditColorsDialog(UserSettings settings)
    {
        _settings = settings;
        Title = "Edit Colors";
        Width = 540;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;

        string[] labels = ["Modified row background", "Modified field text color", "New row background", "Current parameter text color (code completion)"];
        string[] values = [settings.ModifiedRowColor, settings.ModifiedFieldColor, settings.NewRowColor, settings.ParameterColor];
        var grid = new Grid { Margin = new Thickness(12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        for (var i = 0; i < 4; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = labels[i], VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 10, 4) };
            var box = new TextBox { Text = values[i], Margin = new Thickness(0, 4, 6, 4), VerticalContentAlignment = VerticalAlignment.Center };
            var swatch = new Border { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Height = 22 };
            var pick = new Button { Content = swatch, Margin = new Thickness(0, 4, 0, 4), Padding = new Thickness(3), ToolTip = "Click to choose a color", HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
            var row = i;
            box.TextChanged += (_, _) => UpdateSwatch(row);
            pick.Click += (_, _) => ShowPalette(pick, c => box.Text = c);
            Grid.SetRow(label, i); Grid.SetColumn(label, 0);
            Grid.SetRow(box, i); Grid.SetColumn(box, 1);
            Grid.SetRow(pick, i); Grid.SetColumn(pick, 2);
            grid.Children.Add(label); grid.Children.Add(box); grid.Children.Add(pick);
            _rows[i] = (box, swatch);
            UpdateSwatch(i);
        }

        _bold.IsChecked = settings.ModifiedFieldBold;
        var hint = new TextBlock
        {
            Text = "Click a color box to choose from the palette, or type #RRGGBB / a color name.",
            Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0)
        };
        var reset = new Button { Content = "_Defaults", Width = 90, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(0, 4, 0, 4) };
        var ok = new Button { Content = "OK", IsDefault = true, Width = 90, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(0, 4, 0, 4) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Width = 90, Padding = new Thickness(0, 4, 0, 4) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(reset); buttons.Children.Add(ok); buttons.Children.Add(cancel);

        var root = new StackPanel();
        root.Children.Add(grid);
        var below = new StackPanel { Margin = new Thickness(12, 0, 12, 12) };
        below.Children.Add(_bold);
        below.Children.Add(hint);
        below.Children.Add(buttons);
        root.Children.Add(below);
        Content = root;

        reset.Click += (_, _) =>
        {
            _rows[0].Text.Text = EditColors.DefaultModifiedRow;
            _rows[1].Text.Text = EditColors.DefaultModifiedField;
            _rows[2].Text.Text = EditColors.DefaultNewRow;
            _rows[3].Text.Text = EditColors.DefaultParameter;
            _bold.IsChecked = true;
        };
        ok.Click += (_, _) =>
        {
            for (var i = 0; i < 4; i++)
            {
                if (EditColors.TryParse(_rows[i].Text.Text, out _)) continue;
                MessageBox.Show(this, $"'{_rows[i].Text.Text}' is not a valid color.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                _rows[i].Text.Focus();
                return;
            }

            _settings.ModifiedRowColor = _rows[0].Text.Text.Trim();
            _settings.ModifiedFieldColor = _rows[1].Text.Text.Trim();
            _settings.NewRowColor = _rows[2].Text.Text.Trim();
            _settings.ParameterColor = _rows[3].Text.Text.Trim();
            _settings.ModifiedFieldBold = _bold.IsChecked == true;
            _settings.Save();
            EditColors.Apply(_settings);
            DialogResult = true;
        };
    }

    private static IEnumerable<Color> PaletteColors()
    {
        for (var g = 0; g < 10; g++) { var v = (byte)(g * 255 / 9); yield return Color.FromRgb(v, v, v); }
        foreach (var l in new[] { 0.93, 0.83, 0.68, 0.5, 0.35, 0.2 })
            for (var h = 0; h < 10; h++) yield return FromHsl(h * 36.0, 0.85, l);
    }

    private static Color FromHsl(double h, double s, double l)
    {
        var c = (1 - Math.Abs(2 * l - 1)) * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = l - c / 2;
        var (r, g, b) = (int)(h / 60) switch { 0 => (c, x, 0.0), 1 => (x, c, 0.0), 2 => (0.0, c, x), 3 => (0.0, x, c), 4 => (x, 0.0, c), _ => (c, 0.0, x) };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    /// <summary>Opens a colour palette under <paramref name="anchor"/>; the chosen colour is returned as #RRGGBB.</summary>
    private static void ShowPalette(Button anchor, Action<string> chosen)
    {
        var popup = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true
        };
        var panel = new System.Windows.Controls.Primitives.UniformGrid { Columns = 10 };
        foreach (var c in PaletteColors())
        {
            var hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            var b = new Button
            {
                Width = 24, Height = 24, Margin = new Thickness(1), Background = new SolidColorBrush(c), ToolTip = hex,
                BorderBrush = Brushes.Gray, Cursor = System.Windows.Input.Cursors.Hand
            };
            b.Click += (_, _) => { popup.IsOpen = false; chosen(hex); };
            panel.Children.Add(b);
        }

        popup.Child = new Border { Background = Brushes.White, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Padding = new Thickness(4), Child = panel };
        popup.IsOpen = true;
    }

    private void UpdateSwatch(int i) =>
        _rows[i].Swatch.Background = EditColors.TryParse(_rows[i].Text.Text, out var c) ? new SolidColorBrush(c) : Brushes.Transparent;
}
