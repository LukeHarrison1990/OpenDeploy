# Inventory

OpenDeploy keeps an inventory of your computers, like PDQ Inventory: their hardware, Windows version, programs, Windows updates, drives, network cards, services, users and security settings. It groups them into **collections** that update themselves, and you can deploy straight to a collection.

Inventory is part of OpenDeploy rather than a separate program. The same server keeps it, the same console shows it, and scans reach computers the same way deployments do.

## How a scan works

The server scans a computer much as it deploys to one, so nothing is installed and only file sharing (TCP 445) is needed:

1. It copies the runner (`ODRunner.exe`) and a `scan.json` to `\\COMPUTER\ADMIN$\OpenDeploy\scan-<id>\`.
2. It starts the runner as a temporary service, `ODScan_<id>`, through the computer's Service Control Manager. The runner runs as SYSTEM.
3. The runner reads the computer and writes `inventory.json`:
   - **From the registry and Windows itself:** Windows' name, version, release and edition; manufacturer, model, BIOS and processor; programs in Programs and Features, both for the whole computer (64- and 32-bit) and for each user; drives and free space; network cards; user profiles; Secure Boot; whether a restart is pending.
   - **From WMI, in one Windows PowerShell run:** serial number, memory, type of computer (laptop, desktop, server or virtual machine), signed-in user, last start; Windows updates; BitLocker; services; TPM, antivirus and firewall; local administrators; printers and shared folders.
4. The server reads `inventory.json`, removes the service and the folder, and saves the scan.

Each part is read separately. If one fails, for example because WMI is broken on that computer, the scan is still saved, marked **Partly scanned**, and the parts that failed keep what the last scan found.

**Programs installed for one user** are in that user's registry hive. Hives of signed-in users are read as they are. For other users, the runner loads their `NTUSER.DAT` briefly and unloads it again. On shared computers with many profiles, it only does this for the 25 most recently used profiles, and only for profiles used in the last 120 days.

To try a scan on one computer by hand, run this as an administrator on it:

```powershell
ODRunner.exe scan C:\Temp\scan
```

The results are in `C:\Temp\scan\inventory.json`.

## Keeping it up to date

The server does the following in the background. You can change each setting in the console, under **Inventory** > **Settings**.

| Setting | Default | What it does |
|---|---|---|
| Check which computers are online every | 10 minutes | Knocks on TCP 445. Computers that answer are **Online**. |
| Scan each computer every | 24 hours | Rescans computers whose last scan is older than this. While checks are on, computers known to be off aren't tried. |
| Scan when it comes back online | On | A computer that was off and whose scan is due is scanned as soon as it answers. |
| Scan at once, at most | 8 | How many computers are scanned at the same time. |
| Give up on a scan after | 10 minutes | |
| Keep the history of changes for | 365 days | Older changes are deleted once a day. |
| What to scan | Everything | Turn parts off to make scans quicker. Windows' name and version are always read. |

A scan that fails is retried after an hour, or sooner if the computer comes back online.

### Adding computers

- **By hand:** in the console, under **Add computers**, type or paste names, add them from a file, or pick them from Active Directory. From the command line, use `opendeploy inventory add PC01 PC02`, `--file computers.txt`, or `--ad-ou`, `--ad-group` or `--ad-filter`.
- **From Active Directory, automatically:** the Inventory screen says under its title whether this is on; choose **Set up...** (or **Change...**). Or, when you add computers from an OU or group in **Add computers**, leave **Keep adding new computers from ... automatically** ticked. In the settings, under **Active Directory**, you can add an OU, a group, an LDAP filter, or a mix of them. A computer must match everything you give. The server looks there every 4 hours, adds new computers and scans them. With **Remove computers that leave** ticked, computers this source added are removed when they're no longer there. **Look now** does it straight away.

## Collections

A collection is a set of computers. There are three kinds:

- **Dynamic:** computers that match rules, worked out again every time it's used.
- **Static:** computers you choose.
- **Folder:** holds other collections. Its computers are all the computers in the collections inside it.

### Rules

A rule tests one thing about a computer: a **field**, an **operator** and usually a **value**. A collection matches computers that pass **all** of its rules, or **any** of them. A **group of rules** has its own all/any, so you can write things like "laptops that have Chrome **or** Firefox older than a version".

| Kind of field | Operators | Examples |
|---|---|---|
| Text | is, is not, contains, doesn't contain, starts with, ends with, matches (`*` and `?`), doesn't match, is known, is unknown | Model, signed-in user, Windows release |
| A list of values | the same; matches if any value does (or, for "is not" and the other negatives, if none does) | IP address, MAC address, local administrator |
| Number or version | is, is not, less than, at most, more than, at least | Memory (GB), free space on the Windows drive (GB), Windows version, TPM version |
| Date | more than N days ago, within the last N days, before, after | Last scanned, last started, antivirus definitions updated |
| Yes/no | is yes, is no, is unknown | Online, Secure Boot, restart pending |
| Program | is installed, is not installed, optionally with a version (older than, at least...) | Google Chrome older than 131 |
| Windows update | is installed, is not installed | KB5044284 |
| Collection | is in, is not in | in "Lab PCs" |

Computers that have never been scanned don't match program or Windows update rules either way, because it isn't known what they have.

### OpenDeploy's own collections

These are made by OpenDeploy. They can't be changed or deleted, but you can **duplicate** one to make your own version.

- **All computers**
- **Status:** Online, Offline, Never scanned, Not scanned for 7 days, Scan problems, Restart pending
- **Outdated software:** one collection for each package that checks versions (see below)
- **Windows:** one collection for each Windows release in use (Windows 11, Windows 10, Server 2022...)
- **Hardware:** Laptops, Desktops, Virtual machines, Servers, Low disk space (a drive under 10% free), Less than 8 GB of memory
- **Security:** BitLocker off, No TPM 2.0, Secure Boot off, Antivirus off or out of date, Firewall off

### Outdated software

Packages from the package library check the installed version before they run: their **Installed application** condition says which program they install (by its name in Programs and Features) and which version. Your own packages can do the same.

For every package with such a condition, OpenDeploy makes a collection under **Outdated software**. It holds the computers that have the program installed at an older version than the package's. When you update a package from the library, its collection follows the new version straight away.

Select one, choose **Deploy Chrome to these**, and the Deploy window opens with that package and those computers. Computers that are already up to date drop out of the collection after their next scan.

## Out-of-date software

A program is out of date when one of your packages installs a newer version of it. Packages know which program and version they install from their **Installed application** condition, which library packages always have. Programs without such a package aren't counted. It's decided exactly as the package decides when it's deployed, so the list never names a computer the package would skip: only programs installed for the whole computer count (not one user's own copy, which the package can't update), and when several entries match, such as an old 32-bit one left behind next to the new one, the newest version is the one that counts.

- The computer list's **Updates** column says how many of each computer's programs are out of date.
- A computer's details show which ones, with **Update this computer...**, which opens the Deploy window with the packages that update them. The **Programs** tab marks each one with the version it would go to.
- The **Updates** tab lists every package that would update computers, and which computers. **Update these...** opens the Deploy window for one package. **Update everything...** asks first, then starts one deployment per package, each to the computers it would update.
- Above the computer list, **Update N computers...** updates every out-of-date program on the computers listed (as the collection and filter show them), or on the selected computers if several are selected. It asks first, then starts one deployment per package. Right-click for the same.
- On the **Software** tab, the **Package** and **Out of date** columns show the same for each program, and **Update N computers with ...** deploys it.
- `opendeploy inventory updates` lists them from the command line.

After a deployment, the server rescans every computer it reached, including ones it skipped as already up to date, so they drop off the list as they're updated. **Check again** on the Updates tab rescans the computers listed there, and the list updates by itself when the scans finish. To get the newest version first, update the package from the library (**Package Library** > **Check for updates**); the out-of-date lists follow the package's new version straight away.

## Deploying to collections

- On the Inventory screen, **Deploy...** deploys to the selected computers, and **Deploy to these...** deploys to every computer in the selected collection.
- In the Deploy window, **Add from inventory...** adds the computers in one or more collections.
- From the command line, `opendeploy deploy "7-Zip" --collection "Lab PCs" --server`.
- Through the API, `TargetQuery` takes `collections` (IDs or names) as well as computer names and Active Directory.

The computers are worked out when the deployment starts.

## Changes

Each scan is compared with the one before. These changes are recorded:

- programs installed, removed and updated (for the computer, or for one user)
- Windows updates installed
- a new Windows version or release
- hardware: memory, processor, model, serial number, BIOS, drives added, removed or resized, and BitLocker turned on or off
- accounts becoming, or no longer being, local administrators

Parts of a scan that failed aren't compared, so a scan that couldn't read programs doesn't look as if everything was removed. The **Changes** tab shows changes across the inventory, and each computer's **Changes** tab shows that computer's own.

## Tools

On the Inventory screen, for the selected computers:

- **Scan now**
- **Deploy...**
- **Wake:** sends Wake-on-LAN to computers scanned at least once, using their network cards' MAC addresses. The server sends the magic packet to its own network and to the computer's last known /24 subnet. Wake-on-LAN has to be turned on in the computer's BIOS and network card, and routers between subnets have to pass directed broadcasts.
- **Remote Desktop**, **Open C$** and **Manage** (Computer Management). These open on the computer the console runs on, as you.
- **Export...** saves the list as a CSV file, which Excel opens.
- **Notes:** free text for each computer, such as where it is. The filter searches notes too.

## Custom scanners

Under **Settings** > **Custom scanners**, add something extra to collect on every scan:

- **Registry:** every value in a key, or one value (`HKLM:\SOFTWARE\Contoso`, value `LicenceKey`).
- **File:** whether a file exists, and its version, size and date (`%ProgramFiles%\Contoso\app.exe`).
- **PowerShell:** a script that runs as SYSTEM on each computer. Each object it outputs becomes a row, and each property a column. For example, `Get-Printer | Select-Object Name, DriverName, Shared`.

Results show on each computer's **Custom** tab.

## Privacy

The inventory records who is signed in to each computer, which user profiles it holds, and what each user installed. In the UK and EU, that's personal data. Keep the history no longer than you need it (see **Keep the history of changes for**), and tell users that their computers are inventoried, as your organisation's policies require.

## Where it's kept

Everything is in one SQLite database, `Inventory.db`, in the data folder (`C:\ProgramData\OpenDeploy`). It uses the SQLite engine that comes with Windows (`winsqlite3.dll`), so nothing extra is installed. It holds:

- each computer: when it was added and where from, whether it's online, its last scan in full, and the headline facts
- the programs and Windows updates of every computer, for collections and searches
- the history of changes
- your collections and the inventory settings

Back up the data folder to keep it. The database is fine for a few thousand computers.

## The API

| Endpoint | What it does |
|---|---|
| `GET /api/inventory/status` | Counts of computers, online and offline, scans waiting and running, last check and sync |
| `GET /api/inventory/computers?collection=` | Computers (all, or in a collection), with their headline facts |
| `GET /api/inventory/computers/{name}` | One computer: its full last scan, recent changes and the collections it's in |
| `POST /api/inventory/computers` | Adds computers (`computers`, `scan`, `source`) |
| `POST /api/inventory/computers/remove` | Removes computers (`computers`) |
| `PUT /api/inventory/computers/{name}/notes` | Saves a computer's notes |
| `POST /api/inventory/scan` | Queues scans (`computers`) |
| `POST /api/inventory/wake` | Sends Wake-on-LAN (`computers`) |
| `GET /api/inventory/collections` | Every collection, with how many computers are in it now |
| `GET /api/inventory/collections/{id}/members` | The computers in a collection (ID or name) |
| `POST /api/inventory/collections/preview` | Who a collection being edited would hold, and any problems with its rules |
| `PUT /api/inventory/collections` | Saves a collection (no `id`: a new one) |
| `DELETE /api/inventory/collections/{id}` | Deletes one of your collections; collections in a folder move up a level |
| `GET /api/inventory/fields` | The fields rules can test, and their operators |
| `GET /api/inventory/software?q=` | Programs across the inventory, with how many computers have each and which versions |
| `GET /api/inventory/software/installs?name=&version=` | The computers with a program |
| `GET /api/inventory/updates` | Packages that would update computers, and which computers |
| `GET /api/inventory/changes?computer=&days=` | Changes, newest first |
| `GET /api/inventory/settings`, `PUT` | The inventory settings |
| `POST /api/inventory/sync` | Looks in Active Directory now |

## From the command line

```powershell
opendeploy inventory add PC01 PC02          # or --file, --ad-ou, --ad-group, --ad-filter; --no-scan
opendeploy inventory list                    # --collection "Laptops"
opendeploy inventory show PC01
opendeploy inventory scan --collection "Never scanned"
opendeploy inventory wake --collection "Lab PCs"
opendeploy inventory collections
opendeploy inventory software chrome
opendeploy inventory updates
opendeploy inventory changes PC01 --days 30
opendeploy inventory sync
opendeploy deploy "Google Chrome" --collection "Chrome" --server
```
