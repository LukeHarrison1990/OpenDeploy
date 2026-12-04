# Roadmap

| Stage | What | Status |
|---|---|---|
| 1. Foundations | Repository, core library (package format, validation, WinGet package library), command-line tool, Windows builds and tests on GitHub | **Done** |
| 2. Engine | C# runner for targets, push engine over `ADMIN$`, restart and resume, deploy from the command line; then the OpenDeploy Server service with SQLite history | Next |
| 3. Console | Port the prototype's WPF console so it drives the server: packages, package editor, library, deploy dialog, live results | Planned |
| 4. First release (v0.1) | MSI installer (WiX), code signing, release on GitHub | Planned |
| 5. Later | Scheduling and retrying offline computers, email reports, full WinGet search, ZIP and MSIX installers, then a PXE boot server | Planned |

The [PowerShell prototype](../prototype/powershell) covers most of stages 2 and 3 already and stays usable until the C# versions replace it.
