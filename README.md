# OpenDeploy

Free, open-source software deployment for Windows networks. Push installers to many computers at once, with no agent to install on them, multi-step packages, conditions, nested packages, and a ready-made package library built on the [WinGet community repository](https://github.com/microsoft/winget-pkgs).

> **Status: early development (v0.1 in progress).** The package format and the package library work today from the command line. Deploying to computers, the background service and the desktop console are being ported from the [PowerShell prototype](prototype/powershell), which already works and can deploy packages made with the current tools. See the [roadmap](docs/roadmap.md).

## What it does

- **Agentless push.** OpenDeploy copies a small runner to each computer over the `ADMIN$` share, runs the package as SYSTEM through a temporary service, then removes everything. There's no WinRM and no software to install on targets first.
- **Packages with real logic.** Multiple steps (install, command, PowerShell, file copy, uninstall, restart and resume, message, nested package), conditions on the package or on any step, success codes, timeouts and error handling.
- **A package library that stays current.** Pick an app from the WinGet repository and OpenDeploy downloads the vendor's installer, checks its SHA256 hash, works out the silent switches, and adds a check that skips computers already up to date. Your own changes survive updates.
- **Plain files you can read.** Each package is a folder with a `package.yaml` and its installers. You can keep them in Git, diff them and edit them by hand.

## Try it

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
git clone https://github.com/<you>/OpenDeploy.git
cd OpenDeploy
dotnet run --project src/OpenDeploy.Cli -- library popular
dotnet run --project src/OpenDeploy.Cli -- library import 7zip.7zip Google.Chrome
dotnet run --project src/OpenDeploy.Cli -- package list
dotnet run --project src/OpenDeploy.Cli -- package validate "Google Chrome"
```

Packages are kept in `C:\ProgramData\OpenDeploy\Packages`, the same place the PowerShell prototype uses, so the prototype can deploy anything you import. Set `OPENDEPLOY_ROOT` or pass `--root` to use another folder.

Every build on GitHub also produces a single `opendeploy.exe` you can download from the run's **Artifacts**.

## Repository layout

| Folder | What's in it |
|---|---|
| `src/OpenDeploy.Core` | Package format, validation, nested-package expansion and the WinGet package library |
| `src/OpenDeploy.Cli` | The `opendeploy` command-line tool |
| `tests/OpenDeploy.Core.Tests` | Unit tests, including tests against real WinGet manifests |
| `prototype/powershell` | The working PowerShell prototype (engine and GUI), kept as a reference |
| `docs` | [Architecture](docs/architecture.md), [package format](docs/package-format.md), [package library](docs/package-library.md), [roadmap](docs/roadmap.md) |

## Building

```powershell
dotnet build OpenDeploy.slnx
dotnet test OpenDeploy.slnx
```

See [CONTRIBUTING.md](CONTRIBUTING.md) for more.

## Licence

[MIT](LICENSE). Third-party components are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). OpenDeploy isn't affiliated with Microsoft or with PDQ.
