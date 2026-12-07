using System.Data;
using System.Data.Odbc;
using System.Text;
using System.Text.RegularExpressions;

namespace SqlIsql.SqlAnywhere;

/// <summary>A single table named in a simple "SELECT ... FROM table [WHERE ...] [ORDER BY ...]" statement.</summary>
public sealed record AsaTableRef(string? Owner, string Table)
{
    public string Quoted => (Owner is null ? "" : AsaGridSql.Quote(Owner) + ".") + AsaGridSql.Quote(Table);
}

public sealed record AsaColumnInfo(string Name, bool IsKey, bool IsAutoIncrement, bool IsReadOnly, bool AllowNull, bool IsText);

public sealed record AsaTableInfo(AsaTableRef Table, IReadOnlyList<AsaColumnInfo> Columns);

/// <summary>One parameterised statement the grid wants to run; <see cref="Tag"/> identifies the grid row it belongs to.</summary>
public sealed record AsaGridStatement(string Sql, IReadOnlyList<object?> Parameters, int Tag);

public sealed record AsaApplyReport(bool Succeeded, int AppliedCount, int? FailedTag, string? Message, bool RolledBack);

/// <summary>Text helpers for grid editing on SQL Anywhere. Everything fails closed: when unsure, the result is read-only.</summary>
public static partial class AsaGridSql
{
    private const string Ident = @"(?:\[[^\]]+\]|""[^""]+""|[A-Za-z_@#][\w@#$]*)";

    [GeneratedRegex($@"^\s*SELECT\s+(?:TOP\s+\d+\s+(?:START\s+AT\s+\d+\s+)?)?(?<list>.+?)\s+FROM\s+(?<t1>{Ident})(?:\s*\.\s*(?<t2>{Ident}))?(?<rest>\s+(?:WHERE|ORDER)\b.*)?\s*;?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SimpleSelect();

    [GeneratedRegex(@"\b(JOIN|UNION|INTERSECT|EXCEPT|GROUP|HAVING|DISTINCT|INTO|OVER|FOR\s+UPDATE)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Unsafe();

    public static string Quote(string name) => "[" + name.Replace("]", "]]") + "]";

    private static string Unquote(string id) =>
        id.Length >= 2 && (id[0] == '[' || id[0] == '"') ? id[1..^1] : id;

    /// <summary>Returns the table when the SQL is a plain single-table SELECT; otherwise null.</summary>
    public static AsaTableRef? TryGetSingleTable(string? sql, out string reason)
    {
        reason = "";
        if (string.IsNullOrWhiteSpace(sql)) { reason = "the statement text is not available (only the first result set of a statement is editable)"; return null; }
        var clean = StripComments(sql);
        var m = SimpleSelect().Match(clean);
        if (!m.Success) { reason = "only a plain \"SELECT ... FROM table [WHERE ...] [ORDER BY ...]\" on one table can be edited"; return null; }
        if (Unsafe().IsMatch(clean)) { reason = "joins, UNION, GROUP BY, DISTINCT and similar queries cannot be edited"; return null; }
        var list = m.Groups["list"].Value.Trim();
        if (list.Contains('(') ) { reason = "expressions and functions in the select list cannot be edited"; return null; }
        var t1 = Unquote(m.Groups["t1"].Value);
        return m.Groups["t2"].Success ? new AsaTableRef(t1, Unquote(m.Groups["t2"].Value)) : new AsaTableRef(null, t1);
    }

    public static string StripComments(string sql)
    {
        var sb = new StringBuilder(sql.Length);
        for (var i = 0; i < sql.Length; i++)
        {
            var c = sql[i];
            if (c == '\'')
            {
                sb.Append(c);
                for (i++; i < sql.Length; i++)
                {
                    sb.Append(sql[i]);
                    if (sql[i] != '\'') continue;
                    if (i + 1 < sql.Length && sql[i + 1] == '\'') { i++; sb.Append('\''); continue; }
                    break;
                }
            }
            else if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-' || c == '/' && i + 1 < sql.Length && sql[i + 1] == '/')
            {
                while (i < sql.Length && sql[i] != '\n') i++;
                sb.Append('\n');
            }
            else if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                var end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? sql.Length : end + 1;
                sb.Append(' ');
            }
            else sb.Append(c);
        }

        return sb.ToString();
    }

    /// <summary>Statement text with each positional ? replaced by a SQL literal, for display only.</summary>
    public static string Inline(AsaGridStatement s, Func<object?, string> literal)
    {
        var sb = new StringBuilder();
        var i = 0;
        foreach (var ch in s.Sql)
            if (ch == '?' && i < s.Parameters.Count) sb.Append(literal(s.Parameters[i++]));
            else sb.Append(ch);
        return sb.ToString();
    }

    public static AsaGridStatement BuildUpdate(AsaTableRef table, IReadOnlyList<(string Column, object? Value)> set, IReadOnlyList<(string Column, object? Value)> key, int tag)
    {
        var args = new List<object?>();
        var sql = new StringBuilder("UPDATE ").Append(table.Quoted).Append(" SET ");
        sql.Append(string.Join(", ", set.Select(s => { args.Add(s.Value ?? DBNull.Value); return Quote(s.Column) + " = ?"; })));
        sql.Append(" WHERE ").Append(KeyPredicate(key, args));
        return new AsaGridStatement(sql.ToString(), args, tag);
    }

    public static AsaGridStatement BuildInsert(AsaTableRef table, IReadOnlyList<(string Column, object? Value)> values, int tag)
    {
        if (values.Count == 0) return new AsaGridStatement($"INSERT INTO {table.Quoted} DEFAULT VALUES", [], tag);
        var args = values.Select(v => v.Value ?? DBNull.Value).ToList();
        return new AsaGridStatement(
            $"INSERT INTO {table.Quoted} ({string.Join(", ", values.Select(v => Quote(v.Column)))}) VALUES ({string.Join(", ", values.Select(_ => "?"))})", args, tag);
    }

    public static AsaGridStatement BuildDelete(AsaTableRef table, IReadOnlyList<(string Column, object? Value)> key, int tag)
    {
        var args = new List<object?>();
        return new AsaGridStatement($"DELETE FROM {table.Quoted} WHERE {KeyPredicate(key, args)}", args, tag);
    }

    private static string KeyPredicate(IReadOnlyList<(string Column, object? Value)> key, List<object?> args) =>
        string.Join(" AND ", key.Select(k => { args.Add(k.Value ?? DBNull.Value); return Quote(k.Column) + " = ?"; }));

    /// <summary>Reads key / identity / read-only information from the ODBC driver (no catalog queries, so it is version independent).</summary>
    internal static AsaTableInfo ReadTableInfo(OdbcConnection connection, OdbcTransaction? transaction, AsaTableRef table)
    {
        using var cmd = new OdbcCommand($"SELECT * FROM {table.Quoted} WHERE 1 = 0", connection, transaction);
        using var reader = cmd.ExecuteReader(CommandBehavior.KeyInfo | CommandBehavior.SchemaOnly);
        var schema = reader.GetSchemaTable() ?? throw new InvalidOperationException("The driver returned no column information.");
        var cols = new List<AsaColumnInfo>();
        foreach (DataRow r in schema.Rows)
        {
            bool Flag(string name) => schema.Columns.Contains(name) && r[name] is bool b && b;
            var type = schema.Columns.Contains("DataTypeName") ? r["DataTypeName"]?.ToString() ?? "" : "";
            var isText = type.Contains("CHAR", StringComparison.OrdinalIgnoreCase) || type.Contains("TEXT", StringComparison.OrdinalIgnoreCase);
            cols.Add(new AsaColumnInfo(r["ColumnName"].ToString() ?? "", Flag("IsKey"), Flag("IsAutoIncrement"),
                Flag("IsReadOnly") || Flag("IsRowVersion"), !schema.Columns.Contains("AllowDBNull") || r["AllowDBNull"] is not bool nb || nb, isText));
        }

        return new AsaTableInfo(table, cols);
    }
}
