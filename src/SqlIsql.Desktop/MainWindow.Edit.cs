using System.Windows;
using System.Windows.Controls;
using ICSharpCode.AvalonEdit;

namespace SqlIsql.Desktop;

/// <summary>Edit menu: undo / redo, clipboard, find / replace, go to line and the text completer for the current tab's editor.</summary>
public partial class MainWindow
{
    private readonly FindOptions _find = new();
    private FindReplaceWindow? _findWindow;

    private TextEditor? CurrentEditor => Current?.Editor;

    private static readonly HashSet<string> LeadingKeywords = new(StringComparer.OrdinalIgnoreCase)
        { "select", "distinct", "top", "by", "where", "and", "or", "on", "set", "having", "not", "when", "then", "else", "case", "from", "join", "as", "by", "in" };

    /// <summary>Inserts a column name at the caret, adding ", " when it sits next to another column name.</summary>
    private void InsertColumnName(string name)
    {
        if (CurrentEditor is not { } ed) return;
        var doc = ed.Document;
        var start = ed.SelectionStart;
        var end = start + ed.SelectionLength;

        var b = start;
        while (b > 0 && char.IsWhiteSpace(doc.GetCharAt(b - 1))) b--;
        var needsLead = false;
        if (b > 0)
        {
            var c = doc.GetCharAt(b - 1);
            if (char.IsLetterOrDigit(c) || c == '_' || c == ']' || c == '"' || c == ')')
            {
                var w = b;
                while (w > 0 && (char.IsLetterOrDigit(doc.GetCharAt(w - 1)) || doc.GetCharAt(w - 1) == '_')) w--;
                needsLead = !(c != ']' && c != '"' && c != ')' && LeadingKeywords.Contains(doc.GetText(w, b - w)));
            }
        }

        var a = end;
        while (a < doc.TextLength && char.IsWhiteSpace(doc.GetCharAt(a))) a++;
        var needsTrail = false;
        if (a < doc.TextLength)
        {
            var c = doc.GetCharAt(a);
            if (char.IsLetterOrDigit(c) || c == '_' || c == '[' || c == '"')
            {
                var e = a;
                while (e < doc.TextLength && (char.IsLetterOrDigit(doc.GetCharAt(e)) || doc.GetCharAt(e) == '_')) e++;
                needsTrail = !(c != '[' && c != '"' && LeadingKeywords.Contains(doc.GetText(a, e - a)));
            }
        }

        var text = (needsLead ? ", " : "") + name + (needsTrail ? ", " : "");
        doc.Replace(start, end - start, text);
        ed.CaretOffset = start + text.Length - (needsTrail ? 2 : 0);
        ed.Focus();
    }

    private void MenuEdit_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource != sender) return;
        var ed = CurrentEditor;
        var hasSelection = ed is { SelectionLength: > 0 };
        EditUndoItem.IsEnabled = ed?.Document.UndoStack.CanUndo == true;
        EditRedoItem.IsEnabled = ed?.Document.UndoStack.CanRedo == true;
        EditCutItem.IsEnabled = hasSelection;
        EditCopyItem.IsEnabled = hasSelection;
        EditDeleteItem.IsEnabled = hasSelection;
        EditPasteItem.IsEnabled = ed is not null && Clipboard.ContainsText();
        EditFindItem.IsEnabled = EditGoToItem.IsEnabled = EditCompleterItem.IsEnabled = ed is not null;
        EditFindNextItem.IsEnabled = ed is not null;
    }

    private void EditUndo_Click(object sender, RoutedEventArgs e) => FocusAfter(ed => ed.Undo());
    private void EditRedo_Click(object sender, RoutedEventArgs e) => FocusAfter(ed => ed.Redo());
    private void EditCut_Click(object sender, RoutedEventArgs e) => FocusAfter(ed => ed.Cut());
    private void EditCopy_Click(object sender, RoutedEventArgs e) => FocusAfter(ed => ed.Copy());
    private void EditPaste_Click(object sender, RoutedEventArgs e) => FocusAfter(ed => ed.Paste());
    private void EditDelete_Click(object sender, RoutedEventArgs e) => FocusAfter(ed => ed.Delete());
    private void EditFind_Click(object sender, RoutedEventArgs e) => ShowFind();
    private void EditFindNext_Click(object sender, RoutedEventArgs e) => FindNext(backward: false);
    private void EditGoTo_Click(object sender, RoutedEventArgs e) => ShowGoTo();
    private void EditCompleter_Click(object sender, RoutedEventArgs e) => FocusAfter(_ => Current?.Completion?.ShowManual());

    private void FocusAfter(Action<TextEditor> act)
    {
        if (CurrentEditor is not { } ed) return;
        ed.Focus();
        act(ed);
    }

    private void ShowFind()
    {
        if (CurrentEditor is not { } ed) return;
        if (_findWindow is null)
        {
            _findWindow = new FindReplaceWindow(this, _find, () => CurrentEditor);
            _findWindow.Closed += (_, _) => _findWindow = null;
        }

        _findWindow.Present(ed.SelectedText);
    }

    /// <summary>F3 / Shift+F3: repeats the last search; opens the Find window when nothing has been searched yet.</summary>
    private void FindNext(bool backward)
    {
        if (CurrentEditor is not { } ed) return;
        if (_find.Text.Length == 0) { ShowFind(); return; }
        if (!_find.FindNext(ed, backward, out var error))
            ExecutionStatus.Text = error ?? $"Not found: {_find.Text}";
        ed.Focus();
    }

    private void ShowGoTo()
    {
        if (CurrentEditor is not { } ed) return;
        var dlg = new GoToLineWindow(ed.TextArea.Caret.Line, ed.Document.LineCount) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        var line = ed.Document.GetLineByNumber(dlg.Line);
        ed.Select(line.Offset, 0);
        ed.TextArea.Caret.Offset = line.Offset;
        ed.ScrollToLine(dlg.Line);
        ed.Focus();
    }
}
