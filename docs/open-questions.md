# Open Questions

Each question lists why it matters and a *proposed default* (assumption only, not a decision). Please answer or amend; answers feed the DECISIONS stage.

## A. Transactions (highest impact)
| ID | Question | Why it matters | Proposed default |
|---|---|---|---|
| Q-autocommit | Should an opt-in auto-commit mode exist at all? | Safety vs. convenience | Provide opt-in per tab, off by default, loud indicator |
| Q-ddl | Should DDL (CREATE/ALTER/DROP/TRUNCATE) participate in the manual transaction (SQL Server semantics) or be treated differently? Warn on non-transactional statements? | dbisql/SQL Anywhere commits on DDL; SQL Server does not | Follow SQL Server semantics; warn about non-transactional statements |
| Q-nested | Show raw `@@TRANCOUNT` semantics (inner COMMIT doesn't commit) or abstract to a single "pending" flag? | Surprising to dbisql users | Show actual count + explanatory tooltip |
| Q-conn-loss | On connection loss with pending work: offer reconnect (new session, work lost) only, or any recovery? Auto-reconnect allowed only when no pending transaction? | Risk of silent loss/replay | Auto-reconnect only when idle; otherwise prompt |
| Q-close | Close prompt: Commit / Rollback / Cancel for each tab, or aggregated? Default button? | Safety | Per-tab prompt, default Cancel |
| Q-session | Is one session per tab strictly required, or may tabs optionally share a session (like SSMS "same connection")? | Isolation requirement vs. flexibility | Strictly one session per tab |
| Q-isolation | Default isolation level and whether readers should be blocked by pending writers (vs. snapshot/RCSI usage)? | Locks/blocking across tabs | Server default; configurable per tab |
| Q-longtx | Warn about long-open transactions? Threshold? | Production locking | Yes, 5 minutes |
| Q-script-error | On script error: stop (default) or continue? Matches dbisql setting? | Affects pending state | Configurable, default stop |

## B. Editable grid
| ID | Question | Proposed default |
|---|---|---|
| Q-identity | Which row identities are acceptable: PK only, any unique non-null index, `rowversion`, all-column match (when no key)? | PK or unique non-null index only; no all-column fallback |
| Q-join | Should joined queries/views be editable in v1? | No (single base table only) |
| Q-save | Default save behaviour: immediate-to-transaction, stage-then-apply, or row-leave? Should all three be offered? | Stage then explicit Apply, all three offered |
| Q-concurrency | Concurrency check: compare original values, rowversion, or none? | Original values (or rowversion if present) |
| Q-delete-confirm | Confirm every delete? | Yes, configurable |
| Q-types | Which data types must be editable in v1 (e.g. xml, geography, binary, large text)? | Common scalar types + (n)varchar(max); others read-only |
| Q-triggers | Warn if the table has triggers (multi-row side effects)? | Yes, informational |

## C. Result handling
| ID | Question | Proposed default |
|---|---|---|
| Q-limit-semantics | Is the limit "rows fetched" (stop reading) or "rows displayed" (read all, show N)? Fetching stops the query early; reading everything is costly. | Stop fetching at N, offer "fetch more" |
| Q-unlimited | Memory policy for "Unlimited": hard cap, warning prompt at a threshold, or disk-backed? | Warn at 1 M rows; document ceiling |
| Q-limit-scope | Row limit per tab, global, or both? | Global default + per-tab override |
| Q-export-limit | Does export respect the row limit or re-run to export everything? | Prompt user |
| Q-select-into | Should the app treat stored-procedure result sets as editable? | No |

## D. Connections & security
| ID | Question | Proposed default |
|---|---|---|
| Q-store | Where may credentials be stored (OS-protected per-user store only)? Any enterprise requirements (key vault, policy)? | Windows per-user OS protection |
| Q-azure | Is Azure SQL / Entra ID / MFA authentication in scope? | Future |
| Q-tls | Default encryption & certificate trust behaviour (strict vs. allow trust-server-certificate)? | Encrypt on; explicit per-connection trust option |
| Q-instances | Named instances, custom ports, SQL Browser, AlwaysOn listeners, failover, read-only intent: needed? | Named instances & ports yes; others later |
| Q-profile-share | Are connection profiles shared among users (exportable, no passwords)? | Export without secrets |
| Q-autoreconnect | Exact meaning of "automatic reconnection": at app start (re-open last tabs), on dropped connection, or both? | Both, subject to Q-conn-loss |
| Q-prod | Special protection for production-tagged connections (confirmation for DML, read-only mode)? | Yes, tagging + optional confirm |

## E. History & privacy
| ID | Question | Proposed default |
|---|---|---|
| Q-history-enc | Must the history store be encrypted at rest? | Yes if it may hold sensitive SQL |
| Q-redaction | Which patterns are sensitive; redact vs. skip; user-editable rules? Should results data ever be stored? | Redact; never store result data |
| Q-retention | Default retention (days / count)? | 90 days / 10,000 entries |
| Q-history-scope | Record every statement of a script separately or whole batch? Record grid-generated SQL? | Per batch + grid-generated SQL flagged |

## F. Compatibility & environment
| ID | Question | Proposed default |
|---|---|---|
| Q-version | Minimum SQL Server version; Azure SQL DB / MI; Linux-hosted SQL Server? | 2016+ and Azure SQL |
| Q-os | Minimum Windows version and architecture; admin rights available for install? | Windows 10/11 x64, per-user install |
| Q-compat | Any help converting SQL Anywhere syntax (e.g., `LIMIT`, `START TRANSACTION`, `MESSAGE`, `CALL`, `dbisql` commands like `READ`, `OUTPUT TO`, `SET OPTION`)? | None in v1; list unsupported dbisql commands |
| Q-dbisql-cmds | Which dbisql-specific commands must be emulated (e.g., `READ file`, `OUTPUT TO`, `PARAMETERS`, `SET OPTION`)? | None in v1 |
| Q-go | Is `GO` batch separator required? | Yes |
| Q-parity | Which dbisql features/menus/shortcuts matter most? (Please rank; list the dbisql version.) | Top 10 from you |

## G. Product, process, delivery
| ID | Question | Proposed default |
|---|---|---|
| Q-users | Number of users, deployment method (installer, MSI, store, portable), update mechanism? | Installer, manual updates |
| Q-license | License/distribution constraints affecting third-party components (editor, grid, drivers)? | Prefer permissive licences |
| Q-telemetry | Telemetry/crash reporting allowed? | None |
| Q-team | Team size, timeline, preferred languages/skills (informs Decisions, not chosen now)? | Unknown |
| Q-testenv | Available SQL Server test instances and permission to create test databases? Any production-like data restrictions? | Local dev instance |
| Q-ui | Look & feel: replicate dbisql layout closely or modern Windows style? Light/dark themes? | Similar layout, modern look |
| Q-i18n | English only? | English only |
| Q-recovery | Autosave and restore of unsaved scripts after crash? | Yes |
| Q-limits | Acceptable ceilings: max tabs, max script size, max result sets? | 50 tabs, 10 MB script, 100 result sets |

## H. Grid context-menu operations (added v0.2)
| ID | Question | Proposed default |
|---|---|---|
| Q-updaterow | Meaning of "Update Row" vs "Update Selected Rows": single-row multi-column editor and bulk set-column dialog (both stage edits), or "Update Row" = send this row's staged edits to the database? | Editor / bulk dialog; staging then Apply |
| Q-refresh | After COMMIT/ROLLBACK, refresh the grid on the tab's session (consistent session settings, but a SELECT opens a read-only implicit transaction) or on an auxiliary connection (no read-only transaction, but different session context, and invalid when a nested level remains)? | Tab session; status "Open, no changes" |
| Q-bulk-failure | Bulk apply failure: all-or-nothing (savepoint) by default, or continue-on-error? | All-or-nothing; continue-on-error optional |
| Q-thresholds | Large-operation thresholds: confirm count, typed-count confirmation (proposed ≥100 rows), hard cap (proposed 10,000), Insert Multiple cap (100)? | As proposed |
| Q-keyedit | May primary-key columns be edited in the grid? | Yes, with a warning |
| Q-shortcuts | Default shortcuts: Insert row = Ins; Delete = Del; Duplicate = Ctrl+D; Copy rows = Ctrl+C; Revert = Ctrl+Z (cell) / menu (rows); Apply = ? (Ctrl+S is reserved for saving scripts) | Confirm after dbisql parity list |
| Q-insert-pos | Position of new rows: new-row area at the end, or inline below the selection? | End of grid |
| Q-apply-commit | Offer a separate, explicit "Apply and Commit" command? | No (never combined) |
| Q-immediate-confirm | In immediate save mode, is a confirmation required for every single-cell UPDATE or only DELETE and bulk? | DELETE and bulk only |
| Q-concurrency | (Updated) Concurrency predicate: rowversion if present, else all comparable original columns, or only changed columns? | rowversion, else all comparable original columns |

## Please answer first (blocking for Decisions)
1. Q-session, Q-ddl, Q-autocommit, Q-conn-loss, Q-close (transaction behaviour)
2. Q-identity, Q-join, Q-save (grid)
3. Q-limit-semantics, Q-unlimited (row limits)
4. Q-version, Q-os, Q-azure (platform)
5. Q-parity, Q-dbisql-cmds (scope)
6. Q-store, Q-redaction, Q-history-enc (security)
