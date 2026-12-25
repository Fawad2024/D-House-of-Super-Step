using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Inventory;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Inventory;

/// <summary>One change of stock requested by a document line.</summary>
/// <param name="QuantityChange">Pieces in (+) or out (−) of <paramref name="State"/> stock.</param>
internal sealed record StockChange(Guid WarehouseId, Guid VariantId, StockState State, InventoryTransactionType Type, int QuantityChange)
{
    /// <summary>Cost per piece of pieces coming in; null uses the average cost (or the article's purchase cost when there is none).</summary>
    public decimal? UnitCost { get; init; }

    /// <summary>The exact value moved (transfers carry the value that left the source).</summary>
    public decimal? Value { get; init; }

    public Guid? LineId { get; init; }
    public Guid? FromWarehouseId { get; init; }
    public Guid? ToWarehouseId { get; init; }
    public string? Reason { get; init; }

    /// <summary>Allows good stock to go below zero. Never set by inventory documents; only a sale may, when the shop allows it.</summary>
    public bool AllowNegative { get; init; }
}

/// <summary>The document posting the changes.</summary>
internal sealed record StockPostingContext(DocumentType DocumentType, Guid DocumentId, string? DocumentNumber, Guid? UserId, Guid? ApprovedByUserId,
    DateTime NowUtc, DateOnly BusinessDate);

/// <summary>What one change did: the ledger row, the cost per piece and the value moved.</summary>
internal sealed record PostedStockChange(StockChange Change, InventoryTransaction Transaction, StockValueChange Value);

/// <summary>Article, colour and size of a variant, for ledger rows and messages.</summary>
internal sealed record VariantInfo(Guid Id, Guid ProductId, string ArticleNumber, string ProductName, StockUnit Unit, string? Colour, string? Size,
    int SizeOrder, string? Width, string Sku, decimal SalePrice, decimal CostPrice, bool IsActive, bool ProductIsActive)
{
    public string Label => string.Join(" / ", new[] { Colour, Size, Width }.Where(p => !string.IsNullOrEmpty(p))) is { Length: > 0 } text ? text : "Standard";

    /// <summary>"1056 Black / 40".</summary>
    public string Describe() => $"{ArticleNumber} {Label}";
}

/// <summary>
/// The only way stock changes. For each change it updates the balance (moving weighted average cost on value),
/// refuses to take out more than is there, and adds the immutable ledger row. The caller runs it inside the
/// transaction that also saves the document, its journal entry and its audit entry.
/// </summary>
internal static class InventoryPoster
{
    public const string ConcurrencyMessage =
        "The stock of these items changed on another computer at the same moment. Nothing was saved: open the document again and repeat.";

    public static async Task<Dictionary<Guid, VariantInfo>> VariantInfoAsync(IAppDbContext db, IReadOnlyCollection<Guid> variantIds,
        CancellationToken cancellationToken) =>
        await db.ProductVariants.IgnoreQueryFilters().AsNoTracking().Where(v => variantIds.Contains(v.Id))
            .Select(v => new VariantInfo(
                v.Id, v.ProductId,
                db.Products.IgnoreQueryFilters().Where(p => p.Id == v.ProductId).Select(p => p.ArticleNumber).FirstOrDefault() ?? string.Empty,
                db.Products.IgnoreQueryFilters().Where(p => p.Id == v.ProductId).Select(p => p.Name).FirstOrDefault() ?? string.Empty,
                db.Products.IgnoreQueryFilters().Where(p => p.Id == v.ProductId).Select(p => p.Unit).FirstOrDefault(),
                db.Colours.IgnoreQueryFilters().Where(c => c.Id == v.ColourId).Select(c => c.Name).FirstOrDefault(),
                db.Sizes.IgnoreQueryFilters().Where(s => s.Id == v.SizeId).Select(s => s.Label).FirstOrDefault(),
                db.Sizes.IgnoreQueryFilters().Where(s => s.Id == v.SizeId).Select(s => s.SortOrder).FirstOrDefault(),
                v.Width, v.Sku, v.SalePrice, v.CostPrice, v.IsActive && v.DeletedAtUtc == null,
                db.Products.IgnoreQueryFilters().Where(p => p.Id == v.ProductId).Select(p => p.IsActive && p.DeletedAtUtc == null).FirstOrDefault()))
            .ToDictionaryAsync(v => v.Id, cancellationToken);

    /// <summary>Applies the changes in order and adds their ledger rows (not saved: the caller saves and commits).</summary>
    public static async Task<IReadOnlyList<PostedStockChange>> PostAsync(IAppDbContext db, StockPostingContext context, IReadOnlyList<StockChange> changes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(changes);
        var warehouseIds = changes.Select(c => c.WarehouseId).Distinct().ToList();
        var variantIds = changes.Select(c => c.VariantId).Distinct().ToList();
        var warehouses = await db.Warehouses.IgnoreQueryFilters().AsNoTracking().Where(w => warehouseIds.Contains(w.Id))
            .ToDictionaryAsync(w => w.Id, cancellationToken);
        var variants = await VariantInfoAsync(db, variantIds, cancellationToken);
        var balances = await LoadBalancesAsync(db, warehouseIds, variantIds, cancellationToken);
        var posted = new List<PostedStockChange>(changes.Count);
        foreach (var change in changes)
        {
            if (!warehouses.TryGetValue(change.WarehouseId, out var warehouse))
            {
                throw new AppValidationException("A stock location of this document no longer exists.");
            }

            if (!variants.TryGetValue(change.VariantId, out var variant))
            {
                throw new AppValidationException("A size or colour of this document no longer exists.");
            }

            var balance = Balance(db, balances, change.WarehouseId, change.VariantId);
            StockValueChange value;
            if (change.QuantityChange > 0)
            {
                var unitCost = change.UnitCost ?? (balance.AverageUnitCost > 0 ? balance.AverageUnitCost : variant.CostPrice);
                value = Guard.Domain(() => balance.Receive(change.State, change.QuantityChange, Money.RoundUnitCost(unitCost), context.NowUtc, change.Value));
            }
            else
            {
                var quantity = -change.QuantityChange;
                if (quantity > balance.Removable(change.State) && !(change.AllowNegative && change.State == StockState.Good))
                {
                    throw new AppValidationException(NotEnoughMessage(variant, warehouse.Name, change.State, balance.Removable(change.State), quantity));
                }

                value = Guard.Domain(() => balance.Issue(change.State, quantity, context.NowUtc, change.AllowNegative, change.UnitCost, change.Value));
            }

            var movement = new InventoryMovement(warehouse.BranchId, warehouse.Id, variant.ProductId, variant.Id, variant.Colour, variant.Size, change.State,
                change.Type, change.QuantityChange, context.NowUtc, context.BusinessDate, context.DocumentType, context.DocumentId, change.LineId,
                context.DocumentNumber, context.UserId)
            {
                FromWarehouseId = change.FromWarehouseId ?? (change.QuantityChange < 0 ? warehouse.Id : null),
                ToWarehouseId = change.ToWarehouseId ?? (change.QuantityChange > 0 ? warehouse.Id : null),
                ApprovedByUserId = context.ApprovedByUserId,
                Reason = change.Reason,
            };
            var transaction = Guard.Domain(() => new InventoryTransaction(movement, balance.Quantity(change.State), value));
            db.InventoryTransactions.Add(transaction);
            posted.Add(new PostedStockChange(change, transaction, value));
        }

        return posted;
    }

    /// <summary>Reserves good pieces (approved transfers, held sales): they stay in stock but cannot be sold or moved by anyone else.</summary>
    public static async Task ReserveAsync(IAppDbContext db, Guid warehouseId, IReadOnlyList<(Guid VariantId, int Quantity)> items, ReservationReason reason,
        Guid sourceId, CancellationToken cancellationToken)
    {
        var variantIds = items.Select(i => i.VariantId).ToList();
        var warehouse = await db.Warehouses.IgnoreQueryFilters().AsNoTracking().SingleAsync(w => w.Id == warehouseId, cancellationToken);
        var variants = await VariantInfoAsync(db, variantIds, cancellationToken);
        var balances = await LoadBalancesAsync(db, [warehouseId], variantIds, cancellationToken);
        foreach (var (variantId, quantity) in items)
        {
            var balance = Balance(db, balances, warehouseId, variantId);
            if (quantity > balance.QuantityAvailable)
            {
                throw new AppValidationException(NotEnoughMessage(variants[variantId], warehouse.Name, StockState.Good, balance.QuantityAvailable, quantity));
            }

            balance.Reserve(quantity);
            db.InventoryReservations.Add(new InventoryReservation(warehouseId, variantId, quantity, reason, sourceId, null));
        }
    }

    /// <summary>Releases every open reservation made for <paramref name="sourceId"/>.</summary>
    public static async Task ReleaseAsync(IAppDbContext db, Guid sourceId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var reservations = await db.InventoryReservations.Where(r => r.SourceId == sourceId && r.ReleasedAtUtc == null).ToListAsync(cancellationToken);
        if (reservations.Count == 0)
        {
            return;
        }

        var warehouseIds = reservations.Select(r => r.WarehouseId).Distinct().ToList();
        var variantIds = reservations.Select(r => r.ProductVariantId).Distinct().ToList();
        var balances = await LoadBalancesAsync(db, warehouseIds, variantIds, cancellationToken);
        foreach (var reservation in reservations)
        {
            Guard.Domain(() => Balance(db, balances, reservation.WarehouseId, reservation.ProductVariantId).Release(reservation.Quantity));
            reservation.Release(nowUtc);
        }
    }

    public static string NotEnoughMessage(VariantInfo variant, string warehouse, StockState state, int removable, int wanted)
    {
        var what = state switch
        {
            StockState.Damaged => "damaged ",
            StockState.InTransit => "in-transit ",
            _ => string.Empty,
        };
        var have = removable <= 0 ? $"there are no {what}{StockUnits.Plural(variant.Unit)} available" : $"only {StockUnits.Format(removable, variant.Unit)} {what}available";
        return $"Not enough stock of {variant.Describe()} in {warehouse}: {have}, {wanted:N0} needed.";
    }

    private static async Task<Dictionary<(Guid, Guid), InventoryBalance>> LoadBalancesAsync(IAppDbContext db, IReadOnlyCollection<Guid> warehouseIds,
        IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        // Balances already tracked by this context (changed earlier in the same posting) take precedence over the database.
        var tracked = db.InventoryBalances.Local.Where(b => warehouseIds.Contains(b.WarehouseId) && variantIds.Contains(b.ProductVariantId)).ToList();
        var loaded = await db.InventoryBalances.Where(b => warehouseIds.Contains(b.WarehouseId) && variantIds.Contains(b.ProductVariantId))
            .ToListAsync(cancellationToken);
        var result = new Dictionary<(Guid, Guid), InventoryBalance>();
        foreach (var balance in loaded.Concat(tracked))
        {
            result[(balance.WarehouseId, balance.ProductVariantId)] = balance;
        }

        return result;
    }

    private static InventoryBalance Balance(IAppDbContext db, Dictionary<(Guid, Guid), InventoryBalance> balances, Guid warehouseId, Guid variantId)
    {
        if (!balances.TryGetValue((warehouseId, variantId), out var balance))
        {
            balance = new InventoryBalance(warehouseId, variantId);
            db.InventoryBalances.Add(balance);
            balances[(warehouseId, variantId)] = balance;
        }

        return balance;
    }
}

/// <summary>One accounting effect of a stock document: <see cref="Amount"/> from the credit account to the debit account.</summary>
internal sealed record InventoryJournalLine(string DebitAccount, string CreditAccount, decimal Amount);

/// <summary>
/// Posts the accounting side of stock documents (double entry, in the same transaction): stock value goes to and from
/// the Inventory account, losses and gains to Stock adjustments, opening stock to Opening balance equity, and
/// dispatched transfers sit in Goods in transit until received.
/// </summary>
internal static class InventoryJournal
{
    /// <summary>Creates the system accounts the stock documents post to, when they are missing.</summary>
    public static async Task<Dictionary<string, Guid>> EnsureAccountsAsync(IAppDbContext db, Guid organizationId, CancellationToken cancellationToken)
    {
        var codes = SystemAccounts.All.Select(a => a.Code).ToList();
        var existing = await db.Accounts.IgnoreQueryFilters().Where(a => a.OrganizationId == organizationId && codes.Contains(a.Code))
            .Select(a => new { a.Code, a.Id }).ToListAsync(cancellationToken);
        var result = existing.ToDictionary(a => a.Code, a => a.Id, StringComparer.Ordinal);
        foreach (var missing in SystemAccounts.All.Where(a => !result.ContainsKey(a.Code)))
        {
            var pending = db.Accounts.Local.FirstOrDefault(a => a.OrganizationId == organizationId && a.Code == missing.Code);
            if (pending is null)
            {
                pending = new Account(organizationId, missing.Code, missing.Name, missing.Type, null, isPostable: true);
                pending.MarkSystem();
                db.Accounts.Add(pending);
            }

            result[missing.Code] = pending.Id;
        }

        return result;
    }

    /// <summary>
    /// Adds and posts a journal entry for <paramref name="lines"/> (amounts of zero are skipped; negative amounts swap
    /// the accounts). Returns its number, or null when there was nothing to post. Saves the draft entry first, as
    /// the database refuses lines added to a posted entry.
    /// </summary>
    public static async Task<string?> PostAsync(IAppDbContext db, Guid branchId, DateOnly entryDate, string description, DocumentType sourceType,
        Guid sourceId, IEnumerable<InventoryJournalLine> lines, DateTime nowUtc, Guid? userId, CancellationToken cancellationToken)
    {
        var effective = lines.Select(l => l.Amount < 0 ? new InventoryJournalLine(l.CreditAccount, l.DebitAccount, -l.Amount) : l)
            .Where(l => l.Amount != 0)
            .GroupBy(l => (l.DebitAccount, l.CreditAccount))
            .Select(g => new InventoryJournalLine(g.Key.DebitAccount, g.Key.CreditAccount, g.Sum(l => l.Amount)))
            .ToList();
        if (effective.Count == 0)
        {
            return null;
        }

        var organizationId = await OrganizationOfAsync(db, branchId, cancellationToken);
        var accounts = await EnsureAccountsAsync(db, organizationId, cancellationToken);

        // A way of paying may use an account the shop added itself (a second bank account).
        var others = effective.SelectMany(l => new[] { l.DebitAccount, l.CreditAccount }).Where(c => !accounts.ContainsKey(c)).Distinct().ToList();
        if (others.Count > 0)
        {
            foreach (var account in await db.Accounts.IgnoreQueryFilters().AsNoTracking().Where(a => a.OrganizationId == organizationId && others.Contains(a.Code))
                         .Select(a => new { a.Code, a.Id }).ToListAsync(cancellationToken))
            {
                accounts[account.Code] = account.Id;
            }
        }

        return await PostToAccountsAsync(db, branchId, entryDate, description, sourceType, sourceId,
            effective.Select(l => (accounts[l.DebitAccount], accounts[l.CreditAccount], l.Amount)), nowUtc, userId, cancellationToken);
    }

    private static Task<Guid> OrganizationOfAsync(IAppDbContext db, Guid branchId, CancellationToken cancellationToken) =>
        db.Branches.IgnoreQueryFilters().Where(b => b.Id == branchId).Select(b => b.OrganizationId).SingleAsync(cancellationToken);

    /// <summary>
    /// Adds and posts a journal entry between accounts given by id (an expense category has its own account). Every
    /// amount is greater than zero. Returns its number.
    /// </summary>
    public static async Task<string> PostToAccountsAsync(IAppDbContext db, Guid branchId, DateOnly entryDate, string description, DocumentType sourceType,
        Guid sourceId, IEnumerable<(Guid Debit, Guid Credit, decimal Amount)> lines, DateTime nowUtc, Guid? userId, CancellationToken cancellationToken)
    {
        var entry = new JournalEntry(branchId, entryDate, Truncate(description, JournalEntry.DescriptionMaxLength), sourceType, sourceId);
        Guard.Domain(() =>
        {
            foreach (var (debit, credit, amount) in lines)
            {
                entry.Debit(debit, amount);
                entry.Credit(credit, amount);
            }
        });
        return await PostEntryAsync(db, entry, nowUtc, userId, cancellationToken);
    }

    /// <summary>
    /// Posts an entry whose lines are complete, in the accounting month of its date (refused when that month is closed).
    /// Every journal entry of the application goes through here. Call it inside the transaction of the document that
    /// causes it; the caller saves the posted entry. Returns its number.
    /// </summary>
    public static async Task<string> PostEntryAsync(IAppDbContext db, JournalEntry entry, DateTime nowUtc, Guid? userId, CancellationToken cancellationToken)
    {
        var organizationId = await OrganizationOfAsync(db, entry.BranchId, cancellationToken);
        var period = await Accounts.FiscalCalendar.PeriodOfAsync(db, organizationId, entry.EntryDate, cancellationToken);
        if (period.Status == PeriodStatus.Closed)
        {
            throw new AppValidationException($"The accounts for {entry.EntryDate:MMMM yyyy} are closed, so nothing can be entered on that date. Ask the accountant.");
        }

        entry.SetPeriod(period.Id);
        db.JournalEntries.Add(entry);
        await db.SaveChangesAsync(cancellationToken);
        var number = await Catalog.StockService.NextNumberAsync(db, entry.BranchId, DocumentType.JournalEntry, cancellationToken);
        Guard.Domain(() => entry.Post(number, nowUtc, userId));
        return number;
    }

    /// <summary>Posts the entry that takes a posted entry back, with the debits and credits swapped. Returns the posted entry.</summary>
    public static async Task<JournalEntry> ReverseEntryAsync(IAppDbContext db, Guid entryId, DateOnly date, string description, DateTime nowUtc, Guid userId,
        CancellationToken cancellationToken)
    {
        var original = await db.JournalEntries.AsNoTracking().Include(j => j.Lines.OrderBy(l => l.LineNumber)).SingleAsync(j => j.Id == entryId, cancellationToken);
        var reversal = Guard.Domain(() => original.CreateReversal(date, Truncate(description, JournalEntry.DescriptionMaxLength)));
        await PostEntryAsync(db, reversal, nowUtc, userId, cancellationToken);
        return reversal;
    }

    private static string Truncate(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";
}

/// <summary>Creates the system accounts stock postings use (reference data), for start-up and first-time setup.</summary>
public static class SystemAccountSeeder
{
    /// <summary>Adds the missing system accounts of the organization to the unit of work (the caller saves).</summary>
    public static async Task EnsureAsync(IAppDbContext db, Guid organizationId, CancellationToken cancellationToken)
    {
        var accounts = await InventoryJournal.EnsureAccountsAsync(db, organizationId, cancellationToken);
        await RenameAsync(db, organizationId, cancellationToken);
        await EnsurePaymentMethodsAsync(db, organizationId, accounts, cancellationToken);
    }

    /// <summary>Accounts whose default name changed get the new one, unless the shop renamed them itself.</summary>
    private static async Task RenameAsync(IAppDbContext db, Guid organizationId, CancellationToken cancellationToken)
    {
        var codes = SystemAccounts.EarlierNames.Keys.ToList();
        var accounts = await db.Accounts.IgnoreQueryFilters().Where(a => a.OrganizationId == organizationId && codes.Contains(a.Code)).ToListAsync(cancellationToken);
        foreach (var account in accounts.Where(a => a.Name == SystemAccounts.EarlierNames[a.Code]))
        {
            account.Rename(SystemAccounts.All.First(d => d.Code == account.Code).Name);
        }
    }

    /// <summary>
    /// Adds the missing ways of paying (<see cref="SystemPaymentMethods.All"/>), each linked to its account, and keeps
    /// the order and the place of use (till, suppliers) of the built-in ones up to date.
    /// </summary>
    private static async Task EnsurePaymentMethodsAsync(IAppDbContext db, Guid organizationId, Dictionary<string, Guid> accounts,
        CancellationToken cancellationToken)
    {
        var existing = await db.PaymentMethods.IgnoreQueryFilters().Where(p => p.OrganizationId == organizationId).ToListAsync(cancellationToken);
        var byName = existing.Concat(db.PaymentMethods.Local.Where(p => p.OrganizationId == organizationId && !existing.Contains(p)))
            .GroupBy(p => p.NormalizedName, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var definition in SystemPaymentMethods.All)
        {
            var method = new PaymentMethod(organizationId, definition.Name, definition.Kind, definition.RequiresReference);
            if (byName.TryGetValue(method.NormalizedName, out var current))
            {
                if (current.Kind == definition.Kind)
                {
                    if (current.UsedFor != definition.Use)
                    {
                        current.SetUse(definition.Use);
                    }

                    if (current.SortOrder != definition.SortOrder)
                    {
                        current.SetSortOrder(definition.SortOrder);
                    }
                }

                continue;
            }

            method.LinkAccounts(accounts[definition.AccountCode], null);
            method.SetSortOrder(definition.SortOrder);
            method.SetUse(definition.Use);
            db.PaymentMethods.Add(method);
        }
    }
}

/// <summary>
/// Opening stock entered before stock accounting (Prompt 06) has stock ledger rows but no accounts entry, so the
/// Inventory account would not agree with the stock. At start-up each such opening stock gets its entry once
/// (Inventory against Opening balance equity, at the value in the ledger and on the day it was entered).
/// </summary>
public static class OpeningStockAccounts
{
    /// <summary>Adds and posts the missing entries (the caller saves and commits). Returns how many were posted.</summary>
    public static async Task<int> PostMissingAsync(IAppDbContext db, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var withEntry = db.JournalEntries.Where(j => j.SourceDocumentType == DocumentType.StockAdjustment && j.SourceDocumentId != null)
            .Select(j => j.SourceDocumentId!.Value);
        // First only the documents (from an index), so a shop with nothing missing is not kept waiting at every start.
        var missing = await db.InventoryTransactions.AsNoTracking().Where(t => t.SourceDocumentType == DocumentType.StockAdjustment)
            .Select(t => t.SourceDocumentId).Distinct().Where(id => !withEntry.Contains(id)).ToListAsync(cancellationToken);
        if (missing.Count == 0)
        {
            return 0;
        }

        var rows = await db.InventoryTransactions.AsNoTracking()
            .Where(t => t.Type == InventoryTransactionType.Opening && t.SourceDocumentType == DocumentType.StockAdjustment && missing.Contains(t.SourceDocumentId))
            .Select(t => new { t.SourceDocumentId, t.SourceDocumentNumber, t.BranchId, t.BusinessDate, t.ValueChange })
            .ToListAsync(cancellationToken);
        var posted = 0;
        foreach (var document in rows.GroupBy(r => r.SourceDocumentId))
        {
            var first = document.First();
            var value = document.Sum(r => r.ValueChange); // summed here: money is stored in minor units on SQLite
            var description = $"{first.SourceDocumentNumber}: opening stock entered before stock accounting";
            var number = await InventoryJournal.PostAsync(db, first.BranchId, first.BusinessDate, description, DocumentType.StockAdjustment, document.Key,
                [new InventoryJournalLine(SystemAccounts.Inventory, SystemAccounts.OpeningBalanceEquity, value)], nowUtc, userId: null, cancellationToken);
            if (number is not null)
            {
                AuditTrail.Record(db, nowUtc, userId: null, username: null, Domain.Auditing.AuditActions.OpeningStockAccountsPosted, nameof(StockAdjustment),
                    document.Key.ToString(), $"{description}: journal {number}, {Amounts(value)}.");
                posted++;
            }
        }

        return posted;
    }

    private static string Amounts(decimal value) => $"Rs {value.ToString("N2", System.Globalization.CultureInfo.InvariantCulture)}";
}
