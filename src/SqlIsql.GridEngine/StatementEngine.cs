using System.Data;
using System.Text;
using Microsoft.Data.SqlClient;
using SqlIsql.Connections;
using SqlIsql.Execution;
using SqlIsql.Transactions;

namespace SqlIsql.GridEngine;

/// <summary>Builds one parameterised, keyed statement per row. Fails closed: no safe key => no statement.</summary>
public sealed class StatementBuilder : IStatementBuilder
{
    private static readonly HashSet<string> NotComparable = new(StringComparer.OrdinalIgnoreCase) { "text", "ntext", "image", "xml", "sql_variant" };

    public GridStatement BuildInsert(EditabilityResult editability, IReadOnlyList<ColumnMetadata> columns, int rowKey, IReadOnlyDictionary<int, object?> values)
    {
        RequireEditable(editability);
        var names = new List<string>();
        var markers = new List<string>();
        var ps = new List<GridParameter>();
        foreach (var (ordinal, value) in values.OrderBy(v => v.Key))
        {
            RequireEditableColumn(editability, columns, ordinal);
            var p = "@v" + ps.Count;
            names.Add(Quote(columns[ordinal].Name));
            markers.Add(p);
            ps.Add(Param(p, columns[ordinal], value));
        }
        var sql = names.Count == 0
            ? $"INSERT INTO {TableName(editability)} DEFAULT VALUES"
            : $"INSERT INTO {TableName(editability)} ({string.Join(", ", names)}) VALUES ({string.Join(", ", markers)})";
        return new GridStatement(GridStatementKind.Insert, rowKey, sql, ps);
    }

    public GridStatement BuildUpdate(EditabilityResult editability, IReadOnlyList<ColumnMetadata> columns, int rowKey,
        IReadOnlyList<CellChange> changes, IReadOnlyDictionary<int, object?> originalKeyValues)
    {
        RequireEditable(editability);
        if (changes.Count == 0) throw new InvalidOperationException("No changes to update.");
        var ps = new List<GridParameter>();
        var sets = new List<string>();
        foreach (var ch in changes)
        {
            RequireEditableColumn(editability, columns, ch.ColumnOrdinal);
            var p = "@v" + ps.Count;
            sets.Add($"{Quote(columns[ch.ColumnOrdinal].Name)} = {p}");
            ps.Add(Param(p, columns[ch.ColumnOrdinal], ch.NewValue));
        }

        var where = KeyPredicate(editability, columns, originalKeyValues, ps);
        // Optimistic concurrency: the edited columns must still hold the values the user saw.
        var n = 0;
        foreach (var ch in changes)
        {
            var col = columns[ch.ColumnOrdinal];
            if (NotComparable.Contains(col.SqlTypeName)) continue;
            var p = "@o" + n++;
            ps.Add(Param(p, col, ch.OldValue));
            where.Add($"({Quote(col.Name)} = {p} OR ({Quote(col.Name)} IS NULL AND {p} IS NULL))");
        }
        return new GridStatement(GridStatementKind.Update, rowKey, $"UPDATE {TableName(editability)} SET {string.Join(", ", sets)} WHERE {string.Join(" AND ", where)}", ps);
    }

    public GridStatement BuildDelete(EditabilityResult editability, IReadOnlyList<ColumnMetadata> columns, int rowKey, IReadOnlyDictionary<int, object?> originalKeyValues)
    {
        RequireEditable(editability);
        var ps = new List<GridParameter>();
        var where = KeyPredicate(editability, columns, originalKeyValues, ps);
        return new GridStatement(GridStatementKind.Delete, rowKey, $"DELETE FROM {TableName(editability)} WHERE {string.Join(" AND ", where)}", ps);
    }

    private static List<string> KeyPredicate(EditabilityResult e, IReadOnlyList<ColumnMetadata> columns, IReadOnlyDictionary<int, object?> keyValues, List<GridParameter> ps)
    {
        var where = new List<string>();
        foreach (var keyName in e.Identity!.KeyColumns)
        {
            var col = columns.FirstOrDefault(c => string.Equals(c.Name, keyName, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Key column '{keyName}' is not in the result set.");
            if (!keyValues.TryGetValue(col.Ordinal, out var value) || value is null)
                throw new InvalidOperationException($"No value for key column '{keyName}'; refusing to build an unkeyed statement.");
            var p = "@k" + where.Count;
            where.Add($"{Quote(col.Name)} = {p}");
            ps.Add(Param(p, col, value));
        }
        if (where.Count == 0) throw new InvalidOperationException("No row identity; refusing to build an unkeyed statement.");
        return where;
    }

    private static void RequireEditable(EditabilityResult e)
    {
        if (e.Status != EditabilityStatus.Editable || e.Table is null || e.Identity is null || e.Identity.KeyColumns.Count == 0)
            throw new InvalidOperationException("The result set is read-only: " + (e.Explanation ?? e.Reason.ToString()));
    }

    private static void RequireEditableColumn(EditabilityResult e, IReadOnlyList<ColumnMetadata> columns, int ordinal)
    {
        if (ordinal < 0 || ordinal >= columns.Count || !e.EditableColumnOrdinals.Contains(ordinal))
            throw new InvalidOperationException($"Column {ordinal} is not editable.");
    }

    private static string TableName(EditabilityResult e)
    {
        var t = e.Table!;
        var sb = new StringBuilder();
        if (!string.IsNullOrEmpty(t.Database)) sb.Append(Quote(t.Database)).Append('.');
        return sb.Append(Quote(t.Schema)).Append('.').Append(Quote(t.Table)).ToString();
    }

    internal static string Quote(string identifier) => "[" + identifier.Replace("]", "]]") + "]";

    internal static GridParameter Param(string name, ColumnMetadata col, object? value)
    {
        var type = MapType(col.SqlTypeName);
        int? size = null;
        byte? precision = null, scale = null;
        switch (type)
        {
            case SqlDbType.Char or SqlDbType.VarChar or SqlDbType.NChar or SqlDbType.NVarChar or SqlDbType.Binary or SqlDbType.VarBinary:
                size = col.MaxLength is null or <= 0 or > 8000 ? -1 : col.MaxLength;
                if (type is SqlDbType.NVarChar or SqlDbType.NChar && col.MaxLength is > 4000) size = -1;
                break;
            case SqlDbType.Decimal:
                precision = (byte?)col.Precision;
                scale = (byte?)col.Scale;
                break;
            case SqlDbType.DateTime2 or SqlDbType.Time or SqlDbType.DateTimeOffset:
                scale = (byte?)col.Scale;
                break;
        }
        return new GridParameter(name, type, value, size, precision, scale);
    }

    internal static SqlDbType MapType(string sqlTypeName)
    {
        var n = sqlTypeName.Trim().ToLowerInvariant();
        var paren = n.IndexOf('(');
        if (paren > 0) n = n[..paren];
        return n switch
        {
            "numeric" => SqlDbType.Decimal,
            "timestamp" or "rowversion" => SqlDbType.Timestamp,
            "sql_variant" => SqlDbType.Variant,
            _ when Enum.TryParse<SqlDbType>(n, true, out var t) => t,
            _ => throw new NotSupportedException($"Column type '{sqlTypeName}' cannot be edited.")
        };
    }
}

public sealed class ConcurrencyClassifier : IConcurrencyClassifier
{
    private static readonly HashSet<int> Constraint = [2627, 2601, 547, 515, 8152, 2628, 245, 8114, 220, 232, 8115, 241, 242];

    public ConcurrencyOutcome Classify(GridStatement statement, int affectedRows, Exception? error)
    {
        if (error is SqlException sx)
            return sx.Errors.Cast<SqlError>().Any(e => Constraint.Contains(e.Number)) ? ConcurrencyOutcome.ConstraintViolation : ConcurrencyOutcome.Other;
        if (error is not null) return ConcurrencyOutcome.Other;
        if (affectedRows == statement.ExpectedAffectedRows) return ConcurrencyOutcome.None;
        return affectedRows == 0 && statement.Kind != GridStatementKind.Insert ? ConcurrencyOutcome.RowChangedOrDeleted : ConcurrencyOutcome.Other;
    }
}

/// <summary>Runs statements on the tab's session under a savepoint. Never commits or rolls back the user's transaction.</summary>
public sealed class ApplyCoordinator(ISavepointService savepoints, IConcurrencyClassifier classifier) : IApplyCoordinator
{
    public async Task<ApplyResult> ApplyAsync(ISqlSession session, IReadOnlyList<GridStatement> statements, GridEditOptions options, CancellationToken cancellationToken = default)
    {
        if (statements.Count == 0) return new ApplyResult(true, [], false, null);
        if (statements.Count > options.HardCap)
            return new ApplyResult(false, [], false, $"Too many rows ({statements.Count}); the limit is {options.HardCap}.");

        var overall = savepoints.NewSavepointName();
        await savepoints.SaveAsync(session, overall, cancellationToken).ConfigureAwait(false);

        var outcomes = new List<GridStatementOutcome>();
        var failed = false;
        var rolledBack = false;
        string? message = null;

        foreach (var stmt in statements)
        {
            var own = options.AllOrNothing ? null : savepoints.NewSavepointName();
            if (own is not null) await savepoints.SaveAsync(session, own, cancellationToken).ConfigureAwait(false);

            int affected = 0;
            Exception? error = null;
            try { affected = await ExecuteAsync(session, stmt, cancellationToken).ConfigureAwait(false); }
            catch (SqlException ex) { error = ex; }

            var kind = classifier.Classify(stmt, affected, error);
            if (kind == ConcurrencyOutcome.None)
            {
                outcomes.Add(new GridStatementOutcome(stmt.RowKey, GridRowState.Applied, affected, null));
                continue;
            }

            failed = true;
            var text = error?.Message ?? kind switch
            {
                ConcurrencyOutcome.RowChangedOrDeleted => "The row was changed or deleted by someone else; nothing was updated.",
                _ => $"Expected {stmt.ExpectedAffectedRows} affected row(s) but {affected} were affected."
            };
            outcomes.Add(new GridStatementOutcome(stmt.RowKey, kind == ConcurrencyOutcome.RowChangedOrDeleted ? GridRowState.Conflict : GridRowState.Failed, affected, text));
            message ??= text;

            if (options.AllOrNothing) break;
            rolledBack |= await TryRollbackAsync(session, own!, cancellationToken).ConfigureAwait(false);
        }

        if (failed && options.AllOrNothing)
        {
            rolledBack = await TryRollbackAsync(session, overall, cancellationToken).ConfigureAwait(false);
            // Everything that had been executed was undone, so those rows are still pending, and rows not reached are untouched.
            var done = outcomes.Select(o => o.RowKey).ToHashSet();
            for (var i = 0; i < outcomes.Count; i++)
                if (outcomes[i].ResultingState == GridRowState.Applied)
                    outcomes[i] = outcomes[i] with { ResultingState = PendingState(statements.First(s => s.RowKey == outcomes[i].RowKey)), AffectedRows = 0, ErrorMessage = "Rolled back because another row failed." };
            foreach (var s in statements.Where(s => !done.Contains(s.RowKey)))
                outcomes.Add(new GridStatementOutcome(s.RowKey, PendingState(s), 0, "Not applied."));
            if (!rolledBack) message += " The transaction could not be rolled back to the savepoint; use ROLLBACK.";
        }

        return new ApplyResult(!failed, outcomes, rolledBack, message);
    }

    private static GridRowState PendingState(GridStatement s) => s.Kind switch
    {
        GridStatementKind.Insert => GridRowState.New,
        GridStatementKind.Delete => GridRowState.PendingDelete,
        _ => GridRowState.Modified
    };

    private async Task<bool> TryRollbackAsync(ISqlSession session, string savepoint, CancellationToken ct)
    {
        try { await savepoints.RollbackToAsync(session, savepoint, ct).ConfigureAwait(false); return true; }
        catch (SqlException) { return false; }
    }

    private static async Task<int> ExecuteAsync(ISqlSession session, GridStatement stmt, CancellationToken ct)
    {
        await using var cmd = new SqlCommand(stmt.Sql, session.UnderlyingConnection) { CommandTimeout = 0 };
        foreach (var p in stmt.Parameters)
        {
            var sp = new SqlParameter(p.Name, p.Type) { Value = p.Value ?? DBNull.Value };
            if (p.Size is { } size) sp.Size = size;
            if (p.Precision is { } prec) sp.Precision = prec;
            if (p.Scale is { } sc) sp.Scale = sc;
            cmd.Parameters.Add(sp);
        }
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}

public sealed class BulkUpdatePreviewBuilder(IStatementBuilder statementBuilder) : IBulkUpdatePreviewBuilder
{
    public BulkUpdatePreview Build(EditabilityResult editability, ResultSetData resultSet, BulkUpdateRequest request, GridEditOptions options)
    {
        var names = request.NewValuesByColumn.Keys.Order().Select(c => resultSet.Columns[c].Name).ToList();
        var keys = request.RowKeys.Distinct().ToList();
        if (keys.Count > options.HardCap)
            return new BulkUpdatePreview(keys.Count, names, [], true, true);

        var statements = new List<GridStatement>();
        foreach (var key in keys)
        {
            if (key < 0 || key >= resultSet.Rows.RowCount) throw new ArgumentException($"Unknown row {key}.", nameof(request));
            var changes = request.NewValuesByColumn.OrderBy(p => p.Key)
                .Select(p => new CellChange(key, p.Key, resultSet.Rows.GetValue(key, p.Key), p.Value)).ToList();
            statements.Add(statementBuilder.BuildUpdate(editability, resultSet.Columns, key, changes, KeyValues.For(editability, resultSet, key)));
        }
        return new BulkUpdatePreview(keys.Count, names, statements, keys.Count > options.ConfirmThreshold, false);
    }
}

internal static class KeyValues
{
    public static Dictionary<int, object?> For(EditabilityResult e, ResultSetData rs, int rowKey, Func<int, int, object?>? read = null)
    {
        var map = new Dictionary<int, object?>();
        foreach (var name in e.Identity!.KeyColumns)
        {
            var col = rs.Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Key column '{name}' is not in the result set.");
            map[col.Ordinal] = read is null ? rs.Rows.GetValue(rowKey, col.Ordinal) : read(rowKey, col.Ordinal);
        }
        return map;
    }
}
