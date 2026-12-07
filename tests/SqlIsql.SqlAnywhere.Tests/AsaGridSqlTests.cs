using Shouldly;
using SqlIsql.SqlAnywhere;

namespace SqlIsql.SqlAnywhere.Tests;

public class AsaGridSqlTests
{
    [Theory]
    [InlineData("SELECT * FROM emp", null, "emp")]
    [InlineData("select id, name from dba.emp where id > 3 order by id;", "dba", "emp")]
    [InlineData("SELECT TOP 10 * FROM [My Table] -- note", null, "My Table")]
    [InlineData("SELECT * FROM \"DBA\".\"Dept\"", "DBA", "Dept")]
    public void Plain_single_table_selects_are_recognised(string sql, string? owner, string table)
    {
        var t = AsaGridSql.TryGetSingleTable(sql, out _);
        t.ShouldNotBeNull();
        t.Owner.ShouldBe(owner);
        t.Table.ShouldBe(table);
    }

    [Theory]
    [InlineData("SELECT * FROM a JOIN b ON a.id = b.id")]
    [InlineData("SELECT * FROM a, b")]
    [InlineData("SELECT DISTINCT x FROM a")]
    [InlineData("SELECT x, COUNT(*) FROM a GROUP BY x")]
    [InlineData("SELECT * FROM a UNION SELECT * FROM b")]
    [InlineData("SELECT upper(x) FROM a")]
    [InlineData("SELECT * FROM a x")]
    [InlineData("UPDATE a SET x = 1")]
    [InlineData("")]
    public void Anything_else_is_read_only(string sql)
    {
        AsaGridSql.TryGetSingleTable(sql, out var reason).ShouldBeNull();
        reason.ShouldNotBeEmpty();
    }

    [Fact]
    public void Statements_are_parameterised_and_key_based()
    {
        var table = new AsaTableRef("dba", "emp");
        var upd = AsaGridSql.BuildUpdate(table, [("name", "x"), ("note", null)], [("id", "7")], 0);
        upd.Sql.ShouldBe("UPDATE [dba].[emp] SET [name] = ?, [note] = ? WHERE [id] = ?");
        upd.Parameters.Count.ShouldBe(3);
        upd.Parameters[1].ShouldBe(DBNull.Value);

        AsaGridSql.BuildInsert(table, [("name", "x")], 1).Sql.ShouldBe("INSERT INTO [dba].[emp] ([name]) VALUES (?)");
        AsaGridSql.BuildInsert(table, [], 1).Sql.ShouldBe("INSERT INTO [dba].[emp] DEFAULT VALUES");
        AsaGridSql.BuildDelete(table, [("id", "7")], 2).Sql.ShouldBe("DELETE FROM [dba].[emp] WHERE [id] = ?");
    }
}
