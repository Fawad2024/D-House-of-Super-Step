using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Customers;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Customers;

/// <summary>The operations of <see cref="CustomerService"/>; in network mode the desktop reaches them through the API.</summary>
public interface ICustomerService
{
    Task<IReadOnlyList<CustomerListItem>> GetListAsync(string? search = null, CustomerFilter filter = CustomerFilter.All, CancellationToken cancellationToken = default);
    Task<CustomerProfile> GetProfileAsync(Guid customerId, CancellationToken cancellationToken = default);
    Task<Guid> SaveAsync(SaveCustomerRequest request, CancellationToken cancellationToken = default);
    Task SetActiveAsync(Guid customerId, bool active, CancellationToken cancellationToken = default);
    Task<PreparedMessage> PrepareReminderAsync(Guid customerId, CancellationToken cancellationToken = default);
    Task RecordReminderAsync(Guid customerId, CancellationToken cancellationToken = default);
}

/// <summary>Customers of the shop: their details, what they bought and returned, and payment reminders.</summary>
public sealed class CustomerService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    ILogger<CustomerService> logger) : ICustomerService
{
    public const int MaxListed = 500;
    public const int MaxHistory = 300;

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(Now));

    /// <summary>Customers by name, at most <see cref="MaxListed"/>. The search matches the name, phone, customer ID or membership number.</summary>
    public async Task<IReadOnlyList<CustomerListItem>> GetListAsync(string? search = null, CustomerFilter filter = CustomerFilter.All, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.CustomersView);
        await using var db = dbFactory.CreateDbContext();
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var on = filter != CustomerFilter.SwitchedOff;
        var customers = CustomerEntry.Matching(db.Customers.AsNoTracking().Where(c => c.OrganizationId == organizationId && c.IsActive == on), search);
        customers = filter switch
        {
            CustomerFilter.Members => customers.Where(c => c.MembershipNumber != null),
            CustomerFilter.Vip => customers.Where(c => c.Category == CustomerCategory.Vip),
            CustomerFilter.Wholesale => customers.Where(c => c.Category == CustomerCategory.Wholesale),
            CustomerFilter.Staff => customers.Where(c => c.Category == CustomerCategory.Staff),
            _ => customers,
        };
        var byBalance = filter is CustomerFilter.Owing or CustomerFilter.OverLimit;
        customers = customers.OrderBy(c => c.Name);
        var rows = await (byBalance ? customers : customers.Take(MaxListed)).ToListAsync(cancellationToken);
        var balances = await SaleService.CustomerBalancesAsync(db, [.. rows.Select(c => c.Id)], cancellationToken);
        if (byBalance)
        {
            rows = [.. rows.Where(c => balances[c.Id] > (filter == CustomerFilter.OverLimit ? c.CreditLimit : 0)).OrderByDescending(c => balances[c.Id]).Take(MaxListed)];
        }

        var levels = await LoyaltyPosting.LevelsAsync(db, organizationId, cancellationToken);
        return [.. rows.Select(c => new CustomerListItem(c.Id, c.Code, c.Name, c.Phone, c.Category, c.MembershipNumber,
            LoyaltyPosting.Benefit(c, levels, LoyaltySettings.Default).Level, c.PointsBalance, balances[c.Id], c.CreditLimit, c.IsActive))];
    }

    public async Task<CustomerProfile> GetProfileAsync(Guid customerId, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.CustomersView);
        await using var db = dbFactory.CreateDbContext();
        var customer = await FindAsync(db.Customers.AsNoTracking(), customerId, cancellationToken);
        var settings = await LoyaltyPosting.ReadAsync(db, cancellationToken);
        var levels = await LoyaltyPosting.LevelsAsync(db, customer.OrganizationId, cancellationToken);
        var expired = (await LoyaltyPosting.ExpiredAsync(db, [customer.Id], Today, cancellationToken)).GetValueOrDefault(customer.Id);
        var soon = (await LoyaltyPosting.ExpiredAsync(db, [customer.Id], Today.AddDays(31), cancellationToken)).GetValueOrDefault(customer.Id) - expired;
        var next = customer.IsMember ? levels.FirstOrDefault(l => l.MinimumPoints > customer.PointsEarned) : null;
        var profile = new CustomerProfile(customer.Id, customer.Code,
            new SaveCustomerRequest(customer.Id, customer.Name, customer.Phone, customer.WhatsAppNumber, customer.Email, customer.Address, customer.PreferredSize, customer.IsMember,
                customer.MembershipNumber, customer.Category, customer.CreditLimit, customer.Notes, customer.AllowsMessages),
            customer.MemberSince, LoyaltyPosting.Benefit(customer, levels, settings),
            next is null ? null : $"{LoyaltyPosting.Points(next.MinimumPoints - customer.PointsEarned)} more to reach {next.Name}",
            customer.PointsBalance, customer.PointsBalance * settings.PointValue, Math.Max(customer.PointsBalance - expired, 0), Math.Max(soon, 0),
            await SaleService.CustomerBalanceAsync(db, customer.Id, cancellationToken),
            await db.CustomerAccountEntries.AnyAsync(e => e.CustomerId == customer.Id && e.Kind == CustomerEntryKind.OpeningBalance, cancellationToken),
            customer.LastReminderAtUtc, customer.IsActive);
        return await WithHistoryAsync(db, profile, cancellationToken);
    }

    /// <summary>
    /// Saves a new customer or changed details. A credit limit needs "Set customer credit limits"; an opening balance
    /// (new customers only) needs "Post journals" and is posted to the accounts in the same transaction.
    /// </summary>
    public async Task<Guid> SaveAsync(SaveCustomerRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.CustomersManage, cancellationToken);
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var organizationId = context.Organization.Id;
        var now = Now;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        Customer customer;
        if (request.Id is { } id)
        {
            customer = await FindAsync(db.Customers, id, cancellationToken);
            if (request.OpeningBalance != 0)
            {
                throw new AppValidationException("Enter the opening balance of an existing customer in their account, not in their details.");
            }
        }
        else
        {
            var code = await CustomerEntry.NextCodeAsync(db, organizationId, cancellationToken);
            customer = Guard.Domain(() => new Customer(organizationId, code, CustomerEntry.CheckName(request.Name), CustomerEntry.Clean(request.Phone)));
        }

        if (request.CreditLimit != customer.CreditLimit)
        {
            CustomerEntry.DemandCreditLimit(actor);
        }

        await CustomerEntry.ApplyAsync(db, customer, request, Today, now, cancellationToken);
        if (request.Id is null)
        {
            db.Customers.Add(customer);
        }

        AuditTrail.Record(db, now, actor.Session, request.Id is null ? AuditActions.CustomerCreated : AuditActions.CustomerUpdated, nameof(Customer), customer.Id.ToString(),
            CustomerEntry.Describe(customer));
        await CustomerEntry.SaveAsync(db, cancellationToken);
        if (request.OpeningBalance != 0)
        {
            if (!actor.Permissions.Contains(Permissions.AccountsPostJournal))
            {
                throw new PermissionDeniedException(
                    $"An opening balance needs the \"{Permissions.All[Permissions.AccountsPostJournal]}\" permission. Save the customer without it, or ask a manager.")
                {
                    Permission = Permissions.AccountsPostJournal,
                };
            }

            var accounts = await InventoryJournal.EnsureAccountsAsync(db, organizationId, cancellationToken);
            var (entry, details) = await CustomerAccountService.OpeningAsync(db, context, accounts, customer, request.OpeningBalance, Today, Guid.CreateVersion7(),
                Guid.CreateVersion7(), now, actor.User.Id, cancellationToken);
            db.CustomerAccountEntries.Add(entry);
            AuditTrail.Record(db, now, actor.Session, AuditActions.CustomerOpeningBalancePosted, nameof(CustomerAccountEntry), entry.Id.ToString(), details);
            await CustomerEntry.SaveAsync(db, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("{User} saved customer {Code}", actor.Session.Username, customer.Code);
        return customer.Id;
    }

    /// <summary>Switches a customer off (they can no longer be chosen at the till) or on again. Their history stays.</summary>
    public async Task SetActiveAsync(Guid customerId, bool active, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.CustomersManage, cancellationToken);
        var customer = await FindAsync(db.Customers, customerId, cancellationToken);
        if (customer.IsActive == active)
        {
            return;
        }

        customer.SetActive(active);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.CustomerUpdated, nameof(Customer), customer.Id.ToString(),
            $"{customer.Code} {customer.Name} switched {(active ? "on" : "off")}.");
        await CustomerEntry.SaveAsync(db, cancellationToken);
    }

    // ------------------------------------------------------------------ reminders

    /// <summary>The text of a payment reminder. Only for customers who owe something and agreed to receive messages.</summary>
    public async Task<PreparedMessage> PrepareReminderAsync(Guid customerId, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.CustomersManage);
        await using var db = dbFactory.CreateDbContext();
        var (customer, balance) = await RemindableAsync(db, customerId, cancellationToken);
        var shop = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Name;
        return new PreparedMessage(customer.Id, customer.Name, PhoneNumbers.ForWhatsApp(customer.WhatsApp),
            $"Assalam-o-Alaikum {customer.Name},\n\nThis is a reminder from {shop}. Your balance on {Ledger.Day(Today)} is {Ledger.Rs(balance)}. "
            + "Please pay it on your next visit or contact us. If you have already paid, please ignore this message.\n\nThank you.");
    }

    /// <summary>Records that a person opened WhatsApp with a reminder. The system does not know whether it was sent.</summary>
    public async Task RecordReminderAsync(Guid customerId, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.CustomersManage, cancellationToken);
        var (customer, balance) = await RemindableAsync(db, customerId, cancellationToken);
        customer.MarkReminded(Now);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.MessagePrepared, nameof(Customer), customer.Id.ToString(),
            $"Payment reminder for {customer.Code} {customer.Name} opened in WhatsApp (balance {Ledger.Rs(balance)}).");
        await CustomerEntry.SaveAsync(db, cancellationToken);
    }

    private static async Task<(Customer Customer, decimal Balance)> RemindableAsync(IAppDbContext db, Guid customerId, CancellationToken cancellationToken)
    {
        var customer = await FindAsync(db.Customers, customerId, cancellationToken);
        if (!customer.AllowsMessages)
        {
            throw new AppValidationException($"{customer.Name} has not agreed to receive messages. Ask them first, then tick it in their details.");
        }

        var balance = await SaleService.CustomerBalanceAsync(db, customer.Id, cancellationToken);
        return balance > 0 ? (customer, balance) : throw new AppValidationException($"{customer.Name} owes nothing.");
    }

    // ------------------------------------------------------------------ history

    private static async Task<CustomerProfile> WithHistoryAsync(IAppDbContext db, CustomerProfile profile, CancellationToken cancellationToken)
    {
        var customerId = profile.Id;
        var sales = await db.Sales.AsNoTracking().Where(s => s.CustomerId == customerId && s.Status == DocumentStatus.Posted).OrderByDescending(s => s.PostedAtUtc)
            .Select(s => new { s.Id, s.Number, s.PostedAtUtc, s.GrandTotal }).ToListAsync(cancellationToken);
        var lines = await (from l in db.SaleLines.AsNoTracking()
                           join s in db.Sales on l.SaleId equals s.Id
                           where s.CustomerId == customerId && s.Status == DocumentStatus.Posted
                           select new { l.Id, l.SaleId, l.ProductVariantId, l.Quantity, s.BusinessDate }).ToListAsync(cancellationToken);

        // Returns belong to the customer of the sale, whoever brought the items back.
        var returns = await (from r in db.SaleReturns.AsNoTracking()
                             join s in db.Sales on r.OriginalSaleId equals s.Id
                             where s.CustomerId == customerId && r.Status == DocumentStatus.Posted
                             orderby r.PostedAtUtc descending
                             select new { r.Id, r.Number, r.PostedAtUtc, r.RefundTotal, Sale = s.Number }).ToListAsync(cancellationToken);
        var returnIds = returns.Select(r => r.Id).ToList();
        var returnLines = await db.SaleReturnLines.AsNoTracking().Where(l => returnIds.Contains(l.SaleReturnId))
            .Select(l => new { l.SaleReturnId, l.OriginalSaleLineId, l.ProductVariantId, l.Quantity }).ToListAsync(cancellationToken);
        var variants = await InventoryPoster.VariantInfoAsync(db, [.. lines.Select(l => l.ProductVariantId).Distinct()], cancellationToken);
        var latest = sales.Take(MaxHistory).Select(s => s.Id).ToList();
        var credit = (await db.SalePayments.AsNoTracking().Where(p => latest.Contains(p.SaleId) && p.Kind == PaymentKind.CustomerAccount)
            .Select(p => new { p.SaleId, p.Amount }).ToListAsync(cancellationToken)).ToLookup(p => p.SaleId, p => p.Amount);
        string Items(IEnumerable<(Guid Variant, int Quantity)> rows) => string.Join(", ", rows.Select(r =>
            (variants.TryGetValue(r.Variant, out var v) ? v.Describe() : "Item") + (r.Quantity > 1 ? $" × {r.Quantity}" : string.Empty)));

        var bySale = lines.ToLookup(l => l.SaleId, l => (l.ProductVariantId, l.Quantity));
        var byReturn = returnLines.ToLookup(l => l.SaleReturnId, l => (l.ProductVariantId, l.Quantity));
        var back = returnLines.GroupBy(l => l.OriginalSaleLineId).ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));
        var kept = lines.Select(l => (Variant: variants.GetValueOrDefault(l.ProductVariantId), Pieces: l.Quantity - back.GetValueOrDefault(l.Id), l.BusinessDate))
            .Where(k => k.Pieces > 0 && k.Variant is not null).Select(k => (Variant: k.Variant!, k.Pieces, k.BusinessDate)).ToList();
        return profile with
        {
            Purchases = [.. sales.Take(MaxHistory).Select(s => new CustomerPurchase(s.Id, s.PostedAtUtc!.Value, s.Number!, bySale[s.Id].Sum(l => l.Quantity), s.GrandTotal,
                credit[s.Id].Sum(), Items(bySale[s.Id])))],
            Returns = [.. returns.Take(MaxHistory).Select(r => new CustomerReturn(r.Id, r.PostedAtUtc!.Value, r.Number!, r.Sale!, byReturn[r.Id].Sum(l => l.Quantity),
                r.RefundTotal, Items(byReturn[r.Id])))],
            Favourites = [.. kept.GroupBy(k => k.Variant.ProductId).Select(g => new FavouriteArticle(g.Key, g.First().Variant.ArticleNumber, g.First().Variant.ProductName,
                    g.Sum(k => k.Pieces), string.Join(", ", g.OrderBy(k => k.Variant.SizeOrder).Select(k => k.Variant.Size).OfType<string>().Distinct()), g.Max(k => k.BusinessDate)))
                .OrderByDescending(f => f.Pieces).ThenByDescending(f => f.LastBought).Take(50)],
            UsualSize = kept.Where(k => k.Variant.Size is not null).GroupBy(k => k.Variant.Size).OrderByDescending(g => g.Sum(k => k.Pieces))
                .ThenByDescending(g => g.Max(k => k.BusinessDate)).FirstOrDefault()?.Key,
            PurchaseCount = sales.Count,
            Bought = sales.Sum(s => s.GrandTotal),
            Returned = returns.Sum(r => r.RefundTotal),
        };
    }

    private static async Task<Customer> FindAsync(IQueryable<Customer> customers, Guid id, CancellationToken cancellationToken) =>
        await customers.SingleOrDefaultAsync(c => c.Id == id, cancellationToken) ?? throw new NotFoundException("The customer no longer exists.");
}
