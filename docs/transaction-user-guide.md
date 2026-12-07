# Transaction Management Guide

This guide describes how SqlIsql handles transactions. It describes **what the application does**; the actual guarantees are SQL Server's. SqlIsql cannot guarantee anything SQL Server itself does not.

Behaviour in sections marked *tested* is covered by automated end-to-end tests run against a private SQL Server LocalDB instance (`Transactions.Tests`: 12 tests; `GridEngine.Tests`: 16 tests; all passing). The window itself has not been UI-automated.

## 1. Three different kinds of "changes"

Keep these apart — they are different things with different risks:

| Kind | Where it lives | Survives closing the tab? | How it ends |
|---|---|---|---|
| **1. Pending edits in the UI** | In the application's memory (grid change tracking) — not yet sent to SQL Server | No | Apply, or revert/discard |
| **2. Executed but uncommitted database changes** | Inside an open SQL Server transaction on your tab's connection; visible to your connection, locked against others | **No** — rolled back if the connection ends | `COMMIT` or `ROLLBACK` |
| **3. Committed changes** | Permanently in the database | Yes | Only another change can alter them |

> **Current limitation:** kind 1 exists only in the grid engine. The window's grid is read-only, so today you only deal with kinds 2 and 3.

## 2. How transactions work

Each query tab has **its own dedicated connection** (no connection pooling). When a tab connects, the application runs `SET IMPLICIT_TRANSACTIONS ON` on it and verifies the setting. With that option, SQL Server starts a transaction automatically when a data-changing statement (INSERT/UPDATE/DELETE and similar) runs and **leaves it open until a `COMMIT` or `ROLLBACK`**.

After every execution the application reads `@@TRANCOUNT`, `XACT_STATE()` and the implicit-transactions option from the server and shows the result in the status bar. No client-side transaction object is used; the server is the source of truth.

## 3. Why DML does not auto-commit

By design: you review the result of a change before making it permanent. The application never commits for you — not after a statement, not after a grid apply, not on closing a tab, and not on exit. Committing is always an explicit action by you.

## 4. COMMIT and ROLLBACK

Use the **Commit** / **Rollback** toolbar buttons, or execute the statement:

```sql
INSERT dbo.Orders (Customer, Status) VALUES (N'Acme', N'New');
UPDATE dbo.Orders SET Status = N'Shipped' WHERE Customer = N'Acme';
COMMIT;
```

```sql
DELETE dbo.Orders WHERE Status = N'Cancelled';
ROLLBACK;   -- the rows come back
```

Both end **all** nested levels (the application repeats commit until `@@TRANCOUNT` is 0, or rolls back everything). *Tested:* editor `COMMIT` commits; editor `ROLLBACK` undoes; changes are visible to a second connection only after COMMIT.

Note: `COMMIT` followed by more DML starts a **new** transaction immediately; the tab is "clean" only between a COMMIT/ROLLBACK and the next change.

## 5. Multiple statements share one transaction

All statements run on the tab's single connection, so they form one transaction until you end it:

```sql
INSERT dbo.Orders (Customer, Status) VALUES (N'Delta', N'New');
UPDATE dbo.Orders SET Status = N'Cancelled' WHERE Customer = N'Beta';
DELETE dbo.Orders WHERE Customer = N'Gamma';
SELECT @@TRANCOUNT AS trancount_open, XACT_STATE() AS xact_state;   -- 1, 1
ROLLBACK;                                                           -- all three are undone
```

Your own SELECTs inside the transaction see your uncommitted changes (*tested*). You can run these across several F5 presses; the transaction stays open between them.

## 6. Grid edits and transactions (engine behaviour)

When the grid is wired into the window, the engine works as follows (*tested at the engine level*):

- Applying grid edits runs INSERT/UPDATE/DELETE statements **on the same connection and the same transaction** as your editor statements.
- Each apply is wrapped in a named **savepoint**. If any statement fails (for example a key violation, or the row was changed by someone else), the apply rolls back **to the savepoint only** — your earlier uncommitted editor work stays intact — and nothing from that apply is kept (all-or-nothing is the default).
- A grid apply **never commits**. `TRANCOUNT` stays at 1 or more until you COMMIT/ROLLBACK.
- A later `ROLLBACK` undoes editor statements and grid statements together; `COMMIT` makes them all permanent together.

## 7. Multiple tabs and connections

- Transactions are **independent per tab**. COMMIT in tab 1 does not touch tab 2.
- Other connections cannot see your uncommitted rows. Under SQL Server's default READ COMMITTED isolation, a query on another connection that touches your locked rows **waits (blocks)** until you commit or roll back — it does not see dirty data. *Tested:* with a lock timeout, the second connection is blocked; with `READPAST` it skips the locked rows; after COMMIT it sees the changes.
- Because uncommitted work holds locks, **leaving a transaction open in one tab can block other tabs and other users.**

## 8. Closing a tab, disconnecting, or exiting

If a tab has a pending transaction, closing the tab, using **Disconnect**, reconnecting with **Connect...**, or closing the window shows:

> This connection has an uncommitted transaction.
> **Yes** = COMMIT, **No** = ROLLBACK, **Cancel** = keep the tab open

- **Cancel** leaves everything as it was; the transaction stays active (*tested*).
- **No** (ROLLBACK) undoes the changes, then closes (*tested*).
- **Yes** commits, then closes.

If the prompt cannot be shown or is dismissed, the default is **Cancel** — the application never commits silently.

If you end the application process abnormally (crash, kill), SQL Server rolls back open transactions when it notices the connection has gone.

## 9. When a statement fails

- A failed statement does not by itself end the transaction. Many errors (such as a constraint violation) leave the transaction open (`XACT_STATE() = 1`) with earlier work intact.
- Some errors doom the transaction (`XACT_STATE() = -1`, "uncommittable"). SQL Server then rolls it back at the end of the batch, so by the time the status bar updates the tab typically shows no transaction and the data is rolled back (*tested*). The status `RollbackRequired` therefore is rarely observable.
- The status bar always reflects what SQL Server reports after the batch (`@@TRANCOUNT`, `XACT_STATE()`), not what the application assumes.

Check it yourself at any time:

```sql
SELECT @@TRANCOUNT AS trancount, XACT_STATE() AS xact_state;
SELECT CASE WHEN (@@OPTIONS & 2) = 2 THEN 'ON' ELSE 'OFF' END AS implicit_transactions;
```

Handling errors in your own scripts:

```sql
BEGIN TRY
    UPDATE dbo.Orders SET Total = Total + 1 WHERE Customer = N'Acme';
    INSERT dbo.Orders (Customer, Status) VALUES (NULL, N'New');   -- fails: NULL not allowed
    COMMIT;
END TRY
BEGIN CATCH
    SELECT ERROR_NUMBER() AS err, XACT_STATE() AS xact, @@TRANCOUNT AS trancount;
    IF XACT_STATE() <> 0 ROLLBACK;
END CATCH;
```

(All SQL examples in this guide were executed successfully on SQL Server LocalDB; see [documentation-validation.md](documentation-validation.md).)

## 10. When SQL Server disconnects

If the connection is lost (network failure, server restart, `KILL` of the session), SQL Server **discards the open transaction**: the uncommitted changes are gone. The application marks the session as lost (the connection loss was detected in a test where the session was killed). There is **no automatic reconnect** and no recovery of the lost work; reconnect with **Connect...** and re-run what you need.

Assume anything not committed before a disconnect is lost.

## 11. Identifying uncommitted changes

- The tab title ends with ` *` and the status bar shows `UNCOMMITTED (...)`.
- From SQL:

```sql
SELECT @@TRANCOUNT;                                   -- > 0 means a transaction is open on this connection
SELECT @@SPID AS my_spid;
SELECT s.session_id, s.open_transaction_count
FROM sys.dm_exec_sessions s WHERE s.open_transaction_count > 0;   -- needs VIEW SERVER STATE
```

Status values: `None` (no transaction), `OpenReadOnly` (a transaction is open but no change was detected), `OpenWithChanges`, `OpenUnknown` (a transaction is open but the application could not read change evidence — typically missing `VIEW SERVER STATE`), `RollbackRequired`, `Lost`, `Unknown`.

Because change detection uses server views that need `VIEW SERVER STATE`, without that permission an open transaction shows as `OpenUnknown`. The application treats this as pending and still warns you on close.

## 12. Recovering from transaction problems

| Situation | What to do |
|---|---|
| Unsure what is pending | `SELECT @@TRANCOUNT, XACT_STATE();` |
| Made a mistake | `ROLLBACK;` (or the Rollback button) |
| Changes look right | `COMMIT;` |
| COMMIT fails | Read the error in **Messages**; fix the cause (for example a deferred constraint or lost connection) and retry; or ROLLBACK |
| `XACT_STATE() = -1` | Run `ROLLBACK;`; a COMMIT is not allowed |
| Tab blocks others | COMMIT or ROLLBACK, or close the tab and choose ROLLBACK |
| Connection lost | Uncommitted work is gone; reconnect |
| Another session blocks you | See [troubleshooting.md](troubleshooting.md) (blocking) |

## 13. What the application does *not* guarantee

- It cannot keep a transaction alive across a lost connection, a server restart or a killed session.
- It cannot prevent blocking caused by open transactions; locking is SQL Server's behaviour.
- Statements that SQL Server does not allow inside a transaction (for example some `ALTER DATABASE` or `BACKUP` commands) behave as SQL Server dictates.
- Explicit `BEGIN TRAN` / `SAVE TRAN` in your own scripts follow SQL Server rules. COMMIT/ROLLBACK from the application end *all* levels.
- DDL (`CREATE TABLE`, etc.) participates in the same transaction under implicit transactions and is likewise not committed until you COMMIT. (Statement categories are detected by the analyzer; SQL Server remains authoritative.)
