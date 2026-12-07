using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace SqlIsql.Desktop;

public enum ShareScope { None, Me, Everyone }

public sealed class SqlHistoryEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Identifies the connection the SQL ran on (store PID, SQL Anywhere data source, or SQL Server name).</summary>
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string Sql { get; set; } = "";
    public DateTime LastUsed { get; set; } = DateTime.Now;
    public int Runs { get; set; } = 1;
    /// <summary>Shared entries show up for every connection of this user (and for all users when <see cref="Everyone"/>).</summary>
    public bool Shared { get; set; }
    /// <summary>Visible to every Windows user (stored in the machine-wide store).</summary>
    public bool Everyone { get; set; }
    /// <summary>Windows user that shared the entry with everyone.</summary>
    public string? SharedBy { get; set; }
    /// <summary>Duration and row counts of the most recent run.</summary>
    public long? LastDurationMs { get; set; }
    public long? LastRowsReturned { get; set; }
    public long? LastRowsAffected { get; set; }
}

/// <summary>
/// Per-connection SQL history kept across sessions. Personal entries live in the user's profile; shared entries live
/// in a machine-wide store (under ProgramData) that every Windows user on the machine can read and write.
/// </summary>
public sealed class SqlHistory
{
    private const int MaxPerConnection = 500;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private const string MutexName = @"Global\SqlIsqlSharedSql";

    private readonly string _path;
    private readonly string _sharedPath;
    private List<SqlHistoryEntry> _items = [];

    public static string UserName { get; } = Environment.UserName;

    public static string DefaultSharedPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SqlIsql", "shared-sql.json");

    public SqlHistory(string path, string? sharedPath = null)
    {
        _path = path;
        _sharedPath = sharedPath ?? DefaultSharedPath;
        _items = Load(path);

    }

    public SqlHistoryEntry? Record(string key, string label, string sql)
    {
        sql = sql.Trim();
        if (sql.Length == 0) return null;
        var existing = _items.FirstOrDefault(i => i.Key == key && i.Sql == sql);
        if (existing is not null)
        {
            existing.LastUsed = DateTime.Now;
            existing.Runs++;
            existing.Label = label;
        }
        else
        {
            existing = new SqlHistoryEntry { Key = key, Label = label, Sql = sql };
            _items.Add(existing);
            var surplus = _items.Where(i => i.Key == key && !i.Shared).OrderByDescending(i => i.LastUsed).Skip(MaxPerConnection).ToList();
            foreach (var s in surplus) _items.Remove(s);
        }

        Save();
        return existing;
    }

    /// <summary>Stores how long the latest run took and how many rows it returned / affected.</summary>
    public void SetStats(SqlHistoryEntry entry, long durationMs, long rowsReturned, long rowsAffected)
    {
        entry.LastDurationMs = durationMs;
        entry.LastRowsReturned = rowsReturned;
        entry.LastRowsAffected = rowsAffected;
        Save();
    }

    /// <summary>Entries for this connection plus every shared entry (from all users), newest first.</summary>
    public List<SqlHistoryEntry> For(string key) =>
        _items.Where(i => i.Key == key || i.Shared).Concat(Load(_sharedPath).Select(s => { s.Shared = true; s.Everyone = true; return s; }))
            .OrderByDescending(i => i.LastUsed).ToList();

    /// <summary>Removes personal entries not used within <paramref name="days"/> days. Shared entries are kept.</summary>
    public void Purge(int days)
    {
        if (days <= 0) return;
        var cutoff = DateTime.Now.AddDays(-days);
        if (_items.RemoveAll(i => !i.Shared && i.LastUsed < cutoff) > 0) Save();
    }

    /// <summary>True when the current Windows user may change or delete the entry.</summary>
    public static bool CanModify(SqlHistoryEntry entry) =>
        !entry.Everyone || string.IsNullOrEmpty(entry.SharedBy) || string.Equals(entry.SharedBy, UserName, StringComparison.OrdinalIgnoreCase);

    public static ShareScope ScopeOf(SqlHistoryEntry entry) => entry.Everyone ? ShareScope.Everyone : entry.Shared ? ShareScope.Me : ShareScope.None;

    /// <summary>Changes who can see the entry. Returns false when the common store could not be updated.</summary>
    public bool SetScope(SqlHistoryEntry entry, ShareScope scope)
    {
        if (!CanModify(entry)) return false;
        var current = ScopeOf(entry);
        if (scope == current) return true;
        if (scope == ShareScope.Everyone)
        {
            var copy = new SqlHistoryEntry
            {
                Id = entry.Id, Key = entry.Key, Label = entry.Label, Sql = entry.Sql, LastUsed = entry.LastUsed, Runs = entry.Runs,
                Shared = true, Everyone = true, SharedBy = UserName, LastDurationMs = entry.LastDurationMs, LastRowsReturned = entry.LastRowsReturned, LastRowsAffected = entry.LastRowsAffected
            };
            if (!UpdateShared(list => { list.RemoveAll(s => s.Id == copy.Id); list.Add(copy); })) return false;
            _items.Remove(entry);
            Save();
            return true;
        }

        if (current == ShareScope.Everyone)
        {
            if (!UpdateShared(list => list.RemoveAll(s => s.Id == entry.Id))) return false;
            _items.Add(entry);
        }

        entry.Everyone = false;
        entry.SharedBy = null;
        entry.Shared = scope == ShareScope.Me;
        Save();
        return true;
    }

    public bool Remove(SqlHistoryEntry entry)
    {
        if (!CanModify(entry)) return false;
        if (entry.Everyone) return UpdateShared(list => list.RemoveAll(s => s.Id == entry.Id));
        _items.Remove(entry);
        Save();
        return true;
    }
    private static List<SqlHistoryEntry> Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                return JsonSerializer.Deserialize<List<SqlHistoryEntry>>(fs) ?? [];
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }

        return [];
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

    /// <summary>Read-modify-write of the machine-wide store, serialized across processes and users.</summary>
    private bool UpdateShared(Action<List<SqlHistoryEntry>> change)
    {
        Mutex? mutex = null;
        var owned = false;
        try
        {
            try { mutex = new Mutex(false, MutexName); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { }
            try { owned = mutex?.WaitOne(TimeSpan.FromSeconds(5)) ?? true; }
            catch (AbandonedMutexException) { owned = true; }
            if (!owned) return false;

            EnsureSharedFolder();
            var list = Load(_sharedPath);
            change(list);
            File.WriteAllText(_sharedPath, JsonSerializer.Serialize(list, Json));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            if (owned) mutex?.ReleaseMutex();
            mutex?.Dispose();
        }
    }

    /// <summary>Creates the common folder, giving every local user modify rights and administrators full control.</summary>
    private void EnsureSharedFolder()
    {
        var dir = Path.GetDirectoryName(_sharedPath)!;
        if (Directory.Exists(dir)) return;
        var info = Directory.CreateDirectory(dir);
        try
        {
            var security = info.GetAccessControl();
            var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.Modify, inherit, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            info.SetAccessControl(security);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or InvalidOperationException)
        {
        }
    }
}
