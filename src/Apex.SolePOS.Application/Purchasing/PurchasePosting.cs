using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Inventory;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Purchasing;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Purchasing;

/// <summary>
/// Posting of the purchasing documents, shared by the services. Each method runs inside the caller's transaction and
/// writes the document's number, its stock ledger rows (receipts and returns only), its journal entry and its row in
/// the supplier's account together. The amounts on the Suppliers account always equal the supplier ledger rows.
/// <list type="bullet">
/// <item>Goods receipt: Inventory (landed cost) against Goods received, not yet billed.</item>
/// <item>Supplier bill: Goods received, not yet billed (the receipts' value) against Suppliers (the bill); a
/// difference goes to Purchase price differences.</item>
/// <item>Payment: Suppliers against the cash, bank or wallet account of the way of paying.</item>
/// <item>Return: Suppliers (the credit) against Inventory (the pieces' average cost); a difference goes to Purchase
/// price differences.</item>
/// </list>
/// </summary>
internal static class PurchasePosting
{
    public static string Rs(decimal amount) => Sales.TillMath.Rs(amount);

    public static string Pieces(int count) => count == 1 ? "1 piece" : $"{count:N0} pieces";

    /// <summary>Numbers the receipt, adds its pieces to stock at landed cost and posts its journal entry. The draft and its lines must be saved.</summary>
    public static async Task<(string Number, string? Journal)> PostReceiptAsync(IAppDbContext db, GoodsReceipt receipt, string supplierName, string warehouseName,
        Guid userId, DateTime now, CancellationToken cancellationToken)
    {
        var number = await StockService.NextNumberAsync(db, receipt.BranchId, DocumentType.GoodsReceipt, cancellationToken);
        var context = new StockPostingContext(DocumentType.GoodsReceipt, receipt.Id, number, userId, null, now, receipt.ReceivedDate);
        var reason = Truncate($"Received from {supplierName}", InventoryTransaction.ReasonMaxLength);
        await InventoryPoster.PostAsync(db, context,
            [.. receipt.Lines.Select(l => new StockChange(receipt.WarehouseId, l.ProductVariantId, StockState.Good, InventoryTransactionType.GoodsReceipt, l.QuantityReceived)
            {
                UnitCost = l.LandedUnitCost,
                Value = l.LandedCost,
                LineId = l.Id,
                Reason = reason,
            })],
            cancellationToken);
        var journal = await InventoryJournal.PostAsync(db, receipt.BranchId, receipt.ReceivedDate,
            $"{number}: goods received from {supplierName} into {warehouseName}", DocumentType.GoodsReceipt, receipt.Id,
            [new InventoryJournalLine(SystemAccounts.Inventory, SystemAccounts.GoodsReceivedNotBilled, receipt.LandedTotal)], now, userId, cancellationToken);
        Guard.Domain(() => receipt.Post(number, now, userId));
        return (number, journal);
    }

    /// <summary>
    /// Numbers the bill, links it to its receipts, posts its journal entry and adds it to the supplier's account. The
    /// draft and its lines must be saved.
    /// </summary>
    public static async Task<(string Number, string? Journal)> PostBillAsync(IAppDbContext db, PurchaseInvoice invoice, IReadOnlyList<GoodsReceipt> receipts,
        Supplier supplier, Guid userId, DateTime now, CancellationToken cancellationToken)
    {
        var number = await StockService.NextNumberAsync(db, invoice.BranchId, DocumentType.PurchaseInvoice, cancellationToken);
        foreach (var receipt in receipts)
        {
            db.PurchaseInvoiceReceipts.Add(new PurchaseInvoiceReceipt(invoice.Id, receipt.Id));
        }

        var received = receipts.Sum(r => r.LandedTotal);
        var description = $"{number}: bill {invoice.SupplierInvoiceNumber} of {supplier.Name}";
        var journal = await InventoryJournal.PostAsync(db, invoice.BranchId, invoice.InvoiceDate, description, DocumentType.PurchaseInvoice, invoice.Id,
            [
                new InventoryJournalLine(SystemAccounts.GoodsReceivedNotBilled, SystemAccounts.Suppliers, received),
                new InventoryJournalLine(SystemAccounts.PurchasePriceDifferences, SystemAccounts.Suppliers, invoice.TotalAmount - received),
            ],
            now, userId, cancellationToken);
        if (invoice.TotalAmount > 0)
        {
            db.SupplierLedgerEntries.Add(new SupplierLedgerEntry(invoice.BranchId, supplier.Id, SupplierEntryKind.Purchase, invoice.InvoiceDate,
                DocumentType.PurchaseInvoice, invoice.Id, number, $"Bill {invoice.SupplierInvoiceNumber}", debit: 0, credit: invoice.TotalAmount,
                invoice.DueDate ?? invoice.InvoiceDate, now, userId));
        }

        Guard.Domain(() => invoice.Post(number, now, userId));
        return (number, journal);
    }

    /// <summary>Numbers a payment, posts its journal entry and takes it off the supplier's account. The draft must be saved.</summary>
    public static async Task<(string Number, string? Journal)> PostPaymentAsync(IAppDbContext db, SupplierPayment payment, Supplier supplier, PaymentMethod method,
        string? billNumber, DateOnly today, Guid userId, DateTime now, CancellationToken cancellationToken)
    {
        var number = await StockService.NextNumberAsync(db, payment.BranchId, DocumentType.SupplierPayment, cancellationToken);
        await Receipts.ReceiptSnapshots.AddAsync(db, Domain.Sales.ReceiptDocumentKind.SupplierPayment, payment.Id, payment.BranchId, now, cancellationToken);
        var accountCode = method.AccountId is { } accountId
            ? await db.Accounts.Where(a => a.Id == accountId).Select(a => a.Code).SingleOrDefaultAsync(cancellationToken)
            : null;
        var description = $"{number}: paid {supplier.Name} by {method.Name}" + (billNumber is null ? string.Empty : $" for {billNumber}");
        var journal = await InventoryJournal.PostAsync(db, payment.BranchId, payment.PaymentDate, description, DocumentType.SupplierPayment, payment.Id,
            [new InventoryJournalLine(SystemAccounts.Suppliers, accountCode ?? SystemAccounts.CashInShop, payment.Amount)], now, userId, cancellationToken);
        db.SupplierLedgerEntries.Add(new SupplierLedgerEntry(payment.BranchId, supplier.Id, SupplierEntryKind.Payment, payment.PaymentDate,
            DocumentType.SupplierPayment, payment.Id, number,
            $"Paid by {method.Name}" + (payment.Reference is null ? string.Empty : $" ({payment.Reference})") + (billNumber is null ? string.Empty : $" for {billNumber}"),
            debit: payment.Amount, credit: 0, dueDate: null, now, userId));
        Guard.Domain(() => payment.Post(number, now, userId));
        if ((accountCode ?? SystemAccounts.CashInShop) == SystemAccounts.CashInShop)
        {
            await Accounts.AccountsDrawer.PaySupplierAsync(db, await BranchContext.GetAsync(db, tracking: false, cancellationToken), payment, $"{number}: {supplier.Name}", today, userId,
                now, cancellationToken);
        }

        return (number, journal);
    }

    /// <summary>
    /// Numbers a return, takes its pieces out of stock (at average cost), posts its journal entry and takes the credit
    /// off the supplier's account. The draft and its lines must be saved.
    /// </summary>
    public static async Task<(string Number, string? Journal)> PostReturnAsync(IAppDbContext db, PurchaseReturn purchaseReturn, Supplier supplier,
        string warehouseName, Guid userId, DateTime now, CancellationToken cancellationToken)
    {
        var number = await StockService.NextNumberAsync(db, purchaseReturn.BranchId, DocumentType.PurchaseReturn, cancellationToken);
        var context = new StockPostingContext(DocumentType.PurchaseReturn, purchaseReturn.Id, number, userId, null, now, purchaseReturn.ReturnDate);
        var reason = Truncate($"Returned to {supplier.Name}" + (purchaseReturn.Reason is null ? string.Empty : $": {purchaseReturn.Reason}"),
            InventoryTransaction.ReasonMaxLength);
        var posted = await InventoryPoster.PostAsync(db, context,
            [.. purchaseReturn.Lines.Select(l => new StockChange(purchaseReturn.WarehouseId, l.ProductVariantId, StockState.Good, InventoryTransactionType.PurchaseReturn,
                -l.Quantity) { LineId = l.Id, Reason = reason })],
            cancellationToken);
        var stockValue = -posted.Sum(p => p.Value.Value);
        Guard.Domain(() => purchaseReturn.RecordStockValue(stockValue));
        await db.SaveChangesAsync(cancellationToken); // the stock value is saved while the return is still a draft
        var credit = purchaseReturn.TotalAmount;
        var journal = await InventoryJournal.PostAsync(db, purchaseReturn.BranchId, purchaseReturn.ReturnDate,
            $"{number}: goods returned to {supplier.Name} from {warehouseName}", DocumentType.PurchaseReturn, purchaseReturn.Id,
            [
                new InventoryJournalLine(SystemAccounts.Suppliers, SystemAccounts.Inventory, stockValue),
                new InventoryJournalLine(SystemAccounts.Suppliers, SystemAccounts.PurchasePriceDifferences, credit - stockValue),
            ],
            now, userId, cancellationToken);
        if (credit > 0)
        {
            db.SupplierLedgerEntries.Add(new SupplierLedgerEntry(purchaseReturn.BranchId, supplier.Id, SupplierEntryKind.Return, purchaseReturn.ReturnDate,
                DocumentType.PurchaseReturn, purchaseReturn.Id, number, $"Credit note: {Pieces(purchaseReturn.Lines.Sum(l => l.Quantity))} returned",
                debit: credit, credit: 0, dueDate: null, now, userId));
        }

        Guard.Domain(() => purchaseReturn.Post(number, now, userId));
        return (number, journal);
    }

    /// <summary>What is owed to the supplier now (+), or paid in advance (−), counting rows not yet saved.</summary>
    public static async Task<decimal> BalanceAsync(IAppDbContext db, Guid supplierId, CancellationToken cancellationToken)
    {
        // Summed here: money is stored in minor units on SQLite.
        var rows = await db.SupplierLedgerEntries.AsNoTracking().Where(e => e.SupplierId == supplierId).Select(e => new { e.Id, e.Credit, e.Debit })
            .ToListAsync(cancellationToken);
        var saved = rows.Select(r => r.Id).ToHashSet();
        var pending = db.SupplierLedgerEntries.Local.Where(e => e.SupplierId == supplierId && !saved.Contains(e.Id));
        return rows.Sum(r => r.Credit - r.Debit) + pending.Sum(e => e.Credit - e.Debit);
    }

    /// <summary>An active supplier of this business, tracked.</summary>
    public static async Task<Supplier> ActiveSupplierAsync(IAppDbContext db, Guid supplierId, CancellationToken cancellationToken)
    {
        var organization = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization;
        var supplier = await db.Suppliers.SingleOrDefaultAsync(s => s.Id == supplierId && s.OrganizationId == organization.Id, cancellationToken)
            ?? throw new AppValidationException("Choose a supplier.");
        return supplier.IsActive ? supplier : throw new AppValidationException($"{supplier.Name} is switched off. Switch the supplier on first.");
    }

    /// <summary>A way of paying of this business that is switched on.</summary>
    public static async Task<PaymentMethod> PaymentMethodAsync(IAppDbContext db, Guid? methodId, string? reference, CancellationToken cancellationToken)
    {
        if (methodId is null)
        {
            throw new AppValidationException("Choose how the supplier was paid.");
        }

        var method = await db.PaymentMethods.AsNoTracking().SingleOrDefaultAsync(m => m.Id == methodId, cancellationToken);
        if (method is null || !method.IsActive)
        {
            throw new AppValidationException("Choose how the supplier was paid.");
        }

        if (method.RequiresReference && string.IsNullOrWhiteSpace(reference))
        {
            throw new AppValidationException($"Type the {method.Name} reference (slip, cheque or transaction number).");
        }

        return method;
    }

    /// <summary>A date that is not after today (Pakistan time).</summary>
    public static DateOnly NotFuture(DateOnly date, DateOnly today, string what) =>
        date > today ? throw new AppValidationException($"The {what} cannot be in the future.") : date;

    /// <summary>A rupee amount typed by the user (0 or more, at most 2 decimals, below the typing-mistake limit).</summary>
    public static decimal Amount(decimal amount, string field) => Guard.Domain(() => PurchaseAmounts.Check(amount, field));

    /// <summary>Refuses a bill number the supplier already used ("INV-42" and "inv 42" are the same bill).</summary>
    public static async Task EnsureNotDuplicateAsync(IAppDbContext db, Guid supplierId, string? supplierInvoiceNumber, string supplierName,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(supplierInvoiceNumber))
        {
            return;
        }

        var normalized = PurchaseInvoice.NormalizeNumber(supplierInvoiceNumber);
        var existing = await db.PurchaseInvoices.AsNoTracking()
            .Where(i => i.SupplierId == supplierId && i.NormalizedSupplierInvoiceNumber == normalized && i.Status != DocumentStatus.Cancelled)
            .Select(i => new { i.Number, i.InvoiceDate }).FirstOrDefaultAsync(cancellationToken);
        if (existing is not null)
        {
            throw new AppValidationException(
                $"Bill {supplierInvoiceNumber.Trim()} of {supplierName} was already entered ({existing.Number}, {existing.InvoiceDate:dd MMM yyyy}). The same bill cannot be entered twice.");
        }
    }

    public static string Truncate(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";

    /// <summary>The organization's branch (for the supplier ledger and documents).</summary>
    public static async Task<Branch> BranchAsync(IAppDbContext db, CancellationToken cancellationToken) =>
        (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Branch;
}
