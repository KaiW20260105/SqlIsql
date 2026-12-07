# Implementation Order

**Status:** Draft v0.2. Ordering follows the dependency graph in `feature-inventory.md` and the phases in `development-plan.md`. Each step goes through Stubs → Red → Green and keeps the transaction regression suite (T1–T40) green.
**Note:** this file did not exist when the grid requirement arrived; it is created here (whole-app order, grid slices detailed).

## 1. Principles
1. Transaction safety first: session, state probe, and COMMIT/ROLLBACK before any feature that writes data.
2. Pure-logic components (UI-free, unit-testable) before UI.
3. Fail-closed components (EditabilityAnalyzer, StatementBuilder) are finished and tested before any grid UI exposes editing.
4. Read-only grid and result display ship before edit menus so editing is added on a stable foundation.

## 2. Sequence
| Step | Work | Phase | Gate to pass before continuing |
|---|---|---|---|
| 0 | Spikes 1–13 (decisions.md) and test fixtures | 0 | Findings approved; Option C confirmed or amended |
| 1 | F-CN-01…03 connections & credential store | 1 | No plaintext secrets scan |
| 2 | F-SS-01…03 sessions, probe, auxiliary connections | 1 | T1–T5, T20, T21 |
| 3 | F-ED-02 script splitter; F-ED-01/03/04/05 execution, messages, cancel | 1 | T11, T14, T24 |
| 4 | F-RS-01, F-RL-01 results and row limit | 1 | T22; memory ceiling |
| 5 | F-TX-01…05 COMMIT/ROLLBACK, status, close prompts, loss handling | 1 | T6–T13 |
| 6 | F-TB-01/02 tabs | 2 | T3, T13, T16 |
| 7 | Grid 3a (UI-free engine), see §3 | 3a | T25–T31, T37–T39 engine-level; AC-GM-4/5/7/8 |
| 8 | Grid 3b (UI), see §3 | 3b | AC-GM-1…12; T32–T36, T40 |
| 9 | F-QH, F-PR-01/02/03 | 4 | Phase 4 criteria |
| 10 | F-ED-06, F-PR-04/05/06 | 5 | Phase 5 criteria |
| 11 | Hardening, compatibility matrix, accessibility, installer | 6 | Phase 6 criteria |

## 3. Grid slices (Phase 3)
| Slice | Content | Depends on | Delivered when |
|---|---|---|---|
| G1 | Read-only grid on a virtual row store; selection model with Ctrl/Shift/Select-All and **key-identity** (F-GRD-10 foundation); truncated-result banner | Step 4 | Selection tests incl. sort/filter stability pass |
| G2 | EditabilityAnalyzer + reason texts (F-GRD-01/02); negative-case corpus (≥30) | G1, F-SS-03 | All negative cases read-only; positives editable |
| G3 | ChangeSet & row states; StatementBuilder; parameter typing (F-GRD-03/04/07) | G2 | Trace tests: 100% keyed, parameterised; fail-closed assertion test |
| G4 | ApplyCoordinator: savepoint, exact-1-row, all-or-nothing, state probe, generated-value fetch-back (F-GRD-05/08) | G3, Step 5 | T25–T31, T39; "grid never commits" test |
| G5 | Concurrency predicate & classifier (F-GRD-06) | G4 | T37, AC-GM-8 |
| G6 | Context menu shell with enablement matrix and reasons; selection snapshot & right-click targeting (F-GRD-11) | G1, G2 | AC-GM-1, AC-GM-2 |
| G7 | Single-row flows: cell edit, Update Row editor, Insert Row, Delete Row with confirmation, Revert, visual states (F-GRD-12 partial, 13 partial, 14, 17, 18) | G4–G6 | Single-row scenarios (feature-test-plan §5) |
| G8 | Multi-row flows: Insert Multiple, Update Selected Rows dialog + preview + thresholds, Delete Selected Rows, Duplicate, Copy Rows (F-GRD-12/13/14/15/16) | G7 | Multi-row scenarios (feature-test-plan §6) |
| G9 | Transaction integration: separate counts, COMMIT warning, ROLLBACK re-base, close prompts, refresh & re-base (F-GRD-19/20) | G8, Step 5/6 | T32–T36, AC-GM-10/11 |
| G10 | Save modes (immediate/row-leave), continue-on-error, pending-SQL viewer, shortcuts, large-value editor, trigger warnings (F-GRD-09/21/22/23) | G9 | Remaining H items; accessibility checks AC-GM-12 |

Parallelisable: G6 with G3–G5 (different components); documentation of each slice at the end of its Green stage.

## 4. Cross-slice rules
- No UI slice enables an edit action until the engine slice it depends on has passed its Red→Green gate.
- Any change to ApplyCoordinator or StatementBuilder re-runs the full T25–T40 suite and the trace assertions.
- Selection code is covered by the 1,000-run randomised test before G7 starts.
- The grid decision (D5 bake-off) must complete during Step 0 so G1 targets the chosen control; if the control changes after G1, only the UI layer is affected by design (engine is UI-free).
