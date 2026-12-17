using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SqlIsql.Desktop;

/// <summary>One statement that was run on a connection (execution history).</summary>
public sealed class SqlHistoryEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Identifies the connection the SQL ran on (store PID, SQL Anywhere data source, or SQL Server name).</summary>
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>Database the SQL ran against (when known).</summary>
    public string? Database { get; set; }

    /// <summary>"Sybase" (SQL Anywhere) or "SQL Server".</summary>
    public string? Platform { get; set; }
    public string Sql { get; set; } = "";
    public DateTime LastUsed { get; set; } = DateTime.Now;
    public int Runs { get; set; } = 1;
    /// <summary>Duration and row counts of the most recent run.</summary>
    public long? LastDurationMs { get; set; }
    public long? LastRowsReturned { get; set; }
    public long? LastRowsAffected { get; set; }

    // Read from older files only; migrated into bookmarks on load and never written back.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Shared { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Bookmarked { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Description { get; set; }
}

/// <summary>A reusable script stored on its own, independent of the execution history.</summary>
public sealed class SqlBookmark
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Sql { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>The connection the script was copied from.</summary>
    public string Label { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.Now;
    /// <summary>Visible to every Windows user (stored in the machine-wide store).</summary>
    public bool Everyone { get; set; }
    /// <summary>Windows user that shared the script with everyone.</summary>
    public string? SharedBy { get; set; }
}

/// <summary>
/// Execution history per connection (expires) and a separate list of bookmarked scripts (never expires). Personal data
/// lives in the user's profile; scripts shared with everyone live in a machine-wide store (under ProgramData) that every
/// Windows user can read, but only the user who shared a script may change or delete it.
/// </summary>
public sealed class SqlHistory
{
    private const int MaxPerConnection = 500;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private const string MutexName = @"Global\SqlIsqlSharedSql";

    private readonly string _path;
    private readonly string _bookmarksPath;
    private readonly string _sharedPath;
    private readonly List<SqlHistoryEntry> _items;
    private readonly List<SqlBookmark> _bookmarks;

    public static string UserName { get; } = Environment.UserName;

    public static string DefaultSharedPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SqlIsql", "shared-sql.json");

    public SqlHistory(string path, string? sharedPath = null, string? bookmarksPath = null)
    {
        _path = path;
        _sharedPath = sharedPath ?? DefaultSharedPath;
        _bookmarksPath = bookmarksPath ?? Path.Combine(Path.GetDirectoryName(path)!, "sql-bookmarks.json");
        _items = LoadList<SqlHistoryEntry>(path);
        _bookmarks = LoadList<SqlBookmark>(_bookmarksPath);
        MigrateLegacy();
    }

    /// <summary>Older versions flagged history entries as bookmarked/shared; those become separate bookmarks.</summary>
    private void MigrateLegacy()
    {
        var legacy = _items.Where(i => i.Shared || i.Bookmarked || !string.IsNullOrEmpty(i.Description)).ToList();
        if (legacy.Count == 0) return;
        foreach (var i in legacy)
        {
            if (_bookmarks.All(b => b.Id != i.Id))
                _bookmarks.Add(new SqlBookmark { Id = i.Id, Sql = i.Sql, Description = i.Description ?? "", Label = i.Label, Created = i.LastUsed });
            i.Shared = false;
            i.Bookmarked = false;
            i.Description = null;
        }

        Save();
        SaveBookmarks();
    }

    // ----- Execution history -----

    public SqlHistoryEntry? Record(string key, string label, string sql, string? database = null, string? platform = null)
    {
        sql = sql.Trim();
        if (sql.Length == 0) return null;
        var existing = _items.FirstOrDefault(i => i.Key == key && i.Sql == sql);
        if (existing is not null)
        {
            existing.LastUsed = DateTime.Now;
            existing.Runs++;
            existing.Label = label;
            existing.Database = database;
            existing.Platform = platform ?? existing.Platform;
        }
        else
        {
            existing = new SqlHistoryEntry { Key = key, Label = label, Sql = sql, Database = database, Platform = platform };
            _items.Add(existing);
            var surplus = _items.Where(i => i.Key == key).OrderByDescending(i => i.LastUsed).Skip(MaxPerConnection).ToList();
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

    /// <summary>What ran on this connection, newest first.</summary>
    public List<SqlHistoryEntry> For(string key) => _items.Where(i => i.Key == key).OrderByDescending(i => i.LastUsed).ToList();

    /// <summary>Everything the current Windows user ran on this machine, on any connection, newest first.</summary>
    public List<SqlHistoryEntry> All() => _items.OrderByDescending(i => i.LastUsed).ToList();

    /// <summary>Removes history not used within <paramref name="days"/> days. Bookmarks are never removed.</summary>
    public void Purge(int days)
    {
        if (days <= 0) return;
        var cutoff = DateTime.Now.AddDays(-days);
        if (_items.RemoveAll(i => i.LastUsed < cutoff) > 0) Save();
    }

    public void Remove(SqlHistoryEntry entry)
    {
        if (_items.Remove(entry)) Save();
    }

    // ----- Bookmarks -----

    /// <summary>Own bookmarks plus every script shared by any user, newest first.</summary>
    public List<SqlBookmark> Bookmarks() =>
        _bookmarks.Concat(LoadList<SqlBookmark>(_sharedPath).Select(s => { s.Everyone = true; return s; }))
            .OrderByDescending(b => b.Created).ToList();

    /// <summary>Copies a script into the bookmarks (an identical personal bookmark is reused).</summary>
    public SqlBookmark? AddBookmark(string sql, string label, string description = "")
    {
        sql = sql.Trim();
        if (sql.Length == 0) return null;
        var existing = _bookmarks.FirstOrDefault(b => b.Sql == sql);
        if (existing is not null) return existing;
        existing = new SqlBookmark { Sql = sql, Label = label, Description = description.Trim() };
        _bookmarks.Add(existing);
        SaveBookmarks();
        return existing;
    }

    /// <summary>True when the current Windows user may change or delete the bookmark.</summary>
    public static bool CanModify(SqlBookmark b) =>
        !b.Everyone || string.IsNullOrEmpty(b.SharedBy) || string.Equals(b.SharedBy, UserName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Shares the bookmark with every Windows user (read-only for them) or makes it private again. False when not allowed or the common store could not be updated.</summary>
    public bool SetShared(SqlBookmark b, bool shared)
    {
        if (!CanModify(b)) return false;
        if (shared == b.Everyone) return true;
        if (shared)
        {
            var copy = new SqlBookmark { Id = b.Id, Sql = b.Sql, Description = b.Description, Label = b.Label, Created = b.Created, Everyone = true, SharedBy = UserName };
            if (!UpdateShared(list => { list.RemoveAll(s => s.Id == copy.Id); list.Add(copy); })) return false;
            _bookmarks.Remove(b);
        }
        else
        {
            if (!UpdateShared(list => list.RemoveAll(s => s.Id == b.Id))) return false;
            b.Everyone = false;
            b.SharedBy = null;
            _bookmarks.Add(b);
        }

        SaveBookmarks();
        return true;
    }

    public bool SetSql(SqlBookmark b, string sql)
    {
        if (!CanModify(b)) return false;
        sql = sql.Trim();
        if (sql.Length == 0) return false;
        if (b.Everyone)
        {
            if (!UpdateShared(list => { foreach (var s in list.Where(s => s.Id == b.Id)) s.Sql = sql; })) return false;
            b.Sql = sql;
            return true;
        }

        b.Sql = sql;
        SaveBookmarks();
        return true;
    }

    public bool SetDescription(SqlBookmark b, string description)
    {
        if (!CanModify(b)) return false;
        description = description.Trim();
        if (b.Everyone)
        {
            if (!UpdateShared(list => { foreach (var s in list.Where(s => s.Id == b.Id)) s.Description = description; })) return false;
            b.Description = description;
            return true;
        }

        b.Description = description;
        SaveBookmarks();
        return true;
    }

    public bool RemoveBookmark(SqlBookmark b)
    {
        if (!CanModify(b)) return false;
        if (b.Everyone) return UpdateShared(list => list.RemoveAll(s => s.Id == b.Id));
        _bookmarks.Remove(b);
        SaveBookmarks();
        return true;
    }

    // ----- Storage -----

    private static List<T> LoadList<T>(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                return JsonSerializer.Deserialize<List<T>>(fs) ?? [];
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }

        return [];
    }

    private void Save() => SaveList(_path, _items);

    private void SaveBookmarks() => SaveList(_bookmarksPath, _bookmarks);

    private static void SaveList<T>(string path, List<T> list)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(list, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Read-modify-write of the machine-wide store, serialized across processes and users.</summary>
    private bool UpdateShared(Action<List<SqlBookmark>> change)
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
            var list = LoadList<SqlBookmark>(_sharedPath);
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
