# Apex SolePOS

A Windows desktop point-of-sale and retail ERP for footwear retail. Any shop can use it: the owner enters the shop's
name, address, contact details and logo in the program. A separate edition carries the brand of **D House of Super Steps** (Quetta).

| | |
|---|---|
| Application | Apex SolePOS (edition for one shop: D House of Super Steps POS) |
| Engine | Apex SolePOS 1.0.1 |
| Developer | Apex Integrated Services (Pvt.) Ltd. |
| Support (WhatsApp) | 0371 2218055 · +92 371 2218055 · <https://wa.me/923712218055> |
| Currency / country | PKR · Pakistan |
| Display time zone | Asia/Karachi (all data stored in UTC) |

The system runs **fully offline** on an ordinary 64-bit Windows 10/11 PC or laptop (minimum Core i3, 4 GB RAM,
1366 × 768; recommended Windows 11, Core i5, 8 GB, SSD). Printers, barcode scanner, cash drawer, touchscreen, customer
display and internet connection are all optional and off until switched on.

## Status

This repository is at **Prompt 29: production-readiness audit**. It is not released yet: see
[docs/PRODUCTION_READINESS.md](docs/PRODUCTION_READINESS.md). What works today:

- Eight-step first-run setup wizard: installation mode, business and tax details, owner account, opening cash and
  bank balance, devices (printers, cash drawer, scanner), automatic daily backups
- Sign-in with show/hide password, "remember my username" (never the password), lockout after 5 failed attempts,
  forced password change for temporary passwords, optional 6-digit PIN for staff
- Owner recovery with a single-use recovery key written down at setup (no master password, no developer backdoor)
- User management with eight built-in roles (Owner, Administrator, Manager, Cashier, Inventory Manager, Purchase Officer, Accountant, Auditor), custom roles, a searchable permission editor, manager approval, screen lock and session control; permission checks inside every application service
- Products by article number: add/change/copy articles with sizes, colours and widths in bulk, automatic SKUs,
  optional manufacturer or generated Code 128 barcodes, photos, bulk price and cost changes with history, a colour ×
  size stock matrix with approved opening stock, Excel template/import (with preview)/export, F3 article search
- Stock by location: ledger, adjustments, transfers, counts, alerts and reports; purchases, supplier accounts and payments
- Point of sale with several ways of paying, held bills and receipts; returns and exchanges against the original invoice
- Cashier shifts: opening and closing counts, cash entries, hand-over, cash reports
- Expenses: quick entry, bills to pay, approval, reversal, receipts, vouchers, budgets, regular expenses and reports; the
  owner's drawings and capital kept apart; every posting in a double-entry journal
- Accounts: profit on the dashboard, profit and loss, balance sheet, trial balance, cash flow, gross profit by article, size,
  colour, category and brand; vouchers, customer payments, gift cards, bank reconciliation, month and year closing
- Customers: profiles, history, statements, credit, reminders; loyalty points, membership levels, VIP discount and gift cards;
  receipts as PDF, through WhatsApp (opened by a person) or by e-mail
- Promotions: 14 kinds of offer found by the till by itself, coupon codes, seasonal collections, lowest-price protection, reports
- Employees: staff records, attendance and leave, salesperson on the bill, sales targets, commission by rule, salaries, reports
- Categories and brands (16 footwear categories to start), managed by the owner
- Business settings (name, branch, address, shop contact, tax registration, exchange policy, receipt footer, logo)
- Backup and restore: whole-business backups on demand, daily, weekly, monthly and on closing (consistent online copy,
  compressed, checksums, optional AES-256 password protection), extra copies to USB, SSD, network or cloud folders,
  history and failure alerts, an optional Windows task for backups while the program is closed, and a checked in-app
  restore with a safety copy and automatic roll-back ([docs/RECOVERY.md](docs/RECOVERY.md))
- Append-only audit log (protected in code **and** by database triggers)
- Dashboard: for the owner today's and the month's results, stock, money, alerts, charts and article advice by period and branch; for
  a cashier the shift, held bills, own sales and a stock search, never cost or profit. Help and Support page with the developer's WhatsApp support button
- Reports: 81 sales, stock, purchase, customer, expense, financial and administration reports on one page, with search,
  filters, sorting, groups, pages and totals; saved to Excel, CSV or PDF or printed on A4 with the shop's logo and page numbers
- Receipts: sale, return, exchange and customer payment receipts and supplier payment vouchers on 58 mm or 80 mm rolls or
  A4/A5 invoices with the official logo (black-and-white dots on thermal rolls), prominent article numbers, a barcode or QR
  code, print preview, printer choice, copies, PDF with a clickable software-support link, and reprints that keep the shop
  details of the day of the sale
- Optional shoe box labels: logo, article number and size in large bold letters, colour, name, price and an optional
  barcode or QR code (manufacturer EAN/UPC as stored, or the SKU as Code 128); 50×25 to 70×50 mm or custom sizes on
  label printers or A4 sheets, by article, size, search or goods received, with preview, copies, dots-per-inch setup and a
  print history. The shop works fully without barcodes
- Pakistan settings: PKR, Asia/Karachi time, dates as dd-MMM-yyyy; optional Urdu (menus, page titles, till totals, customer
  display and bilingual receipts) with a right-to-left layout
- Sales tax: tax groups with dated rates (no built-in rate), prices with or without tax, exempt articles, rounding and
  discount rules, tax given back on returns, a tax report; an optional FBR reporting module (queue, retries, error history,
  reconciliation) that stays off until the official integration is verified
- The official logo throughout, an application icon from its symbol, a splash screen and installer images
- Light and dark themes in the brand colours, reusable WPF styles, keyboard shortcuts, inline validation
- Simple and Advanced menus (switchable for roles allowed the advanced menu), status bar with branch, database
  and backup status
- Optional devices, each switched on and tested in Settings › Devices: receipt printer (Windows driver, optional ESC/POS
  test), automatic receipt printing, cash drawer (three documented opening commands), label printer (sample label),
  USB barcode scanner (scan test; scans work anywhere on the till), customer display on a second screen (logo, item,
  size and colour, price, running total, final amount, thank-you). A missing or failing device never stops a sale

The accounting assumptions
wait for review by the customer's accountant ([docs/ACCOUNTING_RULES.md](docs/ACCOUNTING_RULES.md), section 9).
See [docs/IMPLEMENTATION_STATUS.md](docs/IMPLEMENTATION_STATUS.md) for the full roadmap.

## Quick start (developers)

Requirements: Windows 10/11 x64, .NET SDK 10.0.102 or later (pinned in `global.json`).

```powershell
dotnet build ApexSolePOS.sln
dotnet test --solution ApexSolePOS.sln
dotnet run --project src/Apex.SolePOS.Desktop
```

On first start the app creates its database in `%ProgramData%\Apex\SolePOS\Data` and opens the setup window.
To use another folder, set `Storage:DataRoot` in `src/Apex.SolePOS.Desktop/appsettings.json`.

> If drive C: is full, dot-source `build/dev-env.ps1` (PowerShell) or source `build/dev-env.sh` (Git Bash) first;
> they move the NuGet cache and temp files into `.build-cache/` on the project drive.

Release build and installer: see [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md).

## Solution layout

```
ApexSolePOS.sln
src/
  Apex.SolePOS.Domain          Entities and business rules (no dependencies)
  Apex.SolePOS.Application     Use-case services, authorization, DTOs
  Apex.SolePOS.Infrastructure  Password hashing, file-system paths
  Apex.SolePOS.Persistence     EF Core DbContext, SQLite, migrations, backup
  Apex.SolePOS.Desktop         WPF application (MVVM)
  Apex.SolePOS.Reporting       Receipts, PDF/Excel reports (later phase)
  Apex.SolePOS.Hardware        Printers and optional devices
  Apex.SolePOS.Api             ASP.NET Core API for network deployments (foundation only)
tests/
  Apex.SolePOS.UnitTests
  Apex.SolePOS.IntegrationTests
Assets/      Branding (official logo), Icons, Templates
installer/   Inno Setup script, licence agreement, release notes
build/       Publish, brand-asset (icon, splash, installer images) and environment scripts
docs/        Project documentation
```

## Documentation

- [Architecture](docs/ARCHITECTURE.md)
- [Database](docs/DATABASE.md)
- [Implementation status and roadmap](docs/IMPLEMENTATION_STATUS.md)
- [Deployment](docs/DEPLOYMENT.md)
- [Accounting rules](docs/ACCOUNTING_RULES.md)
- [Security](docs/SECURITY.md)
- [Testing](docs/TESTING.md)
- [User guide](docs/USER_GUIDE.md)
- [Production readiness](docs/PRODUCTION_READINESS.md), [known limitations](docs/KNOWN_LIMITATIONS.md)
- [Hardware compatibility](docs/HARDWARE_COMPATIBILITY.md), [customer acceptance checklist](docs/CUSTOMER_ACCEPTANCE_CHECKLIST.md)
- [Guidance for contributors and AI agents](AGENTS.md)

## Licence

Proprietary software of Apex Integrated Services (Pvt.) Ltd. All rights reserved.
The D House of Super Steps name and logo belong to their owner and are used with permission.
