using System.Text;
using SqlIsql.Execution;

namespace SqlIsql.SqlAnywhere;

public enum AsaStatementKind
{
    /// <summary>SELECT and similar reads; never changes the pending state.</summary>
    Query,
    /// <summary>May change data (INSERT/UPDATE/DELETE/MERGE/LOAD/CALL/EXEC/BEGIN...). Treated as pending until COMMIT/ROLLBACK.</summary>
    Dml,
    /// <summary>SQL Anywhere commits implicitly around DDL statements.</summary>
    Ddl,
    Commit,
    Rollback,
    Other
}

/// <summary>Light-weight lexical helpers for SQL Anywhere text (strings, comments and identifiers are skipped).</summary>
public static class AsaSql
{
    public static IReadOnlyList<string> LeadingWords(string sql, int max)
    {
        var words = new List<string>();
        var i = 0;
        while (i < sql.Length && words.Count < max)
        {
            var c = sql[i];
            if (char.IsWhiteSpace(c) || c == '(' || c == ';') { i++; continue; }
            if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-' || c == '/' && i + 1 < sql.Length && sql[i + 1] == '/')
            {
                while (i < sql.Length && sql[i] != '\n') i++;
                continue;
            }

            if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                var end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? sql.Length : end + 2;
                continue;
            }

            if (!(char.IsLetter(c) || c == '_')) break;
            var start = i;
            while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] == '_')) i++;
            words.Add(sql[start..i].ToUpperInvariant());
        }

        return words;
    }

    public static AsaStatementKind Classify(string sql)
    {
        var w = LeadingWords(sql, 2);
        if (w.Count == 0) return AsaStatementKind.Other;
        switch (w[0])
        {
            case "SELECT":
            case "WITH":
                return AsaStatementKind.Query;
            case "INSERT":
            case "UPDATE":
            case "DELETE":
            case "MERGE":
            case "LOAD":
            case "PUT":
            case "CALL":
            case "EXEC":
            case "EXECUTE":
            case "BEGIN":
                return AsaStatementKind.Dml;
            case "CREATE":
            case "ALTER":
            case "DROP":
            case "TRUNCATE":
            case "GRANT":
            case "REVOKE":
            case "COMMENT":
                return AsaStatementKind.Ddl;
            case "COMMIT":
                return AsaStatementKind.Commit;
            case "ROLLBACK":
                return w.Count > 1 && w[1] == "TO" ? AsaStatementKind.Other : AsaStatementKind.Rollback;
            default:
                return AsaStatementKind.Other;
        }
    }
}

/// <summary>
/// Splits a script into statements the way dbisql users expect: GO lines separate batches and a semicolon ends a statement.
/// Procedure/function/trigger/event definitions and BEGIN/IF/FOR/WHILE blocks are kept whole.
/// </summary>
public static class AsaScriptSplitter
{
    public static IReadOnlyList<SqlBatch> Split(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var result = new List<SqlBatch>();
        foreach (var batch in new ScriptSplitter().Split(script))
            foreach (var (text, line) in SplitStatements(batch.Text, batch.StartLine))
                result.Add(new SqlBatch(result.Count, text, line));
        return result;
    }

    internal static bool IsCompound(string text)
    {
        var w = AsaSql.LeadingWords(text, 5);
        if (w.Count == 0) return false;
        if (w[0] is "BEGIN" or "IF" or "FOR" or "WHILE") return true;
        return w[0] is "CREATE" or "ALTER" && w.Skip(1).Any(x => x is "PROCEDURE" or "FUNCTION" or "TRIGGER" or "EVENT");
    }

    private static IEnumerable<(string Text, int Line)> SplitStatements(string text, int startLine)
    {
        if (IsCompound(text))
        {
            yield return (text.Trim(), startLine);
            yield break;
        }

        var current = new StringBuilder();
        var line = startLine;
        var statementLine = startLine;
        var started = false;
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\'' || c == '"')
            {
                var close = c;
                current.Append(c);
                i++;
                while (i < text.Length)
                {
                    if (text[i] == '\n') line++;
                    current.Append(text[i]);
                    if (text[i] == close)
                    {
                        if (i + 1 < text.Length && text[i + 1] == close) { current.Append(close); i += 2; continue; }
                        i++;
                        break;
                    }

                    i++;
                }

                started = true;
                continue;
            }

            if (c == '-' && i + 1 < text.Length && text[i + 1] == '-' || c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                while (i < text.Length && text[i] != '\n') { current.Append(text[i]); i++; }
                continue;
            }

            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                var stop = end < 0 ? text.Length : end + 2;
                for (; i < stop; i++)
                {
                    if (text[i] == '\n') line++;
                    current.Append(text[i]);
                }

                continue;
            }

            if (c == ';')
            {
                var s = current.ToString().Trim();
                if (HasContent(s)) yield return (s, statementLine);
                current.Clear();
                started = false;
                i++;
                continue;
            }

            if (!started && !char.IsWhiteSpace(c)) { started = true; statementLine = line; }
            if (c == '\n') line++;
            current.Append(c);
            i++;
        }

        var tail = current.ToString().Trim();
        if (HasContent(tail)) yield return (tail, statementLine);
    }

    // A fragment that is only comments is not a statement.
    private static bool HasContent(string s) => StripsToSomething(s);

    private static bool StripsToSomething(string s)
    {
        var i = 0;
        while (i < s.Length)
        {
            if (char.IsWhiteSpace(s[i])) { i++; continue; }
            if (s[i] == '-' && i + 1 < s.Length && s[i + 1] == '-' || s[i] == '/' && i + 1 < s.Length && s[i + 1] == '/')
            {
                while (i < s.Length && s[i] != '\n') i++;
                continue;
            }

            if (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '*')
            {
                var end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? s.Length : end + 2;
                continue;
            }

            return true;
        }

        return false;
    }
}
