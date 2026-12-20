# Experimental .NET 10 LTS Evaluation

> **Status: Not built locally.** `.NET 10 SDK` is NOT installed on this machine (only `.NET Framework 4.x csc.exe` is available for production builds). No build, publish, or benchmark results are claimed here.

## Purpose

`Dagami.Net10.csproj` is a standalone SDK-style evaluation project targeting `net10.0-windows` (`win-x64`, `win-arm64`) that references the existing `../../src/**/*.cs` files (including decomposed `Core/`, `Configuration/`, `Proxy/`, `Dns/`, `Diagnostics/`, and `Ui/` folders) without altering production builds (`cmd/dagami-build/main.go`).

Variants:
- GUI (default): `dotnet build experimental/Dagami.Net10/Dagami.Net10.csproj -r win-x64` (`UseWindowsForms=true`, entry `DevProxyApp.Program`)
- CLI: `dotnet build experimental/Dagami.Net10/Dagami.Net10.csproj -p:BuildCli=true -r win-x64` (`DAGAMI_CLI`, `UseWindowsForms=false`, entry `DevProxyApp.ConsoleProgram`)

## Exact Migration Blockers Found in `src/` (decomposed `.cs` modules)

| Legacy API / Dependency | Occurrences | Files | .NET 10 Status & Migration Path |
| --- | ---: | ---: | --- |
| `System.Web.Extensions` / `JavaScriptSerializer` | 82+ (`System.Web.Script` in 24+ files) | 23+ files | **Hard blocker.** Removed in .NET Core/.NET 10. Replace with `System.Text.Json` (source-generated or typed DTOs; watch `Dictionary<string, object>`/`JsonElement` conversions and `MaxJsonLength` limits). |
| `System.Windows.Forms.ContextMenu` | 3 | `src/Ui/MainForm.Core.cs` (formerly `DevProxyApp.cs`) | **Hard blocker.** Removed in .NET Core 3.1+ WinForms. Migrate tray menu (`_trayIcon.ContextMenu`) to `ContextMenuStrip` (already used in `FluentUi.cs` and `NativeUi.cs`). |
| `HttpWebRequest` / `WebRequest` | 9 (`HttpWebRequest`), 9 (`WebRequest`) | 7 / 8 files | **Obsolete warning / behavior change.** Still compiles with `SYSLIB0014`, but should migrate to `SocketsHttpHandler` + `HttpClient` for proper TLS/ALPN/cancellation and connection pooling. |
| `ProtectedData` (DPAPI) | 15 | 6 files (`BugReports.cs`, `Configuration/ConfigManager.cs`, `ManagedAccess.cs`, `NativeCliApps.cs`, `NativeShortcuts.cs`, `NativeUpdates.cs`) | **Package required.** Referenced via `System.Security.Cryptography.ProtectedData` (Windows-only). |
| `ServiceBase` / `ServiceController` | 6 | `DnsAgent.cs` | **Package required.** Referenced via `System.ServiceProcess.ServiceController` (Windows-only). |
| `GetExtendedTcpTable` (`iphlpapi.dll` P/Invoke) | 6 | `LocalPort53.cs`, `LoopbackPeer.cs` | **Compatible on Windows.** Keep P/Invoke; verify struct packing / `LibraryImport` later if trimming/AOT is evaluated. |
| `CreateJobObject` (`kernel32.dll` P/Invoke) | 2 | `Core/JobObjectManager.cs` | **Compatible on Windows.** Verify `JOBOBJECT_EXTENDED_LIMIT_INFORMATION` layout on both `win-x64` and `win-arm64`. |
| `app.manifest` | 1 | `src/app.manifest` | Disabled in `.csproj` via `NoWin32Manifest=true` to avoid duplicate manifest conflicts with SDK defaults; re-attach explicitly with `<ApplicationManifest>` after validation. |

## Not Used (Non-blockers)
- `BinaryFormatter`: 0 occurrences.
- `System.Management` / WMI: 0 occurrences.

## Pending Work (Requires .NET 10 SDK)
1. Install .NET 10 SDK in a clean CI/dev runner (current machine has only .NET 8 runtime, no SDK).
2. Replace `JavaScriptSerializer` with `System.Text.Json` behind a compatibility layer.
3. Replace `_trayMenu` (`ContextMenu`) with `ContextMenuStrip` in `src/Ui/MainForm.Core.cs`.
4. Verify `win-x64` and `win-arm64` build, cold-start time, memory footprint, and DPAPI/Service/NRPT parity.
