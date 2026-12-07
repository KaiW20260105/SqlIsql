# Installation Guide

There is **no installer or published package** yet. SqlIsql is built from source. All requirements below come from the project files (`Directory.Build.props`, `global.json`, `*.csproj`, `Directory.Packages.props`) unless marked otherwise.

## Supported environment

| Item | Value | Source |
|---|---|---|
| OS | Windows 10/11, x64 (project assumption A-2). Verified on Windows 11 Enterprise only | `docs/requirements.md`; this machine |
| Target framework | `net10.0-windows` (WPF desktop app) | `src/SqlIsql.Desktop/SqlIsql.Desktop.csproj` |
| Build SDK | .NET 10 SDK (built here with 10.0.401) | `net10.0` in `Directory.Build.props` |
| Runtime to run the app | .NET 10 **Desktop** Runtime (`Microsoft.WindowsDesktop.App` 10.x) | WPF target |
| Test runner | Microsoft.Testing.Platform | `global.json` |

`global.json` does not pin an SDK version. No self-contained or single-file publishing is configured.

## NuGet dependencies

Restored automatically on build (central versions in `Directory.Packages.props`):

| Package | Version |
|---|---|
| Microsoft.Data.SqlClient | 8.0.0 |
| CommunityToolkit.Mvvm | 8.4.2 |
| AvalonEdit | 6.3.1.120 |
| Microsoft.Extensions.Hosting | 10.0.15 |
| Test only: Microsoft.NET.Test.Sdk 18.12.0, xunit.v3 4.0.3, xunit.runner.visualstudio 4.0.1, Shouldly 4.3.0, NSubstitute 6.2.0 | |

`CommunityToolkit.Mvvm` and `Microsoft.Extensions.Hosting` are referenced by the desktop project but are **not used by current code**.

## Installation procedure (from source)

1. Install the **.NET 10 SDK** (it includes the Desktop runtime on Windows).
2. Get the repository contents.
3. From the repository root:

```powershell
dotnet build SqlIsql.slnx
dotnet run --project src\SqlIsql.Desktop
```

The built executable is under `src\SqlIsql.Desktop\bin\Debug\net10.0-windows\` (`SqlIsql.exe`; assembly name `SqlIsql`). You can also run `dotnet src\SqlIsql.Desktop\bin\Debug\net10.0-windows\SqlIsql.dll`.

There is no Start-menu shortcut or file association; nothing is written to the registry by the application.

## SQL Server connectivity requirements

- A reachable Microsoft SQL Server (the test environment uses LocalDB 17.x; other versions are untested).
- TCP/network access to the server and a login permitted to connect. Named instances use `host\instance`.
- Connection settings built by the application: connect timeout 15 s default, application name `SqlIsql`, **connection pooling off**, **MARS off**, **connect-retry off**, one physical connection per tab.
- **Encryption:** the dialog's *Encrypt connection* is **off** by default and *Trust server certificate* is **on** by default. See [release-notes.md](release-notes.md#security-considerations).
- Optional permission: `VIEW SERVER STATE` lets the application read transaction change evidence. Without it, open transactions show as `OpenUnknown` (still treated as pending).

## Authentication configuration

- **Windows Authentication:** uses the current Windows identity (integrated security). Nothing to configure.
- **SQL Server Authentication:** the server must allow SQL logins (mixed mode). Enter the user name and password in the dialog (optionally tick Remember password).

## Credential storage

The SQL-login password is **not saved unless you tick "Remember password"** in the Connect dialog. When ticked, it is stored encrypted with Windows DPAPI (current user scope) in `%APPDATA%\SqlIsql\settings.json`; it can be decrypted only by the same Windows user on the same machine. Delete that file, or untick the box and connect again, to forget it. (The open connection keeps its connection string in memory.) The planned `WindowsCredentialStore` remains **not implemented**.

## Configuration

There is no `appsettings.json` and no logging configuration. The app writes one per-user file, `%APPDATA%\SqlIsql\settings.json`, holding the last connection details, the row limit and (only if you opt in) the DPAPI-encrypted password.

## First-time setup

1. Launch the app.
2. Click **Connect...**, enter server details, choose authentication, **Connect**.
3. Run `SELECT @@SERVERNAME, DB_NAME(), SUSER_SNAME();` to confirm where you are connected.

## Updating

Replace your source with the new version and rebuild (`dotnet build SqlIsql.slnx`). Close the running application first — a running `SqlIsql.exe` locks the output files. Because nothing is stored on disk, there is nothing to migrate.

## Uninstalling

Delete the repository/build folder. The app writes no settings or data outside it. (NuGet packages stay in your NuGet cache.)

## Test environment (developers only)

The integration tests use a private LocalDB instance named `SqlIsqlTest` and a database `SqlIsqlTestDb`. If the instance does not exist, tests are **skipped, not passed**. To create it:

```powershell
sqllocaldb create SqlIsqlTest -s
```

See [developer-guide.md](developer-guide.md).
