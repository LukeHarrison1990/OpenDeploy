# Roadmap

| Stage | What | Status |
|---|---|---|
| 1. Foundations | Repository, core library (package format, validation, WinGet package library), command-line tool, Windows builds and tests on GitHub | **Done** |
| 2a. Engine | C# runner for targets (Native AOT), push engine over `ADMIN$`, restart and resume, history, `deploy` and `history` commands | **Done** |
| 2b. Server | The OpenDeploy Server Windows service: runs deployments in the background as its own account, local API on a secured named pipe; Active Directory targeting (OU, group, LDAP filter) | **Done** |
| 3a. Console | WPF console driving the server: packages with preview, package library and updates, deploy dialog (names, file, Active Directory), live deployment results, cancel and redeploy | **Done** |
| 3a+. Console tweaks | Package groups (saved, and one-off sets of packages in the Deploy dialog; a failed package doesn't stop the rest unless you ask), notices in the console when deployments finish, listing what failed where; Active Directory browser with a tree and a list of chosen computers | **Done** |
| 3b. Package editor | Create, edit, copy and delete packages in the console: steps, conditions, files; start a package from an MSI or EXE (name, version and silent switches filled in); the server API to save them and upload installers | Done |
| 3c. Switching from PDQ | Installers that stay where they are (shares, with an option to copy them in), Windows release conditions, OpenDeploy export and import (`.odpack`), importing PDQ Deploy packages and folders (from an installed copy or its `.xml` exports) | Done |
| 4. First release (v0.1) | New logo; MSI installer (WiX) with licence, setup type (console, server or both), service account check and firewall rule; consoles on other computers (HTTPS with Windows sign-in, the server's own certificate trusted on first use); releases published on GitHub from a version tag | Done (v0.1.0) |
| 4a. Updates | The console checks GitHub for new releases, then downloads the installer, checks its SHA-256 hash and runs it; tells you when a server on another computer is behind; can be turned off with `UPDATECHECK=0` or the registry | Done |
| 4b. WinGet search | Search every package in WinGet from the console and the command line, from WinGet's own index, which also gives versions without GitHub's request limit | Done |
| 4c. ZIPs and portable apps | Library packages whose installer is inside a ZIP, and portable apps (installed into Program Files with a Start menu shortcut and a Programs and Features entry) | Done |
| 4d. Folders | The Packages screen as a tree of folders, like PDQ Deploy: each package in one folder, folders inside folders, drag to move and reorder, deploy a folder; PDQ's nested folders come across as they are; groups from older versions become folders | Done |
| 4e. Inventory | Like PDQ Inventory, built into the same server and console: agentless scans over `ADMIN$` (hardware, Windows, programs for the computer and each user, updates, drives, network, services, users, security, printers, custom scanners); online checks and scheduled rescans; computers from Active Directory, kept in step; dynamic, static and folder collections with rules, OpenDeploy's own collections, and an "outdated" collection for each package that checks versions; deploying to collections; history of changes; Wake-on-LAN, Remote Desktop and CSV export | Done |
| 4+. Code signing | Sign the programs and installer, so Windows SmartScreen knows the publisher | Planned |
| 5. Later | Scheduling and retrying offline computers (with history moving to SQLite), email reports, MSIX installers, then a PXE boot server | Planned |

