using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;

namespace SqlIsql.Desktop;

/// <summary>Shows the embedded Help.txt ("# " headings, "- " bullets, other lines as paragraphs). Opened with F1.</summary>
public sealed class HelpWindow : Window
{
    private static HelpWindow? _open;

    public static void ShowHelp(Window owner)
    {
        if (_open is { } w) { w.Activate(); return; }
        _open = new HelpWindow { Owner = owner };
        _open.Closed += (_, _) => _open = null;
        _open.Show();
    }

    private HelpWindow()
    {
        Title = "SqlIsql Help";
        Width = 760;
        Height = 640;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Content = new FlowDocumentScrollViewer { Document = Build(LoadText()), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    private static string LoadText()
    {
        using var s = typeof(HelpWindow).Assembly.GetManifestResourceStream("SqlIsql.Desktop.Help.txt");
        if (s is null) return "# Help\nThe help file is missing from this build.";
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    internal static FlowDocument Build(string text)
    {
        var doc = new FlowDocument { FontFamily = new System.Windows.Media.FontFamily("Segoe UI"), FontSize = 14, PagePadding = new Thickness(24), ColumnWidth = double.MaxValue };
        List? list = null;
        foreach (var raw in text.Replace("\r", "").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0) continue;
            if (line.StartsWith("- "))
            {
                if (list is null) { list = new List { MarkerStyle = TextMarkerStyle.Disc, Margin = new Thickness(0, 0, 0, 8) }; doc.Blocks.Add(list); }
                list.ListItems.Add(new ListItem(new Paragraph(new Run(line[2..])) { Margin = new Thickness(0, 2, 0, 2) }));
                continue;
            }

            list = null;
            if (line.StartsWith("# "))
                doc.Blocks.Add(new Paragraph(new Run(line[2..])) { FontSize = 20, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 14, 0, 6) });
            else
                doc.Blocks.Add(new Paragraph(new Run(line)) { Margin = new Thickness(0, 0, 0, 6) });
        }

        return doc;
    }
}
