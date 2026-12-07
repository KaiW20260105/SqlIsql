# Decisions (Step 2) – APPROVED (2026-12-03)

> Approved by the user. Technology table and Option C transaction architecture are adopted. Items marked **[verify]** and the Phase 0 spikes remain mandatory. Open questions without answers continue to use the proposed working defaults until answered.

**Status:** Recommendations only. Nothing is installed, no project exists, no code written.
**Inputs read:** `requirements.md`, `development-plan.md`, `open-questions.md` (unchanged since PLAN; none of the open questions have been answered yet, so every dependency on them is flagged and the proposed defaults are used as working assumptions).
**Note:** Your Task 2 prompt was cut off after "Consider: … Nested transactions, -". I evaluated the listed items (explicit COMMIT/ROLLBACK, BEGIN TRANSACTION, stored procedures, nested transactions) plus the remaining concerns in requirements §6 (errors, cancel, connection loss, pooling). Tell me if the missing items were something else.
**Verification caveat:** Licensing and behaviour statements come from my knowledge, not live lookups. Items marked **[verify]** must be confirmed by a spike or at install time (Features stage) before they are treated as fact. Exact package versions are deliberately not pinned here.

---

# TASK 1 – TECHNOLOGY DECISIONS

## D1. Language and .NET version
| Option | Pros | Cons |
|---|---|---|
| **C# on .NET 10 (LTS)** | Best Windows desktop and SQL Server ecosystem; SDK 10.0.401 already installed on this machine; LTS support window covers the project | Newest runtime: some third-party libraries lag |
| C# on .NET 8 (LTS) | Most proven | Support ends Nov 2026 (about 1 year away) – poor fit for a new project |
| C# on .NET 9 (STS) | Installed | Short support window |
| .NET Framework 4.8 | Preinstalled on Windows | Legacy; no modern SqlClient/library support |
| C++/Java/Electron | – | No advantage; larger cost for SQL Server + Windows-native UI |

**Recommend:** C# 14 / .NET 10 LTS, nullable reference types enabled, warnings-as-errors for critical analyzers *(settings details at Stubs stage)*.
**Fit:** first-class SqlClient, WPF, DPAPI/Credential Manager, async/cancellation primitives needed for the responsiveness NFRs.
**Licensing:** .NET is MIT; no cost.
**Unresolved:** Q-os (minimum Windows version – .NET 10 requires Windows 10 1607+/11 [verify]); self-contained vs framework-dependent (see D12).

## D2. Desktop UI framework
| Option | Pros | Cons |
|---|---|---|
| **WPF** | Mature, data-binding/MVVM, templating for status indicators and tab headers, UI virtualization, rich third-party editor/grid ecosystem, high-DPI scaling, UI Automation for accessibility | Dynamic-column grids need care; heavier than WinForms; no cross-platform (not required) |
| WinForms | Simple; `DataGridView` virtual mode is very good for huge row counts and editing; dbisql (Swing) has a classic look | Weak theming/DPI/dark mode; weaker binding; harder to build rich tab headers and dockable panes; aging ecosystem |
| WinUI 3 | Modern look | Tooling/packaging friction, immature editor/grid ecosystem, no good code-editor control |
| Avalonia (MIT) | Modern, AvaloniaEdit, TreeDataGrid | Cross-platform not needed; smaller ecosystem; less native a11y |
| .NET MAUI | – | Poor desktop fit |

**Recommend:** WPF with MVVM (CommunityToolkit.Mvvm, MIT) and a docking/tab layout built from standard controls (third-party docking only if the spike shows need).
**Fit:** Requirements need per-tab indicators, theming (light/dark), accessibility, and a code editor – WPF has the strongest options. Main risk is the grid (D5), which is deliberately isolated behind an interface so the grid can be swapped.
**Licensing:** WPF is MIT; CommunityToolkit.Mvvm MIT.
**Unresolved:** Q-ui (replicate dbisql look vs modern); the grid bake-off may argue for a WinForms-hosted `DataGridView` – listed as a fallback.

## D3. SQL Server connectivity
| Option | Pros | Cons |
|---|---|---|
| **Microsoft.Data.SqlClient** | Microsoft's actively developed driver; supports Windows/SQL auth (Entra later), TDS streaming `SqlDataReader`, cancellation, `InfoMessage` events, `sp_describe_first_result_set` via ADO.NET, Always Encrypted, modern TLS defaults | Encrypt-by-default means certificate-trust handling must be explicit (Q-tls) |
| System.Data.SqlClient | – | Deprecated, no new features |
| ODBC / OLE DB | Familiar to dbisql users | Slower, weaker metadata/transaction control, extra layer |
| EF Core / Dapper | Productivity | Wrong abstraction for arbitrary user SQL and multi-result streaming; hides transaction/state control |
| SMO / SqlTools ServiceLayer | Rich metadata | Heavy; not for query execution (could inform D8) |

**Recommend:** Microsoft.Data.SqlClient directly (raw `SqlConnection`, `SqlCommand`, `SqlDataReader`), wrapped by an internal session abstraction. No ORM.
**Specific settings proposed (see Task 2):** `Pooling=false` for user sessions, `ConnectRetryCount=0`, `MultipleActiveResultSets=false`, explicit `ApplicationName`, `Encrypt` per profile.
**Licensing:** MIT.
**Unresolved:** Q-version, Q-tls, Q-azure, Q-instances; verify driver behaviour for cancellation and partial-reader close in the Phase 0 spike.

## D4. SQL editor with syntax highlighting
| Option | Pros | Cons |
|---|---|---|
| **AvalonEdit** | WPF-native, MIT, highlighting via XSHD definitions (T-SQL definition included/easy to extend), completion window, folding, search panel, line numbers, undo, large-text capable | Development pace is slow (stable but not rapidly evolving); highlighting is regex-based, not parser-based |
| ScintillaNET / Scintilla | Very fast, many features, Windows Forms control (WPF via host) | Native dependency; WinForms hosting in WPF has airspace issues |
| Monaco in WebView2 | VS Code-grade editing | Web interop; async messaging; heavier; offline/packaging complexity |
| FastColoredTextBox | Easy | WinForms; limited |
| Build custom | – | Unreasonable cost |

**Recommend:** AvalonEdit, with a custom T-SQL highlighting definition and a tokenizer shared with autocomplete/`GO` splitting.
**Fit:** Native WPF integration (no hosting issues), license-clean, good enough performance for 1 MB scripts (NFR-2) **[verify in spike]**.
**Licensing:** MIT.
**Unresolved:** multi-caret/folding (Future); performance of highlighting on 10 MB scripts.

## D5. Editable results grid
This is the highest-uncertainty component (risks R5–R8, R11).

| Option | Pros | Cons |
|---|---|---|
| **WPF built-in `DataGrid`** over a custom virtual row store | No license cost; row/column virtualization; full control of edit semantics, NULL display, templates | Needs custom work: dynamic columns, NULL, type editors, paging/virtualization at ≥1 M rows; known `DataGrid` performance quirks with huge column counts |
| Commercial grids (DevExpress, Syncfusion, Telerik, ComponentOne, Infragistics) | Fast, virtualized, filtering/sorting/export built in | Per-developer commercial licenses (Syncfusion has a conditional community license); lock-in; still need custom edit semantics |
| WinForms `DataGridView` (virtual mode) hosted in WPF | Proven for large data with a virtual-mode callback | Airspace/hosting, DPI/theming issues, dated |
| Free third-party (e.g. DataGridExtensions, Xceed community) | Some helpers | Xceed's free edition is non-commercial; limited maintenance |
| Custom-drawn grid | Total control | Very high cost and a11y risk |

**Recommend (provisional):** WPF `DataGrid` bound to a custom row store (array-backed, not `DataTable`) behind an `IResultGrid` abstraction. **Make the final choice via a Phase 0 bake-off** with measurable criteria: 1 M rows × 20 columns scrolls smoothly; memory under the NFR-4 ceiling; NULL and edit semantics expressible; keyboard navigation and UIA accessibility. Fallback: a commercial grid, if budget is approved.
**Key design rule (independent of control):** the grid only produces *edit intents*; a separate, UI-free component validates editability, builds parameterised SQL, executes on the tab's session, and verifies exactly one row was affected (see Task 2).
**Licensing:** Built-in free; commercial options need budget approval.
**Unresolved:** Q-limit-semantics, Q-unlimited, Q-types, Q-join; budget for a commercial grid.

## D6. Query history storage
| Option | Pros | Cons |
|---|---|---|
| **SQLite via Microsoft.Data.Sqlite** | Single file, transactional, indexed queries, FTS5 full-text search, trivial retention deletes; MIT; no server | Not encrypted by default |
| SQLite + SQLCipher | Encryption at rest, transparent | Separate native package; licensing of specific NuGet bundles needs checking **[verify]** |
| JSON/flat files | Simple | Poor search and retention at scale; concurrency/corruption risk |
| LiteDB | Embedded document DB | Less standard tooling; weaker FTS |
| SQL Server LocalDB / SQL CE | – | Heavier or deprecated |

**Recommend:** SQLite (Microsoft.Data.Sqlite) in the per-user app-data folder, FTS5 for search, a schema-version table for migrations, and a retention job. Encryption-at-rest decision is deferred to Q-history-enc: if "yes", use SQLCipher; otherwise protect the file with per-user NTFS ACLs, and offer "disable history" and redaction (FR-QH-5).
**Fit:** meets search/filter/retention requirements (FR-QH-2/4) with a 10,000-record search target (<300 ms).
**Licensing:** Microsoft.Data.Sqlite MIT; SQLitePCLRaw Apache-2.0; SQLite public domain; SQLCipher edition **[verify]**.
**Unresolved:** Q-history-enc, Q-redaction, Q-retention, Q-history-scope.

## D7. Secure credential storage
| Option | Pros | Cons |
|---|---|---|
| **Windows Credential Manager (`CredWrite`/`CredRead`), keyed by profile GUID** | OS-managed per-user secret store; no passwords in app files, so profile files can be exported/shared safely (Q-profile-share); users can inspect/delete via Windows UI | P/Invoke wrapper or a small library needed; blob size limit (about 2.5 KB – fine for passwords) **[verify]**; roaming profile behaviour varies |
| DPAPI (`ProtectedData`, CurrentUser scope) with encrypted blob in the profile file | Simple, no P/Invoke | Secrets in the same file as config; weaker separation; tied to user+machine |
| App-managed encryption (AES) with a key in... | – | Key storage problem; rolling our own crypto – reject |
| Plaintext/Base64 | – | Prohibited by requirements |
| Azure Key Vault / enterprise vault | Centralized | Over-scoped for v1 |

**Recommend:** Windows Credential Manager (persist = current user, local machine), with DPAPI as the documented fallback if the spike shows problems. "Don't save password" option always available. Windows Authentication stores no secret at all.
**Fit:** meets FR-CN-4 and NFR-6; keeps connection profile files free of secrets.
**Hard rules:** passwords held in memory only as long as needed (connection string built at connect time), never logged, never placed in history, and the logging layer scrubs connection strings (D10).
**Licensing:** OS API – no cost; a wrapper library (if used) must be MIT/Apache **[verify]**.
**Unresolved:** Q-store (enterprise policy), Q-profile-share.

## D8. SQL autocomplete and IntelliSense
| Option | Pros | Cons |
|---|---|---|
| **Custom engine: ScriptDom + metadata cache + AvalonEdit CompletionWindow** | Full control; never touches user sessions (uses auxiliary connections, Task 2); parser from Microsoft handles T-SQL grammar; ScriptDom is MIT | We must write context detection (aliases, scope) – substantial work; ScriptDom fails on incomplete SQL, so a tolerant tokenizer is needed for the cursor context |
| Microsoft SqlTools ServiceLayer (language service used by Azure Data Studio) | Rich IntelliSense out of the box | Separate process / heavy, tied to its own connection model, harder to guarantee transaction isolation; integration cost uncertain |
| Commercial (Devart, Redgate SQL Prompt SDK) | Mature | Licensing/availability; not designed to embed |
| SMO | Metadata | Heavy and slow; not completion logic |

**Recommend:** Custom completion engine in phases: keywords → objects → columns → aliases. ScriptDom for statement parsing, tolerant token scanner at the cursor, metadata via lightweight catalog queries (`sys.objects`, `sys.columns`, etc.) on **auxiliary connections** with cache and cancellation.
**Formatting (FR-PR-8):** ScriptDom `SqlScriptGenerator` is the leading candidate. Known concern: it may not preserve comments/layout adequately **[verify in spike]**; alternatives are a custom token-based formatter. The "Poor Man's T-SQL Formatter" is AGPL – **avoid** unless licensing is accepted.
**Licensing:** ScriptDom MIT [verify]; avoid AGPL components.
**Unresolved:** acceptable formatting fidelity; autocomplete scope for v1.

## D9. Application configuration management
| Option | Pros | Cons |
|---|---|---|
| **JSON settings files in `%AppData%`, versioned schema, `Microsoft.Extensions.Options`/DI** | Human-readable, mergeable, easy migration, exportable (profiles without secrets) | Must write validation and migration |
| Registry | Legacy | Hard to export and inspect |
| `app.config`/user.config (Settings designer) | Built-in | Awkward upgrade paths and hidden locations |
| SQLite for everything | One store | Overkill; harder to hand-edit |

**Recommend:** Generic Host + DI + `Microsoft.Extensions.Configuration/Options` (MIT) with a custom settings service writing atomic (temp-file+replace) JSON files: `settings.json` (UI, row limit defaults, shortcuts), `connections.json` (profiles, no secrets), session-restore file. Defaults ship in code; schema version field for migrations; invalid file → backup + defaults with a message.
**Licensing:** MIT.
**Unresolved:** Q-limits, Q-parity (shortcut defaults), enterprise policy (machine-wide defaults) – not in v1.

## D10. Logging and error handling
| Option | Pros | Cons |
|---|---|---|
| **Microsoft.Extensions.Logging abstraction + Serilog (Apache-2.0) with rolling file sink** | Structured logs, rolling retention, easy to add redacting enricher/destructuring policy | Another dependency |
| Built-in logging only (no file provider) | Minimal | No file output |
| NLog / log4net | Mature | Equivalent; Serilog preferred for structured data |

**Recommend:** MEL + Serilog (rolling local file, user-controlled level, **no telemetry** per assumption – Q-telemetry).
**Mandatory policies:**
- Redaction filter for connection strings/passwords; SQL text logged only at an opt-in verbose level and subject to the history redaction rules.
- Layered error handling: SQL errors are *data* shown to the user (number, severity, state, line, procedure); infrastructure errors become typed results/exceptions mapped to user messages; global handlers (UI thread, task scheduler, app domain) log and show a dialog **without ever touching transaction state** (a crash never commits; the server rolls back).
- Unsaved-script autosave on unhandled exception where safe.
**Licensing:** Apache-2.0.
**Unresolved:** Q-telemetry, Q-recovery.

## D11. Unit and integration testing
| Area | Recommended | Alternatives / notes |
|---|---|---|
| Unit framework | **xUnit** (v3 if stable [verify]) – Apache-2.0 | NUnit (MIT), MSTest (MIT): equivalent; choose by team preference |
| Assertions | **Shouldly** (BSD) or AwesomeAssertions (Apache-2.0 fork) | **FluentAssertions v8+ moved to a commercial license for most uses [verify] – avoid** |
| Mocking | **NSubstitute** (BSD) | Moq had a 2023 SponsorLink controversy; avoid |
| Property/randomised tests | **FsCheck** (BSD) or hand-rolled model-based tests | Needed for the transaction scenario suite (development-plan §7) |
| SQL Server integration | **Local SQL Server Developer edition or LocalDB instance** as the primary; **Testcontainers (MIT)** with a Linux SQL Server container for CI | Windows Authentication can't be tested in Linux containers; fault injection needs the ability to kill sessions (`KILL`) and break TCP (a proxy such as Toxiproxy [verify]) |
| UI/E2E | **FlaUI** (MIT, UIA3) | Appium/WinAppDriver (less maintained) |
| Coverage/mutation | Coverlet (MIT); Stryker.NET (Apache-2.0) for the transaction state machine | Optional |
| Perf/soak | BenchmarkDotNet (MIT) + custom soak harness | |

**Recommend:** xUnit + Shouldly + NSubstitute + FsCheck; real-SQL-Server integration tests are mandatory for all transaction scenarios T1–T24 (mocks cannot prove transaction semantics); FlaUI for E2E.
**Licensing:** as listed; **[verify]** each at install time.
**Unresolved:** Q-testenv (available instances, permission to create/kill sessions, CI possibility); SQL Server licence for Developer edition (free for non-production).

## D12. Packaging and deployment
| Option | Pros | Cons |
|---|---|---|
| **Velopack** (MIT) | Per-user install (no admin), delta auto-updates, fast, signing support | Younger project; custom installer UX is limited |
| MSIX | Clean install/uninstall, Store/Intune friendly | Needs code-signing certificate; package identity/virtualization quirks; per-user file access subtleties |
| MSI via WiX | Standard enterprise deployment (GPO/SCCM) | WiX v4+ licensing (OSMF) may require fees for commercial use **[verify]**; more authoring effort |
| ClickOnce | Simple updates | Limited .NET 10 and installer control; legacy trend |
| Inno Setup / NSIS | Simple, free | No built-in updates |
| Portable zip | Easy | No upgrade story, no start-menu integration |

**Recommend:** Velopack for per-user installer + updates *(subject to Q-users/Q-os)*; produce a signed MSIX or MSI later only if enterprise deployment demands it. Publish **self-contained, x64** to avoid requiring a runtime install **[verify size/trim trade-offs]**; no trimming/AOT for WPF.
**Fit:** per-user install matches the assumption that support engineers may lack admin rights (NFR-13).
**Licensing:** Velopack MIT; a code-signing certificate is a recurring cost.
**Unresolved:** Q-users (deployment channel), code-signing certificate availability, update hosting location.

### Technology summary
| # | Area | Recommendation |
|---|---|---|
| 1 | Language/runtime | C# / .NET 10 LTS |
| 2 | UI | WPF + MVVM (CommunityToolkit.Mvvm) |
| 3 | SQL connectivity | Microsoft.Data.SqlClient (no ORM) |
| 4 | Editor | AvalonEdit |
| 5 | Grid | WPF DataGrid over custom virtual store, **confirmed by bake-off**; commercial fallback |
| 6 | History | SQLite + FTS5 (SQLCipher if encryption required) |
| 7 | Credentials | Windows Credential Manager (DPAPI fallback) |
| 8 | Autocomplete/format | Custom engine on ScriptDom + metadata cache (auxiliary connections) |
| 9 | Config | JSON files + Microsoft.Extensions.* (Host/Options) |
| 10 | Logging | MEL + Serilog with redaction; typed error handling |
| 11 | Testing | xUnit, Shouldly, NSubstitute, FsCheck, real SQL Server, FlaUI |
| 12 | Packaging | Velopack, self-contained x64 |

---

# TASK 2 – TRANSACTION ARCHITECTURE

## 2.1 Facts that drive the decision (SQL Server / SqlClient behaviour)
Items marked **[spike]** must be proven on a real server in Phase 0 before the design is final.

1. SQL Server defaults to autocommit: each statement commits unless an explicit transaction is open.
2. `SET IMPLICIT_TRANSACTIONS ON` is a **session-level** server setting: the listed statements (including INSERT/UPDATE/DELETE/MERGE, DDL such as CREATE/ALTER/DROP/TRUNCATE, and — important — **SELECT when it reads from tables**) start a transaction if none is open; that transaction stays open until an explicit `COMMIT`/`ROLLBACK`. After it ends, the next qualifying statement starts a new one. This is the dbisql model.
3. Under implicit mode, `BEGIN TRAN` while a transaction is open **increments** `@@TRANCOUNT`; `COMMIT` decrements by one and only the outermost commit makes data permanent; `ROLLBACK` (without savepoint name) rolls back **everything** and sets `@@TRANCOUNT` to 0.
4. `SELECT @@TRANCOUNT` (no table reference) should not itself start a transaction **[spike]**, so a cheap state probe is possible.
5. SqlClient's `SqlTransaction` is a client-side object bound to the connection. If user SQL executes `COMMIT`/`ROLLBACK` inside a batch, the server transaction ends and the `SqlTransaction` object becomes invalid (zombied via TDS environment-change tokens), so later commands that reference it fail. Hence an application-managed `SqlTransaction` cannot coexist with user-typed transaction statements.
6. `SqlClient` **idle connection resiliency** (`ConnectRetryCount` default 1) can silently reconnect a broken idle connection. Recovery is documented as not possible with open transactions [verify], but the default is still dangerous for session-state assumptions, so it must be disabled for user sessions.
7. Connection pooling resets session state (`sp_reset_connection`), including SET options such as `IMPLICIT_TRANSACTIONS`, and rolls back open transactions when a pooled connection is returned. Pooling therefore conflicts with "session == tab lifetime".
8. Cancel (`SqlCommand.Cancel`) sends an attention signal: the current statement is rolled back and the batch aborted, but the transaction is **not** automatically ended (unless `XACT_ABORT ON`) **[spike]**.
9. A stored procedure that exits with a different `@@TRANCOUNT` than at entry raises error 266. A procedure that issues `COMMIT` when the user's transaction was already open **commits the user's pending work**; the application cannot prevent this since it is user-authored SQL. It must be *detected and reported*.
10. Errors may leave the transaction "doomed" (`XACT_STATE() = -1`, e.g. with `XACT_ABORT ON`): only rollback is allowed.
11. Closing a `SqlDataReader` before it is exhausted drains the remaining rows (slow for huge sets) unless the command is canceled first; canceling aborts the *remaining statements of the batch* too.

## 2.2 Option A – Server-side `IMPLICIT_TRANSACTIONS ON`
| Aspect | Assessment |
|---|---|
| DML never autocommits | **Enforced by the server**, regardless of how the DML is issued (direct, `EXEC` proc, dynamic SQL, trigger paths). Safe by default. |
| Multiple DML share one transaction | Yes (until commit/rollback) |
| User `COMMIT`/`ROLLBACK` statements | Work natively; after them, the next DML in the same batch or later starts a new transaction (dbisql-like) |
| `BEGIN TRAN` | Works; increments `@@TRANCOUNT`; nested semantics are native SQL Server |
| Stored procedures | Native behaviour; proc-level `SET IMPLICIT_TRANSACTIONS` changes revert on exit [verify]; internal COMMIT possible → must detect |
| Nested transactions | Native; requires UI to show the count |
| SELECT | Does not commit; **but** a table SELECT opens a (read-only) transaction → state shows "open" without changes. Needs read-only detection. Under REPEATABLE READ/SERIALIZABLE/snapshot isolation that read-only transaction can retain locks or version store, so it must be visible and manageable. |
| Grid edits | Run on the same session, natively join the transaction (no `SqlTransaction` object needed) |
| Weaknesses | (1) User can run `SET IMPLICIT_TRANSACTIONS OFF` and silently revert to autocommit. (2) Setting must be applied on every new session and re-applied after any pool reset. (3) The client isn't told directly about transaction state, so it must be probed. (4) Table SELECTs open transactions. |

## 2.3 Option B – Application-managed (`SqlConnection.BeginTransaction`)
| Aspect | Assessment |
|---|---|
| DML never autocommits | Only if the app starts a transaction **before** DML. Detecting DML from text is unreliable (`EXEC proc`, dynamic SQL, triggers, `MERGE`, `SELECT INTO`): a misclassified statement autocommits **silently** → violates the critical requirement. Mitigation (always open a transaction before every execution) makes it equivalent to A but with client-side objects. |
| User `COMMIT`/`ROLLBACK` | Breaks the `SqlTransaction` object (fact 5); the app must intercept/rewrite user SQL, or re-begin after each batch. |
| Mid-batch COMMIT then more DML | After the user's `COMMIT` in the same batch, the remaining statements **autocommit** (no implicit restart). Example: `UPDATE a; COMMIT; UPDATE b;` leaves `b` committed silently. Not dbisql-compatible and unsafe. |
| `BEGIN TRAN`, nested, procs | Desynchronizes the driver's transaction view; error-prone; relies on parsing |
| Grid edits | Simple: pass the same `SqlTransaction` |
| Strength | Deterministic client knowledge; clean API for app-originated operations |
| Weakness | Safety depends on correct SQL classification and rewriting. Rejected as the primary mechanism. |

## 2.4 Option C (recommended) – Server-enforced implicit transactions + server-truth state tracking + app-issued COMMIT/ROLLBACK
Use Option A as the **enforcement mechanism** and add application-level observation and guardrails. `SqlTransaction` objects are **not used** for user work.

### Session model
- **One user session = one dedicated physical connection per tab** (resolves Q-session as "strict, no sharing"). Created with `Pooling=false`, `ConnectRetryCount=0`, MARS off.
- Immediately after open, issue `SET IMPLICIT_TRANSACTIONS ON`; verify with `@@OPTIONS & 2` (bit value to confirm [spike]). A session that fails this check is not usable.
- **Auxiliary connections** (object explorer, autocomplete, editability probes such as `sp_describe_first_result_set`, key lookups) are *separate* connections, never the user session (FR-TX-15). They use short `LOCK_TIMEOUT` and, where valid, read-uncommitted/snapshot-safe reads; blocked metadata calls degrade gracefully and tell the user that locks are blocking.

### Session state machine (UI-independent, unit-testable)
States: `Disconnected → Idle(NoTx) → Running → Idle(OpenTx: ReadOnly | HasChanges | Unknown) → … ; Doomed; Unknown (after cancel/error); Lost (connection broken)`.
After **every** batch (success, error, or cancel) the session runs a *state probe* on the same connection: `@@TRANCOUNT`, `XACT_STATE()`, `@@OPTIONS & 2`, current database, and (permission permitting) whether the transaction has written log records (`sys.dm_tran_database_transactions`, needs VIEW SERVER STATE / VIEW DATABASE STATE – else reported as "unknown", treated conservatively) **[spike]**. The state shown in the UI always comes from the server probe, not from app guesses.

### Behaviour decisions (each traceable to requirements §6 scenarios)
| Concern | Decision |
|---|---|
| DML autocommit (T1/T2) | Prevented by server session setting. App does not rewrite SQL. |
| COMMIT/ROLLBACK buttons and shortcuts (FR-TX-6) | Execute `COMMIT`/`ROLLBACK` on the session. **Button semantics: "Commit all" / "Rollback all"** – i.e. repeat until `@@TRANCOUNT = 0` (equivalent to dbisql's single transaction). Tooltip/status explains this. Disabled when state is NoTx; enabled and visually prominent when Open. |
| User-typed `COMMIT`/`ROLLBACK` | Executed as written (pure SQL Server semantics: one level only for `COMMIT`). Status shows the remaining count so a still-pending nested transaction is never hidden (T6/T7, Q-nested). |
| SELECT (T10) | Never issues commit/rollback. If a table SELECT opens a read-only transaction, state = `Open (no changes detected)`. |
| Read-only open transaction | Marked distinctly. At close: prompt skipped only when read-only is **positively confirmed**; if detection is unavailable, prompt. The app never automatically commits. |
| `SET IMPLICIT_TRANSACTIONS OFF` in user script | Detected by tokenizer before send → warning dialog that manual mode is being disabled; probe after every batch re-checks `@@OPTIONS`; if off, status shows a red **AUTOCOMMIT** indicator and offers to re-enable. Never silently re-enabled or ignored. (Q-autocommit: separate, explicit per-tab opt-in mode may reuse this state.) |
| `BEGIN TRAN` / nested (T6) | Native; status shows `Tx level N`. |
| Stored procedures (T8) | Native. After the batch, compare transaction identity/count to pre-batch values; if the transaction ended during the batch (e.g. a proc committed), show a persistent notice: "Transaction ended during execution (committed/rolled back by script)". Error 266 is displayed verbatim plus the state probe. |
| Errors, `XACT_ABORT`, `TRY/CATCH` (T9/T10) | Probe after the batch; `XACT_STATE() = -1` → status "Rollback required", commit disabled. |
| Script stop-on-error (T11) | Transaction left open; no automatic rollback or commit. |
| Cancel (T14/T24) | `SqlCommand.Cancel()`, then probe; state displayed, not assumed. |
| Row-limit truncation (T22) | Truncate by stopping reads, but a reader close would drain, and a cancel would kill the remaining batch statements. Rule: if the truncated result is the last statement in the batch (determined by parse), cancel; otherwise keep consuming/discarding rows (with a Stop button) so later statements, including DML, still execute. Needs Q-limit-semantics confirmation. |
| Grid edits (T15) | Parameterised statements on the same session, no `SqlTransaction`. Per-edit protection: key predicate + optimistic-concurrency columns; `@@ROWCOUNT` must be exactly 1, otherwise roll back to a savepoint. Because `SAVE TRANSACTION` requires an active transaction, the edit batch is `IF @@TRANCOUNT = 0 BEGIN TRAN; SAVE TRAN grid_edit; …` and rolls back to `grid_edit` on failure **[spike]**. The edit transaction remains pending afterwards. |
| Closing tab / connection / app (T13) | Probe first. If open: prompt **Commit / Rollback / Cancel** (default Cancel). Commit/Rollback executes on the session, verifies `@@TRANCOUNT = 0`, then closes. Application exit aggregates all tabs in one dialog (Q-close pending). Session closing without choice is impossible (Cancel aborts the close). |
| Connection loss (T12) | Any broken-connection error marks the session `Lost`. The UI says: "Connection lost. Uncommitted changes in this tab were rolled back by the server." The tab never auto-reconnects when a transaction was pending; user-initiated reconnect creates a **new** session, clearly labelled, and does not replay SQL. Auto-reconnect is allowed only for idle sessions with no transaction (Q-conn-loss). Optional heartbeat (about 30 s) probe for sessions with pending changes, skipped while busy. |
| Crash/kill | Server rolls back; documented. No "recovery" of transactions is attempted (would risk replaying). Script text is recovered separately from autosave. |
| Pooling (T20/T21) | Not used for user sessions. If pooling is ever enabled, `SET IMPLICIT_TRANSACTIONS ON` must be re-applied on every checkout and tested. |
| Isolation level (FR-TX-17) | Default server default (READ COMMITTED); per-tab setting applied on the session and re-verified in the probe. Locking behaviour surfaced via long-transaction warnings. |
| DDL (T17, Q-ddl) | Participates in the transaction (SQL Server semantics). Statements that cannot run in a transaction (e.g. `CREATE DATABASE`, `ALTER DATABASE`, `BACKUP`) produce a server error; the app shows it and does not retry outside a transaction. Detect-and-warn is a possible enhancement. |
| `USE db` (T19) | Executes natively; probe updates the tab's database context. |
| Isolation between tabs (T3) | Guaranteed by dedicated physical connections. |
| Execution transparency | The app never rewrites the user's SQL text. All app-issued commands (probe, COMMIT, ROLLBACK, grid statements) are separate, identifiable commands, and visible in an optional diagnostics log. |

### Why Option C
- Safety by construction: the *server* prevents autocommit, so classification mistakes cannot silently commit.
- Faithful to dbisql: mid-script COMMIT followed by more DML starts a new transaction.
- No fragile coupling to `SqlTransaction` object lifetime.
- Observability: UI state is always derived from `@@TRANCOUNT`/`XACT_STATE()` etc., which also handles user-authored transaction control and procedure behaviour.

### Residual risks
1. User SQL can still commit (explicit `COMMIT`, procs, `SET IMPLICIT_TRANSACTIONS OFF`, DDL that implicitly commits in some contexts) – mitigated by detection and messaging; cannot be prevented without restricting SQL (not proposed).
2. Read-only transactions opened by SELECT – mitigated by read-only detection; permission-dependent.
3. Probe cost (one extra round trip per batch) – acceptable; measure in the spike.
4. Row-limit/cancel interplay with multi-statement batches – needs the parse-based rule above.
5. Behaviour variations across SQL Server versions/Azure SQL – verify in the matrix.

### Phase 0 spikes required to finalise this decision
1. Confirm `IMPLICIT_TRANSACTIONS` list, nested `BEGIN TRAN`, and `SELECT @@TRANCOUNT` not opening a transaction on 2016/2019/2022 and Azure SQL.
2. Verify the state-probe contents and permission requirements, and read-only detection.
3. Verify cancel semantics for SELECT, DML, blocked statements, with and without `XACT_ABORT`.
4. Verify `ConnectRetryCount=0`, `Pooling=false`, and network-drop behaviour, including error classification for `Lost`.
5. Verify mid-batch COMMIT followed by DML under implicit mode.
6. Verify `SAVE TRAN` flow for grid edits and the "exactly one row" check.
7. Verify partial-reader close/drain behaviour and the parse-based truncation rule.
8. Verify stored procedure COMMIT behaviour and error 266 reporting.
9. (Grid, added v0.2) Verify editability analysis inputs: `sp_describe_first_result_set` source columns vs `SqlDataReader.GetSchemaTable` with `KeyInfo`, on single table, aliased columns, views, joins, computed/identity/rowversion columns; temp-table visibility from auxiliary connections.
10. (Grid) Verify savepoint flow when no transaction is open (`IF @@TRANCOUNT = 0 BEGIN TRAN; SAVE TRAN …`), rollback to savepoint, deadlock victim, `XACT_ABORT ON`, and trigger-issued rollback (T27–T31, T39).
11. (Grid) Verify identity/default fetch-back with triggers (`OUTPUT INTO` vs `SCOPE_IDENTITY()` + re-select) and `@@ROWCOUNT` semantics with triggers.
12. (Grid) Verify refresh-after-COMMIT behaviour on the session vs an auxiliary connection (Q-refresh), including the read-only implicit transaction it opens.
13. (Grid) Measure per-row parameterised statement throughput for 1,000 / 10,000-row bulk operations; decide on batching several keyed statements per round trip while preserving per-row `@@ROWCOUNT` verification.

---

## 2.5 Amendment v0.2 – Grid context-menu operations (requires approval of this amendment)

The Step 2 approval covered Sections 2.1–2.4. The new CRITICAL requirement (requirements.md §3.3.1, FR-GM-*) reinforces Option C and adds the following design consequences. Nothing here changes the approved technology choices (D1–D12).

### Impact on existing decisions
| Existing decision | Impact |
|---|---|
| Option C (server-enforced implicit transactions) | Confirmed. Grid statements run on the tab session with no `SqlTransaction` object, so grid and editor DML share one transaction by construction (FR-GM-50). |
| D5 grid component | The grid control stays replaceable. It only emits **edit intents** (insert/update/delete/revert with row identities); all validation, SQL generation, and execution live in a UI-free *Grid Edit Engine*. The context menu, selection snapshot, and preview dialogs are UI-layer concerns bound to that engine. The Phase 0 grid bake-off adds criteria: Ctrl/Shift/range selection, keyboard-invoked context menu, per-row styling (Modified/New/PendingDelete/Applied/Conflict), row-header markers, and selection by row identity. |
| D3 SqlClient | Parameters must carry explicit `SqlDbType`, size, precision, and scale from column metadata (FR-GM-27). |
| State machine (2.4) | Extended: session state now also exposes **GridChangeSet** (counts of Staged / Applied / Failed / Conflict rows). `Applied` rows are cleared only when the state probe confirms the transaction ended (COMMIT or ROLLBACK), never on assumption. |
| Close/exit prompts | Two independent checks (FR-GM-56): staged edits (Apply / Discard / Cancel) and open transaction (Commit / Rollback / Cancel). |
| Auxiliary connections | Used for editability metadata (`sp_describe_first_result_set`, key/index/trigger catalog lookups). Temp tables (not visible to other connections) are therefore read-only in v1. |
| Never rewrite user SQL | Key columns must already be in the result set. If not, the grid is read-only and tells the user which key columns to add to the SELECT. |

### Grid Edit Engine (conceptual components, UI-free)
1. **EditabilityAnalyzer** – combines server metadata and a ScriptDom parse of the executed statement; both must agree (single base table, no join/aggregate/DISTINCT/UNION, key present, key types comparable). Output: Editable(table, key columns, column capabilities) or ReadOnly(reason). Fails closed.
2. **ChangeSet** – per-result set of rows with states `Clean/Modified/New/PendingDelete/Applied/Conflict/Failed`, original values (for concurrency and Revert), keyed by row identity.
3. **StatementBuilder** – produces one parameterised INSERT/UPDATE/DELETE per row; UPDATE/DELETE require the full key predicate plus the concurrency predicate; an assertion refuses to emit any UPDATE/DELETE otherwise (FR-GM-64).
4. **ApplyCoordinator** – executes a set of statements on the tab's session under a savepoint: `IF @@TRANCOUNT = 0 BEGIN TRAN; SAVE TRAN grid_apply;` then each statement with an exact-1-row check; on failure `ROLLBACK TRAN grid_apply` (all-or-nothing default), then the state probe. Never issues `COMMIT` or an unnamed `ROLLBACK`; a unit/trace test enforces this.
5. **ConcurrencyClassifier** – on rowcount 0, reads the row by key on the same session to classify changed-by-other vs deleted.
6. **RefreshRebaser** – after a confirmed COMMIT/ROLLBACK, re-runs the original query (row limit applied) and re-bases staged edits by key, producing `Conflict` where baselines differ.
7. **SelectionSnapshot** (UI-layer service) – immutable set of row identities captured at menu-open or dialog-open time.

### Decision points introduced (need your confirmation, see open-questions §H)
- **Refresh connection (Q-refresh):** after COMMIT/ROLLBACK the refresh SELECT, executed on the tab session under implicit transactions, opens a read-only transaction ("Open, no changes"). Alternative: refresh on an auxiliary connection. Trade-offs: session refresh preserves session settings/isolation/`USE` context and works when a nested level remains; auxiliary refresh avoids the read-only transaction but can differ in context and may be blocked by others' locks. Proposed: tab session.
- **Bulk failure policy (Q-bulk-failure):** all-or-nothing by default.
- **Update Row semantics (Q-updaterow)** and **thresholds (Q-thresholds)**.

### Added risks
R21–R27 in development-plan.md §3. New Phase 0 spikes 9–13 above.

---

# Disposition of Open Questions (proposed working defaults)
| Question | Proposed resolution | Needs your confirmation |
|---|---|---|
| Q-session | Strict one session per tab; no sharing | Yes |
| Q-autocommit | Opt-in per tab, default off, red indicator | Yes |
| Q-ddl | Transactional (SQL Server semantics), server errors surfaced | Yes |
| Q-nested | Show real `@@TRANCOUNT`; buttons are "commit all/rollback all" | Yes |
| Q-conn-loss | No reconnect-and-continue with pending work; auto-reconnect only when idle | Yes |
| Q-close | Per-tab prompt, default Cancel; aggregated dialog on app exit | Yes |
| Q-isolation / Q-longtx | Server default; 5-minute warning | Yes |
| Q-identity / Q-join / Q-save | PK or unique non-null index; single table; stage-then-apply (all modes offered) | Yes |
| Q-updaterow / Q-refresh / Q-bulk-failure / Q-thresholds / Q-keyedit / Q-shortcuts (v0.2) | See open-questions §H | Yes |
| Q-limit-semantics / Q-unlimited | Stop fetching at N + "fetch more"; warn at 1 M rows | Yes |
| Q-store / Q-history-enc | Credential Manager; history encryption undecided | **Open** |
| Q-version / Q-os / Q-azure | SQL Server 2016+ and Azure SQL DB; Windows 10/11 x64; Entra later | Yes |
| Q-parity / Q-dbisql-cmds | None decided | **Open – need your ranked list** |
| Q-users / Q-testenv / Q-license / Q-telemetry | Unknown | **Open** |

# Items requiring your decision to close Step 2
1. Approve (or change) Option C as the transaction architecture.
2. Approve the technology table, especially WPF, the grid bake-off, and Velopack.
3. Budget: may a commercial grid be considered if the bake-off fails?
4. Confirm the "Disposition of Open Questions" defaults and answer those marked Open.
5. Confirm what the cut-off in the Task 2 prompt was supposed to include.
