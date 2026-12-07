# Migration Guide: SQL Anywhere dbisql → SqlIsql (SQL Server)

For experienced SQL Anywhere (Sybase ASA) *dbisql* users who now work with Microsoft SQL Server.

> **Scope.** SqlIsql targets **Microsoft SQL Server**. It can also open **SQL Anywhere/Sybase ASA** tabs through an ODBC data source (Connect dialog → Database type → "SQL Anywhere / Sybase ASA (ODBC)"; choose a 64-bit DSN name or a `.dsn` file, plus User ID/Password). ASA support is **not verified against a live server**: no grid editing; the uncommitted indicator is inferred from the statements you ran; statements are split on `;` (procedure/trigger definitions stay whole); ASA commits implicitly on DDL.
>
> **Verification.** The **SQL Server** examples below were executed on SQL Server LocalDB (see [documentation-validation.md](documentation-validation.md)). The **SQL Anywhere** side is written from general product knowledge and was **not run** (no SQL Anywhere instance was available). Check against your SQL Anywhere version.
>
> The application window is incomplete: several workflows have no equivalent yet. See [user-guide.md](user-guide.md) for status.

## Workflow comparison

| Workflow | dbisql | SqlIsql today |
|---|---|---|
| Connect | Connect dialog, ODBC data sources, saved settings | **Connect...** dialog: server, optional database, Windows or SQL authentication. **No saved profiles**, no ODBC DSNs |
| Execute SQL | F9 executes | **F5**; selected text runs if there is a selection |
| Row limit | "Show at most N rows" option | **Row limit** box: 100 / 500 / 1000 (default) / 5000 / Unlimited, or type any positive number. Applied without rewriting your SQL |
| Edit result grid | Editable grid | **Engine only**; the window grid is **read-only** |
| Insert rows | Grid insert | Not in the window. Use `INSERT` |
| Update many rows | Edit rows in grid | Not in the window. Use `UPDATE ... WHERE` |
| Delete many rows | Select rows, delete | Not in the window. Use `DELETE ... WHERE` |
| COMMIT / ROLLBACK | Commit behaviour depends on the dbisql auto-commit option | **Never automatic.** Type the statement or use the toolbar buttons. See [transaction-user-guide.md](transaction-user-guide.md) |
| Multiple connections | Separate windows | **One connection per query tab**; Ctrl+T opens a tab |
| Query history | Command history | **Not implemented** |
| Multiple result sets | Result tabs | One sub-tab per set, plus a **Messages** tab |
| Save SQL scripts | Save/open `.sql` | **Not implemented** (copy the editor text yourself) |

### Transactions: the most important difference

In dbisql a statement can be committed automatically depending on its auto-commit setting. In SqlIsql, **DML never commits automatically**. Each tab runs with `SET IMPLICIT_TRANSACTIONS ON`, the transaction stays open until you `COMMIT` or `ROLLBACK`, and closing a tab with pending work prompts you. If you rely on auto-commit from dbisql, add `COMMIT;` to your scripts.

### `GO` batch separators

SqlIsql splits scripts on a line containing only `GO` (and `GO n`), like SQL Server tools. `GO` is **not** a SQL statement, so it is handled by the application, not sent to the server.

## SQL syntax differences and conversions

| Purpose | SQL Anywhere (not run here) | SQL Server (verified) |
|---|---|---|
| First row | `SELECT FIRST * FROM t ORDER BY id` | `SELECT TOP 1 * FROM t ORDER BY id` |
| Paging | `SELECT TOP 10 START AT 21 * FROM t ORDER BY id` | `SELECT * FROM t ORDER BY id OFFSET 20 ROWS FETCH NEXT 10 ROWS ONLY` |
| String concatenation | `a \|\| b` | `a + b` or `CONCAT(a, b)` |
| Aggregate list | `LIST(name, ', ')` | `STRING_AGG(name, ', ')` |
| Current time | `NOW()` / `CURRENT TIMESTAMP` | `GETDATE()` / `SYSDATETIME()` / `CURRENT_TIMESTAMP` |
| Substring position | `LOCATE(s, 'b')` | `CHARINDEX('b', s)` (argument order differs) |
| Substring | `SUBSTR(s, 2, 3)` | `SUBSTRING(s, 2, 3)` |
| Length | `LENGTH(s)` | `LEN(s)` (ignores trailing spaces; `DATALENGTH` for bytes) |
| Null handling | `ISNULL(a, b)` | `ISNULL(a, b)` or `COALESCE(a, b)` |
| Date arithmetic | `DATEADD(day, 7, d)` | `DATEADD(day, 7, d)` |
| Date difference | `DATEDIFF(day, a, b)` | `DATEDIFF(day, a, b)` |
| Date formatting | `DATEFORMAT(d, 'yyyy-mm-dd')` | `FORMAT(d, 'yyyy-MM-dd')` or `CONVERT(varchar(10), d, 120)` |
| Existence check | `IF EXISTS (SELECT ...) THEN ... END IF` | `IF EXISTS (SELECT ...) PRINT ...` — no `THEN`/`END IF` |

Verified SQL Server examples:

```sql
SELECT TOP 1 * FROM dbo.Orders ORDER BY OrderId;
SELECT * FROM dbo.Orders ORDER BY OrderId OFFSET 1 ROWS FETCH NEXT 1 ROWS ONLY;
SELECT STRING_AGG(Customer, ', ') WITHIN GROUP (ORDER BY Customer) AS names FROM dbo.Orders;
SELECT Customer + N' / ' + Status AS label, CONCAT(Customer, N' / ', Status) AS label2 FROM dbo.Orders;
SELECT GETDATE() AS now_ts, SYSDATETIME() AS now_ts2;
SELECT CHARINDEX('b', 'abc') AS pos, SUBSTRING('abcdef', 2, 3) AS sub, LEN('abc') AS len_;
SELECT ISNULL(Total, 0) AS t, COALESCE(Total, 0) AS t2 FROM dbo.Orders;
SELECT FORMAT(CAST('2024-03-05' AS date), 'yyyy-MM-dd') AS f;
SELECT CONVERT(VARCHAR(10), CAST('2024-03-05' AS date), 120) AS c;
IF EXISTS (SELECT 1 FROM dbo.Orders WHERE Status = N'New') PRINT 'has new';
SELECT DATEADD(day, 7, CAST('2024-03-05' AS date)) AS d, DATEDIFF(day, '2024-03-01', '2024-03-05') AS dd;
```

Other differences to expect (general knowledge, not tested here):

- SQL Server procedural code is Transact-SQL (`BEGIN ... END`, `DECLARE @v`, `TRY/CATCH`), not SQL Anywhere's Watcom-SQL (`BEGIN ... END`, `DECLARE v`, exception blocks).
- Variables start with `@`.
- Identifiers quote with `[brackets]` (or `"` when `QUOTED_IDENTIFIER` is ON).
- Cross-database names are `database.schema.table`.

## Checking where you are

```sql
SELECT DB_NAME() AS db, SUSER_SNAME() AS login_name, @@SERVERNAME AS server_name;
SELECT @@TRANCOUNT AS trancount, XACT_STATE() AS xact_state;
```
