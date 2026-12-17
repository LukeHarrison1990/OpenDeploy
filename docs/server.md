# OpenDeploy Server

`opendeploy-server.exe` is a Windows service that runs deployments in the background. A deployment started through it keeps going when you close the console or sign out, and runs as the service's account rather than yours. It serves the OpenDeploy Console (`OpenDeployConsole.exe`) and `opendeploy ... --server`.

## Installing

The installer (`OpenDeploy-<version>.msi`) is the easy way: choose **Console and Server** or **Server only**, enter the service account and its password (checked before anything is installed), and choose whether consoles on other computers may connect. To install it silently:

```powershell
msiexec /i OpenDeploy-0.1.0.msi /qn ADDLOCAL=Server SERVICEACCOUNT=CONTOSO\svc-deploy SERVICEPASSWORD=...
msiexec /i OpenDeploy-0.1.0.msi /qn ADDLOCAL=Console CONSOLESERVER=deploy01
```

Add `NETWORK=0` to keep the server to this computer, `NETWORKPORT=9000` for another port, or `UPDATECHECK=0` to stop the console checking GitHub for new releases by itself. Upgrading asks for the account's password again (it isn't stored). A service installed by hand before is replaced.

Without the installer, run as administrator, from the folder that holds `opendeploy-server.exe` and the `runners` folder:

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

Consoles on the server's own computer use the local named pipe `\\.\pipe\OpenDeploy`. Consoles on other computers connect over HTTPS, on port 8455, if that's turned on (the installer's tick box, or `--network`). Either way, these can connect:

- **Administrators** on the server's computer (from an elevated window);
- the **service account**;
- the **person who installed it** (elevated or not);
- anyone added with `--allow`, e.g. `--allow "CONTOSO\IT Desktop Team"`.

The list is kept in `C:\ProgramData\OpenDeploy\server.json`. Add to it with `opendeploy-server allow "CONTOSO\IT Desktop Team"`, then restart the service.

## Consoles on other computers

```powershell
.\opendeploy-server configure --network          # port 8455; or --network 9000
.\opendeploy-server configure --no-network       # this computer only
```

Then restart the service, and open TCP port 8455 in the server's firewall (the installer does this for you).

- **Signing in.** The console signs in as whoever is using it, with their Windows account (Kerberos, or NTLM), so there's no separate password. Only the people in the list above are let in; anyone else is told who they're signed in as and how to be added.
- **Encryption.** Connections use HTTPS. The server makes its own certificate the first time (for its name, valid for 10 years) and keeps it in the computer's certificate store (Local Computer > Personal, "OpenDeploy Server").
- **Trusting the server.** The first time a console connects, it shows the certificate's fingerprint and asks whether to trust it, then remembers it. To check the fingerprint, run `.\opendeploy-server certificate` on the server. If the certificate changes (say the server is rebuilt), the console says so and asks again through **Change server**.

On the console, the server is chosen when it first opens (if there's none on that computer), or with **Change server** in the sidebar: enter `deploy01`, `deploy01.school.local`, an IP address, or `name:port`.

## Using it from the command line

```powershell
.\opendeploy server status
.\opendeploy deploy "7-Zip" PC01 PC02 --server
.\opendeploy deploy "Google Chrome" --ad-ou "OU=Workstations,DC=contoso,DC=com" --server
.\opendeploy deploy --folder "New starter PC" PC01 --server
```

With `--server`, the command line hands the deployment over and follows its progress. Press Ctrl+C to stop watching; the deployment carries on. Deployments made either way appear in `opendeploy history`.

## Logs and data

Everything is in `C:\ProgramData\OpenDeploy` (or `OPENDEPLOY_ROOT`):

| Folder | What |
|---|---|
| `Packages` | Packages, shared with the command line and the console |
| `Groups` | Package folders, one YAML file each (`Parent` for a folder inside another) |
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
| `GET /api/packages/{name}/source` | A package's package.yaml text, its files and any problems (for the editor) |
| `POST /api/packages/save` | Saves a new, changed or renamed package from its YAML (`oldName` for an existing one); its folder follows a rename |
| `POST /api/packages/{name}/copy` | Copies a package and its files under a new name |
| `DELETE /api/packages/{name}` | Deletes a package and its files, and takes it out of its folder |
| `PUT /api/packages/{name}/files?path=` | Uploads a file into the package (streamed; no size limit) |
| `DELETE /api/packages/{name}/files?path=` | Deletes a file from the package |
| `GET /api/packages/{name}/problems` | What would stop a package deploying (empty when ready) |
| `GET /api/groups` | Package folders (called groups in the API), each with its `parent`, its packages in order and any problems |
| `GET /api/groups/{name}` | One folder |
| `PUT /api/groups` | Saves a folder (`oldName` renames one, `parent` puts it inside another); its packages leave any other folder |
| `DELETE /api/groups/{name}` | Deletes a folder; what was in it moves up a level |
| `POST /api/folders/move` | Moves packages and folders into a folder (`folder`, null for the top level), packages before `before` |
| `GET /api/folders/notes`, `DELETE` | Packages that were in more than one group when folders replaced groups (shown once by the console) |
| `POST /api/targets/resolve` | Turns names, an Active Directory query and inventory collections (`collections`) into a list of computers |
| `GET /api/directory?parent=` | What's inside a domain, OU or container (no parent: the domain) |
| `GET /api/directory/search?q=` | Computers, groups and OUs whose name contains the text |
| `POST /api/directory/computers` | Turns OUs, groups and computers into computer names (sub-OUs and nested groups count) |
| `POST /api/deployments` | Starts a deployment of a package, several packages in order (`packages`), or a folder (`group`: everything in it, top to bottom); answers 202 with its ID |
| `GET /api/deployments?last=50` | Running and recent deployments |
| `GET /api/deployments/{id}` | One deployment: live status while running, full results afterwards |
| `POST /api/deployments/{id}/cancel` | Cancels a running deployment |
| `GET /api/library/popular` | The curated popular packages |
| `POST /api/library/import` | Imports packages from WinGet |
| `GET /api/library/updates` | Checks library packages for newer versions |
| `POST /api/library/update` | Updates library packages |
| `/api/inventory/...` | The inventory: computers, scans, collections, software, changes and settings. See [inventory.md](inventory.md#the-api) |

Errors come back as `{"error": "..."}` with status 400 (bad request) or 404 (not found).
