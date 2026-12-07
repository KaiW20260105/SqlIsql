# SqlIsql User Guide

SqlIsql is a Windows desktop SQL editor for Microsoft SQL Server (and, unverified, SQL Anywhere/Sybase ASA via ODBC — choose "Database type" in the Connect dialog), modelled on SQL Anywhere's *dbisql*.

> **Read this first: implementation status.** Several features in the original requirements are **not implemented in the application window yet**. Every section below is labelled with a status so you know what to expect.
>
> | Status | Meaning |
> |---|---|
> | **Available** | Implemented in the window. |
> | **Engine only** | The logic exists and is covered by automated tests, but the window does not expose it. You cannot use it from the UI. |
> | **Not implemented** | No working code exists. |
>
> The window itself has **not been exercised by automated UI tests**. It was launched and closed successfully; the behaviour described under "Available" follows the code and the service-level tests. See [release-notes.md](release-notes.md).

## Feature status at a glance

| # | Feature | Status |
|---|---|---|
| 1 | Start the application | Available |
| 2 | Connect to SQL Server | Available |
| 3 | Windows Authentication | Available |
| 4 | SQL Server Authentication | Available (optional "Remember password") |
| 5 | Save connection profiles | **Partly**: the *last* connection settings are remembered; named/multiple profiles are **not implemented** |
| 6 | Automatic reconnect | **Not implemented** |
| 7 | Multiple query tabs | Available |
| 8 | Switch databases | Available (reconnect, or `USE` — see §8) |
| 9 | Write and execute SQL | Available |
| 10 | Execute selected text | Available |
| 11 | Multiple result sets | Available |
| 12 | Maximum returned rows | Available |
| 13 | Edit cells in the grid | **Engine only** |
| 14 | Insert rows via right-click | Yes, SQL Server tabs (see section 13-16) |
| 15 | Update single/multiple rows | **Engine only** |
| 16 | Delete single/multiple rows | **Engine only** |
| 17 | COMMIT / ROLLBACK | Available |
| 18 | Transaction status | Available |
| 19 | Search query history | **Not implemented** |
| 20 | Export results | **Not implemented** |
| 21 | Keyboard shortcuts | Available, but only two (F5, Ctrl+T) |

## 1. Starting the application

Build and run from the repository root (see [installation-guide.md](installation-guide.md)):

```powershell
dotnet build SqlIsql.slnx
dotnet run --project src\SqlIsql.Desktop
```

The main window opens with:

- a **toolbar**: Connect..., Disconnect, Execute (F5), Cancel, Commit, Rollback, Fonts... and a **Row limit** box;
- one empty **query tab** ("Query 1 [not connected]") containing a SQL editor on top and a results panel below (drag the splitter to resize);
- a **status bar** with three fields: connection, transaction and execution status.

Closing the window while a transaction is open asks what to do (see [transaction-user-guide.md](transaction-user-guide.md)).

## 2. Connecting to SQL Server

1. Click **Connect...** on the toolbar. The connection dialog opens. Nothing is pre-filled.
2. Fill in:
   - **Server** — for example `myhost\SQLEXPRESS` or `(localdb)\MSSQLLocalDB`. Required.
   - **Database** — optional. If empty, the login's default database is used.
   - **Authentication** — see §3 and §4.
   - **Trust server certificate** — checked by default.
   - **Encrypt connection** — unchecked by default.
3. Click **Connect**.

On success the tab title becomes `Query N [database]` and the status bar shows `Connected: server / database`. On failure a message box shows the error and the tab stays disconnected.

Each tab owns one dedicated connection. If the current tab is already connected, **Connect...** first disconnects it (you will be asked about any uncommitted transaction), then connects the tab to the new target.

## 3. Windows Authentication

Choose **Windows Authentication** (the default). The user name and password fields are disabled. The connection uses your current Windows account.

## 4. SQL Server Authentication

Choose **SQL Server Authentication**, then enter **User name** and **Password**. Tick **Remember password** to keep it for next time; otherwise the password is not saved. A remembered password is stored encrypted with Windows DPAPI (current Windows user only) in `%APPDATA%\SqlIsql\settings.json`.

## 5. Saving connections — not implemented

The Connect dialog is pre-filled with the server, database, authentication mode, user name and certificate options from your last connect attempt (saved in `%APPDATA%\SqlIsql\settings.json`). There are no named or multiple profiles. (A `JsonConnectionProfileStore` and `WindowsCredentialStore` exist only as unimplemented placeholders.)

## 6. Automatic reconnect — not implemented

If a connection is lost, the tab does not reconnect by itself. Use **Connect...** again. Any uncommitted work on the lost connection is gone — SQL Server discards it (see the transaction guide).

## 7. Multiple query tabs

- The **+** tab after the last tab, or **Ctrl+T**, opens another tab. Each tab has an **X** button to close it (you are warned about uncommitted work). Closing the last tab opens a new blank one.
- Each tab has its own connection, its own transaction and its own results.
- Connect each tab separately; tabs can point to different servers or databases.
- Click the **x** in a tab header to close it. If the tab has an uncommitted transaction you are prompted. If a query is running in that tab, the close is ignored until it finishes or you cancel it.
- Closing the last tab opens a fresh empty one.

## 8. Switching databases

Two ways:

- **Reconnect**: click **Connect...** and enter a different database.
- **`USE`**: run `USE OtherDb;` in the editor. The tab title and status bar show the connection's current database after each execution. *This follows the code path (the title reads the live connection's database) but was not exercised by a test.*

To work with two databases at once, open two tabs.

## 9. Writing and executing SQL

Type SQL in the editor (line numbers are shown) and press **F5** or click **Execute (F5)**. The whole editor text runs.

```sql
SELECT TOP (10) name, create_date FROM sys.objects ORDER BY create_date DESC;
```

Scripts may contain `GO` on its own line to separate batches; `GO 3` runs the previous batch three times:

```sql
CREATE TABLE dbo.demo (id INT IDENTITY PRIMARY KEY, name NVARCHAR(50));
GO
INSERT dbo.demo (name) VALUES (N'a'), (N'b');
SELECT * FROM dbo.demo;
```

If a batch fails, the script stops at that batch. The error appears in the **Messages** tab as `Msg <number>, Level <class>, State <state>, Line <n>: <text>`. The status bar shows the elapsed time.

**Cancel** stops a running query. The tab's connection remains usable afterwards (tested at service level).

> **Important:** INSERT/UPDATE/DELETE do **not** commit automatically. Read [transaction-user-guide.md](transaction-user-guide.md) before changing data.

## 10. Executing selected SQL text

Select some text in the editor and press **F5**. Only the selection runs. With no selection, everything runs.

## 11. Multiple result sets

If the SQL returns several result sets, the results panel shows one sub-tab per set (`Result 1 (n rows)`, `Result 2 ...`) plus a **Messages** tab with errors, `PRINT` output, affected-row counts (`(n row(s) affected)`) and the total duration. The panel opens on the first result set, or on **Messages** if there was an error.

```sql
SELECT 1 AS a;
SELECT 2 AS b, 3 AS c;
```

## 12. Maximum returned rows

Use the **Row limit** list on the toolbar: **100, 500, 1000 (default), 5000, Unlimited**, or type any positive whole number (or `Unlimited`) into the box. Invalid text is rejected with a message. The value is checked when you execute and is remembered for the next launch. The limit applies to each result set; your SQL text is not rewritten. A truncated set is labelled `truncated` in its sub-tab title, for example `Result 1 (1000 rows, truncated)`.

The result grid shows every value as text and shows SQL `NULL` as the word `NULL`. Very large unlimited results are held in memory and rendered in a standard grid; a 250,000-row result was verified at the service level, but rendering in the window with that many rows has not been measured.

## 13–16. Editing, inserting, updating and deleting rows in the grid (SQL Server tabs)

Results of a simple query on **one table that has a reliable key** (for example `SELECT * FROM dbo.demo`) are editable in place. The bar above the grid says "Editable: [schema].[table]" or "Read-only: <reason>" (joins, aggregates, `DISTINCT`, views, results without a key column, and only the first result set of a script are read-only). ASA tabs have no grid editing.

Three different states exist; do not confuse them:

1. **Pending in the grid** - edited cells (yellow), new rows (green), rows to delete (red). Nothing has been sent to the database.
2. **Applied but uncommitted** - after **Apply to Database** the changes are executed on the tab's own connection inside the open transaction (blue rows). Other connections cannot see them. The status bar shows UNCOMMITTED.
3. **Committed** - only after you click **Commit**. No grid action ever commits.

How to:
- **Edit a cell** - double-click it, type, press Enter. Type `NULL` (or leave empty) for non-text columns, or right-click > *Set Cell to NULL*. Identity, computed and timestamp columns are not editable.
- **Insert a row / several rows** - the *Insert Row* button, or right-click > *Insert Row* / *Insert Multiple Rows...*; fill the new green row. Unset columns get their database default (identity values are generated by the server; re-run the query to see them).
- **Update several rows** - Ctrl+Click / Shift+Click to select rows, right-click > *Update Selected Rows...*, pick a column and a value.
- **Delete** - select one or more rows, then *Delete Row(s)* or right-click > *Delete Row* / *Delete Selected Rows*.
- **Duplicate / Copy / Revert** - right-click > *Duplicate Row*, *Copy Rows* (tab-separated, with a header), *Revert Changes* (selected rows), or *Revert All*.
- **Apply** - *Apply to Database* sends one parameterised, key-based statement per row. UPDATEs also check the old values, so a row changed or deleted by someone else is reported as a conflict instead of being overwritten. If any row fails, the whole batch is undone back to a savepoint and your edits stay pending.
- Re-running the query, or closing the tab, with unapplied edits asks you first.

Verification: the engine is covered by the automated grid-engine tests and one UI-level test that applies an edit, an insert and a delete through the view and rolls them back. The right-click menu, colours and in-cell editing were **not exercised by an automated UI test**; try them on a test database first.

## 17. Using COMMIT and ROLLBACK

Either:

- click **Commit** or **Rollback** on the toolbar, or
- type `COMMIT` or `ROLLBACK` in the editor and execute it.

```sql
UPDATE dbo.demo SET name = N'x' WHERE id = 1;   -- executed, NOT committed
-- inspect the change, then either:
COMMIT;
-- or
ROLLBACK;
```

Both end *all* open transaction levels on that tab's connection. See [transaction-user-guide.md](transaction-user-guide.md).

## 18. Viewing transaction status

The middle status-bar field shows the current tab's state:

- `No pending changes (None)` — nothing open.
- `UNCOMMITTED (OpenWithChanges, @@TRANCOUNT=1)` — data was changed and is not committed.
- Other statuses (`OpenReadOnly`, `OpenUnknown`, `RollbackRequired`, `Lost`) can appear; see the transaction guide.

A tab with uncommitted work also shows ` *` after its name, for example `Query 1 [SalesDb] *`.

## 19. Query history — not implemented

No history is recorded or searchable. Only the data-model definitions exist.

## 20. Exporting results — not implemented

There is no export. Results can only be viewed in the grid. (Standard WPF grid selection/copy might work but has not been verified.)

## 21. Keyboard shortcuts

| Shortcut | Action |
|---|---|
| **F5** | Execute (selection if any, otherwise all text) |
| **Ctrl+T** | New query tab |
| **Ctrl + mouse wheel** over the SQL editor | Enlarge/shrink the editor font (results unaffected) |
| **Ctrl + mouse wheel** over the results area | Enlarge/shrink the results font (editor unaffected) |

Click **Fonts...** on the toolbar to choose the font family and size (6–72) for the menu/toolbar/tabs, the SQL editor and the results. **Defaults** resets the dialog's values. Settings apply to all tabs and are remembered in `%APPDATA%\SqlIsql\settings.json`.

The editor (AvalonEdit) also provides its own standard editing keys (copy, paste, undo, and so on); these were not individually tested. No other application shortcuts are defined.
