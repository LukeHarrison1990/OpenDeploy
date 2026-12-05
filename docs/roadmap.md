# Roadmap

| Stage | What | Status |
|---|---|---|
| 1. Foundations | Repository, core library (package format, validation, WinGet package library), command-line tool, Windows builds and tests on GitHub | **Done** |
| 2a. Engine | C# runner for targets (Native AOT), push engine over `ADMIN$`, restart and resume, history, `deploy` and `history` commands | **Done** |
| 2b. Server | The OpenDeploy Server Windows service: runs deployments in the background as its own account, local API on a secured named pipe; Active Directory targeting (OU, group, LDAP filter) | **Done** |
| 3a. Console | WPF console driving the server: packages with preview, package library and updates, deploy dialog (names, file, Active Directory), live deployment results, cancel and redeploy | **Done** |
| 3a+. Console tweaks | Package groups (saved, and one-off sets of packages in the Deploy dialog; a failed package doesn't stop the rest unless you ask), notices in the console when deployments finish, listing what failed where; Active Directory browser with a tree and a list of chosen computers | Testing |
| 3b. Package editor | Create, edit, copy and delete packages in the console: steps, conditions, files; the server API to save them and upload installers | Next |
| 4. First release (v0.1) | MSI installer (WiX), code signing, release on GitHub | Planned |
| 5. Later | Scheduling and retrying offline computers (with history moving to SQLite), email reports, full WinGet search, ZIP and MSIX installers, then a PXE boot server | Planned |

The [PowerShell prototype](../prototype/powershell) has a working GUI for stage 3 already and stays usable until the C# versions replace it.
