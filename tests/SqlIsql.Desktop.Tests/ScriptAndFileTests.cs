using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using Shouldly;
using SqlIsql.Execution;
using Xunit;

namespace SqlIsql.Desktop.Tests;

public class ScriptAndFileTests
{
    private static ResultSetData Sample()
    {
        var rows = new InMemoryResultRowStore(3);
        rows.Append([1, "Smith, John", new DateTime(2026, 1, 2, 3, 4, 5)]);
        rows.Append([2, "say \"hi\" <&>", null]);
        rows.Append([3, "line1\nline2", new DateTime(2026, 2, 3)]);
        return new ResultSetData
        {
            Index = 0, SourceBatchIndex = 0, Rows = rows,
            Columns = [new ColumnMetadata(0, "Id", "int", false, false, false, false), new ColumnMetadata(1, "Name", "varchar", true, false, false, false), new ColumnMetadata(2, "When", "datetime", true, false, false, false)]
        };
    }

    [Fact]
    public void Csv_export_quotes_fields_and_round_trips_through_the_parser()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.csv");
        try
        {
            ResultExporter.WriteCsv(path, Sample());
            var rows = CsvTools.Parse(File.ReadAllText(path).TrimStart('\uFEFF'), ',');
            rows.Count.ShouldBe(4);
            rows[0].ShouldBe(["Id", "Name", "When"]);
            rows[1].ShouldBe(["1", "Smith, John", "2026-01-02 03:04:05.000"]);
            rows[2].ShouldBe(["2", "say \"hi\" <&>", ""]);
            rows[3][1].ShouldBe("line1\nline2");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Xlsx_export_writes_numbers_and_escaped_text()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            ResultExporter.WriteXlsx(path, Sample());
            using var zip = ZipFile.OpenRead(path);
            var sheet = XDocument.Load(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            var cells = sheet.Descendants(ns + "c").ToDictionary(c => (string)c.Attribute("r")!);
            cells["A2"].Element(ns + "v")!.Value.ShouldBe("1");
            cells["B3"].Descendants(ns + "t").Single().Value.ShouldBe("say \"hi\" <&>");
            cells.ContainsKey("C3").ShouldBeFalse();
            cells["A1"].Descendants(ns + "t").Single().Value.ShouldBe("Id");
            zip.GetEntry("xl/workbook.xml").ShouldNotBeNull();
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Null_is_distinct_from_empty_and_the_text_NULL()
    {
        QueryTab.Format(null).ShouldBe("(Null)");
        QueryTab.Format(DBNull.Value).ShouldBe("(Null)");
        QueryTab.Format("").ShouldBe("");
        QueryTab.Format("NULL").ShouldBe("NULL");
        var text = new ColumnMetadata(0, "N", "varchar", true, false, false, false);
        var number = new ColumnMetadata(1, "I", "int", true, false, false, false);
        ValueParser.Parse(text, "NULL").ShouldBe("NULL");
        ValueParser.Parse(text, "").ShouldBe("");
        ValueParser.Parse(number, "(Null)").ShouldBeNull();
    }

    [Fact]
    public async Task Default_database_is_Nexxsys_when_present_otherwise_master()
    {
        SqlIsql.Testing.TestDatabase.RequireAvailable();
        SqlIsql.Testing.TestDatabase.Exec("IF DB_ID('Nexxsys') IS NOT NULL BEGIN ALTER DATABASE [Nexxsys] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [Nexxsys]; END");
        try
        {
            await using (var c = new Microsoft.Data.SqlClient.SqlConnection(SqlIsql.Testing.TestDatabase.AdminConnectionString("tempdb")))
            {
                await c.OpenAsync();
                (await DatabaseChooser.UseDefaultAsync(c)).ShouldBe("master");
                (await DatabaseChooser.ListAsync(c)).ShouldContain("master");
            }

            SqlIsql.Testing.TestDatabase.Exec("CREATE DATABASE [Nexxsys]");
            await using (var c = new Microsoft.Data.SqlClient.SqlConnection(SqlIsql.Testing.TestDatabase.AdminConnectionString("tempdb")))
            {
                await c.OpenAsync();
                (await DatabaseChooser.UseDefaultAsync(c)).ShouldBe("Nexxsys");
                (await DatabaseChooser.ListAsync(c)).ShouldContain("Nexxsys");
                await c.ChangeDatabaseAsync("master");
                c.Database.ShouldBe("master");
            }
        }
        finally
        {
            SqlIsql.Testing.TestDatabase.Exec("IF DB_ID('Nexxsys') IS NOT NULL BEGIN ALTER DATABASE [Nexxsys] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [Nexxsys]; END");
        }
    }

    [Fact]
    public void Odbc_driver_pick_ignores_the_Oracle_driver_and_takes_newest_version()
    {
        AsaDsnCatalog.PickDriver(["SQL Anywhere 16 - Oracle", "SQL Anywhere 17 - Oracle", "SQL Anywhere 17", "SQL Anywhere 12", "SQL Anywhere (Toad Data Point 5.6)"]).ShouldBe("SQL Anywhere 17");
        AsaDsnCatalog.PickDriver(["SQL Anywhere - Oracle", "SQL Anywhere 11", "SQL Anywhere 17", "SQL Anywhere 9", "ODBC Driver 17 for SQL Server"]).ShouldBe("SQL Anywhere 17");
        AsaDsnCatalog.PickDriver(["SAP SQL Anywhere - Oracle", "Adaptive Server Anywhere 9.0"]).ShouldBe("Adaptive Server Anywhere 9.0");
        AsaDsnCatalog.PickDriver(["SQL Anywhere - Oracle"]).ShouldBeNull();
    }

    [Fact]
    public void Column_letters()
    {
        ResultExporter.ColumnLetters(0).ShouldBe("A");
        ResultExporter.ColumnLetters(25).ShouldBe("Z");
        ResultExporter.ColumnLetters(26).ShouldBe("AA");
        ResultExporter.ColumnLetters(701).ShouldBe("ZZ");
        ResultExporter.ColumnLetters(702).ShouldBe("AAA");
    }

    [Fact]
    public void Csv_parser_handles_quotes_newlines_and_blank_lines()
    {
        var rows = CsvTools.Parse("a,b\r\n\"x,1\",\"q\"\"\"\r\n\r\n,\r\n", ',');
        rows.Count.ShouldBe(3);
        rows[1].ShouldBe(["x,1", "q\""]);
        rows[2].ShouldBe(["", ""]);
        Should.Throw<FormatException>(() => CsvTools.Parse("a,\"b", ','));
        CsvTools.DetectDelimiter("a;b;c\n1,2,3").ShouldBe(';');
        CsvTools.DetectDelimiter("a\tb\tc").ShouldBe('\t');
    }

    [Fact]
    public void Import_script_escapes_values_and_validates_shape()
    {
        var rows = CsvTools.Parse("Name,Note\nO'Brien,\nAnn,x", ',');
        var sql = CsvTools.BuildInsertScript("dbo.People", rows, true, true, true, "p.csv");
        sql.ShouldContain("INSERT INTO [dbo].[People] ([Name], [Note]) VALUES (N'O''Brien', NULL);");
        sql.ShouldContain("VALUES (N'Ann', N'x');");
        CsvTools.BuildInsertScript("T", rows, true, false, false, "p.csv").ShouldContain("VALUES ('O''Brien', '');");
        CsvTools.QuoteName("[dbo].[My ]]Table]").ShouldBe("[dbo].[My ]]Table]");
        CsvTools.QuoteName("dbo.People").ShouldBe("[dbo].[People]");
        Should.Throw<FormatException>(() => CsvTools.BuildInsertScript("T", CsvTools.Parse("a,b\n1", ','), true, true, true, "x"));
        Should.Throw<FormatException>(() => CsvTools.QuoteName("dbo."));
    }
}
