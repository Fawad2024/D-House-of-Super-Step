# AGENTS.md — working on Apex SolePOS

Instructions for developers and AI coding agents. Read this before changing code.

## Commands

```powershell
dotnet build ApexSolePOS.sln                      # must finish with 0 warnings (warnings are errors)
dotnet test --solution ApexSolePOS.sln            # all tests must pass
dotnet run --project src/Apex.SolePOS.Desktop     # run the desktop app
dotnet tool restore                                # once, for dotnet-ef
dotnet dotnet-ef migrations add <Name> -p src/Apex.SolePOS.Persistence -s src/Apex.SolePOS.Persistence -o Migrations
dotnet dotnet-ef migrations add <Name> -p src/Apex.SolePOS.Persistence.PostgreSql -s src/Apex.SolePOS.Persistence.PostgreSql -o Migrations
```

If drive C: has no free space, run `. .\build\dev-env.ps1` first (moves NuGet cache and temp to `.build-cache/`).

## Layering (enforced by project references)

`Domain` ← `Application` ← `Infrastructure` / `Persistence` (← `Persistence.PostgreSql`) ← `Desktop` / `Api`

- **Domain**: entities, invariants, constants. No EF, no UI, no I/O.
- **Application**: one service class per area. Every public method that reads or changes protected data calls
  `userContext.Demand(Permissions.X)` first. Services create a short-lived `IAppDbContext` per call.
- **Persistence**: EF Core configuration, migrations, SQLite specifics.
- **Desktop**: WPF + CommunityToolkit.Mvvm. View models call application services only; no EF in the UI.

## Non-negotiable rules

1. Money is `decimal` everywhere. Round with `Money.Round` (2 dp, half away from zero). Never `double`/`float`.
2. Stock and financial changes run inside one database transaction together with their ledger rows.
3. Posted financial and stock records are never updated or deleted. Corrections are reversing entries.
   Mark such entities with `IAppendOnly` (ledgers) or derive from `PostableDocument` (documents); `IntegrityRules`
   declares the triggers and a separate migration creates them with `IntegritySql` (SQLite drops triggers when it
   rebuilds a table at the end of a migration). Money on SQLite is stored in integer minor units: do not multiply two
   money columns in a LINQ query that runs in SQL.
4. Prevent duplicate postings: idempotency keys / unique document numbers on sales and payments; commands are
   `AsyncRelayCommand` (no concurrent execution) so a double click cannot post twice.
5. Authorization lives in application services. Hiding a button is a convenience, never the protection.
6. Timestamps are stored in UTC (`TimeProvider`, never `DateTime.Now`); display through `DisplayTimeZone`.
7. Passwords: `IPasswordHasher` only. Never log passwords or hashes. No hard-coded production credentials.
8. Every schema change is a migration for **both** providers (SQLite in `Persistence`, PostgreSQL in
   `Persistence.PostgreSql`). `DatabaseTests` and `PostgreSqlSchemaTests` fail if the model and migrations differ;
   `SchemaReferenceTests` fails until `docs/DATABASE_SCHEMA.md` is regenerated (`APEX_UPDATE_SCHEMA_DOC=1`).
9. No fake screens or placeholder buttons: every visible button performs a real action. Modules of later phases
   appear in the menus only as disabled entries with a "Soon" badge (from `NavigationCatalog`), never as pages.
   Do not seed fictional transactions; only reference data (roles, permissions) is seeded.
10. Keep it light: target PCs have 4 GB RAM. No heavy UI frameworks; virtualise long lists; dispose contexts. Queries must
    stay quick with a million sale lines: join from the documents of the period to their lines (not `lines.Where(l => sales.Any(…))`),
    no `FirstOrDefault` inside a loop. Measure with `tools/Apex.SolePOS.Benchmark` (docs/TESTING.md).
11. Errors: business-rule violations throw `AppValidationException`/`DomainException` (message shown to the user);
    anything else is logged by Serilog and shown as a generic message.
12. Preserve the official logo exactly (`Assets/Branding/d-house-of-super-steps-logo.jpg`): scale only, never crop,
    recolour or stretch. Derived images come from `build/New-BrandAssets.ps1`; printed output uses `BrandLogo`.
13. UI colours come from the theme dictionaries through `DynamicResource` (no hard-coded colours in pages, so the dark
    theme works; text on the logo's own panel uses `Brand.LogoText*` on `Brand.LogoBackground`). A new brush key goes into both `Colors.Light.xaml` and `Colors.Dark.xaml`; `ThemeColorTests` checks
    contrast. Use the shared styles in `Themes/Controls.xaml` and show messages in plain, non-technical language.

14. The engine names no customer: shop names, addresses, logo, icon, installer identity and the licensing policy live in
    the brand pack `Brands/<id>/` (`brand.json`, `Brand.props`; chosen with `-p:ApexBrand`) and are read through
    `BrandInfo.Current` / `BrandingOptions`. The default pack `apex-solepos` is the general
    edition: it names no shop, and each owner enters name, address and logo in setup or Settings. Licence signing keys never enter the repository; only public keys go into
    `LicensePublicKeys`. An ended licence may make records read-only, never delete or lock them.

## Permanent rules of the owner (check after every phase)

- Do not introduce fake production data.
- Do not remove working features to pass tests.
- Do not perform destructive database migrations.
- Do not claim unexecuted tests passed.
- Do not modify the supplied original logo.
- Do not expose confidential financial data to cashiers.
- Do not make specialized POS hardware mandatory.
- Do not add unnecessary internet dependencies.
- Keep the application simple, responsive, maintainable and user-friendly.

## Conventions

- C# latest, nullable enabled, file-scoped namespaces, `sealed` by default.
- IDs are `Guid.CreateVersion7()`; tables use plural PascalCase names.
- New permission → add to `Permissions` (code + description), grant defaults in `SystemRoles`, enforce in the service,
  add a test proving a role without it is refused.
- New audit action → constant in `AuditActions`, recorded in the same `SaveChanges` as the change.
- Tests: unit tests for pure logic; integration tests use `TestHost` (real SQLite file, real migrations); screens are tested in `DesktopTests` with the
  mock shop (`Shop.Run`). A new button needs a test in `<Screen>Tests.cs` (`CompletenessTests` checks it). Dialogs, printing and starting programs go
  through `WindowsShell`, so a test never prints, sends or opens anything.

## Definition of done

Build with 0 warnings, all tests green, new behaviour covered by tests, docs updated
(`docs/IMPLEMENTATION_STATUS.md` at minimum), and no placeholder UI.
