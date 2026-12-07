namespace SqlIsql.Testing;

/// <summary>Uniquely named table in the private test database, dropped on dispose.</summary>
public sealed class TempTable : IDisposable
{
    public string Name { get; } = "e2e_" + Guid.NewGuid().ToString("N")[..10];

    public TempTable(string columns = "id INT IDENTITY(1,1) PRIMARY KEY, name NVARCHAR(50) NULL, qty INT NULL", string? seed = null)
    {
        TestDatabase.RequireAvailable();
        TestDatabase.Exec($"CREATE TABLE {Name} ({columns})");
        if (seed is not null) TestDatabase.Exec(seed.Replace("{t}", Name));
    }

    public static long Count(string table, string where = "1=1") => TestDatabase.Scalar<long>($"SELECT COUNT_BIG(*) FROM {table} WHERE {where}");
    public void Dispose() => TestDatabase.Exec($"DROP TABLE IF EXISTS {Name}");
    public override string ToString() => Name;
}
