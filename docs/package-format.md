# Package format

A package is a folder containing `package.yaml` and a `files` folder. Step file paths are relative to `files`, or can be a full path, such as `\\dc1\netlogon\MSI\app.msi`, for an installer that stays where it is (see below).

Keys are case-insensitive. Fields that take a list also accept a single value. Always quote versions (`Version: '1.10'`), or YAML may read `1.10` as the number 1.1. OpenDeploy writes them quoted for you. Keys OpenDeploy doesn't recognise are kept when it saves the file.

```yaml
Name: 'My App'
Version: '2.1'
Description: 'What it does'

Options:
  TimeoutMinutes: 120       # whole deployment, per computer
  StepTimeoutMinutes: 60    # default for each step

Conditions:                 # package conditions: all must pass, or the computer is "Skipped"
  - Type: 'Architecture'
    Value: ['x64']

Steps:
  - Name: 'Install'
    Type: 'Install'
    File: 'myapp.msi'
    Parameters: 'ALLUSERS=1'
    SuccessCodes: [0, 3010, 1641]   # the default; 3010 and 1641 also flag "restart needed"
    ErrorMode: 'Continue'           # Stop (default) or Continue
    TimeoutMinutes: 30
    Enabled: false                  # leave a step in but don't run it
    Conditions: []                  # step conditions: the step is skipped if any fails
```

## Installers that stay where they are

An `Install` step's `File`, or a `FileCopy` step's `Source`, can be a full path, either a share (`\\server\share\app.msi`) or a local folder on the server (`D:\Installers\app.msi`). The file stays where it is, as in PDQ Deploy, and the OpenDeploy Server copies it to each computer when it deploys, reading it as the server's own service account, so that account needs read access to the share. Add `IncludeFolder: true` to an `Install` step to copy everything in the installer's folder too, for installers that need files beside them.

```yaml
Steps:
  - Name: 'Install Desktop Alert'
    Type: 'Install'
    File: '\\dc1\netlogon\MSI\DesktopAlertClient.msi'
    IncludeFolder: false
```

If the server can't reach the file, the package shows it as a problem before you deploy. In the editor, **Copy into package** copies the file into the package instead.

## Step types

| Type | Fields | Notes |
|---|---|---|
| `Install` | `File`, `Parameters`, `IncludeFolder` | `.msi` runs as `msiexec /i … /qn /norestart` with a log; `.msp` as a patch; `.msu` with `wusa /quiet /norestart`; `.ps1`, `.cmd`, `.bat` and `.exe` run directly. For `.exe`, put the silent switches in `Parameters`. |
| `Command` | `Command` | Runs as a batch file, in the package's files folder. Several lines allowed. |
| `PowerShell` | `Script` | Runs in Windows PowerShell as SYSTEM. `exit 1` fails the step. |
| `FileCopy` | `Source`, `Destination` | `Source` is relative to `files` (wildcards allowed), or a full path to a file or folder. Environment variables work in `Destination`. |
| `Uninstall` | `Application`, `Parameters` | `Application` is the name in Programs and Features, wildcards allowed, or a list. MSI products are removed with `msiexec /x {code} /qn`; others use their quiet uninstall command, or their uninstall command plus `Parameters`. |
| `Reboot` | `DelaySeconds` | Restarts the computer. The deployment waits for it to come back, then carries on with the next step. |
| `Sleep` | `Seconds` | Waits. |
| `Message` | `Text`, `Seconds` | Shows a message to anyone logged on. |
| `Nested` | `Package` | Runs another package's steps here. Its package conditions, and this step's, apply to all of its steps. Loops are caught. |

## Condition types

| Type | Fields | Passes when |
|---|---|---|
| `Architecture` | `Value`: `x64`, `x86`, `arm64` (one or a list) | The computer's architecture is listed |
| `OS` | `Release` (one or a list: `Windows7`, `Windows8`, `Windows81`, `Windows10`, `Windows11`, `Server2008`, `Server2008R2`, `Server2012`, `Server2012R2`, `Server2016`, `Server2019`, `Server2022`, `Server2025`), `MinVersion`, `MaxVersion`, `ProductType` (`Workstation`, `Server`, `DomainController`), `NameLike` | Windows matches all that are given (any one of the releases). Versions look like `10.0.22631` |
| `LoggedOnUser` | `State`: `LoggedOn` or `NotLoggedOn` | Someone is, or nobody is, signed in (console or Remote Desktop) |
| `File` | `Path`, `State`: `Exists`, `NotExists`, `VersionLessThan`, `VersionAtLeast`, `Version` | The file test is true. A missing file counts as older |
| `Registry` | `Path`, `ValueName`, `State`: `Exists`, `NotExists`, `Equals`, `NotEquals`, `VersionLessThan`, `VersionAtLeast`, `Value` | The key or value test is true |
| `Application` | `Name` (wildcards; one or a list), `State`: `Installed`, `NotInstalled`, `OlderThan`, `NotInstalledOrOlder`, `AtLeast`, `Version` | Programs and Features (32- and 64-bit) matches |
| `PowerShell` | `Script` | The script's last output is true |

Wildcards follow PowerShell's rules: `*` any text, `?` one character, `[abc]` one of a set, and a backtick escapes the next character.

## Library fields

Packages imported from the package library also carry `Source: 'winget'`, `WinGetId`, `Architecture`, `PreferType`, `Locale`, `VersionCheck`, `InstallerType` and `Updated`. Steps and conditions marked `Managed: true` are replaced on update; everything else is yours. See [package-library.md](package-library.md).

## Exporting and importing

**Export** on the Packages screen saves packages and folders to one `.odpack` file, to import on another OpenDeploy Server or keep as a backup. Folders bring their packages and the folders inside them, and packages bring any packages their steps run. With **Include installers and files** ticked (the default), installers used from a share go in the file too, so it works anywhere. An `.odpack` is a zip: `opendeploy.json`, then `packages/1/package.yaml` with `packages/1/files/...`, and `groups/1.yaml`.

**Import** takes an `.odpack` or a PDQ Deploy export (`.xml`) and shows what's in it first. You choose which packages to bring in, and what to do when a name is already taken: skip it, replace the one here, or keep both (`Name (2)`).

## Importing from PDQ Deploy

**From PDQ** on the Packages screen brings packages across from PDQ Deploy. If PDQ Deploy is installed on the same computer as the console, **Read from PDQ Deploy** reads every package straight from PDQ Deploy's database (`C:\ProgramData\Admin Arsenal\PDQ Deploy\Database.db`). That works with any edition, free or Enterprise, and PDQ Deploy can stay open. If Windows only lets administrators read the database, the console asks once (a Windows administrator prompt) to make a copy. Otherwise, select packages or folders in PDQ Deploy, use **File > Export**, and choose the `.xml` files. Its folders come across as they are, including folders inside folders.

| PDQ Deploy | OpenDeploy |
|---|---|
| Install step | `Install` step. `$(Repository)` becomes PDQ's repository folder. Installers stay where they are unless you tick **Copy installers into the packages**. For an MSI, `/q`, `/qn`, `/quiet`, `/passive` and `/norestart` are removed, because every MSI already runs silently with no restart. *Include entire directory* becomes `IncludeFolder`. |
| Command, PowerShell, File Copy, Reboot, Sleep, Message and Nested steps | The same step type |
| Success codes, error mode, enabled, title | The same, on the step |
| OS condition (architecture and versions) | `Architecture` and `OS` (`Release`) conditions |
| Logged-on user and file conditions | `LoggedOnUser` and `File` conditions |
| Custom timeout | `Options: TimeoutMinutes` |

The preview marks each package **Ready**, **Adjusted** (changed to work the same way here, nothing to do), **Needs a look** (for example a PDQ Inventory collection condition, a *Run As* other than the deploy account, or a Scan step, which have no equivalent), or **Can't reach installer** (the server's account can't read it).
