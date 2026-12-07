using System.Data;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using SqlIsql.Connections;
using SqlIsql.Execution;

namespace SqlIsql.GridEngine;

/// <summary>
/// Decides on an auxiliary connection whether a result set maps to exactly one base table with a reliable key.
/// Anything uncertain is read-only (fail closed).
/// </summary>
public sealed class EditabilityAnalyzer(IAuxiliaryConnectionProvider auxiliaryConnections) : IEditabilityAnalyzer
{
    private static readonly HashSet<string> UnsupportedTypes = new(StringComparer.OrdinalIgnoreCase)
        { "geography", "geometry", "hierarchyid", "sql_variant", "unknown" };

    private sealed record Described(int Ordinal, string Name, string? Database, string? Schema, string? Table, string? SourceColumn,
        bool IsIdentity, bool IsComputed, bool IsUpdateable, string TypeName);

    public async Task<EditabilityResult> AnalyzeAsync(ConnectionProfile profile, ResultSetData resultSet, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(resultSet.SourceSql)) return ReadOnly(ReadOnlyReason.AnalysisFailed, "The source query is not available for this result.");

        var text = SqlTextScanner.StripCommentsAndLiterals(resultSet.SourceSql);
        if (Regex.IsMatch(text, @"\bJOIN\b|\bAPPLY\b", RegexOptions.IgnoreCase)) return ReadOnly(ReadOnlyReason.JoinQuery, "The query combines several tables.");
        if (Regex.IsMatch(text, @"\b(DISTINCT|GROUP\s+BY|UNION|INTERSECT|EXCEPT|PIVOT|UNPIVOT|INTO|OVER)\b", RegexOptions.IgnoreCase)) return ReadOnly(ReadOnlyReason.AggregateOrDistinct, "The query aggregates, de-duplicates or combines rows.");
        if (resultSet.Columns.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != resultSet.Columns.Count)
            return ReadOnly(ReadOnlyReason.AnalysisFailed, "Result columns do not have unique names.");

        try
        {
            await using var conn = await auxiliaryConnections.OpenAsync(profile, cancellationToken).ConfigureAwait(false);
            var described = await DescribeAsync(conn, resultSet.SourceSql, cancellationToken).ConfigureAwait(false);
            if (described.Count != resultSet.Columns.Count || described.Where((d, i) => !string.Equals(d.Name, resultSet.Columns[i].Name, StringComparison.Ordinal)).Any())
                return ReadOnly(ReadOnlyReason.AnalysisFailed, "The result could not be matched to its source query.");

            var sourced = described.Where(d => d.Table is not null).ToList();
            if (sourced.Count == 0) return ReadOnly(ReadOnlyReason.NoSingleBaseTable, "The result does not come from a table.");
            if (sourced.Select(d => (d.Database, d.Schema, d.Table)).Distinct().Count() > 1) return ReadOnly(ReadOnlyReason.JoinQuery, "The result combines several tables.");

            var first = sourced[0];
            var db = first.Database ?? await ScalarAsync<string>(conn, "SELECT DB_NAME()", cancellationToken).ConfigureAwait(false) ?? profile.Database ?? "";
            var table = new TableReference(null, db, first.Schema!, first.Table!);
            var qualified = $"{StatementBuilder.Quote(db)}.{StatementBuilder.Quote(first.Schema!)}.{StatementBuilder.Quote(first.Table!)}";

            var objectType = await ScalarAsync<string>(conn, "SELECT TRIM(o.type) FROM sys.all_objects o WHERE o.object_id = OBJECT_ID(@n)", cancellationToken, ("@n", qualified)).ConfigureAwait(false);
            if (objectType is null) return ReadOnly(ReadOnlyReason.AnalysisFailed, "The base table could not be found.");
            if (objectType != "U") return ReadOnly(ReadOnlyReason.ViewNotUpdatable, "The result comes from a view or other non-table object.");

            var perms = await PermissionsAsync(conn, qualified, cancellationToken).ConfigureAwait(false);
            if (!perms.update && !perms.insert && !perms.delete)
                return ReadOnly(ReadOnlyReason.InsufficientPermissions, "You do not have permission to change this table.", table);

            var resultNames = described.Where(d => d.SourceColumn is not null).ToDictionary(d => d.SourceColumn!, d => d, StringComparer.OrdinalIgnoreCase);
            var identity = await FindIdentityAsync(conn, qualified, resultNames, described, cancellationToken).ConfigureAwait(false);
            if (identity.Reason != ReadOnlyReason.None) return ReadOnly(identity.Reason, identity.Explanation!, table);

            var editable = described
                .Where(d => d.Table is not null && !d.IsIdentity && !d.IsComputed && d.IsUpdateable
                            && !d.TypeName.StartsWith("timestamp", StringComparison.OrdinalIgnoreCase)
                            && !UnsupportedTypes.Contains(BaseType(d.TypeName))
                            && string.Equals(d.SourceColumn, d.Name, StringComparison.OrdinalIgnoreCase))
                .Select(d => d.Ordinal).ToList();

            return new EditabilityResult(EditabilityStatus.Editable, ReadOnlyReason.None, table, identity.Identity, editable, null);
        }
        catch (Exception ex) when (ex is SqlException or ConnectionFailedException or InvalidOperationException)
        {
            return ReadOnly(ReadOnlyReason.AnalysisFailed, "The query could not be analysed: " + ex.Message);
        }
    }

    private static string BaseType(string t)
    {
        var i = t.IndexOf('(');
        return (i > 0 ? t[..i] : t).Trim();
    }

    private static EditabilityResult ReadOnly(ReadOnlyReason reason, string explanation, TableReference? table = null) =>
        new(EditabilityStatus.ReadOnly, reason, table, null, [], explanation);

    private static async Task<List<Described>> DescribeAsync(SqlConnection conn, string sql, CancellationToken ct)
    {
        var list = new List<Described>();
        await using var cmd = new SqlCommand("sys.sp_describe_first_result_set", conn) { CommandType = CommandType.StoredProcedure };
        cmd.Parameters.AddWithValue("@tsql", sql);
        cmd.Parameters.AddWithValue("@params", DBNull.Value);
        cmd.Parameters.AddWithValue("@browse_information_mode", 1);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            if (r.GetBoolean(r.GetOrdinal("is_hidden"))) continue;
            string? S(string n) { var o = r.GetOrdinal(n); return r.IsDBNull(o) ? null : r.GetString(o); }
            bool B(string n) { var o = r.GetOrdinal(n); return !r.IsDBNull(o) && r.GetBoolean(o); }
            list.Add(new Described(r.GetInt32(r.GetOrdinal("column_ordinal")) - 1, S("name") ?? "", S("source_database"), S("source_schema"), S("source_table"),
                S("source_column"), B("is_identity_column"), B("is_computed_column"), B("is_updateable"), S("system_type_name") ?? "unknown"));
        }
        return list.OrderBy(d => d.Ordinal).ToList();
    }

    private static async Task<T?> ScalarAsync<T>(SqlConnection conn, string sql, CancellationToken ct, params (string, object)[] ps)
    {
        await using var cmd = new SqlCommand(sql, conn);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        var v2 = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return v2 is null or DBNull ? default : (T)Convert.ChangeType(v2, typeof(T));
    }

    private static async Task<(bool update, bool insert, bool delete)> PermissionsAsync(SqlConnection conn, string qualified, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("SELECT ISNULL(HAS_PERMS_BY_NAME(@n,'OBJECT','UPDATE'),0), ISNULL(HAS_PERMS_BY_NAME(@n,'OBJECT','INSERT'),0), ISNULL(HAS_PERMS_BY_NAME(@n,'OBJECT','DELETE'),0)", conn);
        cmd.Parameters.AddWithValue("@n", qualified);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await r.ReadAsync(ct).ConfigureAwait(false);
        return (r.GetInt32(0) == 1, r.GetInt32(1) == 1, r.GetInt32(2) == 1);
    }

    private static async Task<(RowIdentity? Identity, ReadOnlyReason Reason, string? Explanation)> FindIdentityAsync(
        SqlConnection conn, string qualified, Dictionary<string, Described> inResult, List<Described> described, CancellationToken ct)
    {
        const string sql = @"
SELECT i.index_id, i.is_primary_key, c.name, c.is_nullable
FROM sys.indexes i
JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0
JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
WHERE i.object_id = OBJECT_ID(@n) AND (i.is_primary_key = 1 OR i.is_unique = 1) AND i.has_filter = 0 AND i.is_disabled = 0
ORDER BY CASE WHEN i.is_primary_key = 1 THEN 0 ELSE 1 END, i.index_id, ic.key_ordinal";
        var indexes = new Dictionary<int, (bool pk, List<(string name, bool nullable)> cols)>();
        await using (var cmd = new SqlCommand(sql, conn))
        {
            cmd.Parameters.AddWithValue("@n", qualified);
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var id = r.GetInt32(0);
                if (!indexes.TryGetValue(id, out var e)) indexes[id] = e = (r.GetBoolean(1), []);
                e.cols.Add((r.GetString(2), r.GetBoolean(3)));
            }
        }

        foreach (var (_, idx) in indexes)
        {
            if (idx.cols.Any(c => c.nullable) || !idx.cols.All(c => inResult.ContainsKey(c.name))) continue;
            return (new RowIdentity(idx.pk ? RowIdentityKind.PrimaryKey : RowIdentityKind.UniqueKey, idx.cols.Select(c => c.name).ToList()), ReadOnlyReason.None, null);
        }

        var rowVersion = described.FirstOrDefault(d => d.TypeName.StartsWith("timestamp", StringComparison.OrdinalIgnoreCase) && d.SourceColumn is not null);
        if (rowVersion is not null)
            return (new RowIdentity(RowIdentityKind.RowVersion, [rowVersion.SourceColumn!]), ReadOnlyReason.None, null);

        return indexes.Count > 0
            ? (null, ReadOnlyReason.KeyColumnsNotInResult, "Include all primary-key (or unique-key) columns in the SELECT to edit this result.")
            : (null, ReadOnlyReason.NoReliableKey, "The table has no primary key or unique key, so rows cannot be identified safely.");
    }
}
