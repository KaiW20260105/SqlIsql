using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SqlIsql.Desktop;

/// <summary>Lists what changed between the version the user last ran and the current one.</summary>
public sealed class WhatsNewWindow : Window
{
    public static void ShowNews(Window owner, IReadOnlyList<ChangeLog.Release> releases, Version? last, Version current) =>
        new WhatsNewWindow(releases, last, current) { Owner = owner }.ShowDialog();

    private WhatsNewWindow(IReadOnlyList<ChangeLog.Release> releases, Version? last, Version current)
    {
        Title = "What's New";
        Width = 560;
        Height = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var panel = new StackPanel { Margin = new Thickness(4) };
        panel.Children.Add(new TextBlock
        {
            Text = last is null ? $"SqlIsql {current}" : $"SqlIsql updated from {last} to {current}",
            FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10)
        });
        if (releases.Count == 0)
            panel.Children.Add(new TextBlock { Text = "No release notes for this version.", Foreground = Brushes.DimGray });
        foreach (var r in releases)
        {
            panel.Children.Add(new TextBlock { Text = $"Version {r.Version}", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 2), Foreground = new SolidColorBrush(Color.FromRgb(0x0B, 0x3D, 0x91)) });
            foreach (var item in r.Items)
                panel.Children.Add(new TextBlock { Text = "•  " + item, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 1, 0, 1) });
        }

        var ok = new Button { Content = "OK", IsDefault = true, IsCancel = true, Width = 90, Padding = new Thickness(0, 4, 0, 4), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(ok, Dock.Bottom);
        root.Children.Add(ok);
        root.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;
    }
}
