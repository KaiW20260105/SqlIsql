# Documentation Validation

Performed as part of the DOCS stage. "Executed" means a command or test was actually run in this session.

## Results by check

| # | Check | Result | Evidence |
|---|---|---|---|
| 1 | Documented features exist in the code | **Pass, with scope limits** | Each feature in `user-guide.md` is labelled Available / Engine only / Not implemented, based on reading `src/SqlIsql.Desktop/*` and the module code. Unimplemented items are documented as such, not as working |
| 2 | Instructions match the UI | **Partly verified** | Button names, row-limit values, default 1000, F5 and Ctrl+T, dialog fields and defaults, prompt wording were taken from `MainWindow.xaml`, `MainWindow.xaml.cs`, `ConnectDialog.cs`. The window was launched and closed (executed) but **not clicked through**; no UI automation exists |
| 3 | SQL examples are valid SQL Server | **Pass** | All examples in the transaction guide, troubleshooting diagnostics and the SQL Server side of the migration guide were run through `sqlcmd` against the private LocalDB instance in one script; exit code 0, no errors. The script was a temporary scratch file and was not kept in the repository |
| 3b | SQL Anywhere examples | **Not verified** | No SQL Anywhere instance available; marked as such in the migration guide |
| 4 | Transaction behaviour accurately described | **Pass for tested items** | Backed by `TransactionScenarioTests` (A–F) and `GridE2ETests`. Items not backed by a test are not labelled *tested*: Yes = COMMIT on the close prompt, `USE` title refresh, DDL under implicit transactions (SQL Server documented behaviour), window-driven commit/rollback |
| 5 | File paths and commands correct | **Pass** | `Test-Path` confirmed solution, Desktop project, `global.json`, `Directory.Packages.props`, shared test helpers and the built `SqlIsql.exe`. `dotnet build SqlIsql.slnx` and `dotnet test tests\SqlIsql.<Module>.Tests` were executed. `dotnet run --project src\SqlIsql.Desktop` was **not** executed (launching via the built DLL was) |
| 6 | Documentation links work | **Pass** | A script resolved every relative Markdown link in `README.md` and `docs/*.md`; the only failures were links to this file before it existed (now resolved, re-checked below) |
| 7 | No credentials or sensitive data | **Pass** | Searched docs for password/pwd patterns and the test password prefix: none. Server names in examples are generic; the private test instance name `(localdb)\SqlIsqlTest` and database `SqlIsqlTestDb` appear (non-secret, local-only) |
| 8 | Known limitations identified | **Pass** | `release-notes.md`, `README.md`, and per-feature status in `user-guide.md` |
| 9 | Installation steps match the project | **Pass** | Versions copied from `Directory.Packages.props`, target `net10.0-windows` from the csproj, runtime list from `dotnet --list-runtimes` (10.x present) |
| 10 | Test status accurate | **Pass** | Re-run during this stage: Connections 20, Execution 13, Transactions 12, GridEngine 16 passed (61); Desktop 0 tests, History 0 tests (runner exit code 8) |

## Discrepancies found

1. **Older design documents describe a larger product.** `docs/requirements.md`, `feature-inventory.md`, `feature-test-plan.md`, `development-plan.md`, `implementation-order.md`, `open-questions.md` and `decisions.md` describe planned features (history, saved profiles, export, DPAPI credentials, grid UI) that are **not implemented**. They were not edited (they are planning records); user-facing docs and release notes state the real status.
2. **The documents the user referenced earlier do not exist:** `architecture-decisions.md`, `transaction-design.md`, `implementation-progress.md`, `red-green-results.md`. `decisions.md` §2.4 was used for the transaction architecture. These were not created.
3. **No REVIEW-stage findings exist** in the repository or in this working session. The DOCS request asks to reflect code review findings; none could be reviewed, and the release notes say so. No "production-ready" claim is made.
4. **E2E testing was incomplete.** The message defining E2E Task 8 (query tabs) was cut off and not resent; UI-level E2E could not be performed. Service-level tests cover execution, transactions and the grid engine.
5. **The grid is not in the window.** Requirements for editing, right-click insert/update/delete are met only by the engine.
6. **Stub-stage leftovers:** `NoWarn CS0067;CS9113` in `Directory.Build.props` (its comment says to remove it), unused package references (`CommunityToolkit.Mvvm`, `Microsoft.Extensions.Hosting`).
7. **Unclear provenance of test claims in older docs:** `feature-test-plan.md` lists many test IDs; only tests that exist and ran are counted in the docs.

## Link re-check

Executed after this file was written; see the final output in the DOCS stage summary.

## Outstanding documentation issues

- Screenshots could not be produced (no UI automation; none taken).
- UI wording should be re-verified by a person clicking through the window.
- SQL Anywhere examples need verification against a SQL Anywhere instance.
- Docs must be updated when history, saved profiles, reconnect, export and the grid UI are implemented.
- `USE <db>` tab-title behaviour and closing the window during a running query are unverified.
