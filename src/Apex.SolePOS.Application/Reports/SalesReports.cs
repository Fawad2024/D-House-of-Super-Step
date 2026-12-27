using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Dashboard;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Sales;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Reports;

internal enum SalesStep
{
    Day = 0,
    Week = 1,
    Month = 2,
    Year = 3,
}

/// <summary>
/// The sales reports. Sales are after discounts and without sales tax, as on the dashboard and in the accounts; returns
/// are taken off on the day they came back. Grouping and summing is done by the database; only the totals come back.
/// </summary>
internal static class SalesReports
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private const string SalesNote = "Sales are after discounts and without sales tax. Returns are taken off on the day the goods came back.";

    private static ReportColumn Text(string name) => new(name);
    private static ReportColumn Count(string name) => new(name, ReportColumnKind.Number);
    private static ReportColumn Money(string name) => new(name, ReportColumnKind.Money);

    private static string Period(DateOnly from, DateOnly to) =>
        from == to ? from.ToString("dd-MMM-yyyy", Invariant) : $"{from.ToString("dd-MMM-yyyy", Invariant)} to {to.ToString("dd-MMM-yyyy", Invariant)}";

    private static IQueryable<Sale> Sales(IAppDbContext db, DashboardScope scope, DateOnly from, DateOnly to) =>
        db.Sales.AsNoTracking().InBranches(scope.BranchIds).Where(s => s.Status == DocumentStatus.Posted && s.BusinessDate >= @from && s.BusinessDate <= to);

    private static IQueryable<SaleReturn> Returns(IAppDbContext db, DashboardScope scope, DateOnly from, DateOnly to) =>
        db.SaleReturns.AsNoTracking().InBranches(scope.BranchIds).Where(r => r.Status == DocumentStatus.Posted && r.BusinessDate >= @from && r.BusinessDate <= to);

    // ------------------------------------------------------------------ by period

    public static async Task<ReportTable> PeriodsAsync(IAppDbContext db, DashboardScope scope, DateOnly from, DateOnly to, SalesStep step, CancellationToken cancellationToken)
    {
        var sales = Sales(db, scope, @from, to);
        var bills = await sales.GroupBy(s => s.BusinessDate).Select(g => new { Day = g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Day, g => g.Count, cancellationToken);
        var sold = await (
            from l in db.SaleLines.AsNoTracking()
            join s in sales on l.SaleId equals s.Id
            group l by s.BusinessDate into g
            select new { Day = g.Key, Pieces = g.Sum(l => l.Quantity), Amount = g.Sum(l => l.NetAmount), Tax = g.Sum(l => l.TaxAmount) }).ToDictionaryAsync(g => g.Day, cancellationToken);
        var returns = Returns(db, scope, @from, to);
        var back = await (
            from l in db.SaleReturnLines.AsNoTracking()
            join r in returns on l.SaleReturnId equals r.Id
            group l by r.BusinessDate into g
            select new { Day = g.Key, Pieces = g.Sum(l => l.Quantity), Amount = g.Sum(l => l.RefundAmount), Tax = g.Sum(l => l.TaxAmount) }).ToDictionaryAsync(g => g.Day, cancellationToken);

        var rows = new List<object?[]>();
        foreach (var (start, end, label) in Buckets(from, to, step))
        {
            int count = 0, pieces = 0, returned = 0;
            decimal amount = 0, tax = 0, backAmount = 0, backTax = 0;
            for (var day = start; day <= end; day = day.AddDays(1))
            {
                count += bills.GetValueOrDefault(day);
                if (sold.TryGetValue(day, out var s))
                {
                    (pieces, amount, tax) = (pieces + s.Pieces, amount + s.Amount - s.Tax, tax + s.Tax);
                }

                if (back.TryGetValue(day, out var b))
                {
                    (returned, backAmount, backTax) = (returned + b.Pieces, backAmount + b.Amount - b.Tax, backTax + b.Tax);
                }
            }

            rows.Add([label, count, pieces, amount, returned, backAmount, amount - backAmount, tax - backTax, amount - backAmount + tax - backTax]);
        }

        var name = step switch { SalesStep.Day => "Daily sales", SalesStep.Week => "Weekly sales", SalesStep.Month => "Monthly sales", _ => "Annual sales" };
        return new ReportTable(name, Period(from, to),
            [Text(step switch { SalesStep.Day => "Day", SalesStep.Week => "Week", SalesStep.Month => "Month", _ => "Year" }), Count("Bills"), Count("Pieces sold"), Money("Sales"),
                Count("Pieces returned"), Money("Returns"), Money("Net sales"), Money("Sales tax"), Money("Net with tax")],
            rows, Sum(rows, "Total", 1, 9, 9), SalesNote + " Weeks start on Monday.");
    }

    /// <summary>The days, weeks (from Monday), months or years of the period; the first and last are cut to the period.</summary>
    internal static List<(DateOnly Start, DateOnly End, string Label)> Buckets(DateOnly from, DateOnly to, SalesStep step)
    {
        var result = new List<(DateOnly, DateOnly, string)>();
        var start = from;
        while (start <= to)
        {
            var end = step switch
            {
                SalesStep.Day => start,
                SalesStep.Week => start.AddDays(6 - (((int)start.DayOfWeek + 6) % 7)),
                SalesStep.Month => new DateOnly(start.Year, start.Month, 1).AddMonths(1).AddDays(-1),
                _ => new DateOnly(start.Year, 12, 31),
            };
            end = end > to ? to : end;
            var label = step switch
            {
                SalesStep.Day => start.ToString("ddd dd-MMM-yyyy", Invariant),
                SalesStep.Week => $"{start.ToString("dd-MMM", Invariant)} – {end.ToString("dd-MMM-yyyy", Invariant)}",
                SalesStep.Month => start.ToString("MMMM yyyy", Invariant),
                _ => start.Year.ToString(Invariant),
            };
            result.Add((start, end, label));
            start = end.AddDays(1);
        }

        return result;
    }

    // ------------------------------------------------------------------ bills

    public static async Task<ReportTable> InvoicesAsync(IAppDbContext db, DashboardScope scope, DateOnly from, DateOnly to, DisplayTimeZone timeZone,
        CancellationToken cancellationToken)
    {
        var bills = await Sales(db, scope, @from, to).OrderBy(s => s.PostedAtUtc).ThenBy(s => s.Number).Take(ReportCenterService.MaxRows + 1)
            .Select(s => new
            {
                s.Number, s.PostedAtUtc, s.CustomerId, s.CashierUserId, s.SalespersonEmployeeId, s.LineDiscountTotal, s.BillDiscount, s.TaxTotal, s.GrandTotal,
                Pieces = db.SaleLines.Where(l => l.SaleId == s.Id).Sum(l => l.Quantity),
            }).ToListAsync(cancellationToken);
        var more = Cut(bills);
        var names = await Names.LoadAsync(db, bills.Select(b => b.CustomerId), bills.Select(b => (Guid?)b.CashierUserId), bills.Select(b => b.SalespersonEmployeeId),
            cancellationToken);
        var rows = bills.Select(b => (object?[])
        [
            b.Number, Local(timeZone, b.PostedAtUtc), names.Customer(b.CustomerId), names.User(b.CashierUserId), names.Employee(b.SalespersonEmployeeId), b.Pieces,
            b.LineDiscountTotal + b.BillDiscount, b.TaxTotal, b.GrandTotal, // offers are part of the first, the membership discount of the second
        ]).ToList();
        return new ReportTable("Invoice-wise sales", Period(from, to),
            [Text("Bill"), new("Date and time", ReportColumnKind.DateTime), Text("Customer"), Text("Cashier"), Text("Salesperson"), Count("Pieces"), Money("Discount"),
                Money("Sales tax"), Money("Bill total")],
            rows, Sum(rows, $"{rows.Count} bills", 5, 9, 9),
            Join("Bill totals include sales tax. Returns are in the return and exchange report.", more));
    }

    // ------------------------------------------------------------------ items

    public static async Task<ReportTable> ItemsAsync(IAppDbContext db, DashboardScope scope, DateOnly from, DateOnly to, ItemFilter filter, ReportDefinition definition,
        CancellationToken cancellationToken)
    {
        var article = filter.NormalizedArticle;
        var category = filter.CategoryId;
        var sold = await (
            from l in db.SaleLines.AsNoTracking()
            join s in Sales(db, scope, @from, to) on l.SaleId equals s.Id
            join v in db.ProductVariants.IgnoreQueryFilters() on l.ProductVariantId equals v.Id
            join p in db.Products.IgnoreQueryFilters() on v.ProductId equals p.Id
            where (article == null || p.NormalizedArticleNumber == article) && (category == null || p.CategoryId == category)
            group l by l.ProductVariantId into g
            select new { Id = g.Key, Pieces = g.Sum(l => l.Quantity), Amount = g.Sum(l => l.NetAmount), Tax = g.Sum(l => l.TaxAmount) }).ToListAsync(cancellationToken);
        var back = await (
            from l in db.SaleReturnLines.AsNoTracking()
            join r in Returns(db, scope, @from, to) on l.SaleReturnId equals r.Id
            join v in db.ProductVariants.IgnoreQueryFilters() on l.ProductVariantId equals v.Id
            join p in db.Products.IgnoreQueryFilters() on v.ProductId equals p.Id
            where (article == null || p.NormalizedArticleNumber == article) && (category == null || p.CategoryId == category)
            group l by l.ProductVariantId into g
            select new { Id = g.Key, Pieces = g.Sum(l => l.Quantity), Amount = g.Sum(l => l.RefundAmount), Tax = g.Sum(l => l.TaxAmount) }).ToListAsync(cancellationToken);
        var items = await ItemInfo.LoadAsync(db, [.. sold.Select(s => s.Id).Union(back.Select(b => b.Id))], cancellationToken);

        var lines = sold.Select(s => (Item: items[s.Id], Sold: s.Pieces, Back: 0, Amount: s.Amount - s.Tax, BackAmount: 0m))
            .Concat(back.Select(b => (Item: items[b.Id], Sold: 0, Back: b.Pieces, Amount: 0m, BackAmount: b.Amount - b.Tax))).ToList();

        // The key columns of each report, then the same figures.
        (Func<ItemInfo, object?[]> Key, ReportColumn[] Columns) shape = definition.Id switch
        {
            ReportId.ArticleSales => (i => [i.Article, i.Name, i.Category, i.Brand], [Text("Article"), Text("Name"), Text("Category"), Text("Brand")]),
            ReportId.ProductSales => (i => [i.Article, i.Name, i.Colour, i.Size, i.Sku], [Text("Article"), Text("Name"), Text("Colour"), Text("Size"), Text("SKU")]),
            ReportId.SizeSales => (i => [i.Size ?? "No size"], [Text("Size")]),
            ReportId.ColourSales => (i => [i.Colour ?? "No colour"], [Text("Colour")]),
            ReportId.CategorySales => (i => [i.Category], [Text("Category")]),
            _ => (i => [i.Brand ?? "No brand"], [Text("Brand")]),
        };
        var total = lines.Sum(l => l.Amount - l.BackAmount);
        var rows = lines.GroupBy(l => string.Join('\u001f', shape.Key(l.Item).Select(k => k?.ToString())))
            .Select(g =>
            {
                var first = g.First().Item;
                var (pieces, back, amount, backAmount) = (g.Sum(l => l.Sold), g.Sum(l => l.Back), g.Sum(l => l.Amount), g.Sum(l => l.BackAmount));
                return (Order: (definition.Id == ReportId.SizeSales ? first.SizeOrder : 0, -(amount - backAmount)),
                    Row: (object?[])[.. shape.Key(first), pieces, back, pieces - back, amount, backAmount, amount - backAmount,
                        total == 0 ? null : Domain.Common.Money.Round((amount - backAmount) * 100m / total)]);
            })
            .OrderBy(r => r.Order.Item1).ThenBy(r => r.Order.Item2).Select(r => r.Row).ToList();
        var keys = shape.Columns.Length;
        List<ReportColumn> columns = [.. shape.Columns, Count("Sold"), Count("Returned"), Count("Net pieces"), Money("Sales"), Money("Returns"), Money("Net sales"),
            new("Share", ReportColumnKind.Percent)];
        var totals = Sum(rows, $"{rows.Count} {(rows.Count == 1 ? "line" : "lines")}", keys, keys + 6, columns.Count);
        totals[^1] = total == 0 ? null : 100m;
        return new ReportTable(definition.Name, Period(from, to), columns, rows, totals, SalesNote);
    }

    // ------------------------------------------------------------------ people

    public static async Task<ReportTable> CashiersAsync(IAppDbContext db, DashboardScope scope, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var sales = Sales(db, scope, @from, to);
        var bills = await sales.GroupBy(s => s.CashierUserId).Select(g => new { Id = g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Id, g => g.Count, cancellationToken);
        var sold = await (
            from l in db.SaleLines.AsNoTracking()
            join s in sales on l.SaleId equals s.Id
            group l by s.CashierUserId into g
            select new { Id = g.Key, Pieces = g.Sum(l => l.Quantity), Amount = g.Sum(l => l.NetAmount), Tax = g.Sum(l => l.TaxAmount) }).ToDictionaryAsync(g => g.Id, cancellationToken);
        var returns = Returns(db, scope, @from, to);
        var returnCount = await returns.GroupBy(r => r.CashierUserId).Select(g => new { Id = g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Id, g => g.Count, cancellationToken);
        var back = await (
            from l in db.SaleReturnLines.AsNoTracking()
            join r in returns on l.SaleReturnId equals r.Id
            group l by r.CashierUserId into g
            select new { Id = g.Key, Amount = g.Sum(l => l.RefundAmount), Tax = g.Sum(l => l.TaxAmount) }).ToDictionaryAsync(g => g.Id, cancellationToken);
        var ids = bills.Keys.Union(returnCount.Keys).ToList();
        var names = await Names.LoadAsync(db, [], ids.Select(i => (Guid?)i), [], cancellationToken);
        var rows = ids.Select(id =>
        {
            var s = sold.GetValueOrDefault(id);
            var b = back.GetValueOrDefault(id);
            var (amount, backAmount) = (s is null ? 0m : s.Amount - s.Tax, b is null ? 0m : b.Amount - b.Tax);
            return (object?[])[names.User(id), bills.GetValueOrDefault(id), s?.Pieces ?? 0, amount, returnCount.GetValueOrDefault(id), backAmount, amount - backAmount,
                bills.GetValueOrDefault(id) == 0 ? null : Domain.Common.Money.Round(amount / bills[id])];
        }).OrderByDescending(r => (decimal)r[6]!).ToList();
        var totals = Sum(rows, "Total", 1, 7, 8);
        var allBills = bills.Values.Sum();
        totals[7] = allBills == 0 ? null : Domain.Common.Money.Round((decimal)totals[3]! / allBills);
        return new ReportTable("Cashier-wise sales", Period(from, to),
            [Text("Cashier"), Count("Bills"), Count("Pieces"), Money("Sales"), Count("Returns taken"), Money("Returned"), Money("Net sales"), Money("Average bill")],
            rows, totals, SalesNote + " A return counts for the person who took it back.");
    }

    public static async Task<ReportTable> EmployeesAsync(IAppDbContext db, DashboardScope scope, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var sales = Sales(db, scope, @from, to);
        var bills = await sales.GroupBy(s => s.SalespersonEmployeeId).Select(g => new { Id = g.Key, Count = g.Count() }).ToListAsync(cancellationToken);
        var sold = await (
            from l in db.SaleLines.AsNoTracking()
            join s in sales on l.SaleId equals s.Id
            group l by s.SalespersonEmployeeId into g
            select new { Id = g.Key, Pieces = g.Sum(l => l.Quantity), Amount = g.Sum(l => l.NetAmount), Tax = g.Sum(l => l.TaxAmount) }).ToListAsync(cancellationToken);
        var back = await (
            from l in db.SaleReturnLines.AsNoTracking()
            join r in Returns(db, scope, @from, to) on l.SaleReturnId equals r.Id
            join s in db.Sales.AsNoTracking() on r.OriginalSaleId equals s.Id
            group l by s.SalespersonEmployeeId into g
            select new { Id = g.Key, Pieces = g.Sum(l => l.Quantity), Amount = g.Sum(l => l.RefundAmount), Tax = g.Sum(l => l.TaxAmount) }).ToListAsync(cancellationToken);
        var ids = bills.Select(b => b.Id).Union(back.Select(b => b.Id)).ToList();
        var names = await Names.LoadAsync(db, [], [], ids, cancellationToken);
        var rows = ids.Select(id =>
        {
            var s = sold.FirstOrDefault(x => x.Id == id);
            var b = back.FirstOrDefault(x => x.Id == id);
            var (amount, backAmount) = (s is null ? 0m : s.Amount - s.Tax, b is null ? 0m : b.Amount - b.Tax);
            return (object?[])[id is null ? "No salesperson chosen" : names.Employee(id), id is null ? null : names.EmployeeCode(id), bills.FirstOrDefault(x => x.Id == id)?.Count ?? 0,
                (s?.Pieces ?? 0) - (b?.Pieces ?? 0), amount, backAmount, amount - backAmount];
        }).OrderBy(r => r[1] is null ? 1 : 0).ThenByDescending(r => (decimal)r[6]!).ToList();
        return new ReportTable("Employee-wise sales", Period(from, to),
            [Text("Employee"), Text("Code"), Count("Bills"), Count("Net pieces"), Money("Sales"), Money("Returned"), Money("Net sales")],
            rows, Sum(rows, "Total", 2, 7, 7), SalesNote + " Returned goods are taken off the person who sold them.");
    }

    // ------------------------------------------------------------------ money

    public static async Task<ReportTable> PaymentsAsync(IAppDbContext db, DashboardScope scope, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var sales = Sales(db, scope, @from, to);
        var paid = await (
            from p in db.SalePayments.AsNoTracking()
            join s in sales on p.SaleId equals s.Id
            where p.Kind != PaymentKind.ExchangeCredit
            group p by new { p.PaymentMethodId, p.Kind } into g
            select new { g.Key.PaymentMethodId, g.Key.Kind, Count = g.Count(), Amount = g.Sum(p => p.Amount) }).ToListAsync(cancellationToken);
        var change = await sales.SumAsync(s => s.ChangeGiven, cancellationToken);
        var points = await Returns(db, scope, @from, to).Where(r => r.PointsBackValue != 0m).GroupBy(r => 1)
            .Select(g => new { Count = g.Count(), Amount = g.Sum(r => r.PointsBackValue) }).FirstOrDefaultAsync(cancellationToken);
        var refunds = await Returns(db, scope, @from, to).Where(r => r.RefundMethod != RefundMethod.Exchange && r.RefundPaid != 0m)
            .GroupBy(r => new { r.RefundMethod, r.RefundPaymentMethodId })
            .Select(g => new { g.Key.RefundMethod, g.Key.RefundPaymentMethodId, Count = g.Count(), Amount = g.Sum(r => r.RefundPaid) }).ToListAsync(cancellationToken);
        var methods = await db.PaymentMethods.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.Name, cancellationToken);

        var lines = new Dictionary<string, (int Count, decimal In, int Refunds, decimal Out)>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, int count, decimal received, int refundCount, decimal refunded)
        {
            var old = lines.GetValueOrDefault(name);
            lines[name] = (old.Count + count, old.In + received, old.Refunds + refundCount, old.Out + refunded);
        }

        foreach (var p in paid)
        {
            Add(p.PaymentMethodId is { } id ? methods.GetValueOrDefault(id) ?? "Other" : KindName(p.Kind), p.Count, p.Kind == PaymentKind.Cash ? p.Amount - change : p.Amount, 0, 0);
            change = p.Kind == PaymentKind.Cash ? 0 : change;
        }

        if (change != 0)
        {
            Add("Cash", 0, -change, 0, 0); // change of bills paid by card or wallet with cash added
        }

        foreach (var r in refunds)
        {
            Add(r.RefundPaymentMethodId is { } id ? methods.GetValueOrDefault(id) ?? "Other" : r.RefundMethod switch
            {
                RefundMethod.Cash => "Cash",
                RefundMethod.StoreCredit => "Customer account",
                _ => "Card or bank",
            }, 0, 0, r.Count, r.Amount);
        }

        if (points is not null)
        {
            var name = await db.PaymentMethods.IgnoreQueryFilters().Where(m => m.Kind == PaymentKind.LoyaltyPoints).Select(m => m.Name).FirstOrDefaultAsync(cancellationToken);
            Add(name ?? KindName(PaymentKind.LoyaltyPoints), 0, 0, points.Count, points.Amount); // paid with points, so given back as points
        }

        var rows = lines.OrderByDescending(l => l.Value.In).Select(l => (object?[])[l.Key, l.Value.Count, l.Value.In, l.Value.Refunds, l.Value.Out, l.Value.In - l.Value.Out])
            .ToList();
        return new ReportTable("Payment method report", Period(from, to),
            [Text("Way of paying"), Count("Payments"), Money("Received"), Count("Refunds"), Money("Paid back"), Money("Net")],
            rows, Sum(rows, "Total", 1, 6, 6),
            "Cash received is what was kept after change. Customer credit is still to be paid by the customer. Goods given back in an exchange are not money and are not shown. "
            + "Amounts include sales tax.");
    }

    public static async Task<ReportTable> DiscountsAsync(IAppDbContext db, DashboardScope scope, DateOnly from, DateOnly to, DisplayTimeZone timeZone,
        CancellationToken cancellationToken)
    {
        var bills = await Sales(db, scope, @from, to)
            .Where(s => s.LineDiscountTotal != 0 || s.BillDiscount != 0)
            .OrderBy(s => s.PostedAtUtc).Take(ReportCenterService.MaxRows + 1)
            .Select(s => new { s.Number, s.PostedAtUtc, s.CustomerId, s.CashierUserId, s.LineDiscountTotal, s.PromotionDiscount, s.BillDiscount, s.MembershipDiscount, s.GrandTotal })
            .ToListAsync(cancellationToken);
        var more = Cut(bills);
        var names = await Names.LoadAsync(db, bills.Select(b => b.CustomerId), bills.Select(b => (Guid?)b.CashierUserId), [], cancellationToken);

        // Offers are part of the discount on the items, and the membership discount is part of the discount on the bill.
        var rows = bills.Select(b => (object?[])
        [
            b.Number, Local(timeZone, b.PostedAtUtc), names.Customer(b.CustomerId), names.User(b.CashierUserId), b.LineDiscountTotal - b.PromotionDiscount, b.PromotionDiscount,
            b.BillDiscount - b.MembershipDiscount, b.MembershipDiscount, b.LineDiscountTotal + b.BillDiscount, b.GrandTotal,
        ]).ToList();
        return new ReportTable("Discount report", Period(from, to),
            [Text("Bill"), new("Date and time", ReportColumnKind.DateTime), Text("Customer"), Text("Cashier"), Money("On items"), Money("Offers"), Money("On the bill"),
                Money("Membership"), Money("Total discount"), Money("Bill total")],
            rows, Sum(rows, $"{rows.Count} bills", 4, 10, 10), Join("Only bills with a discount. On items and on the bill: given by the cashier.", more));
    }

    public static async Task<ReportTable> ReturnsAsync(IAppDbContext db, DashboardScope scope, DateOnly from, DateOnly to, DisplayTimeZone timeZone,
        CancellationToken cancellationToken)
    {
        var returns = await (
            from r in Returns(db, scope, @from, to)
            join s in db.Sales.AsNoTracking() on r.OriginalSaleId equals s.Id
            orderby r.PostedAtUtc
            select new
            {
                r.Id, r.Number, r.PostedAtUtc, Original = s.Number, r.CustomerId, r.CashierUserId, r.RefundTotal, r.ExchangeCredit, r.PointsBackValue, r.RefundPaid, r.RefundMethod, r.Reason,
                Pieces = db.SaleReturnLines.Where(l => l.SaleReturnId == r.Id).Sum(l => l.Quantity),
                NewBill = (from e in db.Exchanges where e.SaleReturnId == r.Id join n in db.Sales on e.NewSaleId equals n.Id select n.Number).FirstOrDefault(),
            }).Take(ReportCenterService.MaxRows + 1).ToListAsync(cancellationToken);
        var more = Cut(returns);
        var names = await Names.LoadAsync(db, returns.Select(r => r.CustomerId), returns.Select(r => (Guid?)r.CashierUserId), [], cancellationToken);
        var rows = returns.Select(r => (object?[])
        [
            r.Number, Local(timeZone, r.PostedAtUtc), r.Original, r.NewBill is null ? "Return" : "Exchange", names.Customer(r.CustomerId), names.User(r.CashierUserId), r.Pieces,
            r.RefundTotal, r.ExchangeCredit, r.PointsBackValue, r.RefundPaid, r.RefundMethod switch
            {
                _ when r.RefundPaid == 0 && r.ExchangeCredit == 0 && r.PointsBackValue > 0 => "Loyalty points",
                RefundMethod.Cash => "Cash",
                RefundMethod.OriginalPayment => "Card or bank",
                RefundMethod.StoreCredit => "Customer account",
                _ => "New items",
            },
            r.NewBill, r.Reason,
        ]).ToList();
        return new ReportTable("Return and exchange report", Period(from, to),
            [Text("Return"), new("Date and time", ReportColumnKind.DateTime), Text("Original bill"), Text("Kind"), Text("Customer"), Text("Taken back by"), Count("Pieces"),
                Money("Value returned"), Money("Used for new items"), Money("Points given back"), Money("Paid back"), Text("Paid back by"), Text("New bill"), Text("Reason")],
            rows, Sum(rows, $"{rows.Count} returns", 6, 11, 14), Join("Amounts include sales tax.", more));
    }

    /// <summary>
    /// Sales tax by tax group and rate: taxable sales, tax charged, returns and the tax given back, and the net. Exempt
    /// items and items without a tax group are shown on their own rows, so every rupee of sales is accounted for.
    /// </summary>
    public static async Task<ReportTable> TaxAsync(IAppDbContext db, DashboardScope scope, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var sold = await (
            from l in db.SaleLines.AsNoTracking()
            join s in Sales(db, scope, @from, to) on l.SaleId equals s.Id
            group l by new { l.TaxCategoryId, l.TaxRatePercent, l.TaxExempt } into g
            select new { g.Key.TaxCategoryId, Rate = g.Key.TaxRatePercent, Exempt = g.Key.TaxExempt, Amount = g.Sum(l => l.NetAmount), Tax = g.Sum(l => l.TaxAmount) })
            .ToListAsync(cancellationToken);
        var back = await (
            from l in db.SaleReturnLines.AsNoTracking()
            join r in Returns(db, scope, @from, to) on l.SaleReturnId equals r.Id
            join o in db.SaleLines.AsNoTracking() on l.OriginalSaleLineId equals o.Id
            group l by new { o.TaxCategoryId, o.TaxRatePercent, o.TaxExempt } into g
            select new { g.Key.TaxCategoryId, Rate = g.Key.TaxRatePercent, Exempt = g.Key.TaxExempt, Amount = g.Sum(l => l.RefundAmount), Tax = g.Sum(l => l.TaxAmount) })
            .ToListAsync(cancellationToken);
        var groupNames = await db.TaxCategories.AsNoTracking().IgnoreQueryFilters().ToDictionaryAsync(t => t.Id, t => t.Name, cancellationToken);
        var keys = sold.Select(s => (s.TaxCategoryId, s.Rate, s.Exempt)).Union(back.Select(b => (b.TaxCategoryId, b.Rate, b.Exempt))).ToList();
        var rows = keys
            .Select(key =>
            {
                var s = sold.FirstOrDefault(x => (x.TaxCategoryId, x.Rate, x.Exempt) == key);
                var b = back.FirstOrDefault(x => (x.TaxCategoryId, x.Rate, x.Exempt) == key);
                var name = key.TaxCategoryId is { } id ? groupNames.GetValueOrDefault(id) ?? "Removed group" : "No tax group";
                var kind = key.Exempt ? "Exempt" : key.TaxCategoryId is null ? "Not taxed" : key.Rate == 0 ? "Zero rate" : "Taxable";
                var (value, tax, valueBack, taxBack) = (s is null ? 0m : s.Amount - s.Tax, s?.Tax ?? 0m, b is null ? 0m : b.Amount - b.Tax, b?.Tax ?? 0m);
                return (Order: (key.Exempt ? 2 : key.TaxCategoryId is null ? 3 : 1, name, key.Rate),
                    Row: (object?[])[name, kind, key.Rate, value, tax, valueBack, taxBack, value - valueBack, tax - taxBack]);
            })
            .OrderBy(r => r.Order.Item1).ThenBy(r => r.Order.name, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Order.Rate)
            .Select(r => r.Row).ToList();
        var totals = Sum(rows, "Total", 3, 9, 9);
        totals[0] = "Total";
        return new ReportTable("Tax report", Period(from, to),
            [Text("Tax group"), Text("Kind"), new("Tax rate", ReportColumnKind.Percent), Money("Sales before tax"), Money("Tax on sales"), Money("Returns before tax"),
                Money("Tax given back"), Money("Net sales before tax"), Money("Net tax")],
            rows, totals,
            "Each sale keeps the tax group, rate and price basis of its day. Returns give back the tax of the original bill. Net tax is what is due to the tax office before "
            + "any adjustment the accountant makes. Exempt items and items without a tax group carry no tax.");
    }

    public static async Task<ReportTable> CreditSalesAsync(IAppDbContext db, DashboardScope scope, DateOnly from, DateOnly to, DisplayTimeZone timeZone,
        CancellationToken cancellationToken)
    {
        var bills = await (
            from p in db.SalePayments.AsNoTracking()
            join s in Sales(db, scope, @from, to) on p.SaleId equals s.Id
            where p.Kind == PaymentKind.CustomerAccount
            group p by new { s.Id, s.Number, s.PostedAtUtc, s.CustomerId, s.CashierUserId, s.GrandTotal } into g
            orderby g.Key.PostedAtUtc
            select new { g.Key.Number, g.Key.PostedAtUtc, g.Key.CustomerId, g.Key.CashierUserId, g.Key.GrandTotal, OnAccount = g.Sum(p => p.Amount) })
            .Take(ReportCenterService.MaxRows + 1).ToListAsync(cancellationToken);
        var more = Cut(bills);
        var names = await Names.LoadAsync(db, bills.Select(b => b.CustomerId), bills.Select(b => (Guid?)b.CashierUserId), [], cancellationToken);
        var rows = bills.Select(b => (object?[])[b.Number, Local(timeZone, b.PostedAtUtc), names.Customer(b.CustomerId), names.User(b.CashierUserId), b.GrandTotal, b.OnAccount,
            b.GrandTotal - b.OnAccount]).ToList();
        return new ReportTable("Credit sale report", Period(from, to),
            [Text("Bill"), new("Date and time", ReportColumnKind.DateTime), Text("Customer"), Text("Cashier"), Money("Bill total"), Money("On account"), Money("Paid at the counter")],
            rows, Sum(rows, $"{rows.Count} bills", 4, 7, 7), Join("What customers paid back later is in the customer ledger.", more));
    }

    // ------------------------------------------------------------------ helpers

    private static string KindName(PaymentKind kind) => kind switch
    {
        PaymentKind.Cash => "Cash",
        PaymentKind.Card => "Card",
        PaymentKind.BankTransfer => "Bank transfer",
        PaymentKind.MobileWallet => "Mobile wallet",
        PaymentKind.GiftCard => "Gift card",
        PaymentKind.CustomerAccount => "Customer account",
        PaymentKind.LoyaltyPoints => "Loyalty points",
        PaymentKind.StoreCredit => "Store credit",
        _ => "Other",
    };

    internal static DateTime? Local(DisplayTimeZone timeZone, DateTime? utc) => utc is { } value ? timeZone.ToLocal(value) : null;

    /// <summary>Keeps <see cref="ReportCenterService.MaxRows"/> rows and says so when there were more.</summary>
    internal static string? Cut<T>(List<T> rows)
    {
        if (rows.Count <= ReportCenterService.MaxRows)
        {
            return null;
        }

        rows.RemoveAt(rows.Count - 1);
        return $"Only the first {ReportCenterService.MaxRows:N0} rows are shown: choose fewer days.";
    }

    internal static string? Join(string? note, string? more) => more is null ? note : $"{note} {more}";

    /// <summary>A total row: the label, then the sum of the columns from <paramref name="first"/> up to (not including) <paramref name="end"/>.</summary>
    internal static object?[] Sum(IReadOnlyList<object?[]> rows, string label, int first, int end, int width)
    {
        var totals = new object?[width];
        totals[0] = label;
        for (var c = first; c < end; c++)
        {
            var numbers = rows.Select(r => r[c]).ToList();
            totals[c] = numbers.Count > 0 && numbers.All(n => n is null or int) ? numbers.Sum(n => (int?)n ?? 0) : numbers.Sum(n => n switch { int i => i, decimal d => d, _ => 0m });
        }

        return totals;
    }
}

/// <summary>The names of customers, users and employees of a report, read once.</summary>
internal sealed class Names
{
    private Dictionary<Guid, string> _customers = [];
    private Dictionary<Guid, string> _users = [];
    private Dictionary<Guid, (string Name, string Code)> _employees = [];

    public static async Task<Names> LoadAsync(IAppDbContext db, IEnumerable<Guid?> customers, IEnumerable<Guid?> users, IEnumerable<Guid?> employees,
        CancellationToken cancellationToken)
    {
        var (c, u, e) = (customers.OfType<Guid>().Distinct().ToList(), users.OfType<Guid>().Distinct().ToList(), employees.OfType<Guid>().Distinct().ToList());
        return new Names
        {
            _customers = c.Count == 0 ? [] : await db.Customers.IgnoreQueryFilters().AsNoTracking().Where(x => c.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, cancellationToken),
            _users = u.Count == 0 ? [] : await db.Users.IgnoreQueryFilters().AsNoTracking().Where(x => u.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.DisplayName, cancellationToken),
            _employees = e.Count == 0 ? [] : await db.Employees.IgnoreQueryFilters().AsNoTracking().Where(x => e.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => (x.FullName, x.Code), cancellationToken),
        };
    }

    public string Customer(Guid? id) => id is { } value ? _customers.GetValueOrDefault(value) ?? "?" : "Walk-in customer";
    public string User(Guid? id) => id is { } value ? _users.GetValueOrDefault(value) ?? "?" : string.Empty;
    public string? Employee(Guid? id) => id is { } value ? _employees.TryGetValue(value, out var e) ? e.Name : "?" : null;
    public string? EmployeeCode(Guid? id) => id is { } value && _employees.TryGetValue(value, out var e) ? e.Code : null;
}

/// <summary>What the reports show of one size and colour of an article.</summary>
internal sealed record ItemInfo(Guid VariantId, Guid ProductId, string Article, string Name, string Category, string? Brand, string? Colour, string? Size, int SizeOrder,
    string Sku)
{
    public string Item => string.Join(" / ", new[] { Colour, Size }.Where(p => !string.IsNullOrEmpty(p))) is { Length: > 0 } text ? text : "Standard";

    public static async Task<Dictionary<Guid, ItemInfo>> LoadAsync(IAppDbContext db, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        if (variantIds.Count == 0)
        {
            return [];
        }

        var ids = variantIds.ToList();
        var rows = await (
            from v in db.ProductVariants.IgnoreQueryFilters().AsNoTracking()
            join p in db.Products.IgnoreQueryFilters() on v.ProductId equals p.Id
            join c in db.Categories.IgnoreQueryFilters() on p.CategoryId equals c.Id
            where ids.Contains(v.Id)
            select new { v.Id, v.ProductId, p.ArticleNumber, p.Name, Category = c.Name, p.BrandId, v.ColourId, v.SizeId, v.Sku }).ToListAsync(cancellationToken);
        var brands = await db.Brands.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(b => b.Id, b => b.Name, cancellationToken);
        var colours = await db.Colours.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);
        var sizes = await db.Sizes.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(s => s.Id, s => (s.Label, s.SortOrder), cancellationToken);
        return rows.ToDictionary(r => r.Id, r => new ItemInfo(r.Id, r.ProductId, r.ArticleNumber, r.Name, r.Category,
            r.BrandId is { } b ? brands.GetValueOrDefault(b) : null, r.ColourId is { } c ? colours.GetValueOrDefault(c) : null,
            r.SizeId is { } s && sizes.TryGetValue(s, out var size) ? size.Label : null, r.SizeId is { } t && sizes.TryGetValue(t, out var order) ? order.SortOrder : int.MaxValue,
            r.Sku));
    }
}
