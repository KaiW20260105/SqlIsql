using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace SqlIsql.Desktop;

public enum StoreDbType { Unknown, Sybase, MsSql }

/// <summary>One database server (machine name contains SVR) of a store (PID).</summary>
public sealed record StoreServer(string Pid, string StoreName, string MachineName, string Province, string IpAddress, StoreDbType DbType, bool Active)
{
    public string DbTypeText => DbType switch { StoreDbType.Sybase => "Sybase", StoreDbType.MsSql => "MSSQL", _ => "Unknown" };
}

/// <summary>One machine (server or workstation) of a store, as listed in the export.</summary>
public sealed record StoreMachine(string Pid, string StoreName, string MachineName, string IpAddress, string Hardware, string Serial, string Os, string Memory, string FreeSpace, string RxVersion, bool Active);

/// <summary>Reads the "Rx Systems" sheet of the Command Centre export (.xlsx) without any Excel dependency.</summary>
public static partial class StoreDirectory
{
    public const string SheetName = "Rx Systems";

    /// <summary>The Command Centre export that sits next to the application (name starts with "Store Exports"), newest first; null when absent.</summary>
    public static string? FindExport(string? folder = null)
    {
        folder ??= Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        try
        {
            return Directory.EnumerateFiles(folder, "Store Exports*.xlsx")
                .Where(f => !Path.GetFileName(f).StartsWith("~$", StringComparison.Ordinal))
                .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static List<StoreServer> LoadActiveServers(string path) =>
        Load(path).Where(s => s.Active).OrderBy(s => s.Pid, StringComparer.Ordinal).ThenBy(s => s.MachineName, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Every machine (servers and workstations) listed for one PID, server first.</summary>
    public static List<StoreMachine> LoadMachines(string path, string? pid)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var rows = ReadSheet(zip, SheetName);
        if (rows.Count == 0) return [];

        var header = rows[0];
        int Col(string name) => header.FirstOrDefault(kv => string.Equals(kv.Value.Trim(), name, StringComparison.OrdinalIgnoreCase)).Key is var k && k > 0 ? k : -1;
        int pidCol = Col("PID"), machineCol = Col("Machine Name");
        if (pidCol < 0 || machineCol < 0) return [];
        int store = Col("STORE NAME"), ip = Col("IP ADDRESS"), mfr = Col("Machine Manufacturer"), model = Col("Machine Model"), serial = Col("Machine Serial#"),
            os = Col("OS VERSION DESCRIPTION"), build = Col("OS BUILD"), mem = Col("PHYSICAL MEMORY"), free = Col("FREESPACE"), rx = Col("Rx Version"),
            inactive = Col("Inactive");
        string Get(Dictionary<int, string> r, int c) => c > 0 && r.TryGetValue(c, out var v) ? v.Trim() : "";

        var list = new List<StoreMachine>();
        foreach (var r in rows.Skip(1))
        {
            if (pid is not null && !Get(r, pidCol).Equals(pid, StringComparison.OrdinalIgnoreCase)) continue;
            var osText = Get(r, os);
            if (Get(r, build) is { Length: > 0 } b) osText = (osText + " (" + b + ")").Trim();
            list.Add(new StoreMachine(Get(r, pidCol), Get(r, store), Get(r, machineCol), Get(r, ip).Replace(",", ", ").Replace(";", ", ").Replace("  ", " "),
                (Get(r, mfr) + " " + Get(r, model)).Trim(), Get(r, serial), osText, KbToGb(Get(r, mem)), KbToGb(Get(r, free)), Get(r, rx),
                !Get(r, inactive).Equals("Yes", StringComparison.OrdinalIgnoreCase)));
        }

        return list.OrderBy(m => m.Pid, StringComparer.Ordinal).ThenBy(m => m.MachineName.Contains("SVR", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(m => m.MachineName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Turns text such as "8,388,608.0 Kb" into "8 GB"; anything else is returned unchanged.</summary>
    internal static string KbToGb(string value)
    {
        var m = Regex.Match(value, @"^\s*([\d,]+(\.\d+)?)\s*Kb\s*$", RegexOptions.IgnoreCase);
        if (!m.Success || !double.TryParse(m.Groups[1].Value.Replace(",", ""), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var kb)) return value;
        var gb = kb / 1024 / 1024;
        return gb >= 100 ? $"{gb:F0} GB" : $"{gb:F1} GB";
    }

    private static List<StoreServer>? _cache;
    private static string? _cacheKey;

    private static List<StoreServer>? LoadCached()
    {
        var file = FindExport();
        if (file is null) return null;
        var key = file + "|" + File.GetLastWriteTimeUtc(file).Ticks;
        if (_cache is null || _cacheKey != key)
        {
            _cache = Load(file);
            _cacheKey = key;
        }

        return _cache;
    }

    /// <summary>Province code of a store PID from the export; null when unknown or no export is available.</summary>
    public static string? ProvinceOf(string? pid)
    {
        if (string.IsNullOrWhiteSpace(pid)) return null;
        try
        {
            var list = LoadCached();
            var p = list?.Where(s => s.Pid.Equals(pid, StringComparison.OrdinalIgnoreCase) && s.Province.Length > 0)
                .OrderByDescending(s => s.Active).FirstOrDefault()?.Province;
            return string.IsNullOrWhiteSpace(p) ? null : p;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException)
        {
            return null;
        }
    }

    /// <summary>The store whose server has this IP address (host text may carry a port, instance or tcp: prefix); null when unknown or no export is available.</summary>
    public static StoreServer? FindByHost(string? host)
    {
        var ip = NormalizeHost(host);
        if (ip.Length == 0) return null;
        try
        {
            if (LoadCached() is not { } cache) return null;
            var matches = cache.Where(s => s.IpAddress.Equals(ip, StringComparison.OrdinalIgnoreCase)).ToList();
            return matches.FirstOrDefault(s => s.Active) ?? matches.FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException)
        {
            return null;
        }
    }

    internal static string NormalizeHost(string? host)
    {
        var h = (host ?? "").Trim();
        if (h.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase)) h = h[4..];
        var cut = h.IndexOfAny([',', '\\', ':']);
        return (cut >= 0 ? h[..cut] : h).Trim();
    }

    public static List<StoreServer> Load(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var rows = ReadSheet(zip, SheetName);
        if (rows.Count == 0) return [];

        var header = rows[0];
        int Col(string name) => header.FirstOrDefault(kv => string.Equals(kv.Value.Trim(), name, StringComparison.OrdinalIgnoreCase)).Key is var k && k > 0 ? k : -1;
        var cols = new
        {
            Pid = Col("PID"), Store = Col("STORE NAME"), Machine = Col("Machine Name"), Province = Col("PROVINCE"),
            Inactive = Col("Inactive"), Database = Col("Database"), Engine = Col("DB ENGINE"), Ip = Col("IP ADDRESS")
        };
        if (cols.Pid < 0 || cols.Machine < 0 || cols.Inactive < 0)
            throw new InvalidDataException($"Sheet '{SheetName}' must contain the columns PID, Machine Name and Inactive.");

        string Get(Dictionary<int, string> r, int c) => c > 0 && r.TryGetValue(c, out var v) ? v.Trim() : "";

        var list = new List<StoreServer>();
        foreach (var r in rows.Skip(1))
        {
            var pid = Get(r, cols.Pid);
            var machine = Get(r, cols.Machine);
            if (pid.Length == 0 || !machine.Contains("SVR", StringComparison.OrdinalIgnoreCase)) continue;
            list.Add(new StoreServer(pid, Get(r, cols.Store), machine, Get(r, cols.Province), FirstIp(Get(r, cols.Ip)),
                ClassifyDb(Get(r, cols.Database), Get(r, cols.Engine)), !Get(r, cols.Inactive).Equals("Yes", StringComparison.OrdinalIgnoreCase)));
        }

        return list;
    }

    /// <summary>The Database column decides; when it is blank, a numeric DB ENGINE (SQL Anywhere 9/16/17) means Sybase and a "SQL Server" engine text means MSSQL.</summary>
    public static StoreDbType ClassifyDb(string database, string engine)
    {
        if (database.Equals("MSSQL", StringComparison.OrdinalIgnoreCase)) return StoreDbType.MsSql;
        if (database.Equals("Sybase", StringComparison.OrdinalIgnoreCase)) return StoreDbType.Sybase;
        if (engine.Contains("SQL Server", StringComparison.OrdinalIgnoreCase)) return StoreDbType.MsSql;
        if (DigitsOnly().IsMatch(engine)) return StoreDbType.Sybase;
        return StoreDbType.Unknown;
    }

    /// <summary>With several addresses, prefers the one starting with 10.64; otherwise the first.</summary>
    internal static string FirstIp(string value)
    {
        var ips = value.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return ips.FirstOrDefault(i => i.StartsWith("10.64.", StringComparison.Ordinal)) ?? ips.FirstOrDefault() ?? "";
    }

    [GeneratedRegex(@"^\d+(\.\d+)*$")]
    private static partial Regex DigitsOnly();

    private static List<Dictionary<int, string>> ReadSheet(ZipArchive zip, string sheetName)
    {
        XNamespace main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XNamespace rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XNamespace pkg = "http://schemas.openxmlformats.org/package/2006/relationships";

        XDocument Open(string name) =>
            XDocument.Load(zip.GetEntry(name)?.Open() ?? throw new InvalidDataException($"Not a valid .xlsx file (missing {name})."));

        var workbook = Open("xl/workbook.xml");
        var sheet = workbook.Descendants(main + "sheet").FirstOrDefault(s => string.Equals((string?)s.Attribute("name"), sheetName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException($"The workbook has no sheet named '{sheetName}'.");
        var rid = (string?)sheet.Attribute(rel + "id");
        var target = Open("xl/_rels/workbook.xml.rels").Descendants(pkg + "Relationship").First(r => (string?)r.Attribute("Id") == rid).Attribute("Target")!.Value;
        var sheetPath = target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;

        var shared = new List<string>();
        if (zip.GetEntry("xl/sharedStrings.xml") is not null)
            shared = Open("xl/sharedStrings.xml").Descendants(main + "si").Select(si => string.Concat(si.Descendants(main + "t").Select(t => t.Value))).ToList();

        var rows = new List<Dictionary<int, string>>();
        using var s = (zip.GetEntry(sheetPath) ?? throw new InvalidDataException("Sheet data not found.")).Open();
        using var reader = System.Xml.XmlReader.Create(s);
        reader.MoveToContent();
        while (!reader.EOF)
        {
            if (reader.NodeType != System.Xml.XmlNodeType.Element || reader.LocalName != "row") { reader.Read(); continue; }
            var row = (XElement)XNode.ReadFrom(reader);
            var cells = new Dictionary<int, string>();
            foreach (var c in row.Elements(main + "c"))
            {
                var col = ColumnIndex((string?)c.Attribute("r") ?? "");
                if (col <= 0) continue;
                var type = (string?)c.Attribute("t");
                var raw = (string?)c.Element(main + "v");
                var text = type switch
                {
                    "s" when int.TryParse(raw, out var i) && i >= 0 && i < shared.Count => shared[i],
                    "inlineStr" => string.Concat(c.Descendants(main + "t").Select(t => t.Value)),
                    _ => raw ?? ""
                };
                cells[col] = text;
            }

            rows.Add(cells);
        }

        return rows;
    }

    private static int ColumnIndex(string cellRef)
    {
        var n = 0;
        foreach (var ch in cellRef)
        {
            if (!char.IsLetter(ch)) break;
            n = n * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        }

        return n;
    }
}
