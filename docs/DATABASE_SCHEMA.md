# Database schema reference

Generated from the EF Core model by `SchemaReferenceTests` (do not edit by hand; see `DATABASE.md` for the rules
behind it). Run the tests with `APEX_UPDATE_SCHEMA_DOC=1` after a model change to regenerate this file.

118 tables. Types are given for PostgreSQL and SQLite. On SQLite, money is an INTEGER of minor units:
`×100` for rupee amounts (paisa), `×10000` for unit costs, rates and percentages with four decimals.

## Contents

- **Organization**: [Branches](#branches), [BusinessSettings](#businesssettings), [Counters](#counters), [DocumentSequences](#documentsequences), [Organizations](#organizations), [Terminals](#terminals)
- **Organization settings**: [AppSettings](#appsettings), [BusinessLogos](#businesslogos)
- **Security**: [LoginHistories](#loginhistories), [ManagerApprovals](#managerapprovals), [Permissions](#permissions), [RolePermissions](#rolepermissions), [Roles](#roles), [UserBranches](#userbranches), [UserRoles](#userroles), [UserSessions](#usersessions), [Users](#users)
- **Security: audit**: [AuditLogs](#auditlogs)
- **Product catalogue**: [Brands](#brands), [Categories](#categories), [Collections](#collections), [Colours](#colours), [LabelPrintJobs](#labelprintjobs), [LabelPrintLines](#labelprintlines), [Materials](#materials), [PriceHistories](#pricehistories), [ProductBarcodes](#productbarcodes), [ProductImages](#productimages), [ProductVariants](#productvariants), [Products](#products), [Seasons](#seasons), [SizeGroups](#sizegroups), [Sizes](#sizes), [SubCategories](#subcategories), [TaxCategories](#taxcategories), [TaxCategoryRates](#taxcategoryrates)
- **Inventory**: [InventoryBalances](#inventorybalances), [InventoryReservations](#inventoryreservations), [InventoryTransactions](#inventorytransactions), [StockAdjustmentLines](#stockadjustmentlines), [StockAdjustments](#stockadjustments), [StockCountLines](#stockcountlines), [StockCounts](#stockcounts), [StockTransferLines](#stocktransferlines), [StockTransfers](#stocktransfers), [Warehouses](#warehouses)
- **Sales**: [CashCountLines](#cashcountlines), [CashCounts](#cashcounts), [CashMovements](#cashmovements), [CashierShifts](#cashiershifts), [Exchanges](#exchanges), [HeldSales](#heldsales), [ReceiptSnapshots](#receiptsnapshots), [SaleLines](#salelines), [SalePayments](#salepayments), [SalePromotions](#salepromotions), [SaleReturnLines](#salereturnlines), [SaleReturns](#salereturns), [Sales](#sales)
- **Purchasing**: [GoodsReceiptLines](#goodsreceiptlines), [GoodsReceipts](#goodsreceipts), [PurchaseInvoiceLines](#purchaseinvoicelines), [PurchaseInvoiceReceipts](#purchaseinvoicereceipts), [PurchaseInvoices](#purchaseinvoices), [PurchaseOrderClosures](#purchaseorderclosures), [PurchaseOrderLines](#purchaseorderlines), [PurchaseOrders](#purchaseorders), [PurchaseReturnLines](#purchasereturnlines), [PurchaseReturns](#purchasereturns), [SupplierLedgerEntries](#supplierledgerentries), [SupplierPayments](#supplierpayments), [SupplierProductReferences](#supplierproductreferences), [Suppliers](#suppliers)
- **Customers**: [CustomerPayments](#customerpayments), [Customers](#customers), [GiftCardTransactions](#giftcardtransactions), [GiftCards](#giftcards), [LoyaltyTransactions](#loyaltytransactions), [MembershipLevels](#membershiplevels)
- **Promotions**: [CollectionArticles](#collectionarticles), [Coupons](#coupons), [PromotionTargets](#promotiontargets), [Promotions](#promotions)
- **Accounting**: [AccountVouchers](#accountvouchers), [AccountingPeriods](#accountingperiods), [Accounts](#accounts), [BankAccounts](#bankaccounts), [BankReconciliationLines](#bankreconciliationlines), [BankReconciliations](#bankreconciliations), [CustomerAccountEntries](#customeraccountentries), [ExpenseAttachments](#expenseattachments), [ExpenseBudgets](#expensebudgets), [ExpenseCategories](#expensecategories), [ExpensePayments](#expensepayments), [Expenses](#expenses), [FiscalYears](#fiscalyears), [JournalEntries](#journalentries), [JournalEntryLines](#journalentrylines), [OpeningBalances](#openingbalances), [OwnerTransactions](#ownertransactions), [PaymentMethods](#paymentmethods), [RecurringExpenses](#recurringexpenses)
- **Tax and FBR**: [FbrSubmissionAttempts](#fbrsubmissionattempts), [FbrSubmissions](#fbrsubmissions)
- **Employees**: [Attendances](#attendances), [CommissionRuleCategories](#commissionrulecategories), [CommissionRules](#commissionrules), [CommissionTransactions](#commissiontransactions), [EmployeeLeaves](#employeeleaves), [EmployeePays](#employeepays), [Employees](#employees), [SalesTargets](#salestargets)
- **System**: [BackupHistories](#backuphistories), [IntegrationQueue](#integrationqueue), [Licenses](#licenses), [Notifications](#notifications), [PrintHistories](#printhistories), [PrintTemplates](#printtemplates)

## Organization

### Branches

Entity `Branch` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Address | character varying(300) | TEXT |  |  |
| Code | character varying(10) | TEXT |  |  |
| Email | character varying(150) | TEXT | yes |  |
| ExchangePolicy | character varying(500) | TEXT | yes |  |
| InvoicePrefix | character varying(10) | TEXT |  |  |
| IsActive | boolean | INTEGER |  |  |
| IsDefault | boolean | INTEGER |  |  |
| Name | character varying(100) | TEXT |  |  |
| NormalizedCode | character varying(10) | TEXT |  |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| Phone | character varying(30) | TEXT | yes |  |
| ReceiptFooter | character varying(500) | TEXT | yes |  |
| WhatsApp | character varying(30) | TEXT | yes |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Branches_DeletedAtUtc` (DeletedAtUtc)
- `IX_Branches_OrganizationId_InvoicePrefix` (OrganizationId, InvoicePrefix) **unique**
- `IX_Branches_OrganizationId_NormalizedCode` (OrganizationId, NormalizedCode) **unique**
- `IX_Branches_SingleDefault` (OrganizationId) **unique** where `"IsDefault" = TRUE`

### BusinessSettings

Entity `BusinessSetting`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| BranchId | uuid | TEXT | yes | FK → Branches (Restrict) |
| Key | character varying(100) | TEXT |  |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| Value | character varying(2000) | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_BusinessSettings_BranchId_Key` (BranchId, Key) **unique** where `"BranchId" IS NOT NULL`
- `IX_BusinessSettings_OrganizationId_Key` (OrganizationId, Key) **unique** where `"BranchId" IS NULL`

### Counters

Entity `Counter` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| Code | character varying(10) | TEXT |  |  |
| DefaultWarehouseId | uuid | TEXT | yes | FK → Warehouses (Restrict) |
| IsActive | boolean | INTEGER |  |  |
| Name | character varying(50) | TEXT |  |  |
| NormalizedCode | character varying(10) | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Counters_BranchId_NormalizedCode` (BranchId, NormalizedCode) **unique**
- `IX_Counters_DefaultWarehouseId` (DefaultWarehouseId)
- `IX_Counters_DeletedAtUtc` (DeletedAtUtc)

### DocumentSequences

Entity `DocumentSequence`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| DocumentType | character varying(30) | TEXT |  |  |
| NextNumber | bigint | INTEGER |  |  |
| Padding | integer | INTEGER |  |  |
| Period | integer | INTEGER |  |  |
| Prefix | character varying(10) | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_DocumentSequences_BranchId_DocumentType_Period` (BranchId, DocumentType, Period) **unique**

Checks:

- `CK_DocumentSequences_DocumentType`: `"DocumentType" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'GiftCard', 'CustomerAccount', 'Loyalty', 'Expense', 'JournalEntry', 'JournalVoucher', 'PaymentVoucher', 'ReceiptVoucher', 'ContraVoucher', 'YearClosing', 'CashierShift', 'OpeningBalance')`
- `CK_DocumentSequences_NextNumber`: `"NextNumber" >= 1`
- `CK_DocumentSequences_Padding`: `"Padding" BETWEEN 1 AND 10`

### Organizations

Entity `Organization`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Address | character varying(300) | TEXT |  |  |
| CurrencyCode | character varying(3) | TEXT |  |  |
| FinancialYearStartMonth | integer | INTEGER |  |  |
| Name | character varying(150) | TEXT |  |  |
| SalesTaxNumber | character varying(50) | TEXT | yes |  |
| TaxNumber | character varying(50) | TEXT | yes |  |
| TaxStatus | character varying(30) | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Checks:

- `CK_Organizations_FinancialYearStartMonth`: `"FinancialYearStartMonth" BETWEEN 1 AND 12`
- `CK_Organizations_TaxStatus`: `"TaxStatus" IN ('NotRegistered', 'IncomeTax', 'SalesTax')`

### Terminals

Entity `Terminal` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| CounterId | uuid | TEXT | yes | FK → Counters (Restrict) |
| IsActive | boolean | INTEGER |  |  |
| KeyHash | character(64) | TEXT | yes |  |
| LastSeenAtUtc | timestamp with time zone | TEXT | yes |  |
| MachineName | character varying(64) | TEXT |  |  |
| Name | character varying(50) | TEXT |  |  |
| NormalizedMachineName | character varying(64) | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Terminals_BranchId` (BranchId)
- `IX_Terminals_CounterId` (CounterId)
- `IX_Terminals_DeletedAtUtc` (DeletedAtUtc)
- `IX_Terminals_NormalizedMachineName` (NormalizedMachineName) **unique**

## Organization settings

### AppSettings

Entity `AppSetting`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Key | character varying(100) | TEXT |  | PK |
| Value | character varying(2000) | TEXT |  |  |
| UpdatedAtUtc | timestamp with time zone | TEXT |  |  |

### BusinessLogos

Entity `BusinessLogo`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK; FK → Organizations (Cascade) |
| ContentType | character varying(20) | TEXT |  |  |
| Data | bytea | BLOB |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Checks:

- `CK_BusinessLogos_ContentType`: `"ContentType" IN ('image/png', 'image/jpeg')`
- `CK_BusinessLogos_Size`: `length("Data") BETWEEN 1 AND 2097152`

## Security

### LoginHistories

Entity `LoginHistory` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| MachineName | character varying(64) | TEXT |  |  |
| Method | character varying(30) | TEXT |  |  |
| OccurredAtUtc | timestamp with time zone | TEXT |  |  |
| Result | character varying(30) | TEXT |  |  |
| Succeeded | boolean | INTEGER |  |  |
| UserId | uuid | TEXT | yes |  |
| UserSessionId | uuid | TEXT | yes |  |
| UsernameAttempted | character varying(64) | TEXT |  |  |

Indexes:

- `IX_LoginHistories_OccurredAtUtc` (OccurredAtUtc)
- `IX_LoginHistories_UserId_OccurredAtUtc` (UserId, OccurredAtUtc)

Checks:

- `CK_LoginHistories_Method`: `"Method" IN ('Password', 'Pin', 'RecoveryKey')`

Triggers: `TR_LoginHistories_NoDelete`, `TR_LoginHistories_NoUpdate`

### ManagerApprovals

Entity `ManagerApproval` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Action | character varying(100) | TEXT |  |  |
| ApprovedAtUtc | timestamp with time zone | TEXT |  |  |
| ApprovedByEmployeeId | uuid | TEXT | yes | FK → Employees (Restrict) |
| ApprovedByName | text | TEXT |  |  |
| ApprovedByUserId | uuid | TEXT |  | FK → Users (Restrict) |
| EntityId | character varying(64) | TEXT | yes |  |
| EntityType | character varying(50) | TEXT | yes |  |
| MachineName | character varying(64) | TEXT |  |  |
| Permission | character varying(64) | TEXT |  |  |
| Reason | character varying(300) | TEXT | yes |  |
| RequestedByEmployeeId | uuid | TEXT | yes | FK → Employees (Restrict) |
| RequestedByName | text | TEXT |  |  |
| RequestedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |

Indexes:

- `IX_ManagerApprovals_ApprovedAtUtc` (ApprovedAtUtc)
- `IX_ManagerApprovals_ApprovedByEmployeeId` (ApprovedByEmployeeId)
- `IX_ManagerApprovals_ApprovedByUserId` (ApprovedByUserId)
- `IX_ManagerApprovals_RequestedByEmployeeId` (RequestedByEmployeeId)
- `IX_ManagerApprovals_RequestedByUserId` (RequestedByUserId)

Checks:

- `CK_ManagerApprovals_NotSelf`: `"RequestedByUserId" IS NULL OR "RequestedByUserId" <> "ApprovedByUserId"`

Triggers: `TR_ManagerApprovals_NoDelete`, `TR_ManagerApprovals_NoUpdate`

### Permissions

Entity `Permission`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Code | character varying(64) | TEXT |  | PK |
| Description | character varying(200) | TEXT |  |  |
| Group | character varying(50) | TEXT |  |  |

Indexes:

- `IX_Permissions_Group` (Group)

### RolePermissions

Entity `RolePermission`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Permission | character varying(64) | TEXT |  | PK; FK → Permissions (Cascade) |
| RoleId | uuid | TEXT |  | PK; FK → Roles (Cascade) |

Indexes:

- `IX_RolePermissions_Permission` (Permission)

### Roles

Entity `Role`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Description | character varying(300) | TEXT |  |  |
| IsSystem | boolean | INTEGER |  |  |
| Name | character varying(50) | TEXT |  |  |
| NormalizedName | character varying(50) | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Roles_NormalizedName` (NormalizedName) **unique**

### UserBranches

Entity `UserBranch`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| BranchId | uuid | TEXT |  | PK; FK → Branches (Restrict) |
| UserId | uuid | TEXT |  | PK; FK → Users (Cascade) |
| CounterId | uuid | TEXT | yes | FK → Counters (Restrict) |
| IsDefault | boolean | INTEGER |  |  |

Indexes:

- `IX_UserBranches_BranchId` (BranchId)
- `IX_UserBranches_CounterId` (CounterId)
- `IX_UserBranches_SingleDefault` (UserId) **unique** where `"IsDefault" = TRUE`

### UserRoles

Entity `UserRole`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| RoleId | uuid | TEXT |  | PK; FK → Roles (Restrict) |
| UserId | uuid | TEXT |  | PK; FK → Users (Cascade) |

Indexes:

- `IX_UserRoles_RoleId` (RoleId)

### UserSessions

Entity `UserSession`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| BranchId | uuid | TEXT | yes | FK → Branches (Restrict) |
| Client | character varying(30) | TEXT |  |  |
| EndReason | character varying(30) | TEXT | yes |  |
| EndedAtUtc | timestamp with time zone | TEXT | yes |  |
| EndedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| ExpiresAtUtc | timestamp with time zone | TEXT | yes |  |
| LastActivityAtUtc | timestamp with time zone | TEXT |  |  |
| MachineName | character varying(64) | TEXT |  |  |
| StartedAtUtc | timestamp with time zone | TEXT |  |  |
| TerminalId | uuid | TEXT | yes | FK → Terminals (Restrict) |
| TokenHash | character varying(64) | TEXT | yes |  |
| UserId | uuid | TEXT |  | FK → Users (Restrict) |

Indexes:

- `IX_UserSessions_BranchId` (BranchId)
- `IX_UserSessions_EndedAtUtc` (EndedAtUtc)
- `IX_UserSessions_EndedByUserId` (EndedByUserId)
- `IX_UserSessions_TerminalId` (TerminalId)
- `IX_UserSessions_TokenHash` (TokenHash) **unique** where `"TokenHash" IS NOT NULL`
- `IX_UserSessions_UserId_EndedAtUtc` (UserId, EndedAtUtc)

Checks:

- `CK_UserSessions_ApiToken`: `"Client" <> 'Api' OR "TokenHash" IS NOT NULL`
- `CK_UserSessions_Client`: `"Client" IN ('Desktop', 'Api')`
- `CK_UserSessions_EndAfterStart`: `"EndedAtUtc" IS NULL OR "EndedAtUtc" >= "StartedAtUtc"`
- `CK_UserSessions_EndReason`: `"EndReason" IN ('SignedOut', 'ApplicationClosed', 'Expired', 'Terminated', 'AccessChanged', 'LockedOut')`
- `CK_UserSessions_ExpiresAfterStart`: `"ExpiresAtUtc" IS NULL OR "ExpiresAtUtc" > "StartedAtUtc"`

### Users

Entity `User`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| DisplayName | character varying(100) | TEXT |  |  |
| FailedLoginCount | integer | INTEGER |  |  |
| IsActive | boolean | INTEGER |  |  |
| LastLoginUtc | timestamp with time zone | TEXT | yes |  |
| LockoutEndUtc | timestamp with time zone | TEXT | yes |  |
| MustChangePassword | boolean | INTEGER |  |  |
| NavigationMode | character varying(16) | TEXT |  |  |
| NormalizedUsername | character varying(32) | TEXT |  |  |
| PasswordChangedAtUtc | timestamp with time zone | TEXT |  |  |
| PasswordHash | character varying(256) | TEXT |  |  |
| PinHash | character varying(256) | TEXT | yes |  |
| PinSetAtUtc | timestamp with time zone | TEXT | yes |  |
| RecoveryKeyCreatedAtUtc | timestamp with time zone | TEXT | yes |  |
| RecoveryKeyHash | character varying(256) | TEXT | yes |  |
| Theme | character varying(16) | TEXT |  |  |
| Username | character varying(32) | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Users_NormalizedUsername` (NormalizedUsername) **unique**

Checks:

- `CK_Users_FailedLoginCount`: `"FailedLoginCount" >= 0`
- `CK_Users_NavigationMode`: `"NavigationMode" IN ('Simple', 'Advanced')`
- `CK_Users_Theme`: `"Theme" IN ('Light', 'Dark')`

## Security: audit

### AuditLogs

Entity `AuditLogEntry` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Action | character varying(64) | TEXT |  |  |
| ApprovedBy | character varying(100) | TEXT | yes |  |
| ApprovedByUserId | uuid | TEXT | yes |  |
| BranchId | uuid | TEXT | yes |  |
| Counter | character varying(110) | TEXT | yes |  |
| Details | character varying(2000) | TEXT | yes |  |
| EntityId | character varying(64) | TEXT | yes |  |
| EntityType | character varying(64) | TEXT | yes |  |
| MachineName | character varying(64) | TEXT |  |  |
| NewValues | character varying(2000) | TEXT | yes |  |
| OccurredAtUtc | timestamp with time zone | TEXT |  |  |
| OldValues | character varying(2000) | TEXT | yes |  |
| Reason | character varying(500) | TEXT | yes |  |
| UserId | uuid | TEXT | yes |  |
| Username | character varying(64) | TEXT | yes |  |

Indexes:

- `IX_AuditLogs_BranchId` (BranchId)
- `IX_AuditLogs_OccurredAtUtc` (OccurredAtUtc)
- `IX_AuditLogs_UserId` (UserId)

Triggers: `TR_AuditLogs_NoDelete`, `TR_AuditLogs_NoUpdate`

## Product catalogue

### Brands

Entity `Brand` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| IsActive | boolean | INTEGER |  |  |
| Name | character varying(100) | TEXT |  |  |
| NormalizedName | character varying(100) | TEXT |  |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Brands_DeletedAtUtc` (DeletedAtUtc)
- `IX_Brands_OrganizationId_NormalizedName` (OrganizationId, NormalizedName) **unique**

### Categories

Entity `Category` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| IsAccessory | boolean | INTEGER |  |  |
| IsActive | boolean | INTEGER |  |  |
| Name | character varying(100) | TEXT |  |  |
| NormalizedName | character varying(100) | TEXT |  |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| SortOrder | integer | INTEGER |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Categories_DeletedAtUtc` (DeletedAtUtc)
- `IX_Categories_OrganizationId_NormalizedName` (OrganizationId, NormalizedName) **unique**

### Collections

Entity `Collection` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| IsActive | boolean | INTEGER |  |  |
| Name | character varying(100) | TEXT |  |  |
| NormalizedName | character varying(100) | TEXT |  |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Collections_DeletedAtUtc` (DeletedAtUtc)
- `IX_Collections_OrganizationId_NormalizedName` (OrganizationId, NormalizedName) **unique**

### Colours

Entity `Colour` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Code | character varying(10) | TEXT |  |  |
| IsActive | boolean | INTEGER |  |  |
| Name | character varying(100) | TEXT |  |  |
| NormalizedName | character varying(100) | TEXT |  |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Colours_DeletedAtUtc` (DeletedAtUtc)
- `IX_Colours_OrganizationId_Code` (OrganizationId, Code) **unique**
- `IX_Colours_OrganizationId_NormalizedName` (OrganizationId, NormalizedName) **unique**

### LabelPrintJobs

Entity `LabelPrintJob` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| Labels | integer | INTEGER |  |  |
| Layout | character varying(80) | TEXT |  |  |
| PrintedAtUtc | timestamp with time zone | TEXT |  |  |
| Printer | character varying(200) | TEXT | yes |  |
| Reference | character varying(60) | TEXT | yes |  |
| Source | character varying(30) | TEXT |  |  |
| UserId | uuid | TEXT | yes | FK → Users (Restrict) |
| UserName | character varying(100) | TEXT |  |  |

Indexes:

- `IX_LabelPrintJobs_BranchId` (BranchId)
- `IX_LabelPrintJobs_PrintedAtUtc` (PrintedAtUtc)
- `IX_LabelPrintJobs_UserId` (UserId)

Checks:

- `CK_LabelPrintJobs_Labels`: `"Labels" >= 1`
- `CK_LabelPrintJobs_Source`: `"Source" IN ('Manual', 'Article', 'Variant', 'GoodsReceipt', 'Reprint')`

Triggers: `TR_LabelPrintJobs_NoDelete`, `TR_LabelPrintJobs_NoUpdate`

### LabelPrintLines

Entity `LabelPrintLine` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| ArticleNumber | character varying(30) | TEXT |  |  |
| Barcode | character varying(48) | TEXT | yes |  |
| Colour | character varying(100) | TEXT | yes |  |
| Copies | integer | INTEGER |  |  |
| LabelPrintJobId | uuid | TEXT |  | FK → LabelPrintJobs (Restrict) |
| LineNumber | integer | INTEGER |  |  |
| Price | numeric(18,2) | INTEGER |  | ×100 |
| ProductName | character varying(150) | TEXT |  |  |
| ProductVariantId | uuid | TEXT |  | FK → ProductVariants (Restrict) |
| Size | character varying(40) | TEXT | yes |  |

Indexes:

- `IX_LabelPrintLines_LabelPrintJobId_LineNumber` (LabelPrintJobId, LineNumber) **unique**
- `IX_LabelPrintLines_ProductVariantId` (ProductVariantId)

Checks:

- `CK_LabelPrintLines_Copies`: `"Copies" BETWEEN 1 AND 999`
- `CK_LabelPrintLines_LineNumber`: `"LineNumber" >= 1`
- `CK_LabelPrintLines_Price_NotNegative`: `"Price" >= 0`

Triggers: `TR_LabelPrintLines_NoDelete`, `TR_LabelPrintLines_NoUpdate`

### Materials

Entity `Material` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| IsActive | boolean | INTEGER |  |  |
| Name | character varying(100) | TEXT |  |  |
| NormalizedName | character varying(100) | TEXT |  |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Materials_DeletedAtUtc` (DeletedAtUtc)
- `IX_Materials_OrganizationId_NormalizedName` (OrganizationId, NormalizedName) **unique**

### PriceHistories

Entity `PriceHistory` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| ChangedAtUtc | timestamp with time zone | TEXT |  |  |
| ChangedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| NewPrice | numeric(18,4) | INTEGER |  | ×10000 |
| OldPrice | numeric(18,4) | INTEGER | yes | ×10000 |
| PriceType | character varying(30) | TEXT |  |  |
| ProductVariantId | uuid | TEXT |  | FK → ProductVariants (Restrict) |
| Reason | character varying(200) | TEXT | yes |  |

Indexes:

- `IX_PriceHistories_ChangedByUserId` (ChangedByUserId)
- `IX_PriceHistories_ProductVariantId_ChangedAtUtc` (ProductVariantId, ChangedAtUtc)

Checks:

- `CK_PriceHistories_NewPrice_NotNegative`: `"NewPrice" >= 0`
- `CK_PriceHistories_OldPrice_NotNegative`: `"OldPrice" >= 0`
- `CK_PriceHistories_PriceType`: `"PriceType" IN ('SalePrice', 'CostPrice')`

Triggers: `TR_PriceHistories_NoDelete`, `TR_PriceHistories_NoUpdate`

### ProductBarcodes

Entity `ProductBarcode`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| IsPrimary | boolean | INTEGER |  |  |
| Kind | character varying(30) | TEXT |  |  |
| ProductVariantId | uuid | TEXT |  | FK → ProductVariants (Cascade) |
| Value | character varying(48) | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_ProductBarcodes_SinglePrimary` (ProductVariantId) **unique** where `"IsPrimary" = TRUE`
- `IX_ProductBarcodes_Value` (Value) **unique**

Checks:

- `CK_ProductBarcodes_Kind`: `"Kind" IN ('Ean13', 'Ean8', 'UpcA', 'Code128')`

### ProductImages

Entity `ProductImage`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| ColourId | uuid | TEXT | yes | FK → Colours (Restrict) |
| ContentType | character varying(20) | TEXT |  |  |
| Data | bytea | BLOB |  |  |
| ProductId | uuid | TEXT |  | FK → Products (Cascade) |
| SortOrder | integer | INTEGER |  |  |
| ThumbnailData | bytea | BLOB | yes |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_ProductImages_ColourId` (ColourId)
- `IX_ProductImages_ProductId_SortOrder` (ProductId, SortOrder)

Checks:

- `CK_ProductImages_Size`: `length("Data") BETWEEN 1 AND 1048576`
- `CK_ProductImages_ThumbnailSize`: `"ThumbnailData" IS NULL OR length("ThumbnailData") BETWEEN 1 AND 65536`

### ProductVariants

Entity `ProductVariant` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| ColourId | uuid | TEXT | yes | FK → Colours (Restrict) |
| CostPrice | numeric(18,2) | INTEGER |  | ×100 |
| IsActive | boolean | INTEGER |  |  |
| ProductId | uuid | TEXT |  | FK → Products (Restrict) |
| ReorderLevel | integer | INTEGER | yes |  |
| SalePrice | numeric(18,2) | INTEGER |  | ×100 |
| SizeId | uuid | TEXT | yes | FK → Sizes (Restrict) |
| Sku | character varying(40) | TEXT |  |  |
| VariantKey | character varying(80) | TEXT |  |  |
| Width | character varying(10) | TEXT | yes |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_ProductVariants_ColourId` (ColourId)
- `IX_ProductVariants_DeletedAtUtc` (DeletedAtUtc)
- `IX_ProductVariants_ProductId_VariantKey` (ProductId, VariantKey) **unique**
- `IX_ProductVariants_SizeId` (SizeId)
- `IX_ProductVariants_Sku` (Sku) **unique**

Checks:

- `CK_ProductVariants_CostPrice_NotNegative`: `"CostPrice" >= 0`
- `CK_ProductVariants_ReorderLevel`: `"ReorderLevel" IS NULL OR "ReorderLevel" >= 0`
- `CK_ProductVariants_SalePrice_NotNegative`: `"SalePrice" >= 0`

### Products

Entity `Product` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| ArticleNumber | character varying(30) | TEXT |  |  |
| Audience | character varying(30) | TEXT |  |  |
| BrandId | uuid | TEXT | yes | FK → Brands (Restrict) |
| CategoryId | uuid | TEXT |  | FK → Categories (Restrict) |
| CollectionId | uuid | TEXT | yes | FK → Collections (Restrict) |
| DefaultSalePrice | numeric(18,2) | INTEGER |  | ×100 |
| Description | character varying(1000) | TEXT | yes |  |
| IsActive | boolean | INTEGER |  |  |
| MaterialId | uuid | TEXT | yes | FK → Materials (Restrict) |
| MaximumStockLevel | integer | INTEGER | yes |  |
| MinimumSalePrice | numeric(18,2) | INTEGER | yes | ×100 |
| Name | character varying(150) | TEXT |  |  |
| NormalizedArticleNumber | character varying(30) | TEXT |  |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| PurchaseCost | numeric(18,2) | INTEGER |  | ×100 |
| ReorderLevel | integer | INTEGER | yes |  |
| SeasonId | uuid | TEXT | yes | FK → Seasons (Restrict) |
| SizeGroupId | uuid | TEXT | yes | FK → SizeGroups (Restrict) |
| SubCategoryId | uuid | TEXT | yes | FK → SubCategories (Restrict) |
| SupplierId | uuid | TEXT | yes | FK → Suppliers (Restrict) |
| TaxCategoryId | uuid | TEXT | yes | FK → TaxCategories (Restrict) |
| Unit | character varying(30) | TEXT |  |  |
| WholesalePrice | numeric(18,2) | INTEGER | yes | ×100 |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Products_BrandId` (BrandId)
- `IX_Products_CategoryId` (CategoryId)
- `IX_Products_CollectionId` (CollectionId)
- `IX_Products_DeletedAtUtc` (DeletedAtUtc)
- `IX_Products_MaterialId` (MaterialId)
- `IX_Products_Name` (Name)
- `IX_Products_OrganizationId_NormalizedArticleNumber` (OrganizationId, NormalizedArticleNumber) **unique**
- `IX_Products_SeasonId` (SeasonId)
- `IX_Products_SizeGroupId` (SizeGroupId)
- `IX_Products_SubCategoryId` (SubCategoryId)
- `IX_Products_SupplierId` (SupplierId)
- `IX_Products_TaxCategoryId` (TaxCategoryId)

Checks:

- `CK_Products_ArticleNumber`: `length("NormalizedArticleNumber") >= 1`
- `CK_Products_Audience`: `"Audience" IN ('Unisex', 'Women', 'Men', 'Girls', 'Boys', 'Kids')`
- `CK_Products_DefaultSalePrice_NotNegative`: `"DefaultSalePrice" >= 0`
- `CK_Products_MaximumStockLevel`: `"MaximumStockLevel" IS NULL OR "MaximumStockLevel" >= 1`
- `CK_Products_MinimumSalePrice`: `"MinimumSalePrice" IS NULL OR "MinimumSalePrice" <= "DefaultSalePrice"`
- `CK_Products_MinimumSalePrice_NotNegative`: `"MinimumSalePrice" >= 0`
- `CK_Products_PurchaseCost_NotNegative`: `"PurchaseCost" >= 0`
- `CK_Products_ReorderLevel`: `"ReorderLevel" IS NULL OR "ReorderLevel" >= 0`
- `CK_Products_Unit`: `"Unit" IN ('Pair', 'Piece')`
- `CK_Products_WholesalePrice_NotNegative`: `"WholesalePrice" >= 0`

### Seasons

Entity `Season` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| EndsOn | date | TEXT | yes |  |
| IsActive | boolean | INTEGER |  |  |
| Name | character varying(100) | TEXT |  |  |
| NormalizedName | character varying(100) | TEXT |  |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| StartsOn | date | TEXT | yes |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Seasons_DeletedAtUtc` (DeletedAtUtc)
- `IX_Seasons_OrganizationId_NormalizedName` (OrganizationId, NormalizedName) **unique**

Checks:

- `CK_Seasons_Dates`: `"EndsOn" IS NULL OR "StartsOn" IS NULL OR "EndsOn" >= "StartsOn"`

### SizeGroups

Entity `SizeGroup` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| IsActive | boolean | INTEGER |  |  |
| Name | character varying(100) | TEXT |  |  |
| NormalizedName | character varying(100) | TEXT |  |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| System | character varying(30) | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_SizeGroups_DeletedAtUtc` (DeletedAtUtc)
- `IX_SizeGroups_OrganizationId_NormalizedName` (OrganizationId, NormalizedName) **unique**

Checks:

- `CK_SizeGroups_System`: `"System" IN ('EU', 'UK', 'US', 'Kids', 'Custom', 'FreeSize')`

### Sizes

Entity `Size` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Code | character varying(10) | TEXT |  |  |
| IsActive | boolean | INTEGER |  |  |
| Label | character varying(20) | TEXT |  |  |
| NormalizedLabel | character varying(20) | TEXT |  |  |
| SizeGroupId | uuid | TEXT |  | FK → SizeGroups (Restrict) |
| SortOrder | integer | INTEGER |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Sizes_DeletedAtUtc` (DeletedAtUtc)
- `IX_Sizes_SizeGroupId_NormalizedLabel` (SizeGroupId, NormalizedLabel) **unique**
- `IX_Sizes_SizeGroupId_SortOrder` (SizeGroupId, SortOrder)

### SubCategories

Entity `SubCategory` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| CategoryId | uuid | TEXT |  | FK → Categories (Restrict) |
| IsActive | boolean | INTEGER |  |  |
| Name | character varying(100) | TEXT |  |  |
| NormalizedName | character varying(100) | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_SubCategories_CategoryId_NormalizedName` (CategoryId, NormalizedName) **unique**
- `IX_SubCategories_DeletedAtUtc` (DeletedAtUtc)

### TaxCategories

Entity `TaxCategory` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| IsActive | boolean | INTEGER |  |  |
| IsExempt | boolean | INTEGER |  |  |
| Name | character varying(100) | TEXT |  |  |
| NormalizedName | character varying(100) | TEXT |  |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| PricesIncludeTax | boolean | INTEGER |  |  |
| RatePercent | numeric(18,4) | INTEGER |  | ×10000 |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_TaxCategories_DeletedAtUtc` (DeletedAtUtc)
- `IX_TaxCategories_OrganizationId_NormalizedName` (OrganizationId, NormalizedName) **unique**

Checks:

- `CK_TaxCategories_RatePercent_NotNegative`: `"RatePercent" >= 0`

### TaxCategoryRates

Entity `TaxCategoryRate` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| EffectiveFrom | date | TEXT |  |  |
| RatePercent | numeric(18,4) | INTEGER |  | ×10000 |
| TaxCategoryId | uuid | TEXT |  | FK → TaxCategories (Restrict) |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |

Indexes:

- `IX_TaxCategoryRates_CreatedByUserId` (CreatedByUserId)
- `IX_TaxCategoryRates_TaxCategoryId_EffectiveFrom` (TaxCategoryId, EffectiveFrom) **unique**

Checks:

- `CK_TaxCategoryRates_RatePercent_NotNegative`: `"RatePercent" >= 0`

Triggers: `TR_TaxCategoryRates_NoDelete`, `TR_TaxCategoryRates_NoUpdate`

## Inventory

### InventoryBalances

Entity `InventoryBalance`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| AverageUnitCost | numeric(18,4) | INTEGER |  | ×10000 |
| LastMovementAtUtc | timestamp with time zone | TEXT | yes |  |
| LastReceivedAtUtc | timestamp with time zone | TEXT | yes |  |
| ProductVariantId | uuid | TEXT |  | FK → ProductVariants (Restrict) |
| QuantityDamaged | integer | INTEGER |  |  |
| QuantityInTransit | integer | INTEGER |  |  |
| QuantityOnHand | integer | INTEGER |  |  |
| QuantityReserved | integer | INTEGER |  |  |
| StockValue | numeric(18,2) | INTEGER |  | ×100; may be negative |
| WarehouseId | uuid | TEXT |  | FK → Warehouses (Restrict) |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_InventoryBalances_ProductVariantId` (ProductVariantId)
- `IX_InventoryBalances_WarehouseId_ProductVariantId` (WarehouseId, ProductVariantId) **unique**

Checks:

- `CK_InventoryBalances_AverageUnitCost_NotNegative`: `"AverageUnitCost" >= 0`
- `CK_InventoryBalances_QuantityDamaged`: `"QuantityDamaged" >= 0`
- `CK_InventoryBalances_QuantityInTransit`: `"QuantityInTransit" >= 0`
- `CK_InventoryBalances_QuantityReserved`: `"QuantityReserved" >= 0`

### InventoryReservations

Entity `InventoryReservation`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| ExpiresAtUtc | timestamp with time zone | TEXT | yes |  |
| ProductVariantId | uuid | TEXT |  | FK → ProductVariants (Restrict) |
| Quantity | integer | INTEGER |  |  |
| Reason | character varying(30) | TEXT |  |  |
| ReleasedAtUtc | timestamp with time zone | TEXT | yes |  |
| SourceId | uuid | TEXT | yes |  |
| WarehouseId | uuid | TEXT |  | FK → Warehouses (Restrict) |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_InventoryReservations_ProductVariantId` (ProductVariantId)
- `IX_InventoryReservations_SourceId` (SourceId)
- `IX_InventoryReservations_WarehouseId_ProductVariantId_Released~` (WarehouseId, ProductVariantId, ReleasedAtUtc)

Checks:

- `CK_InventoryReservations_Quantity`: `"Quantity" > 0`
- `CK_InventoryReservations_Reason`: `"Reason" IN ('HeldSale', 'StockTransfer', 'CustomerOrder')`

### InventoryTransactions

Entity `InventoryTransaction` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| ApprovedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| BalanceAfter | integer | INTEGER |  |  |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| BusinessDate | date | TEXT |  |  |
| Colour | character varying(100) | TEXT | yes |  |
| FromWarehouseId | uuid | TEXT | yes | FK → Warehouses (Restrict) |
| OccurredAtUtc | timestamp with time zone | TEXT |  |  |
| ProductId | uuid | TEXT |  | FK → Products (Restrict) |
| ProductVariantId | uuid | TEXT |  | FK → ProductVariants (Restrict) |
| QuantityChange | integer | INTEGER |  |  |
| Reason | character varying(200) | TEXT | yes |  |
| Size | character varying(20) | TEXT | yes |  |
| SourceDocumentId | uuid | TEXT |  |  |
| SourceDocumentNumber | character varying(30) | TEXT | yes |  |
| SourceDocumentType | character varying(30) | TEXT |  |  |
| SourceLineId | uuid | TEXT | yes |  |
| State | character varying(30) | TEXT |  |  |
| ToWarehouseId | uuid | TEXT | yes | FK → Warehouses (Restrict) |
| Type | character varying(30) | TEXT |  |  |
| UnitCost | numeric(18,4) | INTEGER |  | ×10000 |
| UserId | uuid | TEXT | yes | FK → Users (Restrict) |
| ValueChange | numeric(18,2) | INTEGER |  | ×100; may be negative |
| WarehouseId | uuid | TEXT |  | FK → Warehouses (Restrict) |

Indexes:

- `IX_InventoryTransactions_ApprovedByUserId` (ApprovedByUserId)
- `IX_InventoryTransactions_BranchId` (BranchId)
- `IX_InventoryTransactions_CostByDay` (BusinessDate, SourceDocumentType, ProductId, ValueChange)
- `IX_InventoryTransactions_FromWarehouseId` (FromWarehouseId)
- `IX_InventoryTransactions_ProductId_OccurredAtUtc` (ProductId, OccurredAtUtc)
- `IX_InventoryTransactions_SourceDocumentType_SourceDocumentId` (SourceDocumentType, SourceDocumentId)
- `IX_InventoryTransactions_SourceLine` (SourceDocumentType, SourceLineId, WarehouseId, Type, State) **unique** where `"SourceLineId" IS NOT NULL`
- `IX_InventoryTransactions_StockTotals` (ProductVariantId, WarehouseId, State, Type, OccurredAtUtc, QuantityChange, ValueChange)
- `IX_InventoryTransactions_ToWarehouseId` (ToWarehouseId)
- `IX_InventoryTransactions_Type_OccurredAtUtc` (Type, OccurredAtUtc)
- `IX_InventoryTransactions_UserId` (UserId)
- `IX_InventoryTransactions_WarehouseId` (WarehouseId)

Checks:

- `CK_InventoryTransactions_QuantityChange`: `"QuantityChange" <> 0`
- `CK_InventoryTransactions_SourceDocumentType`: `"SourceDocumentType" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'GiftCard', 'CustomerAccount', 'Loyalty', 'Expense', 'JournalEntry', 'JournalVoucher', 'PaymentVoucher', 'ReceiptVoucher', 'ContraVoucher', 'YearClosing', 'CashierShift', 'OpeningBalance')`
- `CK_InventoryTransactions_State`: `"State" IN ('Good', 'Damaged', 'InTransit')`
- `CK_InventoryTransactions_Type`: `"Type" IN ('Opening', 'GoodsReceipt', 'Sale', 'SaleReturn', 'PurchaseReturn', 'AdjustmentIn', 'AdjustmentOut', 'TransferOut', 'TransferIn', 'CountCorrection', 'Damaged', 'DamagedWriteOff', 'DamagedRepaired', 'Missing', 'BranchTransferOut', 'BranchTransferIn')`
- `CK_InventoryTransactions_UnitCost_NotNegative`: `"UnitCost" >= 0`

Triggers: `TR_InventoryTransactions_NoDelete`, `TR_InventoryTransactions_NoUpdate`

### StockAdjustmentLines

Entity `StockAdjustmentLine`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| LineNumber | integer | INTEGER |  |  |
| Notes | character varying(200) | TEXT | yes |  |
| ProductVariantId | uuid | TEXT |  | FK → ProductVariants (Restrict) |
| QuantityChange | integer | INTEGER |  |  |
| StockAdjustmentId | uuid | TEXT |  | FK → StockAdjustments (Cascade) |
| UnitCost | numeric(18,4) | INTEGER |  | ×10000 |

Indexes:

- `IX_StockAdjustmentLines_ProductVariantId` (ProductVariantId)
- `IX_StockAdjustmentLines_StockAdjustmentId_LineNumber` (StockAdjustmentId, LineNumber) **unique**

Checks:

- `CK_StockAdjustmentLines_LineNumber`: `"LineNumber" >= 1`
- `CK_StockAdjustmentLines_QuantityChange`: `"QuantityChange" <> 0`
- `CK_StockAdjustmentLines_UnitCost_NotNegative`: `"UnitCost" >= 0`

Triggers: `TR_StockAdjustmentLines_ParentLocked_NoDelete`, `TR_StockAdjustmentLines_ParentLocked_NoInsert`, `TR_StockAdjustmentLines_ParentLocked_NoUpdate`

### StockAdjustments

Entity `StockAdjustment`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| AdjustmentDate | date | TEXT |  |  |
| ApprovalRequestedAtUtc | timestamp with time zone | TEXT | yes |  |
| ApprovedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| ManagerApprovalId | uuid | TEXT | yes | FK → ManagerApprovals (Restrict) |
| Notes | character varying(500) | TEXT | yes |  |
| Number | character varying(30) | TEXT | yes |  |
| PostedAtUtc | timestamp with time zone | TEXT | yes |  |
| PostedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| Reason | character varying(30) | TEXT |  |  |
| RejectedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| RejectionReason | character varying(200) | TEXT | yes |  |
| RequestedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| Status | character varying(30) | TEXT |  |  |
| WarehouseId | uuid | TEXT |  | FK → Warehouses (Restrict) |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_StockAdjustments_AdjustmentDate` (AdjustmentDate)
- `IX_StockAdjustments_ApprovalRequestedAtUtc` (ApprovalRequestedAtUtc)
- `IX_StockAdjustments_ApprovedByUserId` (ApprovedByUserId)
- `IX_StockAdjustments_BranchId_Number` (BranchId, Number) **unique**
- `IX_StockAdjustments_BranchId_Status` (BranchId, Status)
- `IX_StockAdjustments_ManagerApprovalId` (ManagerApprovalId)
- `IX_StockAdjustments_Number` (Number)
- `IX_StockAdjustments_PostedByUserId` (PostedByUserId)
- `IX_StockAdjustments_RejectedByUserId` (RejectedByUserId)
- `IX_StockAdjustments_RequestedByUserId` (RequestedByUserId)
- `IX_StockAdjustments_WarehouseId` (WarehouseId)

Checks:

- `CK_StockAdjustments_PostedHasNumber`: `"Status" = 'Draft' OR ("Number" IS NOT NULL AND "PostedAtUtc" IS NOT NULL) OR "Status" = 'Cancelled'`
- `CK_StockAdjustments_Reason`: `"Reason" IN ('Damaged', 'Lost', 'Found', 'Correction', 'OpeningStock', 'Sample', 'DamagedWriteOff', 'Repaired', 'Other')`
- `CK_StockAdjustments_Status`: `"Status" IN ('Draft', 'Posted', 'Cancelled')`

Triggers: `TR_StockAdjustments_Locked_NoDelete`, `TR_StockAdjustments_Locked_NoUpdate`

### StockCountLines

Entity `StockCountLine`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| CountedQuantity | integer | INTEGER | yes |  |
| ExpectedQuantity | integer | INTEGER |  |  |
| LineNumber | integer | INTEGER |  |  |
| ProductVariantId | uuid | TEXT |  | FK → ProductVariants (Restrict) |
| StockCountId | uuid | TEXT |  | FK → StockCounts (Cascade) |
| UnitCost | numeric(18,4) | INTEGER |  | ×10000 |
| ValueChange | numeric(18,2) | INTEGER |  | ×100; may be negative |

Indexes:

- `IX_StockCountLines_ProductVariantId` (ProductVariantId)
- `IX_StockCountLines_StockCountId_LineNumber` (StockCountId, LineNumber) **unique**
- `IX_StockCountLines_StockCountId_ProductVariantId` (StockCountId, ProductVariantId) **unique**

Checks:

- `CK_StockCountLines_CountedQuantity`: `"CountedQuantity" IS NULL OR "CountedQuantity" >= 0`
- `CK_StockCountLines_LineNumber`: `"LineNumber" >= 1`
- `CK_StockCountLines_UnitCost_NotNegative`: `"UnitCost" >= 0`

Triggers: `TR_StockCountLines_ParentLocked_NoDelete`, `TR_StockCountLines_ParentLocked_NoInsert`, `TR_StockCountLines_ParentLocked_NoUpdate`

### StockCounts

Entity `StockCount`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| ApprovedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| CountDate | date | TEXT |  |  |
| Notes | character varying(500) | TEXT | yes |  |
| Number | character varying(30) | TEXT | yes |  |
| PostedAtUtc | timestamp with time zone | TEXT | yes |  |
| PostedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| Scope | character varying(200) | TEXT |  |  |
| Status | character varying(30) | TEXT |  |  |
| SubmittedAtUtc | timestamp with time zone | TEXT | yes |  |
| SubmittedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| WarehouseId | uuid | TEXT |  | FK → Warehouses (Restrict) |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_StockCounts_ApprovedByUserId` (ApprovedByUserId)
- `IX_StockCounts_BranchId_Number` (BranchId, Number) **unique**
- `IX_StockCounts_BranchId_Status` (BranchId, Status)
- `IX_StockCounts_Number` (Number)
- `IX_StockCounts_PostedByUserId` (PostedByUserId)
- `IX_StockCounts_SubmittedByUserId` (SubmittedByUserId)
- `IX_StockCounts_WarehouseId_Status` (WarehouseId, Status)

Checks:

- `CK_StockCounts_PostedHasNumber`: `"Status" = 'Draft' OR ("Number" IS NOT NULL AND "PostedAtUtc" IS NOT NULL) OR "Status" = 'Cancelled'`
- `CK_StockCounts_Status`: `"Status" IN ('Draft', 'Posted', 'Cancelled')`

Triggers: `TR_StockCounts_Locked_NoDelete`, `TR_StockCounts_Locked_NoUpdate`

### StockTransferLines

Entity `StockTransferLine`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| DispatchedAtCost | numeric(18,4) | INTEGER | yes | ×10000 |
| DispatchedValue | numeric(18,2) | INTEGER |  | ×100 |
| LineNumber | integer | INTEGER |  |  |
| ProductVariantId | uuid | TEXT |  | FK → ProductVariants (Restrict) |
| Quantity | integer | INTEGER |  |  |
| ReceivedQuantity | integer | INTEGER | yes |  |
| ReceivedValue | numeric(18,2) | INTEGER |  | ×100 |
| StockTransferId | uuid | TEXT |  | FK → StockTransfers (Cascade) |

Indexes:

- `IX_StockTransferLines_ProductVariantId` (ProductVariantId)
- `IX_StockTransferLines_StockTransferId_LineNumber` (StockTransferId, LineNumber) **unique**
- `IX_StockTransferLines_StockTransferId_ProductVariantId` (StockTransferId, ProductVariantId) **unique**

Checks:

- `CK_StockTransferLines_DispatchedAtCost_NotNegative`: `"DispatchedAtCost" >= 0`
- `CK_StockTransferLines_DispatchedValue_NotNegative`: `"DispatchedValue" >= 0`
- `CK_StockTransferLines_LineNumber`: `"LineNumber" >= 1`
- `CK_StockTransferLines_Quantity`: `"Quantity" > 0`
- `CK_StockTransferLines_ReceivedQuantity`: `"ReceivedQuantity" IS NULL OR ("ReceivedQuantity" >= 0 AND "ReceivedQuantity" <= "Quantity")`
- `CK_StockTransferLines_ReceivedValue_NotNegative`: `"ReceivedValue" >= 0`

Triggers: `TR_StockTransferLines_ParentLocked_NoDelete`, `TR_StockTransferLines_ParentLocked_NoInsert`, `TR_StockTransferLines_ParentLocked_NoUpdate`

### StockTransfers

Entity `StockTransfer`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| ApprovedAtUtc | timestamp with time zone | TEXT | yes |  |
| ApprovedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| DispatchedAtUtc | timestamp with time zone | TEXT | yes |  |
| DispatchedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| FromWarehouseId | uuid | TEXT |  | FK → Warehouses (Restrict) |
| Notes | character varying(500) | TEXT | yes |  |
| Number | character varying(30) | TEXT | yes |  |
| PostedAtUtc | timestamp with time zone | TEXT | yes |  |
| PostedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| ReceivedAtUtc | timestamp with time zone | TEXT | yes |  |
| ReceivedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| Stage | character varying(30) | TEXT |  |  |
| Status | character varying(30) | TEXT |  |  |
| ToBranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| ToWarehouseId | uuid | TEXT |  | FK → Warehouses (Restrict) |
| TransferDate | date | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_StockTransfers_ApprovedByUserId` (ApprovedByUserId)
- `IX_StockTransfers_BranchId_Number` (BranchId, Number) **unique**
- `IX_StockTransfers_BranchId_Status` (BranchId, Status)
- `IX_StockTransfers_DispatchedByUserId` (DispatchedByUserId)
- `IX_StockTransfers_FromWarehouseId` (FromWarehouseId)
- `IX_StockTransfers_Number` (Number)
- `IX_StockTransfers_PostedByUserId` (PostedByUserId)
- `IX_StockTransfers_ReceivedByUserId` (ReceivedByUserId)
- `IX_StockTransfers_Stage` (Stage)
- `IX_StockTransfers_ToBranchId_Stage` (ToBranchId, Stage)
- `IX_StockTransfers_ToWarehouseId` (ToWarehouseId)

Checks:

- `CK_StockTransfers_DifferentWarehouses`: `"FromWarehouseId" <> "ToWarehouseId"`
- `CK_StockTransfers_PostedHasNumber`: `"Status" = 'Draft' OR ("Number" IS NOT NULL AND "PostedAtUtc" IS NOT NULL) OR "Status" = 'Cancelled'`
- `CK_StockTransfers_Stage`: `"Stage" IN ('Draft', 'Approved', 'Dispatched', 'Received', 'Completed', 'Cancelled')`
- `CK_StockTransfers_Status`: `"Status" IN ('Draft', 'Posted', 'Cancelled')`

Triggers: `TR_StockTransfers_Locked_NoDelete`, `TR_StockTransfers_Locked_NoUpdate`

### Warehouses

Entity `Warehouse` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| IsActive | boolean | INTEGER |  |  |
| IsDefault | boolean | INTEGER |  |  |
| Name | character varying(100) | TEXT |  |  |
| NormalizedName | character varying(100) | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Warehouses_BranchId_NormalizedName` (BranchId, NormalizedName) **unique**
- `IX_Warehouses_DeletedAtUtc` (DeletedAtUtc)
- `IX_Warehouses_SingleDefault` (BranchId) **unique** where `"IsDefault" = TRUE`

## Sales

### CashCountLines

Entity `CashCountLine` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Amount | numeric(18,2) | INTEGER |  | ×100 |
| CashCountId | uuid | TEXT |  | FK → CashCounts (Restrict) |
| Denomination | numeric(18,2) | INTEGER |  | ×100 |
| Quantity | integer | INTEGER |  |  |

Indexes:

- `IX_CashCountLines_CashCountId_Denomination` (CashCountId, Denomination) **unique**

Checks:

- `CK_CashCountLines_Amount_NotNegative`: `"Amount" >= 0`
- `CK_CashCountLines_Denomination`: `"Denomination" > 0`
- `CK_CashCountLines_Denomination_NotNegative`: `"Denomination" >= 0`
- `CK_CashCountLines_Quantity`: `"Quantity" > 0`

Triggers: `TR_CashCountLines_NoDelete`, `TR_CashCountLines_NoUpdate`

### CashCounts

Entity `CashCount` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| CashierShiftId | uuid | TEXT |  | FK → CashierShifts (Restrict) |
| CountedAtUtc | timestamp with time zone | TEXT |  |  |
| OtherAmount | numeric(18,2) | INTEGER |  | ×100 |
| Purpose | character varying(30) | TEXT |  |  |
| Total | numeric(18,2) | INTEGER |  | ×100 |
| UserId | uuid | TEXT |  | FK → Users (Restrict) |

Indexes:

- `IX_CashCounts_CashierShiftId_Purpose` (CashierShiftId, Purpose) **unique**
- `IX_CashCounts_UserId` (UserId)

Checks:

- `CK_CashCounts_OtherAmount_NotNegative`: `"OtherAmount" >= 0`
- `CK_CashCounts_Purpose`: `"Purpose" IN ('Opening', 'Closing')`
- `CK_CashCounts_Total_NotNegative`: `"Total" >= 0`

Triggers: `TR_CashCounts_NoDelete`, `TR_CashCounts_NoUpdate`

### CashMovements

Entity `CashMovement` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Amount | numeric(18,2) | INTEGER |  | ×100 |
| ApprovalId | uuid | TEXT | yes | FK → ManagerApprovals (Restrict) |
| CashierShiftId | uuid | TEXT |  | FK → CashierShifts (Restrict) |
| IdempotencyKey | uuid | TEXT |  |  |
| OccurredAtUtc | timestamp with time zone | TEXT |  |  |
| Reason | character varying(200) | TEXT |  |  |
| Reference | character varying(100) | TEXT | yes |  |
| ReversesMovementId | uuid | TEXT | yes | FK → CashMovements (Restrict) |
| Type | character varying(30) | TEXT |  |  |
| UserId | uuid | TEXT |  | FK → Users (Restrict) |

Indexes:

- `IX_CashMovements_ApprovalId` (ApprovalId)
- `IX_CashMovements_CashierShiftId` (CashierShiftId)
- `IX_CashMovements_IdempotencyKey` (IdempotencyKey) **unique**
- `IX_CashMovements_ReversesMovementId` (ReversesMovementId) **unique** where `"ReversesMovementId" IS NOT NULL`
- `IX_CashMovements_UserId` (UserId)

Checks:

- `CK_CashMovements_Amount`: `"Amount" > 0`
- `CK_CashMovements_Amount_NotNegative`: `"Amount" >= 0`
- `CK_CashMovements_Type`: `"Type" IN ('Deposit', 'Withdrawal', 'Receipt', 'Expense', 'PettyCash', 'BankDeposit', 'FromAccounts', 'SupplierPayment')`

Triggers: `TR_CashMovements_NoDelete`, `TR_CashMovements_NoUpdate`

### CashierShifts

Entity `CashierShift`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| ApprovalId | uuid | TEXT | yes | FK → ManagerApprovals (Restrict) |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| BusinessDate | date | TEXT |  |  |
| CashDifference | numeric(18,2) | INTEGER | yes | ×100; may be negative |
| CashierUserId | uuid | TEXT |  | FK → Users (Restrict) |
| ClosedAtUtc | timestamp with time zone | TEXT | yes |  |
| ClosedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| CountedCash | numeric(18,2) | INTEGER | yes | ×100 |
| CounterId | uuid | TEXT |  | FK → Counters (Restrict) |
| ExpectedCash | numeric(18,2) | INTEGER | yes | ×100; may be negative |
| Notes | character varying(500) | TEXT | yes |  |
| Number | character varying(30) | TEXT |  |  |
| OpenedAtUtc | timestamp with time zone | TEXT |  |  |
| OpeningDifference | numeric(18,2) | INTEGER | yes | ×100; may be negative |
| OpeningFloat | numeric(18,2) | INTEGER |  | ×100 |
| OpeningNotes | text | TEXT | yes |  |
| PreviousShiftId | uuid | TEXT | yes | FK → CashierShifts (Restrict) |
| Status | character varying(30) | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_CashierShifts_ApprovalId` (ApprovalId)
- `IX_CashierShifts_BranchId_BusinessDate` (BranchId, BusinessDate)
- `IX_CashierShifts_CashierUserId_BusinessDate` (CashierUserId, BusinessDate)
- `IX_CashierShifts_ClosedByUserId` (ClosedByUserId)
- `IX_CashierShifts_Number` (Number) **unique**
- `IX_CashierShifts_PreviousShiftId` (PreviousShiftId) **unique** where `"PreviousShiftId" IS NOT NULL`
- `IX_CashierShifts_SingleOpenPerCounter` (CounterId) **unique** where `"Status" = 'Open'`

Checks:

- `CK_CashierShifts_Closed`: `("Status" = 'Open' AND "ClosedAtUtc" IS NULL) OR ("Status" = 'Closed' AND "ClosedAtUtc" IS NOT NULL AND "CountedCash" IS NOT NULL)`
- `CK_CashierShifts_CountedCash_NotNegative`: `"CountedCash" >= 0`
- `CK_CashierShifts_OpeningFloat_NotNegative`: `"OpeningFloat" >= 0`
- `CK_CashierShifts_Status`: `"Status" IN ('Open', 'Closed')`

Triggers: `TR_CashierShifts_Locked_NoDelete`, `TR_CashierShifts_Locked_NoUpdate`

### Exchanges

Entity `Exchange`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| BusinessDate | date | TEXT |  |  |
| DifferenceAmount | numeric(18,2) | INTEGER |  | ×100; may be negative |
| NewSaleId | uuid | TEXT |  | FK → Sales (Restrict) |
| Notes | character varying(500) | TEXT | yes |  |
| Number | character varying(30) | TEXT | yes |  |
| PostedAtUtc | timestamp with time zone | TEXT | yes |  |
| PostedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| SaleReturnId | uuid | TEXT |  | FK → SaleReturns (Restrict) |
| Status | character varying(30) | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Exchanges_BranchId_Number` (BranchId, Number) **unique**
- `IX_Exchanges_BranchId_Status` (BranchId, Status)
- `IX_Exchanges_NewSaleId` (NewSaleId) **unique**
- `IX_Exchanges_Number` (Number)
- `IX_Exchanges_PostedByUserId` (PostedByUserId)
- `IX_Exchanges_SaleReturnId` (SaleReturnId) **unique**

Checks:

- `CK_Exchanges_PostedHasNumber`: `"Status" = 'Draft' OR ("Number" IS NOT NULL AND "PostedAtUtc" IS NOT NULL) OR "Status" = 'Cancelled'`
- `CK_Exchanges_Status`: `"Status" IN ('Draft', 'Posted', 'Cancelled')`

Triggers: `TR_Exchanges_Locked_NoDelete`, `TR_Exchanges_Locked_NoUpdate`

### HeldSales

Entity `HeldSale`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| CartJson | text | TEXT |  |  |
| CompletedSaleId | uuid | TEXT | yes | FK → Sales (Restrict) |
| CounterId | uuid | TEXT | yes | FK → Counters (Restrict) |
| CustomerId | uuid | TEXT | yes | FK → Customers (Restrict) |
| HeldAtUtc | timestamp with time zone | TEXT |  |  |
| HeldByUserId | uuid | TEXT |  | FK → Users (Restrict) |
| Label | character varying(50) | TEXT |  |  |
| ResumedAtUtc | timestamp with time zone | TEXT | yes |  |
| Total | numeric(18,2) | INTEGER |  | ×100 |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_HeldSales_BranchId_ResumedAtUtc` (BranchId, ResumedAtUtc)
- `IX_HeldSales_CompletedSaleId` (CompletedSaleId)
- `IX_HeldSales_CounterId` (CounterId)
- `IX_HeldSales_CustomerId` (CustomerId)
- `IX_HeldSales_HeldByUserId` (HeldByUserId)

Checks:

- `CK_HeldSales_Total_NotNegative`: `"Total" >= 0`

### ReceiptSnapshots

Entity `ReceiptSnapshot` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Address | character varying(300) | TEXT |  |  |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| BranchName | character varying(100) | TEXT |  |  |
| DocumentId | uuid | TEXT |  |  |
| Email | character varying(150) | TEXT | yes |  |
| ExchangePolicy | character varying(500) | TEXT | yes |  |
| Kind | character varying(30) | TEXT |  |  |
| Phone | character varying(30) | TEXT | yes |  |
| ReceiptFooter | character varying(500) | TEXT | yes |  |
| SalesTaxNumber | character varying(50) | TEXT | yes |  |
| ShopName | character varying(150) | TEXT |  |  |
| TaxNumber | character varying(50) | TEXT | yes |  |
| WhatsApp | character varying(30) | TEXT | yes |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |

Indexes:

- `IX_ReceiptSnapshots_BranchId` (BranchId)
- `IX_ReceiptSnapshots_Kind_DocumentId` (Kind, DocumentId) **unique**

Checks:

- `CK_ReceiptSnapshots_Kind`: `"Kind" IN ('Sale', 'Return', 'CustomerPayment', 'SupplierPayment')`

Triggers: `TR_ReceiptSnapshots_NoDelete`, `TR_ReceiptSnapshots_NoUpdate`

### SaleLines

Entity `SaleLine`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| BillDiscountShare | numeric(18,2) | INTEGER |  | ×100 |
| DiscountAmount | numeric(18,2) | INTEGER |  | ×100 |
| GrossAmount | numeric(18,2) | INTEGER |  | ×100 |
| LineNumber | integer | INTEGER |  |  |
| NetAmount | numeric(18,2) | INTEGER |  | ×100 |
| ProductVariantId | uuid | TEXT |  | FK → ProductVariants (Restrict) |
| PromotionAmount | numeric(18,2) | INTEGER |  | ×100 |
| Quantity | integer | INTEGER |  |  |
| SaleId | uuid | TEXT |  | FK → Sales (Cascade) |
| TaxAmount | numeric(18,2) | INTEGER |  | ×100 |
| TaxCategoryId | uuid | TEXT | yes | FK → TaxCategories (Restrict) |
| TaxExempt | boolean | INTEGER |  |  |
| TaxIncluded | boolean | INTEGER |  |  |
| TaxRatePercent | numeric(18,4) | INTEGER |  | ×10000 |
| UnitCost | numeric(18,4) | INTEGER |  | ×10000 |
| UnitPrice | numeric(18,2) | INTEGER |  | ×100 |

Indexes:

- `IX_SaleLines_ProductVariantId` (ProductVariantId)
- `IX_SaleLines_SaleId_LineNumber` (SaleId, LineNumber) **unique**
- `IX_SaleLines_TaxCategoryId` (TaxCategoryId)

Checks:

- `CK_SaleLines_BillDiscountShare_NotNegative`: `"BillDiscountShare" >= 0`
- `CK_SaleLines_Discount`: `"DiscountAmount" <= "GrossAmount"`
- `CK_SaleLines_DiscountAmount_NotNegative`: `"DiscountAmount" >= 0`
- `CK_SaleLines_GrossAmount_NotNegative`: `"GrossAmount" >= 0`
- `CK_SaleLines_LineNumber`: `"LineNumber" >= 1`
- `CK_SaleLines_NetAmount`: `"NetAmount" = "GrossAmount" - "DiscountAmount" - "BillDiscountShare" + CASE WHEN "TaxIncluded" THEN 0 ELSE "TaxAmount" END`
- `CK_SaleLines_NetAmount_NotNegative`: `"NetAmount" >= 0`
- `CK_SaleLines_PromotionAmount`: `"PromotionAmount" <= "DiscountAmount"`
- `CK_SaleLines_PromotionAmount_NotNegative`: `"PromotionAmount" >= 0`
- `CK_SaleLines_Quantity`: `"Quantity" > 0`
- `CK_SaleLines_Tax`: `"TaxAmount" <= "NetAmount" AND ("TaxExempt" = FALSE OR "TaxAmount" = 0)`
- `CK_SaleLines_TaxAmount_NotNegative`: `"TaxAmount" >= 0`
- `CK_SaleLines_TaxRatePercent_NotNegative`: `"TaxRatePercent" >= 0`
- `CK_SaleLines_UnitCost_NotNegative`: `"UnitCost" >= 0`
- `CK_SaleLines_UnitPrice_NotNegative`: `"UnitPrice" >= 0`

Triggers: `TR_SaleLines_ParentLocked_NoDelete`, `TR_SaleLines_ParentLocked_NoInsert`, `TR_SaleLines_ParentLocked_NoUpdate`

### SalePayments

Entity `SalePayment`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Amount | numeric(18,2) | INTEGER |  | ×100 |
| GiftCardId | uuid | TEXT | yes | FK → GiftCards (Restrict) |
| Kind | character varying(30) | TEXT |  |  |
| LineNumber | integer | INTEGER |  |  |
| PaymentMethodId | uuid | TEXT | yes | FK → PaymentMethods (Restrict) |
| Reference | character varying(100) | TEXT | yes |  |
| SaleId | uuid | TEXT |  | FK → Sales (Cascade) |

Indexes:

- `IX_SalePayments_GiftCardId` (GiftCardId)
- `IX_SalePayments_PaymentMethodId` (PaymentMethodId)
- `IX_SalePayments_SaleId_LineNumber` (SaleId, LineNumber) **unique**

Checks:

- `CK_SalePayments_Amount`: `"Amount" > 0`
- `CK_SalePayments_Amount_NotNegative`: `"Amount" >= 0`
- `CK_SalePayments_Kind`: `"Kind" IN ('Cash', 'Card', 'BankTransfer', 'MobileWallet', 'GiftCard', 'StoreCredit', 'CustomerAccount', 'ExchangeCredit', 'LoyaltyPoints')`
- `CK_SalePayments_LineNumber`: `"LineNumber" >= 1`

Triggers: `TR_SalePayments_ParentLocked_NoDelete`, `TR_SalePayments_ParentLocked_NoInsert`, `TR_SalePayments_ParentLocked_NoUpdate`

### SalePromotions

Entity `SalePromotion`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Amount | numeric(18,2) | INTEGER |  | ×100 |
| CouponId | uuid | TEXT | yes | FK → Coupons (Restrict) |
| LineNumber | integer | INTEGER |  |  |
| Name | character varying(100) | TEXT |  |  |
| Pieces | integer | INTEGER |  |  |
| PromotionId | uuid | TEXT | yes | FK → Promotions (Restrict) |
| SaleId | uuid | TEXT |  | FK → Sales (Cascade) |
| SaleLineId | uuid | TEXT |  | FK → SaleLines (Restrict) |

Indexes:

- `IX_SalePromotions_CouponId` (CouponId)
- `IX_SalePromotions_PromotionId` (PromotionId)
- `IX_SalePromotions_SaleId_LineNumber` (SaleId, LineNumber) **unique**
- `IX_SalePromotions_SaleLineId` (SaleLineId)

Checks:

- `CK_SalePromotions_Amount`: `"Amount" > 0 AND "Pieces" > 0`
- `CK_SalePromotions_Amount_NotNegative`: `"Amount" >= 0`
- `CK_SalePromotions_Coupon`: `"CouponId" IS NULL OR "PromotionId" IS NOT NULL`
- `CK_SalePromotions_LineNumber`: `"LineNumber" >= 1`

Triggers: `TR_SalePromotions_ParentLocked_NoDelete`, `TR_SalePromotions_ParentLocked_NoInsert`, `TR_SalePromotions_ParentLocked_NoUpdate`

### SaleReturnLines

Entity `SaleReturnLine`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Condition | character varying(30) | TEXT |  |  |
| LineNumber | integer | INTEGER |  |  |
| OriginalSaleLineId | uuid | TEXT |  | FK → SaleLines (Restrict) |
| ProductVariantId | uuid | TEXT |  | FK → ProductVariants (Restrict) |
| Quantity | integer | INTEGER |  |  |
| Reason | character varying(100) | TEXT | yes |  |
| RefundAmount | numeric(18,2) | INTEGER |  | ×100 |
| Restock | boolean | INTEGER |  |  |
| SaleReturnId | uuid | TEXT |  | FK → SaleReturns (Cascade) |
| StockWarehouseId | uuid | TEXT |  | FK → Warehouses (Restrict) |
| TaxAmount | numeric(18,2) | INTEGER |  | ×100 |
| UnitCost | numeric(18,4) | INTEGER |  | ×10000 |

Indexes:

- `IX_SaleReturnLines_OriginalSaleLineId` (OriginalSaleLineId)
- `IX_SaleReturnLines_ProductVariantId` (ProductVariantId)
- `IX_SaleReturnLines_SaleReturnId_LineNumber` (SaleReturnId, LineNumber) **unique**
- `IX_SaleReturnLines_StockWarehouseId` (StockWarehouseId)

Checks:

- `CK_SaleReturnLines_Condition`: `"Condition" IN ('Resellable', 'Damaged', 'Defective')`
- `CK_SaleReturnLines_LineNumber`: `"LineNumber" >= 1`
- `CK_SaleReturnLines_Quantity`: `"Quantity" > 0`
- `CK_SaleReturnLines_RefundAmount_NotNegative`: `"RefundAmount" >= 0`
- `CK_SaleReturnLines_Restock`: `("Condition" = 'Resellable' AND "Restock") OR ("Condition" <> 'Resellable' AND NOT "Restock")`
- `CK_SaleReturnLines_Tax`: `"TaxAmount" <= "RefundAmount"`
- `CK_SaleReturnLines_TaxAmount_NotNegative`: `"TaxAmount" >= 0`
- `CK_SaleReturnLines_UnitCost_NotNegative`: `"UnitCost" >= 0`

Triggers: `TR_SaleReturnLines_ParentLocked_NoDelete`, `TR_SaleReturnLines_ParentLocked_NoInsert`, `TR_SaleReturnLines_ParentLocked_NoUpdate`

### SaleReturns

Entity `SaleReturn`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| ApprovalId | uuid | TEXT | yes | FK → ManagerApprovals (Restrict) |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| BusinessDate | date | TEXT |  |  |
| CashierShiftId | uuid | TEXT | yes | FK → CashierShifts (Restrict) |
| CashierUserId | uuid | TEXT |  | FK → Users (Restrict) |
| CustomerId | uuid | TEXT | yes | FK → Customers (Restrict) |
| ExchangeCredit | numeric(18,2) | INTEGER |  | ×100 |
| IdempotencyKey | uuid | TEXT |  |  |
| Notes | character varying(500) | TEXT | yes |  |
| Number | character varying(30) | TEXT | yes |  |
| OriginalSaleId | uuid | TEXT |  | FK → Sales (Restrict) |
| PointsBack | integer | INTEGER |  |  |
| PointsBackValue | numeric(18,2) | INTEGER |  | ×100 |
| PostedAtUtc | timestamp with time zone | TEXT | yes |  |
| PostedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| Reason | character varying(200) | TEXT | yes |  |
| RefundMethod | character varying(30) | TEXT |  |  |
| RefundPaid | numeric(18,2) | INTEGER |  | ×100 |
| RefundPaymentMethodId | uuid | TEXT | yes | FK → PaymentMethods (Restrict) |
| RefundReference | text | TEXT | yes |  |
| RefundTotal | numeric(18,2) | INTEGER |  | ×100 |
| Status | character varying(30) | TEXT |  |  |
| TaxTotal | numeric(18,2) | INTEGER |  | ×100 |
| WarehouseId | uuid | TEXT |  | FK → Warehouses (Restrict) |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_SaleReturns_ApprovalId` (ApprovalId)
- `IX_SaleReturns_BranchId_BusinessDate` (BranchId, BusinessDate)
- `IX_SaleReturns_BranchId_Number` (BranchId, Number) **unique**
- `IX_SaleReturns_BranchId_Status` (BranchId, Status)
- `IX_SaleReturns_CashierShiftId` (CashierShiftId)
- `IX_SaleReturns_CashierUserId_BusinessDate` (CashierUserId, BusinessDate)
- `IX_SaleReturns_CustomerId` (CustomerId)
- `IX_SaleReturns_IdempotencyKey` (IdempotencyKey) **unique**
- `IX_SaleReturns_Number` (Number)
- `IX_SaleReturns_OriginalSaleId` (OriginalSaleId)
- `IX_SaleReturns_PostedByUserId` (PostedByUserId)
- `IX_SaleReturns_RefundPaymentMethodId` (RefundPaymentMethodId)
- `IX_SaleReturns_WarehouseId` (WarehouseId)

Checks:

- `CK_SaleReturns_ExchangeCredit_NotNegative`: `"ExchangeCredit" >= 0`
- `CK_SaleReturns_PointsBackValue_NotNegative`: `"PointsBackValue" >= 0`
- `CK_SaleReturns_PostedHasNumber`: `"Status" = 'Draft' OR ("Number" IS NOT NULL AND "PostedAtUtc" IS NOT NULL) OR "Status" = 'Cancelled'`
- `CK_SaleReturns_Refund`: `"RefundPaid" + "ExchangeCredit" + "PointsBackValue" = "RefundTotal"`
- `CK_SaleReturns_RefundMethod`: `"RefundMethod" IN ('Cash', 'OriginalPayment', 'StoreCredit', 'Exchange')`
- `CK_SaleReturns_RefundPaid_NotNegative`: `"RefundPaid" >= 0`
- `CK_SaleReturns_RefundTotal_NotNegative`: `"RefundTotal" >= 0`
- `CK_SaleReturns_Status`: `"Status" IN ('Draft', 'Posted', 'Cancelled')`
- `CK_SaleReturns_Tax`: `"TaxTotal" <= "RefundTotal"`
- `CK_SaleReturns_TaxTotal_NotNegative`: `"TaxTotal" >= 0`

Triggers: `TR_SaleReturns_Locked_NoDelete`, `TR_SaleReturns_Locked_NoUpdate`

### Sales

Entity `Sale`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| AmountPaid | numeric(18,2) | INTEGER |  | ×100 |
| BillDiscount | numeric(18,2) | INTEGER |  | ×100 |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| BusinessDate | date | TEXT |  |  |
| CashierShiftId | uuid | TEXT | yes | FK → CashierShifts (Restrict) |
| CashierUserId | uuid | TEXT |  | FK → Users (Restrict) |
| ChangeGiven | numeric(18,2) | INTEGER |  | ×100 |
| CounterId | uuid | TEXT | yes | FK → Counters (Restrict) |
| CustomerId | uuid | TEXT | yes | FK → Customers (Restrict) |
| DiscountApprovalId | uuid | TEXT | yes | FK → ManagerApprovals (Restrict) |
| DiscountTax | character varying(30) | TEXT |  |  |
| GrandTotal | numeric(18,2) | INTEGER |  | ×100 |
| IdempotencyKey | uuid | TEXT |  |  |
| LineDiscountTotal | numeric(18,2) | INTEGER |  | ×100 |
| MembershipDiscount | numeric(18,2) | INTEGER |  | ×100 |
| MembershipName | character varying(130) | TEXT | yes |  |
| Notes | character varying(500) | TEXT | yes |  |
| Number | character varying(30) | TEXT | yes |  |
| PostedAtUtc | timestamp with time zone | TEXT | yes |  |
| PostedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| PriceLevel | character varying(30) | TEXT |  |  |
| PromotionDiscount | numeric(18,2) | INTEGER |  | ×100 |
| RoundingAdjustment | numeric(18,2) | INTEGER |  | ×100; may be negative |
| SalespersonEmployeeId | uuid | TEXT | yes | FK → Employees (Restrict) |
| Status | character varying(30) | TEXT |  |  |
| Subtotal | numeric(18,2) | INTEGER |  | ×100 |
| TaxRounding | character varying(30) | TEXT |  |  |
| TaxTotal | numeric(18,2) | INTEGER |  | ×100 |
| WarehouseId | uuid | TEXT |  | FK → Warehouses (Restrict) |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Sales_BranchId_BusinessDate` (BranchId, BusinessDate)
- `IX_Sales_BranchId_Number` (BranchId, Number) **unique**
- `IX_Sales_BranchId_Status` (BranchId, Status)
- `IX_Sales_CashierShiftId` (CashierShiftId)
- `IX_Sales_CashierUserId_BusinessDate` (CashierUserId, BusinessDate)
- `IX_Sales_CounterId` (CounterId)
- `IX_Sales_CustomerId` (CustomerId)
- `IX_Sales_DiscountApprovalId` (DiscountApprovalId)
- `IX_Sales_IdempotencyKey` (IdempotencyKey) **unique**
- `IX_Sales_Number` (Number)
- `IX_Sales_PostedByUserId` (PostedByUserId)
- `IX_Sales_SalespersonEmployeeId` (SalespersonEmployeeId)
- `IX_Sales_WarehouseId` (WarehouseId)

Checks:

- `CK_Sales_AmountPaid_NotNegative`: `"AmountPaid" >= 0`
- `CK_Sales_BillDiscount_NotNegative`: `"BillDiscount" >= 0`
- `CK_Sales_ChangeGiven_NotNegative`: `"ChangeGiven" >= 0`
- `CK_Sales_DiscountTax`: `"DiscountTax" IN ('AfterDiscount', 'OnFullPrice')`
- `CK_Sales_GrandTotal_NotNegative`: `"GrandTotal" >= 0`
- `CK_Sales_LineDiscountTotal_NotNegative`: `"LineDiscountTotal" >= 0`
- `CK_Sales_MembershipDiscount`: `"MembershipDiscount" <= "BillDiscount" AND ("MembershipDiscount" > 0) = ("MembershipName" IS NOT NULL)`
- `CK_Sales_MembershipDiscount_NotNegative`: `"MembershipDiscount" >= 0`
- `CK_Sales_PostedHasNumber`: `"Status" = 'Draft' OR ("Number" IS NOT NULL AND "PostedAtUtc" IS NOT NULL) OR "Status" = 'Cancelled'`
- `CK_Sales_PriceLevel`: `"PriceLevel" IN ('Retail', 'Wholesale')`
- `CK_Sales_PromotionDiscount`: `"PromotionDiscount" <= "LineDiscountTotal"`
- `CK_Sales_PromotionDiscount_NotNegative`: `"PromotionDiscount" >= 0`
- `CK_Sales_Status`: `"Status" IN ('Draft', 'Posted', 'Cancelled')`
- `CK_Sales_Subtotal_NotNegative`: `"Subtotal" >= 0`
- `CK_Sales_TaxRounding`: `"TaxRounding" IN ('PerLine', 'PerBill')`
- `CK_Sales_TaxTotal_NotNegative`: `"TaxTotal" >= 0`

Triggers: `TR_Sales_Locked_NoDelete`, `TR_Sales_Locked_NoUpdate`

## Purchasing

### GoodsReceiptLines

Entity `GoodsReceiptLine`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| GoodsReceiptId | uuid | TEXT |  | FK → GoodsReceipts (Cascade) |
| LandedCost | numeric(18,2) | INTEGER |  | ×100 |
| LineNumber | integer | INTEGER |  |  |
| LineTotal | numeric(18,2) | INTEGER |  | ×100 |
| ProductVariantId | uuid | TEXT |  | FK → ProductVariants (Restrict) |
| PurchaseOrderLineId | uuid | TEXT | yes | FK → PurchaseOrderLines (Restrict) |
| QuantityReceived | integer | INTEGER |  |  |
| UnitCost | numeric(18,4) | INTEGER |  | ×10000 |

Indexes:

- `IX_GoodsReceiptLines_GoodsReceiptId_LineNumber` (GoodsReceiptId, LineNumber) **unique**
- `IX_GoodsReceiptLines_ProductVariantId` (ProductVariantId)
- `IX_GoodsReceiptLines_PurchaseOrderLineId` (PurchaseOrderLineId)

Checks:

- `CK_GoodsReceiptLines_LandedCost_NotNegative`: `"LandedCost" >= 0`
- `CK_GoodsReceiptLines_LineNumber`: `"LineNumber" >= 1`
- `CK_GoodsReceiptLines_LineTotal_NotNegative`: `"LineTotal" >= 0`
- `CK_GoodsReceiptLines_Quantity`: `"QuantityReceived" > 0`
- `CK_GoodsReceiptLines_UnitCost_NotNegative`: `"UnitCost" >= 0`

Triggers: `TR_GoodsReceiptLines_ParentLocked_NoDelete`, `TR_GoodsReceiptLines_ParentLocked_NoInsert`, `TR_GoodsReceiptLines_ParentLocked_NoUpdate`

### GoodsReceipts

Entity `GoodsReceipt`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| DiscountAmount | numeric(18,2) | INTEGER |  | ×100 |
| FreightAmount | numeric(18,2) | INTEGER |  | ×100 |
| LandedTotal | numeric(18,2) | INTEGER |  | ×100 |
| Notes | character varying(500) | TEXT | yes |  |
| Number | character varying(30) | TEXT | yes |  |
| PostedAtUtc | timestamp with time zone | TEXT | yes |  |
| PostedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| PurchaseOrderId | uuid | TEXT | yes | FK → PurchaseOrders (Restrict) |
| ReceivedDate | date | TEXT |  |  |
| Status | character varying(30) | TEXT |  |  |
| SupplierDeliveryNote | character varying(60) | TEXT | yes |  |
| SupplierId | uuid | TEXT |  | FK → Suppliers (Restrict) |
| TaxAmount | numeric(18,2) | INTEGER |  | ×100 |
| TotalCost | numeric(18,2) | INTEGER |  | ×100 |
| WarehouseId | uuid | TEXT |  | FK → Warehouses (Restrict) |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_GoodsReceipts_BranchId_Number` (BranchId, Number) **unique**
- `IX_GoodsReceipts_BranchId_Status` (BranchId, Status)
- `IX_GoodsReceipts_Number` (Number)
- `IX_GoodsReceipts_PostedByUserId` (PostedByUserId)
- `IX_GoodsReceipts_PurchaseOrderId` (PurchaseOrderId)
- `IX_GoodsReceipts_SupplierId` (SupplierId)
- `IX_GoodsReceipts_WarehouseId` (WarehouseId)

Checks:

- `CK_GoodsReceipts_DiscountAmount_NotNegative`: `"DiscountAmount" >= 0`
- `CK_GoodsReceipts_FreightAmount_NotNegative`: `"FreightAmount" >= 0`
- `CK_GoodsReceipts_LandedTotal_NotNegative`: `"LandedTotal" >= 0`
- `CK_GoodsReceipts_PostedHasNumber`: `"Status" = 'Draft' OR ("Number" IS NOT NULL AND "PostedAtUtc" IS NOT NULL) OR "Status" = 'Cancelled'`
- `CK_GoodsReceipts_Status`: `"Status" IN ('Draft', 'Posted', 'Cancelled')`
- `CK_GoodsReceipts_TaxAmount_NotNegative`: `"TaxAmount" >= 0`
- `CK_GoodsReceipts_TotalCost_NotNegative`: `"TotalCost" >= 0`

Triggers: `TR_GoodsReceipts_Locked_NoDelete`, `TR_GoodsReceipts_Locked_NoUpdate`

### PurchaseInvoiceLines

Entity `PurchaseInvoiceLine`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| LineNumber | integer | INTEGER |  |  |
| LineTotal | numeric(18,2) | INTEGER |  | ×100 |
| ProductVariantId | uuid | TEXT |  | FK → ProductVariants (Restrict) |
| PurchaseInvoiceId | uuid | TEXT |  | FK → PurchaseInvoices (Cascade) |
| Quantity | integer | INTEGER |  |  |
| UnitCost | numeric(18,4) | INTEGER |  | ×10000 |

Indexes:

- `IX_PurchaseInvoiceLines_ProductVariantId` (ProductVariantId)
- `IX_PurchaseInvoiceLines_PurchaseInvoiceId_LineNumber` (PurchaseInvoiceId, LineNumber) **unique**

Checks:

- `CK_PurchaseInvoiceLines_LineNumber`: `"LineNumber" >= 1`
- `CK_PurchaseInvoiceLines_LineTotal_NotNegative`: `"LineTotal" >= 0`
- `CK_PurchaseInvoiceLines_Quantity`: `"Quantity" > 0`
- `CK_PurchaseInvoiceLines_UnitCost_NotNegative`: `"UnitCost" >= 0`

Triggers: `TR_PurchaseInvoiceLines_ParentLocked_NoDelete`, `TR_PurchaseInvoiceLines_ParentLocked_NoInsert`, `TR_PurchaseInvoiceLines_ParentLocked_NoUpdate`

### PurchaseInvoiceReceipts

Entity `PurchaseInvoiceReceipt` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| GoodsReceiptId | uuid | TEXT |  | FK → GoodsReceipts (Restrict) |
| PurchaseInvoiceId | uuid | TEXT |  | FK → PurchaseInvoices (Restrict) |

Indexes:

- `IX_PurchaseInvoiceReceipts_GoodsReceiptId` (GoodsReceiptId) **unique**
- `IX_PurchaseInvoiceReceipts_PurchaseInvoiceId` (PurchaseInvoiceId)

Triggers: `TR_PurchaseInvoiceReceipts_NoDelete`, `TR_PurchaseInvoiceReceipts_NoUpdate`

### PurchaseInvoices

Entity `PurchaseInvoice`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| DiscountAmount | numeric(18,2) | INTEGER |  | ×100 |
| DueDate | date | TEXT | yes |  |
| FreightAmount | numeric(18,2) | INTEGER |  | ×100 |
| InvoiceDate | date | TEXT |  |  |
| NormalizedSupplierInvoiceNumber | character varying(60) | TEXT |  |  |
| Notes | character varying(500) | TEXT | yes |  |
| Number | character varying(30) | TEXT | yes |  |
| PostedAtUtc | timestamp with time zone | TEXT | yes |  |
| PostedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| Status | character varying(30) | TEXT |  |  |
| Subtotal | numeric(18,2) | INTEGER |  | ×100 |
| SupplierId | uuid | TEXT |  | FK → Suppliers (Restrict) |
| SupplierInvoiceNumber | character varying(60) | TEXT |  |  |
| TaxAmount | numeric(18,2) | INTEGER |  | ×100 |
| TotalAmount | numeric(18,2) | INTEGER |  | ×100 |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_PurchaseInvoices_BranchId_Number` (BranchId, Number) **unique**
- `IX_PurchaseInvoices_BranchId_Status` (BranchId, Status)
- `IX_PurchaseInvoices_InvoiceDate` (InvoiceDate)
- `IX_PurchaseInvoices_Number` (Number)
- `IX_PurchaseInvoices_PostedByUserId` (PostedByUserId)
- `IX_PurchaseInvoices_SupplierId_NormalizedSupplierInvoiceNumber` (SupplierId, NormalizedSupplierInvoiceNumber) **unique**

Checks:

- `CK_PurchaseInvoices_DiscountAmount_NotNegative`: `"DiscountAmount" >= 0`
- `CK_PurchaseInvoices_DueDate`: `"DueDate" IS NULL OR "DueDate" >= "InvoiceDate"`
- `CK_PurchaseInvoices_FreightAmount_NotNegative`: `"FreightAmount" >= 0`
- `CK_PurchaseInvoices_PostedHasNumber`: `"Status" = 'Draft' OR ("Number" IS NOT NULL AND "PostedAtUtc" IS NOT NULL) OR "Status" = 'Cancelled'`
- `CK_PurchaseInvoices_Status`: `"Status" IN ('Draft', 'Posted', 'Cancelled')`
- `CK_PurchaseInvoices_Subtotal_NotNegative`: `"Subtotal" >= 0`
- `CK_PurchaseInvoices_TaxAmount_NotNegative`: `"TaxAmount" >= 0`
- `CK_PurchaseInvoices_TotalAmount_NotNegative`: `"TotalAmount" >= 0`

Triggers: `TR_PurchaseInvoices_Locked_NoDelete`, `TR_PurchaseInvoices_Locked_NoUpdate`

### PurchaseOrderClosures

Entity `PurchaseOrderClosure` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| ClosedAtUtc | timestamp with time zone | TEXT |  |  |
| ClosedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| PurchaseOrderId | uuid | TEXT |  | FK → PurchaseOrders (Restrict) |
| Reason | character varying(200) | TEXT | yes |  |

Indexes:

- `IX_PurchaseOrderClosures_ClosedByUserId` (ClosedByUserId)
- `IX_PurchaseOrderClosures_PurchaseOrderId` (PurchaseOrderId) **unique**

Triggers: `TR_PurchaseOrderClosures_NoDelete`, `TR_PurchaseOrderClosures_NoUpdate`

### PurchaseOrderLines

Entity `PurchaseOrderLine`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| LineNumber | integer | INTEGER |  |  |
| LineTotal | numeric(18,2) | INTEGER |  | ×100 |
| ProductVariantId | uuid | TEXT |  | FK → ProductVariants (Restrict) |
| PurchaseOrderId | uuid | TEXT |  | FK → PurchaseOrders (Cascade) |
| QuantityOrdered | integer | INTEGER |  |  |
| UnitCost | numeric(18,4) | INTEGER |  | ×10000 |

Indexes:

- `IX_PurchaseOrderLines_ProductVariantId` (ProductVariantId)
- `IX_PurchaseOrderLines_PurchaseOrderId_LineNumber` (PurchaseOrderId, LineNumber) **unique**

Checks:

- `CK_PurchaseOrderLines_LineNumber`: `"LineNumber" >= 1`
- `CK_PurchaseOrderLines_LineTotal_NotNegative`: `"LineTotal" >= 0`
- `CK_PurchaseOrderLines_Quantity`: `"QuantityOrdered" > 0`
- `CK_PurchaseOrderLines_UnitCost_NotNegative`: `"UnitCost" >= 0`

Triggers: `TR_PurchaseOrderLines_ParentLocked_NoDelete`, `TR_PurchaseOrderLines_ParentLocked_NoInsert`, `TR_PurchaseOrderLines_ParentLocked_NoUpdate`

### PurchaseOrders

Entity `PurchaseOrder`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| ExpectedDate | date | TEXT | yes |  |
| Notes | character varying(500) | TEXT | yes |  |
| Number | character varying(30) | TEXT | yes |  |
| OrderDate | date | TEXT |  |  |
| PostedAtUtc | timestamp with time zone | TEXT | yes |  |
| PostedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| Status | character varying(30) | TEXT |  |  |
| SupplierId | uuid | TEXT |  | FK → Suppliers (Restrict) |
| TotalAmount | numeric(18,2) | INTEGER |  | ×100 |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_PurchaseOrders_BranchId_Number` (BranchId, Number) **unique**
- `IX_PurchaseOrders_BranchId_Status` (BranchId, Status)
- `IX_PurchaseOrders_Number` (Number)
- `IX_PurchaseOrders_PostedByUserId` (PostedByUserId)
- `IX_PurchaseOrders_SupplierId` (SupplierId)

Checks:

- `CK_PurchaseOrders_PostedHasNumber`: `"Status" = 'Draft' OR ("Number" IS NOT NULL AND "PostedAtUtc" IS NOT NULL) OR "Status" = 'Cancelled'`
- `CK_PurchaseOrders_Status`: `"Status" IN ('Draft', 'Posted', 'Cancelled')`
- `CK_PurchaseOrders_TotalAmount_NotNegative`: `"TotalAmount" >= 0`

Triggers: `TR_PurchaseOrders_Locked_NoDelete`, `TR_PurchaseOrders_Locked_NoUpdate`

### PurchaseReturnLines

Entity `PurchaseReturnLine`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| LineNumber | integer | INTEGER |  |  |
| LineTotal | numeric(18,2) | INTEGER |  | ×100 |
| ProductVariantId | uuid | TEXT |  | FK → ProductVariants (Restrict) |
| PurchaseReturnId | uuid | TEXT |  | FK → PurchaseReturns (Cascade) |
| Quantity | integer | INTEGER |  |  |
| UnitCost | numeric(18,4) | INTEGER |  | ×10000 |

Indexes:

- `IX_PurchaseReturnLines_ProductVariantId` (ProductVariantId)
- `IX_PurchaseReturnLines_PurchaseReturnId_LineNumber` (PurchaseReturnId, LineNumber) **unique**

Checks:

- `CK_PurchaseReturnLines_LineNumber`: `"LineNumber" >= 1`
- `CK_PurchaseReturnLines_LineTotal_NotNegative`: `"LineTotal" >= 0`
- `CK_PurchaseReturnLines_Quantity`: `"Quantity" > 0`
- `CK_PurchaseReturnLines_UnitCost_NotNegative`: `"UnitCost" >= 0`

Triggers: `TR_PurchaseReturnLines_ParentLocked_NoDelete`, `TR_PurchaseReturnLines_ParentLocked_NoInsert`, `TR_PurchaseReturnLines_ParentLocked_NoUpdate`

### PurchaseReturns

Entity `PurchaseReturn`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| Notes | character varying(500) | TEXT | yes |  |
| Number | character varying(30) | TEXT | yes |  |
| PostedAtUtc | timestamp with time zone | TEXT | yes |  |
| PostedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| PurchaseInvoiceId | uuid | TEXT | yes | FK → PurchaseInvoices (Restrict) |
| Reason | character varying(200) | TEXT | yes |  |
| ReturnDate | date | TEXT |  |  |
| Status | character varying(30) | TEXT |  |  |
| StockValue | numeric(18,2) | INTEGER |  | ×100 |
| SupplierId | uuid | TEXT |  | FK → Suppliers (Restrict) |
| TotalAmount | numeric(18,2) | INTEGER |  | ×100 |
| WarehouseId | uuid | TEXT |  | FK → Warehouses (Restrict) |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_PurchaseReturns_BranchId_Number` (BranchId, Number) **unique**
- `IX_PurchaseReturns_BranchId_Status` (BranchId, Status)
- `IX_PurchaseReturns_Number` (Number)
- `IX_PurchaseReturns_PostedByUserId` (PostedByUserId)
- `IX_PurchaseReturns_PurchaseInvoiceId` (PurchaseInvoiceId)
- `IX_PurchaseReturns_SupplierId` (SupplierId)
- `IX_PurchaseReturns_WarehouseId` (WarehouseId)

Checks:

- `CK_PurchaseReturns_PostedHasNumber`: `"Status" = 'Draft' OR ("Number" IS NOT NULL AND "PostedAtUtc" IS NOT NULL) OR "Status" = 'Cancelled'`
- `CK_PurchaseReturns_Status`: `"Status" IN ('Draft', 'Posted', 'Cancelled')`
- `CK_PurchaseReturns_StockValue_NotNegative`: `"StockValue" >= 0`
- `CK_PurchaseReturns_TotalAmount_NotNegative`: `"TotalAmount" >= 0`

Triggers: `TR_PurchaseReturns_Locked_NoDelete`, `TR_PurchaseReturns_Locked_NoUpdate`

### SupplierLedgerEntries

Entity `SupplierLedgerEntry` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| Credit | numeric(18,2) | INTEGER |  | ×100 |
| Debit | numeric(18,2) | INTEGER |  | ×100 |
| Description | character varying(200) | TEXT |  |  |
| DocumentId | uuid | TEXT |  |  |
| DocumentNumber | character varying(30) | TEXT | yes |  |
| DocumentType | character varying(30) | TEXT |  |  |
| DueDate | date | TEXT | yes |  |
| EntryDate | date | TEXT |  |  |
| Kind | character varying(30) | TEXT |  |  |
| ReversesEntryId | uuid | TEXT | yes | FK → SupplierLedgerEntries (Restrict) |
| SupplierId | uuid | TEXT |  | FK → Suppliers (Restrict) |
| UserId | uuid | TEXT | yes | FK → Users (Restrict) |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |

Indexes:

- `IX_SupplierLedgerEntries_BranchId` (BranchId)
- `IX_SupplierLedgerEntries_DocumentType_DocumentId` (DocumentType, DocumentId) **unique**
- `IX_SupplierLedgerEntries_ReversesEntryId` (ReversesEntryId) **unique** where `"ReversesEntryId" IS NOT NULL`
- `IX_SupplierLedgerEntries_SupplierId_EntryDate` (SupplierId, EntryDate)
- `IX_SupplierLedgerEntries_UserId` (UserId)

Checks:

- `CK_SupplierLedgerEntries_Amounts`: `"Debit" >= 0 AND "Credit" >= 0 AND (("Debit" > 0 AND "Credit" = 0) OR ("Credit" > 0 AND "Debit" = 0))`
- `CK_SupplierLedgerEntries_Credit_NotNegative`: `"Credit" >= 0`
- `CK_SupplierLedgerEntries_Debit_NotNegative`: `"Debit" >= 0`
- `CK_SupplierLedgerEntries_DocumentType`: `"DocumentType" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'GiftCard', 'CustomerAccount', 'Loyalty', 'Expense', 'JournalEntry', 'JournalVoucher', 'PaymentVoucher', 'ReceiptVoucher', 'ContraVoucher', 'YearClosing', 'CashierShift', 'OpeningBalance')`
- `CK_SupplierLedgerEntries_DueDate`: `"DueDate" IS NULL OR "DueDate" >= "EntryDate"`
- `CK_SupplierLedgerEntries_Kind`: `"Kind" IN ('OpeningBalance', 'Purchase', 'Payment', 'Return', 'PaymentReversal')`

Triggers: `TR_SupplierLedgerEntries_NoDelete`, `TR_SupplierLedgerEntries_NoUpdate`

### SupplierPayments

Entity `SupplierPayment`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Amount | numeric(18,2) | INTEGER |  | ×100 |
| BankAccountId | uuid | TEXT | yes | FK → BankAccounts (Restrict) |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| IdempotencyKey | uuid | TEXT |  |  |
| Notes | character varying(500) | TEXT | yes |  |
| Number | character varying(30) | TEXT | yes |  |
| PaymentDate | date | TEXT |  |  |
| PaymentMethodId | uuid | TEXT |  | FK → PaymentMethods (Restrict) |
| PostedAtUtc | timestamp with time zone | TEXT | yes |  |
| PostedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| PurchaseInvoiceId | uuid | TEXT | yes | FK → PurchaseInvoices (Restrict) |
| Reference | character varying(100) | TEXT | yes |  |
| Status | character varying(30) | TEXT |  |  |
| SupplierId | uuid | TEXT |  | FK → Suppliers (Restrict) |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_SupplierPayments_BankAccountId` (BankAccountId)
- `IX_SupplierPayments_BranchId_Number` (BranchId, Number) **unique**
- `IX_SupplierPayments_BranchId_Status` (BranchId, Status)
- `IX_SupplierPayments_IdempotencyKey` (IdempotencyKey) **unique**
- `IX_SupplierPayments_Number` (Number)
- `IX_SupplierPayments_PaymentMethodId` (PaymentMethodId)
- `IX_SupplierPayments_PostedByUserId` (PostedByUserId)
- `IX_SupplierPayments_PurchaseInvoiceId` (PurchaseInvoiceId)
- `IX_SupplierPayments_SupplierId` (SupplierId)

Checks:

- `CK_SupplierPayments_Amount`: `"Amount" > 0`
- `CK_SupplierPayments_Amount_NotNegative`: `"Amount" >= 0`
- `CK_SupplierPayments_PostedHasNumber`: `"Status" = 'Draft' OR ("Number" IS NOT NULL AND "PostedAtUtc" IS NOT NULL) OR "Status" = 'Cancelled'`
- `CK_SupplierPayments_Status`: `"Status" IN ('Draft', 'Posted', 'Cancelled')`

Triggers: `TR_SupplierPayments_Locked_NoDelete`, `TR_SupplierPayments_Locked_NoUpdate`

### SupplierProductReferences

Entity `SupplierProductReference`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| LastUnitCost | numeric(18,4) | INTEGER | yes | ×10000 |
| NormalizedSupplierArticleNumber | character varying(30) | TEXT |  |  |
| ProductId | uuid | TEXT |  | FK → Products (Restrict) |
| SupplierArticleNumber | character varying(30) | TEXT |  |  |
| SupplierId | uuid | TEXT |  | FK → Suppliers (Restrict) |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_SupplierProductReferences_NormalizedSupplierArticleNumber` (NormalizedSupplierArticleNumber)
- `IX_SupplierProductReferences_ProductId` (ProductId)
- `IX_SupplierProductReferences_SupplierId_NormalizedSupplierArti~` (SupplierId, NormalizedSupplierArticleNumber) **unique**

Checks:

- `CK_SupplierProductReferences_LastUnitCost_NotNegative`: `"LastUnitCost" >= 0`

### Suppliers

Entity `Supplier` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Address | character varying(300) | TEXT | yes |  |
| Code | character varying(20) | TEXT |  |  |
| CompanyName | character varying(150) | TEXT | yes |  |
| ContactPerson | character varying(100) | TEXT | yes |  |
| CreditLimit | numeric(18,2) | INTEGER | yes | ×100 |
| Email | character varying(150) | TEXT | yes |  |
| IsActive | boolean | INTEGER |  |  |
| Name | character varying(150) | TEXT |  |  |
| NormalizedCode | character varying(20) | TEXT |  |  |
| Notes | character varying(500) | TEXT | yes |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| PayableAccountId | uuid | TEXT | yes | FK → Accounts (Restrict) |
| PaymentTermsDays | integer | INTEGER |  |  |
| Phone | character varying(30) | TEXT | yes |  |
| SalesTaxNumber | character varying(50) | TEXT | yes |  |
| TaxNumber | character varying(50) | TEXT | yes |  |
| WhatsApp | character varying(30) | TEXT | yes |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Suppliers_DeletedAtUtc` (DeletedAtUtc)
- `IX_Suppliers_Name` (Name)
- `IX_Suppliers_OrganizationId_NormalizedCode` (OrganizationId, NormalizedCode) **unique**
- `IX_Suppliers_PayableAccountId` (PayableAccountId)

Checks:

- `CK_Suppliers_CreditLimit_NotNegative`: `"CreditLimit" >= 0`
- `CK_Suppliers_PaymentTermsDays`: `"PaymentTermsDays" BETWEEN 0 AND 365`

## Customers

### CustomerPayments

Entity `CustomerPayment`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Amount | numeric(18,2) | INTEGER |  | ×100 |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| CashMovementId | uuid | TEXT | yes | FK → CashMovements (Restrict) |
| CashierShiftId | uuid | TEXT | yes | FK → CashierShifts (Restrict) |
| CustomerId | uuid | TEXT |  | FK → Customers (Restrict) |
| IdempotencyKey | uuid | TEXT |  |  |
| Notes | character varying(500) | TEXT | yes |  |
| Number | character varying(30) | TEXT | yes |  |
| PaymentDate | date | TEXT |  |  |
| PaymentMethodId | uuid | TEXT |  | FK → PaymentMethods (Restrict) |
| PostedAtUtc | timestamp with time zone | TEXT | yes |  |
| PostedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| Reference | character varying(100) | TEXT | yes |  |
| Status | character varying(30) | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_CustomerPayments_BranchId_Number` (BranchId, Number) **unique**
- `IX_CustomerPayments_BranchId_Status` (BranchId, Status)
- `IX_CustomerPayments_CashMovementId` (CashMovementId) **unique** where `"CashMovementId" IS NOT NULL`
- `IX_CustomerPayments_CashierShiftId` (CashierShiftId)
- `IX_CustomerPayments_CustomerId` (CustomerId)
- `IX_CustomerPayments_IdempotencyKey` (IdempotencyKey) **unique**
- `IX_CustomerPayments_Number` (Number)
- `IX_CustomerPayments_PaymentMethodId` (PaymentMethodId)
- `IX_CustomerPayments_PostedByUserId` (PostedByUserId)

Checks:

- `CK_CustomerPayments_Amount`: `"Amount" > 0`
- `CK_CustomerPayments_Amount_NotNegative`: `"Amount" >= 0`
- `CK_CustomerPayments_PostedHasNumber`: `"Status" = 'Draft' OR ("Number" IS NOT NULL AND "PostedAtUtc" IS NOT NULL) OR "Status" = 'Cancelled'`
- `CK_CustomerPayments_Status`: `"Status" IN ('Draft', 'Posted', 'Cancelled')`

Triggers: `TR_CustomerPayments_Locked_NoDelete`, `TR_CustomerPayments_Locked_NoUpdate`

### Customers

Entity `Customer` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Address | character varying(300) | TEXT | yes |  |
| BirthDate | date | TEXT | yes |  |
| Category | character varying(30) | TEXT |  |  |
| Code | character varying(20) | TEXT |  |  |
| CreditLimit | numeric(18,2) | INTEGER |  | ×100 |
| Email | character varying(150) | TEXT | yes |  |
| IsActive | boolean | INTEGER |  |  |
| LastReminderAtUtc | timestamp with time zone | TEXT | yes |  |
| MemberSince | date | TEXT | yes |  |
| MembershipNumber | character varying(30) | TEXT | yes |  |
| MessagesAllowedAtUtc | timestamp with time zone | TEXT | yes |  |
| Name | character varying(150) | TEXT |  |  |
| NormalizedCode | character varying(20) | TEXT |  |  |
| NormalizedPhone | character varying(30) | TEXT | yes |  |
| Notes | character varying(500) | TEXT | yes |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| Phone | character varying(30) | TEXT | yes |  |
| PointsBalance | integer | INTEGER |  |  |
| PointsEarned | integer | INTEGER |  |  |
| PreferredSize | character varying(20) | TEXT | yes |  |
| ReceivableAccountId | uuid | TEXT | yes | FK → Accounts (Restrict) |
| WhatsAppNumber | character varying(30) | TEXT | yes |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Customers_DeletedAtUtc` (DeletedAtUtc)
- `IX_Customers_Name` (Name)
- `IX_Customers_NormalizedPhone` (NormalizedPhone)
- `IX_Customers_OrganizationId_MembershipNumber` (OrganizationId, MembershipNumber) **unique** where `"MembershipNumber" IS NOT NULL`
- `IX_Customers_OrganizationId_NormalizedCode` (OrganizationId, NormalizedCode) **unique**
- `IX_Customers_ReceivableAccountId` (ReceivableAccountId)

Checks:

- `CK_Customers_Category`: `"Category" IN ('Regular', 'Vip', 'Wholesale', 'Staff')`
- `CK_Customers_CreditLimit_NotNegative`: `"CreditLimit" >= 0`

### GiftCardTransactions

Entity `GiftCardTransaction` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| AmountChange | numeric(18,2) | INTEGER |  | ×100; may be negative |
| BalanceAfter | numeric(18,2) | INTEGER |  | ×100 |
| GiftCardId | uuid | TEXT |  | FK → GiftCards (Restrict) |
| OccurredAtUtc | timestamp with time zone | TEXT |  |  |
| SaleId | uuid | TEXT | yes | FK → Sales (Restrict) |
| Type | character varying(30) | TEXT |  |  |
| UserId | uuid | TEXT | yes | FK → Users (Restrict) |

Indexes:

- `IX_GiftCardTransactions_GiftCardId_OccurredAtUtc` (GiftCardId, OccurredAtUtc)
- `IX_GiftCardTransactions_SaleId` (SaleId)
- `IX_GiftCardTransactions_UserId` (UserId)

Checks:

- `CK_GiftCardTransactions_AmountChange`: `"AmountChange" <> 0`
- `CK_GiftCardTransactions_BalanceAfter_NotNegative`: `"BalanceAfter" >= 0`
- `CK_GiftCardTransactions_Type`: `"Type" IN ('Issue', 'TopUp', 'Redeem', 'Refund', 'Expire')`

Triggers: `TR_GiftCardTransactions_NoDelete`, `TR_GiftCardTransactions_NoUpdate`

### GiftCards

Entity `GiftCard`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Balance | numeric(18,2) | INTEGER |  | ×100 |
| CardNumber | character varying(30) | TEXT |  |  |
| CustomerId | uuid | TEXT | yes | FK → Customers (Restrict) |
| ExpiresOn | date | TEXT | yes |  |
| IssuedOn | date | TEXT |  |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| Status | character varying(30) | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_GiftCards_CustomerId` (CustomerId)
- `IX_GiftCards_OrganizationId_CardNumber` (OrganizationId, CardNumber) **unique**

Checks:

- `CK_GiftCards_Balance_NotNegative`: `"Balance" >= 0`
- `CK_GiftCards_Status`: `"Status" IN ('Active', 'Blocked')`

### LoyaltyTransactions

Entity `LoyaltyTransaction` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| BalanceAfter | integer | INTEGER |  |  |
| CustomerId | uuid | TEXT |  | FK → Customers (Restrict) |
| ExpiresOn | date | TEXT | yes |  |
| Notes | character varying(200) | TEXT | yes |  |
| OccurredAtUtc | timestamp with time zone | TEXT |  |  |
| Points | integer | INTEGER |  |  |
| SaleId | uuid | TEXT | yes | FK → Sales (Restrict) |
| SaleReturnId | uuid | TEXT | yes | FK → SaleReturns (Restrict) |
| Type | character varying(30) | TEXT |  |  |
| UserId | uuid | TEXT | yes | FK → Users (Restrict) |

Indexes:

- `IX_LoyaltyTransactions_CustomerId_OccurredAtUtc` (CustomerId, OccurredAtUtc)
- `IX_LoyaltyTransactions_SaleId_Type` (SaleId, Type) **unique** where `"SaleId" IS NOT NULL AND "SaleReturnId" IS NULL`
- `IX_LoyaltyTransactions_SaleReturnId_Type` (SaleReturnId, Type) **unique** where `"SaleReturnId" IS NOT NULL`
- `IX_LoyaltyTransactions_UserId` (UserId)

Checks:

- `CK_LoyaltyTransactions_Points`: `"Points" <> 0`
- `CK_LoyaltyTransactions_Sign`: `"Type" = 'Adjusted' OR ("Points" > 0) = ("Type" IN ('Earned', 'GivenBack'))`
- `CK_LoyaltyTransactions_Type`: `"Type" IN ('Earned', 'Redeemed', 'Expired', 'Adjusted', 'Reversed', 'GivenBack')`

Triggers: `TR_LoyaltyTransactions_NoDelete`, `TR_LoyaltyTransactions_NoUpdate`

### MembershipLevels

Entity `MembershipLevel` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| DiscountPercent | numeric(18,4) | INTEGER |  | ×10000 |
| IsActive | boolean | INTEGER |  |  |
| MinimumPoints | integer | INTEGER |  |  |
| Name | character varying(100) | TEXT |  |  |
| NormalizedName | character varying(100) | TEXT |  |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| PointsMultiplier | numeric(18,4) | INTEGER |  | ×10000 |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_MembershipLevels_DeletedAtUtc` (DeletedAtUtc)
- `IX_MembershipLevels_OrganizationId_NormalizedName` (OrganizationId, NormalizedName) **unique**

Checks:

- `CK_MembershipLevels_DiscountPercent_NotNegative`: `"DiscountPercent" >= 0`
- `CK_MembershipLevels_PointsMultiplier_NotNegative`: `"PointsMultiplier" >= 0`
- `CK_MembershipLevels_Rules`: `"MinimumPoints" >= 0`

## Promotions

### CollectionArticles

Entity `CollectionArticle`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| CollectionId | uuid | TEXT |  | FK → Collections (Restrict) |
| ProductId | uuid | TEXT |  | FK → Products (Restrict) |

Indexes:

- `IX_CollectionArticles_CollectionId_ProductId` (CollectionId, ProductId) **unique**
- `IX_CollectionArticles_ProductId` (ProductId)

### Coupons

Entity `Coupon` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Code | character varying(30) | TEXT |  |  |
| IsActive | boolean | INTEGER |  |  |
| MaxUses | integer | INTEGER | yes |  |
| NormalizedCode | character varying(30) | TEXT |  |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| PromotionId | uuid | TEXT |  | FK → Promotions (Restrict) |
| TimesUsed | integer | INTEGER |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Coupons_DeletedAtUtc` (DeletedAtUtc)
- `IX_Coupons_OrganizationId_NormalizedCode` (OrganizationId, NormalizedCode) **unique**
- `IX_Coupons_PromotionId` (PromotionId)

Checks:

- `CK_Coupons_Uses`: `"TimesUsed" >= 0 AND ("MaxUses" IS NULL OR "TimesUsed" <= "MaxUses")`

### PromotionTargets

Entity `PromotionTarget`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Kind | character varying(30) | TEXT |  |  |
| PromotionId | uuid | TEXT |  | FK → Promotions (Cascade) |
| TargetId | uuid | TEXT |  |  |

Indexes:

- `IX_PromotionTargets_PromotionId_Kind_TargetId` (PromotionId, Kind, TargetId) **unique**

Checks:

- `CK_PromotionTargets_Kind`: `"Kind" IN ('Article', 'Category', 'Brand', 'Collection', 'Colour', 'Size')`

### Promotions

Entity `Promotion` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| BelowMinimumApproved | boolean | INTEGER |  |  |
| BuyQuantity | integer | INTEGER |  |  |
| Combines | boolean | INTEGER |  |  |
| CustomerCategory | character varying(30) | TEXT | yes |  |
| DiscountType | character varying(30) | TEXT |  |  |
| DiscountValue | numeric(18,4) | INTEGER |  | ×10000 |
| EndsOn | date | TEXT |  |  |
| GetQuantity | integer | INTEGER |  |  |
| IsActive | boolean | INTEGER |  |  |
| MaxUses | integer | INTEGER | yes |  |
| MaxUsesPerCustomer | integer | INTEGER | yes |  |
| MembersOnly | boolean | INTEGER |  |  |
| MinimumAmount | numeric(18,2) | INTEGER |  | ×100 |
| MinimumQuantity | integer | INTEGER |  |  |
| Name | character varying(100) | TEXT |  |  |
| Notes | character varying(500) | TEXT | yes |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| Prices | character varying(30) | TEXT |  |  |
| Priority | integer | INTEGER |  |  |
| StartsOn | date | TEXT |  |  |
| TimesUsed | integer | INTEGER |  |  |
| Type | character varying(30) | TEXT |  |  |
| WithMembership | boolean | INTEGER |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Promotions_DeletedAtUtc` (DeletedAtUtc)
- `IX_Promotions_OrganizationId_StartsOn_EndsOn` (OrganizationId, StartsOn, EndsOn)

Checks:

- `CK_Promotions_CustomerCategory`: `"CustomerCategory" IN ('Regular', 'Vip', 'Wholesale', 'Staff')`
- `CK_Promotions_Dates`: `"EndsOn" >= "StartsOn"`
- `CK_Promotions_DiscountType`: `"DiscountType" IN ('Percentage', 'FixedAmount')`
- `CK_Promotions_DiscountValue_NotNegative`: `"DiscountValue" >= 0`
- `CK_Promotions_MinimumAmount_NotNegative`: `"MinimumAmount" >= 0`
- `CK_Promotions_Prices`: `"Prices" IN ('Retail', 'Wholesale', 'Both')`
- `CK_Promotions_Quantities`: `"BuyQuantity" >= 1 AND "GetQuantity" >= 1 AND "MinimumQuantity" >= 1 AND "Priority" BETWEEN 1 AND 99`
- `CK_Promotions_Type`: `"Type" IN ('Percentage', 'FixedAmount', 'Article', 'Category', 'Brand', 'SizeClearance', 'ColourClearance', 'BuyOneGetOne', 'BuyTwo', 'Bundle', 'MinimumBill', 'Membership', 'Coupon', 'Wholesale')`
- `CK_Promotions_Uses`: `"TimesUsed" >= 0 AND ("MaxUses" IS NULL OR "TimesUsed" <= "MaxUses") AND ("MaxUsesPerCustomer" IS NULL OR "MaxUsesPerCustomer" >= 1)`

## Accounting

### AccountVouchers

Entity `AccountVoucher` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Amount | numeric(18,2) | INTEGER |  | ×100 |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| Date | date | TEXT |  |  |
| Description | character varying(250) | TEXT |  |  |
| IdempotencyKey | uuid | TEXT |  |  |
| JournalEntryId | uuid | TEXT |  | FK → JournalEntries (Restrict) |
| Kind | character varying(30) | TEXT |  |  |
| Number | character varying(30) | TEXT |  |  |
| Party | character varying(150) | TEXT | yes |  |
| RecordedAtUtc | timestamp with time zone | TEXT |  |  |
| Reference | character varying(100) | TEXT | yes |  |
| ReversesVoucherId | uuid | TEXT | yes | FK → AccountVouchers (Restrict) |
| UserId | uuid | TEXT |  | FK → Users (Restrict) |

Indexes:

- `IX_AccountVouchers_BranchId_Date` (BranchId, Date)
- `IX_AccountVouchers_BranchId_Number` (BranchId, Number) **unique**
- `IX_AccountVouchers_IdempotencyKey` (IdempotencyKey) **unique**
- `IX_AccountVouchers_JournalEntryId` (JournalEntryId) **unique**
- `IX_AccountVouchers_ReversesVoucherId` (ReversesVoucherId) **unique** where `"ReversesVoucherId" IS NOT NULL`
- `IX_AccountVouchers_UserId` (UserId)

Checks:

- `CK_AccountVouchers_Amount`: `"Amount" > 0`
- `CK_AccountVouchers_Amount_NotNegative`: `"Amount" >= 0`
- `CK_AccountVouchers_Kind`: `"Kind" IN ('Journal', 'Payment', 'Receipt', 'Contra', 'Opening')`

Triggers: `TR_AccountVouchers_NoDelete`, `TR_AccountVouchers_NoUpdate`

### AccountingPeriods

Entity `AccountingPeriod`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| EndDate | date | TEXT |  |  |
| FiscalYearId | uuid | TEXT |  | FK → FiscalYears (Restrict) |
| PeriodNumber | integer | INTEGER |  |  |
| StartDate | date | TEXT |  |  |
| Status | character varying(30) | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_AccountingPeriods_FiscalYearId_PeriodNumber` (FiscalYearId, PeriodNumber) **unique**
- `IX_AccountingPeriods_StartDate_EndDate` (StartDate, EndDate)

Checks:

- `CK_AccountingPeriods_Dates`: `"EndDate" >= "StartDate"`
- `CK_AccountingPeriods_PeriodNumber`: `"PeriodNumber" BETWEEN 1 AND 13`
- `CK_AccountingPeriods_Status`: `"Status" IN ('Open', 'Closed')`

### Accounts

Entity `Account` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Code | character varying(20) | TEXT |  |  |
| IsActive | boolean | INTEGER |  |  |
| IsPostable | boolean | INTEGER |  |  |
| IsSystem | boolean | INTEGER |  |  |
| Name | character varying(150) | TEXT |  |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| ParentAccountId | uuid | TEXT | yes | FK → Accounts (Restrict) |
| Type | character varying(30) | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Accounts_DeletedAtUtc` (DeletedAtUtc)
- `IX_Accounts_OrganizationId_Code` (OrganizationId, Code) **unique**
- `IX_Accounts_ParentAccountId` (ParentAccountId)

Checks:

- `CK_Accounts_NotOwnParent`: `"ParentAccountId" IS NULL OR "ParentAccountId" <> "Id"`
- `CK_Accounts_Type`: `"Type" IN ('Asset', 'Liability', 'Equity', 'Income', 'Expense')`

### BankAccounts

Entity `BankAccount` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| AccountNumber | character varying(34) | TEXT |  |  |
| AccountTitle | character varying(150) | TEXT |  |  |
| BankName | character varying(100) | TEXT |  |  |
| IsActive | boolean | INTEGER |  |  |
| LedgerAccountId | uuid | TEXT | yes | FK → Accounts (Restrict) |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_BankAccounts_DeletedAtUtc` (DeletedAtUtc)
- `IX_BankAccounts_LedgerAccountId` (LedgerAccountId)
- `IX_BankAccounts_OrganizationId_AccountNumber` (OrganizationId, AccountNumber) **unique**

### BankReconciliationLines

Entity `BankReconciliationLine`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| BankReconciliationId | uuid | TEXT |  | FK → BankReconciliations (Cascade) |
| JournalEntryLineId | uuid | TEXT |  | FK → JournalEntryLines (Restrict) |

Indexes:

- `IX_BankReconciliationLines_BankReconciliationId` (BankReconciliationId)
- `IX_BankReconciliationLines_JournalEntryLineId` (JournalEntryLineId) **unique**

### BankReconciliations

Entity `BankReconciliation`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| AccountId | uuid | TEXT |  | FK → Accounts (Restrict) |
| BookBalance | numeric(18,2) | INTEGER |  | ×100; may be negative |
| CompletedAtUtc | timestamp with time zone | TEXT |  |  |
| Notes | character varying(300) | TEXT | yes |  |
| StatementBalance | numeric(18,2) | INTEGER |  | ×100; may be negative |
| StatementDate | date | TEXT |  |  |
| UserId | uuid | TEXT |  | FK → Users (Restrict) |

Indexes:

- `IX_BankReconciliations_AccountId_StatementDate` (AccountId, StatementDate)
- `IX_BankReconciliations_UserId` (UserId)

### CustomerAccountEntries

Entity `CustomerAccountEntry` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| Change | numeric(18,2) | INTEGER |  | ×100; may be negative |
| CustomerId | uuid | TEXT |  | FK → Customers (Restrict) |
| Date | date | TEXT |  |  |
| Description | character varying(200) | TEXT |  |  |
| IdempotencyKey | uuid | TEXT |  |  |
| JournalNumber | character varying(30) | TEXT |  |  |
| Kind | character varying(30) | TEXT |  |  |
| PaymentId | uuid | TEXT | yes | FK → CustomerPayments (Restrict) |
| RecordedAtUtc | timestamp with time zone | TEXT |  |  |
| UserId | uuid | TEXT |  | FK → Users (Restrict) |

Indexes:

- `IX_CustomerAccountEntries_BranchId` (BranchId)
- `IX_CustomerAccountEntries_CustomerId_Date` (CustomerId, Date)
- `IX_CustomerAccountEntries_IdempotencyKey` (IdempotencyKey) **unique**
- `IX_CustomerAccountEntries_PaymentId` (PaymentId) **unique** where `"PaymentId" IS NOT NULL`
- `IX_CustomerAccountEntries_SingleOpening` (CustomerId) **unique** where `"Kind" = 'OpeningBalance'`
- `IX_CustomerAccountEntries_UserId` (UserId)

Checks:

- `CK_CustomerAccountEntries_Change`: `"Change" <> 0`
- `CK_CustomerAccountEntries_Kind`: `"Kind" IN ('OpeningBalance', 'PaymentReversal', 'WriteOff')`
- `CK_CustomerAccountEntries_Payment`: `("Kind" = 'PaymentReversal') = ("PaymentId" IS NOT NULL)`

Triggers: `TR_CustomerAccountEntries_NoDelete`, `TR_CustomerAccountEntries_NoUpdate`

### ExpenseAttachments

Entity `ExpenseAttachment` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| ContentType | character varying(30) | TEXT |  |  |
| Data | bytea | BLOB |  |  |
| ExpenseId | uuid | TEXT |  | FK → Expenses (Restrict) |
| FileName | character varying(150) | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_ExpenseAttachments_ExpenseId` (ExpenseId)

Checks:

- `CK_ExpenseAttachments_Size`: `length("Data") BETWEEN 1 AND 2097152`

Triggers: `TR_ExpenseAttachments_NoDelete`, `TR_ExpenseAttachments_NoUpdate`

### ExpenseBudgets

Entity `ExpenseBudget`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Amount | numeric(18,2) | INTEGER |  | ×100 |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| ExpenseCategoryId | uuid | TEXT |  | FK → ExpenseCategories (Restrict) |
| Month | date | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_ExpenseBudgets_BranchId_ExpenseCategoryId_Month` (BranchId, ExpenseCategoryId, Month) **unique**
- `IX_ExpenseBudgets_ExpenseCategoryId` (ExpenseCategoryId)

Checks:

- `CK_ExpenseBudgets_Amount_NotNegative`: `"Amount" >= 0`

### ExpenseCategories

Entity `ExpenseCategory` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| AccountId | uuid | TEXT | yes | FK → Accounts (Restrict) |
| IsActive | boolean | INTEGER |  |  |
| Name | character varying(100) | TEXT |  |  |
| NormalizedName | character varying(100) | TEXT |  |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| Privacy | character varying(30) | TEXT |  |  |
| SortOrder | integer | INTEGER |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_ExpenseCategories_AccountId` (AccountId)
- `IX_ExpenseCategories_DeletedAtUtc` (DeletedAtUtc)
- `IX_ExpenseCategories_OrganizationId_NormalizedName` (OrganizationId, NormalizedName) **unique**

Checks:

- `CK_ExpenseCategories_Privacy`: `"Privacy" IN ('Normal', 'Salary', 'Confidential')`

### ExpensePayments

Entity `ExpensePayment` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| AccountId | uuid | TEXT |  | FK → Accounts (Restrict) |
| Amount | numeric(18,2) | INTEGER |  | ×100 |
| ApprovalId | uuid | TEXT | yes | FK → ManagerApprovals (Restrict) |
| CashMovementId | uuid | TEXT | yes | FK → CashMovements (Restrict) |
| CashSource | character varying(30) | TEXT | yes |  |
| ExpenseId | uuid | TEXT |  | FK → Expenses (Restrict) |
| IdempotencyKey | uuid | TEXT |  |  |
| PaidOn | date | TEXT |  |  |
| PaymentMethodId | uuid | TEXT |  | FK → PaymentMethods (Restrict) |
| RecordedAtUtc | timestamp with time zone | TEXT |  |  |
| Reference | character varying(100) | TEXT | yes |  |
| UserId | uuid | TEXT |  | FK → Users (Restrict) |

Indexes:

- `IX_ExpensePayments_AccountId` (AccountId)
- `IX_ExpensePayments_ApprovalId` (ApprovalId)
- `IX_ExpensePayments_CashMovementId` (CashMovementId) **unique** where `"CashMovementId" IS NOT NULL`
- `IX_ExpensePayments_ExpenseId` (ExpenseId) **unique**
- `IX_ExpensePayments_IdempotencyKey` (IdempotencyKey) **unique**
- `IX_ExpensePayments_PaidOn` (PaidOn)
- `IX_ExpensePayments_PaymentMethodId` (PaymentMethodId)
- `IX_ExpensePayments_UserId` (UserId)

Checks:

- `CK_ExpensePayments_Amount`: `"Amount" > 0`
- `CK_ExpensePayments_Amount_NotNegative`: `"Amount" >= 0`
- `CK_ExpensePayments_CashSource`: `"CashSource" IN ('Drawer', 'PettyCash', 'OwnersPocket')`

Triggers: `TR_ExpensePayments_NoDelete`, `TR_ExpensePayments_NoUpdate`

### Expenses

Entity `Expense`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Amount | numeric(18,2) | INTEGER |  | ×100 |
| ApprovalId | uuid | TEXT | yes | FK → ManagerApprovals (Restrict) |
| ApprovedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| CashSource | character varying(30) | TEXT | yes |  |
| Description | character varying(200) | TEXT |  |  |
| DueDate | date | TEXT | yes |  |
| EnteredByUserId | uuid | TEXT |  | FK → Users (Restrict) |
| ExpenseCategoryId | uuid | TEXT |  | FK → ExpenseCategories (Restrict) |
| ExpenseDate | date | TEXT |  |  |
| IdempotencyKey | uuid | TEXT |  |  |
| Notes | character varying(500) | TEXT | yes |  |
| Number | character varying(30) | TEXT | yes |  |
| PaidAtEntry | boolean | INTEGER |  |  |
| Payee | character varying(150) | TEXT | yes |  |
| PaymentMethodId | uuid | TEXT | yes | FK → PaymentMethods (Restrict) |
| PostedAtUtc | timestamp with time zone | TEXT | yes |  |
| PostedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| RecurringDueDate | date | TEXT | yes |  |
| RecurringExpenseId | uuid | TEXT | yes | FK → RecurringExpenses (Restrict) |
| Reference | character varying(100) | TEXT | yes |  |
| ReversesExpenseId | uuid | TEXT | yes | FK → Expenses (Restrict) |
| Status | character varying(30) | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Expenses_ApprovalId` (ApprovalId)
- `IX_Expenses_ApprovedByUserId` (ApprovedByUserId)
- `IX_Expenses_BranchId_ExpenseDate` (BranchId, ExpenseDate)
- `IX_Expenses_BranchId_Number` (BranchId, Number) **unique**
- `IX_Expenses_BranchId_Status` (BranchId, Status)
- `IX_Expenses_EnteredByUserId` (EnteredByUserId)
- `IX_Expenses_ExpenseCategoryId_ExpenseDate` (ExpenseCategoryId, ExpenseDate)
- `IX_Expenses_IdempotencyKey` (IdempotencyKey) **unique**
- `IX_Expenses_Number` (Number)
- `IX_Expenses_PaymentMethodId` (PaymentMethodId)
- `IX_Expenses_PostedByUserId` (PostedByUserId)
- `IX_Expenses_RecurringExpenseId_RecurringDueDate` (RecurringExpenseId, RecurringDueDate) **unique** where `"RecurringExpenseId" IS NOT NULL`
- `IX_Expenses_ReversesExpenseId` (ReversesExpenseId) **unique** where `"ReversesExpenseId" IS NOT NULL`

Checks:

- `CK_Expenses_Amount`: `"Amount" > 0`
- `CK_Expenses_Amount_NotNegative`: `"Amount" >= 0`
- `CK_Expenses_CashSource`: `"CashSource" IN ('Drawer', 'PettyCash', 'OwnersPocket')`
- `CK_Expenses_PaymentMethod`: `"PaidAtEntry" = ("PaymentMethodId" IS NOT NULL)`
- `CK_Expenses_PostedHasNumber`: `"Status" = 'Draft' OR ("Number" IS NOT NULL AND "PostedAtUtc" IS NOT NULL) OR "Status" = 'Cancelled'`
- `CK_Expenses_Recurring`: `("RecurringExpenseId" IS NULL) = ("RecurringDueDate" IS NULL)`
- `CK_Expenses_Status`: `"Status" IN ('Draft', 'Posted', 'Cancelled')`

Triggers: `TR_Expenses_Locked_NoDelete`, `TR_Expenses_Locked_NoUpdate`

### FiscalYears

Entity `FiscalYear`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| ClosedAtUtc | timestamp with time zone | TEXT | yes |  |
| EndDate | date | TEXT |  |  |
| IsClosed | boolean | INTEGER |  |  |
| Name | character varying(20) | TEXT |  |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| StartDate | date | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_FiscalYears_OrganizationId_Name` (OrganizationId, Name) **unique**
- `IX_FiscalYears_OrganizationId_StartDate` (OrganizationId, StartDate) **unique**

Checks:

- `CK_FiscalYears_Dates`: `"EndDate" > "StartDate"`

### JournalEntries

Entity `JournalEntry`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| AccountingPeriodId | uuid | TEXT | yes | FK → AccountingPeriods (Restrict) |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| Description | character varying(300) | TEXT |  |  |
| EntryDate | date | TEXT |  |  |
| Notes | character varying(500) | TEXT | yes |  |
| Number | character varying(30) | TEXT | yes |  |
| PostedAtUtc | timestamp with time zone | TEXT | yes |  |
| PostedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |
| ReversesEntryId | uuid | TEXT | yes | FK → JournalEntries (Restrict) |
| SourceDocumentId | uuid | TEXT | yes |  |
| SourceDocumentType | character varying(30) | TEXT | yes |  |
| Status | character varying(30) | TEXT |  |  |
| TotalCredit | numeric(18,2) | INTEGER |  | ×100 |
| TotalDebit | numeric(18,2) | INTEGER |  | ×100 |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_JournalEntries_AccountingPeriodId` (AccountingPeriodId)
- `IX_JournalEntries_BranchId_Number` (BranchId, Number) **unique**
- `IX_JournalEntries_BranchId_Status` (BranchId, Status)
- `IX_JournalEntries_EntryDate` (EntryDate)
- `IX_JournalEntries_Number` (Number)
- `IX_JournalEntries_OncePerDocument` (SourceDocumentType, SourceDocumentId, BranchId) **unique** where `"SourceDocumentType" <> 'StockTransfer' AND "ReversesEntryId" IS NULL`
- `IX_JournalEntries_PostedByUserId` (PostedByUserId)
- `IX_JournalEntries_ReversesEntryId` (ReversesEntryId) **unique** where `"ReversesEntryId" IS NOT NULL`
- `IX_JournalEntries_SourceDocumentType_SourceDocumentId` (SourceDocumentType, SourceDocumentId)

Checks:

- `CK_JournalEntries_PostedHasNumber`: `"Status" = 'Draft' OR ("Number" IS NOT NULL AND "PostedAtUtc" IS NOT NULL) OR "Status" = 'Cancelled'`
- `CK_JournalEntries_SourceDocumentType`: `"SourceDocumentType" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'GiftCard', 'CustomerAccount', 'Loyalty', 'Expense', 'JournalEntry', 'JournalVoucher', 'PaymentVoucher', 'ReceiptVoucher', 'ContraVoucher', 'YearClosing', 'CashierShift', 'OpeningBalance')`
- `CK_JournalEntries_Status`: `"Status" IN ('Draft', 'Posted', 'Cancelled')`
- `CK_JournalEntries_TotalCredit_NotNegative`: `"TotalCredit" >= 0`
- `CK_JournalEntries_TotalDebit_NotNegative`: `"TotalDebit" >= 0`

Triggers: `TR_JournalEntries_Locked_NoDelete`, `TR_JournalEntries_Locked_NoUpdate`, `TR_JournalEntries_MustBalance`, `TR_JournalEntries_PeriodMustBeOpen`

### JournalEntryLines

Entity `JournalEntryLine`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| AccountId | uuid | TEXT |  | FK → Accounts (Restrict) |
| Credit | numeric(18,2) | INTEGER |  | ×100 |
| Debit | numeric(18,2) | INTEGER |  | ×100 |
| JournalEntryId | uuid | TEXT |  | FK → JournalEntries (Cascade) |
| LineNumber | integer | INTEGER |  |  |
| Memo | character varying(200) | TEXT | yes |  |

Indexes:

- `IX_JournalEntryLines_Balances` (AccountId, JournalEntryId, Debit, Credit)
- `IX_JournalEntryLines_JournalEntryId_LineNumber` (JournalEntryId, LineNumber) **unique**

Checks:

- `CK_JournalEntryLines_Credit_NotNegative`: `"Credit" >= 0`
- `CK_JournalEntryLines_Debit_NotNegative`: `"Debit" >= 0`
- `CK_JournalEntryLines_LineNumber`: `"LineNumber" >= 1`
- `CK_JournalEntryLines_OneSide`: `("Debit" > 0 AND "Credit" = 0) OR ("Credit" > 0 AND "Debit" = 0)`

Triggers: `TR_JournalEntryLines_ParentLocked_NoDelete`, `TR_JournalEntryLines_ParentLocked_NoInsert`, `TR_JournalEntryLines_ParentLocked_NoUpdate`

### OpeningBalances

Entity `OpeningBalance` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Amount | numeric(18,2) | INTEGER |  | ×100 |
| AsOfDate | date | TEXT |  |  |
| BankAccountId | uuid | TEXT | yes | FK → BankAccounts (Restrict) |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| Kind | character varying(10) | TEXT |  |  |
| RecordedAtUtc | timestamp with time zone | TEXT |  |  |
| RecordedByUserId | uuid | TEXT | yes | FK → Users (Restrict) |

Indexes:

- `IX_OpeningBalances_BankAccountId` (BankAccountId) **unique** where `"BankAccountId" IS NOT NULL`
- `IX_OpeningBalances_RecordedByUserId` (RecordedByUserId)
- `IX_OpeningBalances_SingleCash` (BranchId) **unique** where `"Kind" = 'Cash'`

Checks:

- `CK_OpeningBalances_Amount_NotNegative`: `"Amount" >= 0`
- `CK_OpeningBalances_BankAccount`: `("Kind" = 'Bank' AND "BankAccountId" IS NOT NULL) OR ("Kind" = 'Cash' AND "BankAccountId" IS NULL)`
- `CK_OpeningBalances_Kind`: `"Kind" IN ('Cash', 'Bank')`

Triggers: `TR_OpeningBalances_NoDelete`, `TR_OpeningBalances_NoUpdate`

### OwnerTransactions

Entity `OwnerTransaction` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| AccountId | uuid | TEXT |  | FK → Accounts (Restrict) |
| Amount | numeric(18,2) | INTEGER |  | ×100 |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| CashSource | character varying(30) | TEXT | yes |  |
| Date | date | TEXT |  |  |
| Description | character varying(200) | TEXT |  |  |
| IdempotencyKey | uuid | TEXT |  |  |
| JournalNumber | character varying(30) | TEXT |  |  |
| Kind | character varying(30) | TEXT |  |  |
| PaymentMethodId | uuid | TEXT |  | FK → PaymentMethods (Restrict) |
| RecordedAtUtc | timestamp with time zone | TEXT |  |  |
| Reference | character varying(100) | TEXT | yes |  |
| ReversesId | uuid | TEXT | yes | FK → OwnerTransactions (Restrict) |
| UserId | uuid | TEXT |  | FK → Users (Restrict) |

Indexes:

- `IX_OwnerTransactions_AccountId` (AccountId)
- `IX_OwnerTransactions_BranchId_Date` (BranchId, Date)
- `IX_OwnerTransactions_IdempotencyKey` (IdempotencyKey) **unique**
- `IX_OwnerTransactions_PaymentMethodId` (PaymentMethodId)
- `IX_OwnerTransactions_ReversesId` (ReversesId) **unique** where `"ReversesId" IS NOT NULL`
- `IX_OwnerTransactions_UserId` (UserId)

Checks:

- `CK_OwnerTransactions_Amount`: `"Amount" > 0`
- `CK_OwnerTransactions_Amount_NotNegative`: `"Amount" >= 0`
- `CK_OwnerTransactions_CashSource`: `"CashSource" IN ('Drawer', 'PettyCash', 'OwnersPocket')`
- `CK_OwnerTransactions_Kind`: `"Kind" IN ('Drawing', 'Contribution')`

Triggers: `TR_OwnerTransactions_NoDelete`, `TR_OwnerTransactions_NoUpdate`

### PaymentMethods

Entity `PaymentMethod` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| AccountId | uuid | TEXT | yes | FK → Accounts (Restrict) |
| BankAccountId | uuid | TEXT | yes | FK → BankAccounts (Restrict) |
| IsActive | boolean | INTEGER |  |  |
| Kind | character varying(30) | TEXT |  |  |
| Name | character varying(100) | TEXT |  |  |
| NormalizedName | character varying(100) | TEXT |  |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| RequiresReference | boolean | INTEGER |  |  |
| SortOrder | integer | INTEGER |  |  |
| UsedFor | character varying(30) | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_PaymentMethods_AccountId` (AccountId)
- `IX_PaymentMethods_BankAccountId` (BankAccountId)
- `IX_PaymentMethods_DeletedAtUtc` (DeletedAtUtc)
- `IX_PaymentMethods_OrganizationId_NormalizedName` (OrganizationId, NormalizedName) **unique**

Checks:

- `CK_PaymentMethods_Kind`: `"Kind" IN ('Cash', 'Card', 'BankTransfer', 'MobileWallet', 'GiftCard', 'StoreCredit', 'CustomerAccount', 'ExchangeCredit', 'LoyaltyPoints')`
- `CK_PaymentMethods_UsedFor`: `"UsedFor" IN ('None', 'Sales', 'Purchases', 'Both')`

### RecurringExpenses

Entity `RecurringExpense`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Amount | numeric(18,2) | INTEGER |  | ×100 |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| Description | character varying(200) | TEXT |  |  |
| EndDate | date | TEXT | yes |  |
| ExpenseCategoryId | uuid | TEXT |  | FK → ExpenseCategories (Restrict) |
| Frequency | character varying(30) | TEXT |  |  |
| Handled | integer | INTEGER |  |  |
| IsActive | boolean | INTEGER |  |  |
| NextDueDate | date | TEXT |  |  |
| Payee | character varying(150) | TEXT | yes |  |
| StartDate | date | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_RecurringExpenses_BranchId_IsActive_NextDueDate` (BranchId, IsActive, NextDueDate)
- `IX_RecurringExpenses_ExpenseCategoryId` (ExpenseCategoryId)

Checks:

- `CK_RecurringExpenses_Amount`: `"Amount" > 0`
- `CK_RecurringExpenses_Amount_NotNegative`: `"Amount" >= 0`
- `CK_RecurringExpenses_Dates`: `"EndDate" IS NULL OR "EndDate" >= "StartDate"`
- `CK_RecurringExpenses_Frequency`: `"Frequency" IN ('Weekly', 'Monthly', 'Quarterly', 'Yearly')`
- `CK_RecurringExpenses_Handled`: `"Handled" >= 0`

## Tax and FBR

### FbrSubmissionAttempts

Entity `FbrSubmissionAttempt` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| AttemptedAtUtc | timestamp with time zone | TEXT |  |  |
| FbrSubmissionId | uuid | TEXT |  | FK → FbrSubmissions (Restrict) |
| Message | character varying(500) | TEXT |  |  |
| Number | integer | INTEGER |  |  |
| Outcome | character varying(30) | TEXT |  |  |

Indexes:

- `IX_FbrSubmissionAttempts_AttemptedAtUtc` (AttemptedAtUtc)
- `IX_FbrSubmissionAttempts_FbrSubmissionId_Number` (FbrSubmissionId, Number) **unique**

Checks:

- `CK_FbrSubmissionAttempts_Number`: `"Number" >= 1`
- `CK_FbrSubmissionAttempts_Outcome`: `"Outcome" IN ('Accepted', 'WillRetry', 'Rejected')`

Triggers: `TR_FbrSubmissionAttempts_NoDelete`, `TR_FbrSubmissionAttempts_NoUpdate`

### FbrSubmissions

Entity `FbrSubmission`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| AcceptedAtUtc | timestamp with time zone | TEXT | yes |  |
| Amount | numeric(18,2) | INTEGER |  | ×100 |
| Attempts | integer | INTEGER |  |  |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| DocumentId | uuid | TEXT |  |  |
| DocumentNumber | character varying(40) | TEXT |  |  |
| FbrInvoiceNumber | character varying(100) | TEXT | yes |  |
| Kind | character varying(30) | TEXT |  |  |
| LastAttemptAtUtc | timestamp with time zone | TEXT | yes |  |
| LastMessage | character varying(500) | TEXT | yes |  |
| NextAttemptAtUtc | timestamp with time zone | TEXT | yes |  |
| QueuedAtUtc | timestamp with time zone | TEXT |  |  |
| Status | character varying(30) | TEXT |  |  |
| Tax | numeric(18,2) | INTEGER |  | ×100 |

Indexes:

- `IX_FbrSubmissions_BranchId` (BranchId)
- `IX_FbrSubmissions_FbrInvoiceNumber` (FbrInvoiceNumber) **unique**
- `IX_FbrSubmissions_Kind_DocumentId` (Kind, DocumentId) **unique**
- `IX_FbrSubmissions_QueuedAtUtc` (QueuedAtUtc)
- `IX_FbrSubmissions_Status_NextAttemptAtUtc` (Status, NextAttemptAtUtc)

Checks:

- `CK_FbrSubmissions_Accepted`: `("Status" = 'Accepted') = ("FbrInvoiceNumber" IS NOT NULL)`
- `CK_FbrSubmissions_Amount_NotNegative`: `"Amount" >= 0`
- `CK_FbrSubmissions_Attempts`: `"Attempts" >= 0`
- `CK_FbrSubmissions_Kind`: `"Kind" IN ('Sale', 'Return')`
- `CK_FbrSubmissions_Status`: `"Status" IN ('Waiting', 'Accepted', 'Rejected')`
- `CK_FbrSubmissions_Tax_NotNegative`: `"Tax" >= 0`

## Employees

### Attendances

Entity `Attendance`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| CheckInUtc | timestamp with time zone | TEXT | yes |  |
| CheckOutUtc | timestamp with time zone | TEXT | yes |  |
| EmployeeId | uuid | TEXT |  | FK → Employees (Restrict) |
| Notes | character varying(200) | TEXT | yes |  |
| Status | character varying(30) | TEXT |  |  |
| WorkDate | date | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Attendances_EmployeeId_WorkDate` (EmployeeId, WorkDate) **unique**
- `IX_Attendances_WorkDate` (WorkDate)

Checks:

- `CK_Attendances_CheckOut`: `"CheckOutUtc" IS NULL OR "CheckInUtc" IS NULL OR "CheckOutUtc" >= "CheckInUtc"`
- `CK_Attendances_Status`: `"Status" IN ('Present', 'Absent', 'Leave', 'HalfDay', 'Holiday')`

### CommissionRuleCategories

Entity `CommissionRuleCategory`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Basis | character varying(30) | TEXT |  |  |
| CategoryId | uuid | TEXT |  | FK → Categories (Restrict) |
| CommissionRuleId | uuid | TEXT |  | FK → CommissionRules (Cascade) |
| Rate | numeric(18,4) | INTEGER |  | ×10000 |

Indexes:

- `IX_CommissionRuleCategories_CategoryId` (CategoryId)
- `IX_CommissionRuleCategories_CommissionRuleId_CategoryId` (CommissionRuleId, CategoryId) **unique**

Checks:

- `CK_CommissionRuleCategories_Basis`: `"Basis" IN ('PercentOfSales', 'FixedPerPiece')`
- `CK_CommissionRuleCategories_Rate_NotNegative`: `"Rate" >= 0`

### CommissionRules

Entity `CommissionRule` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Basis | character varying(30) | TEXT |  |  |
| IsActive | boolean | INTEGER |  |  |
| Name | character varying(100) | TEXT |  |  |
| NormalizedName | character varying(100) | TEXT |  |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| Rate | numeric(18,4) | INTEGER |  | ×10000 |
| TargetBonus | numeric(18,2) | INTEGER |  | ×100 |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_CommissionRules_DeletedAtUtc` (DeletedAtUtc)
- `IX_CommissionRules_OrganizationId_NormalizedName` (OrganizationId, NormalizedName) **unique**

Checks:

- `CK_CommissionRules_Basis`: `"Basis" IN ('PercentOfSales', 'FixedPerPiece')`
- `CK_CommissionRules_Rate_NotNegative`: `"Rate" >= 0`
- `CK_CommissionRules_TargetBonus_NotNegative`: `"TargetBonus" >= 0`

### CommissionTransactions

Entity `CommissionTransaction` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| BaseAmount | numeric(18,2) | INTEGER |  | ×100; may be negative |
| BusinessDate | date | TEXT |  |  |
| CommissionAmount | numeric(18,2) | INTEGER |  | ×100; may be negative |
| CommissionRuleId | uuid | TEXT | yes | FK → CommissionRules (Restrict) |
| EmployeeId | uuid | TEXT |  | FK → Employees (Restrict) |
| EmployeePayId | uuid | TEXT | yes | FK → EmployeePays (Restrict) |
| Kind | character varying(30) | TEXT |  |  |
| Note | character varying(200) | TEXT | yes |  |
| OccurredAtUtc | timestamp with time zone | TEXT |  |  |
| Pieces | integer | INTEGER |  |  |
| SaleId | uuid | TEXT | yes | FK → Sales (Restrict) |
| SaleLineId | uuid | TEXT | yes | FK → SaleLines (Restrict) |
| SaleReturnId | uuid | TEXT | yes | FK → SaleReturns (Restrict) |
| SaleReturnLineId | uuid | TEXT | yes | FK → SaleReturnLines (Restrict) |
| UserId | uuid | TEXT |  | FK → Users (Restrict) |

Indexes:

- `IX_CommissionTransactions_CommissionRuleId` (CommissionRuleId)
- `IX_CommissionTransactions_EmployeeId_BusinessDate` (EmployeeId, BusinessDate)
- `IX_CommissionTransactions_EmployeePayId` (EmployeePayId)
- `IX_CommissionTransactions_SaleId` (SaleId)
- `IX_CommissionTransactions_SaleLine_Earned` (SaleLineId) **unique** where `"SaleLineId" IS NOT NULL AND "SaleReturnLineId" IS NULL`
- `IX_CommissionTransactions_SaleReturnId` (SaleReturnId)
- `IX_CommissionTransactions_SaleReturnLineId` (SaleReturnLineId) **unique** where `"SaleReturnLineId" IS NOT NULL`
- `IX_CommissionTransactions_UserId` (UserId)

Checks:

- `CK_CommissionTransactions_Kind`: `"Kind" IN ('Sale', 'Return', 'TargetBonus', 'BonusReversed', 'Correction')`

Triggers: `TR_CommissionTransactions_NoDelete`, `TR_CommissionTransactions_NoUpdate`

### EmployeeLeaves

Entity `EmployeeLeave`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| EmployeeId | uuid | TEXT |  | FK → Employees (Restrict) |
| FirstDay | date | TEXT |  |  |
| IsCancelled | boolean | INTEGER |  |  |
| Kind | character varying(30) | TEXT |  |  |
| LastDay | date | TEXT |  |  |
| Reason | character varying(200) | TEXT | yes |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_EmployeeLeaves_EmployeeId_FirstDay` (EmployeeId, FirstDay)

Checks:

- `CK_EmployeeLeaves_Days`: `"LastDay" >= "FirstDay"`
- `CK_EmployeeLeaves_Kind`: `"Kind" IN ('Casual', 'Sick', 'Annual', 'Unpaid')`

### EmployeePays

Entity `EmployeePay` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Additions | numeric(18,2) | INTEGER |  | ×100 |
| Amount | numeric(18,2) | INTEGER |  | ×100 |
| Attempt | integer | INTEGER |  |  |
| BasicSalary | numeric(18,2) | INTEGER |  | ×100 |
| Deductions | numeric(18,2) | INTEGER |  | ×100 |
| EmployeeId | uuid | TEXT |  | FK → Employees (Restrict) |
| ExpenseId | uuid | TEXT |  | FK → Expenses (Restrict) |
| Kind | character varying(30) | TEXT |  |  |
| Month | date | TEXT |  |  |
| Note | character varying(200) | TEXT | yes |  |
| RecordedAtUtc | timestamp with time zone | TEXT |  |  |
| ReversesPayId | uuid | TEXT | yes | FK → EmployeePays (Restrict) |
| UserId | uuid | TEXT |  | FK → Users (Restrict) |

Indexes:

- `IX_EmployeePays_EmployeeId_Kind_Month_Attempt` (EmployeeId, Kind, Month, Attempt) **unique** where `"ReversesPayId" IS NULL`
- `IX_EmployeePays_ExpenseId` (ExpenseId) **unique**
- `IX_EmployeePays_Month` (Month)
- `IX_EmployeePays_ReversesPayId` (ReversesPayId) **unique** where `"ReversesPayId" IS NOT NULL`
- `IX_EmployeePays_UserId` (UserId)

Checks:

- `CK_EmployeePays_Additions_NotNegative`: `"Additions" >= 0`
- `CK_EmployeePays_Amount_NotNegative`: `"Amount" >= 0`
- `CK_EmployeePays_BasicSalary_NotNegative`: `"BasicSalary" >= 0`
- `CK_EmployeePays_Deductions_NotNegative`: `"Deductions" >= 0`
- `CK_EmployeePays_Kind`: `"Kind" IN ('Salary', 'Commission')`

Triggers: `TR_EmployeePays_NoDelete`, `TR_EmployeePays_NoUpdate`

### Employees

Entity `Employee` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| Cnic | character varying(15) | TEXT | yes |  |
| Code | character varying(20) | TEXT |  |  |
| CommissionRuleId | uuid | TEXT | yes | FK → CommissionRules (Restrict) |
| Designation | character varying(100) | TEXT | yes |  |
| FullName | character varying(150) | TEXT |  |  |
| IsActive | boolean | INTEGER |  |  |
| JoinedOn | date | TEXT |  |  |
| LeftOn | date | TEXT | yes |  |
| MonthlySalary | numeric(18,2) | INTEGER |  | ×100 |
| NormalizedCode | character varying(20) | TEXT |  |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| Phone | character varying(30) | TEXT | yes |  |
| Status | character varying(30) | TEXT |  |  |
| UserId | uuid | TEXT | yes | FK → Users (Restrict) |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Employees_BranchId` (BranchId)
- `IX_Employees_Cnic` (Cnic)
- `IX_Employees_CommissionRuleId` (CommissionRuleId)
- `IX_Employees_DeletedAtUtc` (DeletedAtUtc)
- `IX_Employees_OrganizationId_NormalizedCode` (OrganizationId, NormalizedCode) **unique**
- `IX_Employees_UserId` (UserId) **unique** where `"UserId" IS NOT NULL`

Checks:

- `CK_Employees_LeftOn`: `"LeftOn" IS NULL OR "LeftOn" >= "JoinedOn"`
- `CK_Employees_MonthlySalary_NotNegative`: `"MonthlySalary" >= 0`
- `CK_Employees_Status`: `"Status" IN ('Permanent', 'Probation', 'Contract', 'PartTime')`

### SalesTargets

Entity `SalesTarget`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| BranchId | uuid | TEXT |  | FK → Branches (Restrict) |
| EmployeeId | uuid | TEXT | yes | FK → Employees (Restrict) |
| PeriodEnd | date | TEXT |  |  |
| PeriodStart | date | TEXT |  |  |
| TargetAmount | numeric(18,2) | INTEGER |  | ×100 |
| TargetQuantity | integer | INTEGER | yes |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_SalesTargets_BranchId_PeriodStart` (BranchId, PeriodStart)
- `IX_SalesTargets_EmployeeId_PeriodStart` (EmployeeId, PeriodStart) **unique** where `"EmployeeId" IS NOT NULL`

Checks:

- `CK_SalesTargets_Dates`: `"PeriodEnd" >= "PeriodStart"`
- `CK_SalesTargets_Quantity`: `"TargetQuantity" IS NULL OR "TargetQuantity" >= 0`
- `CK_SalesTargets_TargetAmount_NotNegative`: `"TargetAmount" >= 0`

## System

### BackupHistories

Entity `BackupHistory` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| CompletedAtUtc | timestamp with time zone | TEXT |  |  |
| Destination | character varying(120) | TEXT | yes |  |
| Encrypted | boolean | INTEGER |  |  |
| ErrorMessage | character varying(500) | TEXT | yes |  |
| FilePath | character varying(400) | TEXT |  |  |
| Kind | character varying(30) | TEXT |  |  |
| Sha256 | character varying(64) | TEXT | yes |  |
| SizeBytes | bigint | INTEGER |  |  |
| StartedAtUtc | timestamp with time zone | TEXT |  |  |
| Succeeded | boolean | INTEGER |  |  |
| UserId | uuid | TEXT | yes | FK → Users (Restrict) |

Indexes:

- `IX_BackupHistories_StartedAtUtc` (StartedAtUtc)
- `IX_BackupHistories_UserId` (UserId)

Checks:

- `CK_BackupHistories_Kind`: `"Kind" IN ('Manual', 'Automatic', 'BeforeRestore', 'BeforeUpgrade', 'OnClose', 'ScheduledTask')`
- `CK_BackupHistories_SizeBytes`: `"SizeBytes" >= 0`

Triggers: `TR_BackupHistories_NoDelete`, `TR_BackupHistories_NoUpdate`

### IntegrationQueue

Entity `IntegrationQueueItem`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Attempts | integer | INTEGER |  |  |
| DeduplicationKey | character varying(150) | TEXT |  |  |
| LastError | character varying(1000) | TEXT | yes |  |
| MessageType | character varying(100) | TEXT |  |  |
| NextAttemptAtUtc | timestamp with time zone | TEXT |  |  |
| Payload | text | TEXT |  |  |
| ProcessedAtUtc | timestamp with time zone | TEXT | yes |  |
| Status | character varying(30) | TEXT |  |  |
| Target | character varying(50) | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_IntegrationQueue_Status_NextAttemptAtUtc` (Status, NextAttemptAtUtc)
- `IX_IntegrationQueue_Target_DeduplicationKey` (Target, DeduplicationKey) **unique**

Checks:

- `CK_IntegrationQueue_Attempts`: `"Attempts" >= 0`
- `CK_IntegrationQueue_Status`: `"Status" IN ('Pending', 'Processing', 'Succeeded', 'Failed', 'Abandoned')`

### Licenses

Entity `License`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Document | character varying(16000) | TEXT |  |  |
| ExpiresOn | date | TEXT | yes |  |
| GraceDays | integer | INTEGER |  |  |
| IsActive | boolean | INTEGER |  |  |
| IssuedOn | date | TEXT |  |  |
| LastVerifiedAtUtc | timestamp with time zone | TEXT | yes |  |
| LicenseKey | character varying(200) | TEXT |  |  |
| LicensedTo | character varying(150) | TEXT |  |  |
| MaxBranches | integer | INTEGER |  |  |
| MaxTerminals | integer | INTEGER |  |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| Scope | character varying(30) | TEXT |  |  |
| Type | character varying(30) | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_Licenses_IsActive` (IsActive)
- `IX_Licenses_LicenseKey` (LicenseKey) **unique**
- `IX_Licenses_OrganizationId` (OrganizationId)

Checks:

- `CK_Licenses_GraceDays`: `"GraceDays" BETWEEN 0 AND 90`
- `CK_Licenses_Limits`: `"MaxBranches" >= 1 AND "MaxTerminals" >= 1`
- `CK_Licenses_Scope`: `"Scope" IN ('SinglePc', 'MultipleTerminals', 'MultiBranch')`
- `CK_Licenses_Type`: `"Type" IN ('Trial', 'Annual', 'Perpetual')`

### Notifications

Entity `Notification`

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| BranchId | uuid | TEXT | yes | FK → Branches (Restrict) |
| Message | character varying(1000) | TEXT |  |  |
| Permission | character varying(64) | TEXT | yes | FK → Permissions (Restrict) |
| ReadAtUtc | timestamp with time zone | TEXT | yes |  |
| Severity | character varying(30) | TEXT |  |  |
| Title | character varying(150) | TEXT |  |  |
| Type | character varying(50) | TEXT |  |  |
| UserId | uuid | TEXT | yes | FK → Users (Cascade) |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |

Indexes:

- `IX_Notifications_BranchId` (BranchId)
- `IX_Notifications_CreatedAtUtc` (CreatedAtUtc)
- `IX_Notifications_Permission` (Permission)
- `IX_Notifications_UserId_ReadAtUtc` (UserId, ReadAtUtc)

Checks:

- `CK_Notifications_Severity`: `"Severity" IN ('Info', 'Warning', 'Critical')`

### PrintHistories

Entity `PrintHistory` · append-only

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| Copies | integer | INTEGER |  |  |
| DocumentId | uuid | TEXT | yes |  |
| DocumentNumber | character varying(30) | TEXT | yes |  |
| DocumentType | character varying(30) | TEXT | yes |  |
| IsReprint | boolean | INTEGER |  |  |
| PrintTemplateId | uuid | TEXT | yes | FK → PrintTemplates (Restrict) |
| PrintedAtUtc | timestamp with time zone | TEXT |  |  |
| PrinterName | character varying(150) | TEXT |  |  |
| Type | character varying(30) | TEXT |  |  |
| UserId | uuid | TEXT | yes | FK → Users (Restrict) |

Indexes:

- `IX_PrintHistories_DocumentType_DocumentId` (DocumentType, DocumentId)
- `IX_PrintHistories_PrintTemplateId` (PrintTemplateId)
- `IX_PrintHistories_PrintedAtUtc` (PrintedAtUtc)
- `IX_PrintHistories_UserId` (UserId)

Checks:

- `CK_PrintHistories_Copies`: `"Copies" >= 1`
- `CK_PrintHistories_DocumentType`: `"DocumentType" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'GiftCard', 'CustomerAccount', 'Loyalty', 'Expense', 'JournalEntry', 'JournalVoucher', 'PaymentVoucher', 'ReceiptVoucher', 'ContraVoucher', 'YearClosing', 'CashierShift', 'OpeningBalance')`
- `CK_PrintHistories_Type`: `"Type" IN ('Receipt', 'ProductLabel', 'ShelfLabel', 'Invoice', 'Report')`

Triggers: `TR_PrintHistories_NoDelete`, `TR_PrintHistories_NoUpdate`

### PrintTemplates

Entity `PrintTemplate` · soft-deleted (query filter on `DeletedAtUtc`)

| Column | PostgreSQL | SQLite | Null | Notes |
|---|---|---|---|---|
| Id | uuid | TEXT |  | PK |
| BranchId | uuid | TEXT | yes | FK → Branches (Restrict) |
| Content | text | TEXT |  |  |
| IsDefault | boolean | INTEGER |  |  |
| Name | character varying(100) | TEXT |  |  |
| OrganizationId | uuid | TEXT |  | FK → Organizations (Restrict) |
| PaperWidthMm | integer | INTEGER |  |  |
| Type | character varying(30) | TEXT |  |  |
| CreatedAtUtc | timestamp with time zone | TEXT |  |  |
| CreatedByUserId | uuid | TEXT | yes |  |
| DeletedAtUtc | timestamp with time zone | TEXT | yes |  |
| DeletedByUserId | uuid | TEXT | yes |  |
| UpdatedAtUtc | timestamp with time zone | TEXT | yes |  |
| UpdatedByUserId | uuid | TEXT | yes |  |
| Version | bigint | INTEGER |  | concurrency token |

Indexes:

- `IX_PrintTemplates_BranchId` (BranchId)
- `IX_PrintTemplates_DeletedAtUtc` (DeletedAtUtc)
- `IX_PrintTemplates_OrganizationId_Type` (OrganizationId, Type)

Checks:

- `CK_PrintTemplates_PaperWidthMm`: `"PaperWidthMm" BETWEEN 20 AND 300`
- `CK_PrintTemplates_Type`: `"Type" IN ('Receipt', 'ProductLabel', 'ShelfLabel', 'Invoice', 'Report')`
