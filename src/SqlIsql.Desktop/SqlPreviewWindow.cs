using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SqlIsql.GridEngine;
using SqlIsql.SqlAnywhere;

namespace SqlIsql.Desktop;

/// <summary>Shows the DML the grid's "Apply to Database" would run, with parameter values written inline. Display only; nothing is executed.</summary>
public sealed class SqlPreviewWindow : Window
{
    public static void Show(Window owner, string script)
    {
        new SqlPreviewWindow(script) { Owner = owner }.ShowDialog();
    }

    private SqlPreviewWindow(string script)
    {
        Title = "SQL to be applied (not executed)";
        Width = 760;
        Height = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var box = new TextBox
        {
            Text = script,
            IsReadOnly = true,
            FontFamily = new System.Windows.Media.FontFamily("Consolas"),
            FontSize = 13,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            AcceptsReturn = true
        };
        var copy = new Button { Content = "Copy", Padding = new Thickness(14, 3, 14, 3), Margin = new Thickness(4) };
        var close = new Button { Content = "Close", Padding = new Thickness(14, 3, 14, 3), Margin = new Thickness(4), IsCancel = true, IsDefault = true };
        copy.Click += (_, _) => { try { Clipboard.SetText(script); } catch (Exception) { } };
        close.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(copy);
        buttons.Children.Add(close);
        var panel = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(box);
        Content = panel;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    public static string ForSqlServer(IReadOnlyList<GridStatement> statements)
    {
        if (statements.Count == 0) return "-- There are no pending changes.";
        var sb = new StringBuilder();
        foreach (var s in statements)
        {
            var byName = s.Parameters.ToDictionary(p => p.Name.TrimStart('@'), p => p.Value, StringComparer.OrdinalIgnoreCase);
            sb.AppendLine(Regex.Replace(s.Sql, @"@(\w+)", m => byName.TryGetValue(m.Groups[1].Value, out var v) ? Literal(v, true) : m.Value) + ";");
        }

        return sb.ToString();
    }

    public static string ForAsa(IReadOnlyList<AsaGridStatement> statements)
    {
        if (statements.Count == 0) return "-- There are no pending changes.";
        var sb = new StringBuilder();
        foreach (var s in statements) sb.AppendLine(AsaGridSql.Inline(s, v => Literal(v, false)) + ";");
        return sb.ToString();
    }

    internal static string Literal(object? v, bool unicode)
    {
        switch (v)
        {
            case null or DBNull: return "NULL";
            case bool b: return b ? "1" : "0";
            case byte[] bytes: return "0x" + Convert.ToHexString(bytes);
            case DateTime d: return "'" + d.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + "'";
            case IFormattable f when v is not string and not char: return f.ToString(null, CultureInfo.InvariantCulture);
            default: return (unicode ? "N'" : "'") + Convert.ToString(v, CultureInfo.InvariantCulture)!.Replace("'", "''") + "'";
        }
    }
}
