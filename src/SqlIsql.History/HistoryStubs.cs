namespace SqlIsql.History;

public sealed record HistoryEntry(
    long Id,
    DateTimeOffset ExecutedAt,
    string Server,
    string Database,
    string? UserName,
    string SqlText,
    bool Succeeded,
    TimeSpan Duration,
    long? RowCount,
    bool IsRedacted);

public sealed record HistoryQuery(
    string? Text = null,
    string? Server = null,
    string? Database = null,
    DateTimeOffset? From = null,
    DateTimeOffset? To = null,
    bool? Succeeded = null,
    int Skip = 0,
    int Take = 100);

public enum SensitiveHistoryMode
{
    StoreAsIs,
    RedactLiterals,
    DoNotRecord
}

public sealed record HistoryRetentionSettings(
    int? MaxEntries = 10_000,
    TimeSpan? MaxAge = null,
    bool Enabled = true,
    SensitiveHistoryMode SensitiveMode = SensitiveHistoryMode.StoreAsIs);

public interface IHistoryRecorder
{
    Task RecordAsync(HistoryEntry entry, CancellationToken cancellationToken = default);
}

public interface IHistoryRepository
{
    Task AddAsync(HistoryEntry entry, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HistoryEntry>> QueryAsync(HistoryQuery query, CancellationToken cancellationToken = default);
    Task DeleteAsync(IReadOnlyCollection<long> ids, CancellationToken cancellationToken = default);
    Task ClearAsync(CancellationToken cancellationToken = default);
}

public interface IHistorySearchService
{
    Task<IReadOnlyList<HistoryEntry>> SearchAsync(string text, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HistoryEntry>> FilterAsync(HistoryQuery query, CancellationToken cancellationToken = default);
}

public interface IHistoryReopenService
{
    /// <summary>Returns the SQL text to load into an editor tab. Never executes it.</summary>
    Task<string?> GetSqlForReopenAsync(long entryId, CancellationToken cancellationToken = default);
}

public interface IHistoryRetentionService
{
    HistoryRetentionSettings Current { get; }
    Task UpdateAsync(HistoryRetentionSettings settings, CancellationToken cancellationToken = default);
    Task ApplyRetentionAsync(CancellationToken cancellationToken = default);
}

public interface ISensitiveSqlRedactor
{
    string Redact(string sql);
    bool ContainsSensitiveContent(string sql);
}

// Step 4 (STUBS) placeholders: no persistence or behaviour is implemented.

public sealed class HistoryRecorder(IHistoryRepository repository, IHistoryRetentionService retention, ISensitiveSqlRedactor redactor) : IHistoryRecorder
{
    public Task RecordAsync(HistoryEntry entry, CancellationToken cancellationToken = default) => throw new NotImplementedException();
}

public sealed class SqliteHistoryRepository : IHistoryRepository
{
    public Task AddAsync(HistoryEntry entry, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    public Task<IReadOnlyList<HistoryEntry>> QueryAsync(HistoryQuery query, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    public Task DeleteAsync(IReadOnlyCollection<long> ids, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    public Task ClearAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
}

public sealed class HistorySearchService(IHistoryRepository repository) : IHistorySearchService
{
    public Task<IReadOnlyList<HistoryEntry>> SearchAsync(string text, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    public Task<IReadOnlyList<HistoryEntry>> FilterAsync(HistoryQuery query, CancellationToken cancellationToken = default) => throw new NotImplementedException();
}

public sealed class HistoryReopenService(IHistoryRepository repository) : IHistoryReopenService
{
    public Task<string?> GetSqlForReopenAsync(long entryId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
}

public sealed class HistoryRetentionService(IHistoryRepository repository) : IHistoryRetentionService
{
    public HistoryRetentionSettings Current => throw new NotImplementedException();
    public Task UpdateAsync(HistoryRetentionSettings settings, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    public Task ApplyRetentionAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
}

public sealed class SensitiveSqlRedactor : ISensitiveSqlRedactor
{
    public string Redact(string sql) => throw new NotImplementedException();
    public bool ContainsSensitiveContent(string sql) => throw new NotImplementedException();
}
