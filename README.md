# OpenDeploy

Free, open-source software deployment for Windows networks. Push installers to many computers at once, with no agent to install on them, multi-step packages, conditions, nested packages, and a ready-made package library built on the [WinGet community repository](https://github.com/microsoft/winget-pkgs).

> **Status: early development (v0.1 in progress).** Packages, the package library and deploying to computers work today from the command line. The background service and the desktop console are next; until they're ready, the [PowerShell prototype](prototype/powershell) has a working GUI that uses the same packages. See the [roadmap](docs/roadmap.md).

## What it does

- **Agentless push.** OpenDeploy copies a small runner to each computer over the `ADMIN$` share, runs the package as SYSTEM through a temporary service, then removes everything. There's no WinRM and no software to install on targets first.
- **Packages with real logic.** Multiple steps (install, command, PowerShell, file copy, uninstall, restart and resume, message, nested package), conditions on the package or on any step, success codes, timeouts and error handling.
- **A package library that stays current.** Pick an app from the WinGet repository and OpenDeploy downloads the vendor's installer, checks its SHA256 hash, works out the silent switches, and adds a check that skips computers already up to date. Your own changes survive updates.
- **Plain files you can read.** Each package is a folder with a `package.yaml` and its installers. You can keep them in Git, diff them and edit them by hand.

## Try it

Download `opendeploy-win-x64` from the latest build (**Actions** > **CI** > the newest run > **Artifacts**), unzip it, and open a terminal in that folder:

```powershell
.\opendeploy library popular
.\opendeploy library import 7zip.7zip Google.Chrome
.\opendeploy package list
.\opendeploy deploy "7-Zip" PC01 PC02
.\opendeploy history
```

Deploying runs as the signed-in account, which needs to be a local administrator on the computers. To use a different account, start the terminal with `runas /netonly /user:CONTOSO\deployadmin powershell`.

Packages are kept in `C:\ProgramData\OpenDeploy\Packages`, the same place the PowerShell prototype uses, and deployment history in `History` beside it, in the same format. Set `OPENDEPLOY_ROOT` or pass `--root` to use another folder.

## Repository layout

| Folder | What's in it |
|---|---|
| `src/OpenDeploy.Core` | Package format, validation, nested-package expansion and the WinGet package library |
| `src/OpenDeploy.Engine` | The deploy engine: pushes to computers over `ADMIN$`, follows progress, handles restarts, keeps history |
| `src/OpenDeploy.Runner` | `ODRunner.exe`, the small native program that runs a package on each target computer |
| `src/OpenDeploy.Agent` | What the runner does: checks conditions, runs steps, records results |
| `src/OpenDeploy.Protocol` | The job and result files the engine and runner exchange |
| `src/OpenDeploy.Cli` | The `opendeploy` command-line tool |
| `tests/OpenDeploy.Core.Tests` | Tests for packages and the library, including real WinGet manifests |
| `tests/OpenDeploy.Engine.Tests` | Tests for the agent and engine, with simulated computers (including restarts) |
| `prototype/powershell` | The working PowerShell prototype (engine and GUI), kept as a reference |
| `docs` | [Architecture](docs/architecture.md), [package format](docs/package-format.md), [package library](docs/package-library.md), [roadmap](docs/roadmap.md) |

## Building

```powershell
dotnet build OpenDeploy.slnx     # compile everything
dotnet test OpenDeploy.slnx      # run the tests
.\build.ps1                      # opendeploy.exe and the runners, in artifacts\opendeploy
```

`build.ps1` builds the runners with Native AOT, which needs Visual Studio's "Desktop development with C++" workload. Without it, use `.\build.ps1 -NoAot`. See [CONTRIBUTING.md](CONTRIBUTING.md) for more.

## Licence

[MIT](LICENSE). Third-party components are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). OpenDeploy isn't affiliated with Microsoft or with PDQ.
