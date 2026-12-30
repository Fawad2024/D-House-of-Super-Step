# Implementation Status

Last updated: 2026-12-27 · Version 1.0.1 · Phases 1–3 complete; Prompts 04–28 (database, users and roles, article-number products, inventory, purchasing and suppliers, point of sale, returns and exchanges, cash and shifts, expenses, accounting and profit, customers and loyalty, promotions, employees and commission, dashboard, reports, branded receipts, labels, optional hardware, Pakistan localization and tax, backup, security, network mode, licensing, help and updates, installer) complete; Prompt 29 audit: see PRODUCTION_READINESS.md

Legend: ✅ done and tested · 🟡 partly done · ⬜ not started

## Phase 1 — Foundation ✅

| Area | Status | Notes |
|---|---|---|
| Solution structure (8 source + 2 test projects), central package versions, warnings-as-errors | ✅ | `ApexSolePOS.sln`, `Directory.Build.props`, `Directory.Packages.props` |
| Domain base types: GUID v7 entities, audit stamping, `IAppendOnly`, `Money` rounding/allocation | ✅ | |
| SQLite persistence: DbContext, configurations, `InitialFoundation` migration, WAL, UTC converter | ✅ | Auto-migrates at start |
| Append-only audit log with database triggers | ✅ | |
| Users, roles (Administrator/Manager/Cashier), permissions, service-level authorization | ✅ | |
| PBKDF2 password hashing, lockout, forced change of temporary passwords, automatic rehash | ✅ | |
| First-run setup (business profile + first administrator) | ✅ | No default credentials |
| Business profile settings | ✅ | |
| Database backup (online, verified) | ✅ | In-app **restore** not yet (manual procedure in user guide) |
| Dashboard (real system status), Users, Audit Log, Settings & Backup, Change Password, About pages | ✅ | Redesigned in Phase 2 (Settings and Backup split; About became Help and Support) |
| Branding: official logo in all windows, generated app icon, brand colour theme | ✅ | |
| Serilog file logging, global exception handling, single-instance guard | ✅ | |
| Installed Windows printer detection | ✅ | Printing itself comes with receipts |
| API host foundation (`/health`, `/api/version`, localhost only) | 🟡 | No auth/business endpoints yet — by design |
| Reporting project | 🟡 | Phase 2 added `BrandLogo` (embedded official logo, aspect-preserving sizing); renderers come later |
| Inno Setup script + publish script | ✅ | Compiled and tested with a test copy (Prompt 28); real setup file not yet tried on a clean Windows |
| Documentation set | ✅ | `README.md`, `AGENTS.md`, `docs/*` |
| Automated tests | ✅ | 92 tests at the end of Phase 1 (123 after Phase 2, see `TESTING.md`) |

### Known limitations / follow-ups from Phase 1

- Start-up takes about 5–7 s on the development PC (fresh files, cold disk). Phase 2 added a splash screen;
  start-up profiling (EF compiled model, skipping the migration lock when nothing is pending) is still planned.
- Permission changes apply at the next sign-in (session snapshot).
- The database file is not encrypted (see `SECURITY.md`).
- ~~Money aggregation strategy for SQLite~~: settled in Prompt 04 (integer minor units, see `DATABASE.md`).

## Phase 2 — Branding and user experience ✅

| Area | Status | Notes |
|---|---|---|
| Official logo on sign-in, first-run setup, sidebar, dashboard, Help and Support (About), splash screen, installer wizard | ✅ | Scaled only (`Stretch="Uniform"`), never cropped, stretched or recoloured |
| Official logo for receipts, A4 invoices, reports, customer display | 🟡 | Those outputs do not exist yet. `Apex.SolePOS.Reporting.Branding.BrandLogo` supplies the unchanged JPEG and `FitWithin()` sizing they must use |
| Application icon from the logo's symbol | ✅ | `Assets/Icons/app.ico` (16–256 px) and `app-256.png`; made from the new logo on 2026-12-25 |
| Brand assets generator (icon, splash, installer bitmaps at 100/150/200 % DPI) | ✅ | `build/New-BrandAssets.ps1` |
| Colour themes: light (default) and dark, specified brand colours, WCAG AA contrast | ✅ | `Themes/Colors.Light.xaml`, `Colors.Dark.xaml`; checked by `ThemeColorTests` |
| Reusable styles: buttons (primary, secondary, subtle, danger, link, icon), inputs with placeholder, hint and inline error, searchable drop-down, data grid, cards, banners, empty states, loading bar, tooltips | ✅ | `Themes/Controls.xaml`, `Controls/*` |
| Simple and Advanced menus in the specified order; switch with the sidebar toggle or Ctrl+Shift+M | ✅ | `Application/Navigation/NavigationCatalog.cs` |
| New permission `navigation.advanced` (Administrator, Manager); preference saved per user; services refuse the advanced menu without it | ✅ | One-time grant to existing databases |
| Modules of later phases shown disabled with a **Soon** badge and tooltip | ✅ | Not clickable, no placeholder pages |
| Status bar: user, branch, database connection, date and time, version, last backup | ✅ | Database checked every minute; backup warning after 7 days |
| Branch name in the business profile (default "Main Branch") | ✅ | Migration `UserPreferencesAndBranch` |
| Keyboard shortcuts (Ctrl+1…9, Ctrl+F, F1, F5, Ctrl+Shift+M/T/P/L), auto-focus of the main field, Enter/Esc behaviour | ✅ | Listed on the Help page |
| Unsaved drafts kept while moving between pages; confirmation before sign-out or close with unsaved changes | ✅ | Passwords are never kept |
| Confirmations for deactivate, role change, password reset; plain-language errors (disk full, database busy, access denied) | ✅ | `Services/UserMessages.cs` |
| Help and Support: developer, Software Support WhatsApp 0371 2218055, WhatsApp button (opens only on click, sends nothing), shortcuts, log folder | ✅ | |
| Separate Backup and Restore page | ✅ | Restore remains a guided manual procedure |
| Visual check | 🟡 | Setup, sign-in and dashboard checked on a 1024×768 screen. The dark theme and the other pages were not checked visually (the test PC's display went off); 1366×768 and 1920×1080 were not available |

### Known limitations / follow-ups from Phase 2

- Menu labels that are long ("Returns and Exchanges", "Categories and Brands") are shortened with "…" next to
  the **Soon** badge; the full name is in the tooltip. They fit once the badge disappears.
- Touch use works (large targets) but was not tested on a touch screen.
- Inno Setup was not available, so the installer images were not checked in a compiled installer.

## Phase 3 — First-run setup and sign-in ✅

| Area | Status | Notes |
|---|---|---|
| Eight-step setup wizard: Welcome, Installation, Business, Administrator, Opening setup, Devices, Backup, Finish | ✅ | `SetupWindow` / `SetupViewModel`; each step is checked before moving on, and all steps again at Finish |
| Welcome: official logo, software name, developer and developer WhatsApp | ✅ | |
| Installation mode: Standalone PC (default) | ✅ | Saved as `installation.mode` |
| Installation mode: Network client / Network server | 🟡 | Shown disabled with a **Soon** badge; the service refuses them (roadmap phase 15, local network mode) |
| Business information pre-filled (name, address, PKR, Asia/Karachi, developer WhatsApp shown separately) | ✅ | Shop telephone, WhatsApp and e-mail start empty; developer support is never printed on receipts |
| Shop telephone, WhatsApp, e-mail, tax registration status, NTN, STRN, exchange policy, receipt footer, own logo | ✅ | NTN required when registered; STRN only for sales-tax registration; logo PNG/JPEG ≤ 2 MB, official logo by default |
| Administrator: owner name, username, password, confirmation; no default password | ✅ | |
| Opening setup: branch, warehouse, opening cash, optional bank account with opening balance, financial year, invoice prefix | ✅ | Opening balances are append-only (EF check and database triggers) |
| Devices: receipt printer, cash drawer (through the receipt printer), barcode scanner, label printer, test print, open drawer, skip | ✅ | Windows printers only; drawer opens with the ESC/POS pulse command sent RAW |
| Backup: folder (same-drive warning), daily automatic backup time, how many to keep | ✅ | Runs while the program is open; a missed time runs at the next start; failures are audited and retried |
| Finish: validate, create everything in one transaction, show the owner recovery key once, then open sign-in | ✅ | "Open sign-in" is enabled only after the owner confirms the key was written down |
| Sign-in: logo, shop name, username, password, show/hide, Caps Lock warning, remember username only, Enter to sign in | ✅ | Only the username is stored (`%LOCALAPPDATA%\ApexSolePOS\sign-in.json`) |
| Optional 6-digit PIN sign-in for staff | ✅ | Off by default (Settings); never for roles that manage users or settings; set with the current password; removed when an administrator resets the password |
| Change password, plus PIN and recovery-key management on the same page | ✅ | |
| Clear, generic authentication errors; lockout after 5 failed attempts (password, PIN and recovery share the counter) | ✅ | |
| Owner recovery with a single-use recovery key | ✅ | No master password or developer backdoor; see `SECURITY.md` |
| Settings: all business fields, logo, devices, PIN sign-in switch; Backup page: automatic schedule | ✅ | |
| Visual check of the wizard, sign-in and recovery | ✅ | 1024×768, light theme; see `TESTING.md` |

### Known limitations / follow-ups from Phase 3

- The cash drawer and printer tests need real devices; they were checked only to the point of "no printer
  installed". Label printing itself arrives with the catalogue (barcode labels).
- Automatic backups run only while the program is open (no Windows service or scheduled task).
- Bank accounts beyond the opening one, and opening stock, come with the finance and inventory phases.

## Prompt 04 — Complete database architecture ✅

Database and user-management foundation for all later modules. The tables exist with their keys, constraints and
integrity rules. The screens and services that fill them arrive in their own phases (no placeholder pages, no
fictional data).

| Area | Status | Notes |
|---|---|---|
| 91 tables: organization (Organization, Branch, Warehouse, Counter, Terminal, BusinessSetting, AppSetting, DocumentSequence), security (User, Role, Permission, UserRole, RolePermission, UserBranch, LoginHistory, AuditLog, UserSession), catalogue, inventory, sales, purchasing, customers, accounting, employees, system | ✅ | Domain entities with their own validation; full list in `DATABASE_SCHEMA.md` (generated, checked by a test) |
| Article numbers: text, leading zeros kept, alphanumeric, display form preserved, duplicates found after normalization, unique per organization, indexed search | ✅ | `ArticleNumber`, `Products.NormalizedArticleNumber` |
| Variants under one article; generated SKU; optional, unique barcodes with check-digit validation; supplier article references separate | ✅ | `ProductVariants`, `Sku`, `ProductBarcodes`, `SupplierProductReferences` |
| Exact money on SQLite (integer minor units) and PostgreSQL (`numeric`) | ✅ | `MinorUnitsConverter`; values that cannot be stored exactly are refused |
| Foreign keys everywhere, unique document numbers and idempotency keys, unique variant combinations | ✅ | |
| Immutable posted records: append-only ledgers, posted documents and their lines locked, journal must balance | ✅ | EF guard plus database triggers on both providers; corrections by reversal |
| Concurrency tokens (`Version`) and safe document numbering | ✅ | |
| Soft deletion for master data only; CreatedAt/UpdatedAt and CreatedBy/UpdatedBy | ✅ | |
| SQLite: foreign keys, WAL, synchronous FULL, 30 s busy timeout | ✅ | `SqlitePragmaInterceptor`, `DatabaseInitializer` |
| PostgreSQL provider with its own migrations | ✅ | `Apex.SolePOS.Persistence.PostgreSql`; the API can select it (`Database:Provider`). Not yet used by the desktop |
| Upgrade of existing shop databases | ✅ | Business profile → organization and main branch, user roles → `UserRoles`, users → main branch, exact amount conversion; automatic copy before the upgrade; forward-only |
| Users with several roles and branches; sign-in history; sessions | ✅ | Permissions are the union of the roles; every sign-in attempt in `LoginHistories`; sessions in `UserSessions` |
| Backup history | ✅ | Every manual, automatic and pre-upgrade backup with size and SHA-256 |
| Migration and integrity tests | ✅ | See `TESTING.md` |
| Schema documentation | ✅ | `DATABASE.md` (rules) and `DATABASE_SCHEMA.md` (every table and column) |

### Known limitations / follow-ups from Prompt 04

- The PostgreSQL tests against a real server were not run here (no test server; set `APEX_TEST_POSTGRES` to run
  them). The offline tests check the PostgreSQL migrations and SQL.
- Building the larger EF model adds to start-up (about 1.8 s once EF Core is JIT-compiled; more on a cold start).
  An EF compiled model for SQLite is the planned remedy (phase 14, start-up performance).
- ~~The user-management screens still assign one role per user.~~ Done in Prompt 05 (several roles, branch and
  counter per user).
- Database upgrades are forward-only; going back means restoring the copy in `Data\UpgradeBackups`.

## Prompt 05 — Complete user management and role-based access control ✅

| Area | Status | Notes |
|---|---|---|
| Eight built-in roles: Owner, Administrator, Manager, Cashier, Inventory Manager, Purchase Officer, Accountant, Auditor | ✅ | `SystemRoles`; the person who set up the shop is the Owner (also on upgraded databases) |
| 51 permissions (52 since Prompt 06) in six categories (Dashboard, Sales, Inventory, Purchasing, Accounts, Administration) | ✅ | `Permissions.Definitions`; codes are stored and never renamed. Permissions for later modules are defined now so roles can be prepared; each module enforces its own when it arrives |
| Cashier defaults: new sale, hold/resume, authorised exchanges, view available stock. Never: purchase cost, gross/net profit, balances, owner capital, confidential expenses, salaries | ✅ | Article search, receiving payment and printing receipts are part of "Create sale" (phase 7) |
| Users: create, edit name/username, enable/disable, reset password, ask for a new password, remove PIN, unlock, several roles, branch and counter, link or create the employee record | ✅ | `UserManagementService`; accounts are never deleted, history is kept |
| Last sign-in, sign-in history, activity, open sessions, end one session or all | ✅ | Users page tabs; activity needs "View audit logs" |
| Custom roles: create (optionally copying a role), rename, describe, delete when unused | ✅ | `RoleManagementService` |
| Graphical permission editor with grouped check boxes, group tick boxes (all / some / none), search and "show only allowed" | ✅ | Users and Permissions → Roles and permissions |
| No privilege escalation | ✅ | Nobody gives a role or permission they lack, manages an account with more access, edits a role they hold (except the Owner), or touches the Owner role or an owner without being one; the last active owner cannot be disabled |
| Sessions end when access changes | ✅ | Roles, branches, status, password or a role's permissions change → `AccessChanged`; the desktop checks every 15 s and the services check the database on every protected change |
| Manager approval with re-authentication | ✅ | `ManagerApprovalService`; append-only `ManagerApprovals` records requester and approver (user and employee). Used today to unlock a locked account at the sign-in screen; ready for discounts, refunds and other restricted actions in later phases |
| Rate limiting, lockout, session expiry, automatic screen lock | ✅ | 10 failures in 10 minutes pause sign-in on a computer; 5 lock an account; sessions end after 12 h (1–24); the screen locks after 5 min without use (1–120), Ctrl+L locks at once |
| Optional quick cashier PIN, hashed like passwords | ✅ | Never for anyone who can manage users, roles, permissions, settings or restore backups; never accepted for approvals |
| API: bearer-token sign-in, permissions enforced by the same services, 401/403 answers, tokens end with the session | ✅ | `Apex.SolePOS.Api`; only the token's SHA-256 is stored; idle API sessions end after 30 minutes |
| Offline with SQLite | ✅ | Everything above runs on the local database file |
| Authorization tests | ✅ | 37 more tests than after Prompt 04 (services, API in memory, domain); see `TESTING.md` |

### Known limitations / follow-ups from Prompt 05

- Sales, inventory, purchasing and accounts permissions are enforced as their modules arrive (no placeholder
  screens). Manager approval is wired to account unlocking now and to discounts, price overrides and refunds with
  the point of sale (phase 7).
- The screen lock covers this application only, not Windows. Idle time counts input inside the application window.
- "Ask a manager to unlock" appears after a locked-out attempt; the manager's password is checked by the same rate
  limits as sign-in.
- The API listens on localhost only until HTTPS is configured in the local-network phase.

## Prompt 06 — Article-number-based products (Phase 4) ✅

| Area | Status | Notes |
|---|---|---|
| Article number is the identifier staff use; SKU, IDs and barcodes are optional for them | ✅ | Leading zeros kept (`00125` ≠ `125`); uniqueness ignores case, spaces and dash style (`lad-001` = `LAD-001`) |
| Add Article form: article number, name, category, purchase cost, retail price; "More details" for brand, supplier, supplier's article number, material, gender, season, collection, wholesale and lowest selling price, reorder level, notes, photos | ✅ | Brands, suppliers, materials, seasons and collections are picked or typed (new names are created) |
| 16 footwear categories (Ladies Shoes … Accessories); owner adds, renames, orders and switches off categories and brands | ✅ | Seeded once at setup and on upgrade (`catalog.default_categories_applied`); new permission `inventory.manage_categories` |
| Variants: colours × sizes × optional widths, created in bulk (ranges like 36-41, half sizes, labels) | ✅ | Size systems EU, UK, US, Kids, Custom, Free Size; sizes are text (37.5, 10K, XL) |
| Automatic readable SKUs `1056-BLK-36`, `1056-BEI-37H`, `1056-BLK-38-W` with collision suffixes `-2`, `-3` | ✅ | Checked against the database and the batch; retried on a concurrent clash |
| Barcodes optional: manufacturer EAN-13 / UPC-A / EAN-8 (check digit verified) or generated internal Code 128 (= SKU) | ✅ | Unique across the shop; Code 128 encoder (`Code128`) with on-screen label preview |
| Product list: thumbnail, article number first and prominent, name, category, brand, sizes, colours, total stock, retail price (range), status; cost only for "View purchase costs" | ✅ | 50 per page, paged; thumbnails (≤ 64 KB) stored apart from photos so lists stay light |
| Article search: exact article first, then SKU/barcode, starts-with, contains, supplier's number, name | ✅ | Enter or a scanner opens an exact match; F3 opens Products with the search box from any page |
| Duplicate an article (sizes, colours, prices, photos; no stock, barcodes or history) | ✅ | |
| Bulk retail price and cost changes (set to, ± amount, ± %) with price history | ✅ | All-or-nothing, never below an article's lowest selling price; costs need "View purchase costs" |
| Photos: up to 8 per article, resized to ≤ 1600 px JPEG under 1 MB, main photo shown in lists | ✅ | |
| Price change history and stock movement history per article | ✅ | Costs hidden without "View purchase costs" |
| Activation and deactivation | ✅ | Inactive articles are filtered out of the normal list |
| Excel: template (instructions, category list), import with preview and row-by-row errors, duplicate detection (in the file and in the system), export (one row per size and colour) | ✅ | ClosedXML; only complete articles are imported, existing articles are never changed by an import |
| Stock matrix (colours × sizes) with available / low / out-of-stock / not made, row and size totals | ✅ | Per warehouse when there are several |
| Opening stock entered in the matrix and posted as a stock adjustment (`ADJ-000001`) with ledger rows and balances in one transaction | ✅ | Adds to stock, never overwrites; needs "Approve stock adjustments" or a manager's approval with password |
| Default stock location | ✅ | Setup creates it; shops set up before that get "Main Store" once at start, so opening stock always has a place |
| Tests | ✅ | 17 integration tests (products, stock, import/export) and 58 unit test cases (sizes, SKUs, Code 128, barcodes, pricing); the pages were also checked on screen (see `TESTING.md`) |

### Known limitations / follow-ups from Prompt 06

- Barcode labels are previewed on screen; printing labels comes with the printing work of the point of sale (phase 7). (Done in Prompt 20.)
- Stock changes other than opening stock (adjustments, transfers, counts) and low-stock alerts are phase 5 (done in Prompt 07).
- Purchase costs set here are the starting cost; weighted average cost from goods receipts is phase 6.
- The Excel export lists each article's sizes and colours from its details; very large catalogues (10,000+ articles)
  export in tens of seconds on a 4 GB computer.

## Prompt 07 — Inventory and stock management (Phase 5) ✅

| Area | Status | Notes |
|---|---|---|
| Stock balance per branch, location (warehouse), article, size and colour, by kind: good, damaged, on the way (in transit) | ✅ | One `InventoryBalances` row per variant and location; in-transit pieces are held on the destination and do not count as its stock |
| Pairs for footwear, pieces for accessories (`Products.Unit`) | ✅ | "Counted in" on the article form; Excel columns `Unit` and `Maximum stock` (added at the end of the sheet, so older templates still import) |
| Movements: opening stock, purchase receipt, sale, sale return, supplier return, damaged, damaged written off / repaired, missing, found, sample, correction, location transfer (out/in), branch transfer (out/in), count correction | ✅ | Sales, purchase receipts and supplier returns are posted by the stock engine (`InventoryPoster`) and tested; their screens come with the point of sale (phase 7) and purchasing (phase 6) |
| Immutable stock ledger (`InventoryTransactions`): transaction ID, UTC time, branch, article, variant, colour, size, kind of stock, quantity, unit cost, value, movement type, from/to location, document, user, approver, reason | ✅ | Append-only triggers on SQLite and PostgreSQL; posted adjustment, transfer and count documents and their lines are locked |
| Moving weighted-average cost per variant and location | ✅ | Value-based (the last piece out takes the remaining value, so value never drifts); a sale line keeps its cost; a sale return comes back at the sale's original cost |
| Negative stock refused by default | ✅ | Checked inside the posting transaction; balances carry a version number, so two tills cannot sell the same last pair |
| Accounting impact | ✅ | Every value change posts a balanced journal (`JV-`): Inventory 1300, Goods in transit 1310, Opening balance equity 3900, Stock adjustments 5200 (seeded as reference data at setup and on upgrade) |
| Stock screen: search by article number, thumbnail, size × colour grid (available / reserved / damaged / total), per-location table, retail price, average cost and value for "View purchase costs", stock history | ✅ | Paged list (50 per page) with location and status filters |
| Stock adjustments: location, reason, article, sizes and colours, quantities, approval | ✅ | People with "Approve stock adjustments" post at once; others send it for approval, a manager approves or rejects with a reason |
| Physical stock counts: count sheet for a location / category / brand / article, manual search, barcode or item-code scanning (+1), counted vs system, differences, submit, send back, approve and post | ✅ | One open count per location; approving posts `CNT-` corrections with their journal |
| Transfers: Draft → Approved (reserved) → Dispatched (on the way) → Received → Completed, between locations and between branches | ✅ | Short receipts stay "Received" until a manager completes them, writing off the missing pieces; cancel only before dispatch |
| Stock locations: add, rename, main location, switch off (only when empty) | ✅ | New permission `inventory.manage_locations` |
| Alerts: low stock, out of stock, slow-moving, dead stock, overstock, missing sizes, reorder suggestions | ✅ | Slow/dead days are chosen on screen (default 45/90); overstock uses the article's maximum stock per size |
| Reports: article-wise, size-wise, colour-wise, location stock, movement history, inventory valuation, damaged stock, dead stock, stock ageing, reorder, reconciliation; Excel export | ✅ | Valuation and reconciliation need "View purchase costs"; export needs "Export data" |
| Reconciliation: ledger = balances (quantity and value per kind of stock); Inventory account = stock value; Goods in transit account = value on the way | ✅ | `StockReportService.ReconcileAsync` |
| New permission `inventory.approve_transfer` | ✅ | Managers and inventory managers have it |
| Tests | ✅ | 14 integration tests (`InventoryManagementTests` incl. upgrading a database that already has stock, with the missing accounts entries of its opening stock; product unit/maximum in `StockAndImportTests`) incl. 20 parallel sales of the last 10 pairs, version conflicts and ledger/balance/account reconciliation; 8 unit tests (`InventoryRulesTests`); every page was checked on screen (see `TESTING.md`) |

### Known limitations / follow-ups from Prompt 07

- Opening stock entered before this version had no accounts entry: at start-up each one gets it once (Inventory
  against Opening balance equity, dated the day the stock was entered, with an audit entry). If that month's accounts
  are closed, nothing is posted, a warning is logged and the reconciliation shows the difference.
- Opening stock entered from the Products page is not listed under Stock Adjustments, although it takes an ADJ number,
  so the list there can start at ADJ-000002.
- Branches are created by setup only; a screen to add branches comes with multi-branch (phase 16). Branch transfers
  work as soon as a second branch exists.
- Reserved stock is used by transfers today; the point of sale will use it for held sales.
- Sales have no screen yet (phases 7–8); the stock engine already posts them. Purchase receipts and supplier returns got their screens in Prompt 08.

## Prompt 08 — Purchase entry and supplier accounts (Phase 6) ✅

| Area | Status | Notes |
|---|---|---|
| Supplier profile: name, company, contact person, phone, WhatsApp, address, email, opening balance, credit limit, payment terms, NTN, STRN, notes, active | ✅ | Automatic codes `S0001…`; duplicate names refused; the opening balance is entered once (owed or advance) and posts Opening balance equity 3900 against Suppliers 2000 |
| Direct purchase (default): supplier, location, date, supplier bill no., due date, article search, size × colour matrix with price each and optional new retail price, discount, freight, tax, total, amount paid, payment method and reference, outstanding | ✅ | One transaction: goods receipt `GRN-` (stock in), supplier bill `PI-`, optional payment `SP-`, cost/retail price updates with price history, journals and supplier ledger rows. Cash purchase = paid in full; credit purchase = nothing or part paid |
| Create a new article without leaving the purchase | ✅ | The article form (shared with Products) opens on the purchase tab; after saving, the article opens in the size matrix |
| Rapid quantity entry with the size matrix (e.g. 1056 Black 36–40 = 5/10/15/10/5 = 45 pairs) | ✅ | The same matrix as stock adjustments and transfers, with price per article and a value column |
| Landed cost: discount, freight and tax are spread over the lines by value (by pieces when every price is zero) | ✅ | `GoodsReceiptLine.LandedCost`; the moving average cost of each size/colour uses the landed cost |
| Purchase orders: draft, approve, cancel (drafts), close (remaining pieces no longer expected) | ✅ | `PO-`; closing is recorded in the append-only `PurchaseOrderClosures` |
| Goods receiving against an order, in parts, with discount/freight/tax and delivery note | ✅ | Over-receiving is refused; prices come from the order |
| Supplier bill for received goods (one or more receipts) | ✅ | `PurchaseInvoiceReceipts` (unique receipt) means a receipt is billed once; the bill posts Goods received not billed 2150 against Suppliers 2000, the difference to Purchase price differences 5100. **Stock is only ever added by goods receipts, so receiving and billing cannot add stock twice** |
| Duplicate supplier invoice detection | ✅ | Bill numbers are compared by letters and digits only ("INV-0042" = "inv 0042") per supplier |
| Supplier payments: partial, on account or for one bill, advances (paying more than owed), idempotent | ✅ | Cash, bank transfer, cheque, JazzCash, Easypaisa (seeded reference data with their accounts 1000/1100/1120); reference required for non-cash |
| Purchase returns (debit/credit notes) | ✅ | `PR-`; the supplier credits the last price paid to them (or a typed price for people who may see costs); stock leaves at average cost, the difference goes to 5100 |
| Supplier ledger (append-only `SupplierLedgerEntries`), totals (purchases, payments, returns, outstanding, advances), statement with running balance, payment history, open bills with due dates, ageing (not due, 1–30, 31–60, 61–90, over 90) | ✅ | Payments and returns tied to a bill settle that bill first, the rest the oldest due date first; reconciliation of the supplier ledgers with account 2000 |
| Printable A4 purchase invoice, supplier payment voucher (amount in words) and supplier statement | ✅ | Windows print dialog (any printer or "Microsoft Print to PDF"), business logo scaled without cropping |
| Permissions | ✅ | New `purchasing.view` and `purchasing.manage_suppliers`; amounts need "View supplier cost" (or "Supplier payment" for balances) |
| Screens | ✅ | **Purchases** (New purchase, Purchases, Purchase orders, Supplier bills, Returns to supplier) in both menus; **Suppliers** (list, profile, account, payments, ageing) in the advanced menu |
| Tests | ✅ | 5 integration tests (`PurchasingTests`): purchase costs and landed cost, accounts, inventory quantities, duplicate bills, rollback, partial receiving and billing, closing and cancelling orders, opening balance, credit limit, payments, vouchers, returns, advances, statement balances, ageing, permissions by role; unit tests for amounts in words and the menu entries |

### Known limitations / follow-ups from Prompt 08

- Posted purchases, receipts, bills, payments and returns cannot be changed or deleted; corrections are made with a
  return (goods) or a further payment / opening entry (money). A "reverse payment" entry is not offered yet.
- Supplier reports in the Reports page (purchases by supplier, by article) and Excel export of the supplier ledger
  come with reports and analytics (phase 11); the statement and ageing can be printed or seen on the Suppliers page.
- Freight on a supplier bill entered later (after the goods were received) goes to Purchase price differences, not
  into the stock cost: enter freight with the goods receipt to include it in the landed cost.

## Prompt 09 — Point of sale (Phase 7) ✅

| Area | Status | Notes |
|---|---|---|
| Article search: the article box has the focus when the till opens; Enter searches | ✅ | An exact article number, barcode, item code (SKU) or supplier's article number shows the article at once (a barcode or item code also picks its size and colour); part of a number or name gives a short list to choose from (arrow keys + Enter) |
| Article panel: photo, article number, name, brand, price, available sizes and colours with the pieces left, quantity, Add to bill | ✅ | Stock is what is in the till's location less reserved pieces; sold-out sizes and colours are shown greyed out and cannot be chosen; a single colour or size is chosen automatically. Purchase cost is never sent to the till |
| Bill: article, name, size/colour, quantity (− / +), price, item discount, line total, remove; subtotal, discount, sales tax (when the article has a tax category), total | ✅ | The same size and colour added again increases its quantity; more than in stock is refused |
| Payment: cash, debit card, credit card, bank transfer, Easypaisa, JazzCash, Raast, customer credit, gift card, split payment | ✅ | Change is worked out automatically (only cash can be more than the bill). Cards, wallets and transfers are recorded by hand (no provider is integrated); a reference that looks like a card number (12+ digits) is refused — only the slip or approval number is kept. Each way of paying says whether it is offered at the till, for suppliers or both (cheque: suppliers only; cards, gift cards and customer credit: till only) |
| Walk-in customer by default; choose or register a customer (F3) | ✅ | Name, phone (duplicates refused), automatic code `C0001…`; a credit limit needs the new permission "Set customer credit limits" |
| Credit sale and partial payment | ✅ | The unpaid part goes on the chosen customer's account (Customers 1200) only within their credit limit (balance = credit taken − payments received) |
| Retail and wholesale prices | ✅ | The Wholesale switch uses the article's wholesale price (retail when none); the price is checked again when the sale is completed |
| Discounts: fixed or percentage, per item and on the whole bill; manager-approved override | ✅ | The bill discount is spread over the items by value (`SaleLines.BillDiscountShare`). A person with "Apply discount" gives up to the shop's limit (Settings → Till, default 10 % of the bill) alone; below an article's minimum price, above the limit, or without that permission a manager approves with username and password at the till; "Approve large discounts" (new) needs nobody. The approval is stored with the sale (`Sales.DiscountApprovalId`) |
| Hold bill (F5), resume (F6), several held bills, throw a held bill away | ✅ | Held pieces are reserved so nobody else sells them; resuming brings today's prices back and names items that changed or are no longer sold. Throwing away needs "Cancel draft sale" or a manager |
| Cancel the bill on the screen | ✅ | Needs "Cancel draft sale" or a manager's approval; recorded in the audit log (nothing was saved, so nothing else changes) |
| Price check (F7) | ✅ | Every size and colour with retail and wholesale price and stock; "Sell this article" puts it on the till |
| Receipt: 80 mm, printed straight to the receipt printer from Settings (no dialog), or with the Windows print dialog when none is chosen; reprint (F9) | ✅ | Settings → Till: offer a Print button after each sale (default), print every receipt, or never. The cashier prints their own receipt within 15 minutes; later copies need "Reprint invoice" and say REPRINT; every reprint is in the audit log. The cash drawer opens for cash sales when it is connected |
| Sale history | ✅ | New page (advanced menu, and the Sales history button on the till). Without "View all sales" (new) a person sees only their own sales of today; cost and profit only with "View profit" or "View gross profit". Search by invoice or customer; print a receipt again |
| Shortcuts F2–F10, Esc | ✅ | Handled by the till page before the main window, so on the till F3 chooses the customer and F5 holds the bill; listed on the Help page |
| Hardware independence | ✅ | No scanner, drawer, printer, touchscreen or internet is needed; a sale completes without printing |
| Transaction safety | ✅ | One database transaction: invoice (`Sales`, number with the branch's invoice prefix), items with their **historical cost** (average cost at the moment of sale), payments, stock out through the stock ledger, gift card redemption, journal entry (payments / Sales 4000; tax to Sales tax payable 2200; Cost of goods sold 5000 / Inventory 1300) and audit entry. Validated first: permissions, prices, discount rule, stock, payment totals, credit limit, gift card balance |
| Idempotent sale IDs | ✅ | The till creates a key when the bill starts; completing it again (double click, retry after an error, printer failure) returns the first sale (`Sales.IdempotencyKey` is unique) |
| After the sale | ✅ | Invoice number and change shown, receipt printed when set, bill cleared, focus back on the article box. A printer error never touches the saved sale: the message says the sale is saved and F9 prints it |
| Permissions | ✅ | New `sales.discount_override`, `sales.credit_limit`, `sales.view_all` (59 permissions); the Cashier role keeps new sale, hold, resume and exchange |
| Database | ✅ | Migrations `PointOfSale` + `PointOfSaleTriggers` (SQLite) and `PointOfSale` (PostgreSQL): `Sales.PriceLevel`, `Sales.DiscountApprovalId`, `SaleLines.BillDiscountShare` (with the net-amount check), `PaymentMethods.UsedFor`; accounts 1200, 2200, 2300, 4000, 5000 and the new ways of paying are added at start-up |
| Tests | ✅ | 14 integration tests (`SalesTests`): article lookup, cash with change and idempotent retry, refused sales change nothing, split payment accounts, item and bill discounts with approval and limit, wholesale and tax, credit and partial payment within the limit, gift cards, held bills with reservations, resumed prices, receipt and reprint rules, history visibility and profit, permissions, payment method uses; unit tests for the sale arithmetic, card-number detection, the till's discount parsing and the menu |

### Known limitations / follow-ups from Prompt 09

- ~~Exchange shortcut~~: done in Prompt 10 (the till's "Return or exchange" button).
- ~~Selling gift cards and receiving customer payments~~: done in Prompt 13.
- Cash sessions (opening float, day close) are not required to sell yet; they come with the cash book (phase 10).
- Digital payments (cards, Easypaisa, JazzCash, Raast) are recorded by hand: there is no verified provider
  integration.

## Prompt 10 — Returns and exchanges (Phase 8) ✅

| Area | Status | Notes |
|---|---|---|
| Find the original sale | ✅ | One box for the invoice number (`DH-000012`, `dh-000012` or just `12`), the **receipt barcode** (every sale receipt now ends with a Code 128 barcode of its invoice number), an article number, the customer's phone (any spacing) or name; optional sold-from / sold-to dates. One match opens at once; several are listed newest first with the pieces already returned |
| Full and partial return | ✅ | Per item: − / + / All pieces, condition (good, damaged or worn, faulty) and reason (common reasons offered, any text allowed). The value of the pieces is their share of what the customer really paid (item and bill discounts included, the last pieces take exactly what is left, rounded to the paisa) |
| Item condition and stock | ✅ | Good pieces go back into saleable stock of the counter's location; damaged and faulty pieces go to the **damaged stock** of the location chosen in Settings → Returns (default: the counter's own location, damaged state), never back on sale. Both at the **original cost of the sale** |
| Refund method | ✅ | Cash, card reversal, bank transfer, Easypaisa / JazzCash / Raast, or **customer credit** (on the customer's account, used at the till like any credit; a walk-in sale asks whose account). A transaction number is asked where the way of paying requires it; a card number is refused |
| Manager approval | ✅ | Beyond the shop's refund or exchange period, or a refund above the approval amount, someone with the new permission "Approve refunds" (Owner, Administrator, Manager) approves with username and password; the approval is stored with the return |
| Return policy validation, configurable | ✅ | Settings → Returns and exchanges: refund period, exchange period (days; **empty = not set — no period is assumed**), refund approval amount, whether money may be paid back at all (otherwise customer credit or exchange only), and where damaged returns go |
| Return receipt, refund history, reports | ✅ | 80 mm return or exchange receipt (original invoice, items and condition, refund or difference, approver, signature line, barcode); printed per the till's receipt setting; reprints marked REPRINT and audited. "Refund history" tab: returns and exchanges with totals of money paid back, credit given, value exchanged, return rate (pieces back ÷ pieces sold), cost of pieces back (with cost permission), and totals by reason, condition, way of paying back and article. A person without "View all sales" sees only their own returns of today |
| Exchanges | ✅ | Same article other size or colour, or a different article, in one step: the returned value pays for the new items. Equal value: no money; dearer: the customer pays the difference (any way of paying at the till, change worked out); cheaper: the difference is paid back or put on the customer's account. Stock available is shown per size and checked again when posting. The prompt's example (1056 Black 38 → 1056 Black 39, Rs 3,500 / here Rs 4,500) is an automated test and was done on screen |
| The original invoice is never changed | ✅ | A return is its own document (`SaleReturns`, number `SR-000001`); an exchange adds a new sale (`DH-…`, paid partly with "Exchange credit") and an exchange record (`EX-000001`) linking both. Posted returns and their lines are locked by database triggers |
| Accounting adjustment | ✅ | Sales returns 4100 debit with the value less tax; Sales tax payable 2200 debit with the tax; credit Cash / bank / wallet (money back), Customers 1200 (customer credit) or **Exchange credit 2310** (value used by the new sale, which clears it); Inventory 1300 debit / Cost of goods sold 5000 credit at the original cost. All in one transaction with the stock ledger, the documents and the audit entry |
| Prevented | ✅ | More pieces than sold (counted again inside the transaction); duplicate refunds and exchanges (idempotency key on the return; the exchange's new sale key is derived from it); unauthorised refunds (permissions in the service; a cashier may exchange but not refund); refunds above the eligible value (never more than the pieces' share, and money back never more than the money paid less change and earlier money refunds — over the whole exchange chain, so items bought on account and then exchanged are never paid out in cash) |
| Permissions | ✅ | Uses "Process return" (`sales.return`: Owner, Administrator, Manager), "Exchange items" (`sales.exchange`: also Cashier) and "Approve refunds" (`sales.approve_refund`); the menu entry opens with either of the first two |
| Database | ✅ | Migrations `ReturnsAndExchanges` + `ReturnsAndExchangesTriggers` (SQLite) and `ReturnsAndExchanges` (PostgreSQL): return lines get tax, condition, reason, restock flag and stock location; returns get the cashier, refund way of paying and reference, exchange credit, money paid back and approval, with checks (`RefundPaid + ExchangeCredit = RefundTotal`, restock only for good pieces). Accounts 2310 and 4100 and the "Exchange credit" way of paying are added at start-up |
| Tests | ✅ | 10 integration tests (`ReturnsTests`) and 11 unit tests (`ReturnRulesTests`, menu) — see TESTING.md |

### Known limitations / follow-ups from Prompt 10

- Card refunds are recorded by hand (the reversal is done on the card machine); no provider is integrated.
- The shop's own return and exchange periods are not set by default: the owner sets them in Settings when decided.
- Returns of sales made before the shop used this software (no invoice in the system) are not supported; such
  pieces are brought in with a stock adjustment.
- Gift cards are not offered as a refund method (the value goes back as money or customer credit).

## Prompt 11 — Cash management and cashier shifts ✅

- **Shifts per counter**: open by counting the drawer (note by note for the configured values, plus coins/other); one open shift per counter; sales and returns on the counter are attached to its open shift. "Sell only while a shift is open" is on by default (Settings → Cash and shifts); a computer that is not a registered counter sells without a shift.
- **Expected cash** = opening + cash sales (after change) + other cash received + cash added − cash refunds − expenses − petty cash − cash taken out − bank deposits. Sales and refunds are read from their own documents, never typed again.
- **Cash entries** (expense, other cash received, cash added, cash taken out, petty cash, bank deposit) each post one journal entry (unique index on the cash drawer source prevents double posting; idempotency key per entry). Corrections are reversing entries. Owner cash, petty cash and bank deposits always need "Approve cash"; expenses above the limit (default: every expense).
- **Closing**: counted cash vs expected; a difference needs a note and, above the limit (default 0), a manager; shortages/excesses post to 5400. Opening counts that differ from the last closing need a note and are posted too.
- **Hand-over**: the incoming cashier confirms with their own password; the shift closes and theirs opens with the same count.
- **Reports**: current shift / closing report (screen and receipt printer), daily cash collection, payment method summary, cashier performance, cash differences (Cash and Shifts → Cash reports, permission "View cash reports").
- **Permissions**: `sales.shift`, `sales.approve_cash`, `sales.cash_reports`. Electronic cash drawer remains optional and off by default; all cash handling works without hardware.
- Migrations `CashShifts` (both providers) and `CashShiftsTriggers` (SQLite). Tests: `CashShiftTests` (8 integration), `CashRulesTests` (unit).
- Limitations: a branch's first counter is the only one a computer can be linked to from the page.
- Added after the on-screen check: **Use this computer as Counter 1** on Cash and Shifts (`ShiftService.UseThisComputerAsCounterAsync`,
  needs *Manage settings*, audited). Before it, a shop whose computer was renamed or replaced could not open a shift.
  The till warns when it sells outside shifts.

## Prompt 12 — Easy expense management (phase 10, first part) ✅

| Requirement | Status | Where |
|---|---|---|
| Quick Add Expense on the dashboard (people who may enter expenses), with today's and this month's expenses, bills to pay and approvals waiting | ✅ | `DashboardView`, `ExpenseService.GetGlanceAsync` |
| Form: date, category, description, amount, way of paying, paid or unpaid, branch, paid to, reference, receipt, notes. Only amount and category must be filled in | ✅ | `ExpensePanel`, `ExpensesViewModel.Form` |
| The 15 default categories, each with its own account; custom categories | ✅ | `DefaultExpenseCategories`, `ExpenseSetupService` |
| Cash (drawer of the open shift, petty cash, owner's own cash), bank, wallet and cheque expenses; unpaid bills paid later | ✅ | `ExpenseService` |
| Approval above a limit (Settings → Expenses; default 0 = every expense): own permission, on the spot, or waiting list | ✅ | `ExpenseService.ApproveAsync` |
| Reversal with approval; recorded expenses, payments and receipts cannot be changed or deleted (triggers) | ✅ | `Expense.Reversal`, migration `ExpensesTriggers` |
| Receipts (photo or PDF), A4 expense voucher, history of each expense | ✅ | `ReceiptFiles`, `PurchaseDocuments.ExpenseVoucher` |
| Regular expenses that only remind; each due date entered or skipped once (unique index) | ✅ | `RecurringExpense` |
| Monthly budget per category, with use in % | ✅ | `ExpenseBudgetViewModel` |
| Double entry: expense, bill, payment, reversal | ✅ | `ExpensePosting`, ACCOUNTING_RULES §4 |
| Operating expenses, stock, freight, supplier payments, drawings and capital kept apart | ✅ | `OwnerMoneyService`, report "Where the money went" |
| Reports: daily, monthly, yearly, category, way of paying, budget and actual, unpaid, trend, where the money went; Excel | ✅ | `ExpenseReportService` |
| Permissions, including private salaries and confidential categories | ✅ | SECURITY.md |

New permissions: `accounts.manage_expenses`, `accounts.owner_money`. Migrations: `Expenses` (both providers),
`ExpensesTriggers` (SQLite).

### Known limitations / follow-ups from Prompt 12

- The approval limit starts at 0, so every expense needs approval until the owner sets an amount.
- A bill is paid in one payment; part payments are not supported.
- Till expenses entered by a cashier on the Cash page have no category (account 5300); the reports show them on a line
  of their own.
- Bank and wallet payments are recorded by hand; nothing is sent to a bank. Petty cash is checked for enough money,
  bank accounts are not.

## Prompt 13 — Accounting and profit (phase 10 complete; phase 9 mostly) ✅

| Requirement | Status | Where |
|---|---|---|
| Owner's dashboard: today's sales, gross profit, expenses, operating profit; the month's gross and net profit; cash, bank, stock, suppliers, customers | ✅ | `DashboardView`, `DashboardService` |
| Figures hidden without permission: the Accounts page needs *View financial reports* and *View profit*; each group of dashboard figures has its own permission | ✅ | `AccountsAccess`, `DashboardService` |
| Complete chart of accounts; own accounts, renaming, switching off | ✅ | `SystemAccounts`, `ChartOfAccountsService` |
| Automatic balanced entries for sales, split payments, credit, returns, exchanges, purchases, payments, expenses, stock, owner's money, gift cards | ✅ | ACCOUNTING_RULES §4 |
| Loyalty adjustments | ✅ | Since Prompt 14: ACCOUNTING_RULES §4, "Loyalty points" |
| Payment, receipt, contra, journal and opening vouchers; printed voucher; reversal | ✅ | `VoucherService` |
| Customer payments, balances from before, bad debts, statement, ageing | ✅ | `CustomerAccountService` |
| Supplier payments can be taken back; cash payments leave the open drawer | ✅ | `SupplierService` |
| Gift cards: sell, add money, end | ✅ | `GiftCardService` |
| Bank accounts, the account of each way of paying, bank reconciliation | ✅ | `BankService` |
| Financial years and months; closing, opening again, year closing; nothing can be posted in a closed month (also a database trigger) | ✅ | `PeriodService`, `FiscalCalendar` |
| Checks of the books against stock, customers, suppliers, gift cards and unpaid bills | ✅ | `AccountsChecks` |
| Reports: daily, monthly and annual profit, profit and loss, balance sheet, trial balance, cash flow, owner's equity, expense analysis, gross profit by article, size, colour, category and brand, inventory valuation, general ledger, journal, cash book, bank book; Excel | ✅ | `FinancialReportService` |
| Assumptions for the accountant | ✅ | ACCOUNTING_RULES §9 |

No new permission was needed. Migrations: `Accounting` (both providers), `AccountingTriggers` (SQLite).

### Known limitations / follow-ups from Prompt 13

- The accountant has not reviewed the assumptions yet (ACCOUNTING_RULES §9).
- Depreciation and income tax are entered by hand with a journal voucher.
- A shop upgraded from an earlier version may show cash or bank below zero until its opening balances are entered.
- A supplier paid in cash is taken from the drawer only while a shift is open on that computer; otherwise only the books
  change.
- The reports cover the whole shop; a filter by branch comes with multi-branch.
- ~~The Customers page~~: done in Prompt 14.

## Prompt 14 — Customers, loyalty, gift cards and receipt sharing (phase 9 complete) ✅

| Requirement | Status | Where |
|---|---|---|
| Walk-in customer is the default; quick registration at the till, search by phone (any spelling) or name | ✅ | `PointOfSaleViewModel`, `CustomerEntry`, `PhoneNumbers` |
| Profile: customer ID, name, mobile, WhatsApp, e-mail, address, shoe size, membership number, category (Regular, VIP, Wholesale, Staff), credit limit, opening balance, notes, agrees to messages | ✅ | Customers page, `CustomerService` |
| Purchase history, return history, favourite articles and usual size | ✅ | `CustomerService.GetProfileAsync` |
| Statement (screen, A4 print, PDF), ledger, outstanding balance, credit sale, partial payment, credit limit | ✅ | `CustomerAccountService`, `PurchaseDocuments.Statement` |
| Payment reminder: WhatsApp opens with the text, only for a customer who agreed and owes money | ✅ | `CustomerService.PrepareReminderAsync` |
| Points: configurable earning, value, minimum and expiry; used at the till alone or with other ways of paying | ✅ | `LoyaltyService`, `LoyaltyPosting`, `SaleService` |
| Membership levels with discount and points factor; VIP discount (the better one counts, never both) | ✅ | `MembershipLevel`, `MemberBenefit` |
| Returned purchases: earned points taken back, used points given back, also with exchanges | ✅ | `ReturnService`, `SalePoints` |
| Expiry at start-up and by a button, oldest points first; corrections by hand with a reason; history of every change | ✅ | `LoyaltyExpiry`, `LoyaltyTransactions` (append-only) |
| Gift cards: unique codes, issue, partial use, balance history, liability account 2300, no double use | ✅ | `GiftCardService.GetHistoryAsync`, Gift cards tab |
| Receipt as PDF, WhatsApp with a prepared message, optional e-mail through the shop's own mail account | ✅ | `PdfFiles`, `ReceiptSharingService`, `SmtpEmailSender` |
| Nothing is sent without consent or by itself; the screen never says that a WhatsApp message was sent or arrived | ✅ | `ReceiptSharingService.CheckConsent`, `ShareReceiptViewModel` |
| Reports: customer ledger, outstanding balances, purchases by customer, loyalty summary, loyalty history; Excel | ✅ | `CustomerReportService` |

New permissions: `customers.view`, `customers.manage`, `customers.loyalty`. Migrations: `CustomersAndLoyalty` (both
providers), `CustomersAndLoyaltyTriggers` (SQLite).

### Known limitations / follow-ups from Prompt 14

- Points are **off** and no level exists until the owner sets them on Customers → Loyalty.
- WhatsApp cannot attach a file by itself: save the PDF, then attach it in WhatsApp. No WhatsApp Business integration
  exists, so delivery is never reported.
- E-mail was tested with a stand-in for the mail server, not with a real one. "Accepted by the mail server" does not mean
  that it arrived. Servers that only accept a connection encrypted from the start (port 465) are not supported; use 587.
- The mail password is encrypted for this computer: after moving to another PC it must be typed again.
- Discounts for members apply to the retail price list, not to wholesale bills.
- The PDF is a picture of the printed paper, so its text cannot be searched or copied.

## Prompt 15 — Promotions and seasonal sales ✅

| Requirement | Status | Where |
|---|---|---|
| All 14 kinds of offer: percentage, fixed amount, articles, category, brand, size clearance, colour clearance, buy one get one, buy two, bundle, minimum bill, membership, coupon, wholesale | ✅ | `PromotionType`, `PromotionEngine`, `PromotionRules` |
| Seven seasonal collections to start, own names, articles in several collections | ✅ | `DefaultCollections`, `CollectionArticle`, Promotions → Collections |
| Conditions: first and last day, articles, categories, brands, collections, colours, sizes, fewest pieces, least amount, members or customer category, limit of bills in all and per customer, priority, combining rules | ✅ | `PromotionTerms`, `PromotionRule.IsOpenFor` |
| Eligible offers found by themselves while billing | ✅ | `BillCalculator` (the same calculation at the till and when the sale is posted) |
| The discount is clear to the cashier: under each item, in the totals by name, and a list of today's offers with why one does not count; an offer can be taken off a bill | ✅ | `PointOfSaleViewModel`, Discount (F4) |
| No sale below the lowest price without a manager, also through an offer or the membership discount; an offer may be approved once by someone with "Approve large discounts" | ✅ | `SaleService.DiscountApprovalAsync`, `PromotionTerms.BelowMinimumApproved` |
| Discounts spread over the sale lines exactly, for accounts, tax and returns | ✅ | `SaleLines.PromotionAmount`, `SalePromotions` (append-only), `Money.Allocate` |
| Returns and exchanges: a piece is worth what was paid for it; another size of the same article keeps the price paid | ✅ | `ReturnService`, `BillCalculator.Kept` |
| History of each offer, and reports: how well offers worked, bills, articles, coupon codes, collections; Excel | ✅ | `PromotionService`, `PromotionReportService` |
| Tests of overlapping offers and returned items | ✅ | `PromotionEngineTests`, `PromotionTests` |

New permissions: `promotions.view` (Manager, Accountant, Auditor) and `promotions.manage` (Manager). Migrations:
`Promotions` (both providers), `PromotionsTriggers` (SQLite).

### Known limitations / follow-ups from Prompt 15

- No offer exists until the shop adds one. The seven collections are there without articles.
- An offer runs for whole days (Pakistan time), not for hours of a day.
- Returning one piece of "buy one get one" or of a bundle gives back that piece's share of what was paid; the offer is not
  taken off the pieces the customer keeps.
- A return does not give a used coupon or a place in a limit back.
- The lowest price is checked on each line of the bill, as the average of its pieces.
- Members do not get their level's discount on pieces in an offer, unless the offer allows it.
- An offer that was used keeps what it gives and covers; copy it to change that.

## Prompt 16 — Employees and commissions ✅

| Requirement | Status | Where |
|---|---|---|
| Profile: employee ID, name, phone, designation, joining date, branch, employment status, salary, commission rule, monthly target | ✅ | `Employee`, `EmployeeService.SaveAsync`, Employees → Employees |
| Register, change, "Has left" and "Works here again", move to another branch, link to a user account | ✅ | `DeactivateAsync`, `ActivateAsync`; one account belongs to one employee |
| Attendance sheet of a day (present, half day, absent, leave, day off, times) and leave records | ✅ | `SaveSheetAsync`, `EmployeeLeave`, Employees → Attendance |
| Salesperson on the bill, also on held bills and exchanges; shown in Sales History | ✅ | `CompleteSaleRequest.SalespersonId`; a linked user is chosen by themselves |
| Commission: amount per pair, percent of sales, own rates for categories, bonus for reaching the target | ✅ | `CommissionRule`, `CommissionPosting` |
| Commission of returned pieces taken back exactly, also after it was paid (off the next approval) | ✅ | `CommissionTransaction.ForReturn`, in the return's transaction |
| Monthly sales targets | ✅ | `SalesTargets`, Employees → Sales targets |
| Salary recording, commission approval and payment, in the accounts exactly once | ✅ | `PayrollService`, `EmployeePay` (append-only) with one expense each |
| Salary information only for authorized people | ✅ | "View salaries" checked in the services; amounts never in the activity log |
| Reports: sales, attendance, targets, commission payable, commission paid, salary expense, performance; Excel | ✅ | `EmployeeReportService` |

New permissions: `employees.view` (Manager, Accountant, Auditor), `employees.manage` and `employees.attendance` (Manager),
`employees.pay` (Accountant). Migrations: `Employees` (both providers), `EmployeesTriggers` (SQLite).

### Known limitations / follow-ups from Prompt 16

- Sales made before this version have no salesperson and earn no commission; the reports show them as "No salesperson chosen".
- A bill has one salesperson. Choosing one is not compulsory.
- A day nobody marked counts as paid. The suggested deduction is one day of the calendar month for each unpaid day; the
  person who records the salary can change it.
- A target bonus is given when the month is over. If goods of that month come back later, the bonus stays; take it off with a
  correction when the shop wants that.
- No income tax, EOBI or social security is worked out, and advances to staff are not followed up: type them in "Taken off".
- Salary slips are not printed.

## Prompt 17 — Owner dashboard ✅

| Requirement | Status | Where |
|---|---|---|
| The 16 key figures: today, this month, stock, money | ✅ | `DashboardService.GetOwnerFiguresAsync`; profit and balances come from the journal, so they equal the Accounts page |
| Quick actions: New Sale, Add Product, Add Purchase, Add Expense, Stock Search, Return or Exchange, Daily Report, Backup Now | ✅ | `QuickAction`; each opens its page ready for the task (empty form, today's cash report, backup made at once) |
| Daily, weekly and monthly sales, gross and net profit, sales and expenses | ✅ | `DashboardAnalysisService`, `TrendChart`; also as a table |
| Expenses by kind; best articles, sizes, colours, categories, brands; ways of paying; salespeople | ✅ | `RankingBars`; the eight largest, the rest added up as "Others" |
| Articles: most often sold, highest gross profit, slow-moving, stock, top size, popular sizes that are finished, what to order | ✅ | `ArticleRow`; the order advice is the rule of Stock → Alerts |
| Periods (today to this year, other dates) and branch | ✅ | `DashboardPeriods`, `DashboardScope`: only branches the person works in |
| Alerts: low, out of stock, slow-moving, supplier due, customer overdue, failed or missing backup, cash difference, expenses waiting | ✅ | `GetAlertsAsync`, each with a button to the page |
| Cashier's dashboard: new sale, shift, held bills, own sales today, stock search | ✅ | `CashierDashboard`, `GetCashierFiguresAsync` |
| No confidential figures for cashiers | ✅ | The services leave them out; tested |
| Light on memory | ✅ | Grouped in SQL, at most 100 articles loaded, no chart library; work runs beside the window |

No migration and no new permission.

### Known limitations / follow-ups from Prompt 17

- Supplier and customer alerts are for the whole business; the books of suppliers and customers are not kept per branch.
- "How customers paid" does not take off money given back for returns.
- "This year" begins in January, also when the financial year begins in July.
- Today's sales by time and the figures above them are brought up to date every minute; the charts of a period, the alerts and the
  article list are read again when the page is opened or refreshed (F5).

## Prompt 18 — Reports centre (phase 11 complete) ✅

| Requirement | Status | Where |
|---|---|---|
| One Reports page with simple categories and a report search | ✅ | `ReportCatalog` (81 reports), `ReportsViewModel`, `ReportsView` |
| Sales: daily, weekly, monthly, annual, invoice, article, product, size, colour, category, brand, cashier, employee, payment method, discount, return and exchange, tax | ✅ | `SalesReports`; net sales equal the accounts (tested) |
| Inventory: available stock, article-wise, size and colour matrix, movements, valuation, ageing, dead, slow, fast, low, out of stock, damaged, count differences, reorder (and the earlier size-wise, colour-wise, location stock and reconciliation) | ✅ | `InventoryReports`, `StockReportService`, `StockAlertService` |
| Purchases: history, article-wise, supplier-wise, returns, supplier payments, outstanding orders, payable, supplier ageing | ✅ | `PurchaseReports` |
| Customers: purchase history, ledger, balances, credit sales, loyalty, ageing | ✅ | `CustomerReportService`, `SalesReports.CreditSalesAsync`, `PurchaseReports.CustomerAgeing` |
| Expenses: daily, monthly, annual, by category, by way of paying, budget comparison | ✅ | `ExpenseReportService` |
| Financial: daily gross profit, monthly and annual profit and loss, profit and loss, gross profit by article and category, gross and net margin, balance sheet, trial balance, cash flow, general ledger, cash book, bank book, owner capital and drawings | ✅ | `FinancialReportService`, `ReportCenterService.MarginsAsync` |
| Administration: user activity, sign-in history, manager approvals, audit history, cashier shifts, backup history | ✅ | `AdminReports` |
| Search, date, article, category, branch (and location, customer, account) filters | ✅ | `ReportRequest`; each report shows only its own filters |
| Sorting (column heading or list), grouping, pages of 100 rows, totals | ✅ | `ReportShaping`: totals follow the rows a search leaves; a statement keeps its order |
| Excel, CSV, PDF, print preview, A4 printing | ✅ | `ReportExporter` (A4 page setup, page numbers), `ReportShaping.WriteCsv`, `ReportPages` (drawn A4 pages for preview, print and PDF) |
| Branding: official logo, shop, address, developer footer; title, period, generated by, date, page numbers | ✅ | `ReportBranding`, `ReportPages` (every page: running heading, footer, "Page n of N") |
| Files and paper equal the screen | ✅ | The table as shown (searched, sorted, grouped) is what is saved and printed; tested |
| Confidential reports and files protected | ✅ | Each report demands its permissions in `ReportCenterService`; files need "Export data"; every file and print is in the activity log (`reports.exported`, `reports.printed`) |

No migration and no new permission. Two audit actions.

### Known limitations / follow-ups from Prompt 18

- Print and PDF take up to 2,000 rows; longer reports are saved to Excel or CSV (up to 20,000 rows).
- Financial, purchase, customer and expense reports are for the whole business; the branch filter applies to sales reports.
- Dead and slow stock use the alert settings' defaults (45 and 90 days).
- Wide reports are printed turned sideways; very wide ones shorten long texts with "…".

## Prompt 19 — Official branded receipts (phase 10 of the receipt plan, first part) ✅

| Requirement | Status | Where |
|---|---|---|
| Mandatory header: official logo, D HOUSE OF SUPER STEPS, BA Mall, Airport Road, Quetta, the shop's own contact and tax numbers | ✅ | `ReceiptComposer.Shop` (falls back to the official name and address), `ReceiptPages` |
| Mandatory footer on every sale, return, exchange and payment receipt: "Thank you for shopping!", "Powered by Apex SolePOS", "Developed by Apex Integrated Services (Pvt.) Ltd.", "Software Support WhatsApp: 0371 2218055" (only ever called software support) | ✅ | `ReceiptBranding`; tested for every kind of receipt |
| Invoice number, date and time, branch, cashier, customer, article number (prominent), description, size, colour, quantity, unit price, line total, subtotal, discounts, tax, grand total, payment methods, amount received, change, outstanding balance for credit sales, exchange policy, barcode or QR code | ✅ | `ReceiptComposer`, `ReceiptData.CustomerBalance`, `QrCode` (own encoder, checked against a reference) |
| 58 mm and 80 mm rolls, A4 and A5 invoices, PDF | ✅ | `ReceiptPages` (one drawing for preview, print and PDF), `ReceiptSettings.PaperSize` |
| Return, exchange, customer payment receipt and supplier payment voucher | ✅ | `ReceiptComposer.Return/CustomerPayment/SupplierPayment`, `CustomerAccountService.GetPaymentReceiptAsync`, Accounts › Customers "Print payment receipt", Suppliers voucher |
| Print preview, choice of printer, copies, Save as PDF, reprint of earlier receipts | ✅ | `ReceiptPreviewWindow` (Sales History, Returns, customer and supplier payments) |
| Automatic or manual printing; no printer needed; printing never needed to finish a sale | ✅ | Existing "Receipts" till setting (`ReceiptPrinting`); `ReceiptOutput.Print` runs after the sale is saved |
| Configurable footer, letter size, margins, copies, code; printer for A4/A5 | ✅ | Business details (footer, exchange policy) and Settings › Receipts and invoices (`ReceiptSettings`, `SystemSettingsService.GetReceiptsAsync/SaveReceiptsAsync`) |
| Colour logo on PDF and sheets; black-and-white dots for thermal rolls without changing the stored logo | ✅ | `ThermalImage` (Floyd–Steinberg on a copy), `ReceiptPages.ThermalLogo` |
| Page breaks for long invoices | ✅ | Sheets: table heading repeated, "Page n of N" and the developer footer on every page; rolls over one metre continue as "Part 2 of 2" |
| Clickable support link in PDF receipts (https://wa.me/923712218055) | ✅ | `PdfFiles` link annotations (`IPageLinks`) |
| Shop details kept as at the time of sale for identical reprints | ✅ | New append-only table `ReceiptSnapshots` (one row per sale, return, customer payment and supplier payment, saved in the same transaction) |
| Tested on every paper, with long article numbers and long receipts | ✅ | `ReceiptComposerTests` (unit), `ReceiptTests` (integration); 60-line receipts drawn on all four papers in the UI check |

One migration for each database (`ReceiptSnapshots`, with no-update/no-delete triggers). No new permission: receipts use the
permission of their document (sales, returns, receiving payments, supplier figures); receipt settings need "Manage settings".

### Known limitations / follow-ups from Prompt 19

- Receipt rolls print through the Windows printer driver as drawn pages (no raw ESC/POS pictures); the logo is turned into dots for 203 dpi heads.
- Documents posted before this version have no snapshot: they print with the shop's current details.
- The QR code holds the document number (up to 213 characters, level M).
- Each copy is its own print job, so receipt printers cut between copies.
- The shift report keeps its earlier 80 mm layout.

## Prompt 20 — Optional barcode and shoe box labels ✅

| Requirement | Status | Where |
|---|---|---|
| The shop works fully without barcodes, scanners or a label printer | ✅ | Labels are optional; sales, stock and the till find items by article number and SKU. A label without a barcode prints the SKU as Code 128 (the till finds it) or no code at all |
| Optional internal Code 128, manufacturer barcode entry, unique barcode validation, manual entry, barcode lookup | ✅ | Existing since Prompt 06 (`ProductService.AddBarcodeAsync/GenerateBarcodesAsync`, `FreeBarcodeAsync`, unique index); Code 128 now also uses digit pairs (code set C) for shorter bars (`Code128.EncodeCompact`); Barcode and Labels finds an item by scanned or typed barcode or SKU (`LabelService.FindAsync`) |
| No invented GTINs | ✅ | EAN-13, EAN-8 and UPC-A are printed only as stored (check digit verified); the shop's own codes are Code 128 of the SKU |
| Optional QR code | ✅ | `LabelCode.QrCode` (own `QrCode` encoder) |
| Label: official logo, D HOUSE OF SUPER STEPS, article and size in large bold letters, colour, product name, retail price, optional barcode | ✅ | `LabelComposer` (text and code), `LabelPages` (drawing for preview and printing); small labels put article and size on one line, larger ones on two, like the example |
| Sizes 50×25, 50×30, 50×40, 60×40, 70×50 mm, custom size, multiple labels on A4 sheets | ✅ | `LabelSettings.Sizes`, custom 30–110 × 20–100 mm, A4 grid centred on the sheet (`LabelSettings.Grid`) |
| Print individual or bulk labels, by article, by variant, after receiving goods, number of copies | ✅ | Barcode and Labels page; "Labels for all sizes" / "Label for this size" in Products; after a goods receipt the program offers one label per piece received; "1 label each" and "1 per pair in stock" |
| Label preview, printer configuration, margins, DPI | ✅ | Live preview of the chosen item; print preview window; label printer from Settings › Devices for rolls, a chosen printer for A4 sheets; margin, gap, sheet margin and 150–1200 dpi; bars and QR modules are drawn in whole printer dots |
| Print history | ✅ | New append-only tables `LabelPrintJobs` and `LabelPrintLines` (what was printed, by whom, on which printer); "Print again" uses today's prices |
| Windows printers and dedicated thermal label printers | ✅ | Rolls: one label per page at the label size (any Windows label printer driver, e.g. TSC, Zebra, Xprinter); sheets: A4 on any printer |
| Machine-readable barcodes; uniqueness and scanning tested | ✅ | `BarcodeSymbols` (EAN-13, EAN-8, UPC-A, Code 128); every symbol is read back by an independent scanner library (ZXing.Net, tests only) at 203 and 300 dpi, and every printed code is found by the till |

One migration for each database (`LabelPrintJobs`, `LabelPrintLines`, with no-update/no-delete triggers). New permission
"Print labels" (`inventory.print_labels`), given to Manager, Inventory Manager and Purchase Officer (Owner and Administrator
have every permission); saving the label setup needs "Manage settings". New audit actions "Labels printed" and "Label setup
changed". Barcode and Labels was the last module marked **Soon**: every module of the menus can now be opened.

### Known limitations / follow-ups from Prompt 20

- Labels print through the Windows printer driver as drawn pages; raw printer languages (ZPL, TSPL, EPL) are not sent.
- The print history records what was sent to the printer; a printer that jams afterwards is not known to the program.
- Very long codes on narrow labels give bars thinner than 0.19 mm: the preview warns and suggests a wider label or a QR code.
- Each A4 job starts at the top-left label of a new sheet (partly used sheets cannot be continued).

## Prompt 21 — Standard PC compatibility and optional hardware ✅

**Minimum:** 64-bit Windows 10 (1809) or 11, Intel Core i3 or equivalent, 4 GB RAM, 1366 × 768 display, keyboard, mouse,
local storage. **Recommended:** Windows 11, Intel Core i5 or equivalent, 8 GB RAM or more, SSD. **Mandatory hardware:** only
the computer with its screen, keyboard and mouse. No internet connection is needed (only optional e-mail and WhatsApp use it).

| Requirement | Status | Where |
|---|---|---|
| Works on a plain Windows PC; every optional device off until configured | ✅ | `HardwareSettings.None` is the default of a new installation (scanner, receipt printer, automatic printing, drawer, label printer and customer display all off); damaged stored values fall back to "off" or the safe default |
| Switches: barcode scanner, receipt printer, automatic receipt printing, cash drawer, label printer, customer display | ✅ | Settings › Devices on this computer (`SettingsViewModel`): one tick box per device, its options shown only when it is on; automatic printing is the same choice as on the Till card and only prints when a receipt printer is set |
| Diagnostics: receipt printing, label printing, barcode scanning, cash drawer, customer display | ✅ | **Test receipt printing** (Windows driver), optional **ESC/POS test**, **Test label printing** (a real sample label with the shop's label setup and barcode), scanner test box (`ScanDetector`: tells a scanner from typing by speed and Enter), **Test cash drawer** (chosen command), **Test customer display** (a sample item, then the thank-you; a preview window when no second screen is connected) |
| Windows printer drivers first; optional documented ESC/POS; printers differ | ✅ | Receipts, reports and labels print through the Windows driver. `EscPos` holds the few raw commands (ESC @, ESC p 0/1 25 250, DLE DC4 1 0 5, GS V 66 3) and the drawer command is chosen per PC (pin 2, pin 5, real-time pulse); sent RAW by `RawPrinter` |
| Customer display: official logo, article number, product name, size and colour, item price, running total, final amount, thank-you | ✅ | `CustomerDisplayText` (what it says, tested) and `CustomerDisplay` + `CustomerDisplayWindow` (a borderless window covering the chosen second screen, drawn at 1280 × 720 and scaled; light and dark). The thank-you stays 20 seconds or until the next item |
| Missing or failing hardware never blocks business | ✅ | Every printer and drawer call at the till, cash desk and returns desk is guarded (`DeviceErrors`), the sale is saved first and the message says what to do; the customer display never throws and switches itself off after a failure; the scanner only adds a shortcut. A source test keeps it so |
| Barcode scanner on the till | ✅ | Typing into the article box works as before; with the scanner switched on, a scan while the cursor is on the bill, a button or a list is looked up as an article too |
| Tested without printer, scanner, drawer, touchscreen or internet | ✅ | See TESTING (Prompt 21): no-device sale with every device switched on, source checks for network use |

No database change (the device choices are settings of this computer). The audit entry of "Settings changed" now also
names the drawer command and the customer display.

### Known limitations / follow-ups from Prompt 21

- The customer display needs a second screen in extended mode; pole displays (serial VFD) are not supported.
- Touchscreens work as a mouse; there is no on-screen keyboard of the program's own (Windows' touch keyboard is used).
- The ESC/POS test and drawer commands are sent to a printer queue; printers on a serial port without a Windows driver are not
  supported.
- Not checked on a real second screen, receipt printer, drawer or scanner, nor on a 4 GB computer (see TESTING).

## Prompt 22 — Pakistan localization and tax ✅

| Requirement | Status | Where |
|---|---|---|
| Defaults: D House of Super Steps, BA Mall, Airport Road, Quetta; PKR; Pakistan; Asia/Karachi; dd-MMM-yyyy; English | ✅ | `RegionalSettings`, `DateFormats` (every date in the program, receipts and reports uses dd-MMM-yyyy), `UiLanguage.CreateCulture` (en-PK with dd-MMM-yyyy short dates); business defaults from setup. Settings › Regional and language shows them |
| Optional Urdu with right-to-left layout | ✅ | Settings › Regional and language (`SaveRegionalAsync`, audited, business-wide). `UrduText` translates the menu, page titles, account menu, till totals, customer display and receipt headings; `UiLanguage` sets the window to right to left (menu on the right, Urdu titles); logos, barcodes and charts stay left to right. Page contents and the status bar stay in English and keep their left-to-right layout, as English sentences in a right-to-left flow would show their full stops and brackets on the wrong side (partial translation) |
| Urdu in PDF and printer output | ✅ | Receipts are drawn by WPF (thermal image, PDF, Windows driver), so Urdu shapes correctly; with Urdu on receipts print bilingual headings and an Urdu thank-you (`UrduText.Bilingual`). The plain-text ESC/POS test page stays English |
| Tax registration status, NTN, STRN | ✅ | Business details (Prompt 03); tax is charged only when registered for sales tax (`TaxTable`) |
| Configurable rates, effective dates; no universal rate | ✅ | Tax and FBR › Tax groups (`TaxService`): groups with dated rates (`TaxCategoryRates`, append-only, unique per day, today or later) |
| Tax-inclusive and tax-exclusive prices, exempt products, product tax category | ✅ | Per group; `LineTax` on each sale line (`TaxIncluded`, `TaxExempt`, group); product form and per category |
| Rounding policy, discount tax treatment | ✅ | Tax and FBR › Rules (`TaxSettings`): per line or per bill; after discounts or on full price; stored on each sale |
| Return tax adjustment | ✅ | Returns give back the original sale's tax proportionally (unchanged return posting, now with added tax included) |
| Tax reporting | ✅ | Reports › Sales › Tax: by group, rate and kind (taxable, zero rate, exempt, not taxed), sales, returns and net |
| Optional FBR module, never live until verified | ✅ | Tax and FBR › FBR setup (`FbrService`): five-condition checklist (registration, requirements, official API document, credentials, passed test) plus an official client; the program ships `UnavailableFbrClient`, so it cannot go live |
| Secure credentials, queue, status, retry, duplicate prevention, reconciliation, error history | ✅ | DPAPI credential; `FbrSubmissions` (one per document, filled in the posting transaction), retries 1–60 minutes, send again, `FbrSubmissionAttempts` (append-only), reconciliation by period |
| No fabricated FBR numbers or QR codes; no false compliance | ✅ | The receipt shows an FBR number only from FBR's own answer; an accepted answer without a number is retried. "Required by law" without live reporting shows a warning at the till and on the tax page |
| Local billing works independently | ✅ | With FBR off nothing is queued and billing is unchanged |
| Assumptions documented for the accountant | ✅ | ACCOUNTING_RULES sections 7, 7a and 9 (T1–T9) |

Permissions "View tax" (Manager, Accountant, Auditor) and "Manage tax and FBR" (Accountant); Owner and Administrator have
both. New audit actions: tax group changed, tax rate added, tax rules changed, FBR setup changed, FBR document sent again.

### Known limitations / follow-ups from Prompt 22

- No FBR connection is included: one must be written from FBR's official documentation and tested before the module can go
  live (an `IFbrInvoiceClient`). FBR's QR code is not printed for the same reason.
- Urdu is partial: forms, messages, reports and most page contents are English. Numbers and dates stay in English digits.
- Further tax, extra tax for unregistered buyers, withholding tax and provincial service tax are not calculated.
- The Urdu receipts were checked as images and PDF here, not on a real thermal printer. On narrow rolls a long Urdu label
  wraps over two lines; each line reads correctly, and the Urdu wording avoids brackets for this reason.

## Prompt 23 — Automatic backup and recovery ✅

| Requirement | Status | Where |
|---|---|---|
| Backup content: SQLite database, PostgreSQL where applicable, product images, logo, settings, receipt and report templates, supporting files | ✅ | Images, the logo and all settings and templates live in the database, so the database copy holds them; `support/appsettings.json` is added (`BackupSupportFiles`). PostgreSQL: `pg_dump --format=custom` (`PostgreSqlDatabaseBackup`) |
| Consistent SQLite online backup, never a file copy | ✅ | `SqliteDatabaseBackup` (SQLite backup API, `quick_check`), checked again (`integrity_check`, `foreign_key_check`) before packing |
| Backup now, daily, weekly, monthly, on closing | ✅ | Backup and Restore page; `BackupPlanner` (weekday, day 1–28), `RunClosingBackupAsync` from the window's closing |
| USB, external SSD, local network, optional cloud folder | ✅ | Up to four extra copies (`BackupTarget`, kinds USB drive, external SSD or disk, network folder, cloud folder, other), each checked by SHA-256 |
| Timestamped files, compression, checksums, optional authenticated encryption | ✅ | `ApexSolePOS-backup-YYYYMMDD-HHmmss.apexbak` (zip with manifest and per-file SHA-256, `.sha256` beside it); `BackupEncryption` AES-256-GCM, PBKDF2-SHA256, password stored with DPAPI |
| History, retention, size, status, last success, failure notifications | ✅ | `BackupHistories` (destination, encrypted), history table on the page, retention in every folder, status card, dashboard line and "last backup failed" alert, message when a closing backup fails |
| Optional Windows task while closed; no claim for a powered-off PC | ✅ | **Set up in Windows** (`WindowsBackupTask`, schtasks daily at the backup time, `--scheduled-backup` headless mode, does nothing when the program is open). Text everywhere says it needs the computer on and the user signed in |
| Restore workflow 1–10 | ✅ | `RestoreService`: Restore database permission + own password; file; checksums and integrity; database version (newer refused, older migrated); safety backup; typed RESTORE + confirmation; `MaintenanceMode`; SQLite backup API into the live database; integrity, figures and balanced books checked (automatic roll-back); restart (`App.Restart`) |
| Never silently overwrite a live database | ✅ | Restore needs the person at every step; an unfinished restore is reported at the next start |
| Recovery instructions (Windows reinstall, drive failure, new computer, corruption, accidental loss) | ✅ | `RecoveryGuide` on the page and in every backup's HOW-TO-RESTORE.txt; `docs/RECOVERY.md` |
| Backup status on the dashboard | ✅ | System line: last backup, failed attempt, next automatic backup and copies; alerts |
| Test actual restoration and accounting reconciliation | ✅ | `BackupRecoveryTests`: a real restore gives back every account balance, sales and stock exactly, stock reconciles, the safety copy restores the later sale; encrypted, damaged, cut, newer-version and permission cases |

New audit actions: backup failed, data restored from a backup, backup while closed switched on or off. Migrations
`BackupRecovery` (both providers) and `BackupRecoveryTriggers` (SQLite).

### Known limitations / follow-ups from Prompt 23

- Restoring is in the program for the SQLite database only; a PostgreSQL backup is restored by the server
  administrator with `pg_restore` (RECOVERY.md).
- A fresh installation needs the short first-time setup before a backup can be restored (restore is for a signed-in
  owner or administrator).
- The cloud destination is a cloud-synced folder (OneDrive, Google Drive, Dropbox); the program has no cloud account of
  its own and does not upload by itself.
- The Windows task was checked by its command line in tests; creating it was not run on this machine. It needs the
  user signed in to Windows.

## Prompt 24 — Security and audit history ✅

| Requirement | Status | Where |
|---|---|---|
| Secure password and cashier PIN hashing | ✅ (existing, reviewed) | `IPasswordHasher` (PBKDF2-SHA256, salted); PINs hashed the same way, never stored in plain text |
| Account lockout, login rate limiting, session timeout | ✅ (existing, reviewed) | `User.RegisterFailedLogin`, `SignInGuard` per-computer pause, `SecurityPolicy` screen lock and session length |
| Role-based access, branch-level authorization, manager approvals | ✅ (existing, reviewed) | `Permissions`/`SystemRoles`, `Demand` in every service, `BranchAssignment`, `ManagerApprovals` |
| Secure credential storage | ✅ | DPAPI for the mail, FBR and backup secrets; no credentials in the repository; settings secrets never audited (`AppSettingKeys.IsSecret`) |
| Windows file permissions, protected backup files | ✅ documented | Installer ACLs, encrypted backups; SECURITY.md "Windows file permissions and local administrators" |
| HTTPS in network mode | ✅ | `NetworkSecurity`: the API refuses plain HTTP on a network address and an unencrypted remote PostgreSQL; HSTS |
| Parameterized queries | ✅ (reviewed) | EF Core LINQ only; raw SQL is fixed text |
| Sensitive log redaction | ✅ | `SensitiveLogRedactor` in the desktop and API loggers |
| Secure file uploads | ✅ | Spreadsheet size, part-count and unpacked-size limits (zip bomb); images and attachments already checked by content |
| No hidden accounts, master passwords or remote administration | ✅ | Reviewed; test proves setup creates only the owner |
| Audit events (23 listed) | ✅ except licence activation | SECURITY.md table; licence activation does not exist yet (phase 13) |
| Audit information: event ID, time, user, branch, counter, action, entity, old/new values, reason, approver | ✅ | `AuditLogEntry` + `AuditDetails` migration; branch and counter stamped from the computer's terminal at save time; settings before/after taken from the change tracker |
| Costs and secrets kept out of view | ✅ | Costs hidden on the audit page without "View purchase costs"; secrets only "(changed)" |
| Ordinary users cannot modify audit records | ✅ | No such service method; DbContext refuses; triggers block SQL (tests include the new columns) |
| Local administrators and tamper resistance documented | ✅ | SECURITY.md; USER_GUIDE §9 |
| Authorization and security testing | ✅ | `SecurityAuditTests` (integration), `SecurityHardeningTests` (unit) |
| Dependency vulnerability review | ✅ | No known vulnerable packages (22-Dec-2026) |
| Remaining risks documented | ✅ | SECURITY.md "Remaining risks" |

Audit log page: a new "Where" column (branch, counter, computer) and a details panel for the selected entry (before, after,
reason, approver, record, event ID). Migration `AuditDetails` (both providers).

### Known limitations / follow-ups from Prompt 24

- Licence activation is not audited because there is no licence feature yet (roadmap phase 13).
- Entries written before this version have no branch, counter or before/after values.
- The program cannot stop a Windows administrator of the PC from changing or replacing the data files; it does not
  claim to be tamper-proof (SECURITY.md).
- The API's HTTPS certificate is provided and renewed by the shop's IT; the program only refuses an unsafe setup.

## Prompt 25 — Optional multi-counter deployment (phase 13, network) ✅

Standalone stays the default and is unchanged: one PC, SQLite, no server, no internet. Network mode is chosen per
computer and needs the shop server described in DEPLOYMENT.md.

| Requirement | Status | Where |
|---|---|---|
| Standalone mode unchanged | ✅ | Default `network.json` absent → `AddSqlitePersistence`; all earlier tests run in this mode |
| Central PostgreSQL, ASP.NET Core API as a Windows service | ✅ | `Apex.SolePOS.Api` (`UseWindowsService`, `/health`), `build/server/create-database.sql`, `Install-ApexServer.ps1`, `publish.ps1 -Server` |
| All desktop clients communicate through the API | ✅ | 56 service contracts, `RemoteServiceProxy` → `POST /api/rpc/{contract}/{Method}.{n}` (`RemoteEndpoint`); a counter registers no database at all |
| Central authentication, inventory, accounting | ✅ | The same services run on the server; sign-in tokens per session; one stock and one set of books |
| No PostgreSQL administrator credentials distributed | ✅ | Least-privilege login `apex_api`; its password only in the server's protected `appsettings.Production.json`; counters hold none |
| HTTPS and proper authentication | ✅ | https only (http refused except loopback), certificate fingerprint check and pinning, bearer tokens, permission checks in services, terminal keys |
| Server connection configuration and connection test | ✅ | Server connection window (setup, sign-in, problem screen): address, *Test connection*, fingerprint |
| Terminal registration, counter and branch assignment | ✅ | `TerminalService`, *Counters and Computers* page (register this computer, add/rename/switch counters, move/switch off computers); keys SHA-256 hashed (`Terminals.KeyHash`, migration `NetworkTerminals`) |
| User session management | ✅ | Sessions per counter (Users page, existing); switching a computer off ends its sessions; session checks over the API |
| Shared inventory, concurrent sale protection | ✅ | One central stock; idempotency keys and row versions; test: two counters selling the last pair at once → one sale |
| Central backup | ✅ | `ServerBackupScheduler` runs the scheduled backups on the server with `pg_dump` (`Database:PgDumpPath`); *Back up now* from any counter runs there; restore only on the server |
| Health monitoring | ✅ | `/health` (status, database, version, server time, up since); counters check every 30 s, status bar *Shop server connected / not reachable* |
| No shared SQLite file on a network drive | ✅ | Documented; the server refuses SQLite on a network address (`NetworkSecurity`) |
| Server unreachable: keep the draft, notify, no unsafe posting, retry, no second database | ✅ | `ServerUnavailableException` (with "may have been saved"); the bill stays on screen and in `Drafts/till-draft.json` with its idempotency key and is offered again after a restart; problem screen with *Try again*; no fallback database exists in network mode; PostgreSQL retries disabled |
| Controlled SQLite-to-PostgreSQL migration tool | ✅ | `migrate-sqlite` command; `SqliteDataMigration`, `DatabaseTransfer`, `TransferValidation` |
| Validate product counts, article numbers, inventory quantities, sale history, customer, supplier and accounting balances | ✅ | `TransferValidation` + row counts of every table; report file; exit code; audit entry only when all pass |
| Preserve the original SQLite database | ✅ | Read-only backup-API copy, SHA-256 before and after, refused while in use |
| Multi-branch prepared, no incomplete offline sync | ✅ documented | ARCHITECTURE.md and DEPLOYMENT.md: branch-local stock ownership, GUID v7, outbox/inbox, conflict resolution; nothing of it shipped |
| Advanced deployment optional | ✅ | Nothing above is needed or visible on a standalone PC except the *Server connection* link and the *Counters and Computers* page |

### Known limitations / follow-ups from Prompt 25

- The server install script and certificate setup are written and checked for syntax but were not run on a real
  server during development (no services, firewall rules or certificates were created on the development PC).
- Real-PostgreSQL tests (schema rules and the full SQLite → PostgreSQL move) run only when `APEX_TEST_POSTGRES` is set;
  the move is otherwise tested SQLite → SQLite through the same engine.
- Restoring a server backup is a manual `pg_restore` on the server (RECOVERY.md); there is no restore button for it.
- A counter works only while the server is reachable (no offline selling in network mode, by design).
- Receipts and labels print on the counter's own Windows printers, but the chosen printer names are shop settings
  shared by every counter: give the printers the same Windows name on each counter (per-counter device settings are a
  possible follow-up).

## Prompt 26 — Commercial licensing and branding (phase 14) ✅

The engine (Apex SolePOS) and the customer (brand pack) are now separate. Licensing is optional per brand pack: the
D House of Super Steps build is an **authorised perpetual deployment** (`licensing.required = false`) and never asks for
a licence; a build for another retailer can switch licensing on.

| Requirement | Status | Where |
|---|---|---|
| Licence types: trial, annual, perpetual; single PC, multiple terminals, multi-branch | ✅ | `LicenseType`, `LicenseScope` (Domain), consistency rules in `LicenseDocument.Problems()` |
| Offline activation | ✅ | Help and Support → Licence: *Copy activation request* (`APEXREQ1-…`, shows exactly what it holds), *Install licence file…*; nothing is sent by the program |
| Signed licence file, asymmetric signatures | ✅ | `.apexlic` = JSON with payload + ECDSA P-256/SHA-256 signature (`LicenseFile`, `LicenseVerifier`) |
| Licence ID, registered customer, activation and expiry dates, maximum terminals, enabled features | ✅ | `LicenseDocument`; stored in `Licenses` (migration `Licensing`, both providers) with the signed file, re-verified on every read |
| Renewal, replacement, history | ✅ | Installing a newer licence deactivates the old row (kept as history); `Replaces` field; licence history on the Help page |
| Grace period | ✅ | 0–90 days per licence; everything works with a banner until it ends |
| Licence status | ✅ | `LicenseEvaluator`: not required, evaluation (14 days), active, ends soon (30 days), grace, expired, evaluation ended, not valid; main-window banner, Help page |
| Authorised hardware replacement | ✅ | No hardware fingerprint: the licence is bound to a random installation ID kept in the database (`license.installation_id`), so a backup restored on a replacement PC keeps it; a fresh installation gets a replacement licence (`--replaces`) |
| Private keys outside the program; only public keys in the client | ✅ | `LicensePublicKeys` (public PEM only); the private key was created in `E:\Projects\ApexSolePOS-signing-keys` (outside Git) for offline storage; `.gitignore` blocks `*.private.pem`; test: no private key in the repository |
| Separate developer-only generator | ✅ | `tools/Apex.SolePOS.LicenseGenerator` (`apex-license new-key / issue / inspect / request`), not published with the POS; refuses a key folder inside a repository; keeps `issued-licences.csv` beside the key |
| Customer branding independent of the engine; engine reusable for other retailers | ✅ | `Brands/<id>/brand.json` + `Brand.props` (logo, icon, splash), chosen with `-p:ApexBrand=<id>` / `publish.ps1 -Brand <id>`; `BrandInfo.Current`; test: engine source names no customer |
| Never delete customer data; never corrupt or lock database files; read-only history | ✅ | An ended licence only refuses new business records (`LicenseRestriction` in `AppDbContext.SaveChanges`); signing in, settings, audit, backups, printing and the licence itself still save; nothing is deleted, the files are untouched |
| Authorised backup and data export | ✅ | Backup, reports, exports and printing are reads (plus their own history rows); tested while expired |
| No secret transmission | ✅ | No network call anywhere in licensing; the activation request is copied by the user |
| Developer information visible in About, Help and Support, installer, receipt footer | ✅ | Help page *About* card (engine, developer, licence), *Software support* card, installer welcome page, `ReceiptBranding.FooterLines` |
| Licensing can be disabled for an authorised perpetual deployment | ✅ | `brand.json` `licensing.required: false` with a reason (build-time; not a setting staff can change) |
| Licence limits | ✅ | Active computers ≤ `MaxTerminals` (`LicenseGate.CheckComputerLimitAsync` in counter registration, switching a computer on, *Use this computer as a counter*); a single-PC licence refuses shop-server counters |
| Permission | ✅ | `license.manage` "Manage the licence" (Owner, Administrator); test: a cashier is refused |
| Audit | ✅ | `license.activated` "Licence installed", `license.rejected` "Licence file refused" (with the reason) |
| Tests: valid, expired, tampered | ✅ | `UnitTests/Application/LicensingTests` (signatures, tampering, dates, evaluation, brand packs, keys) and `IntegrationTests/LicensingTests` (install, refuse, read-only after expiry, renewal, limits, permission) |

### Known limitations / follow-ups from Prompt 26

- `MaxBranches` is stored and shown but there is no branch creation screen yet, so it limits nothing today.
- Licences are checked against the PC's own clock; turning the clock back can postpone the read-only state (a
  deliberate trade-off for offline use: no time server is contacted).
- The installer was not compiled on the development PC (Inno Setup is not installed); `publish.ps1` passes the brand
  values to it.
- Only one brand pack exists (`d-house-of-super-steps`); adding another is copying the folder and changing its files
  (DEPLOYMENT.md).

## Prompt 27 — Help, WhatsApp support and updates ✅

| Requirement | Status | Where |
|---|---|---|
| Application, engine, developer, WhatsApp number and link shown | ✅ | Help and Support → *Contact support* (`SupportPanel`), from the brand pack and `ProductInfo` |
| Prominent *Contact Support* button, official link, optional prepared message | ✅ | `ProductInfo.SupportLink` / `SupportMessage`; opens the browser only when pressed; the message names the program only |
| Help topics (13 how-to topics and keyboard shortcuts) | ✅ | `HelpCatalog`; test: every button named exists on a screen |
| Searchable, offline | ✅ | `HelpSearch` (word starts, common Roman Urdu words); part of the program |
| Diagnostics: version, database status and size, hardware, last backup, licence | ✅ | *State of the program* (`DiagnosticsService`, `ComputerInspector`) |
| Export support diagnostics, redacted | ✅ | *Save support file…*: report and value-free support log only; permission `support.diagnostics`; audited; never sent |
| Manual and optional automatic update checks | ✅ code, ⬜ address | *Updates* tab (`updates.manage`); the daily check is off by default and only shows a notice; needs `updates.manifestUrl` in the brand pack |
| Signed manifest, release notes, integrity verification | ✅ | `.apexupdate`, ECDSA P-256, separate update keys; size and SHA-256 of the setup file. Update key `apex-updates-2026-1` (public half in `UpdatePublicKeys`, private half offline) |
| Administrator-controlled installation | ✅ | Permission, confirmation, Windows permission question, visible setup |
| Pre-update backup | ✅ | `BackupService.CreatePreUpdateBackupAsync` (folder *Before update*); no backup, no update |
| Migration compatibility | ✅ | The manifest lists its database steps and oldest version; an older program refuses newer data |
| Failure recovery | ✅ | Marker reviewed at the next start; failed migration puts the data back; advice at a failed start; RECOVERY.md |
| No unverified packages, no hidden remote control | ✅ | Checked file is locked until started; tests on the source and the remote contracts |
| Signing tool and publish step | ✅ | `apex-license sign-update` / `inspect-update`; `publish.ps1 -UpdateKey … -ReleaseNotes …`; the installer version comes from the build |

### Known limitations / follow-ups from Prompt 27

- **No update address for D House yet**: updates are installed from a file. To allow checking over the internet, add
  `updates.manifestUrl` to the brand pack (DEPLOYMENT.md, *Signed program updates*).
- Copies installed before the update key was added (2026-12-25) must be updated once by hand.
- (Prompt 27) A real installation was not tried then; see Prompt 28. The tests use a setup file
  that is never run.
- The setup file has no Windows code signature yet (roadmap 14).
- Counters of a shop server are updated by hand, after the server.
- The support log starts with this version; earlier errors are only in the full log.

## Prompt 28 — Windows installation package 🟡

Built and tested as far as this PC allows. Still open: the real setup file on a clean Windows 10 and 11, and a code-signing
certificate.

| Requirement | Status | Where |
|---|---|---|
| `D-House-of-Super-Steps-POS-Setup.exe` 1.0.0, name, publisher, logo and colours | ✅ | `installer/ApexSolePOS.iss`, brand pack |
| Welcome, licence agreement, location, shortcuts, icon, uninstaller | ✅ | Agreement text `installer/LicenseAgreement.txt`: a draft, **to be approved by the company (lawyer)** |
| Standalone PC, counter, shop server | ✅ standalone, 🟡 others | *Type of installation* page, `/ROLE=`; server service script rewritten but **never run** |
| Windows version, memory, PostgreSQL and program checks | ✅ | `MinVersion`, `SetupCode.pas`, `ApexSolePOS.exe --check-installation` (`InstallationCheck`) |
| Self-contained x64; `Program Files\Apex\SolePOS`, `ProgramData\Apex\SolePOS` | ✅ | `publish.ps1`, `AppPaths`; data in the earlier folder is used where it is |
| File permissions; no administrator rights for daily work | 🟡 | *Users: modify* on the data folder; not tried with a standard Windows user |
| First launch: database, owner, shop, devices, backup | ✅ | First-time setup (Prompt 03); a counter opens the server connection first |
| Upgrade safety | ✅ | Copy with SHA-256 comparison, check with Windows' SQLite, older version and newer data refused before any file is replaced; the program puts the data back if a step fails (Prompt 27) |
| Uninstall keeps the data | ✅ | Never deleted; the message names the folder |
| `release/` with manuals and checksums | ✅ | `publish.ps1`, `New-Manuals.ps1` |
| Signing | ⬜ | No certificate; **files are unsigned** and `ReleaseNotes.txt` says so. Ready with `-CertificateThumbprint` |

Faults found on the way in `Install-ApexServer.ps1` (Prompt 25) and corrected: it used .NET functions that Windows PowerShell
does not have, gave permissions to the service account before it existed, and would have made a new certificate at every
upgrade.

## New shop logo (2026-12-25) ✅

The owner replaced the shop's logo (white and red symbol on black). It is used unchanged on every screen, the application
icon, splash, receipts, labels, invoices, reports, customer display and installer images. The panels behind it are now
black with light text (`Brand.LogoBackground`, `Brand.LogoText`, `Brand.LogoTextMuted`).

- The supplied file is 300 × 300 pixels. A larger original would print sharper on A4 and look sharper as a large icon.
- On receipt rolls the logo prints as a solid black square, which uses more of the print head than the old logo. Try it on
  the shop's printer.
- A shop that chose its own logo in Settings keeps that one until *Use official logo* is pressed.

## Prompt 29 — Production-readiness audit (phase 16) 🟡

The verdict, the classification of every feature and the open points are in [PRODUCTION_READINESS.md](PRODUCTION_READINESS.md).
**Not released**: the setup file must be built again on a clean computer first (release-blocking defect 1).

| Requirement | Status | Where |
|---|---|---|
| Branding, articles, 30 operations, accounting example, users | ✅ | `AcceptanceTests` and the earlier test classes |
| No device, no internet | ✅ | The 30 operations run without any; a sale with the keyboard only |
| Speed with 10,000 articles, 100,000 sizes, 1,000,000 sale lines | ✅ measured, not on a 4 GB PC | `tools/Apex.SolePOS.Benchmark`, TESTING.md |
| Screens from 1093 × 614 to 1920 × 1080, light and dark | ✅ | Till, main window and four other pages corrected |
| Duplicates, interruptions, concurrency, restore, upgrade | ✅ | Program killed six times during sales |
| Hardware guide, known limitations, acceptance checklist, readiness report | ✅ | `docs/` |
| Clean Windows, real devices, shop server | ⬜ | Cannot be done on the development PC |

What changed inside: indexes for stock totals, cost by day and account balances (migration `ReportIndexes`, both databases);
account balances are summed from one index; joins start from the documents of the period; index statistics are collected at
the start when a table is new or has grown tenfold; backups are checked once, with a larger cache; the till's
*Complete sale* stays in sight on every screen.

## Every feature tested with mock data (2026-12-25) ✅

| Area | Status | Notes |
|---|---|---|
| New test project `Apex.SolePOS.DesktopTests` | ✅ | 130 tests; an invented shop in a temporary folder, every button of every screen pressed, every page and tab drawn in both themes |
| A new button without a test is refused | ✅ | `CompletenessTests` |
| Faults found and corrected | ✅ | Dates as the screens suggest them, message for a missing printer, confirmations on the Tax page, status bar behind the locked screen |
| Windows' dialogs, printing and starting programs go through one place | ✅ | `Services/WindowsShell.cs`, so that tests can stand in for them |
| All tests | ✅ | 1131 of 1133 passed, 2 skipped (real PostgreSQL). See the feature list in `TESTING.md` |

## Print preview everywhere (2026-12-26) ✅

Vouchers, statements, purchase invoices and shift reports went straight to the print window of Windows, which has no preview
for desktop programs. Now one preview window (`PrintPreviewWindow`, `PrintPages`) shows them and all reports first, with
printer, copies and Save as PDF; the printer Windows uses is already chosen. A new receipt at the till still prints at once on the
receipt printer set in Settings; without one, the receipt preview opens. In Reports, *Preview* and *Print* are one button,
**Preview and print**. Tests: `PrintPreviewTests`. Not tried on paper.

## Sharper shop logo (2026-12-26) ✅

The shop sent the same logo in 1024 x 1024 pixels with a transparent background. It replaces the 300 x 300 picture everywhere: program,
icon, splash, receipts, labels, invoices, reports, customer display and installer (DEPLOYMENT.md, *Brand assets*).

## Updates like on a phone (2026-12-26) 🟡

New versions are downloaded in the background and wait behind **Update now** (`UpdateManager.PrepareAutomaticallyAsync`,
`UpdateCheckScheduler`, notice in the main window). Setup then asks nothing again and opens the program afterwards (`/RELAUNCH`). The
addresses point to the public repository `D-House-of-Super-Steps-Updates` (DEPLOYMENT.md). Tested with a stand-in website and
throwaway keys. Open: make that repository, new update keys from a clean PC, and one real update from it.

## Licensing switched on (2026-12-26) ✅

The setup file will be public, so the D House of Super Steps build now needs a licence after 14 days (`licensing.required = true`).
This replaces the earlier decision under Prompt 26. Perpetual licences cover the own shop and free copies (DEPLOYMENT.md, *Licences*).

## General edition for any shop (2026-12-26) ✅

The default build is now **Apex SolePOS** (`Brands/apex-solepos`): no shop name, address or logo is built in. Each owner enters them in
first-time setup or Settings, where they already could be changed. Transparent logos get a white or black background so that any
shop's logo can be seen. The D House of Super Steps edition stays available with `-Brand d-house-of-super-steps`.

## Shop name on the D House start window (2026-12-26) ✅

The splash of the D House edition shows the shop's name under the logo (`build/New-BrandAssets.ps1` reads it from `brand.json`).

## Today's sales by time (2026-12-26) ✅

The owner's dashboard shows today's sales by the hour and the six newest bills (`GetSalesByTimeAsync`, needs *See sales on the
dashboard*; refused for a cashier). The hours add up to today's sales figure. `OwnerDashboard` reads it again every minute while it is on
the screen (`UpdateTodayAsync`); the other figures are read again only when something was sold or returned. No migration.

## Calculations checked, new Reports page (2026-12-27) ✅

Every report service and the dashboard were read and checked. `CalculationTests` compares the reports, the dashboard, the statements, the
stock value and the books with a plain addition of the stored documents (tax, discounts, sale on account, return, exchange, expenses).
These figures were wrong and are corrected, each with a test that failed before; stored data, bills, stock and accounts were right:

- Discount report and invoice-wise sales: offers and membership discounts were counted twice. "On items" and "On the bill" now show only
  what the cashier gave, so the columns add up to the total.
- Supplier payment history, supplier purchases ("Paid in these days") and the money-out report still counted payments that were taken back.
  They now read the suppliers' accounts (`PurchaseReports.PaymentEntries`).
- Return and exchange report, payment method report and the shift and cash reports left out loyalty points given back for a return.
- Gross sales and discounts in the profit and loss were too small when discounts are taxed on the full price (net revenue was right).
- Purchase history was cut at 5,000 bills and purchase returns and orders at 2,000 without saying so; the limit is now that of all reports (20,000,
  with a note), and purchase returns are searched by date.
- Monthly expenses: the average a day of the running month counts only the days so far.

The Reports page has a library with categories and counts, a heading with the save and print buttons, the main figures (`ReportHighlights`),
totals that stay in view (`ReportTotalsBar`), and a chart for 24 reports. No migration, no new permission, no new package.

## Roadmap

| Phase | Scope | Status |
|---|---|---|
| 1. Foundation | Solution, security, setup, users, audit log, backup | ✅ |
| 2. Branding and user experience | Logo, icon, themes, styles, menus, status bar, help | ✅ |
| 3. First-run setup and sign-in | Setup wizard, opening balances, devices, automatic backups, PIN, owner recovery | ✅ |
| 4. Catalogue | Brands, categories, articles (article number), colours, size scales, variants (article × colour × size), SKU/barcode generation, selling prices, article search | ✅ Prompt 06 (barcode and shoe box labels in Prompt 20) |
| 5. Inventory | Warehouses/locations, immutable stock ledger, opening stock, adjustments, transfers, stock counts, low-stock alerts, size/colour stock matrix | ✅ Prompt 07 |
| 6. Suppliers & purchasing | Suppliers, purchase orders, goods receipt, purchase returns, supplier ledger and payments, weighted average cost | ✅ Prompt 08 |
| 7. Point of sale | Fast keyboard-first sale screen, optional barcode scanner, discounts, multiple tenders (cash, card, bank, wallet), hold/recall, idempotent posting, receipt printing (Windows printer, optional ESC/POS), cash sessions / day close | ✅ Prompt 09 (cash sessions / day close in Prompt 11) |
| 8. Returns & exchanges | Returns against receipts, size/colour exchanges, refunds, reversal postings | ✅ Prompt 10 |
| 9. Customers | Customer records, credit sales, receivables ledger, payments | ✅ Prompt 14 (credit sales in Prompt 09, payments and ageing in Prompt 13) |
| 9a. Promotions | Offers, coupons, seasonal collections, reports | ✅ Prompt 15 |
| 9b. Employees | Staff records, attendance, leave, targets, commission, salaries, reports | ✅ Prompt 16 |
| 10. Expenses & accounting | Chart of accounts, double-entry journal, vouchers, expenses, cash and bank books, reconciliation, closing, statements, profit | ✅ Prompts 11–13 |
| 11. Reports & analytics | Sales, stock, profit, supplier, customer reports; dashboards; PDF and Excel (ClosedXML) export | ✅ Dashboard in Prompt 17, reports centre in Prompt 18 |
| 12. Backup, security and data protection | Backups (daily, weekly, monthly, on closing, extra copies, encryption, history), in-app restore with checks, recovery guide; audit history with before/after values, log redaction, network HTTPS guard | ✅ Prompts 23 and 24 (data import from Excel: product import/export in Prompt 06) |
| 13. Network and future expansion | Optional multi-counter deployment: shop server (API + PostgreSQL), counters through the API, terminal registration, central backup and health, SQLite → PostgreSQL move; multi-branch prepared | ✅ Prompt 25 |
| 13a. Licensing (optional) | Brand packs; offline signed licence files (ECDSA), evaluation, grace, read-only after expiry, developer-only generator; on for the D House build since 2026-12-26 | ✅ Prompt 26 |
| 13b. Help, support and updates | Offline searchable help, WhatsApp support, redacted diagnostics, signed updates with backup and recovery | ✅ Prompt 27 (online update address optional, not set) |
| 13c. Windows installer | Setup wizard, safe upgrade, uninstall that keeps data, manuals, release folder | 🟡 Prompt 28 (clean-Windows test and code signing open) |
| 14. Release hardening | Final audit (Prompt 29); still open: build on a clean computer, clean-Windows test, code signing certificate, installer build in CI | 🟡 |
| 16. Multi-branch | Controlled offline synchronisation (design in ARCHITECTURE.md; not implemented) | ⬜ |

## Version 1.0.1 prepared (2026-12-27) 🟡

Version number raised and release notes written (`docs/whats-new/1.0.1.txt`). No migration. Open: build and sign on the clean PC with the
real update key, publish, and make the first real online update from an installed 1.0.0.

## Shop server on a real PostgreSQL (2026-12-30) 🟡

The first real server installation (PostgreSQL 18) showed that *Finish setup* failed. The integration tests now also run on a real PostgreSQL
(TESTING.md) and found two more faults. Standalone PCs were never affected. Corrected:

- Setup and every other call of a computer that is not registered yet (a marker text with a zero character, which PostgreSQL refuses).
- Adding customers (`StartsWith` with a single character cannot run on PostgreSQL).
- Two counters posting at the same moment: transactions now run one after another as on SQLite (`PostingLockInterceptor`).
- A return, exchange or sale sent twice at once gives the first receipt again instead of a confusing message.

No migration. Open: a real sale from two counters, restoring a server backup, and an upgrade of an installed server with
`Install-ApexServer.ps1`.
