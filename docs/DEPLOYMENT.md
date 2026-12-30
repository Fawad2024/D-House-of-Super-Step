# Deployment

## Requirements (standalone mode)

| | Minimum | Recommended |
|---|---|---|
| OS | 64-bit Windows 10 version 1809 or Windows 11 | Windows 11 (x64) |
| Processor | Intel Core i3 or equivalent | Intel Core i5 or equivalent |
| RAM | 4 GB | 8 GB or more |
| Disk | Local storage: 500 MB for the app + space for data and backups | SSD |
| Display | 1366 × 768 (the program also fits 1024 × 640) | 1366 × 768 or larger |
| Input | Keyboard and mouse | Keyboard and mouse; a touchscreen works as a mouse |
| Hardware | none: only the computer with its screen, keyboard and mouse | see optional devices below |
| Internet | not required | only for optional e-mail and WhatsApp |

### Optional devices

All are off until switched on in **Settings › Devices on this computer** (on each PC), and each has a test button there.
A missing or failing device never stops a sale: the sale is saved and a message says what to do.

| Device | How it connects | Notes |
|---|---|---|
| USB barcode scanner | Keyboard (HID) mode, sends Enter after each code | Codes go into the article box; with the scanner switched on a scan also works when the cursor is elsewhere on the till |
| Thermal receipt printer (58/80 mm) | Windows printer driver | Optional ESC/POS test print; receipts always use the driver |
| Standard A4 printer | Windows printer driver | Invoices, reports, A4 label sheets |
| Barcode label printer | Windows printer driver (TSC, Zebra, Xprinter …) | One label per page at the label size |
| Cash drawer | RJ11 cable into the receipt printer's drawer socket | Opening command: ESC p pin 2 (most), ESC p pin 5, or DLE DC4 real-time pulse |
| Touchscreen | As a mouse | No setting needed |
| Customer display | A second monitor in **Extend** mode | Shows the logo, each item (article, name, size and colour, price), the running total, the final amount and a thank-you |

The installed app is **self-contained**: the .NET runtime is included, nothing else needs to be installed.

Measured in the foundation smoke test (Debug build): about 65–70 MB private memory and 175–190 MB working set
with every page opened.

## Building a release

```powershell
powershell -ExecutionPolicy Bypass -File build\publish.ps1
```

Needs the .NET SDK, PowerShell 7 and Microsoft Edge (for the PDF manuals), and Inno Setup 6.7 or later. A portable Inno Setup
is given with `-InnoSetup <folder>`. The script

1. publishes the program and the shop server (Release, win-x64, self-contained, ReadyToRun) to `artifacts\publish`;
2. makes the PDF manuals from `docs\USER_GUIDE.md`, `docs\RECOVERY.md`, `docs\manuals\`, the hardware guide, known limitations and checklist (`build\New-Manuals.ps1`);
3. compiles `installer\ApexSolePOS.iss` with the names, AppId, icon and pictures of the brand pack;
4. fills `release\` (not in Git):

```
release\
  Apex-SolePOS-Setup.exe
  SHA256SUMS.txt
  ReleaseNotes.txt            (from installer\ReleaseNotes.txt)
  QuickStartGuide.pdf  UserManual.pdf  AdministratorManual.pdf  BackupRecoveryGuide.pdf
  HardwareGuide.pdf  KnownLimitations.pdf  AcceptanceChecklist.pdf
```

`-Brand <id>` builds for another retailer's brand pack (see *Brand packs*). `-SkipInstaller` only publishes.

### Code signing

There is no code-signing certificate yet, so releases are **not signed** and Windows shows *Unknown publisher*. With a
certificate in the Windows certificate store, `-CertificateThumbprint <SHA-1>` signs the program files, the setup and the
uninstaller. `ReleaseNotes.txt` states what Windows reports for the finished files; it is never written by hand.

### Testing the installer

```powershell
pwsh -File build\Test-Installer.ps1 -InnoSetup <folder> -EarlierDatabase <a copy of an older apexsolepos.db>
```

It builds a test copy with its own identity, without administrator rights and with program and data in
`artifacts\installer-test`, and installs, upgrades, refuses, reinstalls and uninstalls it. A real shop installation on the same
PC is not touched. Before a release goes to a shop, also go through this on a **clean Windows 10 and Windows 11** with the real
setup file (it cannot be tested by the script):

- [ ] the Windows permission question, SmartScreen, every wizard page at 100 % and 150 % display scaling;
- [ ] install to `C:\Program Files\Apex\SolePOS`; first start, first-time setup, one sale, close;
- [ ] sign in to Windows as a **standard** user and make a sale with the same data;
- [ ] upgrade with the program open (it must ask), then closed; check the shop's logo, settings and sales;
- [ ] uninstall: the data folder is still there; install again: the shop is back;
- [ ] shop server: *Set up the shop server*, connect a counter, run it again as an upgrade, uninstall.

## What the installer does

- Checks for 64-bit Windows 10 1809 or later, warns below 4 GB of memory, and for a shop server looks for PostgreSQL.
- Asks how the computer is used: **Standalone PC**, **Counter of a shop server** or **Shop server** (`/ROLE=` when unattended).
  The answer is in `installation.json` beside the program; a counter opens the server connection window at its first start.
- Installs to `C:\Program Files\Apex\SolePOS`; data goes to `C:\ProgramData\Apex\SolePOS` with *Users: modify* permission.
- Before an upgrade: refuses an older version, waits for the program to close, copies the database to `Data\UpgradeBackups`
  (`before-setup-<version>-<time>.db`), compares the copy (SHA-256), and reads the copy with Windows' own SQLite: data with
  steps of a newer version is refused **before any file is replaced**; damage is reported.
- Keeps an existing `appsettings.json`.
- Afterwards runs `ApexSolePOS.exe --check-installation` as the normal user: the program runs, the data folder can be written,
  the data fits (exit codes in `InstallationCheck.cs`; result also in `Logs\installation-check.txt`).
- Uninstall removes the program, its shortcuts, the Windows backup task and the server service, but **never data, logs or
  backups**.

## Data locations

| Item | Default path |
|---|---|
| Database | `C:\ProgramData\Apex\SolePOS\Data\apexsolepos.db` (+ `-wal`, `-shm` while running) |
| Logs | `C:\ProgramData\Apex\SolePOS\Logs\desktop-YYYYMMDD.log` (30 days kept) |
| Backups | `C:\ProgramData\Apex\SolePOS\Backups` (or the folder chosen in setup or on the Backup and Restore page) |
| Data of copies made before the installer | stays in `C:\ProgramData\ApexSolePOS` and is used there as long as the new folder has none; nothing is moved |
| Remembered username | `%LOCALAPPDATA%\ApexSolePOS\sign-in.json` per Windows user (username only; delete it to forget) |

## Configuration (`appsettings.json` next to `ApexSolePOS.exe`)

```json
{
  "Storage": { "DataRoot": "" },
  "Regional": { "TimeZone": "Asia/Karachi" },
  "Logging": { "MinimumLevel": "Information" }
}
```

- `Storage:DataRoot` empty = `%ProgramData%\Apex\SolePOS`. Environment variables are expanded (e.g. `%PUBLIC%\POSData`).
- The application name and the first-run business name and address come from the brand pack (below); afterwards the
  business name and address are edited in the app.
- The brand pack's logo is embedded in the executable (and in `Apex.SolePOS.Reporting` for printed output). A shop's own logo is
  kept in its database.

## Brand packs (one engine, many retailers)

The Apex SolePOS engine contains no customer names. An edition is a folder under `Brands/`:

- **`apex-solepos`** (the default): the general edition for any footwear shop. `businessName` and `businessAddress` are empty; the
  owner enters name, address, contact details, tax numbers and logo in first-time setup or in Settings. Its plain shoe pictures
  are drawn by `build/New-GeneralAssets.ps1`.
- **`d-house-of-super-steps`**: that shop's own edition, with its name and logo also on the icon, the start window and setup.

Give a computer one edition only: both use the same program and data folders. To change from one to the other, make a backup,
uninstall the old one (the data stays) and install the other; then choose the shop's logo in Settings. An update never changes the
edition, and each edition has its own download address.

| File | Content |
|---|---|
| `Brands/<id>/Brand.props` | Build files: `BrandLogo`, `BrandIcon`, `BrandSplash` (paths), `BrandManifest` |
| `Brands/<id>/brand.json` | Application name, business name and address, logo description, installer AppId / file name / images, licensing |

The pack is chosen at build time: `dotnet build -p:ApexBrand=<id>` or `build\publish.ps1 -Brand <id>` (default
`apex-solepos`, set in `Directory.Build.props`). `brand.json` is embedded in the program and read by
`BrandInfo.Current`. For a new retailer: copy the folder, give it a new id, a **new installer AppId GUID**, its own logo,
icon and splash, and set `licensing.required` (normally `true`). A test checks that every pack is complete and that no
source file in `src` names a customer.

```json
"licensing": { "required": false, "reason": "Authorised perpetual deployment for …" }
```

`required: false` (with a reason, shown in Help and Support) is an authorised perpetual deployment: the program never
asks for a licence. No pack uses this now: D House of Super Steps has licensing on since 26 December 2026, because its setup
file can be downloaded by anyone. It is a build-time value, not a setting staff can change.

## Licences (brand packs with licensing on)

A new installation runs a 14-day evaluation from the day the shop was set up. The owner then opens **Help and
Support → Licence**, clicks *Copy activation request* and sends it (WhatsApp or e-mail) to Apex Integrated Services,
who return a `.apexlic` file to install with *Install licence file…*. Renewals and upgrades are new licence files
installed the same way. When a licence and its grace period end, the records become read-only (viewing, printing,
exporting and backups still work); installing a renewal makes them writable again at once. Nothing is ever deleted.

**Free or permanent licences** (the own shop, a friend): issue with `--type Perpetual`; such a file has no end date. It cannot be
taken back, because the program never asks online; give an annual licence when in doubt.

**A shop that already uses the program:** the 14 days count from the day the shop was set up, not from the update. If that is longer
ago, its records are read-only right after the update until a licence is installed. So install the update when somebody can send
the licence file at once, or outside business hours.

Moving to a new PC: restore a backup there (the installation ID is in the database, so the licence moves with it). A
fresh installation without the old data has a new installation ID and needs a replacement licence (`--replaces`).

### Issuing licences (Apex Integrated Services only)

The generator `tools/Apex.SolePOS.LicenseGenerator` is never shipped. Run it from a developer PC:

```powershell
dotnet run --project tools/Apex.SolePOS.LicenseGenerator -- request APEXREQ1-...
dotnet run --project tools/Apex.SolePOS.LicenseGenerator -- issue --key E:\ApexKeys\apex-2026-1.private.pem --request APEXREQ1-... --type Annual --scope SinglePc --months 12 --grace 30 --out shop-2027.apexlic
dotnet run --project tools/Apex.SolePOS.LicenseGenerator -- inspect shop-2027.apexlic
```

- Types: `Trial` (at most 90 days), `Annual`, `Perpetual`. Scopes: `SinglePc` (1 computer, 1 branch),
  `MultipleTerminals` (`--terminals N`, 1 branch), `MultiBranch` (`--terminals N --branches N`).
- Features: `network` (shop server counters, default for multi-counter licences), `multi-branch`, `fbr`.
- `--replaces <licence ID>` for a renewal or a replacement PC; `--activates yyyy-MM-dd` for a licence that starts later.
- Every issued licence is added to `issued-licences.csv` beside the key.
- `new-key --key-id <id> --out <folder>` makes a new key pair (refused inside a Git repository). Put the public key in
  `src/Apex.SolePOS.Application/Licensing/LicensePublicKeys.cs` under its key ID; keep old public keys while their
  licences are in use.

**Key custody.** The current key `apex-2026-1` was created in `E:\Projects\ApexSolePOS-signing-keys`, outside the
repository. Move the folder (private key and register) to offline storage (USB drive or a password-protected archive),
keep a second copy in a safe place, and never copy it to a shop PC. Without it no new licence can be issued; with it
anyone can.

## Brand assets

`build/New-BrandAssets.ps1` regenerates every derived image from the official logo (scaled only; the logo itself is
never changed):

| Output | Content |
|---|---|
| `Assets/Icons/app.ico`, `app-256.png` | Application icon: the logo's symbol without its wide margin, on a rounded tile in the logo's background colour, 16–256 px |
| `Assets/Branding/splash.png` | Start-up splash: the full logo on the logo's own background colour, with the shop's name under it |
| `installer/images/wizard-{100,150,200}.bmp` | Installer side image (full logo) for 100/150/200 % display scaling |
| `installer/images/wizard-small-{100,150,200}.bmp` | Installer corner image (symbol) |

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File build\New-BrandAssets.ps1
```

The shop supplied the logo with a transparent background (`d-house-of-super-steps-logo-original.webp`, kept unchanged). Its white
parts cannot be seen on white, so the program uses the same picture on black, with a margin and otherwise unchanged
(`d-house-of-super-steps-logo.jpg`, 1280 x 1280).

After changing the logo file: set `$symbolRect` in the script, run it, and set `Brand.LogoBackground` (with
`Brand.LogoText` and `Brand.LogoTextMuted`) in both theme files to suit the logo's own background.

The script must stay ASCII-only (Windows PowerShell 5 reads scripts in the ANSI code page). The installer uses the
images with `WizardImageStretch=no`, so they are never distorted.

## Upgrades

Install the new version over the old one. Database migrations run automatically at the next start.
**Make a backup before upgrading** (to a USB drive or another disk).

Before changing the database, the program also copies it to `Data\UpgradeBackups\before-upgrade-<UTC time>-utc.db`
and records the copy in the backup history; if that copy cannot be made, the database is not changed and the error
is logged. Upgrades cannot be undone by the program: to go back to the previous version, reinstall it and restore
this copy (see the restore procedure in the user guide). The copies are not removed automatically; delete old ones
once the new version has been in use for a while.

Upgrading from version 1.0.0 builds before the complete database architecture (Prompt 04) moves the business
profile into the new organization and main-branch tables, keeps every user's role and converts the opening balances
to exact paisa; no data is entered again.

## Signed program updates

Step by step, from a clean PC to the published setup file: [CLEAN_PC_RELEASE.md](CLEAN_PC_RELEASE.md).

The update key `apex-updates-2026-1` was made on 2026-12-25 and its **public** half is in `UpdatePublicKeys`
(`src\Apex.SolePOS.Application\Updates\UpdateManifest.cs`). The private half is kept by Apex Integrated Services outside any
repository, beside but separate from the licence key.

- **Back it up offline** (USB drive, password-protected archive). Without it no update can be signed for installed copies.
- Sign only real, tested releases with it: every installed copy believes what it signs. For trials make a throwaway key.
- To replace it: `apex-license new-key --key-id apex-updates-<year>-<n> --out <offline folder>`, add the new public key, and
  ship that version signed with the old key. Remove the old public key in a later version (at once if the key was stolen).
- The address is in the brand pack's `brand.json` (`updates`): `manifestUrl`, `packageUrl` with `{version}` and `{file}`, and
  `automatic` (download by itself until an administrator switches it off). Without it, updates are installed from a file.

### The public download repository (once)

Shops cannot read the private source repository. Make a second, **public** GitHub repository
`Fawad2024/Apex-SolePOS-Updates` with a README. It holds only setup files and the signed description: **never source
code, keys or shop data**. Whoever can write there cannot make shops install anything without the update key, but protect the
account with two-step sign-in. Until the first release is there, *Check for updates* says that nothing has been published yet.

For each release:

1. Raise `<Version>` (and `AssemblyVersion`, `FileVersion`, `InformationalVersion`) in `Directory.Build.props`. The installer
   takes its version from there.
2. Write the release notes, one change per line, in plain words.
3. ```powershell
   powershell -ExecutionPolicy Bypass -File build\publish.ps1 -UpdateKey <key>.private.pem -ReleaseNotes notes.txt -MinimumVersion 1.0.0
   ```
   This writes `<setup file>.apexupdate` and the same file as `latest.apexupdate` beside the installer (needs Inno Setup 6).
4. Check it with `apex-license inspect-update <file>` and try it on a test PC (*Install from a file*).
5. In the public repository make a release with the tag `v<version>` (for example `v1.0.1`) and attach the setup file. Setup file
   first: it is too large for the repository's own files, so it must be attached to the release.
6. Then upload `latest.apexupdate` to the main page of the repository (branch `main`), replacing the old one. From now on shops
   find the version within a day.

To take a version back, upload the `latest.apexupdate` of the version before: shops that have not installed it yet no longer see it.

What happens on the shop PC is described in SECURITY.md (*Program updates*); going back to an older version in RECOVERY.md.

## Network mode (optional: several billing counters)

Standalone is the default and needs none of this: one PC, its own SQLite file, no server, no internet. Use network
mode only when the shop has more than one billing counter that must share stock, customers and accounts.

**Never put the SQLite file on a shared or network drive for several PCs.** SQLite is for one computer; the server
refuses to start if it would serve other computers from a SQLite database.

### How it fits together

```
 Counter PC 1 ─┐  https (port 5443)   ┌────────────── Shop server (Windows) ───────────────┐
 Counter PC 2 ─┼────────────────────► │ Apex SolePOS Server (Windows service, the API)       │
 Office PC    ─┘                      │        │ login apex_api (not an administrator)       │
                                      │        ▼                                             │
                                      │ PostgreSQL: the one shop database; backups (pg_dump) │
                                      └──────────────────────────────────────────────────────┘
```

- Counters run the normal desktop program. They do not connect to PostgreSQL at all and hold no database password.
  Every action goes through the server's API, which signs users in, checks permissions with the same application
  services as a standalone PC, and keeps one stock, one set of books and one audit log.
- A counter is a registered computer: it gets a key from the server when the owner (or a manager with Settings
  permission) first registers it. Requests from a computer without its key are not treated as that counter.

### 1. Server computer

1. Install PostgreSQL 18, 17 or 16 on the server (tested with 18). Keep the `postgres` administrator password with the owner; it is
   never written into the program's settings and never given to a counter.
2. Create the shop's database and its own login, once, as the administrator:
   ```powershell
   psql -U postgres -v api_password="'<a long password>'" -f build\server\create-database.sql
   ```
   `apex_api` is not a superuser, cannot create databases or roles, owns only the shop's database and may make at
   most 40 connections.
3. Run the setup file on the server and choose **Shop server** (it puts the files and `create-database.sql` in
   `C:\Program Files\Apex\SolePOS\Server`).
4. Choose **Set up the shop server** in the Start menu, or with your own settings:
   ```powershell
   powershell -ExecutionPolicy Bypass -File "C:\Program Files\Apex\SolePOS\Server\Install-ApexServer.ps1" -ServerName shop-server
   ```
   The script copies the program, creates an https certificate for the name (or uses `-CertificateThumbprint` of one
   you have), asks for the `apex_api` password and writes it only to `appsettings.Production.json` (readable by
   Administrators, SYSTEM and the service), finds `pg_dump`, creates the service *Apex SolePOS Server* (virtual
   account `NT SERVICE\ApexSolePOSServer`, automatic start, restarts after a failure), opens TCP 5443 on private and
   domain networks only, and **prints the certificate's SHA-256 fingerprint**: write it down.
   Run again after an upgrade of the files, it makes a `pg_dump` backup, keeps the previous program and settings, and starts
   the new version. It was run on a real PC
   for the first time on 2026-12-30 (first installation, PostgreSQL 18).
   While it asks for the password, do not close the window: the service exists already, but its settings are not complete.
5. Check: `https://shop-server:5443/health` shows `"status":"Healthy"` and the database.

### 2. Moving an existing standalone shop to the server (optional)

On the server, with the service stopped (`Stop-Service ApexSolePOSServer`) and the shop PC's program closed:

```powershell
& "C:\Program Files\Apex\SolePOS Server\Apex.SolePOS.Api.exe" migrate-sqlite --source "D:\apexsolepos.db"
```

- The original file (copied from `C:\ProgramData\Apex\SolePOS\Data` of the shop PC) is only read: it is copied once
  through SQLite's backup API and its SHA-256 is compared before and after. A database that was not closed properly
  (an unfinished `-wal` file) is refused: open and close the program on that PC once.
- The server's database must be empty (a fresh install). Every row is copied unchanged: numbers, times, users, audit
  history; the protection of posted records is switched off only for the copy and put back exactly afterwards.
- The copy is then checked against the original: rows in every table, product count and article numbers, stock on
  hand and its value per size and location, every sale, customer balances, supplier balances and every account's
  balance. The result is printed and saved in `<DataRoot>\Migration\migration-report-<time>.txt`, and recorded in
  the audit log ("Data moved to the network server") only when every check passed. The command ends with exit code
  0 when everything agrees and 1 otherwise. If a check fails, do not use the server: drop and re-create the database
  (step 1.2) and try again, or keep working standalone.

### 3. Each counter

1. Install the desktop program as usual (`Apex-SolePOS-Setup.exe`, *Counter of a shop server*).
2. On the first screen (or the sign-in window → *Server connection*), choose **Counter of the shop server** (*Connect to the shop server…*), enter
   `shop-server:5443` and press *Test connection*. With the self-signed certificate, compare the fingerprint shown
   with the one the install script printed, tick *The fingerprint is the same as on the server*, and press *Save and
   restart*.
3. The first counter of a new server walks through setup (shop details, owner account); the owner's first sign-in
   registers it as Counter 1. Other computers are registered on **Counters and Computers** (Advanced menu):
   *Use this computer for the counter*. There you also add and rename counters, move a computer to another counter,
   and switch a computer off (its key stops working at once and its sessions end).
4. The connection settings are in `network.json` in the data folder (`C:\ProgramData\Apex\SolePOS`); the counter's key is kept encrypted
   for the computer (DPAPI). Choosing *Standalone PC* again uses the PC's own SQLite database.

### Central backup, restore and health

- The server makes the automatic backups (`Server:AutomaticBackups`, schedule and folder from the Backup and Restore
  page) with `pg_dump` into `<DataRoot>\Backups`; *Back up now* on any counter runs it on the server. Copy those files
  off the server too (USB drive or another computer).
- Restoring is done on the server with PostgreSQL's `pg_restore` into an empty database, with the service stopped;
  counters cannot restore (see [RECOVERY.md](RECOVERY.md)).
- `GET /health` (no sign-in) reports status, database, version, server time and start time; the counters check it
  every 30 seconds and show *Shop server connected* or *Shop server not reachable* in the status bar.

### When the server cannot be reached

The counter never switches to a second, separate database. It tells the user plainly; nothing is posted. A bill that
was being completed stays on the screen and is kept on the counter (`Data\Drafts\till-draft.json`) with its
idempotency key, so *Complete* can be pressed again when the server is back (or the bill is offered again after a
restart) and it is posted once at most, even if the first attempt reached the server.

## Multi-branch (future, not implemented)

The current deployment is one shop. Several branches working offline would need, and are prepared for, the
following; none of it is implemented or switched on today, and an incomplete synchronisation is deliberately not
shipped:

- branch-local stock ownership (each branch posts only its own warehouses' stock; transfers between branches are
  documents sent and received);
- globally unique transaction IDs (already: every key is a time-ordered GUID v7 made on the computer that creates it);
- a durable outbox and inbox per branch (append-only, at-least-once delivery, idempotent receipt);
- tested conflict resolution for master data (products, prices, customers).
