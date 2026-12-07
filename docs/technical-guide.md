# Technical Guide

Describes the code as it exists today. Items that are placeholders are marked **(stub)**; see [release-notes.md](release-notes.md) for the full list.

## Solution structure

`SqlIsql.slnx` (central package management, `TreatWarningsAsErrors=true`, nullable enabled, `LangVersion latest`, implicit usings, `NoWarn` includes `CS0067;CS9113` left from the stubs stage).

| Project | Role | References |
|---|---|---|
| `src/SqlIsql.Core` | Identifier types (`SessionId`, `TabId`, `ProfileId`) | — |
| `src/SqlIsql.Connections` | Profiles, authentication providers, connection strings, sessions, session manager | Core |
| `src/SqlIsql.Execution` | Script splitting, executor, row limits, cancellation, error translation, statistics | Core, Connections |
| `src/SqlIsql.Transactions` | Transaction probe/state, commit/rollback, close guard, lifecycle coordinator, savepoints | Core, Connections, Execution |
| `src/SqlIsql.GridEngine` | Change tracking, editability analysis, statement building, apply, selection and context-menu models | Core, Connections, Execution, Transactions |
| `src/SqlIsql.History` | History data models only **(stub)** | Core |
| `src/SqlIsql.Desktop` | WPF application `SqlIsql.exe` | all of the above |
| `tests/SqlIsql.*.Tests` | One xUnit v3 project per module; `tests/Shared` is linked into each (`tests/Directory.Build.props`) | own module |

## Architecture overview

```
Desktop (MainWindow, QueryTab, ConnectDialog)
   │ one QueryTab ⇄ one ISqlSession (dedicated physical connection)
   ├── SqlServerSessionManager ── connection string factory + authentication providers
   ├── SqlExecutor ───────────── ScriptSplitter, RowLimitPolicy, TruncationPlanner,
   │                              SqlErrorTranslator, ExecutionStatisticsCollector, QueryCancellationService
   └── TransactionLifecycleCoordinator ── TransactionManager/SessionTransaction (+ TransactionStateProbe),
                                          TransactionStatementAnalyzer, CloseGuard
GridEngine (not wired into Desktop): EditabilityAnalyzer → ChangeSet → StatementBuilder → ApplyCoordinator → SavepointService
```

Decision records are in [decisions.md](decisions.md); requirements in [requirements.md](requirements.md).

## Connection management (`SqlIsql.Connections`)

- `ConnectionProfile` (server, database, authentication mode, user, encrypt, trust certificate, timeout).
- `SqlServerConnectionStringFactory` builds the string at connect time: `Pooling=false`, `MultipleActiveResultSets=false`, `ConnectRetryCount=0`; `Encrypt` Mandatory/Optional from the profile.
- `WindowsAuthenticationProvider` returns no credentials; `SqlServerAuthenticationProvider` reads credentials from an `ICredentialStore`.
- `SqlSession` wraps one `SqlConnection`; exposes `Health` (Disconnected, Connecting, Connected, Busy, Lost, Reconnecting), `CurrentDatabase`, `CheckAsync()` (liveness).
- `SqlServerSessionManager` creates sessions (one per tab) and throws `ConnectionFailedException` (with the SQL error number where available) on failure.
- `AuxiliaryConnectionProvider` opens a separate, non-pooled connection for metadata queries (used by the editability analyzer).
- **(stub)**: `JsonConnectionProfileStore`, `WindowsCredentialStore`, `ConnectionStatusMonitor`, `AutoReconnector`.

## Query execution (`SqlIsql.Execution`)

`SqlExecutor.ExecuteAsync(session, request, progress, ct)`:

1. `ScriptSplitter` splits on `GO`/`GO n` lines, ignoring GO inside strings, comments and brackets; empty or comment-only batches are skipped.
2. Each batch runs through `ExecuteReaderAsync` on the session's connection. Messages (`PRINT`, errors) are captured.
3. Rows go into `InMemoryResultRowStore` (array-backed). A `RowLimit` truncates without rewriting SQL; `TruncationPlanner` chooses cancel-the-command (a lone read-only SELECT) or drain-and-discard (anything else, so later statements are not skipped).
4. `SqlErrorTranslator` produces `ExecutionMessage` items (number, class, state, line, procedure).
5. Errors stop the script by default (`ScriptErrorBehavior.Stop`) or continue.
6. `QueryCancellationService` implements cancel-by-session; cancellation attention exceptions are swallowed when cancel was requested.

The executor never commits or rolls back.

## Transaction management (`SqlIsql.Transactions`)

- On session open: `SET IMPLICIT_TRANSACTIONS ON`, verified via `@@OPTIONS & 2`.
- `TransactionStateProbe` reads `@@TRANCOUNT`, `XACT_STATE()`, `@@OPTIONS`. Change evidence queries `sys.dm_tran_*` (needs `VIEW SERVER STATE`) **only when a transaction is already open**, because reading a DMV/table under implicit transactions would itself start one. If evidence cannot be read the status is `OpenUnknown`.
- `SessionTransaction.CommitAllAsync` loops `COMMIT TRAN` while `@@TRANCOUNT > 0`; `RollbackAllAsync` issues `ROLLBACK TRAN`. No `SqlTransaction` object.
- `TransactionLifecycleCoordinator`: `OnSessionOpenedAsync`, `OnBatchCompletedAsync` (refreshes state after every batch), `OnSessionLostAsync`, `OnTabClosingAsync`, `OnApplicationExitingAsync`.
- `CloseGuard` asks `ICloseConfirmationPrompt`; the default prompt answers **Cancel**; the Desktop supplies a message-box prompt (Yes = commit, No = rollback, Cancel = keep open). It never commits without an explicit answer.
- `SavepointService` generates unique savepoint names and issues `SAVE TRAN` / `ROLLBACK TRAN name`.
- `TransactionStatementAnalyzer` detects COMMIT/ROLLBACK/BEGIN etc. in executed text.

## Editable grid (`SqlIsql.GridEngine`) — engine only

- `EditabilityAnalyzer` (fail closed): regex pre-checks (JOIN/APPLY/DISTINCT/GROUP BY/UNION…), then `sys.sp_describe_first_result_set` on an auxiliary connection; requires one base table of type `U` and a key (primary key, unique non-nullable index, or a rowversion column) whose columns are in the result. Editable columns exclude identity, computed, non-updateable or expression columns.
- `ChangeSet` tracks Modified / New / PendingDelete rows by stable row key; supports edit, add, duplicate, delete-mark, revert, baseline replace.
- `StatementBuilder` produces one parameterised statement per row with types from column metadata. UPDATEs add null-safe optimistic-concurrency predicates for changed columns.
- `ApplyCoordinator` runs statements on the **same session**, under `IF @@TRANCOUNT=0 BEGIN TRAN; SAVE TRAN name`. Each statement must affect exactly 1 row. Any failure rolls back to the savepoint (all-or-nothing). It never commits.
- `ConcurrencyClassifier` classifies zero-row updates (row changed/deleted) vs constraint violations.
- `RowSelectionModel` (key-based: select, Ctrl-toggle, Shift-range, right-click retargeting), `GridContextMenuModel` (enablement matrix; executes insert/duplicate/delete/revert/copy), `BulkUpdatePreviewBuilder`, `GridEditService` (prepare → edit → apply, plus an `IUnsavedEditsSource` adapter for the close guard).
- Desktop does **not** call any of this yet.

## Query history

Only data definitions exist (`HistoryEntry`, `HistoryQuery`, `SensitiveHistoryMode`). No storage **(stub)**.

## Credential storage

Desktop uses a session-only in-memory `ICredentialStore` during connect and deletes the entry afterwards. Separately, `UserSettings` (Desktop) stores the password in `%APPDATA%\SqlIsql\settings.json` only when "Remember password" is ticked, protected with `ProtectedData` (DPAPI, `CurrentUser`).

## Error handling

- Connection failures → `ConnectionFailedException` → message box in Desktop (error text does not include the password; tested).
- SQL errors during execution are returned as `ExecutionMessage` items and shown in the **Messages** tab; unexpected exceptions show a message box.
- Transaction operations show a message box on failure.

## Logging

**None.** There is no logging framework or log file.

## Configuration

No `appsettings.json`. `UserSettings` persists the last connection (server, database, authentication, user, certificate options), the row limit and the optional DPAPI-protected password to `%APPDATA%\SqlIsql\settings.json`. Unreadable or missing files fall back to defaults; write failures are ignored.

## Dependencies

See [installation-guide.md](installation-guide.md). Runtime: Microsoft.Data.SqlClient 8.0.0, AvalonEdit 6.3.1.120 (its built-in T-SQL highlighting definition is used for the editor; the definition exists in the package, but appearance in the window was not visually verified).

## Desktop (`SqlIsql.Desktop`)

`MainWindow` owns the session manager, executor, transaction manager and coordinator, and maps each `QueryTab` to a session. `QueryTab` builds the editor, splitter and results panel; results are copied into a `DataTable` of strings for display. `ConnectDialog` builds a `ConnectionProfile` from user input.
