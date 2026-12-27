using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Purchasing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Purchasing;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Reports;

/// <summary>
/// The purchase reports. Lists come from the purchasing services (which check "View supplier cost"); the totals by
/// article and supplier are grouped by the database.
/// </summary>
internal static class PurchaseReports
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private static string Period(DateOnly from, DateOnly to) =>
        from == to ? from.ToString("dd-MMM-yyyy", Invariant) : $"{from.ToString("dd-MMM-yyyy", Invariant)} to {to.ToString("dd-MMM-yyyy", Invariant)}";

    private static DateTime Day(DateOnly date) => new(date, TimeOnly.MinValue);

    private static ReportColumn Text(string name) => new(name);
    private static ReportColumn Count(string name) => new(name, ReportColumnKind.Number);
    private static ReportColumn Money(string name) => new(name, ReportColumnKind.Money);
    private static ReportColumn Date(string name) => new(name, ReportColumnKind.Date);

    public static ReportTable History(IReadOnlyList<PurchaseListItem> bills, DateOnly from, DateOnly to)
    {
        var list = bills.ToList();
        var more = SalesReports.Cut(list);
        var rows = list.OrderBy(b => b.Date).ThenBy(b => b.Number, StringComparer.Ordinal).Select(b => (object?[])
            [b.Number, Day(b.Date), b.Supplier, b.SupplierInvoiceNumber, b.Pieces, b.Total, b.Paid, b.Outstanding, b.DueDate is { } due ? Day(due) : null]).ToList();
        return new ReportTable("Purchase history", Period(from, to),
            [Text("Purchase"), Date("Date"), Text("Supplier"), Text("Supplier's bill"), Count("Pieces"), Money("Total"), Money("Paid"), Money("Still owed"), Date("Due")],
            rows, SalesReports.Sum(rows, $"{rows.Count} bills", 4, 8, 9),
            SalesReports.Join("Paid and still owed are as of today.", more));
    }

    public static async Task<ReportTable> ArticlesAsync(IAppDbContext db, DateOnly from, DateOnly to, ItemFilter filter, CancellationToken cancellationToken)
    {
        var (article, category) = (filter.NormalizedArticle, filter.CategoryId);
        var bought = await (
            from l in db.PurchaseInvoiceLines.AsNoTracking()
            join i in db.PurchaseInvoices.AsNoTracking() on l.PurchaseInvoiceId equals i.Id
            join v in db.ProductVariants.IgnoreQueryFilters() on l.ProductVariantId equals v.Id
            join p in db.Products.IgnoreQueryFilters() on v.ProductId equals p.Id
            where i.Status == DocumentStatus.Posted && i.InvoiceDate >= @from && i.InvoiceDate <= to
                && (article == null || p.NormalizedArticleNumber == article) && (category == null || p.CategoryId == category)
            group l by v.ProductId into g
            select new { Id = g.Key, Pieces = g.Sum(l => l.Quantity), Cost = g.Sum(l => l.LineTotal), Bills = g.Select(l => l.PurchaseInvoiceId).Distinct().Count() })
            .ToListAsync(cancellationToken);
        var back = await (
            from l in db.PurchaseReturnLines.AsNoTracking()
            join r in db.PurchaseReturns.AsNoTracking() on l.PurchaseReturnId equals r.Id
            join v in db.ProductVariants.IgnoreQueryFilters() on l.ProductVariantId equals v.Id
            join p in db.Products.IgnoreQueryFilters() on v.ProductId equals p.Id
            where r.Status == DocumentStatus.Posted && r.ReturnDate >= @from && r.ReturnDate <= to
                && (article == null || p.NormalizedArticleNumber == article) && (category == null || p.CategoryId == category)
            group l by v.ProductId into g
            select new { Id = g.Key, Pieces = g.Sum(l => l.Quantity), Cost = g.Sum(l => l.LineTotal) }).ToListAsync(cancellationToken);
        var ids = bought.Select(b => b.Id).Union(back.Select(b => b.Id)).ToList();
        var articles = await (
            from p in db.Products.IgnoreQueryFilters().AsNoTracking()
            join c in db.Categories.IgnoreQueryFilters() on p.CategoryId equals c.Id
            where ids.Contains(p.Id)
            select new { p.Id, p.ArticleNumber, p.Name, Category = c.Name }).ToDictionaryAsync(p => p.Id, cancellationToken);
        var rows = ids.Select(id =>
        {
            var b = bought.FirstOrDefault(x => x.Id == id);
            var r = back.FirstOrDefault(x => x.Id == id);
            var (pieces, cost, returned, returnedCost) = (b?.Pieces ?? 0, b?.Cost ?? 0m, r?.Pieces ?? 0, r?.Cost ?? 0m);
            return (object?[])[articles[id].ArticleNumber, articles[id].Name, articles[id].Category, b?.Bills ?? 0, pieces, cost, returned, returnedCost, pieces - returned,
                cost - returnedCost, pieces == 0 ? null : Math.Round(cost / pieces, 4, MidpointRounding.AwayFromZero)];
        }).OrderByDescending(r => (decimal)r[9]!).ToList();
        var totals = SalesReports.Sum(rows, $"{rows.Count} articles", 3, 10, 11);
        totals[3] = null; // a bill with several articles would count more than once
        return new ReportTable("Article-wise purchase", Period(from, to),
            [Text("Article"), Text("Name"), Text("Category"), Count("Bills"), Count("Pieces bought"), Money("Cost"), Count("Pieces returned"), Money("Returned"),
                Count("Net pieces"), Money("Net cost"), new("Cost a piece", ReportColumnKind.UnitCost)],
            rows, totals, "Supplier bills by their date, before the discount, freight and tax of the whole bill. Returns by the date they went back.");
    }

    public static async Task<ReportTable> SuppliersAsync(IAppDbContext db, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var bills = await db.PurchaseInvoices.AsNoTracking().Where(i => i.Status == DocumentStatus.Posted && i.InvoiceDate >= @from && i.InvoiceDate <= to)
            .GroupBy(i => i.SupplierId).Select(g => new { Id = g.Key, Count = g.Count(), Total = g.Sum(i => i.TotalAmount) }).ToListAsync(cancellationToken);
        var pieces = await (
            from l in db.PurchaseInvoiceLines.AsNoTracking()
            join i in db.PurchaseInvoices.AsNoTracking() on l.PurchaseInvoiceId equals i.Id
            where i.Status == DocumentStatus.Posted && i.InvoiceDate >= @from && i.InvoiceDate <= to
            group l by i.SupplierId into g
            select new { Id = g.Key, Pieces = g.Sum(l => l.Quantity) }).ToDictionaryAsync(g => g.Id, g => g.Pieces, cancellationToken);
        var returns = await db.PurchaseReturns.AsNoTracking().Where(r => r.Status == DocumentStatus.Posted && r.ReturnDate >= @from && r.ReturnDate <= to)
            .GroupBy(r => r.SupplierId).Select(g => new { Id = g.Key, Total = g.Sum(r => r.TotalAmount) }).ToDictionaryAsync(g => g.Id, g => g.Total, cancellationToken);
        var payments = await PaymentEntries(db, from, to).GroupBy(e => e.SupplierId).Select(g => new { Id = g.Key, Paid = g.Sum(e => e.Debit), Back = g.Sum(e => e.Credit) })
            .ToDictionaryAsync(g => g.Id, g => g.Paid - g.Back, cancellationToken);
        var ids = bills.Select(b => b.Id).Union(returns.Keys).Union(payments.Keys).ToList();
        var suppliers = await db.Suppliers.IgnoreQueryFilters().AsNoTracking().Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => (s.Code, s.Name), cancellationToken);
        var rows = ids.Select(id =>
        {
            var b = bills.FirstOrDefault(x => x.Id == id);
            return (object?[])[suppliers[id].Name, suppliers[id].Code, b?.Count ?? 0, pieces.GetValueOrDefault(id), b?.Total ?? 0m, returns.GetValueOrDefault(id),
                (b?.Total ?? 0m) - returns.GetValueOrDefault(id), payments.GetValueOrDefault(id)];
        }).OrderByDescending(r => (decimal)r[6]!).ToList();
        return new ReportTable("Supplier purchases", Period(from, to),
            [Text("Supplier"), Text("Code"), Count("Bills"), Count("Pieces"), Money("Bought"), Money("Returned"), Money("Net bought"), Money("Paid in these days")],
            rows, SalesReports.Sum(rows, $"{rows.Count} suppliers", 2, 8, 8), "Bills include their discount, freight and tax. Paid: less payments taken back in these days.");
    }

    public static ReportTable Returns(IReadOnlyList<PurchaseReturnItem> returns, DateOnly from, DateOnly to)
    {
        var list = returns.Where(r => r.Date >= @from && r.Date <= to).OrderBy(r => r.Date).ThenBy(r => r.Number, StringComparer.Ordinal).ToList();
        var rows = list.Select(r => (object?[])[r.Number, Day(r.Date), r.Supplier, r.Warehouse, r.BillNumber, r.Pieces, r.Credit, r.Reason]).ToList();
        return new ReportTable("Purchase returns", Period(from, to),
            [Text("Return"), Date("Date"), Text("Supplier"), Text("From location"), Text("Bill"), Count("Pieces"), Money("Credit from supplier"), Text("Reason")],
            rows, SalesReports.Sum(rows, $"{rows.Count} returns", 5, 7, 8));
    }

    /// <summary>
    /// What was paid to suppliers (debit) and taken back (credit) in a period, from the suppliers' accounts: a payment taken
    /// back keeps its document, and only its correction there says that the money was not paid.
    /// </summary>
    internal static IQueryable<SupplierLedgerEntry> PaymentEntries(IAppDbContext db, DateOnly from, DateOnly to) =>
        db.SupplierLedgerEntries.AsNoTracking().Where(e => e.DocumentType == DocumentType.SupplierPayment && e.EntryDate >= @from && e.EntryDate <= to);

    public static async Task<ReportTable> PaymentsAsync(IAppDbContext db, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var entries = await PaymentEntries(db, from, to).OrderBy(e => e.EntryDate).ThenBy(e => e.CreatedAtUtc).ThenBy(e => e.Id).Take(ReportCenterService.MaxRows + 1)
            .Select(e => new
            {
                e.EntryDate, e.Debit, e.Credit, e.UserId, IsBack = e.ReversesEntryId != null, WasTakenBack = db.SupplierLedgerEntries.Any(r => r.ReversesEntryId == e.Id),
                PaymentId = e.ReversesEntryId == null ? e.DocumentId : db.SupplierLedgerEntries.Where(o => o.Id == e.ReversesEntryId).Select(o => o.DocumentId).First(),
            }).ToListAsync(cancellationToken);
        var more = SalesReports.Cut(entries);
        var ids = entries.Select(e => e.PaymentId).Distinct().ToList();
        var payments = await (
            from p in db.SupplierPayments.AsNoTracking()
            where ids.Contains(p.Id)
            join s in db.Suppliers.IgnoreQueryFilters() on p.SupplierId equals s.Id
            join m in db.PaymentMethods.IgnoreQueryFilters() on p.PaymentMethodId equals m.Id
            select new
            {
                p.Id, p.Number, Supplier = s.Name, Method = m.Name, p.Reference, Bill = db.PurchaseInvoices.Where(i => i.Id == p.PurchaseInvoiceId).Select(i => i.Number).FirstOrDefault(),
            }).ToDictionaryAsync(p => p.Id, cancellationToken);
        var names = await Names.LoadAsync(db, [], entries.Select(e => e.UserId), [], cancellationToken);
        var rows = entries.Select(e =>
        {
            var p = payments[e.PaymentId];
            return (object?[])[p.Number, Day(e.EntryDate), p.Supplier, p.Method, p.Reference, p.Bill, e.IsBack ? "Takes the payment back" : e.WasTakenBack ? "Taken back" : null,
                names.User(e.UserId), e.Debit - e.Credit];
        }).ToList();
        return new ReportTable("Supplier payment history", Period(from, to),
            [Text("Payment"), Date("Date"), Text("Supplier"), Text("Paid by"), Text("Reference"), Text("Bill"), Text("Note"), Text("Entered by"), Money("Amount")],
            rows, SalesReports.Sum(rows, $"{rows.Count} payments", 8, 9, 9), SalesReports.Join("A payment taken back is listed again, below zero, on the day it was taken back.", more));
    }

    public static ReportTable Orders(IReadOnlyList<PurchaseOrderListItem> orders)
    {
        var rows = orders.Where(o => o.Outstanding > 0).OrderBy(o => o.ExpectedDate ?? o.OrderDate).Select(o => (object?[])
            [o.Number, Day(o.OrderDate), o.ExpectedDate is { } e ? Day(e) : null, o.Supplier, o.Stage.ToString() switch { "PartlyReceived" => "Partly received", var s => s }, o.Ordered,
                o.Received, o.Outstanding, o.Total]).ToList();
        return new ReportTable("Outstanding purchase orders", "Now",
            [Text("Order"), Date("Ordered"), Date("Expected"), Text("Supplier"), Text("Stage"), Count("Pieces ordered"), Count("Received"), Count("Still to come"), Money("Order total")],
            rows, SalesReports.Sum(rows, $"{rows.Count} orders", 5, 9, 9), "Orders that are approved and not yet fully received, the earliest expected first.");
    }

    public static ReportTable Payable(IReadOnlyList<SupplierListItem> suppliers)
    {
        var rows = suppliers.Where(s => s.Balance is not (null or 0)).OrderByDescending(s => s.Balance).Select(s => (object?[])
            [s.Name, s.Code, s.Phone, s.PaymentTermsDays == 0 ? "On delivery" : $"{s.PaymentTermsDays} days", s.CreditLimit, s.Overdue, s.Balance]).ToList();
        return new ReportTable("Supplier payable", "Now",
            [Text("Supplier"), Text("Code"), Text("Phone"), Text("Terms"), Money("Credit limit"), Money("Overdue"), Money("Balance")],
            rows, SalesReports.Sum(rows, $"{rows.Count} suppliers", 5, 7, 7),
            "Balance is what the shop owes; below zero it was paid in advance.");
    }

    public static ReportTable Ageing(IReadOnlyList<SupplierAgeingRow> ageing)
    {
        var rows = ageing.Select(a => (object?[])[a.Name, a.Code, a.NotDue, a.Days1To30, a.Days31To60, a.Days61To90, a.Over90, a.Advance, a.Balance]).ToList();
        return new ReportTable("Supplier ageing", "Now (days after the due date)",
            [Text("Supplier"), Text("Code"), Money("Not due"), Money("1–30 days late"), Money("31–60"), Money("61–90"), Money("Over 90"), Money("Paid in advance"), Money("Balance")],
            rows, SalesReports.Sum(rows, $"{rows.Count} suppliers", 2, 9, 9));
    }

    public static ReportTable CustomerAgeing(IReadOnlyList<CustomerAgeingRow> ageing)
    {
        var rows = ageing.Where(a => a.Owed != 0 || a.Advance != 0).OrderByDescending(a => a.Older).ThenByDescending(a => a.Owed).Select(a => (object?[])
            [a.Name, a.Code, a.Phone, a.Days30, a.Days60, a.Days90, a.Older, a.Owed, a.Advance]).ToList();
        return new ReportTable("Customer ageing", "Now (days since the goods were bought)",
            [Text("Customer"), Text("Customer ID"), Text("Phone"), Money("Up to 30 days"), Money("31–60"), Money("61–90"), Money("Over 90"), Money("Owed"), Money("Credit in hand")],
            rows, SalesReports.Sum(rows, $"{rows.Count} customers", 3, 9, 9), "Payments settle the oldest purchases first.");
    }
}
