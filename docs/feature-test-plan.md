# Feature Test Plan

**Status:** Draft v0.2. Created with the grid context-menu requirement (the file did not previously exist). Detailed scenarios cover the **Editable Result Grid** (FR-GR, FR-GM) and its transaction integration. Other features are indexed in §10 and will be expanded when their Features-stage specifications are written.
**Phase:** scenarios marked **P3** must pass at the end of Phase 3; **P6** during hardening.

## 1. Approach
- All data-changing scenarios run against a **real SQL Server** with two independent test sessions: **A** = the app tab under test, **B** = an observer connection (reads committed data; also used to cause concurrency/blocking).
- Every scenario that modifies data asserts four things: (1) the generated SQL (via Extended Events/trace or a test hook), (2) the data visible to A, (3) the data visible to B, (4) the transaction state (`@@TRANCOUNT`, `XACT_STATE()`) and the app's displayed status.
- Global invariants checked in every grid test: **no `COMMIT` is issued by grid code**; every UPDATE/DELETE carries a full-key predicate; every statement is parameterised; B never sees uncommitted data under READ COMMITTED.
- Layers: engine unit tests (no DB) → engine integration tests (DB) → UI automation (FlaUI) → randomised/model-based tests.

## 2. Fixtures (created by script; no production data)
| Table | Shape | Purpose |
|---|---|---|
| `Customer` | `CustomerId INT IDENTITY PK`, `Name NVARCHAR(50) NOT NULL`, `Email NVARCHAR(100) NULL`, `Status CHAR(1) NOT NULL DEFAULT 'A'`, `Notes NVARCHAR(MAX) NULL`, `RowVer ROWVERSION`, `CreatedAt DATETIME2(3) DEFAULT SYSDATETIME()`, computed `NameUpper` | Main editable table; 500 seeded rows |
| `OrderLine` | composite PK (`OrderId`, `LineNo`), `Qty INT NOT NULL`, `Price DECIMAL(12,4)` | Composite-key tests |
| `UniqueOnly` | no PK; unique index on non-null `Code` | Alternative key |
| `NullableUnique` | unique index on nullable `Code` | Must be read-only |
| `NoKey` | heap with duplicate rows | Must be read-only |
| `FloatKey` | PK on `FLOAT` | Must be read-only |
| `CiKey` | PK `VARCHAR` with case-insensitive collation containing `'abc'` and a near-duplicate scenario `'ABC '` (trailing space) | Key comparison semantics |
| `Typed` | one column per supported type (int family, decimal, money, bit, date/time family, uniqueidentifier, binary, varbinary(max), nvarchar(max), xml, sql_variant, hierarchyid, geography) | Type fidelity; unsupported types read-only |
| `TrigAudit` | `AFTER UPDATE/DELETE` trigger writing to `AuditLog` | Trigger participation |
| `TrigOther` | trigger that updates a *different* row of the same table | Rowcount semantics, warning |
| `TrigRollback` | trigger that issues `ROLLBACK` for a marker value | T39 |
| `Parent`/`Child` | FK with and without `ON DELETE CASCADE` | Delete errors/cascade warning |
| `V_Customer` (view), `#tmp` (session temp table) | | Must be read-only in v1 |

## 3. Menu and selection (P3)
| ID | Scenario | Expected |
|---|---|---|
| GT-MENU-01 | Right-click grid of editable `Customer` result | Menu contains exactly the 9 items in the specified order |
| GT-MENU-02 | 0 rows selected (click empty area) | Row-specific items absent/disabled; Insert Row and Insert Multiple Rows enabled; Revert disabled when nothing staged |
| GT-MENU-03 | 1 row selected | Update Row, Delete Row, Duplicate Row, Copy Rows enabled; "Update Selected Rows" enabled (N=1) |
| GT-MENU-04 | 5 rows selected | Menu labels show "(5)"; Update Row / Delete Row (single-row variants) disabled; bulk variants enabled |
| GT-MENU-05 | Read-only result (join) | All edit items disabled with reason text; Copy Rows enabled |
| GT-MENU-06 | Menu invoked with Menu key / Shift+F10 | Same menu; acts on current selection |
| GT-SEL-01 | Click row | Exactly that row selected |
| GT-SEL-02 | Ctrl+Click three non-adjacent rows | Exactly those three selected; Ctrl+Click one again deselects it |
| GT-SEL-03 | Click row 3, Shift+Click row 8 | Rows 3–8 selected; Shift+Click row 5 afterwards → rows 3–5 |
| GT-SEL-04 | Ctrl+A | All loaded rows selected; status shows count; truncated result shows "loaded rows only" notice on bulk ops |
| GT-SEL-05 | Rows 2–4 selected, right-click on row 3 | Selection stays 2–4; menu count = 3 |
| GT-SEL-06 | Rows 2–4 selected, right-click on row 9 | Selection becomes row 9 only; menu count = 1 |
| GT-SEL-07 | Right-click on column header / empty area | No row operations offered |
| GT-SEL-08 | Select 3 rows, open menu, then (programmatically) change selection before choosing Delete | Operation applies to the 3 rows captured at menu open (snapshot) |
| GT-SEL-09 | Select rows, sort by another column, filter, scroll | Selection follows row identity; delete/update targets the originally selected keys |
| GT-SEL-10 | Select All with filter applied | Only visible rows selected |
| GT-SEL-11 | Selection above the bulk cap | Clear message; operation not started |
| GT-SEL-12 | Randomised model test: 1,000 sequences of click/Ctrl/Shift/Select-All/right-click/sort/filter/scroll | Operation target == expected set in 100% (AC-GM-2) |

## 4. Editability and safety (P3)
| ID | Scenario | Expected |
|---|---|---|
| GT-EDT-01 | `SELECT * FROM Customer` | Editable; key = `CustomerId` |
| GT-EDT-02 | `SELECT Name, Email FROM Customer` (key not in result) | Read-only; reason names the missing key column(s) |
| GT-EDT-03 | `SELECT CustomerId, Name AS N FROM Customer` (alias) | Editable; edits map to the right base column |
| GT-EDT-04 | Composite key table with all key columns present | Editable; predicate uses both columns |
| GT-EDT-05 | Composite key with one key column missing | Read-only |
| GT-EDT-06 | `UniqueOnly` (unique non-null index, no PK) | Editable |
| GT-EDT-07 | `NullableUnique` / `NoKey` / `FloatKey` | Read-only with reason |
| GT-EDT-08 | `JOIN`, `LEFT JOIN`, comma join, `CROSS APPLY` | Read-only (FR-GM-61) |
| GT-EDT-09 | `GROUP BY`, aggregate, `DISTINCT`, `UNION`, `PIVOT`, `FOR XML` | Read-only |
| GT-EDT-10 | Subquery in select list; CTE returning one table; derived table | Read-only unless both analyses agree it is a single base table (CTE/derived tables: read-only in v1) |
| GT-EDT-11 | View `V_Customer`, temp table `#tmp`, table variable, `EXEC proc` result | Read-only |
| GT-EDT-12 | Computed, identity, rowversion, unsupported-type columns | Cells read-only; others editable |
| GT-EDT-13 | Metadata and parse analyses disagree (test double) | Read-only (fail closed) |
| GT-EDT-14 | Row with NULL in a key column (nullable-key test table) | Row not editable/deletable |
| GT-EDT-15 | Table with triggers | Editable; trigger warning shown |
| GT-EDT-16 | Forced removal of predicate from builder (test hook) | Builder refuses; no statement sent (AC-GM-4) |
| GT-EDT-17 | Parameter typing across type matrix (`varchar` vs `nvarchar`, `datetime2(3)`, `decimal`, `money`, `uniqueidentifier`, binary) | Trace shows parameters typed from metadata; values round-trip exactly |
| GT-EDT-18 | ≥30 negative-case corpus run (AC) | All read-only with reason; none editable |

## 5. Single-row INSERT / UPDATE / DELETE (P3)
Preconditions: tab A connected with implicit transactions; `Customer` loaded; save mode = staged (S) unless noted; B observes.

### INSERT (single)
| ID | Steps | Expected |
|---|---|---|
| GT-INS-01 | Context menu → Insert Row; enter `Name='Ann'`; Apply | New row staged (marker) with no SQL until Apply. Apply sends one parameterised INSERT omitting `Status`, `CreatedAt`, identity. A sees row; **B does not**. Status "Open, 1 change". Row shows server-generated `CustomerId`, `Status='A'`, `CreatedAt`. No commit |
| GT-INS-02 | Then COMMIT | B sees row; status none; row `Clean` |
| GT-INS-03 | Instead ROLLBACK | Row gone for A and B; grid reports "1 applied grid change rolled back" |
| GT-INS-04 | Leave `Name` empty (NOT NULL, no default) | Cell error; Apply blocked for that row; no SQL sent |
| GT-INS-05 | `Email` = NULL explicit vs empty string vs untouched | NULL stored as NULL; empty string as `''`; untouched uses default/omitted (NULL if no default); UI distinguishes |
| GT-INS-06 | Type "NULL" into a NOT NULL column | Rejected client-side |
| GT-INS-07 | Try to edit identity / computed / rowversion in the new row | Not editable; shown "(auto)"/"(computed)" |
| GT-INS-08 | Explicit `Status` overriding default | INSERT includes `Status` |
| GT-INS-09 | Table with INSERT trigger | Insert-back of generated values works (no OUTPUT-with-trigger error); trigger effects part of the transaction |
| GT-INS-10 | Value too long / invalid date / out-of-range decimal | Client validation or server error shown against the row; transaction state unchanged; row `Failed`/edit remains staged |
| GT-INS-11 | Violate unique/FK constraint | Server error shown; savepoint rollback; earlier uncommitted work intact (T27) |
| GT-INS-12 | Delete a `New` unapplied row | Removed locally; no SQL |
| GT-INS-13 | Immediate save mode: complete row, leave row | One INSERT executed; no commit; marker `Applied` |

### UPDATE (single)
| ID | Steps | Expected |
|---|---|---|
| GT-UPD-01 | Edit `Name` cell of one row (staged); Apply | `UPDATE Customer SET Name=@p WHERE CustomerId=@k AND RowVer=@rv` (parameterised); rowcount 1; row `Applied`; B unchanged until COMMIT |
| GT-UPD-02 | Edit two columns of the same row | One UPDATE with both columns |
| GT-UPD-03 | Edit a cell and revert it by typing the original value | Edit un-staged; no row marker |
| GT-UPD-04 | Update Row editor: change three columns | Staged as one row edit; Apply emits one UPDATE |
| GT-UPD-05 | Set nullable column to NULL; set NOT NULL column to NULL | First stores NULL; second rejected |
| GT-UPD-06 | Update using composite key table | WHERE has both key columns |
| GT-UPD-07 | Edit key column (Q-keyedit) | Warning; WHERE uses original key; new key stored |
| GT-UPD-08 | Editor `UPDATE` earlier in the same tab, then grid update of another row, then COMMIT | Both committed together (T26) |
| GT-UPD-09 | Row modified by B (committed) after fetch; Apply | Rowcount 0 → classified "changed by another transaction"; shows current vs staged; no overwrite; options Refresh/Re-stage/Discard (T37) |
| GT-UPD-10 | Row deleted by B after fetch; Apply | Classified "deleted by another transaction"; no insert/overwrite |
| GT-UPD-11 | Table without rowversion: B changes a *non-edited* column | Detected via comparable-column predicate (per Q-concurrency default) |
| GT-UPD-12 | Table with `AFTER UPDATE` trigger | Rowcount 1; audit row written inside the same transaction; ROLLBACK removes both |
| GT-UPD-13 | `TrigOther` updates another row | Success; warning; ROLLBACK reverts both |
| GT-UPD-14 | Large text edited via large-value editor (> display threshold) | Full value written; no truncation |
| GT-UPD-15 | Duplicate-key row in `CiKey` collation case/trailing-space scenario | Statement affects exactly 1 row; otherwise failure + savepoint rollback |
| GT-UPD-16 | Immediate mode: edit cell and leave | One UPDATE executed uncommitted; staged state not left behind |

### DELETE (single)
| ID | Steps | Expected |
|---|---|---|
| GT-DEL-01 | Context menu → Delete Row | Confirmation: table, "1 row", transaction note; default button Cancel |
| GT-DEL-02 | Cancel | Nothing changed |
| GT-DEL-03 | Confirm in staged mode | Row `PendingDelete` (strikethrough); no SQL until Apply |
| GT-DEL-04 | Apply | One parameterised DELETE with full key + concurrency predicate; rowcount 1; row `Applied`-deleted; B still sees row until COMMIT |
| GT-DEL-05 | ROLLBACK | Row restored for A and B |
| GT-DEL-06 | COMMIT | Row gone for B |
| GT-DEL-07 | Delete with FK reference (no cascade) | Server error; savepoint rollback; row remains; message identifies constraint |
| GT-DEL-08 | Delete with cascade | Informational cascade warning; child rows deleted in same transaction |
| GT-DEL-09 | Row already deleted by B | Classified "deleted"; no error cascade; row marked Conflict |
| GT-DEL-10 | Delete of an unapplied `New` row | No SQL; no confirmation needed |
| GT-DEL-11 | Revert Changes on `PendingDelete` row | Strikethrough cleared; no SQL |
| GT-DEL-12 | Immediate mode delete | Confirmation then DELETE executed, uncommitted |

## 6. Multi-row INSERT / UPDATE / DELETE (P3)
### INSERT (multiple)
| ID | Steps | Expected |
|---|---|---|
| GT-MINS-01 | Insert Multiple Rows → 5 | 5 `New` rows; no SQL |
| GT-MINS-02 | Fill all 5 validly; Apply | 5 parameterised INSERTs in one savepoint; each rowcount 1; all `Applied`; identities fetched back; B sees none until COMMIT |
| GT-MINS-03 | Row 4 invalid (NOT NULL missing) | Validation blocks Apply for the batch (all-or-nothing) and highlights row 4; no SQL sent |
| GT-MINS-04 | Row 4 violates a server constraint | Rollback to savepoint: rows 1–3 not applied; failing row 4 named with server error; rows remain staged; prior uncommitted editor work intact (T27) |
| GT-MINS-05 | Continue-on-error mode (H) | Rows 1–3, 5 applied; row 4 `Failed`; per-row result list |
| GT-MINS-06 | Paste 10 rows of tab-separated text | 10 `New` rows with type conversion errors flagged per cell |
| GT-MINS-07 | Count above cap | Rejected with message |
| GT-MINS-08 | Duplicate Row on one row, then multi-select Duplicate (if enabled) | New rows excluding identity/computed/rowversion; non-identity keys highlighted until changed |
| GT-MINS-09 | ROLLBACK after Apply of 5 rows | All 5 gone; grid reports "5 applied grid changes rolled back" with restore-as-unsaved option |

### UPDATE (multiple)
| ID | Steps | Expected |
|---|---|---|
| GT-MUPD-01 | Select 20 rows → Update Selected Rows; set `Status='B'` | Preview: table, N=20, per-row old→new, SQL template + sample parameters, "20 rows each addressed by key; 0 without key"; OK is not default if above confirm threshold |
| GT-MUPD-02 | Confirm; Apply | 20 keyed UPDATEs (one per row), each rowcount 1; database diff shows exactly 20 rows changed (AC-GM-6); uncommitted; B unchanged |
| GT-MUPD-03 | Two columns across 20 rows (one set to NULL) | Both applied; NULL stored |
| GT-MUPD-04 | Cancel the dialog | Nothing staged |
| GT-MUPD-05 | N ≥ large-operation threshold (100) | Must type the row count to enable confirmation |
| GT-MUPD-06 | Select All on truncated result (limit 100 of 500) | Notice "applies to the 100 loaded rows only"; preview N=100 |
| GT-MUPD-07 | Selection includes a row changed by B | That row Conflict; with all-or-nothing, none applied (rollback to savepoint), conflict identified; other edits remain staged |
| GT-MUPD-08 | Row 7 of 20 fails (constraint) | Rollback to savepoint; DB identical to pre-Apply (verify by checksum); failing row identified (AC-GM-7) |
| GT-MUPD-09 | Mix: 3 rows with individual cell edits + bulk edit on 10 rows | Per-row final staged values merge correctly; preview reflects merged result |
| GT-MUPD-10 | Attempt to bypass: builder asked for set-based update (test hook) | Refused (A-16, FR-GM-34) |
| GT-MUPD-11 | 1,000-row bulk update | Preview <1 s; Apply progress shown; UI stays responsive; Cancel possible mid-way with defined state (state probe after cancel) |
| GT-MUPD-12 | Bulk update on table with trigger affecting other rows | Success; warning; all effects in one transaction |
| GT-MUPD-13 | Same bulk update then COMMIT then ROLLBACK attempt | COMMIT persists; ROLLBACK afterwards changes nothing (no open changes) |

### DELETE (multiple)
| ID | Steps | Expected |
|---|---|---|
| GT-MDEL-01 | Select 12 rows → Delete Selected Rows | Confirmation states "12 rows", table, transaction note; default Cancel |
| GT-MDEL-02 | Confirm (staged) | 12 `PendingDelete` rows; no SQL |
| GT-MDEL-03 | Apply | 12 keyed DELETEs, each rowcount 1; all `Applied`; others untouched (verify row count before/after = −12 exactly) |
| GT-MDEL-04 | Select All (500 loaded) → delete | Typed-count confirmation; truncated-result notice if limited; hard cap respected |
| GT-MDEL-05 | Row 5 blocked by FK | All-or-nothing rollback to savepoint; all 12 remain; failing row named |
| GT-MDEL-06 | Ctrl+Click selection of non-adjacent rows | Exactly those rows deleted (compare keys) |
| GT-MDEL-07 | Delete rows then sort/filter then Apply | Same keys deleted |
| GT-MDEL-08 | Mixed selection of `New` (unapplied) and existing rows | `New` rows removed locally; existing rows deleted; count text distinguishes |
| GT-MDEL-09 | ROLLBACK after Apply | All 12 restored |
| GT-MDEL-10 | Revert Changes before Apply | All `PendingDelete` cleared; no SQL |
| GT-MDEL-11 | Another session deletes 2 of the 12 first | Those rows classified "already deleted"; all-or-nothing → none applied; conflict list shown |

## 7. Transaction integration (P3; maps to T25–T40)
| ID | Scenario | Expected |
|---|---|---|
| GT-TX-01 | No open transaction; grid Apply | Opens transaction; `@@TRANCOUNT` ≥ 1; no autocommit (T25) |
| GT-TX-02 | Editor DML + grid Apply + editor DML; COMMIT button | One transaction; all visible to B only after COMMIT (T26) |
| GT-TX-03 | Same, ROLLBACK button | All three undone |
| GT-TX-04 | Typed `COMMIT` in editor | Same as button (one level); grid `Applied` rows become `Clean` only after probe confirms end |
| GT-TX-05 | Nested `BEGIN TRAN` in editor, grid Apply, typed `COMMIT` once | Status still open; rows stay `Applied` (T34) |
| GT-TX-06 | COMMIT with staged edits | Warning "N unsaved grid edits are not part of this commit"; confirm → commit executed changes only; staged kept (T32) |
| GT-TX-07 | ROLLBACK with staged + applied | Applied undone and reported; staged re-based; Conflict where baselines differ (T33) |
| GT-TX-08 | Close tab: staged edits only | Apply / Discard / Cancel prompt; default Cancel |
| GT-TX-09 | Close tab: uncommitted only | Commit / Rollback / Cancel; default Cancel |
| GT-TX-10 | Close tab: both | Two clearly separated sections; no combined "apply and commit"; nothing happens without explicit choice (T36) |
| GT-TX-11 | Close app with 3 tabs in mixed states | One aggregated dialog listing per-tab counts; Cancel aborts exit |
| GT-TX-12 | Apply failure with no prior open transaction | Savepoint rollback; status "Open, no changes" or none; never commit (T28) |
| GT-TX-13 | `XACT_ABORT ON` + error during Apply | "Rollback required"; grid ops disabled; staged edits kept (T29) |
| GT-TX-14 | Deadlock victim (B forces deadlock) | Reported loss of earlier uncommitted work; rows Failed; staged kept (T30) |
| GT-TX-15 | Kill session `A` mid-Apply (fault injection) | Status Lost; no replay; staged kept; reconnect = new session; explicit re-apply (T31) |
| GT-TX-16 | Grid action while batch running | Disabled (T40) |
| GT-TX-17 | Trigger issues `ROLLBACK` | Error surfaced; probe shows transaction ended; UI states it (T39) |
| GT-TX-18 | Static/trace check across the whole P3 suite | Zero `COMMIT` and zero unnamed `ROLLBACK` emitted by grid code (AC-GM-3) |
| GT-TX-19 | Isolation: B reads/updates the same rows while A holds applied changes | B blocked or sees old data per isolation level; A unaffected; metadata/probe queries never run on A's blocked path (FR-TX-15) |
| GT-TX-20 | Grid statements in a tab with read-only implicit transaction (after refresh SELECT) | Edits join it; status moves to "Open, N changes" |

## 8. Failure handling and concurrency summary (P3)
Covered above: GT-UPD-09/10/11, GT-MUPD-07/08, GT-MDEL-05/11, GT-INS-11, GT-TX-12…17. Additional:
| ID | Scenario | Expected |
|---|---|---|
| GT-FAIL-01 | Statement affects 0 rows without concurrency cause (e.g. row filtered by RLS) | Failure, savepoint rollback, message |
| GT-FAIL-02 | Statement affects >1 rows (simulated via test table with trigger/duplicate key anomaly) | Failure, savepoint rollback; no partial change persists in the Apply |
| GT-FAIL-03 | Cancel during large Apply | State probe; UI shows exactly what applied/not applied; no assumption |
| GT-FAIL-04 | Lock timeout during Apply | Error shown; savepoint rollback; staged edits kept |
| GT-FAIL-05 | Permission denied (no UPDATE right) | Error shown; grid offers read-only mode for that table after the first denial (H) |

## 9. User experience, refresh, accessibility (P3 unless noted)
| ID | Scenario | Expected |
|---|---|---|
| GT-UX-01 | Visual states: Modified, New, PendingDelete, Applied, Conflict, Failed | Distinct marker + text/icon; legend available; verified with UIA properties (AC-GM-12) |
| GT-UX-02 | Esc during cell edit | Cell edit cancelled, no staging |
| GT-UX-03 | Revert Changes on selection / "Revert all" | Only staged edits reverted; DB untouched; Applied rows unaffected |
| GT-UX-04 | Keyboard-only: Ins, Del, Ctrl+D, Menu key, Apply shortcut | Work per Q-shortcuts defaults; menu shows accelerators |
| GT-UX-05 | Pending-SQL viewer | Lists exact statements and parameters that Apply will execute |
| GT-UX-06 | Refresh after COMMIT with 2 staged edits (one on a row changed by B) | Grid reloaded with original SQL and row limit; staged edits retained; changed row flagged Conflict (AC-GM-11) |
| GT-UX-07 | Refresh after ROLLBACK | Rolled-back inserts disappear, rolled-back updates show original values; staged edits retained/flagged |
| GT-UX-08 | Refresh result opens read-only implicit transaction (Q-refresh) | Status "Open, no changes"; close does not prompt only when read-only is confirmed; otherwise prompts |
| GT-UX-09 | Refresh of a non-refreshable result (script, proc) | No auto-refresh; message |
| GT-UX-10 | Status bar and tab header counts | "Tx: N changes · M unsaved grid edits" correct after each operation |
| GT-UX-11 | High-DPI, high-contrast, screen reader on grid menu and dialogs | Operable and announced (P6) |
| GT-UX-12 | dbisql-user usability check on grid editing (5 users) | ≥4/5 complete insert/update/delete + commit unaided (P6) |

## 10. Index of tests for other features
| Feature area | Where defined |
|---|---|
| Transaction scenarios T1–T24 | requirements.md §6.2 |
| Phase 1, 2, 4–6 acceptance criteria | development-plan.md §4 |
| Detailed scenarios for editor, results, tabs, connections, history, export, productivity | To be written in the Features stage per feature, appended here |

## 11. Traceability
| Requirement | Tests |
|---|---|
| FR-GM-1…5 | GT-MENU-* |
| FR-GM-10…16 | GT-SEL-* |
| FR-GM-20…29 | GT-INS-*, GT-MINS-* |
| FR-GM-30…37 | GT-UPD-*, GT-MUPD-* |
| FR-GM-40…44 | GT-DEL-*, GT-MDEL-* |
| FR-GM-45…48 | GT-MINS-08, GT-UX-03 |
| FR-GM-50…59 | GT-TX-* |
| FR-GM-60…68 | GT-EDT-*, GT-FAIL-* |
| FR-GM-70…75 | GT-UX-* |
| AC-GM-1…12 | GT-MENU, GT-SEL-12, GT-TX-18, GT-EDT-16/18, GT-MUPD-02/08, GT-UPD-09, GT-TX-02, GT-TX-08…11, GT-UX-06, GT-UX-01 |
