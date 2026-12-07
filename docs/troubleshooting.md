# Troubleshooting Guide

Each entry gives symptoms, possible causes, diagnostic steps and solutions. Only features that exist are covered; where a feature does not exist (history, saved connections, reconnect, grid editing in the window) the entry says so.

General diagnostics you can run in any connected tab:

```sql
SELECT DB_NAME() AS db, SUSER_SNAME() AS login_name, @@SERVERNAME AS server_name, @@SPID AS spid;
SELECT @@TRANCOUNT AS trancount, XACT_STATE() AS xact_state;
```

There is no log file; the only diagnostics are message boxes, the **Messages** tab and the status bar.

## 1. Unable to connect to SQL Server
- **Symptoms:** "Connection failed" message box; tab stays `[not connected]`.
- **Causes:** wrong server/instance name; server stopped; SQL Browser not running (named instances); firewall; TCP/IP disabled.
- **Diagnose:** test the same server from another tool (`sqlcmd -S <server> -E -C`); check spelling of `host\instance`; for LocalDB use `sqllocaldb info`.
- **Fix:** correct the name or start the service/instance; enable TCP/IP; open the port.

## 2. Invalid credentials
- **Symptoms:** message mentioning login failed (SQL error 18456); the password is never shown in the message (tested).
- **Causes:** wrong user/password; SQL authentication not enabled on the server; login disabled or locked.
- **Diagnose:** try the same login in another tool; ask the DBA to check the server's authentication mode.
- **Fix:** re-enter credentials in **Connect...** (untick/retick **Remember password** to refresh the saved one); use Windows Authentication if SQL logins are disabled. A missing database in the dialog gives error 4060.

## 3. Certificate errors
- **Symptoms:** "The certificate chain was issued by an authority that is not trusted" or similar.
- **Causes:** server uses a self-signed/untrusted certificate while encryption is requested/required.
- **Diagnose:** note whether **Encrypt connection** is checked; the server may force encryption.
- **Fix:** install a trusted certificate on the server (preferred), or keep **Trust server certificate** checked. Understand the security trade-off (see [release-notes.md](release-notes.md)).

## 4. Connection timeouts
- **Symptoms:** connect takes ~15 s then fails.
- **Causes:** unreachable host, blocked port, wrong instance. The connect timeout is 15 seconds and cannot be changed in the window.
- **Fix:** see 1; verify network path.

## 5. Query execution errors
- **Symptoms:** error text in **Messages**: `Msg <n>, Level <c>, State <s>, Line <l>: <text>`.
- **Causes:** SQL mistakes, missing objects, permissions.
- **Diagnose:** the line number is relative to the batch (script text between `GO` lines). Example: `Msg 208 ... Invalid object name` means the object is not visible from this connection — run `SELECT DB_NAME(), @@SERVERNAME;` to confirm which server/database you are on, and `SELECT name FROM sys.databases;` to list databases.
- **Fix:** correct the SQL or connect to the right server/database.

## 6. Query returns no results
- **Symptoms:** only a Messages tab, or a grid with 0 rows.
- **Causes:** the statement returns no result set (DML/DDL); `WHERE` matches nothing; you are in a different database; the data is in another transaction (uncommitted on another connection and blocked/skipped).
- **Diagnose:** check the row-count line in Messages; check `DB_NAME()`.
- **Fix:** correct the query/connection.

## 7. Query cancellation does not work
- **Symptoms:** **Cancel** pressed, query continues.
- **Causes:** the server is busy in an operation it cannot interrupt promptly; the cancel arrived after completion.
- **Diagnose:** from another tab/tool: `SELECT session_id, status, command FROM sys.dm_exec_requests;`
- **Fix:** wait; or `KILL <spid>` from an administrator session (this ends that connection and rolls back its open transaction). Cancel was tested only against a simple long-running query on LocalDB.

## 8. Grid editing disabled
- **Symptoms:** you cannot edit cells.
- **Cause (today):** the window's grid is **read-only by design of the current build** — grid editing is engine-only and not wired in. This is not a configuration problem.
- **Engine reasons (when wired):** joins, aggregates, `DISTINCT`, `UNION`, expressions, views, tables without a usable key, key not in the result.
- **Fix:** use `INSERT`/`UPDATE`/`DELETE` statements.

## 9–11. INSERT / UPDATE / DELETE failures
- **Symptoms:** error in Messages (for example 515 NOT NULL, 547 foreign key, 2627/2601 duplicate key, 8152 truncation, 229 permission).
- **Diagnose:** read the message; check the table definition and your permissions.
- **Fix:** correct the data/statement. Earlier uncommitted statements in the same transaction are usually still pending — check `@@TRANCOUNT`, then COMMIT or ROLLBACK. For `UPDATE`/`DELETE` that affect 0 rows, the `WHERE` matched nothing or another session changed/deleted the row.

## 12. COMMIT failures
- **Symptoms:** error when committing, or a message box "Commit failed".
- **Causes:** lost connection (nothing left to commit); `XACT_STATE() = -1` (uncommittable); deadlock victim; deferred error.
- **Diagnose:** `SELECT @@TRANCOUNT, XACT_STATE();`
- **Fix:** if `-1` or lost, ROLLBACK/reconnect and redo the work. See [transaction-user-guide.md](transaction-user-guide.md).

## 13. ROLLBACK failures
- **Symptoms:** "Rollback failed" message box.
- **Causes:** connection lost; session killed.
- **Fix:** reconnect; SQL Server has already rolled back an ended session's transaction.

## 14. Transactions remain open
- **Symptoms:** ` *` on the tab title; `UNCOMMITTED` in the status bar; other users blocked.
- **Causes:** DML executed without COMMIT/ROLLBACK (by design); a failed script after earlier DML.
- **Diagnose:** `SELECT @@TRANCOUNT;` in that tab; from an administrator: `SELECT s.session_id, s.open_transaction_count FROM sys.dm_exec_sessions s WHERE s.open_transaction_count > 0;`
- **Fix:** COMMIT or ROLLBACK in that tab.

## 15. Locking and blocking
- **Symptoms:** a query hangs; another tab or user shows long waits.
- **Causes:** an open transaction (often in another tab) holds locks. Default READ COMMITTED isolation makes readers wait for writers.
- **Diagnose:**
```sql
SELECT session_id, blocking_session_id, wait_type FROM sys.dm_exec_requests WHERE blocking_session_id <> 0;
```
Find the blocker's tab with `SELECT @@SPID` in each tab (the blocking session usually has an open transaction).
- **Fix:** COMMIT/ROLLBACK in the blocking tab; cancel the blocked query. Last resort: `KILL <spid>`.

## 16. Application crashes
- **Symptoms:** window disappears or stops responding.
- **Causes:** unhandled exception (no global crash handler or log exists).
- **Diagnose:** run `dotnet run --project src\SqlIsql.Desktop` from a terminal and read the console output; check Windows Event Viewer → Application.
- **Fix:** restart. Uncommitted work is lost (SQL Server rolls it back). Report the steps to reproduce.

## 17. Missing query history
History is **not implemented**; nothing is recorded.

## 18. Saved connection failures
Named profiles are **not implemented**. Only the last connection is remembered in `%APPDATA%\SqlIsql\settings.json`. If the dialog is not pre-filled or the password is empty, the file may be missing/corrupt or was encrypted by a different Windows user: delete it and re-enter the details.

## 19. Multiple connection problems
- **Symptoms:** a tab shows another tab's data as missing; blocking between tabs.
- **Causes:** each tab has its own connection and transaction; uncommitted rows of tab A are invisible to (and lock against) tab B.
- **Fix:** COMMIT in tab A. Check each tab's database in its title. A closing tab with a pending transaction prompts you — **Cancel** keeps it.
- Also: a running `SqlIsql.exe` locks build output; close it before rebuilding.

## 20. Large query performance issues
- **Symptoms:** slow or high memory use with big result sets.
- **Causes:** **Row limit: Unlimited**; the window loads all rows into memory and into a text-based grid. A 250,000-row result was verified at the service level; window rendering with large sets is not measured.
- **Fix:** use the default 1000 row limit; filter in SQL (`WHERE`, `TOP`); avoid `SELECT *` on wide tables.
