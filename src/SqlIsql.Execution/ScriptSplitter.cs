using System.Text;

namespace SqlIsql.Execution;

/// <summary>Splits a script on GO separator lines that are outside strings, comments and bracketed identifiers.</summary>
public sealed class ScriptSplitter : IScriptSplitter
{
    public IReadOnlyList<SqlBatch> Split(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var batches = new List<SqlBatch>();
        var current = new StringBuilder();
        var currentStartLine = 1;
        var lineNumber = 1;
        var state = LexState.Code;
        var commentDepth = 0;

        var lines = script.Split('\n');
        for (var i = 0; i < lines.Length; i++, lineNumber++)
        {
            var rawLine = lines[i];
            var line = rawLine.TrimEnd('\r');

            if (state == LexState.Code && TryParseGo(line, out var repeat))
            {
                Flush(repeat);
                currentStartLine = lineNumber + 1;
                continue;
            }

            if (current.Length == 0 && string.IsNullOrWhiteSpace(line) && state == LexState.Code)
            {
                currentStartLine = lineNumber + 1;
                continue;
            }

            current.Append(rawLine);
            if (i < lines.Length - 1) current.Append('\n');
            state = Advance(line, state, ref commentDepth);
        }

        Flush(1);
        return batches;

        void Flush(int repeat)
        {
            var text = current.ToString().TrimEnd('\r', '\n', ' ', '\t');
            current.Clear();
            if (string.IsNullOrWhiteSpace(text) || IsOnlyComments(text)) return;
            for (var r = 0; r < repeat; r++)
                batches.Add(new SqlBatch(batches.Count, text, currentStartLine));
        }
    }

    private enum LexState
    {
        Code,
        BlockComment,
        SingleQuote,
        DoubleQuote,
        Bracket
    }

    private static bool TryParseGo(string line, out int repeat)
    {
        repeat = 1;
        var t = line.Trim();
        if (t.Length < 2 || !t.StartsWith("GO", StringComparison.OrdinalIgnoreCase)) return false;
        var rest = t[2..].Trim();
        var dash = rest.IndexOf("--", StringComparison.Ordinal);
        if (dash >= 0) rest = rest[..dash].Trim();
        if (rest.Length == 0) return true;
        return t.Length > 2 && char.IsWhiteSpace(t[2]) && int.TryParse(rest, out repeat) && repeat > 0;
    }

    private static LexState Advance(string line, LexState state, ref int depth)
    {
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            var n = i + 1 < line.Length ? line[i + 1] : '\0';
            switch (state)
            {
                case LexState.Code:
                    if (c == '-' && n == '-') return state;
                    if (c == '/' && n == '*') { state = LexState.BlockComment; depth = 1; i++; }
                    else if (c == '\'') state = LexState.SingleQuote;
                    else if (c == '"') state = LexState.DoubleQuote;
                    else if (c == '[') state = LexState.Bracket;
                    break;
                case LexState.BlockComment:
                    if (c == '/' && n == '*') { depth++; i++; }
                    else if (c == '*' && n == '/') { depth--; i++; if (depth == 0) state = LexState.Code; }
                    break;
                case LexState.SingleQuote:
                    if (c == '\'') { if (n == '\'') i++; else state = LexState.Code; }
                    break;
                case LexState.DoubleQuote:
                    if (c == '"') { if (n == '"') i++; else state = LexState.Code; }
                    break;
                case LexState.Bracket:
                    if (c == ']') { if (n == ']') i++; else state = LexState.Code; }
                    break;
            }
        }
        return state;
    }

    private static bool IsOnlyComments(string text) => SqlTextScanner.StripCommentsAndLiterals(text).Trim().Length == 0;
}

/// <summary>Minimal lexical helper: removes comments and replaces literal contents so keyword checks are safe.</summary>
public static class SqlTextScanner
{
    public static string StripCommentsAndLiterals(string sql)
    {
        var sb = new StringBuilder(sql.Length);
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            var n = i + 1 < sql.Length ? sql[i + 1] : '\0';
            if (c == '-' && n == '-')
            {
                while (i < sql.Length && sql[i] != '\n') i++;
            }
            else if (c == '/' && n == '*')
            {
                var depth = 1;
                i += 2;
                while (i < sql.Length && depth > 0)
                {
                    if (sql[i] == '/' && i + 1 < sql.Length && sql[i + 1] == '*') { depth++; i += 2; }
                    else if (sql[i] == '*' && i + 1 < sql.Length && sql[i + 1] == '/') { depth--; i += 2; }
                    else i++;
                }
                sb.Append(' ');
            }
            else if (c is '\'' or '"' or '[')
            {
                var close = c == '[' ? ']' : c;
                i++;
                while (i < sql.Length)
                {
                    if (sql[i] == close)
                    {
                        if (i + 1 < sql.Length && sql[i + 1] == close) { i += 2; continue; }
                        break;
                    }
                    i++;
                }
                i++;
                sb.Append("''");
            }
            else
            {
                sb.Append(c);
                i++;
            }
        }
        return sb.ToString();
    }
}
