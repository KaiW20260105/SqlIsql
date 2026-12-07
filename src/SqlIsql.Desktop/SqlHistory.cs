using System.IO;
using System.Text.Json;

namespace SqlIsql.Desktop;

public sealed class SqlHistoryEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Identifies the connection the SQL ran on (store PID, SQL Anywhere data source, or SQL Server name).</summary>
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string Sql { get; set; } = "";
    public DateTime LastUsed { get; set; } = DateTime.Now;
    public int Runs { get; set; } = 1;
    /// <summary>Shared entries show up for every connection.</summary>
    public bool Shared { get; set; }
}

/// <summary>Per-connection SQL history kept across sessions, with entries that can be shared with all connections.</summary>
public sealed class SqlHistory
{
    private const int MaxPerConnection = 500;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly string _path;
    private List<SqlHistoryEntry> _items = [];

    public SqlHistory(string path)
    {
        _path = path;
        try
        {
            if (File.Exists(path)) _items = JsonSerializer.Deserialize<List<SqlHistoryEntry>>(File.ReadAllText(path)) ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }
    }

    public void Record(string key, string label, string sql)
    {
        sql = sql.Trim();
        if (sql.Length == 0) return;
        var existing = _items.FirstOrDefault(i => i.Key == key && i.Sql == sql);
        if (existing is not null)
        {
            existing.LastUsed = DateTime.Now;
            existing.Runs++;
            existing.Label = label;
        }
        else
        {
            _items.Add(new SqlHistoryEntry { Key = key, Label = label, Sql = sql });
            var surplus = _items.Where(i => i.Key == key && !i.Shared).OrderByDescending(i => i.LastUsed).Skip(MaxPerConnection).ToList();
            foreach (var s in surplus) _items.Remove(s);
        }

        Save();
    }

    /// <summary>Entries for this connection plus every shared entry, newest first.</summary>
    public List<SqlHistoryEntry> For(string key) =>
        _items.Where(i => i.Key == key || i.Shared).OrderByDescending(i => i.LastUsed).ToList();

    /// <summary>Removes unshared entries not used within <paramref name="days"/> days. Shared entries are kept.</summary>
    public void Purge(int days)
    {
        if (days <= 0) return;
        var cutoff = DateTime.Now.AddDays(-days);
        if (_items.RemoveAll(i => !i.Shared && i.LastUsed < cutoff) > 0) Save();
    }

    public void SetShared(SqlHistoryEntry entry, bool shared)
    {
        entry.Shared = shared;
        Save();
    }

    public void Remove(SqlHistoryEntry entry)
    {
        _items.Remove(entry);
        Save();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(_items, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
