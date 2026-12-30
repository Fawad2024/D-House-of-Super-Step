# Testing

## How to run

```powershell
dotnet test --solution ApexSolePOS.sln                                            # everything
dotnet test --project tests/Apex.SolePOS.UnitTests/Apex.SolePOS.UnitTests.csproj
dotnet test --project tests/Apex.SolePOS.IntegrationTests/Apex.SolePOS.IntegrationTests.csproj
dotnet test --project tests/Apex.SolePOS.DesktopTests/Apex.SolePOS.DesktopTests.csproj   # screens
```

### On a real PostgreSQL server

The shop server uses PostgreSQL, which refuses some things SQLite accepts. Run these before every release of the server, with a separate
test server (never a shop's), whose login may create databases; `pg_dump` must be on the `PATH`:

```powershell
$env:APEX_TEST_POSTGRES = "Host=127.0.0.1;Port=55432;Username=tester;Database=postgres"
dotnet test --project tests/Apex.SolePOS.IntegrationTests/Apex.SolePOS.IntegrationTests.csproj   # also network mode, schema and data move
$env:APEX_TEST_POSTGRES_ALL = "1"   # then again: every test with TestHost runs on PostgreSQL
```

With the second setting leave out `DatabaseTests`, `DatabaseIntegrityTests`, `BackupRecoveryTests`, `UpdateTests` and `SchemaReferenceTests`:
they test SQLite's own files, commands and restore. Single tests of that kind are skipped.

The tests use **xUnit v3** on **Microsoft.Testing.Platform**; `global.json` opts `dotnet test` into that runner
(required by the .NET 10 SDK). Visual Studio Test Explorer works through `xunit.runner.visualstudio`.

## Test projects

| Project | What it covers | How |
|---|---|---|
| `Apex.SolePOS.UnitTests` | Menu catalogue (both menus in the specified order, permissions, every module available), official logo (embedded bytes equal the supplied file, size, aspect-preserving fit), colour themes (exact brand colours, same keys in both themes, WCAG AA contrast of every text/background pair and 3:1 for borders and focus), plain-language audit action names, user preferences, password hashing (salts, tampering, malformed input, rehash), money rounding and allocation, user lockout rules, username rules, role/permission defaults, business-profile validation (phone, e-mail, invoice prefix, tax status rules), opening-setup entities (warehouse, bank account masking, opening balances), PIN policy (length, digits, easy PINs, which roles may use one), recovery-key generation and normalisation, backup planning (when a daily backup is due, settings checks, which file names retention may remove), remembered-username store (damaged file ignored), App.xaml resources that would stop start-up, Karachi time conversion and day ranges, authorization (`Demand`), password policy | Pure in-memory tests. Since Prompt 04 also: article-number display and normalization (leading zeros, dash variants, invalid characters), SKU building, EAN/UPC check digits, variant keys, posting and reversal rules of documents and journal entries, weighted average cost, document numbering, exact minor-unit money conversion (round trip, refusal of extra decimals and overflow) |
| `Apex.SolePOS.IntegrationTests` | Migrations and model/migration drift, role seeding and idempotency, WAL and foreign keys, first-run setup (every wizard step saved in one transaction, rollback on any invalid detail or database failure, cannot run twice, network modes refused), opening balances append-only (EF and triggers) and unique, warehouse and profile CHECK constraints, upgrade of a previous-version database, PIN sign-in (off by default, administrators refused, current password required, shared lockout, removed by password reset), owner recovery (single-use key, lower case and spaces accepted, wrong keys lock, waits while locked, staff and unknown users get the same message, deactivated owners refused, key replacement), device and backup settings and the shop logo (permissions, audit), automatic backups (due time, once per day, run after the PC was off, retention touches only backup files, failure audited and retried, schedule off), sign-in (case-insensitive, lockout and expiry, deactivated users, rehash, previous sign-in), change/reset password, user management rules (unique usernames at service *and* database level, self-protection, last-administrator protection), **permission enforcement by calling services directly as Cashier/Manager**, audit-log immutability (EF and raw SQL against triggers), single business-profile constraint, branch name, user preferences (saved per user, cashier refused the advanced menu, fallback when the permission is removed, database CHECK constraints), one-time grant of new default permissions, status bar data, backups (readable copy, names in Pakistan time, no overwrite), dashboard status | `TestHost` wires the real services to a fresh SQLite **file** per test with real migrations, triggers and constraints (each test starts from a copy of a database migrated once per run, then runs the initializer); a `ManualTimeProvider` controls time |
| ↳ database architecture (Prompt 04) | `DatabaseIntegrityTests`: every declared trigger exists; SQLite settings (foreign keys, synchronous FULL, busy timeout, WAL); money stored as integers and summed exactly in SQL; CHECK and foreign-key enforcement for direct SQL; article numbers unique after normalization with leading zeros kept and an indexed search; unique variants, SKUs and barcodes, optional barcodes; supplier references apart from shop article numbers; posted documents and their lines locked (EF and direct SQL), drafts editable; append-only ledgers; unbalanced journal refused, reversal nets to zero; concurrent edits and duplicate invoice numbers detected; idempotency keys; soft deletion; stock per warehouse and branch. `DatabaseTests`: upgrade of a previous-version shop database (profile → organization and branch, roles, branches, exact amount conversion, triggers restored, pre-upgrade copy). `PostgreSqlSchemaTests`: PostgreSQL migrations match the model and create every trigger with exact numeric types (no server needed); a real-server test runs only when `APEX_TEST_POSTGRES` is set. `SchemaReferenceTests`: `docs/DATABASE_SCHEMA.md` equals the model | |
| `Apex.SolePOS.DesktopTests` | Every screen of the program with an invented shop (3 articles, 2 customers, a supplier, a salesperson, a manager, a cashier, an open shift and 3 sales): each button is pressed with right and wrong entries, and the message, the figures and the stock afterwards are checked. `CompletenessTests` fails when a button has no test; `ScreenTests` draws every page and tab in the real main window in both themes, for the owner and the cashier, and fails on a field with a wrong name | The program's real services, view models and a real SQLite file in a temporary folder that is deleted afterwards (`Shop.cs`). Windows' own dialogs, printing, e-mail, browser, clipboard, task scheduler, FBR and the update website are replaced by stand-ins (`WindowsShell`, `Outside.cs`): nothing is printed, sent or opened |

Integration tests use a reduced PBKDF2 work factor (10,000) for speed; one unit test asserts the production default
(600,000).

## Results — 2026-12-25 (every feature with mock data)

| Check | Result |
|---|---|
| Build | 0 warnings, 0 errors |
| All tests | **1131 passed**, 0 failed, **2 skipped** (both need a real PostgreSQL server) — 1133 in all (615 unit, 388 integration, 130 screens) |
| Mock data | Only in the tests' temporary folders. The program itself still starts empty |

Faults the new tests found, all corrected:

| Fault | Now |
|---|---|
| Dates typed as the screens suggest ("13 Dec 2026") were refused on the purchase and supplier pages | Understood, like 13-Dec-2026, 13/12/2026 and 2026-12-13 |
| A test button for a printer or cash drawer that is not there said "Something went wrong" (first setup and Settings) | Names the missing printer and says to choose again |
| The Tax page never showed its confirmations ("Tax group saved.") | They stay until the next action |
| The status bar stayed usable behind the locked screen | Switched off with the rest of the window |

### Which test covers which feature

The screen tests are in `tests/Apex.SolePOS.DesktopTests`, one file for each screen; the rules behind them are in the other two projects.

| Feature | Screen tests (`…ViewModelTests`) | Rules and data |
|---|---|---|
| First setup, connection to a shop server | `Setup`, `Connection` | `SetupTests`, `NetworkModeTests` |
| Sign-in, PIN, lock, password, menu, theme, simple and advanced view | `Login`, `Main`, `ChangePassword`, `StatusBar`, `SharedParts` | `AccessControlTests`, `UserManagementTests` |
| New Sale: article, size, discount, hold, split payment, credit, offers, coupons, points | `PointOfSale`, `ShareReceipt` | `SalesTests`, `PromotionTests` |
| Past sales, returns, exchanges | `SalesHistory`, `Returns` | `ReturnsTests` |
| Counters, shifts, cash | `Counters`, `Cash` | `CashShiftTests` |
| Articles, categories, Excel import, photos | `Products`, `ProductForm`, `ProductDetails`, `Categories` | `ProductCatalogTests`, `StockAndImportTests` |
| Stock, adjustments, transfers, counts | `Stock`, `StockAdjustments`, `StockTransfers`, `StockCounts` | `InventoryManagementTests` |
| Suppliers, purchases, orders, goods sent back | `Suppliers`, `Purchases` | `PurchasingTests` |
| Labels | `Labels` | `LabelTests` |
| Customers, loyalty, gift cards | `Customers`, `Loyalty`, `CustomerReports`, `GiftCards` | `CustomerTests` |
| Expenses, budget, owner's money | `Expenses`, `ExpenseSetup`, `ExpenseBudget`, `OwnerMoney`, `ExpenseReports` | `ExpenseTests` |
| Accounts, vouchers, banks, closing, statements | `Accounts`, `Vouchers`, `Banks`, `ChartOfAccounts`, `CustomerAccounts`, `Closing`, `FinancialReports` | `AccountingTests`, `AcceptanceTests` |
| Employees, attendance, targets, commission, pay | `Staff`, `Attendance`, `SalesTargets`, `CommissionRules`, `Pay`, `EmployeeReports` | `EmployeeTests` |
| Offers, coupons, collections | `Offers`, `Collections`, `PromotionReports` | `PromotionTests` |
| Dashboard and reports | `Dashboard`, `Reports` | `DashboardTests`, `ReportCenterTests` |
| Tax and FBR (with an invented FBR) | `Tax` | `TaxTests` |
| Settings, devices, e-mail | `Settings`, `EmailSettings` | `SystemSettingsTests` |
| Backup and restore | `Backup` | `BackupRecoveryTests` |
| Users, roles, audit log | `Users`, `Roles`, `AuditLog` | `SecurityAuditTests` |
| Help, licence, support, updates | `Help`, `Support`, `Updates` | `LicensingTests`, `UpdateTests` |

Not covered by any automated test: paper from a real printer, a real cash drawer, scanner and second screen, a real mail server, FBR, a clean Windows and a
4 GB computer.

## Results — 2026-12-25 (Prompt 29, production-readiness audit)

| Check | Result |
|---|---|
| Build | 0 warnings, 0 errors |
| All tests | **1001 passed**, 0 failed, **2 skipped** (both need a real PostgreSQL server) — 1003 in all (615 unit, 388 integration), run in five parallel processes |
| New integration tests | `AcceptanceTests`: the owner's accounting example to the rupee, the 30 daily operations without any device, payments and refunds sent several times at once, a sale cut off before its last step. `LargeShopTests`: account balances, cost and profit asked in the quick way equal the plain way (drafts, later days, other branches, other stock movements); index statistics; damaged copy refused. `BackupRecoveryTests`: a copy left behind by a backup that was cut off is deleted by the next one. `DatabaseIntegrityTests`: lists longer than SQLite's limit |
| New unit test | `ThemeColorTests`: no text in the background green |
| Program killed during sales | 6 times; every confirmed sale stored, no half sale, database sound, `verify` found stock, cash and accounts equal |
| Pages | 27 pages and all till panels at four sizes, light and dark, off-screen; a sale with key presses only |
| Setup file | `Test-Installer.ps1`: 32 of 32 checks passed with the isolated test copy. Afterwards only the PDF manuals changed and the setup file was made again; its checksum was verified |
| Not tried | Clean Windows, real devices, 4 GB computer, real shop server, real PostgreSQL (the 2 skipped tests) |

### Speed in a very large shop

`tools/Apex.SolePOS.Benchmark` makes a shop with invented data in a folder of its own and measures the program's own services
(without the screens). It never touches the shop's real data.

```powershell
dotnet build tools/Apex.SolePOS.Benchmark -c Release -o .build-cache/bm
$env:APEX_BENCHMARK_PASSWORD = '<a password for the invented shop>'
.build-cache/bm/apex-benchmark.exe create  <folder>             # 10,000 articles, 100,000 sizes, 1,000,000 sale lines
.build-cache/bm/apex-benchmark.exe measure <folder> [part of a name]
.build-cache/bm/apex-benchmark.exe sell    <folder>             # sells until it is stopped: kill it, then
.build-cache/bm/apex-benchmark.exe verify  <folder>             # check that every sale is complete
```

`APEX_BENCHMARK_SQL=700` also prints every query that takes 700 ms or longer.

Measured on 2026-12-25 on the development PC, **not** on a shop computer: a VMware virtual machine with two Intel Xeon Silver
4114 processors at 2.20 GHz (20 cores), 50 GB of memory with about 3 GB free, a virtual SSD, Windows 11 Pro 22621. A foreign program
used about 15 of the 20 cores all the time, so an idle computer should be quicker. A computer with 4 GB was not available. The shop: 10,000
articles, 100,000 sizes and colours, 400,092 sales with 1,000,274 lines; the database has 3.7 GB.

| Middle value of the repetitions | Before the audit | Now |
|---|---:|---:|
| Article by its number | 24 ms | 25 ms |
| Number with letters | 22 ms | 25 ms |
| Part of a name | 626 ms | 619 ms |
| Products page | 88 ms | 41 ms |
| Saving a sale of 3 articles, everything posted | 71 ms | 82 ms |
| Sales history of today | 12 ms | 28 ms |
| Dashboard: the figures | 13.5 s | 4.0 s |
| Dashboard: alerts | 4.9 s | 2.4 s |
| Dashboard: charts of today | 5.2 s | 4.9 s |
| Dashboard: charts of 30 days | 10.3 s | 6.9 s |
| Dashboard: charts of a year | 64.5 s | 29.4 s |
| Daily sales, a month | 375 ms | 344 ms |
| Article-wise sales, a month | 3.3 s | 1.9 s |
| Profit and loss, a month | 904 ms | 682 ms |
| Profit and loss, a year | 21.5 s | 9.3 s |
| Trial balance | 9.5 s | 5.4 s |
| Balance sheet | 9.7 s | 6.8 s |
| Cash flow statement | 19.2 s | 16.1 s |
| Available stock, 100,000 sizes | 5.2 s | 4.9 s |
| Stock valuation | 14.3 s | 4.8 s |
| Dead stock | 70.2 s | 11.3 s |
| Sizes that ran out | 42.0 s | 8.4 s |
| Reorder report | 49.5 s | 8.6 s |
| Stock reconciliation | 2 min | 9.5 s |
| Accounts: check of the books | 2 min | 12.2 s |
| Backup, checked and compressed | 27 min | 9 min |

The backup file has 764 MB. Largest memory of the whole run: 597 MB (without the screens).
**The published program itself**, with a small shop: 7 to 12 seconds from the double click to the sign-in window (three starts), using
about 175 MB of memory there. The first start after an update took longer than the 14 seconds this test watched.

## Results — 2026-12-25 (Prompt 28, Windows installer)

| Check | Result |
|---|---|
| Build | 0 warnings, 0 errors |
| All tests | **990 passed**, 0 failed, **2 skipped** (need a PostgreSQL server) |
| New tests | `InstallerTests` (installer and program agree; nothing deletes data; backup first), `AppPathsTests`, `InstallationCheckTests` |
| `build/Test-Installer.ps1` | All 32 checks passed: new installation, upgrade with data, refusals (older version, open program, newer data), uninstall, installing again, server files, earlier data folder; nothing left in Windows |
| Data after upgrading a shop from Prompt 11 (20 → 37 steps) | All 799 rows of 103 tables kept; only three account names and the list of default permissions were changed by the program; integrity and foreign keys fine |
| Manuals, wizard pages | Looked at as pictures (100 % scaling) |

**Not verified:** a clean Windows 10 or 11; the real setup file with administrator rights (`Program Files`, folder permissions
for a standard user, Windows permission question, SmartScreen, 150 % scaling); the shop server scripts and service; a signed
build. This PC has no Windows Sandbox and no code-signing certificate. The checklist is in DEPLOYMENT.md (*Testing the installer*).

## Results — 2026-12-25 (new shop logo)

Full build and all tests after the change (same totals as below). Off-screen pictures checked: dashboard and menu, sign-in,
setup, About (light and dark), receipts 58/80 mm, A4 and A5, labels, icon, splash and installer images. Not printed on a real
printer.

## Results — 2026-12-24 (Prompt 27, help, support and updates)

| Check | Result |
|---|---|
| Build | 0 warnings, 0 errors |
| All tests | **972 passed**, 0 failed, **2 skipped** (`PostgreSql_server_enforces_the_same_rules` and `A_shop_moves_to_a_real_postgresql_server`: no `APEX_TEST_POSTGRES` server configured) — 974 in all (601 unit, 373 integration). The integration classes were run in parallel processes |
| New unit tests | `HelpTests`: every promised topic, search (also Roman Urdu), every button named in the help exists, official WhatsApp link and message. `SupportPackageTests`: private details removed, package holds only the report and the value-free log. `UpdateTests`: changed, foreign and badly formed updates refused, separate keys, https only, size limit, setup started in one place only, no remote contract |
| New integration tests | `UpdateTests` (11): whole update with backup, confirmation at the next start; changed setup file never started; checked file cannot be replaced; wrong shop, older version, skipped version and unknown data refused; from a USB drive; no backup, no update; setup refused or unfinished; daily check off by default and never downloads; permissions; diagnostics; failed data upgrade put back; older program refuses newer data. The setup file is never run |
| Signing tool | Dry run with a throwaway key: `new-key`, `sign-update`, `inspect-update`; the program refuses the file. The real update key pair was checked to match; nothing was signed with it |
| Off-screen screenshots (light and dark) | Topic, search, nothing found, shortcuts, contact support, updates (not set up, from a file only, offered, blocked, refused, notice), about and licence |
| Vulnerable packages | None reported |
| Not tried | A real installation with Inno Setup; opening WhatsApp from the button (the link itself is tested) |

## Results — 2026-12-22 (Prompt 26, licensing and branding)

| Step | Result |
|---|---|
| `dotnet build ApexSolePOS.sln` | **Succeeded — 0 warnings, 0 errors** |
| All tests | **921 passed**, 0 failed, **2 skipped** (`PostgreSql_server_enforces_the_same_rules` and `A_shop_moves_to_a_real_postgresql_server`: no `APEX_TEST_POSTGRES` server configured) — 923 in all. The first full run found one stale test (it expected the logo resource under the shop's file name; it now checks the brand pack link) |
| New tests | `UnitTests/Application/LicensingTests` (19): signed licence reads back; changed payload, changed signature, unknown key, another key and the production key all refused; garbage refused without an exception; the generator refuses inconsistent licences; active → ends soon → grace → expired by date; perpetual never ends; another installation and a bad file are not valid; 14-day evaluation; not-required build; activation request contents; only public keys in the program and no private key anywhere in the repository; `.gitignore`; every brand pack complete and no customer named in `src`. `IntegrationTests/LicensingTests` (7): D House build never needs a licence (ten years later still writable); evaluation then install with audit; tampered and foreign files refused and audited; after expiry and grace nothing new saves while sign-in, look-ups, backup and export work, then a renewal makes it writable again; evaluation end; cashier refused; single-PC limit |
| `dotnet list package --vulnerable --include-transitive` | No known vulnerable packages in any project (including the generator) |
| Generator dry run (throwaway key in a temporary folder) | `new-key` refused inside the repository; `request`, `issue` (annual, 3 counters), `inspect` with the matching public key: valid; `inspect` against the built-in key: refused |
| Off-screen screenshots (light and dark) | Help and Support for the D House build (*Authorised perpetual licence*); a licensed build: evaluation (with activation request), installed licence (details and history), grace-period banner |
| Not run | The installer (Inno Setup is not installed on the development PC) |

## Results — 2026-12-22 (Prompt 25, optional multi-counter deployment)

| Step | Result |
|---|---|
| `dotnet build ApexSolePOS.sln` | **Succeeded — 0 warnings, 0 errors** |
| All tests | **895 passed**, 0 failed, **2 skipped** (`PostgreSql_server_enforces_the_same_rules` and `A_shop_moves_to_a_real_postgresql_server`: no `APEX_TEST_POSTGRES` server configured) — 897 in all. In the full run one earlier setup test still expected the shop-server choice to be refused; it was rewritten for this version's rule (`A_standalone_pc_is_set_up_as_standalone_and_a_shop_server_only_from_a_connected_counter`) and its class re-run: 21/21 passed |
| `dotnet list package --vulnerable --include-transitive` | No known vulnerable packages in any project |
| Off-screen screenshots (light and dark) | Counters and Computers page, Server connection window (with a certificate to compare, and with "server cannot be reached"), sign-in window with its *Server connection* link |
| Not run | The server install script (parsed only; no service, firewall rule or certificate was created on the development PC); a real PostgreSQL server |

New tests:

- `NetworkModeTests` (integration, in-memory API with the real services and a SQLite file; the desktop's own proxies
  over the test server's handler): the desktop reaches every service through the API with the same rules (only the
  sign-in screen's calls before sign-in; the first counter sets the shop up as a shop server and becomes Counter 1,
  with only its key's hash on the server; permissions checked per person; server-only operations and restoring
  unreachable); two counters share one stock and never sell the
  same last pair twice (concurrent completion → one sale and one clear refusal), a retried bill with the same key is
  posted once, a computer without its key is not treated as the counter, and sales carry the counter; the central
  PostgreSQL connection never retries a posting by itself; reports and Excel files come from the central database
  unchanged; `/health` reports the database.
- `DataMigrationTests` (integration): a shop with sales, a credit sale, a supplier bill and stock is moved exactly
  (rows per table, every check, times, row versions and audit details unchanged, one "Data moved" audit entry), the
  original's SHA-256 is unchanged and the working copy removed; every protection trigger is back on the copy and
  still refuses changes; a second move into a non-empty database is refused; a copy that differs is reported with the
  difference; a database still in use or a missing file is refused; the `migrate-sqlite` command needs a source and a
  PostgreSQL server; a move to a real PostgreSQL server runs when `APEX_TEST_POSTGRES` is set.
- `NetworkClientTests` (unit): an unreachable server, a lost answer after a change was sent ("may or may not have been
  saved"), the computer and key headers, server errors mapped back to the same exceptions, the sign-in token kept
  and cleared, server address rules (https, no http to the network), the settings file with the key encrypted.
- `RemoteContractTests` (unit): every contract method has one wire name and only supported types; the anonymous and
  server-only lists name real methods; report cells and tuples keep their exact types; server errors carry no
  internal details.
- `SecurityAuditTests`: a server reachable from other computers refuses SQLite; the shop-server settings template is
  safe and holds no password. `OfflineAndOptionalHardwareTests`: only the e-mail sender and the shop-server
  connection use the network, and only network mode creates the connection.

## Results — 2026-12-22 (Prompt 24, security and audit history)

| Step | Result |
|---|---|
| `dotnet build ApexSolePOS.sln` | **Succeeded — 0 warnings, 0 errors** |
| All tests | **870 passed**, 0 failed, **1 skipped** (`PostgreSql_server_enforces_the_same_rules`: no `APEX_TEST_POSTGRES` server configured) — 871 in all. The Audit Logs page was then widened slightly (layout only) and checked again in light and dark screenshots |
| `dotnet list package --vulnerable --include-transitive` | No known vulnerable packages in any project |

New tests:

- `SecurityAuditTests` (integration): product changes keep the article number, retail price and purchase cost before and
  after, and a manager (no cost permission) sees "(hidden: purchase cost)" instead of the costs; every entry has an event
  ID and the branch of the computer; a manager approval names the person who asked, the approving manager and the
  reason, and the reason is searchable; settings changes keep the values before and after, a backup password appears
  only as "(changed)" and no password is found anywhere in the audit log; the new columns are protected from changes like
  the rest of the entry; a cashier cannot read the audit log; setup creates only the owner's account and well-known
  names cannot sign in; the API refuses plain HTTP on any network address and an unencrypted remote PostgreSQL
  connection, and the shipped API settings pass.
- `SecurityHardeningTests` (unit): passwords, PINs, tokens, API keys and secrets never reach the log (also inside logged
  objects, connection strings and `Bearer` headers) while ordinary values stay readable; sensitive names are recognised
  without catching words such as "IdempotencyKey" or "Pinned"; spreadsheets over 10 MB, zip bombs and non-workbooks are
  refused with plain messages; audit values are written as name/value pairs, costs hidden on request; long details are
  cut to the column sizes; secret settings are recognised.

## Results — 2026-12-22 (Prompt 23, automatic backup and recovery)

| Step | Result |
|---|---|
| `dotnet build ApexSolePOS.sln` | **Succeeded — 0 warnings, 0 errors** |
| All tests | **821 passed**, 0 failed, **1 skipped** (`PostgreSql_server_enforces_the_same_rules`: no `APEX_TEST_POSTGRES` server configured) — 822 in all. After small wording and layout changes found in the screenshots, the build (0 warnings), all unit tests and the backup, settings and dashboard tests were run again: all passed |

New tests:

- `BackupTests` (unit): AES-256-GCM encryption round trip for empty, one-byte, chunk-edge and several-chunk files; a wrong
  password, a changed byte, a cut file, added bytes and no password are all refused (and leave no output file); the same
  file encrypts differently each time; backup passwords need 8 characters; a package holds the database and support
  files with a SHA-256 per entry, plain and encrypted; non-backups are refused; daily, weekly and monthly due times
  (across the year end), a missed backup is due once, off is never due; copies must be full, distinct folders, at most
  four; backup file names recognised exactly; the Windows task command line (daily at the backup time,
  `--scheduled-backup`, normal rights); every recovery situation has steps.
- `BackupRecoveryTests` (integration): a backup is a checked package with the whole business (manifest figures,
  migrations, checksum file, history row); **a real restore gives back every account balance, the sales and the stock
  exactly, stock reconciles, the books balance, and the safety copy made before it restores the later sale again**;
  password-protected backups (refused without a password, too short, wrong password; the saved password works; no
  readable table names in the file; restore with the password); a damaged or cut backup is refused before anything
  changes; a backup from a newer version is refused; restore needs the permission (a manager may back up but not
  restore), the own password and the typed word; copies to every extra place, a failed copy reported in the history,
  the status and the dashboard alert; weekly and monthly runs on their day, the Windows task kind and the backup on
  closing; maintenance mode shuts out every other use of the data; an interrupted restore is reported at the next start;
  pg_dump arguments never contain the password.
- Off-screen harness (`backup`, `backupdark`): weekly schedule, backup on closing and two extra copies saved; **Back up
  now** made the package, the USB copy was checked and the blocked "network" copy was reported on the page, in the
  history and as a dashboard alert; **Check this backup** listed every check as passed. No Windows task was created.
  Fixed: copy labels now show the whole folder, and the history table got its own full-width row (its result column was
  cut off).
- Updated: `BackupAndDashboardTests` and `SystemSettingsTests` (packages instead of plain `.db` copies; retention keeps
  older `.db` backups in the same count and removes the `.sha256` files with them).

## Results — 2026-12-22 (Prompt 22, Pakistan localization and tax)

| Step | Result |
|---|---|
| `dotnet build ApexSolePOS.sln` | **Succeeded — 0 warnings, 0 errors** |
| All tests | **782 passed**, 0 failed, **1 skipped** (`PostgreSql_server_enforces_the_same_rules`: no `APEX_TEST_POSTGRES` server configured) — 783 in all |

New tests:

- `SaleTaxTests` (unit): tax inside the price and added on top; exempt lines carry no tax; discounts lower the tax unless
  tax is on the full price (and a bill discount counts too; inclusive tax never exceeds what is paid); per-bill rounding
  rounds once and still adds up; a group takes the latest rate on or before the day; only a business registered for sales
  tax charges it (switched-off groups and articles without a group charge nothing; rates checked); an FBR number is only
  taken from FBR's answer, finished documents cannot be tried again, retries wait 1, 2, 4 … 60 minutes, the shipped FBR
  client is unavailable and the checklist starts all unmet; every Urdu translation is in Arabic script and has no brackets,
  and bilingual receipts keep amounts as they are; the dd-MMM-yyyy date formats.
- `ReceiptComposerTests` (unit): tax added and tax included shown apart; the FBR invoice line only when FBR gave a number.
- `TaxTests` (integration): no built-in group; tax only after registration; added tax at the till, on the bill and in the
  ledger (never revenue); a new rate from tomorrow while today keeps 18%, refused in the past or twice on a day; rate
  history append-only (direct SQL refused); inclusive prices with tax after discounts and on the full price; exempt group;
  each sale keeps its rules; a return gives back the added tax; the tax report by group; permissions (cashier refused,
  manager may look but not change, accountant manages); FBR cannot go live without the official client, the credential is
  stored encrypted, billing works and nothing is queued; with a test client, live reporting queues each sale and return once
  (duplicate refused by the database), accepts, retries and refuses, ignores an "accepted" answer without a number, sends
  again by hand, keeps the attempt history (append-only) and reconciles the period.
- Updated: sales, returns and accounting tax tests register the business for sales tax first; the advanced menu now has
  "Tax and FBR" after Expenses; dates in the new format; the schema document has a "Tax and FBR" section.

Desktop check (off-screen harness, 1366 × 768): the Tax and FBR page in light and dark (groups, rules, FBR setup and
checklist, queue), Settings › Regional and language, and with Urdu on: the menu and page titles in Urdu on the right, pages
left to right, the till's Urdu totals, the customer display (welcome, item, thank-you in Urdu). Receipts with Urdu were drawn
on 58 mm, 80 mm and A4 and saved as PDF: the Urdu letters join correctly and wrapped Urdu reads in the right order.

## Results — 2026-12-21 (Prompt 21, standard PCs and optional hardware)

| Step | Result |
|---|---|
| `dotnet build ApexSolePOS.sln` | **Succeeded — 0 warnings, 0 errors** |
| All tests | **766 passed**, 0 failed, **1 skipped** (`PostgreSql_server_enforces_the_same_rules`: no `APEX_TEST_POSTGRES` server configured) — 767 in all |

New tests:

- `HardwareRulesTests` (unit): the drawer commands are the documented ESC/POS bytes (ESC p pin 2 and pin 5, DLE DC4 pulse),
  the ESC/POS test page starts with ESC @, ends with a cut and sends only plain ASCII; the scanner detector accepts a fast
  burst with Enter and refuses typing (slow, fast typist, too short, Enter after a pause), and leaves out keys typed before
  a scan; the customer display text (article, name, size and colour, price × quantity, pieces, running total; final amount,
  paid, change, on account, thank-you); device settings default to off and check their values.
- `OfflineAndOptionalHardwareTests` (unit, reads the source): only the optional e-mail sender uses a network API; every
  printer and drawer call of the till, cash desk and returns desk is inside a guarded catch.
- `SystemSettingsTests.Optional_devices_are_off_until_switched_on_and_reach_the_till_and_cash_desk` (integration): a new
  installation uses no device; saved devices (drawer command, customer display, screen) reach the till and the cash desk and
  are audited; wrong values are refused; a damaged stored value falls back to the default; everything can be switched off.

### Desktop check (Prompt 21)

On this PC (one screen, no receipt printer, drawer or scanner connected, off-screen at 1366 × 768, light and dark):
Settings › Devices starts with every device off; switching them on shows each device's options and tests; the scanner test
recognised a fast burst (6 ms per character) and called slow typing "typed by hand". With every device switched on and none
present (a receipt printer and label printer that are not installed, the drawer, automatic printing, scanner, customer
display), a scanned SKU was found while the cursor was not in the article box, and the sale **completed and was saved**; the
till said the drawer did not open and the receipt did not print (press F9). With automatic printing on and no receipt printer,
the sale completed without a print dialog. The customer display stayed dark without a second screen; its welcome, item (also a
21-character article number, shrunk to fit), and thank-you screens were drawn off-screen in both themes.

Not checked: a real second monitor, receipt printer, cash drawer, label printer, scanner or touchscreen; a 4 GB computer; a
real PostgreSQL server.

## Results — 2026-12-21 (Prompt 20, barcode and shoe box labels)

| Step | Result |
|---|---|
| `dotnet build ApexSolePOS.sln` | **Succeeded — 0 warnings, 0 errors** |
| All tests | **753 passed**, 0 failed, **1 skipped** (`PostgreSql_server_enforces_the_same_rules`: no `APEX_TEST_POSTGRES` server configured) — 754 in all |

New tests:

- `BarcodeScanningTests` (unit): EAN-13, UPC-A, EAN-8 and Code 128 drawn at 2–5 printer dots a module, with and without ink
  spread, are read back by an independent scanner library (ZXing.Net, tests only) to exactly the stored value; a wrong check
  digit is never printed; 400 random texts in the shorter Code 128 (digit pairs) scan the same as plain Code 128; QR codes scan.
- `LabelSettingsTests` (unit): every common size on a roll and on A4; wrong setups explained; the A4 grid (50 × 30: 3 × 8 = 24,
  centred); bars in whole printer dots; prices in rupees; the stored barcode, else the SKU, else no code (never a made-up
  number); saved settings read back and a damaged value falls back to the default.
- `LabelTests` (integration): labels without any barcode; a manufacturer EAN-13 found by scanning; search by SKU or article;
  **every code printed on a label is found by the till** (`SaleService.LookupAsync`, same size and colour); barcodes stay
  unique (program and database); one label per piece of a goods receipt; the print history keeps what was printed, reprints
  use today's prices, wrong requests are refused and UPDATE/DELETE on both history tables fail; the setup is saved only with
  "Manage settings", an inventory manager prints but cannot change it, and a cashier is refused everything.
- `NavigationCatalogTests`: Barcode and Labels opens with "Print labels"; no module is left as **Soon**.

Fixed on the way: `DatabaseIntegrityTests.Posted_documents_and_their_lines_cannot_be_changed_even_with_direct_sql` failed once
in the full run (a TEMP table is visible only on its own connection, and the pool may hand out another); the test now holds
one connection open.

### Desktop check (Prompt 20)

Labels were drawn off-screen through the real drawing code at the printer's own dots per inch and scanned from the pictures
with ZXing: 50 × 25, 50 × 30, 50 × 40, 60 × 40 and 70 × 50 mm with an EAN-13 (203 dpi), a SKU (300 dpi) and a 29-character
item code; QR codes on 50 × 25 and 70 × 50; a UPC-A without logo or name; a label without a code; a custom 62.5 × 29 mm; and
A4 sheets (all 24 labels of a 50 × 30 sheet and all 10 QR labels of a 70 × 50 sheet scanned one by one). All 22 cases scanned to
the right value; the long item code on 50 mm labels shows the "very thin bars" warning. On a throwaway copy with test articles
the Barcode and Labels page (light and dark, 1366 × 768) found articles, added them, changed copies, switched to A4 and QR,
refused a 20 mm label, showed the print preview for rolls and sheets, and listed the print history. Fixed on the way: the code
text was not centred under the bars, the labels list was squeezed out of sight while search results were open (results are now
shorter and have **Close**; **Add all** closes them), cut-off columns, and a setup error shown far below the preview.

Not checked: real thermal label printers and a real scanner (the Windows print dialog cannot be driven off-screen), a 4 GB
computer, and a real PostgreSQL server.

## Results — 2026-12-21 (Prompt 19, branded receipts)

| Step | Result |
|---|---|
| `dotnet build ApexSolePOS.sln` | **Succeeded — 0 warnings, 0 errors** |
| All tests | **726 passed**, 0 failed, **1 skipped** (`PostgreSql_server_enforces_the_same_rules`: no `APEX_TEST_POSTGRES` server configured) — 727 in all |

New tests:

- `ReceiptComposerTests` (unit): the mandatory header and footer; the developer number appears only as "Software Support
  WhatsApp" on sale, return, exchange, customer payment and supplier receipts; credit sales show what is still owed; an
  80-line receipt with a 50-character article number; defaults without a snapshot; the reprint heading; returns, exchanges
  and payments; the shop's own thanks not printed twice; receipt settings checks; the QR encoder against eight codes made by a
  reference encoder; a text too long for a QR code; the black-and-white logo dots.
- `ReceiptTests` (integration): a receipt printed again after the shop was renamed shows the old details, and the snapshot table
  refuses UPDATE and DELETE; a credit sale and the following payment receipt show the right balances, and a reprint is logged;
  returns, exchanges and supplier payments keep their own snapshot; receipt settings are saved, checked and refused to a
  cashier; payment receipts are refused to a cashier and allowed to an accountant.

### Desktop check (Prompt 19)

Every paper was drawn off-screen with no database: a short and a 60-line receipt on 58 mm, 80 mm, A4 and A5 (with long article
numbers), returns, exchanges, payment receipts and supplier vouchers, and saved as PDF. The PDFs open in a PDF reader with the
right page sizes (A4 595 × 842 pt, A5 420 × 595 pt) and a working `https://wa.me/923712218055` link on every page. On a
throwaway copy with test sales, Settings → Receipts and invoices (light and dark) saved its values and refused a letter size of
20, and the print preview opened on the 80 mm roll and on A4. Fixed on the way: a barcode alone on a second A5 page, wrapped
column headings on A5, a wrapped date and GRAND TOTAL on 58 mm, a support number broken over two lines, the "Part 2 of 2"
label touching the last line, a printer named "" when none was chosen, and the shop's own thanks printed next to the fixed one.

Not checked: real 58 mm and 80 mm thermal printers and real A4/A5 printers (the Windows print dialog cannot be driven off-screen),
a 4 GB computer, and a real PostgreSQL server.

## Results — 2026-12-21 (Prompt 18, reports centre)

| Step | Result |
|---|---|
| `dotnet build ApexSolePOS.sln` | **Succeeded — 0 warnings, 0 errors** |
| All tests | **702 passed**, 0 failed, **1 skipped** (`PostgreSql_server_enforces_the_same_rules`: no `APEX_TEST_POSTGRES` server configured) |

New tests:

- `ReportCenterTests` (integration): all 81 reports run on a real database after two days of trading (sales with a discount and change, a
  return, expenses, a customer, an order) and save to CSV; Excel opens; ten ways of cutting the sales (days, weeks, months, years, article,
  product, size, colour, category, brand, cashier) give the net sales of the profit statement; an article filter; a search changes the totals and
  the CSV carries the same figures and the footer, and is logged; a cashier is refused sales, profit, stock value, supplier and audit reports; a
  manager may read but not save, and printing is logged; the branch filter; too long periods and missing customer or account.
- `ReportShapingTests` (unit): which totals are sums, search, sort (numbers, empty cells last, statements keep their order), groups,
  pages, the CSV file (UTF-8, quotes, formulas made harmless, footer), the catalogue (every report once, seven categories, real
  permissions) and what each role sees, also in the menu.

### Desktop check (Prompt 18)

The real Reports page ran off-screen on a throwaway copy with 330 test sales over 45 days, at 1366 × 728 in the light theme and
1456 × 790 dark: daily sales, article-wise sorted by clicking the heading twice, product-wise grouped by colour and searched, invoices
page 2, the size and colour matrix, the balance sheet, the customer choice and the report search. The A4 pages of four reports were drawn
to pictures and saved as PDF, CSV and Excel. Fixed on the way: a page past the end asked for by the PDF writer, a missing default day for
statements, a page holding only the note (the note now stands in the heading), a cramped toolbar at 1366 pixels, two reports with the
same name, and four stock reports of the old page that were missing.

Every report took under 0.3 s on that copy. Not checked: a 4 GB computer, a real printer (the print dialog cannot be driven off-screen),
and a real PostgreSQL server.

## Results — 2026-12-20 (Prompt 17, owner dashboard)

| Step | Result |
|---|---|
| `dotnet build ApexSolePOS.sln` | **Succeeded — 0 warnings, 0 errors** |
| All tests | **688 passed**, 0 failed, **1 skipped** (`PostgreSql_server_enforces_the_same_rules`: no `APEX_TEST_POSTGRES` server configured) |

New tests:

- `DashboardTests` (integration): cards, charts and rankings equal the profit statement for four periods, with a discount, a return, change and
  expenses; advice and stock counts equal the Stock page; each alert appears and goes away; what a cashier, stock keeper, manager and
  auditor may see; the branch filter and a refused branch; an empty shop; wrong dates.
- `DashboardRulesTests` (unit): periods, days/weeks/months without gaps, "Others", the amount axis.
- `ThemeColorTests`: the chart colours stand out in both themes.

### Desktop check (Prompt 17)

The real views ran off-screen on a throwaway copy with 470 test sales over two months (1280 × 720 light, 1456 × 790 dark), as administrator,
manager, stock keeper and cashier; every quick action (Backup Now made and checked a backup, and its alert went away), the stock alert and the held-bills button were followed. Fixed on
the way: a cut-off button text, gaps between the rankings, a cramped article table, the page buttons of the stock list.

Speed on the development PC: a year's analysis takes about 0.1 s and drawing it about 0.5 s. With the copy multiplied to 28,800 sales, the
figures took 1.0 s and the analysis 1.5 s, with the same small use of memory.

Not checked: a 4 GB computer, and a real PostgreSQL server.

## Results — 2026-12-20 (Prompt 16, employees and commissions)

| Step | Result |
|---|---|
| `dotnet build ApexSolePOS.sln` | **Succeeded — 0 warnings, 0 errors** |
| All tests | **672 passed**, 0 failed, **1 skipped** (`PostgreSql_server_enforces_the_same_rules`: no `APEX_TEST_POSTGRES` server configured) |

New tests:

- `EmployeeRulesTests` (unit): percent, amount per pair and category rates; returns one by one take back exactly what was earned;
  leave days; first and last day of work.
- `EmployeeTests` (integration, 14 cases): registering, linking, leaving and returning; what each role may see and do; attendance, leave and the
  suggested salary; commission of sales, returns, exchanges and held bills; the target bonus; approval and payment once, also with four
  approvals at the same moment; a salary once a month, taken back on either page; records that cannot change; every report. The
  books and the stock agree after the money tests.
- `NavigationCatalogTests`: the planned-module example is now Barcodes.

### Desktop check (Prompt 16)

The real views ran off-screen on a throwaway copy of an older database, upgraded on the way (1280 × 720 light, 1456 × 790 dark): a
commission rule, three employees, attendance and leave, a sale with a salesperson, targets, approving commission, a salary paid by
bank, taking back, and every report.

Found this way and fixed: times and dates cut off on the attendance page; the leave list below the visible part; the question of "Take
back" opening out of sight; two headings that could not be read in the dark theme.

Not checked: a real PostgreSQL server.

## Results — 2026-12-20 (Prompt 15, promotions and seasonal sales)

| Step | Result |
|---|---|
| `dotnet build ApexSolePOS.sln` | **Succeeded — 0 warnings, 0 errors** |
| All tests | **649 passed**, 0 failed, **1 skipped** (`PostgreSql_server_enforces_the_same_rules`: no `APEX_TEST_POSTGRES` server configured) |

New tests:

- `PromotionEngineTests` (unit, 19 cases): every kind of offer and condition; overlapping offers by priority, then by the bigger
  saving; offers that combine and offers that do not; a free piece is never discounted twice; 300 random bills where no item
  goes below zero and the parts add up.
- `PromotionTests` (integration, 16 cases): the offer on the lines, the receipt and the accounts; a total that changed
  meanwhile refuses the sale; offers left out, also on held bills; the lowest price; coupons and limits, also with two tills at the same moment; returned
  pieces of "buy one get one"; returns and exchanges after the offer ended; used offers that stay as they were; collections;
  roles without permission refused; reports and Excel. The books and the stock agree after each of the money tests.

### Desktop check (Prompt 15)

The real views ran off-screen on a throwaway copy of an older database, upgraded on the way (1280 × 720 light, 1456 × 790 dark):
an offer for the Eid collection, buy one get one, a coupon offer with codes, a sale with an offer taken off and put back, the
receipt as PDF, an exchange for the same article, the changed and the locked form, and every report.

Found this way and fixed: the "Done" button of the till's discount panel was cut off on small screens; a clipped amount in Sales
History; a form that opened half-way down; report columns in an unhelpful order.

Not checked: a real receipt printer and a real PostgreSQL server.

## Results — 2026-12-19 (Prompt 14, customers, loyalty, gift cards and receipt sharing)

| Step | Result |
|---|---|
| `dotnet build ApexSolePOS.sln` | **Succeeded — 0 warnings, 0 errors** |
| All tests | **614 passed**, 0 failed, **1 skipped** (`PostgreSql_server_enforces_the_same_rules`: no `APEX_TEST_POSTGRES` server configured) |

New tests:

- `CustomerTests` (integration, 20 cases): one customer per phone number however it is written; profile and history; points
  earned, used once, also from two tills at the same moment; returns and exchanges that give points back and never cash;
  expiry, oldest first and only once; a changed point value posted to the accounts; levels, VIP discount; reminders and
  receipts only with consent and never claimed as delivered; the encrypted mail password; gift cards used in parts;
  reports that add up; roles without permission refused.
- `CustomerRulesTests` (unit): phone numbers for WhatsApp, the message in the link, the loyalty rules, sharing points over
  returned items, who sees Customers in the menu.
- `NavigationCatalogTests`: the planned-module example is now Employees.

### Desktop check (Prompt 14)

The real views ran off-screen on a throwaway copy of an older database, which was upgraded on the way (1024, 1280 and 1456
pixels wide, light and dark theme): a customer registered with an old balance, loyalty rules and two levels set, two sales
(the second with the member discount, points, and the rest on credit), a return that gave points back, a payment screen, a
gift card with its history, every report, the settings, and the pages as Manager, Accountant and Cashier. The receipt and
the statement were saved as PDF and opened again. All checks of the books agreed at the end.

Defects found this way and fixed: the PDF receipt was a metre long; the invoice number under the barcode was cut off, on
printed receipts too; cut-off columns, and a crowded customer page on small screens.

Not checked: opening WhatsApp, a real mail server, the Windows file chooser, a real printer, and a real PostgreSQL server.

## Results — 2026-12-19 (Prompt 13, accounting and profit)

| Step | Result |
|---|---|
| `dotnet build ApexSolePOS.sln` | **Succeeded — 0 warnings, 0 errors** |
| All tests | **577 passed**, 0 failed, **1 skipped** (`PostgreSql_server_enforces_the_same_rules`: no `APEX_TEST_POSTGRES` server configured) |

New tests:

- `AccountingTests` (integration, 20 cases):
  - **the owner's example**: 4,000 less 200, cost 2,500, expenses 300 → 3,800 / 1,300 / 1,000; no sales → no margin and no
    error; sales tax is never revenue and its discount is not counted twice;
  - **cost**: the average moves with purchases, but the cost of a sale and of its return stays what it was; profit by
    article, size, colour, category and brand adds up to the statement;
  - **a whole business day** posts balanced entries, and only sales and expenses change the profit (not supplier payments,
    customer payments, capital or drawings);
  - **safety**: no second journal entry for a document; posted entries never change; a closed month accepts nothing;
    vouchers that would make the books wrong are refused; people without permission see no costs or results;
  - **modules**: every kind of voucher and its reversal, customer payments, old balances, ageing, bad debts, gift cards,
    supplier cash and payments taken back, bank matching to the rupee, month and year closing, the books with running
    balances, the chart.
- `AccountingRulesTests` (unit, 14 cases): the formulas, tax inside a price, financial years, balanced entries and their
  reversal, account groups, accounts closed to vouchers.
- `NavigationCatalogTests`: who sees Accounts in the menu.

### Desktop check (Prompt 13)

The real views ran off-screen on a throwaway copy of a database: the dashboard, every report and book, and the vouchers,
customers, gift cards, banks, chart and closing tabs, between 1012 and 1440 pixels wide, in the light and the dark theme, and
as Owner, Manager, Cashier and Accountant. A voucher was posted, printed and taken back; a customer payment received and
taken back; a gift card sold; a bank statement matched; a month closed; a supplier payment taken back. The checks said "the
books are in order" at the end. The Manager saw sales but no cost or profit; the Cashier saw no figures and no Accounts.

Defects found this way and fixed: amounts below zero were written in two ways; cut-off dates and account names; close
buttons without their icon; columns too narrow on small screens; margins not lined up with the amounts, and a lone "%" on
a day without sales.

Not checked: a real printer, and a real PostgreSQL server.

## Results — 2026-12-18 (Prompt 12, expenses; with Prompt 11, cash and shifts)

| Step | Result |
|---|---|
| `dotnet build ApexSolePOS.sln` | **Succeeded — 0 warnings, 0 errors** |
| Unit tests | **336 passed**, 0 failed, 0 skipped |
| Integration tests | **206 passed**, 0 failed, **1 skipped** (`PostgreSql_server_enforces_the_same_rules`: no `APEX_TEST_POSTGRES` server configured) |
| **Total** | **542 passed, 1 skipped** |

New tests:

- `ExpenseTests` (integration, 14 cases): the 15 categories and their accounts; a paid expense posts once (the same
  request again records nothing); wrong entries refused in plain words; an unpaid bill owed until paid once; drawer cash
  lowers the expected cash and is in the accounts once; reversal in an open shift, of a closed shift with and without
  cash put back; approval by limit, on the spot and waiting; one approved reversal; a regular expense only reminds and
  each due date is entered once; budget against actual; salaries hidden from lists, reports and receipts; the owner's
  money is neither expense nor income; every report runs; receipts attach and open; roles without permission refused.
- `ExpenseRulesTests` (unit): categories, amounts, locked vouchers, due dates (31st of the month, weekly to yearly),
  budgets, who may open the page.
- `CashShiftTests` (integration) and `CashRulesTests` (unit): shifts, counts, differences, approvals, hand-over, reports.
- `DatabaseTests`, `PostgreSqlSchemaTests`, `SchemaReferenceTests`: migrations of both providers match the model.
- `NavigationCatalogTests`: the planned-module example is now Customers.

### Desktop check (Prompts 11 and 12)

Partly clicked by hand in the running app (dashboard button, form, save, pay a bill, daily report, calendar), and the rest
run through the real windows and view models off-screen, with a picture of every step, on a copy of test data; light and
dark theme, 1456 × 790 and 1280 × 720.

- Expenses: add, refuse an empty petty cash, pay later, pay, attach a receipt, voucher, reverse, budget, owner's money,
  own category, regular expense entered from its reminder, all nine reports. A manager without the approval right gets the
  approval panel, sends the expense, and the owner approves it. A cashier has no Expenses page.
- Cash and shifts: set the computer up as the counter, open, petty cash, drawer expense, close with a shortage, reports.
- Returns: a cashier's damaged refund above the limit is completed with the owner's approval and shown in the history.
- Fixed on the way: squeezed table columns (tables now scroll sideways and shorten text with "…"), cut-off fields in
  Settings, the crowded Products search row, old success messages shown again, plain Windows message boxes.
- **Not tested**: the Windows file chooser for receipts and Save to Excel, the Windows print dialog, a real printer, a
  real PostgreSQL server.

## Results — 2026-12-18 (Prompt 10, returns and exchanges; with Prompt 09, point of sale)

| Step | Result |
|---|---|
| `dotnet build ApexSolePOS.sln` | **Succeeded — 0 warnings, 0 errors** |
| Unit tests | **317 passed**, 0 failed, 0 skipped |
| Integration tests | **183 passed**, 0 failed, **1 skipped** (`PostgreSql_server_enforces_the_same_rules`: no `APEX_TEST_POSTGRES` server configured) |
| **Total** | **500 passed, 1 skipped** (Prompt 09 alone: 472 passed, 1 skipped) |

New tests (Prompt 09: `SalesTests`, `SaleRulesTests`, `TillMathTests`, card-number detection — see IMPLEMENTATION_STATUS):

- `ReturnsTests` (integration):
  - **finding the sale** by invoice number (any case, or just its digits), article, phone with any spacing, name and
    dates;
  - **partial and full return**: 3 pairs with a Rs 300 bill discount (Rs 4,400 a pair); one good pair back for cash
    (stock +1 at the sale's cost, Sales returns 4100, Cash, COGS reversed, Sales 4000 untouched), the same request
    again records nothing, more than is left refused, the last two as damaged take exactly Rs 8,800 and go to damaged
    stock; posted returns cannot be changed or deleted in the database;
  - **tax and damaged location**: GST 18 % inside the price reversed per pair (Rs 686.44); faulty pair to the damaged
    location chosen in the policy; the return receipt;
  - **the prompt's example**: 1056 Black 38 exchanged for Black 39 at the same price by a cashier — stock swapped, no
    money, Exchange credit 2310 back to zero, EX-000001 / DH-000002, the same request again records nothing and the
    pair cannot be exchanged twice;
  - **dearer and cheaper exchanges**: a Rs 6,000 pump (customer pays Rs 1,500, change Rs 500; too little refused); a
    Rs 3,000 slipper (Rs 1,500 paid back, a cashier needs a manager, a wrong password is refused);
  - **customer credit**: a walk-in return put on a named customer's account (balance −4,500, spent at the till); money
    back on a part-credit sale limited to the cash paid; **exchange chains**: a cash-paid pair exchanged and returned
    gets its cash back, a pair bought on account and exchanged twice gets credit only;
  - **policy and approvals**: no period assumed by default; periods, approval amount and "no money back" saved and
    audited; a cashier cannot refund; 10 days later a manager refunds alone, a clerk with "Process return" only needs
    approval (period and amount named in the message);
  - **report and receipts**: totals by refund, reason, condition and article, return rate, cost only for the owner;
    a cashier sees only their own exchange of today and may reprint only their own receipt;
  - **permissions**: an Auditor is refused everywhere and nothing changes.
- `ReturnRulesTests` (unit): value shares (rounding, last pieces take the remainder), more than sold refused, refund +
  exchange credit = value, customer credit needs a customer, line checks, the policy check.
- `NavigationCatalogTests`: Returns and Exchanges opens with "Process return" or "Exchange items".
- `InventoryManagementTests` upgrade test: going back to an older schema and forward again works with the new "Exchange
  credit" way of paying. `DatabaseTests` / `PostgreSqlSchemaTests` / `SchemaReferenceTests`: the `ReturnsAndExchanges`
  migrations of both providers match the model; `DATABASE_SCHEMA.md` regenerated.

### Desktop check (Prompts 09 and 10)

The Debug build was started on copies of the smoke-test data (`.build-cache/smoke-p9`, then `smoke-p10`), dark theme,
driven by hand through screen control.

- **Till (Prompt 09):** the article box has the focus; "1" + Enter lists the matching articles; 1056 shows Beige and
  Black with pieces left, then sizes 36–40. 1056 Black 38 added, Rs 5,000 cash received: change Rs 500 shown, F10
  completed **DH-000001** with "Give change: Rs 500", bill cleared.
- **Returns (Prompt 10):** opened from the till's **Return or exchange** button. "1" + Enter opened DH-000001 directly
  with its one pair chosen (Rs 4,500). **Exchange** → 1056 → Black 39 (13 left) → **Add**: "Equal value: nothing to
  pay" → **EX-000001** completed, new sale **DH-000002**. Search "1056" then listed both sales (the first one showing
  "1 (1 back)"); DH-000002 opened, "paid by Exchange credit Rs 4,500". **Refund history**: 1 return (1 exchange),
  Rs 4,500, 50 % of pieces sold, cost of pieces back, totals by reason, condition, way of paying back and article.
- No receipt printer is set on this computer, so printing opened the Windows print dialog; it was cancelled (nothing
  printed).

Problems found and fixed during this check:

- Lists had white backgrounds in the dark theme (all list boxes now follow the theme); date boxes were white (now
  themed); the dashboard still promised sales figures "with the POS"; the till kept "1" in the article box after an
  article was chosen from the list.
- Returns: "Pay the difference back by" showed before any new item was chosen; double-clicking a sale or a size did
  nothing (the rows take the clicks; now handled); the pieces could still be changed after the return was completed;
  returns always printed instead of following Settings → Till; history columns were too narrow and the totals panel
  cut its text.
- Found while checking: an item taken in an exchange could have been refunded in cash even when the first sale was on
  the customer's account. Money back is now limited across the whole exchange chain (integration test added).

Not seen on screen (the computer's screen locked for good): a damaged-pair refund, the approval panel, the Settings
return policy card and the last layout fixes (column widths, wrapping totals, Print-button behaviour). These are
covered by the integration tests and the build only.

## Results — 2026-12-14 (Prompt 08, purchase entry and supplier accounts)

| Step | Result |
|---|---|
| `dotnet build ApexSolePOS.sln` | **Succeeded — 0 warnings, 0 errors** |
| Unit tests | **268 passed**, 0 failed, 0 skipped |
| Integration tests | **159 passed**, 0 failed, **1 skipped** (`PostgreSql_server_enforces_the_same_rules`: no `APEX_TEST_POSTGRES` server configured) |
| **Total** | **427 passed, 1 skipped** |

New tests:

- `PurchasingTests` (integration):
  - **purchase costs and landed cost**: article 1056 Black, sizes 36/37/38 = 5/10/15 pairs at Rs 2,000, discount
    1,000, freight 1,500, paid 20,000 cash: line values 10,083.33 / 20,166.67 / 30,250, average cost 2,016.666…,
    Inventory 60,500, Goods received not billed 0, Suppliers 40,500 owed, Cash 20,000 out; stock quantities, price
    history and the purchase details;
  - **duplicate supplier invoices** ("inv-0042" and "INV 0042" are the same bill), validation, a purchase that fails
    (a purchase officer sending a retail price) leaves no stock, documents or journals behind;
  - **partial receiving**: an approved order received 4 + 6 pieces with freight, over-receiving refused, the bill for
    both receipts (discount to Purchase price differences) adds no stock, billing the same receipt twice is refused;
    closing and cancelling orders;
  - **supplier balances**: opening balance, credit purchase with a credit-limit warning, idempotent bank payment with
    a reference, voucher (balance before/after), return credit, advance, statement running balances, ageing buckets,
    the supplier ledger is append-only and equals account 2000;
  - **permissions**: payment methods and accounts seeded; supplier codes; duplicate names; inactive supplier refused;
    a role without each permission is refused; an Inventory Manager receives goods without seeing costs; a cashier
    is refused everywhere.
- `AmountInWordsTests` (unit): thousand, lakh and crore; rupees and paisa on vouchers.
- `NavigationCatalogTests`: Purchases and Suppliers open with "View purchases and suppliers".
- `DatabaseTests` / `PostgreSqlSchemaTests` / `SchemaReferenceTests`: the `Purchasing` migrations of both providers
  match the model; `DATABASE_SCHEMA.md` regenerated.

### Desktop check (Prompt 08)

The Debug build was started on a copy of the Prompt 07 smoke-test data (`.build-cache/smoke-p8`). It was driven by hand
through screen control in the dark theme, on a 1024 × 768 screen.

- **Suppliers:** added "Bata Wholesale Quetta" with every field (30 days credit, limit Rs 100,000). Gave it an opening
  balance of Rs 10,000 as at 1 Nov 2026, shown as "Rs 10,000 owed", all of it overdue.
- **New purchase:** entered the prompt's example, article 1056 Black, sizes 36–40 = 5/10/15/10/5 = 45 pairs, through
  the size grid. Price each Rs 2,000 (the grid offered the last price, 2,800), retail price kept at 4,500,
  discount 1,000, freight 1,500, Rs 20,000 paid cash.
  - Result: PI-000001 / GRN-000001, total Rs 90,500, outstanding Rs 70,500.
  - The purchase list shows a landed cost of Rs 2,011.11 per pair.
  - The order screen's stock grid then showed those sizes up by exactly 5/10/15/10/5.
- **Supplier payment:** Rs 15,000 by bank transfer with a reference (SP-000002), "on account". The balance went to
  Rs 65,500 owed, overdue Rs 0 (the oldest bill, the opening balance, was paid first). Ageing showed all of it as
  not yet due.
- **Purchase order:** PO-000001 for Beige 36–40 at 4 pairs each, Rs 1,800 a pair, saved and approved.
  - Received 2 + 2 pairs with Rs 200 freight (GRN-000002). The order shows "partly received", 4 of 20.
  - On Supplier bills the receipt came up with its freight (bill total Rs 7,400).
  - Bill number BW-5501 was refused as already entered on PI-000001. Entered as BW-5602 (PI-000002), after which the
    receipt no longer waits for a bill.
- **Database (read-only):**
  - Supplier ledger: 10,000 + 90,500 − 20,000 − 15,000 + 7,400 = Rs 72,900 owed.
  - Landed costs: the discount and freight are spread by value (Rs 10,055.56 for the 5 pairs of size 36). The order
    freight is spread over its 4 pairs (Rs 1,850 each).
  - Each receipt is linked to one bill only.
- **Printed documents:** the purchase invoice was printed from the app (Windows print dialog). The invoice, payment
  voucher and supplier statement were also rendered to images and checked page by page.

Problems found and fixed during this check:

- **Printing:**
  - The printed tables were wider than the A4 page, so the right-hand column and the shop name were cut off. Tables
    now share the page width in proportion.
  - The invoice total row is now bold with right-aligned figures, and amount headings are right-aligned.
  - Printing cleared the "Purchase entered" message.
- **Screen layout on 1024 × 768:**
  - The Suppliers page did not fit: the supplier list now shows code, name, balance and note. The payment and
    opening-balance forms open above the figures.
  - The Supplier column of the purchase, payment and ageing lists, and the Name column of the purchase lines, were
    squeezed to nothing. They now have a minimum width; ageing dropped the code column.
  - The Returns to supplier tab could not scroll to its button. It now scrolls, with the list of returns below.
- **Wording:** "rs 10,000 owed" (lower-case) in messages. A receipt with no delivery note showed "· delivery note"
  with nothing after it. The Notes box of a new purchase sat off-centre.

The return to supplier was started but not posted, and the "New article" panel of the purchase screen was not opened:
the computer's screen locked. Both are covered by the service tests (return credit, stock out). The last layout fixes
(scrolling Returns tab, column widths) are covered by the build only.

## Results — 2026-12-14 (Prompt 07, inventory and stock management)

| Step | Result |
|---|---|
| `dotnet build ApexSolePOS.sln` | **Succeeded — 0 warnings, 0 errors** |
| Unit tests | **259 passed**, 0 failed, 0 skipped |
| Integration tests | **154 passed**, 0 failed, **1 skipped** (`PostgreSql_server_enforces_the_same_rules`: no `APEX_TEST_POSTGRES` server configured) |
| **Total** | **413 passed, 1 skipped** |

New tests:

- `InventoryRulesTests` (unit): moving-average costing with the residual value on the last piece; damaged and
  in-transit stock; adjustment reasons (direction, source stock); the transfer stage machine (no skipping, cancel
  only before dispatch); count sheets (submit only when every line is counted, reopen); alert rules (per-size
  overstock, reorder up to the maximum or to twice the low level / sales); pairs and pieces.
- `InventoryManagementTests` (integration):
  - adjustments posted with ledger rows, balances and a balanced journal on 1300/5200; a role without "Approve
    stock adjustments" sends for approval, a manager approves or rejects;
  - the stock engine: purchase receipt, sale (cost kept on the line), sale return at the original cost, supplier
    return, negative stock refused;
  - transfers: reserve on approval, in transit on dispatch (1310), short receipt completed by a manager (missing
    written off), cancel, full receipt; a branch transfer between two branches with journals on each branch;
  - stock counts: scanning (+1 and adding unknown items), reopen, approve posting `CNT-000001`;
  - alerts and every report, Excel export;
  - permissions: a role without each permission is refused (approve transfer, manage locations, adjust, count,
    reconcile, cost columns, valuation, export);
  - **concurrency**: 20 parallel sales of the last 10 pairs sell exactly 10 and refuse 10; mixed parallel found and
    missing postings; a save with a stale balance version is refused (the service turns this into a "try again" message);
  - **reconciliation**: after all of the above, ledger = balances (quantity and value per kind of stock) and the
    Inventory and Goods in transit accounts equal the stock values;
  - stock locations: add, rename, main location, switch off refused while stock is there.
- `StockAndImportTests`: an article's unit (pairs/pieces) and maximum stock are saved, validated, imported and
  exported.
- Upgrade: a database with stock from Prompt 06 (and no accounts entries for it) upgrades, its ledger rows get branch,
  article, colour, size and value, its opening stock gets its accounts entries once (a second start adds none), the
  reconciliation balances and the triggers protect the ledger again.
- Counts: before approval a count sheet values each difference at today's average cost.

### Desktop check (Prompt 07)

The Debug build was started on a copy of the Prompt 06 smoke-test data (`.build-cache/smoke-p7`, with article 1056 and
35 pairs of opening stock) and driven by hand through screen control, in the dark theme.

- **Upgrade**: the first start failed: SQLite checks foreign keys when it rebuilds a table, and the new branch and
  article columns of the existing ledger rows were filled in only by the second migration. The fill-in now runs in
  `InventoryManagement` before the rebuild; the new test
  `A_database_with_stock_from_the_previous_version_upgrades_and_still_reconciles` takes a database with stock back to
  the Prompt 06 schema and upgrades it again. The copy then upgraded cleanly. The 35 pairs kept a value of Rs 98,000
  (35 × 2,800), calculated from the old ledger.
- Stock: the list, article 1056 with its size × colour grid, the per-location table and the stock history; Alerts
  (low stock, reorder, missing sizes); Locations (added "Store Room").
- Stock Adjustments: one pair of Beige/38 posted as damaged (ADJ-000002), shown in the list with its details.
- Stock Transfers: 5 pairs from Main Store to Store Room (TRF-000001) taken through approve, dispatch (Rs 14,000 on
  the way), receive with one pair short (4 received) and complete, which wrote the missing pair off.
- Stock Counts: a count sheet of Main Store (9 sizes) with one item scanned by its code and the rest typed, one pair
  short and one extra; approved and posted as CNT-000001 (net value Rs 0).
- Reports: article-wise stock showed 33 available + 1 damaged = 34 pairs worth Rs 95,200 (35 − the pair lost in the
  transfer, × 2,800). The stock reconciliation showed the Inventory account short by the Rs 98,000 of opening stock
  entered before this version, which had no accounts entry. Start-up now posts that entry once
  (`OpeningStockAccounts`, covered by the upgrade test); after a restart the accounts of the copy showed Inventory
  Rs 95,200 = the stock value, and the lost pair (Rs 2,800) under Stock adjustments.

Problems found and fixed during this check:

- Amounts showed "Rs Rs"; the Name column of the stock list was squeezed out; the stock history had too many columns
  for its panel (location, kind of stock and user are now in the row's tooltip); the locations list waited for a button
  press; the missing-sizes alert put its number of sizes in the "Order" column; the location ticks used the default
  check boxes.
- A damaged pair showed as "+1" on the entry list but "−1" in the adjustments list. Quantities that can only go one way
  are now shown without a sign. The details of a damaged or repaired adjustment now say that the total value did not
  change.
- Clicking a quantity box (counts, transfer arrivals, entry grid) put the caret after the number, so typing "2" over
  "3" gave "23". The page refused it, but the boxes now select their number when they get focus.
- The value column of a count sheet stayed empty until approval. It now shows the estimate at today's average cost
  while counting. Posted counts show their counts as text instead of boxes.
- Smaller issues: "piece(s)" and "size(s)" wording; transfer prompts named "the source" and "the destination"
  instead of the locations; dates were cut off in the Entered/Prepared columns; the adjustment form widened when the
  first line went on the list.

The final look of the last fixes (list width, select-on-focus boxes) was not seen on screen: the computer's screen
locked again. They are covered by the build and by the service tests where they touch data.

## Results — 2026-12-14 (Prompt 06, article-number-based products)

| Step | Result |
|---|---|
| `dotnet build ApexSolePOS.sln` | **Succeeded — 0 warnings, 0 errors** |
| Unit tests | **251 passed**, 0 failed, 0 skipped |
| Integration tests | **140 passed**, 0 failed, **1 skipped** (`PostgreSql_server_enforces_the_same_rules`: no `APEX_TEST_POSTGRES` server configured) |
| **Total** | **391 passed, 1 skipped** |

New tests:

- `FootwearCatalogTests` (unit): size labels and ranges (half sizes, `7½`, `Free Size`, labels), size codes for SKUs,
  colour codes, SKUs with widths, variant keys, article pricing rules, barcode type detection, Code 128 patterns and
  check symbol, bulk price rounding, default categories, spreadsheet words for gender and size system.
- `ProductCatalogTests` (integration): default categories applied once and managed; `1056` Black/Beige × 36–38 gives
  `1056-BLK-36`…; SKU collisions get `-2`; half sizes and widths; leading zeros and case-insensitive duplicates;
  search order (exact article first) and barcode/SKU look-up; paging and status filter; a Cashier sees no costs and
  is refused every change; price edits keep sizes with their own price; bulk price/cost changes with history,
  all-or-nothing minimum-price refusal and cost permission; barcodes (EAN check digit, duplicates, generated Code 128);
  duplicating an article; photos with thumbnails and the 8-photo limit; supplier and supplier reference.
- `StockAndImportTests` (integration): opening stock as posted `ADJ-` adjustments that add (5 + 2 = 7), ledger rows,
  balances, average cost, database triggers refusing edits, the matrix levels and totals, movements, negative and
  foreign variants refused; manager approval for a role with "Adjust stock" only; the Excel template and an export
  read back (leading zeros kept); an import preview with every kind of error and an import of complete articles only;
  unreadable files refused; a shop with no stock location gets "Main Store" once at start.
- The upgrade path: a database from Prompt 05 opened by this version applies both migrations, grants
  `inventory.manage_categories` to Owner, Administrator and Inventory Manager, and adds the 16 categories.

### Desktop check (Prompt 06)

The application was started on a copy of the Prompt 05 smoke-test data (`.build-cache/smoke-p6`): it applied
`ArticleProducts` and `ArticleProductsTriggers`, granted the new permission and added the 16 categories. Then the new
pages were used on screen, in the light and dark themes:

- Categories and Brands: added a category and a brand, renamed a category, switched one off (with confirmation).
- Products: added article `1056` (Black, Beige × 36–40) with "More details" and a new brand; the 10 SKUs, the list,
  search with Enter opening the exact article, the "nothing matches" state, and leaving with unsaved changes.
- Opening stock: 35 pairs typed into the matrix, confirmed and posted as `ADJ-000001`; the matrix showed in stock,
  low and out of stock, and the stock movements tab listed the nine ledger rows.
- Barcodes: "Create missing barcodes" made ten Code 128 barcodes; the label preview drew correctly.
- Excel import: a file with good rows and six kinds of problem rows gave the right preview; the one complete article
  was imported.

Problems found and fixed during this check:

- The add-article form was shown on top of the product list (its visibility was bound to the form instead of the page).
- Shops set up before setup created a stock location had none, so "Add pairs" did nothing: the start-up now creates
  "Main Store" once, and the article page explains the problem instead of doing nothing.
- Gender showed as "Women" on the article page but "Ladies" in the form; it is "Ladies" everywhere now.
- Clicking the Category column header re-sorted the list, against the Move up / Move down order: sorting is off.
- Wording: "1 sizes and colours", "Import 1 new articles"; a cut-off hint ("Empty: the article's"); the empty list
  said "clear the search" when there were simply no articles yet; the dashboard said Products would come later.
- The article number box (and the search box when returning to the list) now gets keyboard focus when shown; the
  search is cleared after an import so the new articles are visible; stock movements posted together are listed in
  colour and size order.

## Results — 2026-12-13 (Prompt 05, user management and access control)

| Step | Result |
|---|---|
| `dotnet build ApexSolePOS.sln` | **Succeeded — 0 warnings, 0 errors** |
| Unit tests | **193 passed**, 0 failed, 0 skipped |
| Integration tests | **123 passed**, 0 failed, **1 skipped** (`PostgreSql_server_enforces_the_same_rules`: no `APEX_TEST_POSTGRES` server configured) |
| **Total** | **316 passed, 1 skipped** |

New authorization tests:

- `AccessControlTests` (services on a real SQLite file): the eight roles; several roles per user; nobody gives
  access they lack; the permission editor's limits (Owner role, roles the editor holds, permissions the editor
  lacks, unknown codes); role and permission management need their own permissions; custom roles created, copied,
  renamed and deleted (not while in use; built-in roles never); changing a role's permissions ends its members'
  sessions and a stale screen is refused; role, password and status changes end sessions; ending another person's
  session but not your own; a disabled account keeps its history; activity needs "View audit logs"; branch, counter
  and employee record; editing details, removing a PIN, lifting a lockout.
- `SessionSecurityTests`: sign-in pauses after 10 failures from one computer; sessions expire after the configured
  hours; only settings managers change the security settings; the screen unlocks only with the user's password and
  repeated wrong entries lock the account and end the session; a manager unlocks a locked cashier (wrong password,
  missing permission, more access than the manager are refused) and the approval records both people and cannot
  be changed or deleted; a restricted action needs a different manager holding the permission.
- `ApiAuthorizationTests` (the API hosted in memory on its own SQLite file): no token / unknown token → 401, cashier →
  403, owner → 200; a token stops working when the user's roles change and after sign-out; idle API sessions expire;
  sign-in answers 429 after repeated failures.
- Unit tests: cashier never has cost, profit, balance, expense or salary permissions; cashier defaults; every role
  and permission is known and categorised; the Owner role keeps every permission; PINs are refused for every
  administrative permission.
- `DatabaseTests` upgrade test: the old administrator becomes the Owner, the built-in roles get their current
  descriptions, no role is duplicated.

### Desktop check (Prompt 05)

The Debug build was opened (driven by hand through screen control, not scripts) on a copy of the Phase 1 smoke-test
database. The upgrade applied; the original administrator appeared as **Owner**. On Users and Permissions a cashier
was created with the form (Cashier ticked by default, temporary password), and its Account and Access tabs showed
the expected details; the owner's own account was shown read-only with the reason. On Roles and permissions the
Owner role was read-only, the Cashier role editable with partly ticked groups; searching "discount" showed only
"Apply discount", which was ticked and saved after the confirmation (7 of 51 permissions). Ctrl+L locked the
screen; a wrong password showed an error and the right one returned to the same page. The run's log had no errors.
Two layout problems found on the 1024×768 screen were fixed and checked again (columns that ran off the right edge,
a cramped role list), as was a tick box that sat apart from its text.

## Results — 2026-12-13 (Prompt 04, complete database architecture)

| Step | Result |
|---|---|
| `dotnet build ApexSolePOS.sln` | **Succeeded — 0 warnings, 0 errors** |
| Unit tests | **178 passed**, 0 failed, 0 skipped |
| Integration tests | **101 passed**, 0 failed, **1 skipped** (`PostgreSql_server_enforces_the_same_rules`: no `APEX_TEST_POSTGRES` server configured) |
| **Total** | **279 passed, 1 skipped** (about 55 s) |

### Upgrade check on a real previous-version database

A copy of the Phase 3 smoke-test database (setup completed, opening cash Rs 25,000.50) was opened by the Debug
desktop build. The log showed both migrations applied after the copy to `Data\UpgradeBackups`. The upgraded file
had 91 tables and 88 triggers, the organization with id `…0001` and its `MAIN` branch, counter `C1`, sale numbering
`DH-` from 1, the owner with the Administrator role and the main branch, the warehouse linked to the branch, the
opening cash stored as `2500050` (INTEGER), a `BeforeUpgrade` row in `BackupHistories`, no foreign-key violations and
`integrity_check = ok`. The sign-in window opened and responded (202 MB working set, Debug). Signing in after the
upgrade was not done on screen; sign-in on the new schema is covered by the integration tests.

### Start-up measurement (database part)

Measured in a Release test process: building the EF model of 91 tables takes about 7.4 s the first time in a process
(mostly JIT compilation of EF Core; 1.8 s for a second build), migrating a new database about 5 s, and a migration
check with nothing pending 1.2 s, which the initializer now skips (pending check 55 ms). The published app is
compiled ReadyToRun, which removes most of the JIT part; an EF compiled model is the next step (see
`IMPLEMENTATION_STATUS.md`).

## Results — 2026-12-13 (Phase 3)

| Step | Result |
|---|---|
| `dotnet build ApexSolePOS.sln` | **Succeeded — 0 warnings, 0 errors** |
| Unit tests | **136 passed**, 0 failed, 0 skipped (1.8 s) |
| Integration tests | **82 passed**, 0 failed, 0 skipped (15.7 s) |
| **Total** | **218 passed** |

### Desktop check (Phase 3)

The Debug build was run against an empty data folder on a 1024×768 screen, light theme. Checked: all eight
setup steps (business details pre-filled with no shop telephone invented; WhatsApp, NTN/STRN and password
confirmation errors shown inline; network modes disabled with **Soon**; drawer and test buttons disabled without
a printer; same-drive backup warning), **Finish setup** → recovery key shown once with **Open sign-in** enabled
only after confirming → sign-in (Enter, generic error on a wrong password, show/hide, remember username) →
dashboard. After a restart the username was filled in and the password field focused; **Forgot password?** with
the key typed in lower case with spaces set a new password and showed a new key; sign-in with the new password
worked. The database held only password and key hashes, the opening cash balance dated today, the default
warehouse and the expected settings and audit entries; the remembered-username file held only the username.

Defects found and fixed: the application did not start because a `StaticResource` alias in `App.xaml` broke
resource lookup (now set in code; `AppResourcesTests` guards it); the summary showed "PKR 25,000.5" (amounts now
always show two decimals); the "Please correct the highlighted fields" banner stayed after the fields were fixed
(it now clears itself). The Settings, Backup and Change password pages, PIN sign-in on screen and the dark theme
were not checked visually; their logic is covered by the integration tests. Printing and the cash drawer need real
devices.

## Results — 2026-12-13 (Phase 2)

| Step | Result |
|---|---|
| `dotnet build ApexSolePOS.sln` | **Succeeded — 0 warnings, 0 errors** |
| Unit tests | **76 passed**, 0 failed, 0 skipped (3.0 s) |
| Integration tests | **47 passed**, 0 failed, 0 skipped (16.6 s) |
| **Total** | **123 passed** |

### Desktop check (Phase 2)

The Debug build was run against an empty data folder on a 1024×768 screen (smaller than the supported 1366×768):
splash screen with the logo → four-step setup (inline validation shown when the business name was cleared) →
sign-in (logo, branch, developer and support lines) → dashboard maximised, with the sidebar logo, branch, menu
switch, **Soon** badges, backup warning and a complete status bar. Two defects were found and fixed: typed text was
indented twice as far as the placeholder (the text box padding was applied twice), and the caret was placed before
prefilled text instead of selecting it. The dark theme and the other pages could not be checked visually because the
test PC's display switched off; their colours are covered by `ThemeColorTests`.

## Results — 2026-12-13 (Phase 1)

Environment: Windows 11 Pro 22621 (x64), .NET SDK 10.0.102, runtime 10.0.2, Debug configuration.

| Step | Result |
|---|---|
| `dotnet build ApexSolePOS.sln --no-incremental` | **Succeeded — 0 warnings, 0 errors** (warnings are treated as errors) |
| Unit tests | **53 passed**, 0 failed, 0 skipped (7.5 s) |
| Integration tests | **39 passed**, 0 failed, 0 skipped (23.9 s) |
| **Total** | **92 passed** |
| `dotnet publish` Release, win-x64, self-contained, ReadyToRun | Succeeded — 153 MB, 294 files |
| Inno Setup compile | Not run — Inno Setup 6 is not installed on the build PC |

### Desktop smoke test (UI Automation)

The built `ApexSolePOS.exe` was driven through Windows UI Automation against an empty data folder:

1. First-time setup window appeared with the business defaults; setup completed.
2. Sign-in window showed the business name and address from the database.
3. Wrong password → "The username or password is incorrect." shown; correct password → main window.
4. Dashboard, Users, Audit Log, Settings & Backup, Change Password and About each loaded real data
   (audit log showed setup, failed and successful sign-in in Pakistan time; 7 Windows printers detected).
5. **Back up now** created `ApexSolePOS-backup-YYYYMMDD-HHmmss.db` and updated "Last backup".
6. **Sign out** returned to sign-in; closing the window exited the process.
7. Log file: no errors; the only warning was the deliberate wrong password.

Measurements on the development PC:

| Build | Private memory | Working set | Start-up to first window |
|---|---|---|---|
| Debug, after visiting every page | 69 MB | 188 MB | ~6 s (first run, creates DB) |
| Release (published), setup window | 48 MB | — | 7.6 s first run, 5.5 s second run |

A bug found by the smoke test — the dashboard showed the current sign-in as "previous sign-in" — was fixed and is
covered by `Sign_in_reports_the_previous_sign_in_time`.

### Build environment note

On the development PC, drive C: had **0 bytes free**, so NuGet could not extract packages to its default cache.
The build used `build/dev-env.ps1` / `build/dev-env.sh`, which redirect the NuGet cache and temp folders to
`.build-cache/` (git-ignored) on the project drive. The application's default data folder (`C:\ProgramData`) would also
fail on a full C: drive; the smoke tests used `Storage:DataRoot` pointing to E:.

## Adding tests

- Pure rules → unit tests. Anything touching the database, permissions or transactions → integration test with
  `await using var host = await TestHost.CreateAsync();`.
- Every new permission needs a test proving that a role without it is refused by the service.
- Every new append-only table needs a test proving updates/deletes are blocked by EF **and** by the trigger.
