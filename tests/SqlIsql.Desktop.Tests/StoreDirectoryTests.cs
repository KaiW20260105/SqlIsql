using System.IO;
using System.IO.Compression;
using Shouldly;
using Xunit;

namespace SqlIsql.Desktop.Tests;

public class StoreDirectoryTests
{
    private static string BuildWorkbook(string[][] rows)
    {
        var path = Path.Combine(Path.GetTempPath(), $"stores-{Guid.NewGuid():N}.xlsx");
        var strings = new List<string>();
        int S(string v) { var i = strings.IndexOf(v); if (i < 0) { strings.Add(v); i = strings.Count - 1; } return i; }

        var sheet = new System.Text.StringBuilder("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
        for (var r = 0; r < rows.Length; r++)
        {
            sheet.Append($"<row r=\"{r + 1}\">");
            for (var c = 0; c < rows[r].Length; c++)
                if (rows[r][c].Length > 0) sheet.Append($"<c r=\"{(char)('A' + c)}{r + 1}\" t=\"s\"><v>{S(rows[r][c])}</v></c>");
            sheet.Append("</row>");
        }

        sheet.Append("</sheetData></worksheet>");

        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            void Add(string name, string body) { using var w = new StreamWriter(zip.CreateEntry(name).Open()); w.Write(body); }
            Add("xl/workbook.xml", "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Other\" sheetId=\"2\" r:id=\"rId2\"/><sheet name=\"Rx Systems\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
            Add("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\"/><Relationship Id=\"rId2\" Target=\"worksheets/sheet2.xml\"/></Relationships>");
            Add("xl/sharedStrings.xml", "<sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" + string.Concat(strings.Select(s => $"<si><t>{s}</t></si>")) + "</sst>");
            Add("xl/worksheets/sheet1.xml", sheet.ToString());
            Add("xl/worksheets/sheet2.xml", "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData/></worksheet>");
        }

        return path;
    }

    [Fact]
    public void Lists_only_active_servers_and_classifies_the_database()
    {
        string[] header = ["PID", "STORE NAME", "Machine Name", "PROVINCE", "Inactive", "Database", "DB ENGINE", "IP ADDRESS"];
        var path = BuildWorkbook([
            header,
            ["0001", "Alpha", "SVR1", "ON", "No", "Sybase", "17", "10.0.0.1"],
            ["0001", "Alpha", "WS3", "ON", "No", "Sybase", "17", "10.0.0.2"],
            ["0002", "Beta", "SVR1", "ON", "Yes", "Sybase", "17", "10.0.0.3"],
            ["0003", "Gamma", "SVR1", "BC", "No", "MSSQL", "Microsoft SQL Server 2022", "10.0.0.4, 10.0.0.5"],
            ["0004", "Delta", "SVR1", "AB", "No", "", "16", "10.0.0.6"],
            ["0005", "Eps", "OLDSVR1", "AB", "No", "", "", "10.0.0.7"]
        ]);
        try
        {
            var servers = StoreDirectory.LoadActiveServers(path);
            servers.Select(s => s.Pid).ShouldBe(["0001", "0003", "0004", "0005"]);
            servers.Single(s => s.Pid == "0003").DbType.ShouldBe(StoreDbType.MsSql);
            servers.Single(s => s.Pid == "0003").IpAddress.ShouldBe("10.0.0.4");
            servers.Single(s => s.Pid == "0004").DbType.ShouldBe(StoreDbType.Sybase);
            servers.Single(s => s.Pid == "0005").DbType.ShouldBe(StoreDbType.Unknown);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Set SQLISQL_STORE_XLSX to a real Command Centre export to check it parses.
    [Fact]
    public void Connection_log_pairs_open_and_close_and_survives_missing_close()
    {
        var path = Path.Combine(Path.GetTempPath(), $"connlog-{Guid.NewGuid():N}", "h.jsonl");
        try
        {
            var log = new ConnectionLog(path);
            var t0 = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
            var a = log.Opened("sa", "SQL Server", "10.64.1.1", "Rx", "0230", "Ross Drug", t0);
            var b = log.Opened("DBA", "SQL Anywhere", "10.64.1.2", null, null, null, t0.AddMinutes(5));
            log.Closed(a, t0.AddMinutes(30));
            File.AppendAllText(path, "garbage line" + Environment.NewLine);

            var rows = log.Read();
            rows.Count.ShouldBe(2);
            rows[0].Id.ShouldBe(b);
            rows[0].DisconnectedAt.ShouldBeNull();
            rows[1].DisconnectedAt.ShouldBe(t0.AddMinutes(30));
            rows[1].Duration.ShouldBe(TimeSpan.FromMinutes(30));
            rows[1].Pid.ShouldBe("0230");
            rows[1].DbLogin.ShouldBe("sa");
            rows[1].OsUser.ShouldBe(ConnectionLog.CurrentOsUser);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    [Fact]
    public void Help_file_is_embedded()
    {
        using var s = typeof(MainWindow).Assembly.GetManifestResourceStream("SqlIsql.Desktop.Help.txt");
        s.ShouldNotBeNull();
        new StreamReader(s).ReadToEnd().ShouldContain("F1");
    }

    [Fact]
    public void Multiple_ips_prefer_10_64()
    {
        StoreDirectory.FirstIp("10.81.98.168,     192.168.136.1,     10.64.2.5").ShouldBe("10.64.2.5");
        StoreDirectory.FirstIp("10.81.98.168,     192.168.136.1").ShouldBe("10.81.98.168");
        StoreDirectory.FirstIp("").ShouldBe("");
    }

    [Fact]
    public void FindExport_matches_similar_names_in_the_folder_only()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            StoreDirectory.FindExport(dir).ShouldBeNull();
            File.WriteAllText(Path.Combine(dir, "Other.xlsx"), "x");
            File.WriteAllText(Path.Combine(dir, "~$Store Exports - AllSystems.xlsx"), "x");
            StoreDirectory.FindExport(dir).ShouldBeNull();
            File.WriteAllText(Path.Combine(dir, "Store Exports - AllSystems (2).xlsx"), "x");
            Path.GetFileName(StoreDirectory.FindExport(dir)).ShouldBe("Store Exports - AllSystems (2).xlsx");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
    [Fact]
    public void Real_export_parses_when_configured()
    {
        var file = Environment.GetEnvironmentVariable("SQLISQL_STORE_XLSX");
        if (string.IsNullOrEmpty(file) || !File.Exists(file)) return;
        var all = StoreDirectory.Load(file);
        all.Count.ShouldBeGreaterThan(0);
        all.ShouldAllBe(s => s.MachineName.Contains("SVR", StringComparison.OrdinalIgnoreCase));
        Console.WriteLine($"servers={all.Count} active={all.Count(s => s.Active)} sybase={all.Count(s => s.Active && s.DbType == StoreDbType.Sybase)} mssql={all.Count(s => s.Active && s.DbType == StoreDbType.MsSql)} unknown={all.Count(s => s.Active && s.DbType == StoreDbType.Unknown)}");
        if (int.TryParse(Environment.GetEnvironmentVariable("SQLISQL_STORE_EXPECT_ACTIVE"), out var expected))
            all.Count(s => s.Active).ShouldBe(expected);
    }
}
