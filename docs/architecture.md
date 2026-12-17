# Architecture

OpenDeploy is split into parts that each do one job.

```
                 ┌──────────────────────┐
                 │  OpenDeploy Console  │   WPF desktop app
                 └──────────┬───────────┘
                            │ local API
┌──────────────┐   ┌────────▼─────────────┐   manifests + installers   ┌────────────────────────┐
│ opendeploy   │──▶│  OpenDeploy Server   │───────────────────────────▶│ WinGet community repo  │
│ (CLI)        │   │  Windows service     │                            └────────────────────────┘
└──────────────┘   │  deployments,        │
                   │  scheduling, history,│   push over SMB (445)      ┌────────────────────────┐
                   │  package library,    │───────────────────────────▶│ Target PCs: ODRunner   │
                   │  PXE (later)         │                            └────────────────────────┘
                   └──────────────────────┘
```

## Projects

| Project | Status | Purpose |
|---|---|---|
| `OpenDeploy.Core` | Done | Package model, YAML reading and writing, validation, nested-package expansion, WinGet package library; the inventory database, change detection and collection rules. Builds anywhere. SQLite (the inventory, PDQ Deploy's database, WinGet's index) goes through Windows' own `winsqlite3.dll`; on other systems, for development and tests, the system's SQLite stands in. |
| `OpenDeploy.Cli` | Done | `opendeploy.exe`: packages and the package library from the command line. |
| `OpenDeploy.Protocol` | Done | `job.json`, `progress.json` and `results.json`, and for inventory scans `scan.json` and `inventory.json`: what the engine and runner exchange, with source-generated JSON. Also the inventory's shared types (computer facts, collections, settings). |
| `OpenDeploy.Agent` | Done | Runs a job: checks conditions, runs steps, records results. Scans the computer for the inventory (`InventoryCollector`: the registry and Windows APIs, plus one Windows PowerShell run for WMI). Talks to the computer through `ITargetSystem`, `IInventorySource` and `IProcessRunner`, so it's tested without Windows. |
| `OpenDeploy.Runner` | Done | `ODRunner.exe`, a Native AOT exe of a few MB that needs no .NET on targets. It hosts the agent as a temporary Windows service, talking to the Service Control Manager directly. PowerShell is only used by PowerShell steps and conditions. |
| `OpenDeploy.Engine` | Done | The push engine: copies files over `ADMIN$`, creates and starts the runner service through the Service Control Manager, follows progress, waits out restarts, cleans up, saves history. `InventoryScanner` scans a computer the same way. The computer is reached through `IRemoteHost`, so the whole flow is tested with simulated computers. |
| `OpenDeploy.Server` | Done | `opendeploy-server.exe`, a Windows service hosting the engine. Runs deployments as its own account, keeps live state for the API, saves history. Listens on the local named pipe `\\.\pipe\OpenDeploy` and, if turned on, on HTTPS port 8455 for consoles on other computers (Windows sign-in, the server's own certificate). Either way it's open to administrators, the service account and accounts listed in `server.json`. Keeps the inventory up to date in the background (`InventoryService`). See [server.md](server.md) and [inventory.md](inventory.md). |
| `OpenDeploy.Client` | Done | The API's message types and a client over the named pipe or HTTPS, for the console and the command line. |
| `OpenDeploy.Presentation` | Done | The console's screens as view models: packages, library, deployments, inventory, the deploy, collection and Active Directory dialogs. No WPF, so they're tested on any platform against a simulated server. |
| `OpenDeploy.Desktop` | Done | `OpenDeployConsole.exe`, the WPF views over Presentation. Talks only to the server, on the same computer or another one. Reads MSI and EXE details itself (with Windows' msi.dll), so installers are inspected before they're uploaded. |
| Installer | Done | MSI built with the WiX Toolset: console, server or both; checks the service account; adds the firewall rule; upgrades keep settings and Start menu pins. The console installs new releases itself. |

## How a deployment works

The C# engine keeps the design the original PowerShell prototype proved. (The prototype was removed from the repository once the C# console replaced it; it's still in the Git history.)

1. **Expand** the package: nested packages are flattened into one list of steps, each carrying the conditions it inherits (`PackageExpander`).
2. **Check** the target is reachable on TCP 445.
3. **Copy** the runner (64- or 32-bit, chosen by whether `ADMIN$\SysWOW64` exists), the job description and each package's files to `\\TARGET\ADMIN$\OpenDeploy\<run id>\`.
4. **Start** a temporary service, `ODRunner_<id>`, through the target's Service Control Manager. It runs the runner as LocalSystem.
5. **Run** on the target: check package conditions, then each step's conditions, run the step, record exit code and output, honour the error mode.
6. **Track** progress by reading `progress.json` and `results.json` over the share.
7. **Restart and resume:** a Reboot step writes "reboot pending"; the engine waits for the machine to go down and come back, then starts the runner again from the next step.
8. **Clean up** the service and the folder, and save the results to history.

## How an inventory scan works

The same as a deployment, with `scan.json` in place of `job.json`: the runner is copied to `\\TARGET\ADMIN$\OpenDeploy\scan-<id>\`, started as the temporary service `ODScan_<id>`, writes `inventory.json`, and is removed. The server saves the report in `Inventory.db`, works out what changed since the last scan, and updates the headline facts that the computer list and collection rules use. See [inventory.md](inventory.md).

## Data on disk

Everything lives under one data folder: `C:\ProgramData\OpenDeploy` by default, or `OPENDEPLOY_ROOT`.

```
Packages\<name>\package.yaml   package definition (see package-format.md)
Packages\<name>\files\         installers and other files the steps use
Groups\<name>.yaml              package folders: each package in one, deployed in order (called groups before)
History\                       deployment results, one JSON file each (moving to SQLite with scheduling)
Logs\                          server logs, kept 30 days
Inventory.db                   the inventory: computers, scans, changes, collections, settings
server.json                    who may use the server
Cache\                         downloads in progress
bin\                           built runner
```
