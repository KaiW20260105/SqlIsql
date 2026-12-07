using System.IO;
using System.Text.Json;

namespace SqlIsql.Desktop;

/// <summary>One connection: when it was opened and closed, who made it, and (when known) which store PID it belongs to.</summary>
public sealed record ConnectionLogEntry(
    Guid Id, DateTimeOffset ConnectedAt, DateTimeOffset? DisconnectedAt, string OsUser, string DbLogin,
    string DbType, string Server, string? Database, string? Pid, string? StoreName)
{
    public TimeSpan? Duration => DisconnectedAt - ConnectedAt;
}

/// <summary>
/// Append-only connection history (one JSON line per event) stored next to the user settings.
/// Never contains passwords. A connection without a close event ended abnormally or is still open.
/// </summary>
public sealed class ConnectionLog(string path)
{
    private readonly object _gate = new();

    private sealed class Line
    {
        public string Kind { get; set; } = "";
        public Guid Id { get; set; }
        public DateTimeOffset At { get; set; }
        public string? OsUser { get; set; }
        public string? DbLogin { get; set; }
        public string? DbType { get; set; }
        public string? Server { get; set; }
        public string? Database { get; set; }
        public string? Pid { get; set; }
        public string? StoreName { get; set; }
    }

    public static string CurrentOsUser => $"{Environment.UserDomainName}\\{Environment.UserName}";

    public Guid Opened(string dbLogin, string dbType, string server, string? database, string? pid, string? storeName, DateTimeOffset? at = null)
    {
        var id = Guid.NewGuid();
        Append(new Line
        {
            Kind = "open", Id = id, At = at ?? DateTimeOffset.Now, OsUser = CurrentOsUser, DbLogin = dbLogin,
            DbType = dbType, Server = server, Database = database, Pid = pid, StoreName = storeName
        });
        return id;
    }

    public void Closed(Guid id, DateTimeOffset? at = null) => Append(new Line { Kind = "close", Id = id, At = at ?? DateTimeOffset.Now });

    public List<ConnectionLogEntry> Read()
    {
        var open = new Dictionary<Guid, Line>();
        var closed = new Dictionary<Guid, DateTimeOffset>();
        var order = new List<Guid>();
        try
        {
            if (!File.Exists(path)) return [];
            string[] lines;
            lock (_gate) lines = File.ReadAllLines(path);
            foreach (var text in lines)
            {
                Line? l;
                try { l = JsonSerializer.Deserialize<Line>(text); }
                catch (JsonException) { continue; }
                if (l is null) continue;
                if (l.Kind == "open" && open.TryAdd(l.Id, l)) order.Add(l.Id);
                else if (l.Kind == "close") closed.TryAdd(l.Id, l.At);
            }
        }
        catch (IOException)
        {
            return [];
        }

        return order.Select(id =>
        {
            var o = open[id];
            return new ConnectionLogEntry(id, o.At, closed.TryGetValue(id, out var c) ? c : null, o.OsUser ?? "", o.DbLogin ?? "",
                o.DbType ?? "", o.Server ?? "", o.Database, o.Pid, o.StoreName);
        }).OrderByDescending(e => e.ConnectedAt).ToList();
    }

    private void Append(Line line)
    {
        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.AppendAllText(path, JsonSerializer.Serialize(line) + Environment.NewLine);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // History is best effort and must never block connecting or disconnecting.
        }
    }
}
