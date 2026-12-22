using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Persistence.Transfer;

/// <summary>
/// Compares the original database with the copy: rows per table, and the figures the shop depends on: products and
/// their article numbers, stock on hand and its value, the sale history, customer and supplier balances, and every
/// account's balance. Sums are worked out in memory, so they are exact on both databases (money is never multiplied
/// or summed in SQLite's integer storage).
/// </summary>
public static class TransferValidation
{
    public static async Task<TransferReport> CompareAsync(AppDbContext source, AppDbContext target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        var tables = await DatabaseTransfer.CountTablesAsync(source, target, cancellationToken);
        var checks = new List<TransferCheck>();

        var originalProducts = await ProductsAsync(source, cancellationToken);
        var copiedProducts = await ProductsAsync(target, cancellationToken);
        checks.Add(Count("Products", originalProducts.Count, copiedProducts.Count));
        var missing = originalProducts.Except(copiedProducts, StringComparer.Ordinal).Concat(copiedProducts.Except(originalProducts, StringComparer.Ordinal)).Take(5).ToList();
        checks.Add(new TransferCheck("Article numbers", missing.Count == 0,
            missing.Count == 0 ? $"all {originalProducts.Count:N0} article numbers are the same" : "different article numbers, for example " + string.Join(", ", missing)));

        checks.Add(Compare("Stock on hand by size, colour and location", await StockAsync(source, cancellationToken), await StockAsync(target, cancellationToken),
            v => $"{v.Pairs:N0} pairs worth Rs {v.Value:N2}", rows => $"pairs: {rows.Sum(r => r.Value.Pairs):N0}, places: {rows.Count:N0}, value: Rs {rows.Sum(r => r.Value.Value):N2}"));
        checks.Add(Compare("Sale history", await SalesAsync(source, cancellationToken), await SalesAsync(target, cancellationToken),
            v => $"Rs {v:N2}", rows => $"sales: {rows.Count:N0}, total: Rs {rows.Sum(r => r.Value):N2}"));
        checks.Add(Compare("Customer balances", await CustomersAsync(source, cancellationToken), await CustomersAsync(target, cancellationToken),
            v => $"Rs {v:N2}", rows => $"customers with a balance: {rows.Count:N0}, owed in total: Rs {rows.Sum(r => r.Value):N2}"));
        checks.Add(Compare("Supplier balances", await SuppliersAsync(source, cancellationToken), await SuppliersAsync(target, cancellationToken),
            v => $"Rs {v:N2}", rows => $"suppliers with a ledger: {rows.Count:N0}, payable in total: Rs {rows.Sum(r => r.Value):N2}"));
        checks.Add(Compare("Account balances", await AccountsAsync(source, cancellationToken), await AccountsAsync(target, cancellationToken),
            v => $"Rs {v:N2}", rows => $"accounts with entries: {rows.Count:N0}, debits equal credits: {(rows.Sum(r => r.Value) == 0m ? "yes" : "NO")}"));
        return new TransferReport(tables, checks);
    }

    private static TransferCheck Count(string name, int original, int copy) =>
        new(name, original == copy, original == copy ? $"{original:N0} in both" : $"{original:N0} in the original, {copy:N0} in the copy");

    private static TransferCheck Compare<TKey, TValue>(string name, Dictionary<TKey, TValue> original, Dictionary<TKey, TValue> copy, Func<TValue, string> show,
        Func<Dictionary<TKey, TValue>, string> summary) where TKey : notnull
    {
        var different = original.Keys.Union(copy.Keys)
            .Where(k => !original.TryGetValue(k, out var a) || !copy.TryGetValue(k, out var b) || !EqualityComparer<TValue>.Default.Equals(a, b))
            .Take(3).ToList();
        if (different.Count == 0)
        {
            return new TransferCheck(name, true, summary(original));
        }

        string Describe(TKey key) => string.Create(CultureInfo.InvariantCulture,
            $"{key}: {(original.TryGetValue(key, out var a) ? show(a) : "missing")} in the original, {(copy.TryGetValue(key, out var b) ? show(b) : "missing")} in the copy");
        return new TransferCheck(name, false, string.Join("; ", different.Select(Describe)));
    }

    private static async Task<List<string>> ProductsAsync(AppDbContext db, CancellationToken cancellationToken) =>
        [.. (await db.Products.IgnoreQueryFilters().AsNoTracking().Select(p => p.ArticleNumber).ToListAsync(cancellationToken)).Order(StringComparer.Ordinal)];

    private static async Task<Dictionary<(Guid Warehouse, Guid Variant), (int Pairs, decimal Value)>> StockAsync(AppDbContext db, CancellationToken cancellationToken) =>
        (await db.InventoryBalances.AsNoTracking().Select(b => new { b.WarehouseId, b.ProductVariantId, b.QuantityOnHand, b.StockValue }).ToListAsync(cancellationToken))
        .ToDictionary(b => (b.WarehouseId, b.ProductVariantId), b => (b.QuantityOnHand, b.StockValue));

    private static async Task<Dictionary<Guid, decimal>> SalesAsync(AppDbContext db, CancellationToken cancellationToken) =>
        (await db.Sales.IgnoreQueryFilters().AsNoTracking().Select(s => new { s.Id, s.GrandTotal }).ToListAsync(cancellationToken)).ToDictionary(s => s.Id, s => s.GrandTotal);

    // The same balance the program shows: credit at the till, less payments and store-credit returns, plus adjustments.
    private static async Task<Dictionary<Guid, decimal>> CustomersAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var ids = await db.Customers.IgnoreQueryFilters().AsNoTracking().Select(c => c.Id).ToListAsync(cancellationToken);
        var balances = new Dictionary<Guid, decimal>();
        foreach (var part in ids.Chunk(500))
        {
            foreach (var (id, balance) in await Application.Sales.SaleService.CustomerBalancesAsync(db, part, cancellationToken))
            {
                if (balance != 0m)
                {
                    balances[id] = balance;
                }
            }
        }

        return balances;
    }

    private static async Task<Dictionary<Guid, decimal>> SuppliersAsync(AppDbContext db, CancellationToken cancellationToken) =>
        (await db.SupplierLedgerEntries.AsNoTracking().Select(e => new { e.SupplierId, e.Debit, e.Credit }).ToListAsync(cancellationToken))
        .GroupBy(e => e.SupplierId).ToDictionary(g => g.Key, g => g.Sum(e => e.Credit - e.Debit));

    private static async Task<Dictionary<Guid, decimal>> AccountsAsync(AppDbContext db, CancellationToken cancellationToken) =>
        (await db.JournalEntryLines.AsNoTracking().Select(l => new { l.AccountId, l.Debit, l.Credit }).ToListAsync(cancellationToken))
        .GroupBy(l => l.AccountId).ToDictionary(g => g.Key, g => g.Sum(l => l.Debit - l.Credit));
}
