using System.Data;
using Shouldly;
using SqlIsql.GridEngine;
using SqlIsql.SqlAnywhere;
using Xunit;

namespace SqlIsql.Desktop.Tests;

public class SqlPreviewTests
{
    [Fact]
    public void SqlServer_parameters_are_written_inline_and_quotes_escaped()
    {
        var s = new GridStatement(GridStatementKind.Update, 0, "UPDATE [dbo].[T] SET [Name] = @p0 WHERE [Id] = @p1",
            [new GridParameter("@p0", SqlDbType.NVarChar, "O'Brien"), new GridParameter("@p1", SqlDbType.Int, 7)]);
        SqlPreviewWindow.ForSqlServer([s]).ShouldBe("UPDATE [dbo].[T] SET [Name] = N'O''Brien' WHERE [Id] = 7;" + Environment.NewLine);
    }

    [Fact]
    public void Asa_positional_parameters_are_written_inline_with_null()
    {
        var s = new AsaGridStatement("INSERT INTO t (a, b) VALUES (?, ?)", ["x", DBNull.Value], 0);
        SqlPreviewWindow.ForAsa([s]).ShouldBe("INSERT INTO t (a, b) VALUES ('x', NULL);" + Environment.NewLine);
    }

    [Fact]
    public void Empty_preview_says_no_pending_changes() =>
        SqlPreviewWindow.ForSqlServer([]).ShouldContain("no pending changes");
}
