# Package library

The package library builds ready-to-deploy packages from the [WinGet community repository](https://github.com/microsoft/winget-pkgs), Microsoft's MIT-licensed collection of manifests for thousands of Windows apps, updated daily by the community.

## What an import does

For a WinGet ID such as `Google.Chrome`:

1. **Finds the version.** It lists the package's version folders on GitHub and takes the newest that has an installer manifest, or the one you ask for with `--version`.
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

`opendeploy library check` compares each library package with the newest WinGet version. `opendeploy library update <name>` (or `--all`) downloads the new installer and replaces the managed step and conditions. Your own steps and conditions stay where they are, and the old installer is deleted.

## Not supported yet

- MSIX/AppX-only apps (for example the new Microsoft Teams, and PowerShell 7 as WinGet packages it)
- Installers wrapped in ZIP files (for example Paint.NET)
- Apps that only install per user (for example Slack)
- Searching all of WinGet from the tool. For now, `library search` covers the curated popular list, and any ID from [winget.run](https://winget.run) or [winstall.app](https://winstall.app) can be imported directly.

## GitHub limits

Version lookups use GitHub's API, which allows about 60 requests an hour without signing in. That's plenty for normal use. For bulk imports, set `GITHUB_TOKEN` to a personal access token (it needs no permissions).
