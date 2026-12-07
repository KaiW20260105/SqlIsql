# SqlIsql

A Windows desktop SQL console for **Microsoft SQL Server**, modelled on SQL Anywhere's *dbisql*. Each query tab has its own connection and its own transaction, and **data changes are never committed automatically**.

> **Status: work in progress — not production-ready.** The core engines are implemented and tested; the window is a minimal shell. See [Known limitations](#known-limitations) and [docs/release-notes.md](docs/release-notes.md). No release version has been declared.

## Key features (implemented in the window)

- Connect with Windows or SQL Server authentication.
- Multiple query tabs, one connection per tab.
- SQL editor with syntax highlighting; run all text or only the selection (F5); `GO` batch separators.
- Multiple result sets, Messages tab, Cancel, custom row limit (presets or any number, remembered).
- Connect dialog remembers your last connection; optional "Remember password" (DPAPI-encrypted, current Windows user).
- Explicit **Commit** / **Rollback**; transaction status in the status bar; warning before closing a tab with uncommitted work.

Implemented in libraries and tested but **not yet in the window**: the editable-grid engine (insert/update/delete with optimistic concurrency, savepoint-based apply that never commits).

## Screenshots

None available.

## System requirements

- Windows 10/11 x64 (verified on Windows 11 only).
- .NET 10 SDK to build; .NET 10 Desktop Runtime to run.
- Microsoft SQL Server (tested on LocalDB 17.0 only).

## Installation

There is no installer. Build from source:

```powershell
dotnet build SqlIsql.slnx
```

Details: [docs/installation-guide.md](docs/installation-guide.md).

## Quick start

```powershell
dotnet run --project src\SqlIsql.Desktop
```

1. Click **Connect...**, enter the server (and optionally a database), choose authentication, **Connect**.
2. Type SQL and press **F5**.
3. After changing data, click **Commit** or **Rollback** (changes are not committed automatically).

## Development

```powershell
dotnet build SqlIsql.slnx
dotnet test tests\SqlIsql.Execution.Tests
```

Integration tests use only a private LocalDB instance and are skipped if it is missing. See [docs/developer-guide.md](docs/developer-guide.md).

## Documentation

- [User guide](docs/user-guide.md)
- [Transaction guide](docs/transaction-user-guide.md) — read before changing data
- [Migration guide for dbisql users](docs/dbisql-migration-guide.md)
- [Installation guide](docs/installation-guide.md)
- [Technical guide](docs/technical-guide.md)
- [Troubleshooting](docs/troubleshooting.md)
- [Developer guide](docs/developer-guide.md)
- [Release notes](docs/release-notes.md)
- [Documentation validation](docs/documentation-validation.md)
- Design records: [requirements](docs/requirements.md), [decisions](docs/decisions.md)

## Known limitations

- No named/multiple saved connections (only the last one is remembered), automatic reconnect, query history, export, search/sort, or script save/open.
- Editing results on SQL Server tabs (in-cell edit, insert, duplicate, update/delete of several rows, right-click menu, Apply to Database) is available but its right-click menu/colours are not covered by an automated UI test. No grid editing on SQL Anywhere tabs; only the first result set of a script is editable.
- SQL Anywhere / Sybase ASA connections (via an ODBC data source, "Database type" in the Connect dialog) are **not verified against a live server** (no ASA credentials were available); only the SQL-splitting/classification/connection-string unit tests ran. ASA tabs have no grid editing, and the "uncommitted" indicator is **inferred from the statements you ran**, not read from the server. ASA commits implicitly on DDL (per ASA documentation, untested here). Requires a 64-bit ODBC data source and SQL Anywhere ODBC driver.
- No logging; the only config file is `%APPDATA%\SqlIsql\settings.json`.
- The latest UI enhancements (remembered connection/password, custom row limit, raised buttons) are untested beyond a build and launch.
- `SqlIsql.Desktop` and `SqlIsql.History` have no automated tests.
