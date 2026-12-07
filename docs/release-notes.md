# Release Notes

## Version

**No release version has been declared.** The projects have no `<Version>` setting; builds carry the default assembly version `1.0.0.0`, which is a build default, not a release number. No release date is given.

## Release status

**This build is not production-ready.** Core engines are implemented and tested, but the application window is a minimal shell, several required features are missing, and no UI test automation exists. No REVIEW-stage findings document exists in the repository, so no review sign-off can be cited here.

## Implemented features

Available in the window (launch and close verified; behaviour otherwise follows the code and service-level tests):

- Connect to SQL Server with Windows or SQL Server authentication.
- Multiple query tabs, one dedicated connection and transaction per tab.
- SQL editor (AvalonEdit, line numbers, T-SQL highlighting); F5 executes selection or all text; `GO` / `GO n` batch separators.
- Multiple result sets, Messages tab (errors, `PRINT`, affected rows, duration), Cancel.
- Row limit 100 / 500 / 1000 / 5000 / Unlimited, or any typed positive number; remembered between launches.
- Connect dialog remembers the last connection; optional "Remember password" (Windows DPAPI, current user).
- Toolbar buttons are raised (standard) buttons.
- Fonts dialog (menu, editor, results) and Ctrl+mouse-wheel font zoom, separately for editor and results; remembered between launches. Not covered by automated tests.
- No automatic commit; Commit and Rollback buttons and editor COMMIT/ROLLBACK; transaction status in the status bar and tab title; close/disconnect/exit warning with Commit / Rollback / Cancel.

Implemented in libraries and tested, **not available in the window**: editable-grid engine (editability analysis, change tracking, insert/update/delete statements, savepoint-based apply, selection and context-menu models).

## Not implemented

- Named/multiple saved connection profiles (only the last connection is remembered).
- Automatic reconnect; connection status monitor (the window does not react to connection loss until you act).
- Query history (storage, search).
- Exporting results; searching and sorting results; copy commands (only whatever the stock WPF grid provides, unverified).
- Grid editing on SQL Anywhere tabs; the SQL Server grid editing UI is untested beyond one integration test (see user guide).
- Saving/opening SQL script files.
- SQL Anywhere / Sybase ASA connectivity (ODBC DSN or file DSN) was added but is **unverified against a live ASA server**: no grid editing; pending-change indicator inferred client-side; DDL commits implicitly (ASA documentation, untested). Unit tests (17) cover only splitting, classification and connection strings.
- Logging and `appsettings`-style configuration (only `%APPDATA%\SqlIsql\settings.json` exists).
- The new settings persistence, custom row limit and button styling have **no automated tests**; they were only built and launched.

## Known limitations

- Window results are text; `NULL` is shown as the text `NULL`, so a real string `'NULL'` looks identical.
- The connect timeout (15 s), encrypt/trust defaults and other settings cannot be changed beyond the dialog fields.
- `XACT_STATE() = -1` is rolled back by SQL Server at end of batch, so `RollbackRequired` is rarely observable.
- Without `VIEW SERVER STATE`, open transactions show as `OpenUnknown`.
- A tab with a running query ignores the close click.
- A stale `SqlIsql.exe` can lock build output.
- Build still carries the stub-stage `NoWarn` entries (`CS0067`, `CS9113`) and unused package references (`CommunityToolkit.Mvvm`, `Microsoft.Extensions.Hosting`).

## Known defects

No defects are currently open from automated tests. Defects found and fixed during testing: duplicate stub classes that broke the Connections build; the application did not exit when its window was closed (fixed by deferring `Close()`); the grid editability check also used a comma-join text pattern, which was dropped because multiple base tables are already detected from SQL Server metadata (comma joins are only covered by that metadata check, not by a dedicated test).

Unverified areas that may hide defects: window behaviour when closing the application during a running query; `USE <db>` title refresh; large-result rendering in the window.

## Security considerations

- The SQL-login password is written to disk only if the user ticks "Remember password"; it is DPAPI-encrypted for the current Windows user (other processes running as the same user can decrypt it). Leave the box unticked on shared accounts.
- The dialog defaults to **Encrypt off** and **Trust server certificate on**, which allows unencrypted or unauthenticated-server connections. Turn encryption on and install a trusted server certificate for sensitive environments.
- Grid statements are parameterised; user SQL is executed as typed (the tool is a SQL console, so users can run any SQL their login permits).
- Never commits silently; uncommitted transactions hold locks and can block others.
- Tests run only against a private LocalDB instance.
- No logging means nothing sensitive is logged; it also means no audit trail.

## Testing status

Executed and passing (service level, SQL Server LocalDB 17.0): Connections 20, Execution 13, Transactions 12 (scenarios A–F), GridEngine 16 — **61 tests, 0 failed, 0 skipped**.

Not tested: `SqlIsql.Desktop` and `SqlIsql.History` have **0 tests**. The window was only launched and closed; connect, execute, commit/rollback buttons and dialogs have not been exercised by automation. Spec tasks for startup, query tabs, result search/sort/export and grid UI/context menu were not executed as UI tests (some do not exist).

See [documentation-validation.md](documentation-validation.md).

## Supported environments

- Windows 10/11 x64 as the stated target; verified on Windows 11 Enterprise only.
- .NET 10 SDK to build; .NET 10 Desktop runtime to run.
- Microsoft SQL Server; tested only on LocalDB 17.0.4025.3.
