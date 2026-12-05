# OpenDeploy Server

`opendeploy-server.exe` is a Windows service that runs deployments in the background. A deployment started through it keeps going when you close the console or sign out, and runs as the service's account rather than yours. It serves the OpenDeploy Console (`OpenDeployConsole.exe`) and `opendeploy ... --server`.

## Installing

Run as administrator, from the folder that holds `opendeploy-server.exe` and the `runners` folder:

```powershell
.\opendeploy-server install --account CONTOSO\svc-deploy
```

The account can be given as `DOMAIN\name` (the domain's short name, as `whoami` shows it), `name@domain.com`, or `.\name` for a local account. The installer checks that it exists before asking for its password, then checks the password, so a typo can't leave a half-installed service. The account:

- needs to be a **local administrator on the computers you deploy to**, usually through a domain group in each PC's Administrators group;
- is given the **Log on as a service** right automatically;
- doesn't need to be a domain admin. Don't use one.

Without `--account`, the service runs as LocalSystem. That only works if the server's computer account is an administrator on the targets, so a dedicated account is usually simpler.

The service starts automatically with Windows. To remove it: `.\opendeploy-server uninstall`. Packages and history are kept.

## Who can use it

The server only listens on the local named pipe `\\.\pipe\OpenDeploy`; nothing is opened on the network. These can connect:

- **Administrators** on the server's computer (from an elevated window);
- the **service account**;
- the **person who installed it** (elevated or not);
- anyone added with `--allow`, e.g. `--allow "CONTOSO\IT Desktop Team"`.

The list is kept in `C:\ProgramData\OpenDeploy\server.json`. Restart the service after editing it.

## Using it from the command line

```powershell
.\opendeploy server status
.\opendeploy deploy "7-Zip" PC01 PC02 --server
.\opendeploy deploy "Google Chrome" --ad-ou "OU=Workstations,DC=contoso,DC=com" --server
.\opendeploy deploy --group "New starter PC" PC01 --server
```

With `--server`, the command line hands the deployment over and follows its progress. Press Ctrl+C to stop watching; the deployment carries on. Deployments made either way appear in `opendeploy history`.

## Logs and data

Everything is in `C:\ProgramData\OpenDeploy` (or `OPENDEPLOY_ROOT`):

| Folder | What |
|---|---|
| `Packages` | Packages, shared with the command line and the console |
| `Groups` | Package groups, one YAML file each |
| `History` | One file per deployment |
| `Logs` | `server-yyyyMMdd.log`, kept for 30 days |

## Testing without installing

`.\opendeploy-server run` runs the server in the window instead of as a service. Ctrl+C stops it.

## The API

The console and command line use a small JSON-over-HTTP API on the pipe. The client library is `OpenDeploy.Client`.

| Method and path | Does |
|---|---|
| `GET /api/status` | Version, computer, service account, data folder, running deployments |
| `GET /api/packages` | All packages |
| `GET /api/packages/{name}` | A package's steps and conditions in plain English, its files and any problems |
| `GET /api/packages/{name}/problems` | What would stop a package deploying (empty when ready) |
| `GET /api/groups` | Package groups, with their packages in order and any problems |
| `GET /api/groups/{name}` | One package group |
| `PUT /api/groups` | Saves a group (`oldName` renames one) |
| `DELETE /api/groups/{name}` | Deletes a group (its packages are kept) |
| `POST /api/targets/resolve` | Turns names and an Active Directory query into a list of computers |
| `GET /api/directory?parent=` | What's inside a domain, OU or container (no parent: the domain) |
| `GET /api/directory/search?q=` | Computers, groups and OUs whose name contains the text |
| `POST /api/directory/computers` | Turns OUs, groups and computers into computer names (sub-OUs and nested groups count) |
| `POST /api/deployments` | Starts a deployment of a package, several packages in order (`packages`), or a group (`group`); answers 202 with its ID |
| `GET /api/deployments?last=50` | Running and recent deployments |
| `GET /api/deployments/{id}` | One deployment: live status while running, full results afterwards |
| `POST /api/deployments/{id}/cancel` | Cancels a running deployment |
| `GET /api/library/popular` | The curated popular packages |
| `POST /api/library/import` | Imports packages from WinGet |
| `GET /api/library/updates` | Checks library packages for newer versions |
| `POST /api/library/update` | Updates library packages |

Errors come back as `{"error": "..."}` with status 400 (bad request) or 404 (not found).
