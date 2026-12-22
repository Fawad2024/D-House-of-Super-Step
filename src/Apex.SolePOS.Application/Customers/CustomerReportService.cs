using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Customers;
using Apex.SolePOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Customers;

public enum CustomerReportKind
{
    /// <summary>Every change of what one customer owes.</summary>
    Ledger = 0,
    Outstanding = 1,
    Purchases = 2,
    LoyaltySummary = 3,
    LoyaltyTransactions = 4,
}

/// <param name="NeedsCustomer">The report is about one customer.</param>
/// <param name="CanFilterCustomer">One customer can be chosen, or all.</param>
/// <param name="HasPeriod">False for a report about how things are now.</param>
public sealed record CustomerReportInfo(CustomerReportKind Kind, string Name, string Description, bool HasPeriod, bool NeedsCustomer = false, bool CanFilterCustomer = false)
{
    public override string ToString() => Name;
}

/// <summary>The operations of <see cref="CustomerReportService"/>; in network mode the desktop reaches them through the API.</summary>
public interface ICustomerReportService
{
    Task<ReportTable> RunAsync(CustomerReportKind kind, DateOnly from, DateOnly to, Guid? customerId = null, CancellationToken cancellationToken = default);
    Task ExportAsync(CustomerReportKind kind, DateOnly from, DateOnly to, Guid? customerId, Stream destination, CancellationToken cancellationToken = default);
}

/// <summary>Customer ledgers and loyalty reports, as tables for the screen and Excel.</summary>
public sealed class CustomerReportService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    IReportExporter exporter,
    ILogger<CustomerReportService> logger) : ICustomerReportService
{
    public const int MaxRows = 5_000;

    public static IReadOnlyList<CustomerReportInfo> Catalog { get; } =
    [
        new(CustomerReportKind.Ledger, "Customer ledger", "Everything one customer bought on credit, paid and returned, with the balance after each.", true, NeedsCustomer: true),
        new(CustomerReportKind.Outstanding, "Outstanding balances", "Who owes the shop now, for how long, and how much of their credit limit is used.", false),
        new(CustomerReportKind.Purchases, "Purchases by customer", "What each customer bought and returned, the best customers first.", true),
        new(CustomerReportKind.LoyaltySummary, "Loyalty summary", "Points each member earned, used and lost, and what is left.", true),
        new(CustomerReportKind.LoyaltyTransactions, "Loyalty history", "Every change of points, of all members or one.", true, CanFilterCustomer: true),
    ];

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(timeProvider.GetUtcNow().UtcDateTime));

    public async Task<ReportTable> RunAsync(CustomerReportKind kind, DateOnly from, DateOnly to, Guid? customerId = null, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.CustomersView);
        var info = Catalog.SingleOrDefault(c => c.Kind == kind) ?? throw new AppValidationException("Choose a report.");
        if (info.HasPeriod && to < from)
        {
            throw new AppValidationException("The end date must be on or after the start date.");
        }

        if (info.NeedsCustomer && customerId is null)
        {
            throw new AppValidationException("Choose the customer.");
        }

        await using var db = dbFactory.CreateDbContext();
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        return kind switch
        {
            CustomerReportKind.Ledger => await LedgerAsync(db, customerId!.Value, from, to, cancellationToken),
            CustomerReportKind.Outstanding => await OutstandingAsync(db, cancellationToken),
            CustomerReportKind.Purchases => await PurchasesAsync(db, organizationId, from, to, cancellationToken),
            CustomerReportKind.LoyaltySummary => await LoyaltySummaryAsync(db, organizationId, from, to, cancellationToken),
            _ => await LoyaltyTransactionsAsync(db, customerId, from, to, cancellationToken),
        };
    }

    public async Task ExportAsync(CustomerReportKind kind, DateOnly from, DateOnly to, Guid? customerId, Stream destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        userContext.Demand(Permissions.DataExport);
        var report = await RunAsync(kind, from, to, customerId, cancellationToken);
        exporter.Write(report, destination);
        logger.LogInformation("{User} exported the {Report} report ({Rows} rows)", userContext.CurrentUser?.Username, report.Title, report.Rows.Count);
    }

    private static string Period(DateOnly from, DateOnly to) => from == to ? Ledger.Day(from) : $"{Ledger.Day(from)} to {Ledger.Day(to)}";

    private static async Task<ReportTable> LedgerAsync(IAppDbContext db, Guid customerId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var customer = await db.Customers.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(c => c.Id == customerId, cancellationToken)
            ?? throw new NotFoundException("The customer no longer exists.");
        var events = await CustomerAccountService.EventsAsync(db, customerId, cancellationToken);
        var balance = events.Where(e => e.Date < from).Sum(e => e.Change);
        List<object?[]> rows = [[from, null, "Balance before", null, null, balance]];
        decimal owedMore = 0, owedLess = 0;
        foreach (var e in events.Where(e => e.Date >= from && e.Date <= to))
        {
            balance += e.Change;
            owedMore += Math.Max(e.Change, 0);
            owedLess += Math.Max(-e.Change, 0);
            rows.Add([e.Date, e.Number, e.Description, e.Change > 0 ? e.Change : null, e.Change < 0 ? -e.Change : null, balance]);
        }

        return new ReportTable("Customer ledger", $"{customer.Code} {customer.Name}, {Period(from, to)}",
            [
                new("Date", ReportColumnKind.Date), new("Number"), new("What happened"), new("Added", ReportColumnKind.Money), new("Paid or returned", ReportColumnKind.Money),
                new("Balance", ReportColumnKind.Money),
            ], rows, [null, null, "Balance at the end", owedMore, owedLess, balance],
            "A balance below zero is money the shop holds for the customer. Purchases paid at once do not change the balance and are not listed.", [0]);
    }

    private async Task<ReportTable> OutstandingAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        var rows = (await CustomerAccountService.AgeingAsync(db, Today, cancellationToken)).Where(r => r.Owed > 0).OrderByDescending(r => r.Owed).ToList();
        var ids = rows.Select(r => r.CustomerId).ToList();
        var customers = await db.Customers.IgnoreQueryFilters().AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, cancellationToken);
        return new ReportTable("Outstanding balances", $"On {Ledger.Day(Today)}",
            [
                new("Customer ID"), new("Customer"), new("Phone"), new("Up to 30 days", ReportColumnKind.Money), new("31 to 60 days", ReportColumnKind.Money),
                new("61 to 90 days", ReportColumnKind.Money), new("Older", ReportColumnKind.Money), new("Owes", ReportColumnKind.Money),
                new("Credit limit", ReportColumnKind.Money), new("Last reminder", ReportColumnKind.DateTime),
            ],
            [
                .. rows.Select(r => new object?[]
                {
                    r.Code, r.Name, r.Phone, r.Days30, r.Days60, r.Days90, r.Older, r.Owed, customers[r.CustomerId].CreditLimit,
                    customers[r.CustomerId].LastReminderAtUtc is { } at ? displayTimeZone.ToLocal(at) : null,
                }),
            ],
            ["Total", null, null, rows.Sum(r => r.Days30), rows.Sum(r => r.Days60), rows.Sum(r => r.Days90), rows.Sum(r => r.Older), rows.Sum(r => r.Owed), null, null],
            "Payments settle the oldest purchases first.");
    }

    private static async Task<ReportTable> PurchasesAsync(IAppDbContext db, Guid organizationId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var sales = await db.Sales.AsNoTracking().Where(s => s.Status == DocumentStatus.Posted && s.BusinessDate >= from && s.BusinessDate <= to)
            .Select(s => new { s.CustomerId, s.GrandTotal, s.LineDiscountTotal, s.BillDiscount, s.BusinessDate }).ToListAsync(cancellationToken);
        var returns = await (from r in db.SaleReturns.AsNoTracking()
                             join s in db.Sales on r.OriginalSaleId equals s.Id
                             where r.Status == DocumentStatus.Posted && r.BusinessDate >= @from && r.BusinessDate <= to
                             select new { s.CustomerId, r.RefundTotal }).ToListAsync(cancellationToken);
        var customers = await db.Customers.IgnoreQueryFilters().AsNoTracking().Where(c => c.OrganizationId == organizationId).ToDictionaryAsync(c => c.Id, cancellationToken);
        var back = returns.GroupBy(r => r.CustomerId ?? Guid.Empty).ToDictionary(g => g.Key, g => g.Sum(r => r.RefundTotal));
        var bought = sales.ToLookup(s => s.CustomerId ?? Guid.Empty);
        var rows = bought.Select(g => g.Key).Union(back.Keys).Select(id => new
        {
            Customer = customers.GetValueOrDefault(id),
            Count = bought[id].Count(),
            Discount = bought[id].Sum(s => s.LineDiscountTotal + s.BillDiscount),
            Bought = bought[id].Sum(s => s.GrandTotal),
            Returned = back.GetValueOrDefault(id),
            Last = bought[id].Select(s => (DateOnly?)s.BusinessDate).Max(),
        }).OrderByDescending(r => r.Customer is not null).ThenByDescending(r => r.Bought - r.Returned).ToList();
        return new ReportTable("Purchases by customer", Period(from, to),
            [
                new("Customer ID"), new("Customer"), new("Phone"), new("Kind"), new("Purchases", ReportColumnKind.Number), new("Discounts", ReportColumnKind.Money),
                new("Bought", ReportColumnKind.Money), new("Returned", ReportColumnKind.Money), new("Kept", ReportColumnKind.Money), new("Last purchase", ReportColumnKind.Date),
            ],
            [
                .. rows.Take(MaxRows).Select(r => new object?[]
                {
                    r.Customer?.Code, r.Customer?.Name ?? "Walk-in customers", r.Customer?.Phone, r.Customer is { } c ? CustomerEntry.CategoryName(c.Category) : null, r.Count, r.Discount,
                    r.Bought, r.Returned, r.Bought - r.Returned, r.Last,
                }),
            ],
            [
                "Total", null, null, null, rows.Sum(r => r.Count), rows.Sum(r => r.Discount), rows.Sum(r => r.Bought), rows.Sum(r => r.Returned), rows.Sum(r => r.Bought - r.Returned),
                null,
            ]);
    }

    private async Task<ReportTable> LoyaltySummaryAsync(IAppDbContext db, Guid organizationId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var settings = await LoyaltyPosting.ReadAsync(db, cancellationToken);
        var levels = await LoyaltyPosting.LevelsAsync(db, organizationId, cancellationToken);
        var customers = await db.Customers.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.OrganizationId == organizationId && (c.MembershipNumber != null || db.LoyaltyTransactions.Any(t => t.CustomerId == c.Id))).ToListAsync(cancellationToken);
        var (start, end) = Utc(from, to);
        var changes = (await db.LoyaltyTransactions.AsNoTracking().Where(t => t.OccurredAtUtc >= start)
            .Select(t => new { t.CustomerId, t.Type, t.Points, t.OccurredAtUtc }).ToListAsync(cancellationToken)).ToLookup(t => t.CustomerId);
        var rows = customers.Select(c =>
        {
            var inside = changes[c.Id].Where(t => t.OccurredAtUtc < end).ToList();
            var closing = c.PointsBalance - changes[c.Id].Where(t => t.OccurredAtUtc >= end).Sum(t => t.Points);
            int Sum(params LoyaltyTransactionType[] types) => inside.Where(t => types.Contains(t.Type)).Sum(t => t.Points);
            return new
            {
                Customer = c,
                Opening = closing - inside.Sum(t => t.Points),
                Earned = Sum(LoyaltyTransactionType.Earned),
                Reversed = Sum(LoyaltyTransactionType.Reversed),
                Used = Sum(LoyaltyTransactionType.Redeemed, LoyaltyTransactionType.GivenBack),
                Expired = Sum(LoyaltyTransactionType.Expired),
                Adjusted = Sum(LoyaltyTransactionType.Adjusted),
                Closing = closing,
            };
        }).OrderByDescending(r => r.Closing).ThenBy(r => r.Customer.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return new ReportTable("Loyalty summary", $"{Period(from, to)}; a point is worth {Ledger.Rs(settings.PointValue)}",
            [
                new("Membership"), new("Customer"), new("Level now"), new("Before", ReportColumnKind.Number), new("Earned", ReportColumnKind.Number),
                new("Taken back", ReportColumnKind.Number), new("Used", ReportColumnKind.Number), new("Expired", ReportColumnKind.Number),
                new("Corrected", ReportColumnKind.Number), new("Left", ReportColumnKind.Number), new("Worth now", ReportColumnKind.Money),
            ],
            [
                .. rows.Take(MaxRows).Select(r => new object?[]
                {
                    r.Customer.MembershipNumber, r.Customer.Name, LoyaltyPosting.Benefit(r.Customer, levels, settings).Level, r.Opening, r.Earned, r.Reversed, r.Used, r.Expired, r.Adjusted,
                    r.Closing, r.Closing * settings.PointValue,
                }),
            ],
            [
                "Total", null, null, rows.Sum(r => r.Opening), rows.Sum(r => r.Earned), rows.Sum(r => r.Reversed), rows.Sum(r => r.Used), rows.Sum(r => r.Expired),
                rows.Sum(r => r.Adjusted), rows.Sum(r => r.Closing), rows.Sum(r => r.Closing) * settings.PointValue,
            ],
            "Taken back: points of items that were returned. Used: less points given back for returned items.");
    }

    private async Task<ReportTable> LoyaltyTransactionsAsync(IAppDbContext db, Guid? customerId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var (start, end) = Utc(from, to);
        var rows = await db.LoyaltyTransactions.AsNoTracking()
            .Where(t => t.OccurredAtUtc >= start && t.OccurredAtUtc < end && (customerId == null || t.CustomerId == customerId))
            .OrderBy(t => t.OccurredAtUtc).ThenBy(t => t.Id).Take(MaxRows + 1)
            .Select(t => new
            {
                Row = t,
                Customer = db.Customers.IgnoreQueryFilters().Where(c => c.Id == t.CustomerId).Select(c => c.Name).FirstOrDefault(),
                Sale = db.Sales.Where(s => s.Id == t.SaleId).Select(s => s.Number).FirstOrDefault(),
                Return = db.SaleReturns.Where(r => r.Id == t.SaleReturnId).Select(r => r.Number).FirstOrDefault(),
                User = db.Users.Where(u => u.Id == t.UserId).Select(u => u.DisplayName).FirstOrDefault(),
            }).ToListAsync(cancellationToken);
        var cut = rows.Count > MaxRows;
        return new ReportTable("Loyalty history", Period(from, to) + (customerId is null || rows.Count == 0 ? string.Empty : $", {rows[0].Customer}"),
            [
                new("When", ReportColumnKind.DateTime), new("Customer"), new("What happened"), new("Document"), new("Points", ReportColumnKind.Number),
                new("Left", ReportColumnKind.Number), new("Use until", ReportColumnKind.Date), new("By"), new("Note"),
            ],
            [
                .. rows.Take(MaxRows).Select(r => new object?[]
                {
                    displayTimeZone.ToLocal(r.Row.OccurredAtUtc), r.Customer, PointsText.Name(r.Row.Type), r.Return ?? r.Sale, r.Row.Points, r.Row.BalanceAfter, r.Row.ExpiresOn, r.User,
                    r.Row.Notes,
                }),
            ],
            ["Total", null, null, null, rows.Take(MaxRows).Sum(r => r.Row.Points), null, null, null, null],
            cut ? $"Only the first {MaxRows:N0} rows are shown. Choose a shorter period." : null);
    }

    private (DateTime Start, DateTime End) Utc(DateOnly from, DateOnly to) =>
        (displayTimeZone.ToUtc(from.ToDateTime(TimeOnly.MinValue)), displayTimeZone.ToUtc(to.AddDays(1).ToDateTime(TimeOnly.MinValue)));
}
