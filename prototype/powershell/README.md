# OpenDeploy

Free, open-source, agentless software deployment for Windows. It works like PDQ Deploy: it pushes over the `ADMIN$` share, needs no WinRM and no agent installed on targets. It includes the features PDQ keeps for Enterprise: multi-step packages, conditions, nested packages and restart-and-resume. Its package library is built on the WinGet community repository.

> **Status: phase 1 plus the desktop console, untested on real hardware.** Everything here was written and checked carefully, but not yet run on Windows. Test against one or two non-critical machines before using it widely.

## Contents

- [How it works](#how-it-works)
- [Requirements](#requirements)
- [Install](#install)
- [Quick start](#quick-start)
- [The OpenDeploy Console (GUI)](#the-opendeploy-console-gui)
- [Package format](#package-format)
- [Conditions](#conditions)
- [The package library](#the-package-library)
- [Targets](#targets)
- [Commands](#commands)
- [Troubleshooting](#troubleshooting)
- [Roadmap](#roadmap)

## How it works

For each target (in parallel, 8 at a time by default) the console:

1. Checks TCP 445 (SMB) is reachable. If not, the target is marked **Offline**.
2. Copies a tiny runner service (`ODRunner.exe`), the agent script (`ODAgent.ps1`), the job description and the package files to `\\TARGET\ADMIN$\OpenDeploy\<RunId>\`.
3. Creates a temporary Windows service remotely (the same mechanism as PDQ and PsExec) and starts it. The service runs the agent as **LocalSystem**.
4. The agent checks the conditions, runs each step, and writes `progress.json` and then `results.json`. The console polls these over the share and shows live status.
5. The console deletes the service and the folder. If a **Reboot** step ran, the console waits for the machine to go down and come back, then resumes from the next step.

Targets only need what Windows already has: Windows PowerShell 5.1 and the admin share. The runner is compiled once on the console with the C# compiler built into .NET Framework 4.x, so there are no binaries to download or trust.

## Requirements

**Console (the machine you deploy from)**
- Windows 10/11 or Server 2016+, Windows PowerShell 5.1 or PowerShell 7
- The `powershell-yaml` module: `Install-Module powershell-yaml -Scope CurrentUser`
- Domain-joined if you want AD targeting (no RSAT needed)

**Account**
- Must be a local administrator on every target (usually a domain account in a group that's in local Administrators)
- To deploy as a different account than the one you're signed in with:
  `runas /netonly /user:CONTOSO\deployadmin powershell.exe`

**Targets**
- `ADMIN$` share available (default)
- Firewall allows **File and Printer Sharing (SMB-In)**. If creating the service fails, also enable **Remote Service Management**.
- Non-domain targets with local accounts also need `LocalAccountTokenFilterPolicy = 1`

## Install

```powershell
# 1. Copy the OpenDeploy folder to a module path, e.g.
#    C:\Program Files\WindowsPowerShell\Modules\OpenDeploy
# 2. Files from a downloaded zip are marked as "from the internet" - unblock them:
Get-ChildItem 'C:\Program Files\WindowsPowerShell\Modules\OpenDeploy' -Recurse | Unblock-File
# 3. One-time dependency for reading package files:
Install-Module powershell-yaml -Scope CurrentUser
# 4. Load it
Import-Module OpenDeploy
```

Packages, history and the compiled runner live in `C:\ProgramData\OpenDeploy`. To use another location (a shared drive for several admins, say), set the `OPENDEPLOY_ROOT` environment variable.

## Quick start

```powershell
# Browse the curated popular list (62 apps), or search all of WinGet
Find-ODLibraryPackage
Find-ODLibraryPackage notepad

# Import: downloads the installer, checks its SHA256 hash, writes package.yaml
Import-ODLibraryPackage -Id 7zip.7zip
'Google.Chrome', 'Mozilla.Firefox', 'VideoLAN.VLC' | Import-ODLibraryPackage

# Preview, then deploy
Start-ODDeployment -Package '7-Zip' -ComputerName TESTPC01 -WhatIf
Start-ODDeployment -Package '7-Zip' -ComputerName TESTPC01, TESTPC02

# Check what happened
Get-ODDeployment
Get-ODDeployment -Id <id> -Computer TESTPC01 | Select-Object -ExpandProperty Steps

# Keep library packages current (your own extra steps are kept)
Update-ODLibraryPackage -All
```

## The OpenDeploy Console (GUI)

Double-click **`OpenDeploy Console.cmd`** in the module folder, or run `Show-ODConsole` in PowerShell. On first run it offers to install `powershell-yaml` for you.

- **Packages:** every package, with a preview of its steps and conditions underneath. Double-click a package to edit it; right-click for Deploy, Duplicate, Open folder and Delete. Use **New** to start one from scratch.
- **Package editor:** steps on the left, the selected step's settings on the right, and **Add step** for all nine step types. Each step has its own conditions, error handling, timeout and success codes. There are also tabs for package-level conditions and for the package's files. **Browse...** copies an installer into the package for you. Saving checks the package and tells you anything that would stop it deploying.
- **Package Library:** the popular list or a WinGet search, with architecture and MSI/EXE preference. Multi-select and **Import selected** (downloads run in the background). The panel underneath checks your library packages for newer versions and updates them.
- **Deploy:** pick the package and paste in computers, or add them from Active Directory (OU, group or LDAP filter) or a text/CSV file. Set how many run at once, then **Deploy now**.
- **Deployments:** live status while running (a badge in the sidebar shows how many are running), then the full history. Click a deployment to see each computer, and a computer to see each step's exit code and output. **Redeploy to failed / offline** re-runs just the machines that didn't succeed. **Cancel deployment** stops a running one.

The console deploys as the Windows account that started it. To deploy with a different account, start it with `runas /netonly`, which uses that account for network connections only:

```
runas /netonly /user:CONTOSO\deployadmin "C:\Program Files\WindowsPowerShell\Modules\OpenDeploy\OpenDeploy Console.cmd"
```

Closing the console while deployments are running stops tracking them. Installs already started on the computers still finish, but their results aren't recorded.

## Package format

A package is a folder in `C:\ProgramData\OpenDeploy\Packages\<Name>\` containing `package.yaml` and a `files\` folder. `New-ODPackage -Name 'My App'` creates one from a commented template. See `Examples\` for two complete packages.

```yaml
Name: My App
Version: "2.1"              # always quote versions, or YAML may turn 2.10 into 2.1
Description: What it does

Options:
  TimeoutMinutes: 120       # whole deployment, per target
  StepTimeoutMinutes: 60    # default per step

Conditions:                 # package conditions: all must pass, otherwise the target is "Skipped"
  - Type: Architecture
    Value: [x64]

Steps:
  - Name: Install
    Type: Install
    File: myapp.msi
    Parameters: ALLUSERS=1
    SuccessCodes: [0, 3010, 1641]   # default; 3010/1641 flag "reboot required"
    ErrorMode: Stop                 # Stop (default) or Continue
    TimeoutMinutes: 30
    Enabled: true                   # set false to switch a step off
    Conditions: []                  # step conditions: the step is skipped if any fails
```

### Step types

| Type | Fields | Notes |
|---|---|---|
| `Install` | `File`, `Parameters` | `.msi` → `msiexec /i … /qn /norestart` with a verbose log; `.msp` → patch; `.msu` → `wusa /quiet /norestart`; `.ps1`, `.bat`, `.cmd`, `.exe` run directly. For `.exe`, put the silent switches in `Parameters`. |
| `Command` | `Command` | Runs as a batch file (multi-line allowed). Its working folder is the package's files. |
| `PowerShell` | `Script` | Runs in Windows PowerShell 5.1 as SYSTEM. Use `exit 1` to fail the step. |
| `FileCopy` | `Source`, `Destination` | `Source` is relative to `files\` (wildcards allowed); environment variables work in `Destination`. |
| `Uninstall` | `Application`, `Parameters` | `Application` is the name shown in Programs and Features (wildcards allowed, or a list). MSI products use `msiexec /x {code} /qn`; others use `QuietUninstallString` if one is registered, otherwise `UninstallString` plus your `Parameters`. |
| `Reboot` | `DelaySeconds` | Restarts the target. The console waits for it to come back and continues with the next step. |
| `Sleep` | `Seconds` | Pauses. |
| `Message` | `Text`, `Seconds` | Pops up a message for logged-on users (`msg.exe`). |
| `Nested` | `Package` | Runs another package's steps here. Its package conditions (plus any on this step) apply to all of its steps. Loops are detected. |

### Results

Each target ends as **Success**, **Warning** (a step with `ErrorMode: Continue` failed), **Skipped** (package conditions not met), **Failed** or **Offline**. Each step records its status, exit code, duration and the last 4,000 characters of its output. Failed MSI steps include the end of the MSI log.

## Conditions

These can be used at package level or on any step. All must pass.

| Type | Fields | Example |
|---|---|---|
| `Architecture` | `Value`: `x64` / `x86` / `arm64` (or a list) | `Value: [x64, arm64]` |
| `OS` | `MinVersion`, `MaxVersion`, `ProductType` (`Workstation` / `Server` / `DomainController`), `NameLike` | `MinVersion: "10.0.22000"` (Windows 11) |
| `LoggedOnUser` | `State`: `LoggedOn` / `NotLoggedOn` | Only install while nobody is using the PC |
| `File` | `Path`, `State`: `Exists` / `NotExists` / `VersionLessThan` / `VersionAtLeast`, `Version` | Compare an .exe's file version |
| `Registry` | `Path`, `ValueName`, `State`: `Exists` / `NotExists` / `Equals` / `NotEquals` / `VersionLessThan` / `VersionAtLeast`, `Value` | `Path: HKLM:\SOFTWARE\Contoso` |
| `Application` | `Name` (wildcard or list), `State`: `Installed` / `NotInstalled` / `OlderThan` / `NotInstalledOrOlder` / `AtLeast`, `Version` | Checks Programs and Features (32- and 64-bit) |
| `PowerShell` | `Script` | Passes if the script's last output is true |

## The package library

`Import-ODLibraryPackage` reads the [WinGet community repository](https://github.com/microsoft/winget-pkgs) (MIT licence, updated daily). For the package you name, it:

- Picks the best installer for silent, machine-wide deployment. It prefers MSI by default (`-PreferType exe` to change), matches `-Architecture` (x64 by default), skips user-scope installers, and uses your `-Locale` where versions differ by language.
- Applies the manifest's silent switches, or standard ones for NSIS, Inno Setup and WiX Burn installers.
- Adds the manifest's extra success codes (for example "already installed").
- Downloads the installer and **refuses it if the SHA256 hash doesn't match** the manifest.
- Adds conditions: architecture, minimum OS, and a version check so the install is **skipped if the same or a newer version is already installed**. Use `-NoVersionCheck` to always install.

Generated items are marked `Managed: true`. `Update-ODLibraryPackage` replaces only those items, so any steps or conditions you add yourself survive updates. Comments in the YAML file don't survive, though.

**Searching:** `Find-ODLibraryPackage <text>` uses the WinGet client on the console if it's installed. Without it, you can find IDs at [winget.run](https://winget.run) or [winstall.app](https://winstall.app).

**GitHub limits:** without a token, GitHub allows about 60 version lookups an hour. Plenty for normal use, but for bulk imports set `$env:GITHUB_TOKEN` to a personal access token with no scopes.

**Not supported yet:** MSIX/AppX-only apps (new Teams, PowerShell 7 via WinGet), ZIP-wrapped installers (Paint.NET) and user-scope-only apps (Slack). The importer says so clearly when it hits one.

## Targets

`Start-ODDeployment` and `Resolve-ODTarget` accept any mix of:

```powershell
-ComputerName PC01, PC02
-TargetFile .\machines.txt                       # one name per line; '#' comments; CSVs use the first column
-ADSearchBase 'OU=Workstations,DC=contoso,DC=com'
-ADGroup 'Finance PCs'                           # includes nested group members
-ADFilter '(operatingSystem=*Windows 11*)'       # any extra LDAP filter
```

Disabled computer accounts are left out unless `-IncludeDisabled` is used with `Resolve-ODTarget`. Use `Resolve-ODTarget` with the same parameters to preview the list.

## Commands

| Command | Purpose |
|---|---|
| `Find-ODLibraryPackage [query]` | Popular list, or search WinGet |
| `Import-ODLibraryPackage -Id <WinGetId>` | Create a package from the library |
| `Update-ODLibraryPackage -Name <n>` / `-All` | Pull newer versions into library packages |
| `New-ODPackage -Name <n>` | New custom package from a template |
| `Get-ODPackage [-Name <wildcard>]` | List packages |
| `Test-ODPackage -Package <n>` | Validate a package (also runs automatically before deploying) |
| `Resolve-ODTarget …` | Preview the target list |
| `Start-ODDeployment -Package <n> …` | Deploy. Also takes `-ThrottleLimit`, `-TimeoutMinutes`, `-RebootTimeoutMinutes`, `-MaxReboots`, `-KeepRemoteFiles` and `-WhatIf` |
| `Get-ODDeployment [-Id] [-Computer]` | History and per-step results |
| `Show-ODConsole` | Open the GUI |
| `Start-ODDeploymentJob` / `Receive-ODDeploymentJob` / `Stop-ODDeploymentJob` | Run a deployment in the background from your own scripts |

## Troubleshooting

- **Access denied on ADMIN$:** the account isn't a local admin on the target, or it's a non-domain machine without `LocalAccountTokenFilterPolicy`.
- **"Could not create the runner service":** enable the *Remote Service Management* firewall rule on targets.
- **Antivirus or EDR alerts:** creating a remote service and running PowerShell as SYSTEM looks like PsExec, and some security products flag it. Ask your security team to allow `ODRunner_*` services from your console's IP address, or sign `ODRunner.exe` with your organisation's code-signing certificate.
- **A step failed and you want to see everything:** run again with `-KeepRemoteFiles`. Then read `agent.log`, the `msi-step*.log` files and `agent-console.log` in `\\TARGET\ADMIN$\OpenDeploy\<RunId>\`.

## Roadmap

Phase 1 (this) covers the engine and the library. Planned next:

- **Phase 2:** a SQLite history database; scheduling (one-off, recurring, "heartbeat" retry when offline machines come back); email reports; deploying as a stored credential instead of `runas /netonly`; a "run as logged-on user" option; ZIP and MSIX support in the library
- **Phase 3:** a shared central server so several admins can use one package repository, with role-based access and an audit log
- **Later:** pull mode (targets copy files from a UNC share, which saves bandwidth over VPN) and a basic inventory scan to build targets from installed software

Licence: MIT.
