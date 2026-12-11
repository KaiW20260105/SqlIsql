using System.Data;
using System.Windows.Controls;
using SqlIsql.Execution;
using SqlIsql.SqlAnywhere;

namespace SqlIsql.Desktop;

/// <summary>What the "Generate" menu needs to know about a result grid. Keys may be empty when the table is unknown.</summary>
public sealed record ScriptContext(string Table, IReadOnlyList<ColumnMetadata> Columns, IReadOnlyList<string> GridNames, IReadOnlyList<string> KeyColumns)
{
    private const string Ident = @"(?:\[[^\]]+\]|""[^""]+""|[A-Za-z_@#][\w@#$]*)";

    private static readonly System.Text.RegularExpressions.Regex AliasedSelect = new(
        $@"^\s*SELECT\s+(?:TOP\s+\d+\s+(?:START\s+AT\s+\d+\s+)?)?(?<list>.+?)\s+FROM\s+(?<t1>{Ident})(?:\s*\.\s*(?<t2>{Ident}))?(?:\s*\.\s*(?<t3>{Ident}))?(?:\s+(?:AS\s+)?(?!(?:WHERE|ORDER)\b){Ident})?(?:\s+(?:WHERE|ORDER)\b.*)?\s*;?\s*$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);

    private static readonly System.Text.RegularExpressions.Regex UnsafeWords = new(
        @"\b(JOIN|UNION|INTERSECT|EXCEPT|GROUP|HAVING|DISTINCT|INTO|OVER|FOR\s+UPDATE)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static string Unq(string id) => id.Length >= 2 && (id[0] == '[' || id[0] == '"') ? id[1..^1] : id;

    /// <summary>The single table behind a result, or null when it is not from exactly one table.</summary>
    public static string? GuessTable(ResultSetData rs)
    {
        if (AsaGridSql.TryGetSingleTable(rs.SourceSql, out _) is { } t) return t.Quoted;
        if (!string.IsNullOrWhiteSpace(rs.SourceSql))
        {
            var clean = AsaGridSql.StripComments(rs.SourceSql);
            var m = AliasedSelect.Match(clean);
            if (m.Success && !UnsafeWords.IsMatch(clean) && !m.Groups["list"].Value.Contains('('))
            {
                var parts = new[] { m.Groups["t1"], m.Groups["t2"], m.Groups["t3"] }.Where(g => g.Success).Select(g => Unq(g.Value)).ToList();
                return new AsaTableRef(parts.Count > 1 ? parts[^2] : null, parts[^1]).Quoted;
            }
        }
        if (rs.Columns.Count == 0 || rs.Columns.Any(c => string.IsNullOrEmpty(c.BaseTable))) return null;
        var b = rs.Columns[0];
        if (rs.Columns.Any(c => c.BaseTable != b.BaseTable || c.BaseSchema != b.BaseSchema)) return null;
        return (string.IsNullOrEmpty(b.BaseSchema) ? "" : AsaGridSql.Quote(b.BaseSchema) + ".") + AsaGridSql.Quote(b.BaseTable!);
    }

    public static ScriptContext? For(string? table, ResultSetData rs, IReadOnlyList<string> gridNames, IReadOnlyList<string> keys) =>
        table is null ? null : new ScriptContext(table, rs.Columns, gridNames, keys);
}

/// <summary>"Generate" context-menu (INSERT / DELETE / UPDATE statements for the selected rows), as in Sybase dbisql.</summary>
public static class ScriptGenerator
{
    public enum Kind { Insert, Delete, Update }

    public static MenuItem Menu(DataGrid grid, ScriptContext? ctx)
    {
        var rows = GridHelper.SelectedRowViews(grid);
        var root = new MenuItem { Header = "Generate", IsEnabled = ctx is not null && rows.Count > 0 };
        if (ctx is null) return root;
        foreach (var (header, kind) in new[] { ("INSERT statement", Kind.Insert), ("DELETE statement", Kind.Delete), ("UPDATE statement", Kind.Update) })
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => GridHelper.SetClipboard(Build(kind, ctx, GridHelper.SelectedRowViews(grid)));
            root.Items.Add(mi);
        }

        return root;
    }

    public static string Build(Kind kind, ScriptContext ctx, IEnumerable<DataRowView> rows)
    {
        var cols = ctx.Columns;
        string Name(int i) => AsaGridSql.Quote(cols[i].Name);
        var keys = Enumerable.Range(0, cols.Count)
            .Where(i => ctx.KeyColumns.Contains(cols[i].Name, StringComparer.OrdinalIgnoreCase)).ToList();
        var writable = Enumerable.Range(0, cols.Count).Where(i => !cols[i].IsIdentity && !cols[i].IsComputed && !cols[i].IsRowVersion).ToList();
        var lines = new List<string>();
        foreach (var row in rows)
        {
            string? Text(int i) => row[ctx.GridNames[i]] as string;
            string Lit(int i) => GridHelper.Literal(Text(i), cols[i].SqlTypeName);
            string Where()
            {
                var w = (keys.Count > 0 ? keys : Enumerable.Range(0, cols.Count).ToList())
                    .Select(i => Lit(i) == "NULL" ? $"{Name(i)} IS NULL" : $"{Name(i)} = {Lit(i)}");
                return string.Join(" AND ", w);
            }

            lines.Add(kind switch
            {
                Kind.Insert => $"INSERT INTO {ctx.Table} ({string.Join(", ", writable.Select(Name))}) VALUES ({string.Join(", ", writable.Select(Lit))});",
                Kind.Delete => $"DELETE FROM {ctx.Table} WHERE {Where()};",
                _ => $"UPDATE {ctx.Table} SET {string.Join(", ", writable.Where(i => !keys.Contains(i)).Select(i => $"{Name(i)} = {Lit(i)}"))} WHERE {Where()};"
            });
        }

        return string.Join(Environment.NewLine, lines);
    }
}
