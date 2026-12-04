# Package format

A package is a folder containing `package.yaml` and a `files` folder. Step file paths are relative to `files`.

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

## Step types

| Type | Fields | Notes |
|---|---|---|
| `Install` | `File`, `Parameters` | `.msi` runs as `msiexec /i … /qn /norestart` with a log; `.msp` as a patch; `.msu` with `wusa /quiet /norestart`; `.ps1`, `.cmd`, `.bat` and `.exe` run directly. For `.exe`, put the silent switches in `Parameters`. |
| `Command` | `Command` | Runs as a batch file, in the package's files folder. Several lines allowed. |
| `PowerShell` | `Script` | Runs in Windows PowerShell as SYSTEM. `exit 1` fails the step. |
| `FileCopy` | `Source`, `Destination` | `Source` is relative to `files` (wildcards allowed). Environment variables work in `Destination`. |
| `Uninstall` | `Application`, `Parameters` | `Application` is the name in Programs and Features, wildcards allowed, or a list. MSI products are removed with `msiexec /x {code} /qn`; others use their quiet uninstall command, or their uninstall command plus `Parameters`. |
| `Reboot` | `DelaySeconds` | Restarts the computer. The deployment waits for it to come back, then carries on with the next step. |
| `Sleep` | `Seconds` | Waits. |
| `Message` | `Text`, `Seconds` | Shows a message to anyone logged on. |
| `Nested` | `Package` | Runs another package's steps here. Its package conditions, and this step's, apply to all of its steps. Loops are caught. |

## Condition types

| Type | Fields | Passes when |
|---|---|---|
| `Architecture` | `Value`: `x64`, `x86`, `arm64` (one or a list) | The computer's architecture is listed |
| `OS` | `MinVersion`, `MaxVersion`, `ProductType` (`Workstation`, `Server`, `DomainController`), `NameLike` | Windows matches all that are given. Versions look like `10.0.22631` |
| `LoggedOnUser` | `State`: `LoggedOn` or `NotLoggedOn` | Someone is, or nobody is, signed in (console or Remote Desktop) |
| `File` | `Path`, `State`: `Exists`, `NotExists`, `VersionLessThan`, `VersionAtLeast`, `Version` | The file test is true. A missing file counts as older |
| `Registry` | `Path`, `ValueName`, `State`: `Exists`, `NotExists`, `Equals`, `NotEquals`, `VersionLessThan`, `VersionAtLeast`, `Value` | The key or value test is true |
| `Application` | `Name` (wildcards; one or a list), `State`: `Installed`, `NotInstalled`, `OlderThan`, `NotInstalledOrOlder`, `AtLeast`, `Version` | Programs and Features (32- and 64-bit) matches |
| `PowerShell` | `Script` | The script's last output is true |

Wildcards follow PowerShell's rules: `*` any text, `?` one character, `[abc]` one of a set, and a backtick escapes the next character.

## Library fields

Packages imported from the package library also carry `Source: 'winget'`, `WinGetId`, `Architecture`, `PreferType`, `Locale`, `VersionCheck`, `InstallerType` and `Updated`. Steps and conditions marked `Managed: true` are replaced on update; everything else is yours. See [package-library.md](package-library.md).
