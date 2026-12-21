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

1. `dotnet publish` → `artifacts\publish\desktop` (Release, win-x64, self-contained, ReadyToRun).
2. If Inno Setup 6 is installed, compiles `installer\ApexSolePOS.iss` →
   `artifacts\installer\DHouseSuperSteps-POS-Setup-1.0.0.exe`.

Use `-SkipInstaller` to publish only. Code-sign the executable and installer before distribution
(`signtool sign /fd SHA256 /tr <timestamp-url> /td SHA256 …`) to avoid SmartScreen warnings.

## What the installer does

- Installs to `C:\Program Files\Apex SolePOS`.
- Creates `C:\ProgramData\ApexSolePOS\{Data,Logs,Backups}` with *Users: modify* permission.
- Adds Start-menu and optional desktop shortcuts.
- Keeps an existing `appsettings.json` on upgrade.
- Uninstall removes the program but **never deletes data, logs or backups**.

## Data locations

| Item | Default path |
|---|---|
| Database | `C:\ProgramData\ApexSolePOS\Data\apexsolepos.db` (+ `-wal`, `-shm` while running) |
| Logs | `C:\ProgramData\ApexSolePOS\Logs\desktop-YYYYMMDD.log` (30 days kept) |
| Backups | `C:\ProgramData\ApexSolePOS\Backups` (or the folder chosen in setup or on the Backup and Restore page) |
| Remembered username | `%LOCALAPPDATA%\ApexSolePOS\sign-in.json` per Windows user (username only; delete it to forget) |

## Configuration (`appsettings.json` next to `ApexSolePOS.exe`)

```json
{
  "Branding": {
    "ApplicationName": "D House of Super Steps POS",
    "DefaultBusinessName": "D House of Super Steps",
    "DefaultBusinessAddress": "BA Mall, Airport Road, Quetta"
  },
  "Storage": { "DataRoot": "" },
  "Regional": { "TimeZone": "Asia/Karachi" },
  "Logging": { "MinimumLevel": "Information" }
}
```

- `Storage:DataRoot` empty = `%ProgramData%\ApexSolePOS`. Environment variables are expanded (e.g. `%PUBLIC%\POSData`).
- Branding values are defaults for first-run setup; afterwards the business name/address are edited in the app.
- Official logo: `Assets/Branding/d-house-of-super-steps-logo.jpg`, embedded in the executable (and in
  `Apex.SolePOS.Reporting` for printed output).

## Brand assets

`build/New-BrandAssets.ps1` regenerates every derived image from the official logo (scaled only; the logo itself is
never changed):

| Output | Content |
|---|---|
| `Assets/Icons/app.ico`, `app-256.png` | Application icon: the central monogram (crop of the logo, no lettering) on a rounded cream tile, 16–256 px |
| `Assets/Branding/splash.png` | Start-up splash: the full logo on the logo's own cream colour |
| `installer/images/wizard-{100,150,200}.bmp` | Installer side image (full logo) for 100/150/200 % display scaling |
| `installer/images/wizard-small-{100,150,200}.bmp` | Installer corner image (monogram) |

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File build\New-BrandAssets.ps1
```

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

## Local network mode (planned)

- One PC (or small server) runs `Apex.SolePOS.Api` as a Windows service with PostgreSQL.
- Other PCs run the desktop app configured with the server address.
- Requires: token authentication, HTTPS certificate, firewall rule for the API port, PostgreSQL backups.
- Today the API project is a foundation only (localhost `/health` and `/api/version`) and must not be exposed.

## Multi-branch (future)

Each branch keeps working offline; append-only ledgers with GUID v7 keys are synchronised to head office when a
connection is available. Design to be finalised in its own phase.
