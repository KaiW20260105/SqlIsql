# Software Requirements Specification (SRS)

**Project:** dbisql-style Interactive SQL client for Microsoft SQL Server
**Stage:** PLAN → DECISIONS approved; FEATURES not started
**Status:** Draft v0.2
**Change log:** v0.2 – added §3.3.1 (grid context-menu INSERT/UPDATE/DELETE, CRITICAL), transaction scenarios T25–T40 (§6.2), assumptions A-14…A-19, upgraded FR-GR-12 to Critical.

Conventions: `FR-` functional, `NFR-` non-functional, `A-` assumption (unconfirmed), `Q-` open question (see `open-questions.md`).
Priority: **C** = Critical, **H** = High, **F** = Future enhancement.
Priorities are proposals pending your approval.

---

## 1. Purpose and Scope

### 1.1 Purpose
A Windows desktop tool giving technical support engineers migrating from SQL Anywhere the productivity and workflow of Interactive SQL (dbisql) against Microsoft SQL Server.

### 1.2 In scope (proposed)
SQL editor, multi-statement execution, multiple result sets, row limiting, editable result grid, multi-tab/multi-connection, saved connections, history, **manual transaction control**, and productivity features (autocomplete, object explorer, formatting, export, find/filter, cancel, script save/open).

### 1.3 Out of scope (proposed, to confirm)
- Administration (backup, security management, agent jobs), query plan designers, schema designers.
- Non-SQL-Server targets (including SQL Anywhere itself).
- Automatic SQL Anywhere → T-SQL translation (see Q-compat).
- Multi-user / server component.

### 1.4 Users
Technical support engineers: SQL-literate, often working against production-like or customer databases, familiar with dbisql keyboard shortcuts and behaviour, and sensitive to accidental data changes.

### 1.5 Guiding principles
1. **Never lose or silently commit data.** Safety outranks convenience.
2. **Predictability:** what runs is what the user typed (no hidden SQL rewriting without disclosure).
3. **Responsiveness:** UI never blocks on database work.
4. **Familiarity:** dbisql muscle memory carries over where SQL Server allows.

---

## 2. Definitions

| Term | Meaning |
|---|---|
| dbisql | SQL Anywhere Interactive SQL |
| Session | One live database connection owned by one tab (or explicitly shared; see Q-session) |
| Pending transaction | Uncommitted work on a session (`@@TRANCOUNT > 0`) |
| Implicit transactions | SQL Server session mode where DML opens a transaction that must be explicitly committed |
| Row limit | User setting capping rows fetched/displayed |
| Row identity | Reliable key (PK / unique key / other) used to target exactly one row |

---

## 3. Functional Requirements

### 3.1 SQL Query Editor
| ID | Requirement | Pri |
|---|---|---|
| FR-ED-1 | Execute the full editor text as a batch. | C |
| FR-ED-2 | Execute only selected text when a selection exists. | C |
| FR-ED-3 | Support multiple statements/batches per script, including `GO` separators (client-side, as in SSMS/sqlcmd). | C |
| FR-ED-4 | Display server errors (message, number, severity, state, line, procedure) and informational messages (`PRINT`, `RAISERROR` low severity) in a message pane, with line navigation to the error location. | C |
| FR-ED-5 | T-SQL syntax highlighting. | H |
| FR-ED-6 | Keyboard shortcuts: execute, execute selection, cancel, commit, rollback, new tab, close tab, switch tab, open/save, find/replace, comment/uncomment, format. Defaults modelled on dbisql (F5/Ctrl+Enter etc. – exact map TBD). | H |
| FR-ED-7 | Standard editing: undo/redo, find/replace, line numbers, indent, comment toggle, zoom, word wrap. | H |
| FR-ED-8 | Behaviour on script error is configurable: stop vs. continue (mirrors dbisql "on error" setting). | H |
| FR-ED-9 | Show per-statement and total execution duration. | H |
| FR-ED-10 | Cancel running execution without freezing UI. | C |
| FR-ED-11 | Bracket matching, code folding, multi-caret. | F |

### 3.2 Configurable Result Row Limit
| ID | Requirement | Pri |
|---|---|---|
| FR-RL-1 | Selectable limit: 100, 500, 1000, Unlimited; custom value allowed. | C |
| FR-RL-2 | Original SQL text is never modified; limit is applied by the client fetch layer (stop reading after N rows) rather than by rewriting SQL. | C |
| FR-RL-3 | When truncated, UI clearly indicates "showing first N rows; more available" and offers "fetch more / fetch all". | C |
| FR-RL-4 | Closing/abandoning a truncated result must not leave the server streaming rows or holding locks longer than necessary. (Interaction with transactions: see Section 6.) | C |
| FR-RL-5 | Limit applies per result set; setting is global default with per-tab override. | H |
| FR-RL-6 | "Unlimited" must be safe: bounded memory behaviour (virtualised grid, spill/stream strategy, or warning threshold). | C |
| FR-RL-7 | Limit does not apply to DML affected-row counts. | C |
| FR-RL-8 | Optional "count total rows" action (separate query, opt-in). | F |

### 3.3 Editable Result Grid
| ID | Requirement | Pri |
|---|---|---|
| FR-GR-1 | Grid is read-only unless the result is provably editable (see FR-GR-2). The reason for read-only is shown. | C |
| FR-GR-2 | A result is editable only if: it originates from a single base table; the result includes all columns of a PK or a unique, non-null key (or other reliably unique identifier, see Q-identity); no aggregation/DISTINCT/GROUP BY/UNION/joins (joins: see Q-join); columns are not computed/identity-read-only/timestamp/rowversion. | C |
| FR-GR-3 | UPDATE/DELETE statements generated by the grid always use the full row identity in the `WHERE` clause. | C |
| FR-GR-4 | Every grid-generated UPDATE/DELETE verifies exactly one row affected; if ≠ 1, the operation is rolled back to a savepoint (or otherwise undone), and the user is told. Never affects multiple rows. | C |
| FR-GR-5 | Optimistic concurrency: detect that the row was changed/removed by someone else since fetch (original values and/or rowversion in the predicate). | C |
| FR-GR-6 | NULL support: explicit NULL entry/display distinct from empty string; set-to-NULL gesture; NULL rejected on NOT NULL columns client-side with clear message. | C |
| FR-GR-7 | INSERT via a new-row line; omit identity/computed/default-bearing columns as appropriate; refresh the row with server-generated values (e.g. `SCOPE_IDENTITY` / `OUTPUT`). | C |
| FR-GR-8 | DELETE selected row(s) with confirmation (configurable). | C |
| FR-GR-9 | Client-side type validation/conversion for SQL Server types (int family, decimal/money, date/time family, bit, uniqueidentifier, binary, xml, (n)varchar(max), etc.). Unsupported types are read-only. | C |
| FR-GR-10 | Configurable save behaviour: (a) apply each edit immediately to the transaction (uncommitted), (b) stage edits locally and apply on explicit "Save/Apply", (c) save on row-leave. Default TBD (Q-save). | C |
| FR-GR-11 | Grid edits execute on the **same session and transaction** as the owning tab; never commit. | C |
| FR-GR-12 | Pending (staged) edits are visually marked (changed cell, new row, deleted row) and can be reverted before applying. Detailed in §3.3.1. | C |
| FR-GR-13 | Failed edit shows the server error and leaves other staged edits intact and the transaction in a defined state. | C |
| FR-GR-14 | Grid re-query/refresh after edits must show the transaction's own uncommitted state. | H |
| FR-GR-15 | Edit of text/binary large values via a dialog. | H |
| FR-GR-16 | Copy/paste cells and ranges; paste-into-grid as multiple edits. | H |
| FR-GR-17 | Views, temp tables, computed joins editable. | F |

#### 3.3.1 Grid Context Menu: INSERT / UPDATE / DELETE (CRITICAL, added v0.2)

**Terminology (used throughout, and in the UI):**
- **Unsaved grid edit (staged):** change that exists only in the app's memory; nothing has been sent to the database.
- **Applied (executed, uncommitted):** the grid has executed the statement on the tab's session; it is part of the open transaction and still reversible by ROLLBACK.
- **Committed:** permanent.
- Row states: `Clean` · `Modified` (staged) · `New` (staged) · `PendingDelete` (staged) · `Applied` (executed, uncommitted) · `Conflict` · `Failed`.
- **Apply** sends staged edits to the database (never commits). **Revert Changes** discards staged edits only. **ROLLBACK** undoes applied, uncommitted work. These three must never be conflated in labels, dialogs, or code.

**A. Context menu**

| ID | Requirement | Pri |
|---|---|---|
| FR-GM-1 | Right-clicking the results grid shows a menu with exactly: Insert Row, Insert Multiple Rows, Update Row, Update Selected Rows, Delete Row, Delete Selected Rows, Copy Rows, Duplicate Row, Revert Changes. | C |
| FR-GM-2 | Items are enabled/disabled by selection count and editability (matrix below). A disabled item shows the reason (tooltip and status bar), e.g. "Read-only: query joins multiple tables" or "Read-only: primary key column(s) CustomerId not in result". | C |
| FR-GM-3 | The menu shows the number of rows it will act on (e.g. "Delete Selected Rows (12)"). | C |
| FR-GM-4 | The menu is reachable by keyboard (Menu key / Shift+F10) and acts on the current selection. Accelerators are displayed in the menu; defaults proposed in Q-shortcuts. | H |
| FR-GM-5 | Every menu operation goes through the same pipeline: validate → (preview/confirm) → stage → apply per save mode (FR-GR-10) → verify → state probe. No operation bypasses editability, key, or transaction rules. | C |

Enablement matrix (editable result unless stated):

| Item | Needs selection | Read-only result | Notes |
|---|---|---|---|
| Insert Row | none (uses insert position) | Disabled | Adds one `New` row |
| Insert Multiple Rows | none | Disabled | Prompts for count (cap configurable, proposed 100) |
| Update Row | exactly 1 | Disabled | Multi-column edit of one row |
| Update Selected Rows | ≥ 2 (also allowed with 1) | Disabled | Bulk set-column dialog with preview |
| Delete Row | exactly 1 | Disabled | |
| Delete Selected Rows | ≥ 1 | Disabled | |
| Copy Rows | ≥ 1 | **Enabled** | Never modifies data |
| Duplicate Row | exactly 1 (multi allowed, Q) | Disabled | Creates `New` row(s) |
| Revert Changes | ≥ 1 with staged edits (or "all") | Disabled when nothing staged | Staged edits only |

**B. Row selection**

| ID | Requirement | Pri |
|---|---|---|
| FR-GM-10 | Single-row selection (click row header or any cell). | C |
| FR-GM-11 | Ctrl+Click toggles rows; Shift+Click selects a contiguous range from the anchor; Ctrl+Shift+Click extends. | C |
| FR-GM-12 | Select All (Ctrl+A / corner button) selects all **loaded** rows (respecting an active filter: only visible rows). If the result is truncated by the row limit, any bulk operation shows "Applies to the N loaded rows only; the table contains more." | C |
| FR-GM-13 | **Right-click targeting:** right-click on a selected row keeps the whole selection; right-click on an unselected row replaces the selection with that row; right-click on header/empty area offers no row operations. The target set is captured as a snapshot when the menu opens and shown in the menu (FR-GM-3); later selection changes cannot alter it. | C |
| FR-GM-14 | Selection is tracked by row identity (key), not by display index, so sorting, filtering, scrolling, inserting, or refreshing cannot shift an operation onto another row. | C |
| FR-GM-15 | A configurable hard cap on rows per bulk operation (proposed 10,000) with a clear message when exceeded. | H |
| FR-GM-16 | Selection state is visible (highlight) and the status bar shows "N rows selected". | H |

**C. INSERT**

| ID | Requirement | Pri |
|---|---|---|
| FR-GM-20 | Insert Row adds an editable `New` row (inline, in the new-row area at the end of the grid; position configurable) without contacting the database. | C |
| FR-GM-21 | Insert Multiple Rows prompts for a count N (1…cap) and adds N `New` rows; pasting multiple clipboard rows into the grid also creates `New` rows. | C |
| FR-GM-22 | Column defaults: columns with a server default show a "(default)" placeholder and are **omitted** from the INSERT unless the user types a value; distinct from explicit NULL and empty string. | C |
| FR-GM-23 | Identity columns are read-only in new rows (shown "(auto)"); the generated value is fetched back after Apply. Explicit identity values (IDENTITY_INSERT) are not supported in v1 (F). | C |
| FR-GM-24 | Computed, `rowversion`, and unsupported-type columns are read-only and omitted. | C |
| FR-GM-25 | Explicit NULL entry is allowed only where the column is nullable. | C |
| FR-GM-26 | Validation before apply: every NOT NULL column without a default (and not identity/computed) has a value; type/length/precision checks; errors are shown per cell and block Apply for that row (not for other rows, unless all-or-nothing, FR-GM-62). | C |
| FR-GM-27 | INSERT statements are parameterised with parameter types taken from the column metadata (SQL type, length, precision, scale), never inferred from the .NET value. | C |
| FR-GM-28 | After Apply, the row is refreshed with server-generated values (identity, defaults, computed, rowversion) using a mechanism that works for tables with triggers (note: `OUTPUT` without `INTO` fails on tables with enabled triggers – design must account for this). | C |
| FR-GM-29 | Each INSERT must affect exactly 1 row; otherwise it counts as a failure (FR-GM-62). | C |

**D. UPDATE**

| ID | Requirement | Pri |
|---|---|---|
| FR-GM-30 | Cell edit stages a change; only changed columns appear in the SET list. Editing a cell back to its original value un-stages it. | C |
| FR-GM-31 | Update Row opens a single-row editor (all editable columns) whose result is staged as one row edit. | C |
| FR-GM-32 | Update Selected Rows opens a bulk dialog: choose one or more columns and a new value for each (value, NULL, or leave unchanged) applied to all selected rows. | C |
| FR-GM-33 | **Preview before execution (mandatory for bulk):** dialog shows target table, row count N, per-row old→new values for each changed column (scrollable), the parameterised SQL template with sample parameters, and the safety check result ("N rows, each addressed by key; 0 rows without key"). OK is not the default button when N exceeds the confirm threshold; above the large-operation threshold (proposed 100) the user must type the row count. Cancel leaves nothing staged. | C |
| FR-GM-34 | UPDATE statements are one parameterised statement **per row**, each with a full-key `WHERE` (plus the concurrency predicate, FR-GM-52). Set-based statements, `WHERE` clauses from non-key columns, `WHERE` clauses with `IN (…)` over many rows, and statements without a key are forbidden. | C |
| FR-GM-35 | Key columns may be edited only with a warning (FK/cascade effects); the `WHERE` uses original key values (Q-keyedit). | H |
| FR-GM-36 | Each UPDATE must affect exactly 1 row; otherwise failure (FR-GM-62). | C |
| FR-GM-37 | Parameter types follow column metadata (FR-GM-27). | C |

**E. DELETE**

| ID | Requirement | Pri |
|---|---|---|
| FR-GM-40 | Delete Row / Delete Selected Rows mark rows `PendingDelete` (strikethrough) in staged mode, or execute after confirmation in immediate mode. | C |
| FR-GM-41 | A confirmation always precedes any DELETE statement being sent, stating the table and the **number of rows** ("Delete 12 rows from dbo.Orders? This is part of your open transaction until you COMMIT or ROLLBACK"). Default button is Cancel; typed-count confirmation above the large-operation threshold. | C |
| FR-GM-42 | DELETE statements are parameterised, one per row, full-key `WHERE` plus concurrency predicate; each must affect exactly 1 row. | C |
| FR-GM-43 | A `New` (never applied) row marked for deletion is simply removed locally with no SQL. | C |
| FR-GM-44 | Warn when the table has enabled triggers or the delete may cascade (informational). | H |

**F. Copy, Duplicate, Revert**

| ID | Requirement | Pri |
|---|---|---|
| FR-GM-45 | Copy Rows copies selected rows to the clipboard (tab-separated; header option; NULL representation configurable; optional "as INSERT statements" F). Works on read-only results. | H |
| FR-GM-46 | Duplicate Row creates `New` row(s) copying values; identity/computed/rowversion are excluded; primary/unique key columns that are not identity are highlighted and must be changed before Apply (server uniqueness errors surface normally). | C |
| FR-GM-47 | Revert Changes discards staged edits for the selected rows (or all via submenu "Revert all"), restoring original values; `New` rows are removed; `PendingDelete` is cleared. It never touches the database and is labelled "Revert unsaved edits". | C |
| FR-GM-48 | Applied (executed, uncommitted) changes can be undone only by ROLLBACK (whole transaction) in v1; "undo last grid apply" via savepoint is a Future item (F). | F |

**G. Transaction behaviour (CRITICAL; builds on §3.8 and §6)**

| ID | Requirement | Pri |
|---|---|---|
| FR-GM-50 | Every grid statement executes on the **same session** as the tab's SQL editor and joins the open transaction (or opens one under implicit-transaction rules). Grid and editor DML are in one transaction; COMMIT/ROLLBACK from button, shortcut, or typed SQL affects both. | C |
| FR-GM-51 | Grid operations never commit and never roll back the whole transaction. The only rollback the grid issues is to its own savepoint on failure (FR-GM-62). | C |
| FR-GM-52 | **Concurrency detection:** each UPDATE/DELETE predicate includes the key plus either the `rowversion` value (if the table has one) or the originally fetched values of comparable columns (default proposal; Q-concurrency). Rowcount 0 triggers a follow-up classification read on the same session: *row changed by another transaction* (show current vs staged values; options Refresh row / Re-stage against current / Discard) or *row deleted*. Never auto-overwrite. | C |
| FR-GM-53 | Status bar and tab header always show transaction status plus a separate count of unsaved grid edits (e.g. "Tx: 3 changes applied, uncommitted · 5 unsaved grid edits"). | C |
| FR-GM-54 | COMMIT with staged edits present warns "N unsaved grid edits are not part of this commit" and requires confirmation; staged edits are retained. The warning is never skipped silently. | C |
| FR-GM-55 | ROLLBACK reverts applied changes; staged edits are retained and re-validated against refreshed data. Rows that were `Applied` and are rolled back are reported ("12 applied grid changes were rolled back") with an option to restore them as unsaved edits. | C |
| FR-GM-56 | Closing a tab, connection, or the app distinguishes the two cases: unsaved grid edits (Apply / Discard / Cancel) and uncommitted changes (Commit / Rollback / Cancel). The default is Cancel. There is no combined "apply and commit" shortcut. | C |
| FR-GM-57 | After COMMIT or ROLLBACK the grid refreshes (FR-GM-70). | C |
| FR-GM-58 | Grid operations are disabled while the session is executing a batch, Lost, or in the Doomed state ("Rollback required"). Staged edits survive these states. | C |
| FR-GM-59 | Deadlock victim, lock timeout, or any error that terminates the transaction: the app re-reads server state, tells the user explicitly that earlier uncommitted work (editor and grid) may be lost, and marks the affected `Applied` rows `Failed`. | C |

**H. Data safety**

| ID | Requirement | Pri |
|---|---|---|
| FR-GM-60 | Editing is disabled (with reason) unless: single base table identified reliably (server metadata **and** parsed statement agree), a PK or unique non-null index whose columns are all present in the result is available, key column types are exact-comparable (no float/real/text/ntext/image/xml/geography/sql_variant keys), and the result is not from a stored procedure, temp table, or table variable. If the two analyses disagree or are uncertain, the grid is read-only. | C |
| FR-GM-61 | **JOIN policy (v1):** results from queries with JOIN, multiple FROM sources, subqueries in the select list, `DISTINCT`, `GROUP BY`, aggregates, `UNION/INTERSECT/EXCEPT`, `PIVOT`, `FOR XML/JSON`, or columns originating from more than one table are read-only. Views are read-only in v1. Editable joins remain F (FR-GR-17). | C |
| FR-GM-62 | **Bulk failure handling:** an Apply of multiple edits executes inside a savepoint. Default **all-or-nothing**: on the first failure the app rolls back to the savepoint, reports the failing row, statement, and server error, marks that row `Failed`, leaves all other edits staged, and the transaction remains as it was before the Apply. Optional "continue on error" mode (per-row savepoints) reports a per-row result list (H). | C |
| FR-GM-63 | After every Apply (success or failure) the session state probe runs; if the savepoint rollback cannot be performed (doomed transaction, lost connection) the UI states exactly what is and is not applied. | C |
| FR-GM-64 | No statement is ever generated for UPDATE/DELETE without a complete key predicate; an internal assertion fails closed (refuses to execute) if the predicate is missing or has fewer key columns than the key. | C |
| FR-GM-65 | Rows with NULL in a key column cannot be edited/deleted (key must be non-null). | C |
| FR-GM-66 | Affected-row verification: every INSERT/UPDATE/DELETE must report exactly 1 row; any other count is a failure handled per FR-GM-62 (including count > 1 caused by unexpected triggers or key anomalies). | C |
| FR-GM-67 | Text, binary, and large values: edited via the large-value editor; values over the display threshold are never truncated on write; comparison columns that are non-comparable types are excluded from the concurrency predicate and the user is informed. | H |
| FR-GM-68 | Per-table warning when the table has triggers (rows affected outside the grid selection are possible). | H |

**I. User experience**

| ID | Requirement | Pri |
|---|---|---|
| FR-GM-70 | **Refresh after COMMIT/ROLLBACK:** the grid re-fetches its source query (original SQL text unchanged, row limit applied). Staged edits are re-based by key onto the refreshed rows, never discarded: if the base row is missing or its values differ from the edit's recorded originals the edit becomes `Conflict`. `New` rows are kept. Refresh is performed only for results originating from a plain single-table SELECT (editable results), never for arbitrary scripts. | C |
| FR-GM-71 | Visual states: Modified = highlighted row + changed-cell marker; New = distinct colour + "*" row header; PendingDelete = strikethrough; Applied = distinct "in transaction" marker; Conflict/Failed = error marker with message on hover; legend available. Colour is never the only cue (icons/text for accessibility). | C |
| FR-GM-72 | Staged edits can be cancelled before execution (Esc cancels the current cell edit; Revert Changes cancels staged edits; closing bulk dialogs discards). | C |
| FR-GM-73 | Keyboard shortcuts for insert, delete, duplicate, revert, apply, and context-menu invocation (defaults in Q-shortcuts). | H |
| FR-GM-74 | dbisql familiarity: grid editing flow, insert-row and delete-row affordances, and the status feedback mirror dbisql wording where it does not contradict SQL Server semantics. (Parity list pending Q-parity.) | H |
| FR-GM-75 | An "Apply" control with a count of staged edits and a "View pending SQL" panel that lists, read-only, the statements that will run. | H |

**Acceptance criteria (summary; executable scenarios in `feature-test-plan.md`)**

| ID | Criterion (measurable) |
|---|---|
| AC-GM-1 | The menu offers exactly the 9 items; enablement follows the matrix for 0, 1, N selected rows and for read-only results (verified for every combination). |
| AC-GM-2 | In a 1,000-iteration randomised selection test (click, Ctrl, Shift, Select All, right-click, sort, filter, scroll), the operation target equals the captured selection in 100% of runs. |
| AC-GM-3 | Single and multi-row INSERT/UPDATE/DELETE each leave the database unchanged for other sessions until COMMIT, and are fully undone by ROLLBACK; 0 commits are issued by grid code (verified by server trace and a test hook asserting no `COMMIT` in grid-generated SQL). |
| AC-GM-4 | 100% of generated UPDATE/DELETE statements contain the full key predicate and are parameterised (verified via trace across the fixture tables); a forced predicate-removal test makes the grid refuse to execute. |
| AC-GM-5 | Tables without a usable key, with duplicate rows, nullable-unique indexes, or float keys are read-only with a displayed reason; no way to edit them through any menu path. |
| AC-GM-6 | Bulk update of N rows shows a preview with N rows and values matching those later applied; after Apply exactly N rows changed (verified by diff against the database). |
| AC-GM-7 | Bulk failure injection (constraint violation on row k of N): all-or-nothing leaves the database state and pre-existing uncommitted work exactly as before the Apply; failing row identified; other edits remain staged. |
| AC-GM-8 | Concurrent modification (other session changes/deletes the row) is detected in 100% of tests; no overwrite occurs without user action. |
| AC-GM-9 | Editor DML and grid edits in the same tab commit/rollback together; a second session sees nothing before COMMIT. |
| AC-GM-10 | Close/exit prompts show the correct distinct counts (unsaved edits vs uncommitted changes) in all state combinations; default Cancel; no silent commit/rollback/discard. |
| AC-GM-11 | After COMMIT and after ROLLBACK the grid refreshes and retains 100% of staged edits (re-based or flagged Conflict). |
| AC-GM-12 | Visual states for Modified/New/PendingDelete/Applied/Conflict are distinguishable without colour (UI automation checks marker text/icon). |

### 3.4 Multiple Result Sets
| ID | Requirement | Pri |
|---|---|---|
| FR-RS-1 | Every result set from a batch is shown separately, labelled with its statement/batch order. | C |
| FR-RS-2 | Switch between results (tabs/list) via mouse and keyboard. | C |
| FR-RS-3 | Display affected-row counts per DML statement and messages in order of occurrence. | C |
| FR-RS-4 | Statements producing no result set are shown in the messages/summary, not as empty grids. | C |
| FR-RS-5 | Result sets persist until the next execution of that tab (or are pinned by user). | H |
| FR-RS-6 | Stored procedures returning multiple result sets and `OUTPUT`/return values are shown. | H |
| FR-RS-7 | A result set is correctly associated with the statement that produced it (needed for editability determination). | C |
| FR-RS-8 | Pin/compare results. | F |

### 3.5 Multiple Query Tabs
| ID | Requirement | Pri |
|---|---|---|
| FR-TB-1 | Any number of editor tabs (practical limit documented). | C |
| FR-TB-2 | Each tab has independent text, results, messages, row-limit override, and connection context. | C |
| FR-TB-3 | Each tab can connect to a different server/database; tab shows server, database, user, and transaction state. | C |
| FR-TB-4 | Switching tabs never changes the connection or transaction of another tab. | C |
| FR-TB-5 | Changing database within a tab (`USE`, selector) is reflected in the tab's context. | H |
| FR-TB-6 | Closing a tab with unsaved text or a pending transaction prompts the user. | C |
| FR-TB-7 | Tab session restore (text, connection reference — never pending transactions) at restart. | H |
| FR-TB-8 | Duplicate tab / duplicate-with-same-connection / duplicate-with-new-session. | H |
| FR-TB-9 | Detach tabs into separate windows. | F |

### 3.6 Saved Database Connections
| ID | Requirement | Pri |
|---|---|---|
| FR-CN-1 | Save connection profiles: name, server (host/instance/port), database, auth type, username, encryption/trust options, timeouts, application name, optional colour/label (e.g. PROD). | C |
| FR-CN-2 | Windows (integrated) authentication. | C |
| FR-CN-3 | SQL Server authentication. | C |
| FR-CN-4 | Passwords never stored in plaintext in any file, log, history, or crash dump; stored using OS-provided secret protection. Option to not save password. | C |
| FR-CN-5 | Automatic reconnection options (see Section 6 for transaction implications). | H |
| FR-CN-6 | Import of connections from existing tools (SSMS, ODBC DSN, dbisql). | F |
| FR-CN-7 | Entra ID / Azure SQL / MFA authentication. | F (Q-azure) |
| FR-CN-8 | Connection test button with diagnostic detail. | H |
| FR-CN-9 | Connection folders/grouping, favourites. | F |
| FR-CN-10 | Environment tagging with visual cue (e.g., red for production). | H |

### 3.7 Query History
| ID | Requirement | Pri |
|---|---|---|
| FR-QH-1 | Auto-record each executed statement/batch: SQL text, UTC+local timestamp, server, database, login (no password), duration, outcome (success/error/cancelled), affected rows. | H |
| FR-QH-2 | Search by text; filter by date range, connection/database, outcome. | H |
| FR-QH-3 | Reopen/insert a history item into the current or a new tab. | H |
| FR-QH-4 | Configurable retention (days/count/size), manual delete (single/all), and "clear on exit" option. | H |
| FR-QH-5 | Sensitive data: history storage can be disabled; statements matching configurable patterns (e.g. `PASSWORD`, `CREATE LOGIN ... WITH PASSWORD`) are redacted or skipped; history store protected at rest (Q-history-enc). | H |
| FR-QH-6 | History must not record parameter secrets or connection strings. | C |
| FR-QH-7 | Cross-session persistence. | H |
| FR-QH-8 | Favourites/snippets from history. | F |

### 3.8 Transaction Management (CRITICAL)
See Section 6 for the complete behavioural specification. Summary:

| ID | Requirement | Pri |
|---|---|---|
| FR-TX-1 | No automatic commit of DML; behaviour equivalent to dbisql with auto-commit off. | C |
| FR-TX-2 | INSERT/UPDATE/DELETE/MERGE (and other DML/DDL, see Q-ddl) implicitly begin or join a transaction on the tab's session. | C |
| FR-TX-3 | Multiple statements/batches on the same session share one transaction until COMMIT/ROLLBACK. | C |
| FR-TX-4 | Changes remain uncommitted until the user explicitly commits (COMMIT statement, button, shortcut). | C |
| FR-TX-5 | Explicit ROLLBACK (statement, button, shortcut). | C |
| FR-TX-6 | COMMIT and ROLLBACK toolbar buttons, enabled according to transaction state. | C |
| FR-TX-7 | Always-visible transaction status per tab: none / active (with `@@TRANCOUNT`, and optionally open-since time, statement count) / failed-doomed / unknown (connection lost). | C |
| FR-TX-8 | Prompt on closing a tab, closing a connection, or exiting app with pending transaction: Commit / Rollback / Cancel. Default focus is Cancel. | C |
| FR-TX-9 | Transactions are isolated per session; no two tabs implicitly share a transaction (and shared connection is not default). | C |
| FR-TX-10 | SELECT (and other read-only statements) never commit, and never end, a pending transaction. | C |
| FR-TX-11 | Grid edits participate in the same transaction. | C |
| FR-TX-12 | Correct handling of stored procedures that begin/commit/rollback, explicit `BEGIN TRAN`, nested `BEGIN TRAN`, `SAVE TRAN`, `XACT_ABORT`, `TRY/CATCH`, and errors that doom the transaction. | C |
| FR-TX-13 | Connection loss while a transaction is pending: user is told the transaction was lost (server rolls back), no silent re-execution, no silent reconnect-and-continue. | C |
| FR-TX-14 | Never silently commit pending changes under any path (including tab switch, reconnect, history re-run, export, schema refresh, autocomplete metadata queries, app crash recovery). | C |
| FR-TX-15 | Internal/metadata queries (object explorer, autocomplete, editability checks) must not run on a session with pending changes in a way that alters transaction state or take blocking locks (use separate connections or read-safe queries). | C |
| FR-TX-16 | Show lock/blocking warning when the pending transaction is long-lived (configurable threshold). | H |
| FR-TX-17 | Configurable isolation level per tab. | H |
| FR-TX-18 | Auto-commit mode as an opt-in setting per connection/tab with unmistakable indicator. Default off. | H (Q-autocommit) |
| FR-TX-19 | Distributed transactions (MSDTC). | F |

### 3.9 Additional Productivity Features
| ID | Requirement | Pri |
|---|---|---|
| FR-PR-1 | Cancel long-running queries (responsive, handles server-side cancel and result streaming). | C |
| FR-PR-2 | Display execution duration (per statement and total). | H |
| FR-PR-3 | Save/open SQL script files (encoding-aware; UTF-8/UTF-16/ANSI detection; line-ending preservation; dirty indicator). | H |
| FR-PR-4 | Export results (CSV, Excel, JSON, XML, SQL INSERT, clipboard) honouring row-limit vs. "export all" choice; export must stream and must not require loading everything in memory. | H |
| FR-PR-5 | Search/filter within results (find text, per-column filter, sort) – client-side on loaded rows with clear indication when the data is truncated. | H |
| FR-PR-6 | Object explorer: servers → databases → tables, views, procedures, functions, columns, keys, indexes; per-connection; double-click/drag name into editor; refresh. Object-explorer operations never affect user transactions (FR-TX-15). | H |
| FR-PR-7 | SQL autocomplete: keywords, objects, columns, aliases; context-aware; non-blocking; cache with refresh. | H |
| FR-PR-8 | SQL formatting with configurable style; format selection/whole script; never changes semantics. | H |
| FR-PR-9 | Show estimated/actual plan, `SET STATISTICS`, client statistics. | F |
| FR-PR-10 | Snippets, templates, bookmarks. | F |
| FR-PR-11 | Import data from file. | F |
| FR-PR-12 | Result comparison; schema compare. | F |

### 3.10 User Experience
| ID | Requirement | Pri |
|---|---|---|
| FR-UX-1 | Native Windows desktop experience (installable on supported Windows versions; Q-os). | C |
| FR-UX-2 | Layout familiar to dbisql users: SQL pane on top, results/messages/history pane below, toolbar with execute/commit/rollback. | H |
| FR-UX-3 | UI remains responsive during execution, cancellation, large result loading, and metadata loading. | C |
| FR-UX-4 | Connection and transaction indicators are always visible (status bar and tab header). | C |
| FR-UX-5 | Keyboard-driven workflow for all core actions; shortcuts discoverable and (H) customisable. | H |
| FR-UX-6 | DPI scaling, high-DPI, light/dark theme. | H/F |
| FR-UX-7 | Accessibility (screen reader, high contrast, keyboard navigation). | H |
| FR-UX-8 | Localisation. | F |

---

## 4. Non-Functional Requirements

| ID | Category | Requirement (target values proposed, to confirm) |
|---|---|---|
| NFR-1 | Data safety | Zero silent commits and zero silent data loss across all test scenarios; verified by automated tests. |
| NFR-2 | Responsiveness | UI thread never blocked >100 ms by database work; keystroke latency in editor <50 ms on a 1 MB script. |
| NFR-3 | Performance | First rows of a result displayed within 500 ms of server delivering them; 1,000-row result rendered <1 s; scroll smooth on 1 M-row loaded result set. |
| NFR-4 | Memory | Bounded memory for “unlimited” results (documented ceiling or streaming/spill approach); no unbounded growth over a 4-hour session. |
| NFR-5 | Startup | Cold start to usable editor ≤ 3 s on reference hardware. |
| NFR-6 | Security | Credentials protected via OS facilities; no secrets in logs/telemetry/history; encrypted connections supported (TLS) with explicit trust handling; least privilege for local files; SQL injection is N/A for user-typed SQL but grid-generated SQL must be parameterised. |
| NFR-7 | Reliability | Crash/kill of app never commits data (server rolls back); unsaved scripts recoverable (autosave); app must not hang on connection loss (timeouts). |
| NFR-8 | Compatibility | Supported SQL Server versions (proposal: 2016+, and Azure SQL; Q-version), editions, collations, and data types. |
| NFR-9 | Usability | A dbisql user completes connect → query → edit → commit in under 5 min without documentation (usability test). |
| NFR-10 | Maintainability | Modular, testable; transaction logic isolated and unit-testable without UI. |
| NFR-11 | Testability | Automated test suite against a real SQL Server instance (including concurrency/blocking scenarios). |
| NFR-12 | Privacy | No telemetry without consent; local-only data by default. |
| NFR-13 | Installability | Standard installer, per-user install without admin rights (proposed), upgrade preserves settings. |
| NFR-14 | Observability | Local diagnostic log with secret redaction and user-controlled verbosity. |
| NFR-15 | Accessibility | Keyboard-operable; contrast compliant. |
| NFR-16 | Scalability | Tolerates scripts of 10 MB, 1,000 statements, 100 result sets, 50 columns × 1 M rows (when unlimited) gracefully (warn/limit rather than crash). |

---

## 5. Priority Categorisation

### Critical (the product is unusable or unsafe without these)
- Editor execute / execute selection / multi-statement / error + message display / cancel
- Row limit (config, original SQL preserved, truncation indicator, safe unlimited)
- Editable grid core safety (identity, single-row guarantee, NULL, same transaction, concurrency check)
- Multiple result sets + messages + row counts
- Tabs with independent connections
- Saved connections with Windows and SQL auth and secure credential storage
- **All of Transaction Management (FR-TX-1…15)**
- Responsive UI

### High Priority
Syntax highlighting, shortcuts, history (full), autocomplete, object explorer, formatting, export, result search/filter, duration display, script save/open, auto-reconnect behaviours, environment tagging, isolation level, long-transaction warnings, tab restore, accessibility.

### Future Enhancements
Editable joins/views, code folding/multi-caret, result comparison, plans & statistics, snippets, data import, Azure Entra/MFA, connection import, detachable tabs, distributed transactions, localisation, total-row count, SQL Anywhere syntax assistance.

---

## 6. Transaction Behaviour Specification (CRITICAL)

### 6.1 Model (assumption A-TX1: to be confirmed in Decisions stage)
dbisql with auto-commit off keeps one connection per window; DML opens a transaction that persists until COMMIT/ROLLBACK. SQL Server natively autocommits each statement by default, so the application must reproduce dbisql semantics (e.g. via implicit-transaction session behaviour or by explicitly opening transactions). **The mechanism is a decision, not made here.** Whatever is chosen must satisfy the behaviours below.

### 6.2 Required behaviours (test oracle)

| # | Scenario | Required outcome |
|---|---|---|
| T1 | Execute `UPDATE` then `SELECT` | Update uncommitted; select sees own change; status = active |
| T2 | Two DML in two separate executions, same tab | Same transaction; one COMMIT commits both |
| T3 | Same data viewed from a second tab/connection | Uncommitted change not visible (or blocked) per isolation level; no cross-contamination |
| T4 | ROLLBACK | All changes since the last commit are undone; status = none |
| T5 | User script contains `COMMIT` | Commits; status updates; prior grid state refreshed |
| T6 | User script contains `BEGIN TRAN` then DML | `@@TRANCOUNT` reflects nesting; status shows count; one COMMIT of nested level does **not** commit outermost (SQL Server semantic) – UI must make this visible |
| T7 | `ROLLBACK` inside nested transaction | Rolls back everything (SQL Server semantic); UI updates |
| T8 | Stored procedure with internal COMMIT / mismatched `@@TRANCOUNT` (error 266) | Error surfaced; resulting state re-read from server; user informed |
| T9 | Error in a statement with `XACT_ABORT ON` | Transaction state re-read; if doomed (`XACT_STATE() = -1`), UI shows “must roll back” |
| T10 | Error inside `TRY/CATCH` | State re-read after batch |
| T11 | Script halts on error (stop mode) | Transaction stays open; user chooses commit or rollback; no auto rollback/commit |
| T12 | Connection drop mid-transaction | Status = lost; user notified; changes assumed rolled back by server; no silent reconnect-and-continue; reconnect creates a *new* session with an explicit warning |
| T13 | Close tab / connection / app with pending changes | Prompt (Commit/Rollback/Cancel). App crash → server rolls back |
| T14 | Cancel a running DML | Outcome (statement rolled back, transaction state) is determined and displayed, not assumed |
| T15 | Grid edits | Run on same session; become part of the same pending transaction |
| T16 | Metadata/autocomplete/object-explorer activity while changes pending | No effect on transaction; no blocking on user’s locks (or user informed) |
| T17 | DDL (CREATE/ALTER/DROP/TRUNCATE) | Transactional in SQL Server; treated like DML unless statements are non-transactional (e.g. some `ALTER DATABASE`, `CREATE DATABASE`, `BACKUP`, `VACUUM`-like) – these are detected and warned about |
| T18 | `SET IMPLICIT_TRANSACTIONS`, `SET XACT_ABORT`, `SET TRANSACTION ISOLATION LEVEL` issued by user | App respects and displays resulting effective state; does not break invariants |
| T19 | `USE otherdb` mid-transaction | Transaction continues on same session; context indicator updated |
| T20 | Connection pooling | Pooling must never return a session carrying a stale transaction or session state to a different tab |
| T21 | Application-initiated reset (e.g. reconnect, reuse) | Never occurs on a session with pending work without explicit consent |
| T22 | Row-limit truncation while rows still streaming + DML in same batch | Remaining batch completes or is drained safely; no abandoned reader holding the session in unusable state |
| T23 | `SELECT … INTO`, `EXEC`, `MERGE`, `OUTPUT` clauses | Classified correctly as transaction-opening |
| T24 | Long blocked statement | User can cancel; transaction state re-read |
| T25 | Grid INSERT/UPDATE/DELETE (single) in a tab with no open transaction | Statement runs on the tab session; transaction opens (status Open, changes counted); nothing visible to other sessions; no commit |
| T26 | Editor `UPDATE` then grid edit then editor `DELETE`, then COMMIT | All three commit together; ROLLBACK instead undoes all three |
| T27 | Bulk grid Apply (N rows), failure on row k | Rollback to the Apply's savepoint only; earlier uncommitted editor/grid work intact; transaction still open with the same `@@TRANCOUNT` |
| T28 | Grid Apply when the session had no open transaction and the Apply fails | Savepoint rollback leaves an open transaction with no changes (status "Open, no changes") or none, whichever the server reports; never a commit |
| T29 | Grid Apply under `XACT_ABORT ON` or an error that dooms the transaction (`XACT_STATE() = -1`) | Savepoint rollback not possible; UI shows "Rollback required", staged edits kept, grid ops disabled until ROLLBACK |
| T30 | Deadlock victim (error 1205) during Apply | Server rolled back the whole transaction; UI reports possible loss of earlier uncommitted work; rows marked Failed; staged edits kept |
| T31 | Connection lost during Apply | State = Lost; message states server rolled back; no replay; staged edits kept; after reconnect, re-apply requires explicit user action and conflict checks |
| T32 | User presses COMMIT with unsaved grid edits | Confirmation about excluded edits; commit only executed changes; staged edits retained |
| T33 | ROLLBACK after applied grid edits and with unsaved edits | Applied edits undone and reported; staged edits re-based/Conflict flagged; refresh done |
| T34 | Typed `COMMIT` in editor (one level) while nested count > 1 and grid `Applied` rows exist | Rows stay `Applied` (still pending); status shows remaining level |
| T35 | Grid refresh after COMMIT/ROLLBACK (executed on the tab session) | May open a read-only implicit transaction; status "Open, no changes"; no prompt on close only when read-only is positively confirmed (Q-refresh) |
| T36 | Close tab with both unsaved grid edits and uncommitted changes | Two clearly separated choices; Cancel default; nothing applied/committed/discarded without explicit choice |
| T37 | Another session modifies or deletes a row between fetch and Apply | Rowcount 0 → classified; never overwritten silently; transaction unaffected |
| T38 | Table with an UPDATE/DELETE trigger affecting other rows | Rowcount of the grid statement still 1 → success; trigger warning displayed; trigger effects participate in the same transaction |
| T39 | Grid statement hits an `AFTER` trigger that `ROLLBACK`s | Error 3609/3616 surfaced; state probe shows transaction ended; UI reports it; no silent continuation |
| T40 | Grid edit attempted while a batch is running on the tab | Disabled; no interleaving on the session |

### 6.3 Transaction state to track per session
Open/closed, `@@TRANCOUNT`, `XACT_STATE()`, isolation level, implicit-transaction setting, last-change time, count/summary of statements since the last commit (optionally listing them for the close prompt), connection health.

### 6.4 Key risk statement
SQL Server differs from SQL Anywhere in: statement-level autocommit default, nested transaction semantics, error/doomed behaviour, DDL transactionality, locking (readers block writers by default), and pooling. The product's central design challenge is faithfully presenting SQL Anywhere-like manual control on this model.

---

## 7. Multiple Connections Considerations
- One session per tab by default (assumption A-CN1); isolation between tabs is a feature, not a bug.
- Auxiliary sessions (metadata, cancel, editability probes) are separate from user sessions.
- Concurrency limits (max connections), idle timeouts, and server-side `KILL`/lock behaviour documented.
- A tab’s database context may change via `USE`; saved profile’s default database is not authoritative for the tab at run time.
- Closing the application closes all sessions after prompting.

## 8. SQL Server Compatibility Considerations
- T-SQL vs SQL Anywhere SQL: syntax (`TOP` vs `LIMIT/TOP START AT`, `ISNULL` etc.), `GO`, variables, `PRINT`, batch rules (e.g. `CREATE PROCEDURE` must be first in batch), temp tables (`#t`) session scope.
- Data types: `datetime2`, `datetimeoffset`, `money`, `uniqueidentifier`, `sql_variant`, `hierarchyid`, `geography`, `xml`, `rowversion`, `(n)varchar(max)`, UDTs.
- Collation/Unicode correctness (`N'...'`).
- Multiple Active Result Sets (MARS) trade-offs and pending-reader behaviour.
- Version differences (2016/2019/2022/Azure SQL DB lacking cross-database `USE`).
- TLS defaults (Encrypt=true in newer drivers) and certificate trust.
- Result-set metadata availability for editability detection (`sp_describe_first_result_set`, key info).

## 9. Assumptions (NOT decisions)
| ID | Assumption |
|---|---|
| A-1 | Single-user, single-machine desktop app; no server component. |
| A-2 | Target OS: currently supported Windows 10/11 x64. |
| A-3 | Target SQL Server: 2016 or later plus Azure SQL Database/Managed Instance. |
| A-4 | Users have sufficient database permissions; app does not elevate. |
| A-5 | One session per tab; sessions not shared. |
| A-6 | Auto-commit is off by default (dbisql parity). |
| A-7 | English UI initially. |
| A-8 | Users want T-SQL, not automatic SQL Anywhere dialect translation. |
| A-9 | Local storage of settings/history in user profile is acceptable. |
| A-10 | Network connectivity from client to SQL Server is available; no proxy/jump-host support needed. |
| A-11 | Grid editing is single-table only for the first release. |
| A-12 | Production-impacting mistakes are the dominant risk; safety features may trade off speed. |
| A-13 | Latest dbisql behaviour (version 16/17) is the reference. |
| A-14 | "Update Row" means a single-row multi-column editor and "Update Selected Rows" a bulk set-column dialog; both stage edits (Q-updaterow). |
| A-15 | Default save mode is stage-then-explicit-Apply; immediate and row-leave modes are options (Q-save). |
| A-16 | Grid statements are one parameterised statement per row (no set-based DML) to guarantee single-row identification. |
| A-17 | Grid refresh after COMMIT/ROLLBACK runs on the tab's session (Q-refresh). |
| A-18 | Concurrency predicate defaults to rowversion if present, else originally fetched comparable columns (Q-concurrency). |
| A-19 | Bulk apply defaults to all-or-nothing via a savepoint (Q-bulk-failure). |

## 10. Traceability and Feature Dependencies (summary)
Full dependency graph in `development-plan.md` §5.

## 11. Technical Challenges and Risks
See `development-plan.md` §3 (risk register).
