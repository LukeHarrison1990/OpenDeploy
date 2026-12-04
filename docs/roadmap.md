# Roadmap

| Stage | What | Status |
|---|---|---|
| 1. Foundations | Repository, core library (package format, validation, WinGet package library), command-line tool, Windows builds and tests on GitHub | **Done** |
| 2a. Engine | C# runner for targets (Native AOT), push engine over `ADMIN$`, restart and resume, history, `deploy` and `history` commands | **Done** |
| 2b. Server | The OpenDeploy Server Windows service hosting the engine, with SQLite history and a local API; Active Directory targeting | Next |
| 3. Console | Port the prototype's WPF console so it drives the server: packages, package editor, library, deploy dialog, live results | Planned |
| 4. First release (v0.1) | MSI installer (WiX), code signing, release on GitHub | Planned |
| 5. Later | Scheduling and retrying offline computers, email reports, full WinGet search, ZIP and MSIX installers, then a PXE boot server | Planned |

The [PowerShell prototype](../prototype/powershell) covers stage 3 (the console) already and stays usable until the C# versions replace it.
