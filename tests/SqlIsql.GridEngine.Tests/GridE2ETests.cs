using Shouldly;
using SqlIsql.Connections;
using SqlIsql.Execution;
using SqlIsql.Testing;
using SqlIsql.Transactions;
using Xunit;

namespace SqlIsql.GridEngine.Tests;

/// <summary>Grid + transaction end-to-end tests against the private LocalDB test database only.</summary>
public sealed class GridE2ETests : IAsyncLifetime
{
    private readonly List<ISqlSession> _sessions = [];
    private readonly SqlServerSessionManager _mgr;
    private readonly TransactionManager _tx = new(new SessionTransactionFactory(new TransactionStateProbe()));
    private readonly ISqlExecutor _exec;
    private readonly TransactionStatementAnalyzer _analyzer = new();
    private readonly ITransactionLifecycleCoordinator _coordinator;
    private readonly GridEditService _grid;

    public GridE2ETests()
    {
        var auth = new IAuthenticationProvider[] { new WindowsAuthenticationProvider() };
        var factory = new SqlServerConnectionStringFactory();
        _mgr = new SqlServerSessionManager(factory, auth);
        _exec = new SqlExecutor(new ScriptSplitter(), new RowLimitPolicy(), new TruncationPlanner(), new SqlErrorTranslator(),
            new ExecutionStatisticsCollector(), new QueryCancellationService());
        _coordinator = new TransactionLifecycleCoordinator(_tx, _analyzer, new CloseGuard(_tx, new Prompt()));
        var sb = new StatementBuilder();
        _grid = new GridEditService(new EditabilityAnalyzer(new AuxiliaryConnectionProvider(factory, auth)),
            sb, new ApplyCoordinator(new SavepointService(), new ConcurrencyClassifier()), new BulkUpdatePreviewBuilder(sb));
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;
    private readonly List<TempTable> _tables = [];
    private TempTable Table(string? columns = null, string? seed = null)
    {
        var t = columns is null ? new TempTable(seed: seed ?? Seed) : new TempTable(columns, seed);
        _tables.Add(t);
        return t;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var s in _sessions) await _mgr.CloseSessionAsync(s.Id); // releases locks before tables are dropped
        foreach (var t in _tables) t.Dispose();
    }

    private sealed class Prompt : ICloseConfirmationPrompt
    {
        public Task<CloseDecision> AskUnsavedGridEditsAsync(int c, CancellationToken ct = default) => Task.FromResult(CloseDecision.Cancel);
        public Task<CloseDecision> AskUncommittedTransactionAsync(SessionTransactionState s, CancellationToken ct = default) => Task.FromResult(CloseDecision.Cancel);
    }

    private static ConnectionProfile Profile() => new()
    {
        Id = ProfileId.New(), Name = "e2e", Server = TestDatabase.Server, Database = TestDatabase.Database,
        Authentication = AuthenticationMode.WindowsIntegrated, TrustServerCertificate = true, Encrypt = false, ConnectTimeoutSeconds = 5
    };

    private async Task<ISqlSession> OpenAsync()
    {
        var s = await _mgr.CreateSessionAsync(Profile());
        _sessions.Add(s);
        await _coordinator.OnSessionOpenedAsync(s);
        return s;
    }

    private async Task<ExecutionResult> RunAsync(ISqlSession s, string sql)
    {
        var r = await _exec.ExecuteAsync(s, new ExecutionRequest(sql, ExecutionScope.AllText, RowLimit.Unlimited, ScriptErrorBehavior.Stop), null, CancellationToken.None);
        await _coordinator.OnBatchCompletedAsync(s, sql);
        return r;
    }

    private async Task<long> CountAsync(ISqlSession s, string t, string where = "1=1") =>
        Convert.ToInt64((await RunAsync(s, $"SELECT COUNT_BIG(*) FROM {t} WHERE {where}")).ResultSets[0].Rows.GetValue(0, 0));

    private async Task<(ISqlSession s, ResultSetData rs, EditabilityResult e)> PrepareAsync(string sql)
    {
        var s = await OpenAsync();
        var rs = (await RunAsync(s, sql)).ResultSets[0];
        var e = await _grid.PrepareAsync(s, rs);
        return (s, rs, e);
    }

    private static int Col(ResultSetData rs, string name) => rs.Columns.First(c => c.Name == name).Ordinal;

    /// <summary>Count from another connection, skipping rows locked by uncommitted work (never blocks, never dirty-reads).</summary>
    private static long Committed(string table, string where) => TestDatabase.Scalar<long>($"SELECT COUNT_BIG(*) FROM {table} WITH (READPAST) WHERE {where}");

    [Fact]
    public async Task Computed_expression_column_is_not_editable()
    {
        var t = Table();
        var (_, rs, e) = await PrepareAsync($"SELECT id, name + 'x' AS name FROM {t}");
        e.EditableColumnOrdinals.ShouldNotContain(Col(rs, "name"));
    }

    private const string Seed = "INSERT {t}(name,qty) VALUES ('a',1),('b',2),('c',3),('d',NULL)";

    [Fact]
    public async Task Editable_simple_select_and_cell_edit_update_is_not_committed()
    {
        var t = Table();
        var (s, rs, e) = await PrepareAsync($"SELECT * FROM {t}");
        e.Status.ShouldBe(EditabilityStatus.Editable);
        e.EditableColumnOrdinals.ShouldNotContain(Col(rs, "id")); // identity

        _grid.Changes!.EditCell(1, Col(rs, "name"), "B2");
        (await _grid.ApplyAsync()).Succeeded.ShouldBeTrue();

        (await CountAsync(s, t.Name, "name='B2'")).ShouldBe(1);
        Committed(t.Name, "name='B2'").ShouldBe(0); // not visible elsewhere: nothing committed
        _tx.Find(s.Id)!.State.TranCount.ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task Insert_new_rows_multiple_with_null_and_identity()
    {
        var t = Table();
        var (s, rs, _) = await PrepareAsync($"SELECT * FROM {t}");
        var cs = _grid.Changes!;
        cs.AddNewRow(new Dictionary<int, object?> { [Col(rs, "name")] = "x", [Col(rs, "qty")] = null });
        cs.AddNewRow(new Dictionary<int, object?> { [Col(rs, "name")] = "y", [Col(rs, "qty")] = 9 });
        (await _grid.ApplyAsync()).Succeeded.ShouldBeTrue();

        (await CountAsync(s, t.Name)).ShouldBe(6);
        (await CountAsync(s, t.Name, "name='x' AND qty IS NULL")).ShouldBe(1);
        (await CountAsync(s, t.Name, "id > 4")).ShouldBe(2); // identity generated by the server
    }

    [Fact]
    public async Task Update_and_delete_multiple_rows_affect_only_intended_rows()
    {
        var t = Table();
        var (s, rs, _) = await PrepareAsync($"SELECT * FROM {t}");
        var sel = new RowSelectionModel(() => Enumerable.Range(0, rs.Rows.RowCount).ToList());
        sel.Select(0); sel.ToggleSelect(2);
        sel.SelectedRowKeys.ShouldBe([0, 2]);

        var q = Col(rs, "qty");
        var req = new BulkUpdateRequest(sel.SelectedRowKeys, new Dictionary<int, object?> { [q] = 100 });
        var preview = await _grid.PreviewBulkUpdateAsync(req);
        preview.AffectedRowCount.ShouldBe(2);
        _grid.StageBulkUpdate(req);
        (await _grid.ApplyAsync()).Succeeded.ShouldBeTrue();
        (await CountAsync(s, t.Name, "qty=100")).ShouldBe(2);
        (await CountAsync(s, t.Name, "qty<>100 OR qty IS NULL")).ShouldBe(2);

        _grid.Changes!.MarkForDelete([1, 3]);
        (await _grid.ApplyAsync()).Succeeded.ShouldBeTrue();
        (await CountAsync(s, t.Name)).ShouldBe(2);
        (await CountAsync(s, t.Name, "name IN ('a','c')")).ShouldBe(2);
    }

    [Fact]
    public async Task Shift_range_and_ctrl_toggle_selection_follow_display_order()
    {
        var order = new List<int> { 3, 2, 1, 0 }; // sorted descending
        var sel = new RowSelectionModel(() => order);
        sel.Select(2);
        sel.SelectRange(2, 0);
        sel.SelectedRowKeys.ShouldBe([2, 1, 0]);
        sel.ToggleSelect(1);
        sel.SelectedRowKeys.ShouldBe([2, 0]);
        sel.CaptureForContextMenu(3, null).RowKeys.ShouldBe([3]); // right-click on unselected row retargets
        sel.CaptureForContextMenu(3, null).RowKeys.ShouldBe([3]);
    }

    [Fact]
    public async Task Duplicate_row_revert_and_copy()
    {
        var t = Table();
        var (s, rs, e) = await PrepareAsync($"SELECT * FROM {t}");
        string? copied = null;
        var menu = new GridContextMenuModel(_grid.Changes!, rs.Columns, x => copied = x);
        var snap = new SelectionSnapshot([0], 0, null);
        var items = menu.GetItems(snap, e, true);
        items.Single(i => i.Action == GridMenuAction.DuplicateRow).IsEnabled.ShouldBeTrue();
        items.Single(i => i.Action == GridMenuAction.DeleteSelectedRows).IsEnabled.ShouldBeFalse(); // needs >= 2

        await menu.ExecuteAsync(GridMenuAction.DuplicateRow, snap);
        _grid.Changes!.Counts.New.ShouldBe(1);
        await menu.ExecuteAsync(GridMenuAction.CopyRows, snap);
        copied.ShouldNotBeNull().ShouldContain("a");

        _grid.Changes.RevertAll();
        _grid.Changes.HasUnsavedEdits.ShouldBeFalse();
        (await CountAsync(s, t.Name)).ShouldBe(4);
    }

    [Fact]
    public async Task Concurrent_modification_is_detected_and_nothing_is_applied()
    {
        var t = Table();
        var (s, rs, _) = await PrepareAsync($"SELECT * FROM {t}");
        TestDatabase.Exec($"UPDATE {t} SET name='other' WHERE id=1"); // another connection, committed

        _grid.Changes!.EditCell(0, Col(rs, "name"), "mine");
        var r = await _grid.ApplyAsync();
        r.Succeeded.ShouldBeFalse();
        _grid.Changes.GetRowState(0).ShouldBe(GridRowState.Conflict);
        TempTable.Count(t.Name, "name='mine'").ShouldBe(0);
        (await CountAsync(s, t.Name, "name='mine'")).ShouldBe(0);
    }

    [Theory]
    [InlineData("SELECT a.* FROM {t} a JOIN {t} b ON a.id=b.id")]
    [InlineData("SELECT name, SUM(qty) q FROM {t} GROUP BY name")]
    [InlineData("SELECT DISTINCT name FROM {t}")]
    [InlineData("SELECT name, qty FROM {t}")] // key column missing from result
    public async Task Unsafe_queries_are_read_only(string sql)
    {
        var t = Table();
        var (_, _, e) = await PrepareAsync(sql.Replace("{t}", t.Name));
        e.Status.ShouldBe(EditabilityStatus.ReadOnly);
    }

    [Fact]
    public async Task Read_only_result_disables_edit_actions_but_not_copy()
    {
        var t = Table();
        var (_, rs, e) = await PrepareAsync($"SELECT DISTINCT name FROM {t}");
        var menu = new GridContextMenuModel(_grid.Changes!, rs.Columns);
        var items = menu.GetItems(new SelectionSnapshot([0, 1], 0, null), e, true);
        items.Single(i => i.Action == GridMenuAction.CopyRows).IsEnabled.ShouldBeTrue();
        items.Where(i => i.Action != GridMenuAction.CopyRows).ShouldAllBe(i => !i.IsEnabled);
    }

    [Fact]
    public async Task Editor_insert_plus_grid_changes_then_ROLLBACK_undoes_everything()
    {
        var t = Table();
        var (s, rs, _) = await PrepareAsync($"SELECT * FROM {t}");
        await RunAsync(s, $"INSERT {t}(name,qty) VALUES ('ed',50)");

        _grid.Changes!.EditCell(0, Col(rs, "name"), "grid-upd");
        _grid.Changes.MarkForDelete([1]);
        (await _grid.ApplyAsync()).Succeeded.ShouldBeTrue();
        (await CountAsync(s, t.Name)).ShouldBe(4); // 4 +1 insert -1 delete
        _tx.Find(s.Id)!.State.TranCount.ShouldBeGreaterThan(0);

        await RunAsync(s, "ROLLBACK");
        (await CountAsync(s, t.Name)).ShouldBe(4);
        (await CountAsync(s, t.Name, "name IN ('a','b')")).ShouldBe(2);
        (await CountAsync(s, t.Name, "name IN ('ed','grid-upd')")).ShouldBe(0);
        TempTable.Count(t.Name).ShouldBe(4);
    }

    [Fact]
    public async Task Editor_insert_plus_grid_changes_then_COMMIT_persists_and_not_before()
    {
        var t = Table();
        var (s, rs, _) = await PrepareAsync($"SELECT * FROM {t}");
        await RunAsync(s, $"INSERT {t}(name,qty) VALUES ('ed',50)");
        _grid.Changes!.EditCell(0, Col(rs, "name"), "grid-upd");
        _grid.Changes.MarkForDelete([1]);
        (await _grid.ApplyAsync()).Succeeded.ShouldBeTrue();

        Committed(t.Name, "name='ed'").ShouldBe(0); // grid apply did not commit
        await RunAsync(s, "COMMIT");
        TempTable.Count(t.Name, "name='ed'").ShouldBe(1);
        TempTable.Count(t.Name, "name='grid-upd'").ShouldBe(1);
        TempTable.Count(t.Name, "name='b'").ShouldBe(0);
    }

    [Fact]
    public async Task Failed_apply_rolls_back_to_savepoint_and_keeps_prior_uncommitted_work()
    {
        var t = Table("id INT PRIMARY KEY, name NVARCHAR(10) NOT NULL", "INSERT {t} VALUES (1,'a'),(2,'b')");
        var (s, rs, _) = await PrepareAsync($"SELECT * FROM {t}");
        await RunAsync(s, $"INSERT {t} VALUES (3,'c')");

        _grid.Changes!.EditCell(0, Col(rs, "name"), "zz");
        _grid.Changes.AddNewRow(new Dictionary<int, object?> { [0] = 1, [1] = "dup" }); // PK violation
        var r = await _grid.ApplyAsync();
        r.Succeeded.ShouldBeFalse();
        r.RolledBackToSavepoint.ShouldBeTrue();
        (await CountAsync(s, t.Name, "name='zz'")).ShouldBe(0); // all-or-nothing
        (await CountAsync(s, t.Name, "id=3")).ShouldBe(1); // earlier editor work survives
        _tx.Find(s.Id)!.State.TranCount.ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task Unsaved_grid_edits_source_reports_and_discards()
    {
        var t = Table();
        var (_, rs, _) = await PrepareAsync($"SELECT * FROM {t}");
        var src = _grid.AsUnsavedEditsSource();
        src.HasUnsavedEdits.ShouldBeFalse();
        _grid.Changes!.EditCell(0, Col(rs, "name"), "q");
        src.HasUnsavedEdits.ShouldBeTrue();
        src.UnsavedEditCount.ShouldBe(1);
        src.Discard();
        src.HasUnsavedEdits.ShouldBeFalse();
    }
}
