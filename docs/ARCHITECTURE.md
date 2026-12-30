# Architecture

## Goals that drive the design

- Runs offline on one ordinary Windows PC (4 GB RAM minimum, 8 GB recommended); no mandatory POS hardware.
- Correct money and stock: decimal arithmetic, database transactions, immutable ledgers, reversals instead of edits.
- Security enforced in the application layer, not only in the UI.
- Can later grow to a local network (central API + PostgreSQL) and multiple branches without a rewrite.
- Simple enough for a small team to maintain: no unnecessary abstraction.

## Layers

```
            ┌────────────────────┐      ┌────────────────────┐
            │ Apex.SolePOS.Desktop│      │  Apex.SolePOS.Api   │   hosts (composition roots)
            │  WPF + MVVM         │      │  ASP.NET Core       │
            └─────────┬──────────┘      └─────────┬──────────┘
                      │                           │
   ┌──────────────────┼───────────────┬───────────┤
   ▼                  ▼               ▼           ▼
Hardware        Reporting      Infrastructure   Persistence          adapters
(printers)      (later)        (hashing, paths) (EF Core, SQLite)
                      │               │           │
                      └───────────────┴─────┬─────┘
                                            ▼
                                  Apex.SolePOS.Application            use cases, authorization
                                            ▼
                                  Apex.SolePOS.Domain                 entities, rules
```

| Project | Responsibility | Depends on |
|---|---|---|
| Domain | Entities (`User`, `Role`, `BusinessProfile`, `AuditLogEntry`…), invariants, `Money`, permission codes | — |
| Application | Services per area (`SetupService`, `AuthenticationService`, `UserManagementService`, `BusinessProfileService`, `SystemSettingsService`, `BackupService`, `AuditLogService`, `DashboardService`, `DashboardAnalysisService`, `ReportCenterService` with its `ReportCatalog` and the pure `ReportShaping`; receipts: the pure `ReceiptComposer` turns a sale, return, exchange, customer payment or supplier payment into one `ReceiptDocument`, with `ReceiptSettings`, `QrCode` and `ThermalImage`), `IUserContext` + `Demand()`, `DisplayTimeZone`, abstractions (`IAppDbContext`, `IPasswordHasher`, `IDatabaseBackup`) | Domain, EF Core (abstractions only) |
| Infrastructure | `Pbkdf2PasswordHasher`, `AppPaths` (data, logs, backups folders), `LoginPreferencesStore` (remembered username only) | Application |
| Persistence | `AppDbContext` (112 tables), entity configurations, storage conventions (exact money, enums, versions, soft delete), integrity triggers, SQLite migrations, `DatabaseInitializer`, `SqliteDatabaseBackup` | Application, EF Core SQLite |
| Persistence.PostgreSql | PostgreSQL registration and migrations for the same model (network mode) | Persistence, Npgsql EF Core |
| Hardware | `WindowsPrinterCatalog`, `RawPrinter` (RAW bytes to a Windows printer: the optional ESC/POS commands of `Application.Hardware.EscPos`, such as the cash drawer kick), `Screens` (connected monitors, for the customer display on a second screen). The scanner is a keyboard: `Application.Hardware.ScanDetector` tells a scan from typing. Receipts are drawn once by `ReceiptPages` in the desktop project (58/80 mm rolls, A4, A5) and the same pages go to the preview, the printer (`ReceiptOutput`) and PDF (`PdfFiles`, with a clickable support link) | — |
| Reporting | `BrandLogo` (embedded official logo, aspect-preserving sizing). Later: Excel (ClosedXML), barcodes (ZXing.Net) | Application |
| Desktop | WPF views, view models, window flow, DI/logging composition | all of the above |
| tools/LicenseGenerator | Developer-only `apex-license` console (key pairs, signing licences). Never published with the POS | Application |
| Api | Network deployment host. Currently `/health` and `/api/version` only, bound to localhost; `Database:Provider` selects SQLite or PostgreSQL | Application, Infrastructure, Persistence, Persistence.PostgreSql |

## Key decisions

| Decision | Reason |
|---|---|
| **Service classes, not CQRS/MediatR or repositories** | Fewer moving parts. EF Core's `DbContext` already is a unit of work and repository. |
| **`IAppDbContext` interface in Application** | Keeps EF provider choice (SQLite/PostgreSQL) out of the use cases; lets tests use the real context. |
| **One short-lived DbContext per operation** (`IAppDbContextFactory`) | WPF apps run for days; long-lived contexts grow in memory and return stale data. |
| **GUID v7 primary keys** | Unique across PCs and branches (needed for future sync), time-ordered for index locality. |
| **UTC storage, `DisplayTimeZone` for display** | Correct ordering and reporting regardless of PC clock settings; Asia/Karachi (UTC+5, no DST) for display. |
| **`TimeProvider` for "now"** | Testable time (lockout expiry, backup names, day boundaries). |
| **PBKDF2-SHA256, 600,000 iterations** | Built into .NET (no dependency); OWASP-recommended; stored format allows raising the work factor later (automatic rehash at sign-in). |
| **Append-only entities (`IAppendOnly`) + database triggers** | Ledgers and the audit log cannot be altered by application bugs *or* by direct SQL. |
| **Draft → Posted documents, locked by triggers** | Posted sales, purchases, stock documents and journal entries (and their lines) are final; corrections are new reversing documents. |
| **One bill calculation (`BillCalculator`) for the till and the posting** | The customer is told the same total that is recorded; the service works it out again and refuses a sale whose total changed. The offer rules (`PromotionEngine`) are pure code without a database, so overlaps are tested directly. |
| **Money as integer minor units on SQLite** | SQLite has no exact decimal; 64-bit paisa make `SUM` and comparisons exact in SQL. PostgreSQL uses `numeric`. |
| **One model, a migrations assembly per provider** | The same entities and rules run on SQLite and PostgreSQL; provider differences stay in `StoreConventions` and `IntegritySql`. |
| **`Version` concurrency token on editable rows** | Two computers editing the same record, or taking the same document number, are detected instead of overwriting each other. |
| **SQLite in WAL mode** | Readers do not block the writer; better crash resilience; standard for single-PC POS. |
| **Online backup API** | Consistent backup while the app is running; verified with `PRAGMA quick_check`. |
| **Generic Host without defaults in WPF** | DI + configuration + Serilog without console/EventLog providers or file watchers (lighter). |
| **Single-instance mutex** | Two copies on one PC could post the same transaction twice. |
| **Self-contained, ReadyToRun publish** | No .NET install needed on the shop PC; faster cold start on slow disks. |
| **Warnings as errors + recommended analyzers** | Keeps the codebase clean from day one. |
| **Brand packs chosen at build time** (`Brands/<id>`, `-p:ApexBrand`) | One engine for many footwear retailers; the customer's names, logo, icon, installer identity and licensing policy are data, not code (`BrandInfo.Current`). |
| **Offline signed licences (ECDSA P-256), enforced in `SaveChanges`** | No licence server and no hardware fingerprint; the program holds only public keys. An ended licence makes business records read-only through `LicenseRestriction` (one check covers every screen and every counter), never deletes or locks data. |

## User interface (desktop)

| Part | Where | Notes |
|---|---|---|
| Colours | `Themes/Colors.Light.xaml`, `Colors.Dark.xaml` | Identical brush keys (`Brand.*`, `App.*`, `Sidebar.*`, `Status.*`). `ThemeService` swaps the first merged dictionary at run time and sets the dark title bar |
| Styles | `Themes/Controls.xaml` | Every colour is a `DynamicResource`, so a theme switch needs no restart. Buttons, inputs (placeholder, hint, inline error via `INotifyDataErrorInfo`), searchable drop-down, data grid, cards, banners, empty states |
| Controls | `Controls/` | `Ui` attached properties (glyph, placeholder, hint, primary search, focus on load), `SearchComboBox`, `EmptyState`, `MessageBanners`, `Icons` (Segoe Fluent Icons glyphs, no image files) |
| Menus | `Application/Navigation/NavigationCatalog.cs` | Pure data: both menus in the specified order, permission per module, `IsAvailable` for modules that exist. UI-independent and unit-tested |
| Shell | `MainViewModel`, `ShellCoordinator`, `ShellNavigator`, `StatusBarViewModel` | Page view models are kept for the session so drafts survive navigation; passwords are cleared when leaving a page |
| Messages | `DialogService`, `UserMessages` | Themed confirmation and error dialogs; known failures (disk full, busy, access denied) explained in plain words |

Validation uses `ObservableValidator` data annotations in the view models for instant feedback; the services
validate again, because the UI is never the protection.

## Runtime flow (desktop)

1. `App.OnStartup`: single-instance check → splash screen → load `appsettings.json` → create data folders → Serilog
   → register services → `IDatabaseInitializer.InitializeAsync()` (migrate, WAL, seed built-in roles).
2. `ShellCoordinator`: setup not done → **Setup window** (eight steps; `SetupService.CompleteSetupAsync` saves
   everything in one transaction and returns the owner's recovery key); otherwise → **Sign-in window**. The
   `AutomaticBackupScheduler` starts as well (checks every minute; does nothing until a schedule is saved).
3. Successful sign-in puts an `AuthenticatedUser` (id, role, permission set) in the singleton `UserSession`.
4. **Main window**: the user's theme is applied; the menu (Simple or Advanced) is built from the catalogue and the user's permissions; each page view model loads data through
   services, which re-check the permission (`Demand`) on every call.
5. A user with a temporary password sees only the Change Password page until it is changed; services also refuse
   all protected operations for such a session.
6. Sign-out or closing the window records an audit entry and returns to sign-in / exits.

Permission changes take effect at the user's next sign-in (the session holds a snapshot).

## Error handling and logging

- Business-rule violations: `DomainException`, `AppValidationException`, `PermissionDeniedException`,
  `NotFoundException` → message shown in the page's error banner.
- Anything else → logged with stack trace; the user sees a generic message. Global handlers catch dispatcher,
  AppDomain and unobserved task exceptions.
- Logs: `%ProgramData%\Apex\SolePOS\Logs\desktop-YYYYMMDD.log`, daily files, 30 days, 10 MB cap per file.
  Passwords and hashes are never logged.

## Help, support diagnostics and updates

- `Application/Help`: the topics (`HelpCatalog`) and search (`HelpSearch`) are code, so they work offline and a test checks that
  every button they name exists.
- `Application/Support`: `DiagnosticsService` (state of the data, also through the shop server), `SupportPackage`, `SupportLog`
  and `SupportRedactor`. The desktop's `ComputerInspector` adds this computer's devices.
- `Application/Updates`: `UpdateManifest`/`UpdateVerifier` (signature and rules) and `UpdateManager` (every step, with
  authorization). `IUpdateSource` (https) and `IUpdateLauncher` (starting setup) are implemented in Infrastructure.
  `UpdateManager` has no remote contract and is registered only on a standalone PC.
- `DatabaseInitializer` refuses data from a newer version and puts back the pre-upgrade copy when a migration fails.

## Dependencies

Verified against nuget.org on 2026-12-13. The 11.x lines of Microsoft packages target .NET 11 and are deliberately not used.

**In use now**

| Package | Version | Used by |
|---|---|---|
| CommunityToolkit.Mvvm | 8.4.2 | Desktop |
| Microsoft.EntityFrameworkCore / .Sqlite / .Design | 10.0.16 | Application / Persistence |
| Microsoft.Extensions.Hosting | 10.0.16 | Desktop |
| Serilog | 4.4.2 | Desktop, Api |
| Serilog.Extensions.Hosting | 10.0.0 | Desktop |
| Serilog.Sinks.File | 8.0.0 | Desktop |
| Serilog.AspNetCore | 10.0.0 | Api |
| xunit.v3 | 4.0.4 | Tests (runs on Microsoft.Testing.Platform, see `global.json`) |
| xunit.runner.visualstudio | 4.0.2 | Tests (Visual Studio Test Explorer) |
| Microsoft.NET.Test.Sdk | 18.13.0 | Tests |
| ZXing.Net | 0.16.11 | Unit tests only (Apache-2.0): reads the printed barcodes and QR codes back as a scanner would. The program itself encodes them in-house (`Domain/Catalog/BarcodeSymbols.cs`, `Code128.cs`, `Application/Receipts/QrCode.cs`) |
| dotnet-ef (tool) | 10.0.16 | Migrations |
| Npgsql.EntityFrameworkCore.PostgreSQL | 10.0.4 | Persistence.PostgreSql (network mode) |
| ClosedXML | 0.105.1 | Infrastructure (product Excel template, import and export; MIT) |

**Verified for later phases (not yet referenced)**

| Package | Latest stable | Phase |
|---|---|---|
| LiveChartsCore.SkiaSharpView.WPF | 2.2.0 | Reports & analytics |

Re-check versions and licences when each phase starts.

## Deployment modes

1. **Standalone** (default): Desktop + local SQLite file. No server, no internet, every module.
2. **Network** (optional, several billing counters): the desktop on each counter talks only to
   `Apex.SolePOS.Api` over https; the API is the only program that touches the central PostgreSQL database. The
   choice is made per computer (`network.json`, Server connection window) and read once at start-up; in network mode
   the desktop registers no database at all, so it cannot fall back to a second, independent database.
3. **Multi-branch** (future, not implemented): see below.

### The remote layer

The same application services run in both modes; only where they run changes.

```
 Desktop view model ──► I<Name>Service ──┬── standalone: the service itself (SQLite)
                                         └── network: RemoteServiceProxy ──https──► /api/rpc/{contract}/{Method}.{n}
                                                                                 └► the same service on the server (PostgreSQL)
```

- Every service has an interface (`I<Name>Service`, 56 contracts). `ServiceContracts.All` is the allow-list; only
  those interfaces can be called remotely. `RemoteMethods` names the few methods that work before sign-in (setup,
  public shop profile and logo, the sign-in methods) and those that never run remotely (API tokens, restoring a
  database, the server's own scheduled backups, the Windows task).
- `RemoteServiceProxy` (a `DispatchProxy`) sends the arguments as a JSON array; the server finds the method by
  `Name.ParameterCount`, sets the request's user and computer (`Workstation`), and calls the service, which checks
  permissions as always (`userContext.Demand`). Results come back as `{"r": …}`, file downloads as bytes; report
  cells keep their exact types (`TypedValueConverter`). `RemoteContractTests` walks every contract and fails on a
  type that would not travel.
- Errors cross as `RemoteFault` (kind, plain message, missing permission) and are thrown again on the counter as the
  same exception (`AppValidationException`, `PermissionDeniedException`, `BillChangedException`, …), so view models
  behave the same in both modes. Unexpected server errors are logged on the server and shown only as a generic
  message.
- **One posting at a time**: SQLite lets one transaction write at a time, and the services count on it (stock, balances and document
  numbers are read inside the transaction). `PostingLockInterceptor` gives PostgreSQL the same rule: every transaction first waits
  for one lock of the shop's database (`pg_advisory_xact_lock`). Lists, reports and backups do not wait.
- `ApiConnection` turns network failures into `ServerUnavailableException`, with `MayHaveCompleted` when a change was
  sent but no answer came. Postings carry idempotency keys and rows carry version numbers, so the retry the user
  makes cannot post twice, and two counters cannot sell the last pair twice (concurrent sale protection). The
  PostgreSQL connection does not retry by itself (`EnableRetryOnFailure` is deliberately off): a posting is never
  repeated behind the user's back.
- Each counter sends its machine name and terminal key (`X-Apex-Workstation`, `X-Apex-Terminal-Key`). The server
  treats a computer as its registered counter (branch, counter, cash drawer, audit stamp) only if the key's SHA-256
  matches `Terminals.KeyHash`; switching a computer off clears its key.
- Hosting: `UseWindowsService`, `/health`, `ServerBackupScheduler` (the automatic backups run on the server with
  `pg_dump`), `NetworkSecurity` (refuses plain HTTP to the network and SQLite on a network address).
- Moving a standalone shop: `DatabaseTransfer` copies every table of the model in reference order through EF Core
  (values unchanged, protection triggers suspended only for the copy and restored), `TransferValidation` compares
  the figures, `SqliteDataMigration` guards the original; the server command is `migrate-sqlite`.

### Multi-branch (future, not implemented)

Branches working offline are not supported, and no partial synchronisation is shipped. If they are needed later, the
design is: branch-local stock ownership (a branch posts only its own warehouses; inter-branch transfers are
documents sent and received), globally unique transaction IDs (already GUID v7 everywhere), a durable outbox and
inbox per branch (append-only, at-least-once, idempotent receipt, which the append-only ledgers and idempotency keys
already suit), and tested conflict resolution for master data (products, prices, customers).

