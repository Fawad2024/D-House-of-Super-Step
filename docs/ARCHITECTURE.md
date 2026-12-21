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
- Logs: `%ProgramData%\ApexSolePOS\Logs\desktop-YYYYMMDD.log`, daily files, 30 days, 10 MB cap per file.
  Passwords and hashes are never logged.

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

1. **Standalone** (current): Desktop + local SQLite file.
2. **Local network** (planned): Desktop clients call `Apex.SolePOS.Api`, which uses PostgreSQL. Application
   services are reused unchanged. Already in place: bearer-token sign-in (`/api/auth/sign-in`, `/api/auth/sign-out`,
   `/api/me`, `/api/users`, `/api/roles`, `/api/sessions`); `ApiAuthentication` resolves the token to the session and
   current permissions on every request into `RequestUserContext` (an async-local `IUserContext`), and `ApiErrors`
   maps permission errors to 401/403, business rules to 400 and other errors to a logged 500.
3. **Multi-branch** (future): each branch runs standalone or network mode; controlled synchronisation of
   append-only ledgers (GUID v7 keys, no in-place edits) to a head office.
