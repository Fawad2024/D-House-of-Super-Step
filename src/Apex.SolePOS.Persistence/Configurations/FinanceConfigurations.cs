using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Persistence.Conventions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Apex.SolePOS.Persistence.Configurations;

internal sealed class AccountConfiguration : IEntityTypeConfiguration<Account>
{
    public void Configure(EntityTypeBuilder<Account> builder)
    {
        builder.ToTable("Accounts");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Code).IsRequired();
        builder.Property(a => a.Name).IsRequired();
        builder.HasIndex(a => new { a.OrganizationId, a.Code }).IsUnique();
        builder.HasOne<Organization>().WithMany().HasForeignKey(a => a.OrganizationId);
        builder.HasOne<Account>().WithMany().HasForeignKey(a => a.ParentAccountId);
        builder.Ignore(a => a.IsDebitNormal);
        builder.Ignore(a => a.Group);
        builder.Check("CK_Accounts_NotOwnParent", "\"ParentAccountId\" IS NULL OR \"ParentAccountId\" <> \"Id\"");
    }
}

internal sealed class FiscalYearConfiguration : IEntityTypeConfiguration<FiscalYear>
{
    public void Configure(EntityTypeBuilder<FiscalYear> builder)
    {
        builder.ToTable("FiscalYears");
        builder.HasKey(y => y.Id);
        builder.Property(y => y.Name).IsRequired();
        builder.HasIndex(y => new { y.OrganizationId, y.Name }).IsUnique();
        builder.HasIndex(y => new { y.OrganizationId, y.StartDate }).IsUnique();
        builder.HasOne<Organization>().WithMany().HasForeignKey(y => y.OrganizationId);
        builder.Check("CK_FiscalYears_Dates", "\"EndDate\" > \"StartDate\"");
    }
}

internal sealed class AccountingPeriodConfiguration : IEntityTypeConfiguration<AccountingPeriod>
{
    public void Configure(EntityTypeBuilder<AccountingPeriod> builder)
    {
        builder.ToTable("AccountingPeriods");
        builder.HasKey(p => p.Id);
        builder.HasIndex(p => new { p.FiscalYearId, p.PeriodNumber }).IsUnique();
        builder.HasIndex(p => new { p.StartDate, p.EndDate });
        builder.HasOne<FiscalYear>().WithMany().HasForeignKey(p => p.FiscalYearId);
        builder.Check("CK_AccountingPeriods_Dates", "\"EndDate\" >= \"StartDate\"");
        builder.Check("CK_AccountingPeriods_PeriodNumber", "\"PeriodNumber\" BETWEEN 1 AND 13");
    }
}

internal sealed class JournalEntryConfiguration : IEntityTypeConfiguration<JournalEntry>
{
    public void Configure(EntityTypeBuilder<JournalEntry> builder)
    {
        builder.ConfigureDocument("JournalEntries");
        builder.Property(j => j.Description).IsRequired();
        builder.HasIndex(j => j.EntryDate);
        builder.HasIndex(j => new { j.SourceDocumentType, j.SourceDocumentId });

        // A document posts at most one journal entry in its branch (a stock transfer posts one when it leaves and one when
        // it arrives). Corrections keep the source of the entry they reverse.
        builder.HasIndex(j => new { j.SourceDocumentType, j.SourceDocumentId, j.BranchId }, "IX_JournalEntries_OncePerDocument").IsUnique()
            .HasFilter("\"SourceDocumentType\" <> 'StockTransfer' AND \"ReversesEntryId\" IS NULL");
        // An entry is reversed at most once.
        builder.HasIndex(j => j.ReversesEntryId).IsUnique().HasFilter("\"ReversesEntryId\" IS NOT NULL");
        builder.HasOne<AccountingPeriod>().WithMany().HasForeignKey(j => j.AccountingPeriodId);
        builder.HasOne<JournalEntry>().WithMany().HasForeignKey(j => j.ReversesEntryId);
        builder.HasLines(j => j.Lines, l => l.JournalEntryId);
    }
}

internal sealed class JournalEntryLineConfiguration : IEntityTypeConfiguration<JournalEntryLine>
{
    public void Configure(EntityTypeBuilder<JournalEntryLine> builder)
    {
        builder.ConfigureLine("JournalEntryLines", l => new { l.JournalEntryId, l.LineNumber });
        builder.HasOne<Account>().WithMany().HasForeignKey(l => l.AccountId);
        // With the amounts in it, the balance of every account is added up from the index alone.
        builder.HasIndex(l => new { l.AccountId, l.JournalEntryId, l.Debit, l.Credit }).HasDatabaseName("IX_JournalEntryLines_Balances");
        builder.Check("CK_JournalEntryLines_OneSide", "(\"Debit\" > 0 AND \"Credit\" = 0) OR (\"Credit\" > 0 AND \"Debit\" = 0)");
    }
}

internal sealed class BankAccountConfiguration : IEntityTypeConfiguration<BankAccount>
{
    public void Configure(EntityTypeBuilder<BankAccount> builder)
    {
        builder.ToTable("BankAccounts");
        builder.HasKey(b => b.Id);
        builder.Property(b => b.BankName).IsRequired();
        builder.Property(b => b.AccountTitle).IsRequired();
        builder.Property(b => b.AccountNumber).IsRequired();
        builder.HasIndex(b => new { b.OrganizationId, b.AccountNumber }).IsUnique();
        builder.HasOne<Organization>().WithMany().HasForeignKey(b => b.OrganizationId);
        builder.HasOne<Account>().WithMany().HasForeignKey(b => b.LedgerAccountId);
        builder.Ignore(b => b.MaskedNumber);
    }
}

internal sealed class PaymentMethodConfiguration : IEntityTypeConfiguration<PaymentMethod>
{
    public void Configure(EntityTypeBuilder<PaymentMethod> builder)
    {
        builder.ConfigureNamedMaster("PaymentMethods");
        builder.HasOne<Account>().WithMany().HasForeignKey(p => p.AccountId);
        builder.HasOne<BankAccount>().WithMany().HasForeignKey(p => p.BankAccountId);
    }
}

internal sealed class ExpenseCategoryConfiguration : IEntityTypeConfiguration<ExpenseCategory>
{
    public void Configure(EntityTypeBuilder<ExpenseCategory> builder)
    {
        builder.ConfigureNamedMaster("ExpenseCategories");
        builder.HasOne<Account>().WithMany().HasForeignKey(c => c.AccountId);
    }
}

internal sealed class ExpenseConfiguration : IEntityTypeConfiguration<Expense>
{
    public void Configure(EntityTypeBuilder<Expense> builder)
    {
        builder.ConfigureDocument("Expenses");
        builder.Property(e => e.Description).IsRequired();
        builder.HasIndex(e => e.IdempotencyKey).IsUnique();
        builder.HasIndex(e => new { e.BranchId, e.ExpenseDate });
        builder.HasIndex(e => new { e.ExpenseCategoryId, e.ExpenseDate });

        // An expense is reversed at most once, and each due date of a regular expense is entered at most once.
        builder.HasIndex(e => e.ReversesExpenseId).IsUnique().HasFilter("\"ReversesExpenseId\" IS NOT NULL");
        builder.HasIndex(e => new { e.RecurringExpenseId, e.RecurringDueDate }).IsUnique().HasFilter("\"RecurringExpenseId\" IS NOT NULL");
        builder.HasOne<ExpenseCategory>().WithMany().HasForeignKey(e => e.ExpenseCategoryId);
        builder.HasOne<PaymentMethod>().WithMany().HasForeignKey(e => e.PaymentMethodId);
        builder.HasOne<User>().WithMany().HasForeignKey(e => e.EnteredByUserId);
        builder.HasOne<User>().WithMany().HasForeignKey(e => e.ApprovedByUserId);
        builder.HasOne<ManagerApproval>().WithMany().HasForeignKey(e => e.ApprovalId);
        builder.HasOne<RecurringExpense>().WithMany().HasForeignKey(e => e.RecurringExpenseId);
        builder.HasOne<Expense>().WithMany().HasForeignKey(e => e.ReversesExpenseId);
        builder.Ignore(e => e.IsReversal);
        builder.Ignore(e => e.Effect);
        builder.Check("CK_Expenses_Amount", "\"Amount\" > 0");
        builder.Check("CK_Expenses_Recurring", "(\"RecurringExpenseId\" IS NULL) = (\"RecurringDueDate\" IS NULL)");
        builder.Check("CK_Expenses_PaymentMethod", "\"PaidAtEntry\" = (\"PaymentMethodId\" IS NOT NULL)");
    }
}

internal sealed class ExpensePaymentConfiguration : IEntityTypeConfiguration<ExpensePayment>
{
    public void Configure(EntityTypeBuilder<ExpensePayment> builder)
    {
        builder.ToTable("ExpensePayments");
        builder.HasKey(p => p.Id);

        // An expense is paid at most once.
        builder.HasIndex(p => p.ExpenseId).IsUnique();
        builder.HasIndex(p => p.IdempotencyKey).IsUnique();
        builder.HasIndex(p => p.CashMovementId).IsUnique().HasFilter("\"CashMovementId\" IS NOT NULL");
        builder.HasIndex(p => p.PaidOn);
        builder.HasOne<Expense>().WithMany().HasForeignKey(p => p.ExpenseId);
        builder.HasOne<PaymentMethod>().WithMany().HasForeignKey(p => p.PaymentMethodId);
        builder.HasOne<Account>().WithMany().HasForeignKey(p => p.AccountId);
        builder.HasOne<CashMovement>().WithMany().HasForeignKey(p => p.CashMovementId);
        builder.HasOne<User>().WithMany().HasForeignKey(p => p.UserId);
        builder.HasOne<ManagerApproval>().WithMany().HasForeignKey(p => p.ApprovalId);
        builder.Check("CK_ExpensePayments_Amount", "\"Amount\" > 0");
    }
}

internal sealed class RecurringExpenseConfiguration : IEntityTypeConfiguration<RecurringExpense>
{
    public void Configure(EntityTypeBuilder<RecurringExpense> builder)
    {
        builder.ToTable("RecurringExpenses");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Description).IsRequired();
        builder.HasIndex(r => new { r.BranchId, r.IsActive, r.NextDueDate });
        builder.HasOne<Branch>().WithMany().HasForeignKey(r => r.BranchId);
        builder.HasOne<ExpenseCategory>().WithMany().HasForeignKey(r => r.ExpenseCategoryId);
        builder.Ignore(r => r.IsFinished);
        builder.Check("CK_RecurringExpenses_Amount", "\"Amount\" > 0");
        builder.Check("CK_RecurringExpenses_Dates", "\"EndDate\" IS NULL OR \"EndDate\" >= \"StartDate\"");
        builder.Check("CK_RecurringExpenses_Handled", "\"Handled\" >= 0");
    }
}

internal sealed class ExpenseBudgetConfiguration : IEntityTypeConfiguration<ExpenseBudget>
{
    public void Configure(EntityTypeBuilder<ExpenseBudget> builder)
    {
        builder.ToTable("ExpenseBudgets");
        builder.HasKey(b => b.Id);
        builder.HasIndex(b => new { b.BranchId, b.ExpenseCategoryId, b.Month }).IsUnique();
        builder.HasOne<Branch>().WithMany().HasForeignKey(b => b.BranchId);
        builder.HasOne<ExpenseCategory>().WithMany().HasForeignKey(b => b.ExpenseCategoryId);
    }
}

internal sealed class OwnerTransactionConfiguration : IEntityTypeConfiguration<OwnerTransaction>
{
    public void Configure(EntityTypeBuilder<OwnerTransaction> builder)
    {
        builder.ToTable("OwnerTransactions");
        builder.HasKey(o => o.Id);
        builder.Property(o => o.Description).IsRequired();
        builder.Property(o => o.JournalNumber).IsRequired();
        builder.HasIndex(o => o.IdempotencyKey).IsUnique();
        builder.HasIndex(o => o.ReversesId).IsUnique().HasFilter("\"ReversesId\" IS NOT NULL");
        builder.HasIndex(o => new { o.BranchId, o.Date });
        builder.HasOne<Branch>().WithMany().HasForeignKey(o => o.BranchId);
        builder.HasOne<PaymentMethod>().WithMany().HasForeignKey(o => o.PaymentMethodId);
        builder.HasOne<Account>().WithMany().HasForeignKey(o => o.AccountId);
        builder.HasOne<User>().WithMany().HasForeignKey(o => o.UserId);
        builder.HasOne<OwnerTransaction>().WithMany().HasForeignKey(o => o.ReversesId);
        builder.Ignore(o => o.IsReversal);
        builder.Ignore(o => o.Effect);
        builder.Check("CK_OwnerTransactions_Amount", "\"Amount\" > 0");
    }
}

internal sealed class AccountVoucherConfiguration : IEntityTypeConfiguration<AccountVoucher>
{
    public void Configure(EntityTypeBuilder<AccountVoucher> builder)
    {
        builder.ToTable("AccountVouchers");
        builder.HasKey(v => v.Id);
        builder.Property(v => v.Number).IsRequired();
        builder.Property(v => v.Description).IsRequired();
        builder.HasIndex(v => new { v.BranchId, v.Number }).IsUnique();
        builder.HasIndex(v => v.IdempotencyKey).IsUnique();
        builder.HasIndex(v => v.JournalEntryId).IsUnique();
        builder.HasIndex(v => v.ReversesVoucherId).IsUnique().HasFilter("\"ReversesVoucherId\" IS NOT NULL");
        builder.HasIndex(v => new { v.BranchId, v.Date });
        builder.HasOne<Branch>().WithMany().HasForeignKey(v => v.BranchId);
        builder.HasOne<JournalEntry>().WithMany().HasForeignKey(v => v.JournalEntryId);
        builder.HasOne<AccountVoucher>().WithMany().HasForeignKey(v => v.ReversesVoucherId);
        builder.HasOne<User>().WithMany().HasForeignKey(v => v.UserId);
        builder.Ignore(v => v.IsReversal);
        builder.Check("CK_AccountVouchers_Amount", "\"Amount\" > 0");
    }
}

internal sealed class BankReconciliationConfiguration : IEntityTypeConfiguration<BankReconciliation>
{
    public void Configure(EntityTypeBuilder<BankReconciliation> builder)
    {
        builder.ToTable("BankReconciliations");
        builder.HasKey(r => r.Id);
        builder.HasIndex(r => new { r.AccountId, r.StatementDate });

        // A bank account can be overdrawn.
        builder.Property(r => r.StatementBalance).AllowsNegative();
        builder.Property(r => r.BookBalance).AllowsNegative();
        builder.HasOne<Account>().WithMany().HasForeignKey(r => r.AccountId);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.UserId);
        builder.HasMany(r => r.Lines).WithOne().HasForeignKey(l => l.BankReconciliationId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(r => r.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class BankReconciliationLineConfiguration : IEntityTypeConfiguration<BankReconciliationLine>
{
    public void Configure(EntityTypeBuilder<BankReconciliationLine> builder)
    {
        builder.ToTable("BankReconciliationLines");
        builder.HasKey(l => l.Id);

        // An entry is ticked on one statement only.
        builder.HasIndex(l => l.JournalEntryLineId).IsUnique();
        builder.HasOne<JournalEntryLine>().WithMany().HasForeignKey(l => l.JournalEntryLineId);
    }
}

internal sealed class ExpenseAttachmentConfiguration : IEntityTypeConfiguration<ExpenseAttachment>
{
    public void Configure(EntityTypeBuilder<ExpenseAttachment> builder)
    {
        builder.ToTable("ExpenseAttachments");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.FileName).IsRequired();
        builder.Property(a => a.ContentType).HasMaxLength(30).IsRequired();
        builder.Property(a => a.Data).IsRequired();
        builder.HasOne<Expense>().WithMany().HasForeignKey(a => a.ExpenseId);
        builder.HasIndex(a => a.ExpenseId);
        builder.Check("CK_ExpenseAttachments_Size", $"length(\"Data\") BETWEEN 1 AND {ExpenseAttachment.MaxBytes}");
    }
}

internal sealed class OpeningBalanceConfiguration : IEntityTypeConfiguration<OpeningBalance>
{
    public void Configure(EntityTypeBuilder<OpeningBalance> builder)
    {
        builder.ToTable("OpeningBalances", t =>
            t.HasCheckConstraint("CK_OpeningBalances_BankAccount",
                "(\"Kind\" = 'Bank' AND \"BankAccountId\" IS NOT NULL) OR (\"Kind\" = 'Cash' AND \"BankAccountId\" IS NULL)"));
        builder.HasKey(o => o.Id);
        builder.Property(o => o.Kind).HasMaxLength(10).IsRequired();
        builder.HasOne<Branch>().WithMany().HasForeignKey(o => o.BranchId);
        builder.HasOne<BankAccount>().WithMany().HasForeignKey(o => o.BankAccountId);
        builder.HasOne<User>().WithMany().HasForeignKey(o => o.RecordedByUserId);
        // One opening cash balance per branch, and one opening balance per bank account.
        builder.HasIndex(o => o.BranchId).IsUnique().HasFilter("\"Kind\" = 'Cash'").HasDatabaseName("IX_OpeningBalances_SingleCash");
        builder.HasIndex(o => o.BankAccountId).IsUnique().HasFilter("\"BankAccountId\" IS NOT NULL");
    }
}
