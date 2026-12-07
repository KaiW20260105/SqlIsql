using Shouldly;
using SqlIsql.SqlAnywhere;

namespace SqlIsql.SqlAnywhere.Tests;

public class AsaSqlTests
{
    [Fact]
    public void Splits_statements_on_semicolons_and_ignores_semicolons_in_strings_and_comments()
    {
        var sql = "INSERT INTO t VALUES ('a;b'); -- note; here\nUPDATE t SET x = 1; /* ; */ DELETE FROM t;";
        var parts = AsaScriptSplitter.Split(sql).Select(b => b.Text).ToList();
        parts.Count.ShouldBe(3);
        parts[0].ShouldStartWith("INSERT");
        parts[0].ShouldContain("'a;b'");
        parts[1].ShouldContain("UPDATE");
        parts[2].ShouldContain("DELETE");
    }

    [Fact]
    public void Go_separates_batches()
    {
        AsaScriptSplitter.Split("SELECT 1\nGO\nSELECT 2").Count.ShouldBe(2);
    }

    [Theory]
    [InlineData("CREATE PROCEDURE p() BEGIN SELECT 1; SELECT 2; END")]
    [InlineData("create or replace function f() returns int begin return 1; end")]
    [InlineData("BEGIN DECLARE x INT; SET x = 1; END")]
    public void Compound_definitions_are_kept_whole(string sql)
    {
        AsaScriptSplitter.Split(sql).Count.ShouldBe(1);
    }

    [Fact]
    public void Comment_only_fragments_are_not_statements()
    {
        AsaScriptSplitter.Split("SELECT 1; -- trailing comment").Count.ShouldBe(1);
    }

    [Theory]
    [InlineData("SELECT * FROM t", AsaStatementKind.Query)]
    [InlineData("  -- c\n insert into t values (1)", AsaStatementKind.Dml)]
    [InlineData("UPDATE t SET a=1", AsaStatementKind.Dml)]
    [InlineData("CALL sp_x()", AsaStatementKind.Dml)]
    [InlineData("CREATE TABLE t (a INT)", AsaStatementKind.Ddl)]
    [InlineData("COMMIT", AsaStatementKind.Commit)]
    [InlineData("ROLLBACK", AsaStatementKind.Rollback)]
    [InlineData("ROLLBACK TO SAVEPOINT s1", AsaStatementKind.Other)]
    [InlineData("SET TEMPORARY OPTION x = 'y'", AsaStatementKind.Other)]
    public void Classifies_statements(string sql, AsaStatementKind expected)
    {
        AsaSql.Classify(sql).ShouldBe(expected);
    }

    [Fact]
    public void Connection_string_uses_dsn_and_escapes_values_without_exposing_them_in_display_name()
    {
        var info = new AsaConnectionInfo("Nexxsys", null, "user", "p;w}d");
        info.BuildConnectionString().ShouldBe("DSN=Nexxsys;UID=user;PWD={p;w}}d}");
        info.DisplayName.ShouldBe("Nexxsys");
    }

    [Fact]
    public void Connection_string_supports_file_dsn_and_requires_a_source()
    {
        new AsaConnectionInfo(null, @"C:\x\my.dsn", "u", "").BuildConnectionString().ShouldBe(@"FILEDSN=C:\x\my.dsn;UID=u");
        Should.Throw<ArgumentException>(() => new AsaConnectionInfo(null, null, "u", "p").BuildConnectionString());
    }
}
