# Feature Inventory

**Status:** Draft v0.2 (created with the grid context-menu requirement). Derived from `requirements.md`; IDs map 1:1 to FR groups. Priority: C/H/F. Phase = `development-plan.md` §4. "Deps" lists prerequisite features (see `implementation-order.md`).
**Note:** this file did not exist when the grid requirement arrived; it is created here and covers the whole application, with the grid area expanded.

## 1. Core platform
| Feature | Description | Req. | Pri | Phase | Deps |
|---|---|---|---|---|---|
| F-CN-01 | Connection profile model + persistence (no secrets in file) | FR-CN-1 | C | 1 | – |
| F-CN-02 | Secure credential store | FR-CN-4 | C | 1 | F-CN-01 |
| F-CN-03 | Windows & SQL authentication, connection test | FR-CN-2/3/8 | C | 1 | F-CN-01/02 |
| F-CN-04 | Environment tagging (PROD colour) | FR-CN-10 | H | 2 | F-CN-01 |
| F-SS-01 | User session (dedicated connection, implicit transactions ON, no pooling/retry) | FR-TX-1/9 | C | 1 | F-CN-03 |
| F-SS-02 | Session state probe + state machine (None/Open/Doomed/Lost/Unknown) | FR-TX-7/12/13 | C | 1 | F-SS-01 |
| F-SS-03 | Auxiliary connections (metadata, editability) | FR-TX-15 | C | 1 | F-CN-03 |

## 2. Editor and execution
| Feature | Description | Req. | Pri | Phase | Deps |
|---|---|---|---|---|---|
| F-ED-01 | Editor host, execute all / selection | FR-ED-1/2 | C | 1 | F-SS-01 |
| F-ED-02 | Script splitter (`GO`, strings/comments) | FR-ED-3 | C | 1 | – |
| F-ED-03 | Messages/errors pane | FR-ED-4 | C | 1 | F-ED-01 |
| F-ED-04 | Cancel + duration | FR-ED-9/10 | C | 1 | F-ED-01, F-SS-02 |
| F-ED-05 | Stop/continue on error | FR-ED-8 | H | 1 | F-ED-01 |
| F-ED-06 | T-SQL highlighting, shortcuts, find/replace | FR-ED-5/6/7 | H | 5 | F-ED-01 |
| F-RS-01 | Multi-result-set display, switching, row counts | FR-RS-1…4/7 | C | 1 | F-ED-01 |
| F-RL-01 | Row limit (100/500/1000/unlimited/custom), truncation banner, fetch more | FR-RL-1…7 | C | 1 | F-RS-01 |

## 3. Transactions
| Feature | Description | Req. | Pri | Phase | Deps |
|---|---|---|---|---|---|
| F-TX-01 | COMMIT / ROLLBACK buttons & shortcuts (commit-all / rollback-all) | FR-TX-5/6 | C | 1 | F-SS-02 |
| F-TX-02 | Transaction status (tab header, status bar, nesting count, doomed) | FR-TX-7 | C | 1 | F-SS-02 |
| F-TX-03 | Close prompts (tab/connection/app) | FR-TX-8 | C | 1 | F-TX-02 |
| F-TX-04 | Connection-loss handling | FR-TX-13 | C | 1 | F-SS-02 |
| F-TX-05 | Detect `SET IMPLICIT_TRANSACTIONS OFF`, transaction-ended-by-script notice | FR-TX-14 | C | 1 | F-SS-02 |
| F-TX-06 | Isolation level, long-transaction warning | FR-TX-16/17 | H | 2/6 | F-TX-02 |

## 4. Tabs
| Feature | Description | Req. | Pri | Phase | Deps |
|---|---|---|---|---|---|
| F-TB-01 | Multiple tabs, independent session/text/results | FR-TB-1…4 | C | 2 | F-SS-01, F-ED-01 |
| F-TB-02 | Tab close prompts, restore, duplicate | FR-TB-6…8 | C/H | 2 | F-TB-01, F-TX-03 |

## 5. Editable results grid (expanded v0.2)
| Feature | Description | Req. | Pri | Phase | Deps |
|---|---|---|---|---|---|
| F-GRD-01 | EditabilityAnalyzer (metadata + parse, fail-closed, reason text) | FR-GR-1/2, FR-GM-60/61 | C | 3a | F-RS-01, F-SS-03 |
| F-GRD-02 | Key identification & row identity tracking (non-null, exact-comparable keys) | FR-GM-14/60/65 | C | 3a | F-GRD-01 |
| F-GRD-03 | ChangeSet & row-state model (Clean/Modified/New/PendingDelete/Applied/Conflict/Failed) | FR-GM-71 | C | 3a | F-GRD-02 |
| F-GRD-04 | StatementBuilder: parameterised INSERT/UPDATE/DELETE, typed params, fail-closed predicate | FR-GM-27/34/42/64 | C | 3a | F-GRD-02 |
| F-GRD-05 | ApplyCoordinator: savepoint, exact-1-row verification, all-or-nothing, state probe | FR-GM-50/51/62/63/66 | C | 3a | F-GRD-04, F-SS-02 |
| F-GRD-06 | Concurrency predicate + ConcurrencyClassifier | FR-GM-52 | C | 3a | F-GRD-05 |
| F-GRD-07 | NULL / default / identity / computed / rowversion handling, validation | FR-GM-22…26 | C | 3a | F-GRD-03 |
| F-GRD-08 | Insert-back of generated values (identity/defaults; trigger-safe) | FR-GM-28 | C | 3a | F-GRD-05 |
| F-GRD-09 | Save modes (staged / immediate / row-leave) | FR-GR-10 | C | 3a | F-GRD-05 |
| F-GRD-10 | Selection model (single, Ctrl, Shift, Select All, key-identity, snapshot, right-click targeting) | FR-GM-10…16 | C | 3b | F-GRD-02 |
| F-GRD-11 | Context menu + enablement matrix + reasons + keyboard invocation | FR-GM-1…5 | C | 3b | F-GRD-10, F-GRD-01 |
| F-GRD-12 | Insert Row / Insert Multiple Rows / paste-to-insert | FR-GM-20/21 | C | 3b | F-GRD-07, F-GRD-11 |
| F-GRD-13 | Update Row editor, cell edit, Update Selected Rows dialog + preview + thresholds | FR-GM-30…37 | C | 3b | F-GRD-04, F-GRD-11 |
| F-GRD-14 | Delete Row / Delete Selected Rows + confirmation with count | FR-GM-40…43 | C | 3b | F-GRD-05, F-GRD-11 |
| F-GRD-15 | Duplicate Row | FR-GM-46 | C | 3b | F-GRD-12 |
| F-GRD-16 | Copy Rows | FR-GM-45 | H | 3b | F-GRD-10 |
| F-GRD-17 | Revert Changes (staged only) | FR-GM-47 | C | 3b | F-GRD-03 |
| F-GRD-18 | Visual states + legend + accessibility cues | FR-GM-71/72 | C | 3b | F-GRD-03 |
| F-GRD-19 | Grid ↔ transaction integration: separate staged vs applied counts, COMMIT warning, ROLLBACK re-base, close prompts | FR-GM-53…59 | C | 3b | F-GRD-05, F-TX-03 |
| F-GRD-20 | Refresh after COMMIT/ROLLBACK with re-basing | FR-GM-70 | C | 3b | F-GRD-19 |
| F-GRD-21 | Pending-SQL viewer, Apply control, shortcuts | FR-GM-73/75 | H | 3b | F-GRD-13 |
| F-GRD-22 | Continue-on-error bulk mode | FR-GM-62 | H | 3b | F-GRD-05 |
| F-GRD-23 | Large-value editor, trigger/cascade warnings | FR-GM-44/67/68 | H | 3b | F-GRD-13 |
| F-GRD-F1 | Editable joins/views/temp tables | FR-GR-17 | F | – | – |
| F-GRD-F2 | Undo last grid apply (savepoint), IDENTITY_INSERT, copy as INSERT | FR-GM-23/45/48 | F | – | – |

## 6. History, files, export, search
| Feature | Description | Req. | Pri | Phase | Deps |
|---|---|---|---|---|---|
| F-QH-01 | History store, record, search/filter, reopen | FR-QH-1…3/7 | H | 4 | F-ED-01 |
| F-QH-02 | Retention, deletion, redaction, disable | FR-QH-4/5/6 | H | 4 | F-QH-01 |
| F-PR-01 | Script open/save/autosave | FR-PR-3 | H | 4 | F-TB-01 |
| F-PR-02 | Export (streaming) | FR-PR-4 | H | 4 | F-RL-01 |
| F-PR-03 | Result find/filter/sort | FR-PR-5 | H | 4 | F-RS-01 |

## 7. Productivity
| Feature | Description | Req. | Pri | Phase | Deps |
|---|---|---|---|---|---|
| F-PR-04 | Object explorer | FR-PR-6 | H | 5 | F-SS-03 |
| F-PR-05 | Autocomplete | FR-PR-7 | H | 5 | F-SS-03, F-ED-02 |
| F-PR-06 | SQL formatting | FR-PR-8 | H | 5 | F-ED-02 |

## 8. Future
Plans/statistics, snippets, data import, Entra/MFA, connection import, detachable tabs, localisation, total row count, SQL Anywhere syntax hints.
