# Package library

The package library builds ready-to-deploy packages from the [WinGet community repository](https://github.com/microsoft/winget-pkgs), Microsoft's MIT-licensed collection of manifests for thousands of Windows apps, updated daily by the community.

## Searching WinGet

WinGet itself doesn't search GitHub: it downloads a ready-made index of every package, a SQLite database (`Public/index.db`) inside `source2.msix` on Microsoft's WinGet CDN (`https://cdn.winget.microsoft.com/cache`), and searches that. OpenDeploy does the same, without needing WinGet installed (`WinGetIndex`, `WinGetIndexStore`):

- The server keeps a copy in `C:\ProgramData\OpenDeploy\Cache\WinGet` and checks for a new one once a day (a quick "not modified" answer when nothing has changed). The command-line tool keeps its own copy in `%LocalAppData%\OpenDeploy\WinGet`. A download that fails, or can't be read, never replaces a good copy; after a failure it tries again an hour later.
- It's read with the SQLite engine that comes with Windows (`winsqlite3.dll`), the same reader the PDQ Deploy import uses, so nothing extra is shipped.
- Searching is in memory and takes a few milliseconds. Every word must match the package's name, ID, short name (moniker) or a tag. An exact ID, name or short name comes first, then names starting with the text, then other matches; popular packages come before others that match as well.
- The index has each package's ID, name, short name, tags and latest version, which is all a search needs. Selecting a result reads its manifest from GitHub to show its publisher, description and the installer an import would use, or why it can't be deployed.

The index is WinGet's internal format, not a published API, and Microsoft has changed it before (this is version 2). If it changes again, searching stops with a clear message, and importing by ID carries on working through GitHub as below.

## What an import does

For a WinGet ID such as `Google.Chrome`:

1. **Finds the version.** WinGet's index gives the latest version, and the ID's exact spelling (GitHub's paths are case-sensitive, so `google.chrome` works too). Without the index, it lists the package's version folders on GitHub and takes the newest that has an installer manifest. `--version` asks for a particular one.
2. **Picks an installer** for silent, machine-wide deployment as SYSTEM (`InstallerSelector`):
   - the wanted architecture (`--arch`, x64 by default), falling back to architecture-neutral, then to x86 for x64;
   - never a per-user installer;
   - MSI first by default, or EXE with `--prefer exe`;
   - the wanted language (`--locale`, en-US by default) where installers differ by language;
   - an EXE only if its silent switches are known.
3. **Works out the command line** (`InstallerCommandLine`): the manifest's own silent switches, or the standard ones for NSIS (`/S`), Inno Setup (`/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-`, plus `/ALLUSERS` for machine-wide installs) and WiX Burn bundles (`/quiet /norestart`). Duplicate switches are dropped. Codes the manifest marks as "already installed" or "restart needed" count as success.
4. **Downloads the installer** from the vendor and **refuses it if its SHA256 hash doesn't match** the manifest.
5. **Writes the package** with these conditions, all marked `Managed: true`:
   - the installer's architecture;
   - the minimum Windows version, if the manifest gives one;
   - unless `--no-version-check` is used, a check that skips computers that already have this version or newer. It matches the name in Programs and Features exactly, followed by a space, or followed by a dot. That covers names like "Mozilla Firefox (x64 en-US)" or "Python 3.13.17 (64-bit)" without matching "GitHub Desktop" for "Git".

## Updates

`opendeploy library check` compares each library package with the newest WinGet version, from the index. `opendeploy library update <name>` (or `--all`) downloads the new installer and replaces the managed step and conditions. Your own steps and conditions stay where they are, and the old installer is deleted.

## Not supported yet

- MSIX/AppX-only apps (for example the new Microsoft Teams, and PowerShell 7 as WinGet packages it)
- Installers wrapped in ZIP files (for example Paint.NET)
- Apps that only install per user (for example Slack)

## GitHub limits

Manifests and installers are read from `raw.githubusercontent.com` and the vendors' own sites, which have no such limit. GitHub's API, which allows about 60 requests an hour without signing in, is only used when WinGet's index isn't available. If that happens during bulk imports, set `GITHUB_TOKEN` to a personal access token (it needs no permissions).
