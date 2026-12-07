# Development Plan

**Stage:** PLAN. No technology, framework, or architecture choices are made here; items marked *(decision pending)* are deferred to the DECISIONS stage.
**Pipeline:** Plan → Decisions → Features → Stubs → Red → Green → End-to-End Testing → Review → Documentation

---

## 1. Approach
- Deliver in vertical phases, each ending in a usable, tested increment.
- **Transaction safety is built first** and is a cross-cutting gate: no later feature merges unless the transaction invariant tests (T1–T24 in `requirements.md` §6) still pass.
- Each feature flows through the pipeline stages (Features → Stubs → Red → Green); E2E testing per phase against a real SQL Server instance; review and documentation at the end of each phase and a final hardening pass.

## 2. Functional vs. Non-Functional Split
- **Functional:** FR-ED, FR-RL, FR-GR, FR-RS, FR-TB, FR-CN, FR-QH, FR-TX, FR-PR, FR-UX (see requirements.md §3).
- **Non-functional:** NFR-1…16 (§4), with data safety (NFR-1), responsiveness (NFR-2), and memory bounds (NFR-4) as release gates.

## 3. Technical Challenges and Risk Register

| # | Risk / Challenge | Impact | Likelihood | Mitigation (approach, not decision) |
|---|---|---|---|---|
| R1 | **Silent commit paths**: autocommit defaults, connection pooling reset, driver behaviour, metadata queries, reconnects | Critical (data corruption) | Med | Central transaction-state component; invariants tested; spike on how SQL Server session/driver handles implicit vs. explicit transactions; every code path touching a session reviewed |
| R2 | SQL Server semantic mismatches vs. dbisql (nested `BEGIN TRAN`, `@@TRANCOUNT`, doomed transactions, error 266, DDL transactional, no statement-level rollback by default) | High | High | Explicit behaviour matrix (T1–T24); show `@@TRANCOUNT`/`XACT_STATE()` in UI; re-read state after every batch |
| R3 | **Locking/blocking**: pending transactions hold locks that block other tabs, metadata queries, even the same user | High | High | Separate auxiliary connections with `NOLOCK`/snapshot-safe reads *(decision pending)*; long-transaction warnings; cancel support; clear blocking messages |
| R4 | Connection loss / cancel mid-transaction leaves unknown state | High | Med | Treat state as “unknown” until re-verified; never auto-continue; fault-injection tests |
| R5 | **Editable grid correctness**: determining the source table and key from arbitrary SQL; aliasing, views, computed columns, joins | High | High | Conservative editability rules (read-only if uncertain); use server result-set metadata *(approach pending spike)*; reject ambiguity; user-facing reasons |
| R6 | Preventing multi-row updates (duplicate keys, tables without PK, case-insensitive collations, trailing space, float keys, NULL in key) | Critical | Med | Require unique non-null key; check rows affected = 1 and roll back to savepoint on violation; optimistic-concurrency predicate; collation-aware tests |
| R7 | Row limit with streaming: abandoned reader, locks held, memory for unlimited, original SQL preservation | High | Med | Client-side cutoff; defined “drain vs. cancel” behaviour; memory budget and warnings; large-result performance tests |
| R8 | Data type fidelity in the grid (datetime2 precision, money, decimal, binary, xml, geography, sql_variant, large values) | Med | High | Type matrix with round-trip tests; unsupported types read-only |
| R9 | Multi-statement script parsing (`GO`, strings/comments containing `GO`, nested comments, batch rules) and statement-to-result mapping | High | High | Dedicated script splitter with test corpus; sqlcmd/SSMS compatibility reference |
| R10 | Credential storage and history leakage of secrets in SQL text | High | Med | OS-protected storage; redaction rules; log scrubbing; security review |
| R11 | UI responsiveness during heavy loads (virtualised grids, many result sets, large scripts) | Med | Med | Background execution, streaming, performance budgets (NFR-2/3/4) |
| R12 | Autocomplete & object explorer scalability on large catalogues; permissions on metadata | Med | Med | Lazy loading, caching, cancellable queries, degrade gracefully |
| R13 | Cancellation semantics (client vs. server, blocked statements, post-cancel transaction state) | High | Med | Dedicated cancel tests incl. DML and blocked queries |
| R14 | Test infrastructure: requires real SQL Server, multiple concurrent sessions, fault injection | Med | High | Early test-environment setup *(decision pending)*; isolated test databases; CI feasibility |
| R15 | Scope creep from “replicate dbisql” (huge surface) | Med | High | Define parity list in Decisions; defer anything not in SRS |
| R16 | Pooling returns sessions with leftover state (`SET` options, temp tables, open transactions) | High | Med | Policy for pooling/non-pooling *(decision pending)*; tests T20/T21 |
| R17 | SQL Server version/edition differences (Azure SQL DB, 2016–2022) | Med | Med | Compatibility matrix; test against ≥2 versions |
| R18 | Users migrating from SQL Anywhere write SQL Anywhere syntax that fails | Med | High | Clear error display; consider syntax hints (future) |
| R19 | Accessibility & high-DPI of custom grid/editor components | Low–Med | Med | Include in acceptance criteria |
| R20 | Crash recovery: unsaved scripts, pending transactions | Med | Med | Autosave scripts; document that server rolls back pending transactions |
| R21 | **Mis-targeted bulk operations** (selection drift on sort/filter/refresh, right-click on the wrong row, select-all on a truncated result) | Critical | Med | Selection by key identity, snapshot at menu open, count shown in menu and dialogs, randomised selection tests, truncation warning |
| R22 | **Accidental mass update/delete** | Critical | Low–Med | One keyed statement per row, no set-based DML, fail-closed predicate assertion, preview, typed-count confirmation, hard cap |
| R23 | Confusing "unsaved edit" vs "applied but uncommitted" vs "committed" states leads to lost work or unintended commits | High | Med | Single terminology, separate counts/markers, separate close prompts, COMMIT warning for staged edits |
| R24 | Partial failure in bulk Apply corrupts transaction state (doomed transaction, deadlock victim, savepoint requires active transaction) | High | Med | Savepoint-per-Apply, probe after every Apply, T27–T31 tests, explicit state messages |
| R25 | Refresh after COMMIT/ROLLBACK re-runs the query: opens a read-only implicit transaction, may change results under different session context, and must preserve staged edits | Med | High | Decision Q-refresh; only for plain single-table SELECT; re-base staged edits by key; Conflict state |
| R26 | Editability analysis wrong (joins, views, aliases, hidden columns, triggers) → writes to unintended rows | Critical | Med | Two independent analyses (server metadata + parse) must agree; read-only if uncertain; ≥30 negative tests |
| R27 | Parameter type mismatch (e.g. varchar vs nvarchar, datetime vs datetime2) changes comparison semantics or plans | Med | Med | Parameter types from metadata; type-matrix tests |

## 4. Phased Roadmap

Effort is expressed in relative size (S/M/L/XL), not calendar time, since team size is unknown.

### Phase 0 – Foundations & Spikes (S–M)
**Goals:** Resolve unknowns that feed the Decisions stage; set up test environments.
- Spikes (throwaway, produce findings only): implicit/explicit transaction handling and driver behaviour; cancel behaviour; result-set metadata for editability; pooling effects; credential storage options; large-result memory behaviour.
- Test environment: SQL Server instances (versions per Q-version), seed databases covering data types, keys, collations.
- Define dbisql parity checklist.
- **Acceptance criteria**
  - Written spike findings for each of the 6 topics with reproducible scripts.
  - Test databases provisioned and reproducible by script.
  - Parity checklist approved by you.

### Phase 1 – Core Connect-Execute-Display + Transaction Engine (L) — *Critical*
**Features:** saved connections (Win + SQL auth, secure storage), single-tab editor, execute all/selection, multi-statement + `GO`, messages/errors, multiple result sets, affected-row counts, duration, cancel, row limit, **full transaction management** (commit/rollback, status, close prompts, connection loss handling), isolation between sessions.
- **Acceptance criteria**
  - Transaction tests T1–T7, T9–T15, T19, T22, T24 pass against real SQL Server; 0 silent commits across a ≥1,000-run randomised scenario suite.
  - Passwords never appear in plaintext in any app-written file, log, or history (automated scan).
  - A 10-statement script returning 3 result sets and 2 DML counts displays all in order.
  - Cancel of a 60 s query returns control in ≤2 s with UI responsive throughout (UI latency <100 ms).
  - Row limits 100/500/1000/unlimited work; the executed SQL is byte-identical to the editor text (verified via server trace/test hook).
  - Unlimited fetch of 1 M rows stays within the agreed memory ceiling (NFR-4) and UI stays responsive.
  - Windows and SQL authentication connect, fail, and report errors correctly.

### Phase 2 – Multi-Tab & Multi-Connection (M) — *Critical*
**Features:** multiple tabs, independent connection/transaction/results per tab, tab headers with connection and transaction indicators, per-tab row-limit override, close prompts, tab restore (no transactions), duplicate tab.
- **Acceptance criteria**
  - 10 simultaneous tabs against ≥3 databases/servers; actions in one tab never alter another’s text, results, or transaction (automated cross-tab tests).
  - T3, T13, T16, T20, T21 pass.
  - Closing the app with 3 tabs holding pending transactions prompts once per tab (or one aggregated dialog) and never commits without explicit choice.
  - Visual indicators verified by UI tests.

### Phase 3 – Editable Result Grid (XL; split into 3a and 3b) — *Critical*
**Features:** editability detection, key identification, single-row guarantee, optimistic concurrency, NULL handling, insert/update/delete, type validation, configurable save behaviour, pending-edit visual states, same-transaction execution, **plus (v0.2) the right-click context menu with row selection, single and multi-row INSERT/UPDATE/DELETE, bulk-update preview, Duplicate/Copy/Revert, applied-vs-unsaved distinction, and refresh after COMMIT/ROLLBACK (FR-GM-*)**.
- **3a – Edit engine (UI-free):** editability analysis, edit-intent model and row states, parameterised statement builder, savepoint-based apply/verify, concurrency classification, grid↔transaction integration, close-prompt integration.
- **3b – Grid UI:** selection model and right-click targeting, context menu and enablement, insert/duplicate/delete flows, bulk-update preview dialog, visual states, shortcuts, refresh/re-base.
- **Acceptance criteria**
  - Editable only when key conditions met; ≥30 negative cases (joins, aggregates, no key, computed, views, duplicate keys) correctly read-only with reason shown.
  - 100% of grid-generated UPDATE/DELETE include the full key predicate and are parameterised (verified by trace tests).
  - Test with a table lacking a unique constraint but containing duplicate rows: no multi-row modification possible.
  - Concurrent-modification detection test passes.
  - NULL ↔ empty string ↔ NOT NULL tests pass for all supported types.
  - Grid edits appear in the tab’s transaction; rollback reverts them; no commit occurs (T15, T25–T26).
  - All three save modes behave per spec.
  - AC-GM-1 … AC-GM-12 (requirements.md §3.3.1) pass, and test scenarios GT-* in `feature-test-plan.md` marked "Phase 3" pass, including bulk failure injection, concurrency, close prompts, and refresh/re-base.
  - Transaction scenarios T25–T40 pass on every supported SQL Server version.
  - Randomised selection test (1,000 runs) shows 0 mis-targeted operations.
  - Bulk operation of 1,000 rows: preview opens <1 s, apply completes with UI responsive (<100 ms stalls) and progress/cancel available.

### Phase 4 – History, Script Files, Export, Result Search (M) — *High*
- **Acceptance criteria**
  - Every execution recorded with timestamp, server, database, login, duration, outcome.
  - Search/filter returns correct results on 10,000 records in <300 ms.
  - Retention and delete verified (including clear-all and automatic purge).
  - Redaction rules: test corpus of ≥20 sensitive statements stored redacted/skipped per setting.
  - Export CSV/Excel/JSON of 1 M rows without exceeding the memory ceiling; round-trip data equality tests.
  - Script open/save preserves encoding, line endings; dirty prompts work.
  - Result filter/sort works and indicates truncation.

### Phase 5 – Editor Productivity: Highlighting, Shortcuts, Autocomplete, Formatting, Object Explorer (L) — *High*
- **Acceptance criteria**
  - Highlighting for T-SQL keywords, strings, comments, numbers on 1 MB script without UI lag (<50 ms keystroke).
  - Shortcut map documented; all core actions reachable by keyboard only (checked by a keyboard-only test script).
  - Autocomplete suggestions appear <300 ms on a 5,000-object database; never block the UI; never alter transaction state (T16).
  - Formatter: semantic-equivalence tests on a corpus (formatted SQL returns identical results); idempotent.
  - Object explorer lists databases/tables/views/procedures/columns/keys; refreshes; usable with limited permissions.

### Phase 6 – Hardening, Compatibility, Performance, Accessibility (M) — *High*
- SQL Server version matrix, data-type matrix, fault injection (network drop, server restart, kill session), long-run memory test, installer, accessibility audit, security review.
- **Acceptance criteria**
  - Full T1–T24 pass on all supported SQL Server versions.
  - 4-hour soak test: no memory growth >X % (X agreed in Decisions), no leaked connections.
  - Usability test: ≥5 dbisql users complete the NFR-9 scenario.
  - No Critical/High open defects; security review findings resolved.

### Phase 7 – Release Documentation & Future Backlog (S)
- User guide, dbisql-to-this-app migration guide (shortcut map, behavioural differences), admin/install guide, known limitations; backlog of Future Enhancements prioritised.
- **Acceptance criteria:** documentation reviewed against actual behaviour; every Critical/High requirement traceable to a passing test.

### Future Enhancements (unscheduled)
Editable joins/views, Azure Entra/MFA, connection import, execution plans/statistics, snippets, data import, result comparison, detachable tabs, localisation, SQL Anywhere syntax hints, distributed transactions, code folding/multi-caret, total row count.

## 5. Feature Dependency Map

```
Saved Connections ──► Session Management ──► Transaction Engine ──► (everything that executes SQL)
                                   │                 │
                                   │                 ├─► Commit/Rollback UI, Status, Close prompts
                                   │                 ├─► Editable Grid (same-session edits)
                                   │                 └─► Metadata isolation rule (FR-TX-15)
Script Splitter (GO, batches) ──► Multi-statement execution ──► Multiple Result Sets ──► Editability detection ──► Editable Grid
Execution engine ──► Cancel ──► Duration display
Row Limit ──► Streaming result reader ──► Export (stream), Result filter, Memory safety
Tabs ──► (Session per tab) ──► Per-tab context, per-tab history context
History ──► Redaction rules ◄── Secure storage design (shared with Connections)
Object Explorer + Autocomplete ──► Auxiliary connections/metadata cache ──► Saved Connections
Formatting ──► SQL parser/tokenizer ◄── Syntax Highlighting, Autocomplete, Script Splitter (may share)
Script open/save ──► Tabs
```

Critical path: Saved Connections → Session mgmt → Transaction Engine → Multi-result execution → Row limit → Tabs → Editable Grid.

## 6. Cross-Cutting Gates (every phase)
1. Transaction invariant regression suite green.
2. No plaintext secrets (automated scan).
3. UI responsiveness budget not regressed.
4. Documentation updated for the phase’s features.

## 7. Testing Strategy (outline)
- Unit: transaction state machine, script splitter, editability rules, predicate generation, redaction, retention.
- Integration: real SQL Server, multiple concurrent sessions, locks/blocking, cancel, fault injection (dropped connections).
- Property/randomised: sequences of DML/SELECT/COMMIT/ROLLBACK/edit across tabs vs. a model of expected state.
- UI/E2E: keyboard flows, tab/connection indicators, close prompts.
- Performance and soak: large result sets, many tabs, long sessions.
- Security: credential and history storage inspection.

## 8. Deliverable Traceability
Each requirement ID maps to a phase: FR-TX/FR-ED/FR-RL/FR-RS/FR-CN → Phase 1; FR-TB → 2; FR-GR → 3; FR-QH/PR-3/4/5 → 4; FR-PR-6/7/8, FR-ED-5/6 → 5; NFR hardening → 6.

## 9. Pipeline Checkpoints
After approval of this plan: **Decisions** (technology, architecture, transaction mechanism, storage, pooling, test strategy, parity list) → approval → Features → Stubs → Red → Green → E2E → Review → Documentation, repeated per phase.
