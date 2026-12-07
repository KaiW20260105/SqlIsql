# Developer Guide

## Environment setup

- Windows 10/11 x64, **.NET 10 SDK** (built with 10.0.401).
- Visual Studio Code (with the C# extension) or any .NET IDE. The solution is `SqlIsql.slnx`.
- SQL Server **LocalDB** for integration tests (optional; tests are skipped without it).

## Opening in VS Code

```powershell
cd <repository root>
code .
```

## Build

```powershell
dotnet build SqlIsql.slnx
```

Warnings are errors (`TreatWarningsAsErrors`). Package versions are centrally managed in `Directory.Packages.props`: add versions there, not in project files.

If `SqlIsql.exe` is running it locks the output; close it first. If a lock persists you can build without the apphost and run via `dotnet`:

```powershell
dotnet build src\SqlIsql.Desktop -p:UseAppHost=false
dotnet src\SqlIsql.Desktop\bin\Debug\net10.0-windows\SqlIsql.dll
```

## Run

```powershell
dotnet run --project src\SqlIsql.Desktop
```

## Tests

Test runner: Microsoft.Testing.Platform (`global.json`), xUnit v3, Shouldly, NSubstitute. Run one project at a time:

```powershell
dotnet test tests\SqlIsql.Connections.Tests
dotnet test tests\SqlIsql.Execution.Tests
dotnet test tests\SqlIsql.Transactions.Tests
dotnet test tests\SqlIsql.GridEngine.Tests
```

`SqlIsql.Desktop.Tests` and `SqlIsql.History.Tests` contain **no tests** (the runner exits with code 8, "zero tests").

### Test database safety

All database tests use only a **private LocalDB instance** `(localdb)\SqlIsqlTest`, database `SqlIsqlTestDb` (`tests/Shared/TestDatabase.cs`). Windows authentication is used; a SQL login with a random per-run password is created in memory for SQL-auth tests. If the instance is unreachable the tests are **skipped, not passed**. Create it with:

```powershell
sqllocaldb create SqlIsqlTest -s
```

Never point tests at any other server. Do not hard-code credentials. Use `TempTable` (`tests/Shared/TempTable.cs`) for uniquely named tables dropped after the test; close sessions **before** dropping a table that a session has locked, or the drop will time out.

### Test layers

- **Unit:** `ScriptSplitter`, authentication providers, connection-string factory, close guard.
- **Integration / E2E (service level):** real SQL Server sessions — `ExecutionEndToEndTests`, `TransactionScenarioTests` (scenarios A–F), `GridE2ETests`, `SessionManagerIntegrationTests`. `tests/SqlIsql.Transactions.Tests/Harness.cs` wires executor + transactions for tests.
- **UI E2E:** none exist. The window has only been launched and closed manually.

Latest recorded run: Connections 20, Execution 13, Transactions 12, GridEngine 16 — all passed (61 total).

## Adding features

1. Add the contract to the module's `*Interfaces.cs`/`*Models.cs`.
2. Implement it in the module; keep Desktop a thin shell over the services.
3. Write a test first (against the test database where SQL behaviour matters).
4. Update the docs under `docs/`, including the status lists in `user-guide.md` and `release-notes.md`.

Keep the module dependency direction (Core ← Connections ← Execution ← Transactions ← GridEngine ← Desktop). Do not make lower modules reference Desktop.

## Modifying the execution engine (`src/SqlIsql.Execution`)

- The executor must **never** commit or roll back.
- Keep row limits independent of SQL text (no rewriting).
- Truncation must not skip later statements in the same batch (covered by a test).
- Run `dotnet test tests\SqlIsql.Execution.Tests` and the Transactions tests.

## Modifying transaction management (`src/SqlIsql.Transactions`)

- Invariants: server-enforced `IMPLICIT_TRANSACTIONS ON`; state is read from the server after every batch; the application never commits without an explicit user decision (close prompt default is Cancel); no `SqlTransaction`.
- Do not issue table/DMV reads in the probe when no transaction is open (that would start one).
- Run `dotnet test tests\SqlIsql.Transactions.Tests` and `tests\SqlIsql.GridEngine.Tests` (savepoint behaviour).

## Extending the results grid

- Editability logic: `EditabilityAnalyzer` (fail closed — when unsure, read-only).
- Statements must be parameterised with types from column metadata, one row per statement, expecting 1 affected row; never commit.
- New menu actions: extend `GridMenuAction` and the enablement matrix in `GridContextMenuModel`.
- The visual grid is not wired; Desktop currently shows a read-only WPF `DataGrid`. Wiring is a separate piece of work.

## Coding conventions (as used in the code)

- C# latest, nullable enabled, file-scoped namespaces, primary constructors, `sealed` classes, records for models.
- Interfaces in `*Interfaces.cs`, implementations in `*Implementation.cs`; async methods take a `CancellationToken` and use `ConfigureAwait(false)` in library code.
- Comments only where clarification is needed.

## Contribution guidelines

No formal contribution policy exists in the repository. Suggested minimum: build with zero warnings, run the relevant test projects, do not weaken the transaction invariants above, and never include credentials or server names in code, tests or docs.
