using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class CustomersAndLoyalty : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_SupplierLedgerEntries_DocumentType",
                table: "SupplierLedgerEntries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SaleReturns_Refund",
                table: "SaleReturns");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalePayments_Kind",
                table: "SalePayments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PrintHistories_DocumentType",
                table: "PrintHistories");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PaymentMethods_Kind",
                table: "PaymentMethods");

            migrationBuilder.DropIndex(
                name: "IX_LoyaltyTransactions_SaleId",
                table: "LoyaltyTransactions");

            migrationBuilder.DropIndex(
                name: "IX_LoyaltyTransactions_SaleReturnId",
                table: "LoyaltyTransactions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_LoyaltyTransactions_Type",
                table: "LoyaltyTransactions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_JournalEntries_SourceDocumentType",
                table: "JournalEntries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_InventoryTransactions_SourceDocumentType",
                table: "InventoryTransactions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DocumentSequences_DocumentType",
                table: "DocumentSequences");

            migrationBuilder.AddColumn<decimal>(
                name: "MembershipDiscount",
                table: "Sales",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "MembershipName",
                table: "Sales",
                type: "character varying(130)",
                maxLength: 130,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PointsBack",
                table: "SaleReturns",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<decimal>(
                name: "PointsBackValue",
                table: "SaleReturns",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "BalanceAfter",
                table: "LoyaltyTransactions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ExpiresOn",
                table: "LoyaltyTransactions",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Category",
                table: "Customers",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "Regular");

            migrationBuilder.AddColumn<DateTime>(
                name: "LastReminderAtUtc",
                table: "Customers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "MemberSince",
                table: "Customers",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MembershipNumber",
                table: "Customers",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "MessagesAllowedAtUtc",
                table: "Customers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Notes",
                table: "Customers",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PointsBalance",
                table: "Customers",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "PointsEarned",
                table: "Customers",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "PreferredSize",
                table: "Customers",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WhatsAppNumber",
                table: "Customers",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "MembershipLevels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MinimumPoints = table.Column<int>(type: "integer", nullable: false),
                    DiscountPercent = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    PointsMultiplier = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    DeletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    NormalizedName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MembershipLevels", x => x.Id);
                    table.CheckConstraint("CK_MembershipLevels_DiscountPercent_NotNegative", "\"DiscountPercent\" >= 0");
                    table.CheckConstraint("CK_MembershipLevels_PointsMultiplier_NotNegative", "\"PointsMultiplier\" >= 0");
                    table.CheckConstraint("CK_MembershipLevels_Rules", "\"MinimumPoints\" >= 0");
                    table.ForeignKey(
                        name: "FK_MembershipLevels_Organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_SupplierLedgerEntries_DocumentType",
                table: "SupplierLedgerEntries",
                sql: "\"DocumentType\" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'GiftCard', 'CustomerAccount', 'Loyalty', 'Expense', 'JournalEntry', 'JournalVoucher', 'PaymentVoucher', 'ReceiptVoucher', 'ContraVoucher', 'YearClosing', 'CashierShift', 'OpeningBalance')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Sales_MembershipDiscount",
                table: "Sales",
                sql: "\"MembershipDiscount\" <= \"BillDiscount\" AND (\"MembershipDiscount\" > 0) = (\"MembershipName\" IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Sales_MembershipDiscount_NotNegative",
                table: "Sales",
                sql: "\"MembershipDiscount\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SaleReturns_PointsBackValue_NotNegative",
                table: "SaleReturns",
                sql: "\"PointsBackValue\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SaleReturns_Refund",
                table: "SaleReturns",
                sql: "\"RefundPaid\" + \"ExchangeCredit\" + \"PointsBackValue\" = \"RefundTotal\"");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalePayments_Kind",
                table: "SalePayments",
                sql: "\"Kind\" IN ('Cash', 'Card', 'BankTransfer', 'MobileWallet', 'GiftCard', 'StoreCredit', 'CustomerAccount', 'ExchangeCredit', 'LoyaltyPoints')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PrintHistories_DocumentType",
                table: "PrintHistories",
                sql: "\"DocumentType\" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'GiftCard', 'CustomerAccount', 'Loyalty', 'Expense', 'JournalEntry', 'JournalVoucher', 'PaymentVoucher', 'ReceiptVoucher', 'ContraVoucher', 'YearClosing', 'CashierShift', 'OpeningBalance')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PaymentMethods_Kind",
                table: "PaymentMethods",
                sql: "\"Kind\" IN ('Cash', 'Card', 'BankTransfer', 'MobileWallet', 'GiftCard', 'StoreCredit', 'CustomerAccount', 'ExchangeCredit', 'LoyaltyPoints')");

            migrationBuilder.CreateIndex(
                name: "IX_LoyaltyTransactions_SaleId_Type",
                table: "LoyaltyTransactions",
                columns: new[] { "SaleId", "Type" },
                unique: true,
                filter: "\"SaleId\" IS NOT NULL AND \"SaleReturnId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_LoyaltyTransactions_SaleReturnId_Type",
                table: "LoyaltyTransactions",
                columns: new[] { "SaleReturnId", "Type" },
                unique: true,
                filter: "\"SaleReturnId\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_LoyaltyTransactions_Sign",
                table: "LoyaltyTransactions",
                sql: "\"Type\" = 'Adjusted' OR (\"Points\" > 0) = (\"Type\" IN ('Earned', 'GivenBack'))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_LoyaltyTransactions_Type",
                table: "LoyaltyTransactions",
                sql: "\"Type\" IN ('Earned', 'Redeemed', 'Expired', 'Adjusted', 'Reversed', 'GivenBack')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_JournalEntries_SourceDocumentType",
                table: "JournalEntries",
                sql: "\"SourceDocumentType\" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'GiftCard', 'CustomerAccount', 'Loyalty', 'Expense', 'JournalEntry', 'JournalVoucher', 'PaymentVoucher', 'ReceiptVoucher', 'ContraVoucher', 'YearClosing', 'CashierShift', 'OpeningBalance')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_InventoryTransactions_SourceDocumentType",
                table: "InventoryTransactions",
                sql: "\"SourceDocumentType\" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'GiftCard', 'CustomerAccount', 'Loyalty', 'Expense', 'JournalEntry', 'JournalVoucher', 'PaymentVoucher', 'ReceiptVoucher', 'ContraVoucher', 'YearClosing', 'CashierShift', 'OpeningBalance')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DocumentSequences_DocumentType",
                table: "DocumentSequences",
                sql: "\"DocumentType\" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'GiftCard', 'CustomerAccount', 'Loyalty', 'Expense', 'JournalEntry', 'JournalVoucher', 'PaymentVoucher', 'ReceiptVoucher', 'ContraVoucher', 'YearClosing', 'CashierShift', 'OpeningBalance')");

            migrationBuilder.CreateIndex(
                name: "IX_Customers_OrganizationId_MembershipNumber",
                table: "Customers",
                columns: new[] { "OrganizationId", "MembershipNumber" },
                unique: true,
                filter: "\"MembershipNumber\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Customers_Category",
                table: "Customers",
                sql: "\"Category\" IN ('Regular', 'Vip', 'Wholesale', 'Staff')");

            migrationBuilder.CreateIndex(
                name: "IX_MembershipLevels_DeletedAtUtc",
                table: "MembershipLevels",
                column: "DeletedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_MembershipLevels_OrganizationId_NormalizedName",
                table: "MembershipLevels",
                columns: new[] { "OrganizationId", "NormalizedName" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The "Loyalty points" way of paying is seeded by this version; the previous schema does not allow its kind.
            // (Once points paid for a sale it is referenced and the downgrade stops here, as it should.)
            migrationBuilder.Sql("DELETE FROM \"PaymentMethods\" WHERE \"Kind\" = 'LoyaltyPoints';");

            migrationBuilder.DropTable(
                name: "MembershipLevels");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SupplierLedgerEntries_DocumentType",
                table: "SupplierLedgerEntries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Sales_MembershipDiscount",
                table: "Sales");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Sales_MembershipDiscount_NotNegative",
                table: "Sales");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SaleReturns_PointsBackValue_NotNegative",
                table: "SaleReturns");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SaleReturns_Refund",
                table: "SaleReturns");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalePayments_Kind",
                table: "SalePayments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PrintHistories_DocumentType",
                table: "PrintHistories");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PaymentMethods_Kind",
                table: "PaymentMethods");

            migrationBuilder.DropIndex(
                name: "IX_LoyaltyTransactions_SaleId_Type",
                table: "LoyaltyTransactions");

            migrationBuilder.DropIndex(
                name: "IX_LoyaltyTransactions_SaleReturnId_Type",
                table: "LoyaltyTransactions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_LoyaltyTransactions_Sign",
                table: "LoyaltyTransactions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_LoyaltyTransactions_Type",
                table: "LoyaltyTransactions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_JournalEntries_SourceDocumentType",
                table: "JournalEntries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_InventoryTransactions_SourceDocumentType",
                table: "InventoryTransactions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DocumentSequences_DocumentType",
                table: "DocumentSequences");

            migrationBuilder.DropIndex(
                name: "IX_Customers_OrganizationId_MembershipNumber",
                table: "Customers");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Customers_Category",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "MembershipDiscount",
                table: "Sales");

            migrationBuilder.DropColumn(
                name: "MembershipName",
                table: "Sales");

            migrationBuilder.DropColumn(
                name: "PointsBack",
                table: "SaleReturns");

            migrationBuilder.DropColumn(
                name: "PointsBackValue",
                table: "SaleReturns");

            migrationBuilder.DropColumn(
                name: "BalanceAfter",
                table: "LoyaltyTransactions");

            migrationBuilder.DropColumn(
                name: "ExpiresOn",
                table: "LoyaltyTransactions");

            migrationBuilder.DropColumn(
                name: "Category",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "LastReminderAtUtc",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "MemberSince",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "MembershipNumber",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "MessagesAllowedAtUtc",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "Notes",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "PointsBalance",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "PointsEarned",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "PreferredSize",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "WhatsAppNumber",
                table: "Customers");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SupplierLedgerEntries_DocumentType",
                table: "SupplierLedgerEntries",
                sql: "\"DocumentType\" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'GiftCard', 'CustomerAccount', 'Expense', 'JournalEntry', 'JournalVoucher', 'PaymentVoucher', 'ReceiptVoucher', 'ContraVoucher', 'YearClosing', 'CashierShift', 'OpeningBalance')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SaleReturns_Refund",
                table: "SaleReturns",
                sql: "\"RefundPaid\" + \"ExchangeCredit\" = \"RefundTotal\"");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalePayments_Kind",
                table: "SalePayments",
                sql: "\"Kind\" IN ('Cash', 'Card', 'BankTransfer', 'MobileWallet', 'GiftCard', 'StoreCredit', 'CustomerAccount', 'ExchangeCredit')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PrintHistories_DocumentType",
                table: "PrintHistories",
                sql: "\"DocumentType\" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'GiftCard', 'CustomerAccount', 'Expense', 'JournalEntry', 'JournalVoucher', 'PaymentVoucher', 'ReceiptVoucher', 'ContraVoucher', 'YearClosing', 'CashierShift', 'OpeningBalance')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PaymentMethods_Kind",
                table: "PaymentMethods",
                sql: "\"Kind\" IN ('Cash', 'Card', 'BankTransfer', 'MobileWallet', 'GiftCard', 'StoreCredit', 'CustomerAccount', 'ExchangeCredit')");

            migrationBuilder.CreateIndex(
                name: "IX_LoyaltyTransactions_SaleId",
                table: "LoyaltyTransactions",
                column: "SaleId");

            migrationBuilder.CreateIndex(
                name: "IX_LoyaltyTransactions_SaleReturnId",
                table: "LoyaltyTransactions",
                column: "SaleReturnId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_LoyaltyTransactions_Type",
                table: "LoyaltyTransactions",
                sql: "\"Type\" IN ('Earned', 'Redeemed', 'Expired', 'Adjusted', 'Reversed')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_JournalEntries_SourceDocumentType",
                table: "JournalEntries",
                sql: "\"SourceDocumentType\" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'GiftCard', 'CustomerAccount', 'Expense', 'JournalEntry', 'JournalVoucher', 'PaymentVoucher', 'ReceiptVoucher', 'ContraVoucher', 'YearClosing', 'CashierShift', 'OpeningBalance')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_InventoryTransactions_SourceDocumentType",
                table: "InventoryTransactions",
                sql: "\"SourceDocumentType\" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'GiftCard', 'CustomerAccount', 'Expense', 'JournalEntry', 'JournalVoucher', 'PaymentVoucher', 'ReceiptVoucher', 'ContraVoucher', 'YearClosing', 'CashierShift', 'OpeningBalance')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DocumentSequences_DocumentType",
                table: "DocumentSequences",
                sql: "\"DocumentType\" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'GiftCard', 'CustomerAccount', 'Expense', 'JournalEntry', 'JournalVoucher', 'PaymentVoucher', 'ReceiptVoucher', 'ContraVoucher', 'YearClosing', 'CashierShift', 'OpeningBalance')");
        }
    }
}
