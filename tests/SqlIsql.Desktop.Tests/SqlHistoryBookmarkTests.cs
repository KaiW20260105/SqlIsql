using System.IO;
using Shouldly;
using Xunit;

namespace SqlIsql.Desktop.Tests;

public class SqlHistoryBookmarkTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "SqlIsqlTests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private SqlHistory Create() => new(Path.Combine(_dir, "h.json"), Path.Combine(_dir, "shared.json"));

    [Fact]
    public void Bookmark_is_a_copy_that_survives_history_purge_and_removal()
    {
        var h = Create();
        var e = h.Record("A", "A", "SELECT 1")!;
        e.LastUsed = DateTime.Now.AddDays(-400);
        var b = h.AddBookmark(e.Sql, e.Label)!;
        h.SetDescription(b, "  one  ").ShouldBeTrue();

        h.Purge(30);
        h.For("A").ShouldBeEmpty();

        var reloaded = new SqlHistory(Path.Combine(_dir, "h.json"), Path.Combine(_dir, "shared.json"));
        var bookmark = reloaded.Bookmarks().Single();
        bookmark.Sql.ShouldBe("SELECT 1");
        bookmark.Description.ShouldBe("one");
    }

    [Fact]
    public void Running_a_bookmarked_script_only_adds_execution_history()
    {
        var h = Create();
        h.AddBookmark("SELECT 1", "A");
        h.Record("A", "A", "SELECT 1");
        h.Record("A", "A", "SELECT 1");
        h.For("A").Single().Runs.ShouldBe(2);
        h.Bookmarks().Count.ShouldBe(1);
        h.AddBookmark("SELECT 1", "A");
        h.Bookmarks().Count.ShouldBe(1);
    }

    [Fact]
    public void Shared_bookmark_is_visible_to_all_but_only_owner_can_change_it()
    {
        var h = Create();
        var b = h.AddBookmark("SELECT 1", "A", "mine")!;
        h.SetShared(b, true).ShouldBeTrue();

        var shared = h.Bookmarks().Single();
        shared.Everyone.ShouldBeTrue();
        shared.Description.ShouldBe("mine");
        h.SetDescription(shared, "changed").ShouldBeTrue();
        h.Bookmarks().Single().Description.ShouldBe("changed");

        shared.SharedBy = "someone-else";
        SqlHistory.CanModify(shared).ShouldBeFalse();
        h.SetDescription(shared, "hack").ShouldBeFalse();
        h.SetShared(shared, false).ShouldBeFalse();
        h.RemoveBookmark(shared).ShouldBeFalse();
        h.Bookmarks().Single().Description.ShouldBe("changed");
    }

    [Fact]
    public void Legacy_bookmarked_history_entries_are_migrated_to_bookmarks()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "h.json"),
            """[{"Id":"11111111-1111-1111-1111-111111111111","Key":"A","Label":"A","Sql":"SELECT 9","Shared":true,"Description":"old"},{"Key":"A","Label":"A","Sql":"SELECT 2"}]""");
        var h = Create();
        var b = h.Bookmarks().Single();
        (b.Sql, b.Description).ShouldBe(("SELECT 9", "old"));
        h.For("A").Count.ShouldBe(2);
    }
}
