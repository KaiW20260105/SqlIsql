using SqlIsql.Execution;

namespace SqlIsql.GridEngine;

internal static class ValueComparer
{
    public static bool AreEqual(object? a, object? b)
    {
        if (a is null || a is DBNull) return b is null or DBNull;
        if (b is null || b is DBNull) return false;
        if (a is byte[] x && b is byte[] y) return x.AsSpan().SequenceEqual(y);
        return a.Equals(b);
    }
}

/// <summary>
/// Tracks unsaved grid edits for one result set. Rows are identified by a stable key: the original row index
/// for existing rows and a higher number for new rows, so selection and edits survive sorting and filtering.
/// </summary>
public sealed class ChangeSet : IChangeSet
{
    private enum Kind { Modified, New, Delete }

    private sealed class Entry(Kind kind)
    {
        public Kind Kind { get; set; } = kind;
        public Dictionary<int, object?> Values { get; } = new();
        public GridRowState? Flag { get; set; }
    }

    private ResultSetData _source;
    private readonly Dictionary<int, Entry> _entries = new();
    private readonly Dictionary<int, Dictionary<int, object?>> _applied = new();
    private IReadOnlySet<int>? _editable;
    private int _nextKey;

    public ChangeSet(ResultSetData source)
    {
        _source = source;
        _nextKey = source.Rows.RowCount;
    }

    public event EventHandler? Changed;

    public ChangeCounts Counts => new(
        Pending().Count(e => e.Kind == Kind.Modified),
        Pending().Count(e => e.Kind == Kind.New),
        Pending().Count(e => e.Kind == Kind.Delete));

    public bool HasUnsavedEdits => Pending().Any();

    public IReadOnlyList<int> PendingRowKeys => _entries.Where(p => p.Value.Flag != GridRowState.Applied).Select(p => p.Key).Order().ToList();

    public GridRowState GetRowState(int rowKey)
    {
        if (!_entries.TryGetValue(rowKey, out var e)) return GridRowState.Clean;
        if (e.Flag is { } f) return f;
        return e.Kind switch { Kind.Modified => GridRowState.Modified, Kind.New => GridRowState.New, _ => GridRowState.PendingDelete };
    }

    public object? GetOriginalValue(int rowKey, int columnOrdinal)
    {
        if (rowKey >= _source.Rows.RowCount) return null;
        return _applied.TryGetValue(rowKey, out var o) && o.TryGetValue(columnOrdinal, out var v) ? v : _source.Rows.GetValue(rowKey, columnOrdinal);
    }

    public object? GetValue(int rowKey, int columnOrdinal)
    {
        if (_entries.TryGetValue(rowKey, out var e) && e.Kind != Kind.Delete && e.Values.TryGetValue(columnOrdinal, out var v)) return v;
        return GetOriginalValue(rowKey, columnOrdinal);
    }

    /// <summary>Values explicitly set on a new row (unset columns get their database default).</summary>
    public IReadOnlyDictionary<int, object?> GetNewRowValues(int rowKey) =>
        _entries.TryGetValue(rowKey, out var e) && e.Kind == Kind.New ? new Dictionary<int, object?>(e.Values) : new Dictionary<int, object?>();

    public void EditCell(int rowKey, int columnOrdinal, object? newValue)
    {
        CheckColumn(columnOrdinal);
        if (rowKey >= _source.Rows.RowCount)
        {
            if (!_entries.TryGetValue(rowKey, out var n) || n.Kind != Kind.New) throw new ArgumentException("Unknown row.", nameof(rowKey));
            n.Values[columnOrdinal] = newValue;
        }
        else
        {
            if (rowKey < 0) throw new ArgumentOutOfRangeException(nameof(rowKey));
            if (_entries.TryGetValue(rowKey, out var existing) && existing.Kind == Kind.Delete)
                throw new InvalidOperationException("The row is marked for deletion; revert it before editing.");
            var entry = existing ?? new Entry(Kind.Modified);
            if (ValueComparer.AreEqual(GetOriginalValue(rowKey, columnOrdinal), newValue)) entry.Values.Remove(columnOrdinal);
            else entry.Values[columnOrdinal] = newValue;
            if (entry.Values.Count == 0) _entries.Remove(rowKey);
            else { entry.Flag = null; _entries[rowKey] = entry; }
        }
        OnChanged();
    }

    public int AddNewRow(IReadOnlyDictionary<int, object?>? initialValues = null)
    {
        var key = _nextKey++;
        var e = new Entry(Kind.New);
        if (initialValues is not null)
            foreach (var (col, v) in initialValues) { CheckColumn(col); e.Values[col] = v; }
        _entries[key] = e;
        OnChanged();
        return key;
    }

    public int DuplicateRow(int rowKey)
    {
        if (_entries.TryGetValue(rowKey, out var src) && src.Kind == Kind.Delete)
            throw new InvalidOperationException("A row marked for deletion cannot be duplicated.");
        var values = new Dictionary<int, object?>();
        for (var c = 0; c < _source.Columns.Count; c++)
        {
            var meta = _source.Columns[c];
            var allowed = _editable?.Contains(c) ?? !(meta.IsIdentity || meta.IsComputed || meta.IsRowVersion);
            if (allowed) values[c] = GetValue(rowKey, c);
        }
        return AddNewRow(values);
    }

    public void MarkForDelete(IReadOnlyCollection<int> rowKeys)
    {
        foreach (var key in rowKeys)
        {
            if (_entries.TryGetValue(key, out var e) && e.Kind == Kind.New) { _entries.Remove(key); continue; }
            if (key < 0 || key >= _source.Rows.RowCount) throw new ArgumentException($"Unknown row {key}.", nameof(rowKeys));
            _entries[key] = new Entry(Kind.Delete);
        }
        OnChanged();
    }

    public void RevertRows(IReadOnlyCollection<int> rowKeys)
    {
        foreach (var key in rowKeys) _entries.Remove(key);
        OnChanged();
    }

    public void RevertAll()
    {
        _entries.Clear();
        OnChanged();
    }

    public IReadOnlyList<CellChange> GetCellChanges(int rowKey)
    {
        if (!_entries.TryGetValue(rowKey, out var e) || e.Kind != Kind.Modified) return [];
        return e.Values.OrderBy(p => p.Key).Select(p => new CellChange(rowKey, p.Key, GetOriginalValue(rowKey, p.Key), p.Value)).ToList();
    }

    public void MarkApplied(int rowKey)
    {
        if (!_entries.TryGetValue(rowKey, out var e)) return;
        switch (e.Kind)
        {
            case Kind.Modified:
                if (!_applied.TryGetValue(rowKey, out var overlay)) _applied[rowKey] = overlay = new();
                foreach (var (c, v) in e.Values) overlay[c] = v;
                _entries.Remove(rowKey);
                break;
            default:
                e.Flag = GridRowState.Applied;
                break;
        }
        OnChanged();
    }

    public void SetRowState(int rowKey, GridRowState state)
    {
        if (state is not (GridRowState.Conflict or GridRowState.Failed)) throw new ArgumentException("Only Conflict or Failed can be set.", nameof(state));
        if (_entries.TryGetValue(rowKey, out var e)) { e.Flag = state; OnChanged(); }
    }

    public void ConfigureEditableColumns(IReadOnlySet<int> editableColumnOrdinals) => _editable = editableColumnOrdinals;

    public void ReplaceBaseline(ResultSetData refreshed)
    {
        _source = refreshed;
        _applied.Clear();
        var floor = refreshed.Rows.RowCount;
        if (_nextKey < floor) _nextKey = floor;
        OnChanged();
    }

    private IEnumerable<Entry> Pending() => _entries.Values.Where(e => e.Flag != GridRowState.Applied);

    private void CheckColumn(int ordinal)
    {
        if (ordinal < 0 || ordinal >= _source.Columns.Count) throw new ArgumentOutOfRangeException(nameof(ordinal));
        if (_editable is not null && !_editable.Contains(ordinal)) throw new InvalidOperationException($"Column '{_source.Columns[ordinal].Name}' is not editable.");
    }

    private void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);
}

public sealed class RefreshRebaser : IRefreshRebaser
{
    public RebaseResult Rebase(IChangeSet changes, ResultSetData refreshed)
    {
        var preserved = 0;
        var conflicts = new List<int>();
        foreach (var key in changes.PendingRowKeys)
        {
            var state = changes.GetRowState(key);
            if (state == GridRowState.New) { preserved++; continue; }
            var same = key < refreshed.Rows.RowCount;
            for (var c = 0; same && c < refreshed.Columns.Count; c++)
                same = ValueComparer.AreEqual(changes.GetOriginalValue(key, c), refreshed.Rows.GetValue(key, c));
            if (same) preserved++;
            else { conflicts.Add(key); changes.SetRowState(key, GridRowState.Conflict); }
        }
        changes.ReplaceBaseline(refreshed);
        return new RebaseResult(preserved, conflicts.Count, conflicts);
    }
}
