using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Purchasing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Purchasing;

/// <summary>The operations of <see cref="SupplierService"/>; in network mode the desktop reaches them through the API.</summary>
public interface ISupplierService
{
    Task<IReadOnlyList<SupplierListItem>> GetListAsync(string? search = null, bool includeInactive = true,
            CancellationToken cancellationToken = default);
    Task<SupplierDetails> GetAsync(Guid supplierId, CancellationToken cancellationToken = default);
    Task<Guid> CreateAsync(SupplierInput input, CancellationToken cancellationToken = default);
    Task UpdateAsync(Guid supplierId, SupplierInput input, CancellationToken cancellationToken = default);
    Task<string?> SetOpeningBalanceAsync(Guid supplierId, decimal amount, DateOnly asOf, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PaymentMethodOption>> GetPaymentMethodsAsync(CancellationToken cancellationToken = default);
    Task<SupplierPaymentResult> PayAsync(SupplierPaymentRequest request, CancellationToken cancellationToken = default);
    Task<string> ReversePaymentAsync(Guid paymentId, string? reason, Guid idempotencyKey, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SupplierPaymentItem>> GetPaymentsAsync(Guid? supplierId = null, DateOnly? from = null, DateOnly? to = null, int take = 500,
            CancellationToken cancellationToken = default);
    Task<PaymentVoucher> GetVoucherAsync(Guid paymentId, CancellationToken cancellationToken = default);
    Task<SupplierStatement> GetStatementAsync(Guid supplierId, DateOnly? from = null, DateOnly? to = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<OpenBill>> GetOpenBillsAsync(Guid supplierId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SupplierAgeingRow>> GetAgeingAsync(CancellationToken cancellationToken = default);
    Task<(decimal Ledgers, decimal Account)> ReconcileAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Supplier profiles and accounts: the supplier list, the profile form, the opening balance, payments (also advances
/// before any bill), the statement with running balance, open bills with due dates and the ageing of what is owed.
/// Figures are shown only to people who may see supplier costs and balances.
/// </summary>
public sealed class SupplierService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    ILogger<SupplierService> logger) : ISupplierService
{
    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(Now));

    private bool CanSeeFigures => userContext.HasPermission(Permissions.PurchasingViewSupplierCost);

    public async Task<IReadOnlyList<SupplierListItem>> GetListAsync(string? search = null, bool includeInactive = true,
        CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.PurchasingView);
        await using var db = dbFactory.CreateDbContext();
        var organization = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization;
        var query = db.Suppliers.AsNoTracking().Where(s => s.OrganizationId == organization.Id);
        if (!includeInactive)
        {
            query = query.Where(s => s.IsActive);
        }

        var suppliers = await query.OrderBy(s => s.Name).ToListAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var text = search.Trim();
            suppliers = [.. suppliers.Where(s => s.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || s.Code.Contains(text, StringComparison.OrdinalIgnoreCase)
                || (s.CompanyName?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false) || (s.Phone?.Contains(text, StringComparison.Ordinal) ?? false))];
        }

        Dictionary<Guid, SupplierAgeingRow> ageing = [];
        if (CanSeeFigures)
        {
            ageing = (await AgeingAsync(db, suppliers.Select(s => s.Id).ToList(), Today, cancellationToken)).ToDictionary(a => a.SupplierId);
        }

        return [.. suppliers.Select(s => new SupplierListItem(s.Id, s.Code, s.Name, s.CompanyName, s.Phone, s.IsActive, s.PaymentTermsDays,
            CanSeeFigures ? s.CreditLimit : null,
            CanSeeFigures ? ageing.GetValueOrDefault(s.Id)?.Balance ?? 0 : null,
            CanSeeFigures ? ageing.GetValueOrDefault(s.Id)?.Overdue ?? 0 : null))];
    }

    public async Task<SupplierDetails> GetAsync(Guid supplierId, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.PurchasingView);
        await using var db = dbFactory.CreateDbContext();
        return await DetailsAsync(db, supplierId, cancellationToken);
    }

    public async Task<Guid> CreateAsync(SupplierInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.PurchasingManageSuppliers, cancellationToken);
        var organization = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization;
        await EnsureUniqueNameAsync(db, organization.Id, input.Name, null, cancellationToken);
        var codes = (await db.Suppliers.IgnoreQueryFilters().Where(s => s.OrganizationId == organization.Id).Select(s => s.NormalizedCode)
            .ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
        var next = codes.Count + 1;
        while (codes.Contains($"S{next:0000}"))
        {
            next++;
        }

        var supplier = Guard.Domain(() =>
        {
            var created = new Supplier(organization.Id, $"S{next:0000}", input.Name);
            Apply(created, input);
            return created;
        });
        db.Suppliers.Add(supplier);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.SupplierCreated, nameof(Supplier), supplier.Id.ToString(), $"{supplier.Code} {supplier.Name}");
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("{User} added supplier {Code}", actor.Session.Username, supplier.Code);
        return supplier.Id;
    }

    public async Task UpdateAsync(Guid supplierId, SupplierInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.PurchasingManageSuppliers, cancellationToken);
        var organization = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization;
        var supplier = await db.Suppliers.SingleOrDefaultAsync(s => s.Id == supplierId && s.OrganizationId == organization.Id, cancellationToken)
            ?? throw new NotFoundException("The supplier no longer exists.");
        await EnsureUniqueNameAsync(db, organization.Id, input.Name, supplier.Id, cancellationToken);
        if (input.CreditLimit != supplier.CreditLimit && !actor.Permissions.Contains(Permissions.PurchasingViewSupplierCost))
        {
            throw new PermissionDeniedException("Changing a credit limit needs the \"View supplier cost\" permission.") { Permission = Permissions.PurchasingViewSupplierCost };
        }

        Guard.Domain(() =>
        {
            supplier.Rename(input.Name);
            Apply(supplier, input);
        });
        AuditTrail.Record(db, Now, actor.Session, AuditActions.SupplierUpdated, nameof(Supplier), supplier.Id.ToString(),
            $"{supplier.Code} {supplier.Name}" + (supplier.IsActive ? string.Empty : " (switched off)"));
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// What was owed to the supplier (positive) or paid to them in advance (negative) when the shop started using the
    /// system. Entered once per supplier, with its accounts entry against Opening balance equity.
    /// </summary>
    public async Task<string?> SetOpeningBalanceAsync(Guid supplierId, decimal amount, DateOnly asOf, CancellationToken cancellationToken = default)
    {
        if (amount == 0)
        {
            throw new AppValidationException("Type the amount owed to the supplier (or, for an advance, a minus amount).");
        }

        var size = PurchasePosting.Amount(Math.Abs(amount), "The opening balance");
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.PurchasingManageSuppliers, cancellationToken);
        if (!actor.Permissions.Contains(Permissions.PurchasingViewSupplierCost))
        {
            throw new PermissionDeniedException("Entering an opening balance needs the \"View supplier cost\" permission.") { Permission = Permissions.PurchasingViewSupplierCost };
        }

        PurchasePosting.NotFuture(asOf, Today, "opening balance date");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var supplier = await PurchasePosting.ActiveSupplierAsync(db, supplierId, cancellationToken);
        if (await db.SupplierLedgerEntries.AnyAsync(e => e.SupplierId == supplier.Id && e.Kind == SupplierEntryKind.OpeningBalance, cancellationToken))
        {
            throw new AppValidationException($"The opening balance of {supplier.Name} was already entered. Correct it with a payment or a bill.");
        }

        var branch = await PurchasePosting.BranchAsync(db, cancellationToken);
        var now = Now;
        var description = amount > 0 ? $"Opening balance owed to {supplier.Name}" : $"Opening advance paid to {supplier.Name}";
        var journal = await InventoryJournal.PostAsync(db, branch.Id, asOf, description, DocumentType.OpeningBalance, supplier.Id,
            [new InventoryJournalLine(SystemAccounts.OpeningBalanceEquity, SystemAccounts.Suppliers, amount)], now, actor.User.Id, cancellationToken);
        db.SupplierLedgerEntries.Add(new SupplierLedgerEntry(branch.Id, supplier.Id, SupplierEntryKind.OpeningBalance, asOf, DocumentType.OpeningBalance,
            supplier.Id, journal, amount > 0 ? "Opening balance owed" : "Opening advance paid", debit: amount < 0 ? size : 0, credit: amount > 0 ? size : 0,
            dueDate: amount > 0 ? asOf : null, now, actor.User.Id));
        AuditTrail.Record(db, now, actor.Session, AuditActions.SupplierOpeningBalancePosted, nameof(Supplier), supplier.Id.ToString(),
            $"{supplier.Code} {supplier.Name}: {(amount > 0 ? "owed" : "advance paid")} {PurchasePosting.Rs(size)} on {asOf:dd-MMM-yyyy}; journal {journal}.");
        await StockService.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return journal;
    }

    public async Task<IReadOnlyList<PaymentMethodOption>> GetPaymentMethodsAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.PurchasingView);
        await using var db = dbFactory.CreateDbContext();
        var organization = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization;
        return await db.PaymentMethods.AsNoTracking().Where(m => m.OrganizationId == organization.Id && m.IsActive
                && (m.UsedFor == PaymentUse.Purchases || m.UsedFor == PaymentUse.Both)
                && m.Kind != Domain.Sales.PaymentKind.GiftCard && m.Kind != Domain.Sales.PaymentKind.StoreCredit && m.Kind != Domain.Sales.PaymentKind.CustomerAccount
                && m.Kind != Domain.Sales.PaymentKind.LoyaltyPoints)
            .OrderBy(m => m.SortOrder).ThenBy(m => m.Name)
            .Select(m => new PaymentMethodOption(m.Id, m.Name, m.RequiresReference)).ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Records money paid to a supplier, against one bill or on account. More than is owed becomes an advance. The
    /// same request (same key) is recorded once: sending it again returns the first payment.
    /// </summary>
    public async Task<SupplierPaymentResult> PayAsync(SupplierPaymentRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Amount <= 0)
        {
            throw new AppValidationException("Type the amount paid.");
        }

        PurchasePosting.Amount(request.Amount, "The amount");
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.PurchasingSupplierPayment, cancellationToken);
        if (await db.SupplierPayments.AsNoTracking().Where(p => p.IdempotencyKey == request.IdempotencyKey && p.Status == DocumentStatus.Posted)
                .Select(p => new { p.Id, p.Number, p.Amount, p.SupplierId }).FirstOrDefaultAsync(cancellationToken) is { } earlier)
        {
            return new SupplierPaymentResult(earlier.Id, earlier.Number!, earlier.Amount, await PurchasePosting.BalanceAsync(db, earlier.SupplierId, cancellationToken),
                null, AlreadyRecorded: true);
        }

        PurchasePosting.NotFuture(request.PaymentDate, Today, "payment date");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var supplier = await PurchasePosting.ActiveSupplierAsync(db, request.SupplierId, cancellationToken);
        var method = await PurchasePosting.PaymentMethodAsync(db, request.PaymentMethodId, request.Reference, cancellationToken);
        string? billNumber = null;
        if (request.PurchaseInvoiceId is { } invoiceId)
        {
            billNumber = await db.PurchaseInvoices.AsNoTracking()
                .Where(i => i.Id == invoiceId && i.SupplierId == supplier.Id && i.Status == DocumentStatus.Posted).Select(i => i.Number)
                .SingleOrDefaultAsync(cancellationToken) ?? throw new AppValidationException("Choose a bill of this supplier.");
        }

        var branch = await PurchasePosting.BranchAsync(db, cancellationToken);
        var payment = Guard.Domain(() => new SupplierPayment(branch.Id, supplier.Id, request.PurchaseInvoiceId, method.Id, method.BankAccountId, request.Amount,
            request.PaymentDate, string.IsNullOrWhiteSpace(request.Reference) ? null : request.Reference.Trim(), request.IdempotencyKey, request.Notes));
        db.SupplierPayments.Add(payment);
        await db.SaveChangesAsync(cancellationToken);
        var now = Now;
        var (number, journal) = await PurchasePosting.PostPaymentAsync(db, payment, supplier, method, billNumber, Today, actor.User.Id, now, cancellationToken);
        var balance = await PurchasePosting.BalanceAsync(db, supplier.Id, cancellationToken);
        AuditTrail.Record(db, now, actor.Session, AuditActions.SupplierPaymentPosted, nameof(SupplierPayment), payment.Id.ToString(),
            $"{number}: {PurchasePosting.Rs(payment.Amount)} to {supplier.Name} by {method.Name}" + (billNumber is null ? string.Empty : $" for {billNumber}")
            + $"; balance {PurchasePosting.Rs(balance)}; journal {journal}.")
            .With(newValues: AuditValues.Of(("Number", number), ("Supplier", supplier.Name), ("Amount", payment.Amount), ("Method", method.Name),
                ("Supplier balance", balance)), reason: request.Notes);
        await StockService.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("{User} recorded supplier payment {Number}", actor.Session.Username, number);
        return new SupplierPaymentResult(payment.Id, number, payment.Amount, balance, journal, AlreadyRecorded: false);
    }

    /// <summary>
    /// Takes back a payment entered by mistake: the amount is owed again and a reversing journal entry is posted. The
    /// payment stays in the history. Returns the number of the reversing entry; a payment is taken back at most once.
    /// </summary>
    public async Task<string> ReversePaymentAsync(Guid paymentId, string? reason, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        Expenses.ExpenseService.CheckKey(idempotencyKey);
        userContext.Demand(Permissions.PurchasingSupplierPayment);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.AccountsPostJournal, cancellationToken);
        if (await db.SupplierLedgerEntries.AsNoTracking().Where(e => e.DocumentType == DocumentType.SupplierPayment && e.DocumentId == idempotencyKey)
                .Select(e => e.DocumentNumber).FirstOrDefaultAsync(cancellationToken) is { } earlier)
        {
            return earlier;
        }

        var why = Expenses.ExpenseService.Text(reason) ?? throw new AppValidationException("Say why the payment is taken back.");
        var payment = await db.SupplierPayments.AsNoTracking().SingleOrDefaultAsync(p => p.Id == paymentId && p.Status == DocumentStatus.Posted, cancellationToken)
            ?? throw new NotFoundException("The payment no longer exists.");
        var row = await db.SupplierLedgerEntries.AsNoTracking()
            .SingleAsync(e => e.DocumentType == DocumentType.SupplierPayment && e.DocumentId == payment.Id, cancellationToken);
        if (await db.SupplierLedgerEntries.AnyAsync(e => e.ReversesEntryId == row.Id, cancellationToken))
        {
            throw new AppValidationException($"{payment.Number} was already taken back.");
        }

        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var entryId = await db.JournalEntries.Where(j => j.SourceDocumentType == DocumentType.SupplierPayment && j.SourceDocumentId == payment.Id && j.ReversesEntryId == null)
            .Select(j => j.Id).SingleAsync(cancellationToken);
        var date = Today < payment.PaymentDate ? payment.PaymentDate : Today;
        var now = Now;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await Accounts.AccountsDrawer.TakeBackAsync(db, context, payment.Id, $"{payment.Number} taken back", actor.User.Id, now, cancellationToken);
        var entry = await InventoryJournal.ReverseEntryAsync(db, entryId, date, $"{payment.Number} taken back: {why}", now, actor.User.Id, cancellationToken);
        db.SupplierLedgerEntries.Add(Guard.Domain(() => SupplierLedgerEntry.PaymentReversal(row, idempotencyKey, entry.Number, date, why, now, actor.User.Id)));
        AuditTrail.Record(db, now, actor.Session, AuditActions.SupplierPaymentReversed, nameof(SupplierPayment), payment.Id.ToString(),
            $"{payment.Number} ({PurchasePosting.Rs(payment.Amount)}) taken back: {why}; journal {entry.Number}.");
        await StockService.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("{User} took back supplier payment {Number}", actor.Session.Username, payment.Number);
        return entry.Number!;
    }

    public async Task<IReadOnlyList<SupplierPaymentItem>> GetPaymentsAsync(Guid? supplierId = null, DateOnly? from = null, DateOnly? to = null, int take = 500,
        CancellationToken cancellationToken = default)
    {
        DemandFigures();
        await using var db = dbFactory.CreateDbContext();
        var query = db.SupplierPayments.AsNoTracking().Where(p => p.Status == DocumentStatus.Posted);
        if (supplierId is { } id)
        {
            query = query.Where(p => p.SupplierId == id);
        }

        if (from is { } start)
        {
            query = query.Where(p => p.PaymentDate >= start);
        }

        if (to is { } end)
        {
            query = query.Where(p => p.PaymentDate <= end);
        }

        var ids = await query.OrderByDescending(p => p.PaymentDate).ThenByDescending(p => p.PostedAtUtc).Take(Math.Clamp(take, 1, 5000))
            .Select(p => p.Id).ToListAsync(cancellationToken);
        return await PaymentItemsAsync(db, ids, cancellationToken);
    }

    /// <summary>What the payment voucher prints: the payment and the supplier's balance before and after it.</summary>
    public async Task<PaymentVoucher> GetVoucherAsync(Guid paymentId, CancellationToken cancellationToken = default)
    {
        DemandFigures();
        await using var db = dbFactory.CreateDbContext();
        var item = (await PaymentItemsAsync(db, [paymentId], cancellationToken)).SingleOrDefault() ?? throw new NotFoundException("The payment no longer exists.");
        var supplier = await db.Suppliers.AsNoTracking().SingleAsync(s => s.Id == item.SupplierId, cancellationToken);
        var entry = await db.SupplierLedgerEntries.AsNoTracking()
            .SingleAsync(e => e.DocumentType == DocumentType.SupplierPayment && e.DocumentId == paymentId, cancellationToken);
        var rows = await db.SupplierLedgerEntries.AsNoTracking().Where(e => e.SupplierId == supplier.Id)
            .Select(e => new { e.Id, e.CreatedAtUtc, e.Credit, e.Debit }).ToListAsync(cancellationToken);
        var before = rows.Where(r => r.CreatedAtUtc < entry.CreatedAtUtc || (r.CreatedAtUtc == entry.CreatedAtUtc && r.Id.CompareTo(entry.Id) < 0))
            .Sum(r => r.Credit - r.Debit);
        var posted = await db.SupplierPayments.AsNoTracking().Where(p => p.Id == paymentId).Select(p => new { p.PostedAtUtc, p.BranchId }).SingleAsync(cancellationToken);
        return new PaymentVoucher(item, supplier.Code, supplier.Phone, supplier.Address, before, before - entry.Debit, posted.PostedAtUtc ?? entry.CreatedAtUtc)
        {
            Business = await Receipts.ReceiptSnapshots.FindAsync(db, Domain.Sales.ReceiptDocumentKind.SupplierPayment, paymentId, posted.BranchId, cancellationToken),
        };
    }

    /// <summary>The supplier's statement: every entry with the running balance; with a start date, the earlier entries are brought forward.</summary>
    public async Task<SupplierStatement> GetStatementAsync(Guid supplierId, DateOnly? from = null, DateOnly? to = null, CancellationToken cancellationToken = default)
    {
        DemandFigures();
        await using var db = dbFactory.CreateDbContext();
        var details = await DetailsAsync(db, supplierId, cancellationToken);
        var end = to ?? Today;
        var entries = await db.SupplierLedgerEntries.AsNoTracking().Where(e => e.SupplierId == supplierId && e.EntryDate <= end)
            .ToListAsync(cancellationToken);
        entries = [.. entries.OrderBy(e => e.EntryDate).ThenBy(e => e.CreatedAtUtc).ThenBy(e => e.Id)];
        var broughtForward = from is { } start ? entries.Where(e => e.EntryDate < start).Sum(e => e.Change) : 0;
        var balance = broughtForward;
        var lines = new List<SupplierStatementLine>();
        foreach (var entry in entries.Where(e => from is null || e.EntryDate >= from))
        {
            balance += entry.Change;
            lines.Add(new SupplierStatementLine(entry.DocumentId, entry.EntryDate, entry.Kind, entry.DocumentNumber, entry.Description, entry.Debit, entry.Credit,
                balance, entry.DueDate));
        }

        return new SupplierStatement(details, from, end, broughtForward, lines, balance);
    }

    /// <summary>Bills of the supplier still (partly) unpaid, oldest first, with how many days they are overdue.</summary>
    public async Task<IReadOnlyList<OpenBill>> GetOpenBillsAsync(Guid supplierId, CancellationToken cancellationToken = default)
    {
        DemandFigures();
        await using var db = dbFactory.CreateDbContext();
        var allocation = await AllocateAsync(db, [supplierId], cancellationToken);
        var today = Today;
        var open = allocation.GetValueOrDefault(supplierId)?.Credits.Where(c => c.Open > 0).ToList() ?? [];
        var invoiceIds = open.Select(c => c.DocumentId).ToList();
        var numbers = await db.PurchaseInvoices.AsNoTracking().Where(i => invoiceIds.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id, i => i.SupplierInvoiceNumber, cancellationToken);
        return [.. open.Select(c => new OpenBill(c.DocumentId, c.Number, numbers.GetValueOrDefault(c.DocumentId), c.Date, c.Due, c.Amount, c.Open,
            Math.Max(today.DayNumber - c.Due.DayNumber, 0)))];
    }

    /// <summary>The ageing of what is owed to every supplier with a balance (today, Pakistan time).</summary>
    public async Task<IReadOnlyList<SupplierAgeingRow>> GetAgeingAsync(CancellationToken cancellationToken = default)
    {
        DemandFigures();
        await using var db = dbFactory.CreateDbContext();
        var organization = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization;
        var ids = await db.Suppliers.AsNoTracking().Where(s => s.OrganizationId == organization.Id).Select(s => s.Id).ToListAsync(cancellationToken);
        return [.. (await AgeingAsync(db, ids, Today, cancellationToken)).Where(r => r.Payable != 0 || r.Advance != 0).OrderByDescending(r => r.Overdue)
            .ThenByDescending(r => r.Payable).ThenBy(r => r.Name)];
    }

    /// <summary>The suppliers' balances must add up to the Suppliers account (checked by the reconciliation and the tests).</summary>
    public async Task<(decimal Ledgers, decimal Account)> ReconcileAsync(CancellationToken cancellationToken = default)
    {
        DemandFigures();
        await using var db = dbFactory.CreateDbContext();
        var organization = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization;
        var ledger = await db.SupplierLedgerEntries.AsNoTracking().Select(e => new { e.Credit, e.Debit }).ToListAsync(cancellationToken);
        var accountId = await db.Accounts.AsNoTracking().Where(a => a.OrganizationId == organization.Id && a.Code == SystemAccounts.Suppliers)
            .Select(a => a.Id).SingleOrDefaultAsync(cancellationToken);
        var lines = await db.JournalEntryLines.AsNoTracking()
            .Where(l => l.AccountId == accountId && db.JournalEntries.Any(j => j.Id == l.JournalEntryId && j.Status == DocumentStatus.Posted))
            .Select(l => new { l.Debit, l.Credit }).ToListAsync(cancellationToken);
        return (ledger.Sum(e => e.Credit - e.Debit), lines.Sum(l => l.Credit - l.Debit));
    }

    // ------------------------------------------------------------------ helpers

    private void DemandFigures()
    {
        userContext.Demand(Permissions.PurchasingView);
        if (!userContext.HasPermission(Permissions.PurchasingSupplierPayment))
        {
            userContext.Demand(Permissions.PurchasingViewSupplierCost);
        }
    }

    private static void Apply(Supplier supplier, SupplierInput input)
    {
        supplier.SetContact(input.ContactPerson, input.Phone, input.Email, input.Address, input.TaxNumber);
        supplier.SetProfile(input.CompanyName, input.WhatsApp, input.SalesTaxNumber, input.Notes);
        supplier.SetCreditLimit(input.CreditLimit);
        supplier.SetTerms(input.PaymentTermsDays, supplier.PayableAccountId);
        supplier.SetActive(input.IsActive);
    }

    private static async Task EnsureUniqueNameAsync(IAppDbContext db, Guid organizationId, string name, Guid? self, CancellationToken cancellationToken)
    {
        var key = Check.NormalizeKey(name ?? string.Empty);
        var names = await db.Suppliers.AsNoTracking().Where(s => s.OrganizationId == organizationId && s.Id != self).Select(s => new { s.Name, s.Code })
            .ToListAsync(cancellationToken);
        if (names.FirstOrDefault(n => Check.NormalizeKey(n.Name) == key) is { } same && key.Length > 0)
        {
            throw new AppValidationException($"A supplier named {same.Name} already exists ({same.Code}).");
        }
    }

    private async Task<SupplierDetails> DetailsAsync(IAppDbContext db, Guid supplierId, CancellationToken cancellationToken)
    {
        var organization = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization;
        var s = await db.Suppliers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == supplierId && x.OrganizationId == organization.Id, cancellationToken)
            ?? throw new NotFoundException("The supplier no longer exists.");
        var entries = await db.SupplierLedgerEntries.AsNoTracking().Where(e => e.SupplierId == supplierId).Select(e => new { e.Kind, e.Debit, e.Credit })
            .ToListAsync(cancellationToken);
        SupplierTotals? totals = null;
        if (CanSeeFigures)
        {
            var ageing = (await AgeingAsync(db, [supplierId], Today, cancellationToken)).Single();
            totals = new SupplierTotals(
                entries.Where(e => e.Kind == SupplierEntryKind.OpeningBalance).Sum(e => e.Credit - e.Debit),
                entries.Where(e => e.Kind == SupplierEntryKind.Purchase).Sum(e => e.Credit),
                entries.Where(e => e.Kind is SupplierEntryKind.Payment or SupplierEntryKind.PaymentReversal).Sum(e => e.Debit - e.Credit),
                entries.Where(e => e.Kind == SupplierEntryKind.Return).Sum(e => e.Debit),
                entries.Sum(e => e.Credit - e.Debit),
                ageing.Overdue);
        }

        return new SupplierDetails(s.Id, s.Code, s.Name, s.CompanyName, s.ContactPerson, s.Phone, s.WhatsApp, s.Email, s.Address, s.TaxNumber, s.SalesTaxNumber,
            s.PaymentTermsDays, CanSeeFigures ? s.CreditLimit : null, s.Notes, s.IsActive, entries.Any(e => e.Kind == SupplierEntryKind.OpeningBalance), totals);
    }

    private static async Task<List<SupplierPaymentItem>> PaymentItemsAsync(IAppDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var rows = await (
            from p in db.SupplierPayments.AsNoTracking()
            where ids.Contains(p.Id)
            join s in db.Suppliers.IgnoreQueryFilters() on p.SupplierId equals s.Id
            join m in db.PaymentMethods.IgnoreQueryFilters() on p.PaymentMethodId equals m.Id
            join u in db.Users.IgnoreQueryFilters() on p.PostedByUserId equals u.Id into users
            from u in users.DefaultIfEmpty()
            select new
            {
                p.Id, p.Number, p.PaymentDate, p.SupplierId, Supplier = s.Name, p.Amount, Method = m.Name, p.Reference, p.PurchaseInvoiceId, p.Notes,
                EnteredBy = u == null ? null : u.DisplayName, p.PostedAtUtc,
            }).ToListAsync(cancellationToken);
        var invoiceIds = rows.Where(r => r.PurchaseInvoiceId is not null).Select(r => r.PurchaseInvoiceId!.Value).ToList();
        var bills = await db.PurchaseInvoices.AsNoTracking().Where(i => invoiceIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => i.Number, cancellationToken);
        var takenBack = (await db.SupplierLedgerEntries.AsNoTracking().Where(e => e.ReversesEntryId != null
                && db.SupplierLedgerEntries.Any(p => p.Id == e.ReversesEntryId && ids.Contains(p.DocumentId)))
            .Select(e => db.SupplierLedgerEntries.Where(p => p.Id == e.ReversesEntryId).Select(p => p.DocumentId).First()).ToListAsync(cancellationToken)).ToHashSet();
        return [.. rows.OrderByDescending(r => r.PaymentDate).ThenByDescending(r => r.PostedAtUtc).Select(r => new SupplierPaymentItem(r.Id, r.Number, r.PaymentDate,
            r.SupplierId, r.Supplier, r.Amount, r.Method, r.Reference, r.PurchaseInvoiceId is { } bill ? bills.GetValueOrDefault(bill) : null, r.Notes, r.EnteredBy,
            takenBack.Contains(r.Id)))];
    }

    internal sealed record OpenCredit(Guid DocumentId, string? Number, DateOnly Date, DateOnly Due, decimal Amount)
    {
        public decimal Open { get; set; } = Amount;
    }

    internal sealed record Allocation(List<OpenCredit> Credits, decimal Unapplied);

    /// <summary>
    /// Matches what was paid or returned against what is owed: a payment or return made for one bill goes to that bill
    /// first; everything else pays the oldest bills first (by due date). What is left over is an advance.
    /// </summary>
    internal static async Task<Dictionary<Guid, Allocation>> AllocateAsync(IAppDbContext db, IReadOnlyCollection<Guid> supplierIds,
        CancellationToken cancellationToken)
    {
        var entries = await db.SupplierLedgerEntries.AsNoTracking().Where(e => supplierIds.Contains(e.SupplierId))
            .Select(e => new { e.SupplierId, e.DocumentType, e.DocumentId, e.DocumentNumber, e.EntryDate, e.DueDate, e.Debit, e.Credit, e.CreatedAtUtc, e.Id, e.ReversesEntryId })
            .ToListAsync(cancellationToken);

        // A payment taken back and its correction cancel each other out: neither pays or opens a bill.
        var reversed = entries.Where(e => e.ReversesEntryId is not null).Select(e => e.ReversesEntryId!.Value).ToHashSet();
        entries.RemoveAll(e => e.ReversesEntryId is not null || reversed.Contains(e.Id));
        var paymentTargets = await db.SupplierPayments.AsNoTracking().Where(p => supplierIds.Contains(p.SupplierId) && p.PurchaseInvoiceId != null)
            .Select(p => new { p.Id, Invoice = p.PurchaseInvoiceId!.Value }).ToListAsync(cancellationToken);
        var returnTargets = await db.PurchaseReturns.AsNoTracking().Where(r => supplierIds.Contains(r.SupplierId) && r.PurchaseInvoiceId != null)
            .Select(r => new { r.Id, Invoice = r.PurchaseInvoiceId!.Value }).ToListAsync(cancellationToken);
        var targets = paymentTargets.Concat(returnTargets).ToDictionary(t => t.Id, t => t.Invoice);
        var result = new Dictionary<Guid, Allocation>();
        foreach (var supplier in entries.GroupBy(e => e.SupplierId))
        {
            var credits = supplier.Where(e => e.Credit > 0).OrderBy(e => e.DueDate ?? e.EntryDate).ThenBy(e => e.EntryDate).ThenBy(e => e.CreatedAtUtc)
                .Select(e => new OpenCredit(e.DocumentId, e.DocumentNumber, e.EntryDate, e.DueDate ?? e.EntryDate, e.Credit)).ToList();
            var byDocument = credits.ToDictionary(c => c.DocumentId);
            decimal pool = 0;
            foreach (var debit in supplier.Where(e => e.Debit > 0).OrderBy(e => e.EntryDate).ThenBy(e => e.CreatedAtUtc))
            {
                var amount = debit.Debit;
                if (targets.TryGetValue(debit.DocumentId, out var invoiceId) && byDocument.TryGetValue(invoiceId, out var target))
                {
                    var applied = Math.Min(amount, target.Open);
                    target.Open -= applied;
                    amount -= applied;
                }

                pool += amount;
            }

            foreach (var credit in credits)
            {
                var applied = Math.Min(pool, credit.Open);
                credit.Open -= applied;
                pool -= applied;
            }

            result[supplier.Key] = new Allocation(credits, pool);
        }

        return result;
    }

    internal static async Task<List<SupplierAgeingRow>> AgeingAsync(IAppDbContext db, IReadOnlyCollection<Guid> supplierIds, DateOnly today,
        CancellationToken cancellationToken)
    {
        var suppliers = await db.Suppliers.AsNoTracking().IgnoreQueryFilters().Where(s => supplierIds.Contains(s.Id)).Select(s => new { s.Id, s.Code, s.Name })
            .ToListAsync(cancellationToken);
        var allocation = await AllocateAsync(db, supplierIds, cancellationToken);
        var rows = new List<SupplierAgeingRow>();
        foreach (var supplier in suppliers)
        {
            decimal notDue = 0, d30 = 0, d60 = 0, d90 = 0, over = 0, advance = 0;
            if (allocation.TryGetValue(supplier.Id, out var a))
            {
                advance = a.Unapplied;
                foreach (var credit in a.Credits.Where(c => c.Open > 0))
                {
                    var late = today.DayNumber - credit.Due.DayNumber;
                    switch (late)
                    {
                        case <= 0: notDue += credit.Open; break;
                        case <= 30: d30 += credit.Open; break;
                        case <= 60: d60 += credit.Open; break;
                        case <= 90: d90 += credit.Open; break;
                        default: over += credit.Open; break;
                    }
                }
            }

            rows.Add(new SupplierAgeingRow(supplier.Id, supplier.Code, supplier.Name, notDue, d30, d60, d90, over, advance));
        }

        return rows;
    }
}
