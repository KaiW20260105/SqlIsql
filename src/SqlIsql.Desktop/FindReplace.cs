using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ICSharpCode.AvalonEdit;

namespace SqlIsql.Desktop;

/// <summary>Search options shared by the Find/Replace window and the Find Next (F3) command.</summary>
public sealed class FindOptions
{
    public string Text { get; set; } = "";
    public string Replacement { get; set; } = "";
    public bool MatchCase { get; set; }
    public bool WholeWord { get; set; }
    public bool UseRegex { get; set; }

    /// <summary>Null when the pattern is empty or an invalid regular expression.</summary>
    public Regex? Build(out string? error)
    {
        error = null;
        if (Text.Length == 0) return null;
        var pattern = UseRegex ? Text : Regex.Escape(Text);
        if (WholeWord) pattern = $@"\b(?:{pattern})\b";
        try { return new Regex(pattern, (MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant | RegexOptions.Multiline); }
        catch (ArgumentException ex) { error = ex.Message; return null; }
    }

    /// <summary>Selects the next (or previous) match after the selection, wrapping around the document. Returns false when there is none.</summary>
    public bool FindNext(TextEditor editor, bool backward, out string? error)
    {
        var regex = Build(out error);
        if (regex is null) return false;
        var text = editor.Text;
        if (backward)
        {
            var before = regex.Matches(text).Cast<Match>().Where(m => m.Length > 0).ToList();
            var hit = before.LastOrDefault(m => m.Index + m.Length <= editor.SelectionStart) ?? before.LastOrDefault();
            return Select(editor, hit);
        }

        var from = Math.Min(editor.SelectionStart + editor.SelectionLength, text.Length);
        var match = regex.Match(text, from);
        while (match.Success && match.Length == 0) match = match.NextMatch();
        if (!match.Success)
        {
            match = regex.Match(text);
            while (match.Success && match.Length == 0) match = match.NextMatch();
        }

        return Select(editor, match.Success ? match : null);
    }

    private static bool Select(TextEditor editor, Match? m)
    {
        if (m is null) return false;
        editor.Select(m.Index, m.Length);
        editor.ScrollToLine(editor.Document.GetLineByOffset(m.Index).LineNumber);
        return true;
    }

    private string ReplacementFor => UseRegex ? Replacement : Replacement.Replace("$", "$$");

    /// <summary>Replaces the current selection when it is a match, then moves to the next one.</summary>
    public bool ReplaceCurrent(TextEditor editor, out string? error)
    {
        var regex = Build(out error);
        if (regex is null) return false;
        var sel = editor.SelectedText;
        if (sel.Length > 0 && regex.Match(editor.Text, editor.SelectionStart) is { Success: true } m && m.Index == editor.SelectionStart && m.Length == sel.Length)
            editor.Document.Replace(editor.SelectionStart, editor.SelectionLength, m.Result(ReplacementFor));
        return FindNext(editor, false, out error);
    }

    /// <summary>Replaces every match in one undo step; returns how many were replaced.</summary>
    public int ReplaceAll(TextEditor editor, out string? error)
    {
        var regex = Build(out error);
        if (regex is null) return 0;
        var matches = regex.Matches(editor.Text).Cast<Match>().Where(m => m.Length > 0).ToList();
        if (matches.Count == 0) return 0;
        var doc = editor.Document;
        doc.BeginUpdate();
        try
        {
            foreach (var m in Enumerable.Reverse(matches)) doc.Replace(m.Index, m.Length, m.Result(ReplacementFor));
        }
        finally { doc.EndUpdate(); }

        return matches.Count;
    }
}

/// <summary>Modeless Find / Replace window for the editor of the current tab.</summary>
public sealed class FindReplaceWindow : Window
{
    private readonly FindOptions _options;
    private readonly Func<TextEditor?> _editor;
    private readonly TextBox _find = new();
    private readonly TextBox _replace = new();
    private readonly CheckBox _case = new() { Content = "Match case", Margin = new Thickness(0, 8, 0, 0) };
    private readonly CheckBox _word = new() { Content = "Whole word", Margin = new Thickness(0, 4, 0, 0) };
    private readonly CheckBox _regex = new() { Content = "Regular expression", Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock _status = new() { Foreground = System.Windows.Media.Brushes.DimGray, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, MinHeight = 18 };

    public FindReplaceWindow(Window owner, FindOptions options, Func<TextEditor?> editor)
    {
        _options = options;
        _editor = editor;
        Owner = owner;
        Title = "Find / Replace";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var left = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        left.Children.Add(new TextBlock { Text = "Find what", Margin = new Thickness(0, 0, 0, 2) });
        left.Children.Add(_find);
        left.Children.Add(new TextBlock { Text = "Replace with", Margin = new Thickness(0, 8, 0, 2) });
        left.Children.Add(_replace);
        left.Children.Add(_case);
        left.Children.Add(_word);
        left.Children.Add(_regex);
        left.Children.Add(_status);

        Button B(string text, Action act, bool isDefault = false)
        {
            var b = new Button { Content = new TextBlock { Text = text }, Width = 96, Margin = new Thickness(0, 0, 0, 6), IsDefault = isDefault };
            b.Click += (_, _) => { Sync(); act(); };
            return b;
        }

        var right = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
        right.Children.Add(B("Find Next", () => Run(false), true));
        right.Children.Add(B("Find Previous", () => Run(true)));
        right.Children.Add(B("Replace", ReplaceOne));
        right.Children.Add(B("Replace All", ReplaceEvery));
        var close = new Button { Content = "Close", Width = 96 };
        close.Click += (_, _) => Close();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        right.Children.Add(close);

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(right, Dock.Right);
        root.Children.Add(right);
        root.Children.Add(left);
        Content = root;

        _find.Text = options.Text;
        _replace.Text = options.Replacement;
        _case.IsChecked = options.MatchCase;
        _word.IsChecked = options.WholeWord;
        _regex.IsChecked = options.UseRegex;
        Closing += (_, e) => { Sync(); e.Cancel = false; };
    }

    /// <summary>Shows the window with the given text (usually the editor's selection) as the search text.</summary>
    public void Present(string? seed)
    {
        if (!string.IsNullOrEmpty(seed) && !seed.Contains('\n')) _find.Text = seed;
        Show();
        Activate();
        _find.Focus();
        _find.SelectAll();
    }

    private void Sync()
    {
        _options.Text = _find.Text;
        _options.Replacement = _replace.Text;
        _options.MatchCase = _case.IsChecked == true;
        _options.WholeWord = _word.IsChecked == true;
        _options.UseRegex = _regex.IsChecked == true;
    }

    private bool TryEditor(out TextEditor editor)
    {
        editor = _editor()!;
        if (editor is null) { _status.Text = "There is no editor to search."; return false; }
        return true;
    }

    private void Run(bool backward)
    {
        if (!TryEditor(out var ed)) return;
        _status.Text = _options.FindNext(ed, backward, out var err) ? "" : err ?? "Not found.";
        FocusEditor(ed);
    }

    private void ReplaceOne()
    {
        if (!TryEditor(out var ed)) return;
        _status.Text = _options.ReplaceCurrent(ed, out var err) ? "" : err ?? "Not found.";
    }

    private void ReplaceEvery()
    {
        if (!TryEditor(out var ed)) return;
        var n = _options.ReplaceAll(ed, out var err);
        _status.Text = err ?? (n == 0 ? "Not found." : $"Replaced {n} occurrence(s).");
    }

    // Keep this window active so Find Next can be pressed repeatedly; only scroll the editor to the hit.
    private static void FocusEditor(TextEditor ed) => ed.TextArea.Caret.BringCaretToView();
}

/// <summary>Small prompt for a line number.</summary>
public sealed class GoToLineWindow : Window
{
    private readonly TextBox _line = new();
    public int Line { get; private set; }

    public GoToLineWindow(int current, int max)
    {
        Title = "Go To Line";
        Width = 280;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(new TextBlock { Text = $"Line number (1 - {max}):", Margin = new Thickness(0, 0, 0, 4) });
        panel.Children.Add(_line);
        var ok = new Button { Content = "Go", IsDefault = true, Width = 70, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Width = 70 };
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0), Children = { ok, cancel } });
        Content = panel;
        _line.Text = current.ToString();
        ok.Click += (_, _) =>
        {
            if (!int.TryParse(_line.Text.Trim(), out var n) || n < 1 || n > max)
            {
                MessageBox.Show(this, $"Enter a number from 1 to {max}.", Title);
                return;
            }

            Line = n;
            DialogResult = true;
        };
        Loaded += (_, _) => { _line.Focus(); _line.SelectAll(); };
    }
}
