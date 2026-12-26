# Production readiness

Audit of version 1.0.0 on 2026-12-25 (Prompt 29). It says what was tested, how, and what was not.

## Verdict

**Not ready to be delivered yet.** No open fault is known in the program itself, but one release-blocking point is open, and
three checks can only be made outside the development PC.

| | Open point | Who |
|---|---|---|
| 🔴 | **The development PC is probably infected** (section *Release-blocking defects*). The setup file must be built again on a clean computer before anyone receives it | Developer |
| 🟠 | The setup file was never run on a clean Windows 10 or 11, nor by a normal Windows user | Developer, then shop |
| 🟠 | The shop's own printer, scanner, drawer and label printer were never connected | Shop, with [the checklist](CUSTOMER_ACCEPTANCE_CHECKLIST.md) |
| 🟠 | The accountant has not confirmed the accounting assumptions; a lawyer has not read the licence agreement | Owner |

The program may be used for the first real sale when the red point is solved and the checklist is signed.

## How features are classified

| Mark | Meaning |
|---|---|
| ✅ | **Implemented and tested.** |
| 🔌 | **Implemented but requires physical testing.** |
| 🌐 | **Optional external integration.** |
| ⚠️ | **Known limitation.** |
| 🔴 | **Release-blocking defect.** |

"Tested" means automated tests on a real database file, plus pictures of the screens. Since then every button of every screen is pressed by a test
with mock data too (`DesktopTests`, feature list in `TESTING.md`). It never means "tried in the shop".

## Features

| Area | Class | Proof, or what is missing |
|---|---|---|
| Official logo with its proportions, forest green and rose gold, shop name, address, developer, WhatsApp 0371 2218055 | ✅ | `BrandLogoTests`, `ThemeColorTests`, brand pack; pictures of all pages |
| Article numbers: digits, letters, zeros in front, no duplicates, several sizes and colours, no barcode needed, search, photos | ✅ | `ProductCatalogTests`, `DatabaseIntegrityTests` |
| Excel import and export, PDF | ✅ | `StockAndImportTests`, `ReportCenterTests`, `AcceptanceTests` |
| Stock: opening, adjustments, transfers, counts, damaged goods | ✅ | `InventoryManagementTests` |
| Purchases, supplier accounts and payments | ✅ | `PurchasingTests` |
| Till: sale, discount, several ways to pay, credit, hold | ✅ | `SalesTests`; a whole sale with the keyboard only |
| Returns, partial refund, exchange | ✅ | `ReturnsTests` |
| Shifts, cash, expenses | ✅ | `CashShiftTests`, `ExpenseTests` |
| Accounts, profit, balance sheet, closing | ✅ | `AccountingTests`, `AcceptanceTests`. The accountant's confirmation is open |
| Customers, loyalty, gift cards, offers, employees, commission | ✅ | `CustomerTests`, `PromotionTests`, `EmployeeTests` |
| Reports (81) and dashboard | ✅ | `ReportCenterTests`, `DashboardTests` |
| Users, roles, manager approval, sign-in, audit history | ✅ | `AccessControlTests`, `UserManagementTests`, `SecurityAuditTests` |
| Backup, restore, upgrade of older data | ✅ | `BackupRecoveryTests`, `DatabaseTests`, `UpdateTests` |
| Light and dark theme, keyboard, small and large screens | ✅ | Section *Screens* |
| Receipts and invoices on paper | 🔌 | Checked as pictures and PDF only |
| Barcode scanner, cash drawer, label printer, customer display, touchscreen | 🔌 | [HARDWARE_COMPATIBILITY.md](HARDWARE_COMPATIBILITY.md) |
| Setup file on a clean Windows; normal Windows user; SmartScreen | 🔌 | Only a test copy on the development PC (`Test-Installer.ps1`) |
| Several counters with a shop server | 🔌 | Permissions and data checked in tests; server scripts never run, real PostgreSQL tests skipped |
| Daily backup by a Windows task | 🔌 | The command is tested; creating the task was not |
| Computer with 4 GB of memory | 🔌 | Not available here |
| WhatsApp | 🌐 | Opens a prepared message; a person sends it |
| E-mail | 🌐 | Tested with a stand-in for the mail server |
| Card, Easypaisa, JazzCash, Raast | 🌐 | Recorded by hand; no provider is connected |
| FBR | 🌐 | Not live: needs a connection made from FBR's documents. Stays off |
| Updates over the internet | 🌐 | Download by itself and *Update now* tested with a stand-in website and a throwaway key. The public repository with the first release does not exist yet |
| Licensing | ✅ | On: 14 days, then a licence file is needed, also for D House of Super Steps. `LicensingTests`. No licence was issued with the real key |
| Urdu | ⚠️ | Menus, till totals and receipts only |
| Code signature of the setup file | ⚠️ | No certificate: **the files are unsigned** |
| Several branches | ⚠️ | Prepared in the database, not usable |
| Everything else with a limit | ⚠️ | [KNOWN_LIMITATIONS.md](KNOWN_LIMITATIONS.md) |

## Release-blocking defects

### 1. The development PC is probably infected — open

On 2026-12-25 a hidden program was found using about 15 of the 20 processors and holding a connection to an unknown address on
the internet. It has run since 2026-12-19. Windows Defender reported harmful files on 2026-12-22 and 2026-12-24. It has the marks of a
program that mines digital money. It is not part of this project, and the owner of the PC decided to handle it personally.

Why it blocks the release: the setup file is built on this PC, and the private keys for licences and updates are stored on it.
There is **no sign** that either was touched, but this PC cannot prove it.

Before delivery:

1. Clean the PC, best by installing Windows again, or use another one.
2. Get the source from Git, read the last changes, and build there with `build/publish.ps1`.
3. Make new licence and update keys on the clean computer and put the new public keys into the program. A copy that
   somebody already has must then be installed once by hand, because it only trusts the old update key.
4. Change the passwords used on the old PC.

### Faults found and corrected in this audit

| Fault | What it meant |
|---|---|
| Lists with very many sizes stopped with "too many SQL variables" | Some reports failed in a large shop |
| "Complete sale" below the edge of a 1366 × 768 screen at 125 % | A sale could only be finished with the keyboard |
| Buttons of three till panels out of reach on short screens; sizes hidden by a long article name | Customer, payment and approval could not be confirmed with the mouse |
| Window could not be made as small as a laptop screen at 125 % | Lower edge out of sight |
| Prices and total hard to read in the dark theme | Contrast too low |
| Backup checked with a very small memory, twice | Half an hour in a very large shop |
| Dead stock, reorder, reconciliation and dashboard read every sale since the first day | One to two minutes in a very large shop |
| A backup or restore cut off by a power failure left a complete, unprotected copy of the data in the Temp folder | Private data on the disk without anybody knowing; now removed by the next backup or restore |
| Copy made before an upgrade read into memory as a whole | An upgrade would fail above 2 GB of data |
| Settings page reported an error in the log when no printer was chosen; export file named by the wrong day at night | Small |

## Results

### Accounting example

Worked out by hand and compared by `AcceptanceTests`; every figure is equal.

| After | Sales | Cost | Gross profit | Operating profit | Pairs | Stock value |
|---|---:|---:|---:|---:|---:|---:|
| Buying 100 at 2,000 | 0 | 0 | 0 | 0 | 100 | 200,000 |
| Selling 10 at 3,500 | 35,000 | 20,000 | 15,000 | 15,000 | 90 | 180,000 |
| Expense of 3,000 | 35,000 | 20,000 | 15,000 | 12,000 | 90 | 180,000 |
| One returned, 3,500 back | 31,500 | 18,000 | 13,500 | 10,500 | 91 | 182,000 |

After each part every journal entry and the trial balance balance, and stock and cash agree with the accounts. The 30 daily
operations of the acceptance list run one after the other in a second test, without any device.

### Users

A cashier gets no cost and no profit from the services themselves, not only from the screens, and cannot create users. A
discount above the limit is refused until a manager signs. A switched-off user cannot sign in; the last owner cannot be
switched off. In network mode every request is checked again on the server (`ApiAuthorizationTests`, `NetworkModeTests`).

### Safety of the data

| Test | Result |
|---|---|
| The same sale, payment or refund sent twice or four times at once | Posted once |
| Selling more than there is; two counters selling the last pair | Refused; stock never below zero |
| Changing or deleting posted records, also directly in the database | Refused by the database |
| **Program killed six times in the middle of sales** | Every confirmed sale stored, no half sale, stock, cash and accounts agree |
| Damaged backup | Recognised and refused; the shop's data stays |
| Restore and upgrade that fail half-way | The earlier data is put back |

### Screens

All 27 pages and every till panel at 1366 × 768, 1280 × 720, 1920 × 1080 and 1093 × 614 (a 1366 laptop at 125 %), light and dark:
no control out of reach, every button reachable with the keyboard, no display errors. A sale was made with key presses only.
The pages were drawn outside the visible desktop, not on real monitors.

### Speed

Measured on 2026-12-25 on the development PC, **not** on a shop computer: a VMware virtual machine with two Intel Xeon Silver
4114 processors at 2.20 GHz (20 cores), 50 GB of memory with about 3 GB free, a virtual SSD, Windows 11 Pro 22621. A foreign program
used about 15 of the 20 cores all the time, so an idle computer should be quicker. A computer with 4 GB was not available. The shop: 10,000
articles, 100,000 sizes and colours, 400,092 sales with 1,000,274 lines; the database has 3.7 GB.

| | Before the audit | Now |
|---|---:|---:|
| Article by its number | 24 ms | 25 ms |
| Saving a sale of 3 articles, everything posted | 71 ms | 82 ms |
| Dashboard: the figures | 13.5 s | 4.0 s |
| Dashboard: charts of a year | 64.5 s | 29.4 s |
| Dead stock | 70.2 s | 11.3 s |
| Accounts: check of the books | 2 min | 12.2 s |
| Backup, checked and compressed | 27 min | 9 min |

**The published program itself**, with a small shop: 7 to 12 seconds from the double click to the sign-in window (three starts), using
about 175 MB of memory there. The first start after an update took longer than the 14 seconds this test watched.

All figures are in [TESTING.md](TESTING.md).

## Deliverables

| | Where |
|---|---|
| Program and setup file, checksums, release notes, manuals as PDF | `release/` (made by `build/publish.ps1`; not in Git) |
| Source, migrations, tests | `src/`, `tools/`, `tests/` |
| User manual | [USER_GUIDE.md](USER_GUIDE.md), `UserManual.pdf` |
| Administrator manual | [manuals/ADMINISTRATOR.md](manuals/ADMINISTRATOR.md), `AdministratorManual.pdf` |
| Backup and recovery guide | [RECOVERY.md](RECOVERY.md), `BackupRecoveryGuide.pdf` |
| Hardware compatibility guide | [HARDWARE_COMPATIBILITY.md](HARDWARE_COMPATIBILITY.md) |
| Known limitations | [KNOWN_LIMITATIONS.md](KNOWN_LIMITATIONS.md) |
| Customer acceptance checklist | [CUSTOMER_ACCEPTANCE_CHECKLIST.md](CUSTOMER_ACCEPTANCE_CHECKLIST.md) |
| Test results | [TESTING.md](TESTING.md) |
