# Security

## Authentication

- Accounts are local to the database. The first account is created during first-run setup and gets the **Owner**
  role; there are **no default or hard-coded credentials**.
- Passwords are hashed with **PBKDF2-HMAC-SHA256, 600,000 iterations, 128-bit random salt, 256-bit hash**
  (`Pbkdf2PasswordHasher`), compared in constant time. Hashes created with a lower work factor are upgraded
  automatically at the next successful sign-in.
- Password policy: at least 8 characters, at least one letter and one digit, not equal to the username.
- Lockout: 5 consecutive failures lock the account for 15 minutes. Wrong passwords, wrong PINs and wrong recovery
  keys all count towards the same limit. An administrator's password reset also unlocks.
- **Rate limiting per computer**: 10 failed attempts within 10 minutes from one computer (any usernames, including
  PINs, recovery keys and manager approvals) pause sign-in there for 10 minutes. Refused attempts are recorded as
  `RateLimited` and audited (`auth.signin_rate_limited`) but do not touch the accounts, so nobody can lock out
  someone else's account from a paused computer.
- Unknown usernames take the same time and return the same message as wrong passwords (no username discovery).
- Passwords set by an administrator are temporary: the user must choose a new password before doing anything else
  (enforced by the services, not just the UI).

- **Sign-in history and sessions.** Every attempt (password, PIN, recovery key; success or failure, with the
  outcome code and computer name) is written to `LoginHistories`, which is append-only. A successful sign-in opens a
  row in `UserSessions` (computer, branch, terminal); signing out ends it with the reason. Neither table holds a
  password, PIN, key or hash; an unknown username is recorded as typed so repeated guessing is visible.

- **Remember my username** stores only the username, in `%LOCALAPPDATA%\ApexSolePOS\sign-in.json` (per Windows
  user). Passwords, PINs and recovery keys are never stored in readable form anywhere.

### Sessions, expiry and screen lock

- Every sign-in opens a `UserSessions` row with an expiry (12 hours by default, 1–24, `security.session_hours`).
- The desktop checks its session every 15 seconds. It signs the user out, with the reason, when the session has
  expired, was ended by an administrator, or the user's access changed. The services also re-check the database on
  every protected change (`AccessControl.DemandCurrentAsync`), so a stale screen cannot act on old permissions.
- **Screen lock**: after 5 minutes without use (1–120, `security.auto_lock_minutes`) or with Ctrl+L, the window is
  covered and everything behind it is disabled. Open work stays; typed passwords are cleared. Only the same user can
  unlock, with their password or PIN. Wrong entries count towards the lockout, and a lockout ends the session.
  Locking and unlocking are audited.
- Administrators see the open sessions of each person and can end one or all of them (`auth.session_terminated`).

### Manager approval (re-authentication)

- A restricted action can be approved by another person who holds the needed permission, by entering their own
  username and **password** (never a PIN). Self-approval is refused.
- Each approval is an append-only `ManagerApprovals` row with the action, permission, requesting user and employee,
  approving user and employee, reason, record and computer. Refusals are audited (`auth.approval_refused`); wrong
  manager passwords count towards the manager's lockout and the computer's rate limit.
- In use today for **unlocking a locked account** at the sign-in screen (`users.unlock`); the approver must have at
  least the locked person's access.
- Also used for **opening stock** entered by someone without "Approve stock adjustments"
  (`inventory.approve_adjustment`); the approval is linked to the posted stock adjustment.
- At the till (Prompt 09) for a **discount** above the cashier's limit (`sales.discount_override`; linked to the sale
  in `Sales.DiscountApprovalId`), and for **cancelling a bill or throwing away a held bill** by someone without
  "Cancel draft sale" (`sales.cancel_draft`). The manager's password is cleared from the screen after each attempt
  and when the cashier leaves the page.

### API tokens

- `POST /api/auth/sign-in` returns a bearer token: 32 random bytes. Only its SHA-256 is stored
  (`UserSessions.TokenHash`), so a copy of the database does not reveal live tokens.
- Each request re-reads the session and the user's current permissions. A token stops working when the session is
  ended, expires, is idle for 30 minutes (API sessions; a counter's desktop session follows the desktop's screen lock
  and expiry), or the user's access changes. Answers are 401 (not signed in or session
  ended), 403 (permission missing), 400 (business rule), 429 (sign-in paused).

### Optional sign-in PIN

- Off by default; an Administrator turns it on in Settings (`security.pin_signin_enabled`, audited).
- Exactly 6 digits; repeated or sequential PINs (111111, 123456, 654321) are refused. Stored with the same
  PBKDF2 hasher as passwords.
- Only for people **without** administrative permissions (`users.manage`, `roles.manage`, `roles.permissions`,
  `settings.manage`, `backup.restore`). The service refuses to set a PIN for them, and sign-in by PIN is refused even
  if a PIN were written into the database directly. An administrator can remove anyone's PIN.
- Setting a PIN requires the user's current password. A PIN is never accepted while the account must change its
  password. An administrator's password reset removes the user's PIN.
- PIN sign-in needs the username too (no PIN-only accounts) and returns the same generic error as passwords.

### Owner recovery (no backdoor)

- At the end of setup the owner receives a **recovery key**: 25 random characters (Crockford base-32, about 125
  bits) from `RandomNumberGenerator`, shown once. Only its PBKDF2 hash is stored (`Users.RecoveryKeyHash`).
- **Forgot password?** on the sign-in screen accepts an administrator username, the key and a new password. Only an
  active account with `users.manage` and a key can be recovered; every other case gets the same generic message
  and runs a dummy hash so the timing is the same.
- The key is **single use**: a successful recovery sets the new password, unlocks the account and replaces the key
  with a new one, shown once. Administrators can also replace their key from **Change password** (current
  password required).
- Wrong keys count towards the lockout, and recovery is refused while the account is locked.
- Successes and failures are audited (`auth.account_recovered`, `auth.account_recovery_failed`).
- There is **no master password, developer password or hidden reset**. The developer cannot unlock an account.
  Someone with full access to the database file could replace a hash directly, which is why the PC and its backups
  must be protected (see Data protection).

## Authorization

- Role-based permissions (`Permissions.cs`): 77 permissions in eight categories. Built-in roles Owner,
  Administrator, Manager, Cashier, Inventory Manager, Purchase Officer, Accountant and Auditor (`SystemRoles.cs`),
  plus custom roles. A user may hold several roles (`UserRoles`); the permissions are the union. The `Permissions`
  table lists every code with its category and name and is synchronised from the code at each start.
  `UserBranches` records the branches (and optional fixed counter) a user works in.
- **Owner**: always holds every permission; the role cannot be edited or deleted. The Administrator role has
  everything except the owner-confidential items (gross and net profit, financial balances, confidential expenses,
  salaries, closing periods).
- **Cashier** by default: dashboard, create/hold/resume sales, authorised exchanges, own shift, view available stock. It has
  none of: purchase costs, profit, balances, supplier costs, expenses, salaries, financial reports (unit-tested).
- **Every application service method checks the permission itself** (`IUserContext.Demand`). The desktop UI hides
  what a user cannot do, but hiding is never relied on: integration tests call services directly as a Cashier and
  verify they are refused.
- **No privilege escalation** (`AccessControl`, enforced in the services and therefore also in the API):
  - nobody can give a role, or a permission to a role, that they do not hold themselves;
  - nobody can manage an account whose permissions exceed their own;
  - only an owner can give the Owner role or manage an owner; the last active owner cannot be disabled or demoted;
  - nobody can edit a role they hold (except an owner), and nobody can edit the Owner role;
  - nobody can change their own roles, status or branches.
- Changes to a user's roles, branches, status, password or forced-change flag, and changes to a role's
  permissions, **end the affected sessions at once** (reason `AccessChanged`). Each change is audited with what was
  added and removed.
- **Menus are not protection.** The Simple and Advanced menus only decide which entries are shown. The advanced menu
  needs the `navigation.advanced` permission (Administrator and Manager by default): `UserPreferencesService`
  refuses to save it for other roles, and the effective menu falls back to Simple when the permission is removed.
  Every page still calls services that check their own permission, in either menu.
- **Products and stock** (Prompt 06): viewing articles needs "View stock"; adding, copying and importing need "Add
  products"; changing details, photos, barcodes and sizes needs "Edit products"; retail prices need "Change prices";
  **purchase costs are only shown to, and only changed by, people with "View purchase costs"** (the services leave
  the cost out of lists, details, price history, movements and Excel exports for everyone else). Categories and
  brands need "Manage categories" (`inventory.manage_categories`, granted to Owner, Administrator and Inventory
  Manager). Excel export needs "Export data". Opening stock needs "Adjust stock" plus either "Approve stock
  adjustments" or a manager's approval with their password; it is a posted, append-only stock adjustment with ledger
  rows, never an overwrite of the quantity.
- **Inventory** (Prompt 07): the stock screen, alerts and reports need "View stock"; adjustments and counting need
  "Adjust stock"; posting an adjustment at once, and approving or rejecting one, needs "Approve stock adjustments";
  approving or sending back a count needs "Approve stock count"; preparing, dispatching and receiving transfers needs
  "Transfer stock"; approving a transfer and completing a short one needs the new "Approve transfer"
  (`inventory.approve_transfer`: Manager, Inventory Manager); adding, renaming and switching off stock locations needs
  the new "Manage stock locations" (`inventory.manage_locations`: Inventory Manager). Values, average costs, the
  valuation and reconciliation reports need "View purchase costs"; Excel export needs "Export data". Integration
  tests call each service as a role without the permission and check it is refused.
- **Purchasing and suppliers** (Prompt 08): opening the Purchases and Suppliers pages needs the new "View purchases
  and suppliers" (`purchasing.view`: Manager, Inventory Manager, Purchase Officer, Accountant, Auditor). Adding and
  changing suppliers needs the new "Manage suppliers" (`purchasing.manage_suppliers`: Manager, Purchase Officer,
  Accountant); the opening balance and credit limit also need "View supplier cost". Entering purchases, bills and
  orders needs "Create purchase"; approving and closing orders "Approve purchase"; receiving goods "Receive goods";
  returns "Process supplier return"; payments "Supplier payment"; a new retail price on a purchase "Change prices".
  **Amounts (prices, totals, balances, ageing) are left out by the services for anyone without "View supplier cost"**
  (balances and statements are also shown to people who may pay suppliers), so an Inventory Manager can receive an
  order without seeing what it cost. Integration tests call each service as a role without the permission.
- **Point of sale** (Prompt 09): the till and the sale history need "Create sale". Holding and resuming bills need
  "Hold sale" / "Resume held sale"; cancelling a bill needs "Cancel draft sale" or a manager. Discounts: "Apply
  discount" up to the shop's limit (Settings → Till), the new "Approve large discounts" (`sales.discount_override`:
  Manager) for any discount; otherwise a manager approves at the till. Registering a customer is allowed with "Create
  sale", but a credit limit needs the new "Set customer credit limits" (`sales.credit_limit`: Manager, Accountant).
  Without the new "View all sales" (`sales.view_all`: Manager, Accountant, Auditor) a person sees only their own sales
  of today. A cashier may print their own receipt for 15 minutes after the sale; later copies need "Reprint invoice"
  and are audited. **The till never receives purchase costs**, and the sale history shows cost and profit only with
  "View profit" or "View gross profit". Prices, stock, credit limits and gift card balances are checked again by
  `SaleService` when the sale is completed, whatever the screen showed.
- **Returns and exchanges** (Prompt 10): the page opens with "Process return" (`sales.return`: Owner, Administrator,
  Manager) or "Exchange items" (`sales.exchange`: also Cashier). A cashier can therefore exchange but never pay money
  back. Outside the shop's refund or exchange period, or for a refund above the approval amount (Settings → Returns
  and exchanges), "Approve refunds" (`sales.approve_refund`: Owner, Administrator, Manager) is needed, or a manager
  approves with username and password at the desk (stored in `ManagerApprovals` and on the return). `ReturnService`
  checks again inside the posting transaction: the pieces left to return, the refund amount and the money that may
  go back, so a stale screen or two counters can never refund twice. Without "View all sales" the refund history
  shows only the person's own returns of today; cost only with a cost permission. Return receipts follow the
  reprint rules of sale receipts, and changing the return policy is audited.
- **Cash and shifts** (Prompt 11): opening, counting and closing a shift and entering till expenses needs "Open and
  close shifts" (`sales.shift`: Manager, Cashier). Cash added or taken out, petty cash, bank deposits, entries above the
  limit and closing differences above the limit need "Approve cash" (`sales.approve_cash`: Manager) or a manager's
  username and password at the counter. Cash reports need "View cash reports" (`sales.cash_reports`: Manager,
  Accountant, Auditor). At a hand-over the incoming cashier confirms with their own password.
- **Expenses** (Prompt 12):
  - entering needs "Create expense" (`accounts.create_expense`: Manager, Accountant); without "View expenses" or
    "Approve expense" a person sees only the expenses they entered themselves;
  - an expense above the shop's limit (Settings → Expenses; **default 0: every expense**), every reversal, and drawer
    cash above the cash limit need "Approve expense" (`accounts.approve_expense`: Accountant, Administrator, Owner) or
    someone who has it approving with username and password on the spot; without either, the expense waits and is not in
    the accounts until it is approved;
  - salary and commission need "View salaries", confidential categories "View confidential expenses". The services leave
    those rows out of lists, reports, exports and receipts for everyone else, the report says that something is not
    included, and the audit log and the shift's cash entry do not name them;
  - categories, budgets and regular expenses need the new "Set up expenses" (`accounts.manage_expenses`: Accountant,
    Administrator);
  - money the owner takes out or puts in needs the new "Owner's money" (`accounts.owner_money`: Owner, Accountant; not
    the Administrator);
  - a recorded expense, its payment and its receipts cannot be changed or deleted, in the program or with direct SQL.
- **Accounts** (Prompt 13):
  - costs, profit, balances, ledgers, statements and vouchers need both "View financial reports" and "View profit" (Owner,
    Accountant, Auditor; not the Administrator or Manager);
  - each group of dashboard figures has its own permission: "View sales", "View gross profit", "View net profit", "View
    purchase costs" and "View financial balances". The service leaves out what a person may not see; it is not only
    hidden on the screen;
  - entering vouchers, accounts, banks, balances from before, bad debts and bank matching needs "Post journal" (Owner,
    Accountant);
  - receiving customer payments and selling gift cards needs "Receive customer payments" (Manager, Accountant);
  - closing and opening months and closing a year needs "Close period" (Owner only, unless granted);
  - private expenses (salaries, confidential) are one combined line for people who may not see them, so the totals stay
    right without naming them;
  - a closed month refuses every posting, in the services and with a database trigger. Vouchers, customer entries and
    journal entries cannot be changed or deleted, also not with direct SQL;
  - every voucher, reversal, closing, opening, new account and bank match is in the audit log.
- **Customers and loyalty**: the Customers page needs "View customers" (`customers.view`: Manager, Accountant, Auditor);
  changing customers and preparing reminders needs "Manage customers" (`customers.manage`: Manager, Accountant); rules,
  levels, corrections and expiry of points need "Manage loyalty programme" (`customers.loyalty`: Owner and Administrator).
- **Promotions** (Prompt 15): the page and its reports need `promotions.view` (Manager, Accountant, Auditor); adding or changing
  offers, coupons and collections needs `promotions.manage` (Manager). Letting an offer sell below the lowest price also
  needs "Approve large discounts". The profit in the reports needs the permission to see profit. The till works the offers out
  again when the sale is posted: what the screen sends is never trusted, and a different total refuses the sale. Offers left
  out by the cashier, coupons and sales below the lowest price are written in the audit log. Made coupon codes are random.
  Credit limits and opening balances keep their own permissions. Cashiers register customers and use points at the till but
  do not open profiles.
- **Employees** (Prompt 16): the page needs `employees.view` (Manager, Accountant, Auditor), changing staff and targets
  `employees.manage` (Manager), attendance and leave `employees.attendance` (Manager), recording and paying salaries and
  commission `employees.pay` (Accountant). **Salaries, commission rules, commission and pay also need "View salaries"**: without it
  the services leave them out of every answer and refuse to take them. People see only the staff of the branches they work in. The
  activity log names who changed a salary or commission, never the amount.
- **Dashboard** (Prompt 17): `DashboardService` and `DashboardAnalysisService` leave out every figure the person may not see; a cashier gets
  no shop sales, cost, profit or balances, only their own bills of today. Net profit and expenses need "View net profit", salespeople also
  `employees.view`; salaries are one line "Private expenses" without "View salaries". A branch the person does not work in is refused.
- **Reports** (Prompt 18): `ReportCenterService` demands every permission a report needs before it runs (sales reports: "View all sales" and
  "See sales on the dashboard"; stock value also "See purchase costs"; purchases: "View purchases" and supplier costs; customers, expenses,
  books: their own; administration: "View audit log", cashier shifts "Cash reports"). The list on the page shows only allowed reports, but
  that is a convenience. Saving to Excel, CSV or PDF needs "Export data" (`data.export`); each file (`reports.exported`) and each print
  (`reports.printed`) is written in the audit log with the report, period and number of rows. CSV cells that begin with `=`, `+`, `-` or `@`
  get an apostrophe so a spreadsheet never runs them as a formula.
- **Messages to customers**: a receipt is shared only when the customer asked for it, and a reminder is prepared only for a
  customer who agreed; `ReceiptSharingService` and `CustomerService` check this, not only the screen. The program never
  sends a WhatsApp message. Each prepared message and each e-mail, sent or failed, is in the audit log.
- **Receipts** (pictures and PDF up to 2 MB) are stored in the database. A picture is re-encoded before it is stored, and
  a file is opened only as the kind its content shows (JPEG, PNG or PDF), never by the name it came with.
- **Payment data**: no card number is ever stored — a card reference with 12 or more digits in a row is refused, and
  only the slip or approval number is kept. Card and wallet payments are recorded by hand; nothing is sent to a
  payment provider.
- A new default permission is granted to the built-in roles once, when a database created by an older version is
  upgraded (tracked in the `security.default_permissions_applied` setting). If an administrator later removes it
  from a role, it is not granted again.

## Audit trail

Every entry (Prompt 24) keeps: an **event ID** (`Id`), the **date and time** (UTC, shown in Pakistan time), the **user**,
the **branch** and **counter** of the computer (from its registered terminal, otherwise the default branch; stamped by
the database context when the entry is saved), the computer name, the **action**, the **record** it concerns
(type and ID), the **values before and after** the change where they matter, the **reason** and the **approving
manager** when a manager approved it. Old and new values are short "name: value" pairs (JSON in `OldValues` /
`NewValues`, at most 2 000 characters); purchase costs are stored under names starting with "Cost" and the audit page
shows them as "(hidden: purchase cost)" to anyone without "View purchase costs".

| Event | Action code | Before/after, reason, approver |
|---|---|---|
| Login success / failure / lockout | `auth.login_succeeded`, `auth.login_failed`, `auth.locked_out` | the typed username only, never the password |
| User creation, disable, roles | `users.created`, `users.deactivated`, `users.role_changed` | name and roles; active yes/no; roles before/after |
| Permission changes | `roles.permissions_changed` | permissions removed / added |
| Password reset | `users.password_reset` | no values (a password is never recorded) |
| Product, article number, retail price, purchase cost | `products.updated`, `products.variant_updated`, `products.prices_changed`, `products.costs_changed` | article number, name, retail, wholesale, lowest price, cost before/after; bulk changes keep the reason |
| Discount and refund approvals | `approvals.granted`, `approvals.refused` | permission, record, reason, approving manager |
| Stock adjustments | `inventory.adjustment_posted` | number, pieces, warehouse, reason, approving manager |
| Sale completion | `sales.sale_completed` | invoice, pairs, total, discount, tax, amount on account, discount approver |
| Sale reversal | `sales.return_posted`, `sales.exchange_completed` | return/exchange numbers, value, refund, reason per line, approver. A posted sale is never edited or deleted: it is reversed by a return |
| Expense posting | `expense.posted` | number, category, amount, paid, approver |
| Supplier and customer payments | `purchasing.payment_posted`, `accounts.customer_payment` | number, party, amount, method, balance |
| Financial journal posting | `accounts.voucher_posted` (and the journal number in every posting entry) | number, journal, date, amount, description |
| Backup creation, database restoration | `backup.created`, `backup.restored`, `backup.failed` | file, destination |
| System configuration changes | `settings.changed`, `tax.settings_changed`, `fbr.settings_changed`, `labels.settings_changed` | every changed setting before/after; secrets only as "(changed)" |
| Licence activation | `license.activated`, `license.rejected` | licence ID, customer, type, scope, computers, expiry, the licence it replaces; for a refused file the reason (changed, another installation, already ended) |
| Program updates and support files | `updates.automatic_check_changed`, `updates.rejected`, `updates.started`, `updates.installed`, `updates.not_installed`, `support.package_prepared` | versions, reason of a refusal, backup file |

- Sign-in success/failure/lockout, sign-out, setup, opening balances, password changes and resets, PIN set and
  removed, recovery keys created, account recovery (success and failure), user creation/activation/role changes,
  settings and logo changes, and manual and automatic backups (automatic ones as user "System") are recorded with
  UTC time, user and computer name.
- Receipts printed again (sales, returns, customer payments, supplier vouchers) and changes to the receipt settings are
  recorded. A receipt needs the permission of its document; the payment receipt of a customer needs "Receive customer
  payments", and the receipt settings need "Manage settings".
- Labels (Prompt 20) need "Print labels" (`inventory.print_labels`: Owner, Administrator, Manager, Inventory Manager,
  Purchase Officer); the label setup is saved only with "Manage settings". Every printing is recorded in the label print
  history (append-only, triggers) and the activity log ("Labels printed", "Label setup changed"). A printed code must be
  the item's own barcode or SKU, so a label never carries a code the till would not find.
- Devices (Prompt 21) are chosen only with "Manage settings" and recorded as "Settings changed" (printers, scanner, drawer
  and its opening command, customer display). Device tests send nothing but test pages and the drawer command to a printer
  on this computer. The customer display shows only the current bill and the shop's name and logo (never customer details),
  and it closes when the user signs out. The program opens no network connection except the optional e-mail (a unit test
  checks the source), so it works and stays private without internet.
- The developer's WhatsApp number printed on receipts is labelled only as *software support*; it is fixed in the program
  (`ReceiptBranding`) and is never offered as the shop's contact for orders or customers.
- The audit log is append-only: no screen or service can change or delete an entry, the DbContext refuses changes and
  database triggers abort `UPDATE`/`DELETE` even from external tools (tests cover the new columns too). The same protection covers every ledger and history table and every posted document (see
  `DATABASE.md`, "Immutable records").

## Data protection

- Data stays on the shop PC; no internet connection or cloud service is used. The exceptions are started by a person: opening
  WhatsApp, and sending a receipt by e-mail when the owner has set up a mail account.
- The SQLite database is **not encrypted** at rest. Recommended: enable Windows BitLocker on the PC, use separate
  Windows accounts, and keep backups on an encrypted USB drive. (Database encryption, e.g. SQLCipher, can be
  evaluated in a later phase; it adds a native dependency and a key-management problem.)
- `%ProgramData%\Apex\SolePOS` is writable by local users (installer sets *Users: modify*) so that every Windows
  account on the PC can use the app; protect the PC itself with a Windows password.
- Logs contain usernames and actions but never passwords, PINs, recovery keys or their hashes. As a safety net,
  `SensitiveLogRedactor` (desktop and API loggers) replaces the value of any log property named like a password, PIN,
  secret, token, API key or credential, and masks `Password=`/`Pwd=` parts of connection strings and `Bearer` tokens
  inside logged text.
- The audit log holds what is needed to explain a change, not more: no passwords, PINs, keys, card numbers or customer
  phone numbers are written into old/new values.
- Before a database upgrade the previous file is copied to `UpgradeBackups` next to the database (same protection as
  the database itself).
- A backup or restore works on an unprotected copy in the Windows Temp folder and deletes it at the end. If the computer
  went off before that, the next backup or restore deletes the copy (after one day).
- **Backups** can be protected with a backup password: AES-256-GCM (authenticated, so a changed or cut file is refused)
  with a key from PBKDF2-SHA256 (300 000 rounds, random salt per file). The password is stored for automatic backups
  with Windows DPAPI (this Windows installation only) and is never shown, logged or written into a backup; on another
  computer it must be typed. Unprotected backups are only compressed: keep them on an encrypted USB drive.
- **Restoring** needs the "Restore database" permission (Owner, Administrator), the person's own password typed again
  and the typed word RESTORE; the current data is saved first and the restore is audited (`backup.restored`), as are
  failed backups (`backup.failed`) and the Windows backup task (`backup.task_changed`). The Windows task runs as the
  Windows user who set it up, with normal rights (`/RL LIMITED`).
- PostgreSQL connection strings (network mode) come from the environment or user secrets, never from files in the
  repository; the design-time factory names no server credentials.

## Application hardening

- Single instance per Windows session (prevents duplicate postings from two windows).
- Runs as a normal user (`asInvoker`); no administrator rights needed after installation.
- Only `https://` links can be opened from the app. The WhatsApp support button opens `https://wa.me/923712218055`
  only when the user clicks it; no message text, business or customer data is added to the link.
- The network API listens on `localhost` by default. `NetworkSecurity` refuses to start it with a plain `http://` address
  that the network can reach (`0.0.0.0`, `*`, a LAN address or a name): network use needs an `https://` endpoint with a
  certificate, and HSTS is sent outside development. A PostgreSQL server on another computer must be reached with
  `SSL Mode=Require` (better `VerifyFull`), or the API refuses to start.
- All database access goes through EF Core LINQ (parameterized). The only raw SQL statements are fixed text (PRAGMAs,
  the trigger definitions and the backup checks); no user input is ever put into SQL text.
- **Uploads** are checked before use: product pictures and the logo (at most 1–2 MB, real image content checked, not
  the file name), expense attachments (2 MB, PNG/JPEG/PDF by their first bytes) and product spreadsheets (at most
  10 MB, at most 1 000 parts and 200 MB unpacked, so a "zip bomb" cannot exhaust a 4 GB PC; at most 5 000 rows).
  Files are stored in the database, never executed or opened by another program.

## No hidden access

- There are **no hidden developer accounts, master passwords or remote administration**. Setup creates exactly one
  account, the owner's, with the password the owner types (a test checks that no other account exists and that
  well-known names such as administrator, support, developer or root cannot sign in on a new installation).
- Forgotten owner password: only the recovery key the owner printed at setup works (see "Owner recovery"); the developer
  cannot open the shop's data.
- The program opens no inbound connection. The API exists only when the shop installs and starts it.

## Windows file permissions and local administrators

- The program files (`Program Files`) are writable only by administrators. Data, logs and backups live in
  `%ProgramData%\Apex\SolePOS`, which the installer opens to *Users: modify* so every Windows account of the shop can
  run the program.
- **Anyone who is an administrator of the PC — or who can sign in to Windows on it — can copy, replace or delete the
  database, logs and unencrypted backups with Windows tools.** The append-only triggers stop ordinary changes, even
  from SQLite tools, but a local administrator can remove triggers, edit the file or put back an older copy. Apex
  SolePOS therefore does **not** claim to be tamper-proof on a PC its owner controls; the audit log is reliable against
  the program's users, not against the PC's administrators.
- Recommended: give staff standard (not administrator) Windows accounts, keep the owner's administrator account
  private, turn on BitLocker, use password-protected backups and keep one copy off the PC (USB or another computer).

## Dependency review

`dotnet list package --vulnerable --include-transitive` (22-Dec-2026, nuget.org advisory data): **no known vulnerable
packages** in any project, including transitive ones. Package versions are pinned centrally in
`Directory.Packages.props`; repeat the check before each release.

## Network mode

- Counters talk only to the API, over https (TLS 1.2+). The desktop refuses an `http://` server address except on
  the same computer. A self-signed server certificate is accepted only after the person compares its SHA-256
  fingerprint with the one the install script printed; the counter then pins exactly that certificate.
- Counters hold no database credentials. The API uses its own PostgreSQL login `apex_api` (not a superuser, cannot
  create roles or databases, owns only the shop's database, `CONNECTION LIMIT 40`, `PUBLIC` revoked). Its password is
  typed during installation and kept only in `appsettings.Production.json`, readable by Administrators, SYSTEM and
  the service account. The PostgreSQL administrator password is never stored by the program.
- The service runs as the virtual account `NT SERVICE\ApexSolePOSServer`; the firewall rule opens only its port, on
  private and domain networks.
- Every call is authenticated (bearer token of the user's session) except the setup, sign-in and public shop-profile
  methods; permissions are checked in the services exactly as on a standalone PC. Restoring a database, API tokens
  and the server's scheduled jobs cannot be called remotely at all.
- Registered computers: each counter's key is 32 random bytes, kept on the counter with DPAPI and on the server as a
  SHA-256 hash. A request without the right key is not treated as that counter (no drawer, no counter stamp).
  Switching a computer off clears its key and ends its sessions.
- The server refuses to start with plain HTTP on a network address, an unencrypted PostgreSQL connection to another
  computer, or a SQLite database on a network address.

## Licensing

- Licences are signed with ECDSA P-256 / SHA-256. The program holds only public keys (`LicensePublicKeys`), which can
  check a signature but never make one. The private key exists only with Apex Integrated Services, outside every
  repository (the generator refuses to write a key inside one; `.gitignore` blocks `*.private.pem`, `*.apexlic` and
  `issued-licences.csv`; a test fails if a private key appears in the repository).
- A changed payload, a changed signature, an unknown key ID or a file for another installation is refused with a
  plain message and recorded as `license.rejected`. The stored licence is verified again on every read, so editing the
  `Licenses` table does not help either.
- **No hardware fingerprinting.** A licence is bound to a random installation ID created by the program and kept in
  the database. No serial numbers, MAC addresses or disk IDs are read.
- **Nothing is transmitted.** Licensing never uses the network. The activation request shows its full contents
  (installation ID, shop name, computer name, program version, date) and the user copies and sends it.
- **The data stays the customer's.** An ended licence never deletes, encrypts or locks anything. The rule is applied in
  `AppDbContext.SaveChanges` (so every screen and every counter of a shop server is covered): new business records are
  refused, while signing in, settings, the audit log, backups, print history, notifications, counters and installing a
  licence still save. Records can be viewed, printed, exported and backed up.
- Whether a build needs a licence is in its brand pack (`licensing.required`), a build-time value that staff cannot change. It is
  on for D House of Super Steps.
- Licences cannot be withdrawn, because the program never asks online. A new installation without data starts a new evaluation.
- Installing a licence and seeing the activation request need `license.manage` (Owner, Administrator); everyone signed
  in can see the licence state.

## Program updates

- **Signed.** An update is a manifest (`.apexupdate`: brand, version, setup file name, size, SHA-256, database steps, release
  notes) signed with ECDSA P-256 / SHA-256. The keys (`UpdatePublicKeys`) are separate from the licence keys. The program
  holds only public keys (now `apex-updates-2026-1`); without a listed key every update is refused.
- **Nothing unverified runs.** `UpdateManager.InstallAsync` verifies the signature again, then brand, version (only newer),
  oldest supported version and database steps, then the setup file's size and SHA-256. The file stays open without write or
  delete sharing from that check until setup has started, so it cannot be swapped in between.
- **A person decides.** Installing needs `updates.manage` (Owner, Administrator) and a confirmation; Windows then asks for its own
  permission. Setup shows its progress and any problem, but asks nothing again (`/SILENT`), and opens the program afterwards as
  the same Windows user, not as administrator.
- **Download by itself.** When the brand pack says so (`updates.automatic`), the program reads the manifest over https once a day
  and downloads a newer setup file after checking the signature. Its checksum is checked then and again when installing. An
  administrator can switch this off. The requests contain nothing about the shop, the computer or the installed version. The
  manifest's address may not redirect; the setup file's may, https only, because its checksum is signed.
- **No remote control.** Nothing in the program accepts commands from outside; updates are not reachable through the shop
  server's API (tested).
- **Failure.** Without a successful backup nothing is installed. If a database upgrade fails, the copy made just before it is
  put back. An older program refuses to open data that a newer version has changed.
- **Audit:** `updates.automatic_check_changed`, `updates.downloaded`, `updates.rejected`, `updates.started`, `updates.installed`,
  `updates.not_installed`.

## Support diagnostics

- A support package is saved only by a person with `support.diagnostics` (Owner, Administrator, Manager), to a place they
  choose, and is recorded as `support.package_prepared`. The program never sends it.
- It holds `diagnostics.txt` (shown on the page first) and the **support log** (`support-YYYYMMDD.log`). That log holds
  warnings and errors with the fixed wording of each message, **without the values** (names, numbers, paths), plus the type
  and code location of the error. Messages of the shop's own rules are dropped, and Windows/.NET messages go through
  `SupportRedactor` (secrets, quoted text, e-mails, phone/CNIC/tax/account numbers, user folders, server names).
- The full log (`desktop-YYYYMMDD.log`), the database, the computer name and the business name are never in the package.
- The *Contact Support* button opens the fixed official link. The optional message names the program only.

## Remaining risks

| Risk | Why it remains | What reduces it |
|---|---|---|
| Local administrator can alter or replace data files and logs | Owner-controlled PC; no server-side witness | Standard Windows accounts for staff, BitLocker, off-PC backups, comparing backups |
| SQLite database not encrypted at rest | SQLCipher would add a native dependency and a key-management problem | BitLocker; encrypted backups |
| `%ProgramData%\Apex\SolePOS` writable by all local Windows users | Needed so every staff Windows account can run the program | Separate, password-protected Windows accounts; one shared shop account if possible |
| Stolen sign-in passwords or PINs | People share or write down passwords | Lockout, per-computer pause, screen lock, PIN only on the till, password resets end sessions |
| Network API exposed with weak TLS setup | Certificates are managed by the shop's IT | The API refuses plain HTTP to the network; counters pin the certificate; use a trusted certificate and `VerifyFull` for PostgreSQL |
| Server administrator can read `appsettings.Production.json` | The service must read its database password | Only Administrators, SYSTEM and the service account; `apex_api` has no rights beyond the shop's database |
| Audit "before" values limited to 2 000 characters | Keeps the log light | Long values are cut, never silently dropped |
| New package vulnerabilities after release | Advisories appear later | Re-run the dependency check before each release |
| Licence dates follow the PC clock | Licensing is offline by design (no time server) | Turning the clock back is visible in the audit log times; a renewal is still needed for a new expiry |
| Loss or theft of the update signing key | Anyone with it could sign a program that shops accept | Keep it offline and apart from the licence key; replace it by shipping a version with a new public key and without the old one |
| The setup file has no Windows code signature yet | Windows shows "Unknown publisher" when installing | The program checks its own signature first; a code-signing certificate is planned (roadmap 14) |
| Loss or theft of the licence signing key | Anyone with it can issue licences | Kept offline (USB drive, password-protected archive); replace by adding a new public key under a new key ID and issuing new licences |



## Secrets

- The password of the shop's mail account is encrypted with Windows DPAPI for this computer before it is stored. It is never
  shown, logged or audited, must be typed again when the server or user changes, and mail is only sent over an
  encrypted connection (STARTTLS).
- The FBR credential (Tax and FBR › FBR setup) is encrypted the same way (DPAPI), never shown, logged or audited, and only
  sent to an https address. Only people with "Manage tax and FBR" can change it.
- No production credentials in source control or configuration files. The shop server's PostgreSQL password is typed
  during installation into `appsettings.Production.json` (access limited to Administrators, SYSTEM and the service);
  a counter's terminal key is DPAPI-protected. The licence signing key is never in the program, in configuration or in
  Git: it is kept offline by Apex Integrated Services.

## Reporting a vulnerability

Contact Apex Integrated Services on WhatsApp +92 371 2218055.
