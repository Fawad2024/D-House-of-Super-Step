using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Identity;

namespace Apex.SolePOS.Application.Inventory;

public enum StockAlertKind
{
    LowStock = 0,
    OutOfStock = 1,
    SlowMoving = 2,
    DeadStock = 3,
    Overstock = 4,
    MissingSizes = 5,
    Reorder = 6,
}

/// <summary>
/// Limits of the alerts. Slow-moving: stock that has not sold for <see cref="SlowMovingDays"/> days; dead stock: not
/// for <see cref="DeadStockDays"/> days (counted from the last sale, or from when it arrived if it never sold).
/// Reorder suggestions bring a size up to its maximum stock level, or (without one) to twice its low-stock level or
/// the pieces sold in the last <see cref="SalesWindowDays"/> days, whichever is more.
/// </summary>
public sealed record StockAlertSettings(int SlowMovingDays = 45, int DeadStockDays = 90, int SalesWindowDays = 30)
{
    public static StockAlertSettings Default { get; } = new();
}

public sealed record StockAlert(
    StockAlertKind Kind,
    Guid ProductId,
    Guid? VariantId,
    string ArticleNumber,
    string ProductName,
    string Item,
    StockUnit Unit,
    int Quantity,
    int? Limit,
    int? Suggested,
    int? DaysWithoutSale,
    decimal? Value,
    string Message)
{
    public string KindText => StockAlertService.Describe(Kind);
}

public sealed record StockAlerts(IReadOnlyList<StockAlert> Items, StockAlertSettings Settings, bool CanSeeCost)
{
    public int Count(StockAlertKind kind) => Items.Count(a => a.Kind == kind);
}

/// <summary>The operations of <see cref="StockAlertService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IStockAlertService
{
    Task<StockAlerts> GetAlertsAsync(Guid? warehouseId = null, StockAlertSettings? settings = null, CancellationToken cancellationToken = default);
}

/// <summary>Stock that needs attention: low, out of stock, slow-moving, dead, overstock, broken size runs and what to reorder.</summary>
public sealed class StockAlertService(IAppDbContextFactory dbFactory, TimeProvider timeProvider, IUserContext userContext) : IStockAlertService
{
    public static string Describe(StockAlertKind kind) => kind switch
    {
        StockAlertKind.LowStock => "Low stock",
        StockAlertKind.OutOfStock => "Out of stock",
        StockAlertKind.SlowMoving => "Slow-moving",
        StockAlertKind.DeadStock => "Dead stock",
        StockAlertKind.Overstock => "Overstock",
        StockAlertKind.MissingSizes => "Missing sizes",
        StockAlertKind.Reorder => "Reorder",
        _ => kind.ToString(),
    };

    public async Task<StockAlerts> GetAlertsAsync(Guid? warehouseId = null, StockAlertSettings? settings = null, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryViewStock);
        settings ??= StockAlertSettings.Default;
        if (settings.SlowMovingDays < 1 || settings.DeadStockDays <= settings.SlowMovingDays || settings.SalesWindowDays < 1)
        {
            throw new AppValidationException("Dead stock must be more days than slow-moving stock, and both at least one day.");
        }

        var canSeeCost = userContext.HasPermission(Permissions.DashboardPurchaseCosts);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var scope = await StockSnapshot.ScopeAsync(db, warehouseId, cancellationToken);
        var rows = await StockSnapshot.LoadAsync(db, scope, cancellationToken);
        var sales = await StockSnapshot.SalesAsync(db, scope.Keys, now.AddDays(-settings.SalesWindowDays), cancellationToken);
        return new StockAlerts(Build(rows, sales, settings, now, canSeeCost), settings, canSeeCost);
    }

    /// <summary>Works out the alerts from the stock rows (pure, so it is unit-tested).</summary>
    internal static List<StockAlert> Build(IReadOnlyList<StockRow> rows, IReadOnlyDictionary<Guid, VariantSales> sales, StockAlertSettings settings, DateTime nowUtc,
        bool canSeeCost)
    {
        var alerts = new List<StockAlert>();
        var variants = rows.GroupBy(r => r.VariantId).Select(g =>
        {
            var first = g.First();
            var owned = g.Sum(r => r.Owned);
            return new
            {
                Row = first,
                Available = g.Sum(r => r.Available),
                OnHand = g.Sum(r => r.OnHand),
                InTransit = g.Sum(r => r.InTransit),
                Value = g.Sum(r => r.Value),
                Owned = owned,
                HasHistory = g.Any(r => r.WarehouseId != Guid.Empty),
                Received = g.Max(r => r.LastReceivedAtUtc),
                Sales = sales.GetValueOrDefault(first.VariantId),
            };
        }).Where(v => v.Row.IsActive || v.Owned != 0).ToList();

        foreach (var v in variants.OrderBy(v => v.Row.ArticleNumber.Length).ThenBy(v => v.Row.ArticleNumber, StringComparer.Ordinal)
                     .ThenBy(v => v.Row.Colour, StringComparer.CurrentCultureIgnoreCase).ThenBy(v => v.Row.SizeOrder))
        {
            var r = v.Row;
            var value = canSeeCost ? v.Value : (decimal?)null;
            if (r.IsActive && v.HasHistory && v.Available <= 0)
            {
                alerts.Add(Alert(StockAlertKind.OutOfStock, r, v.Available, r.LowAt, null, null, null,
                    v.InTransit > 0 ? $"None left; {StockUnits.Format(v.InTransit, r.Unit)} on the way." : "None left."));
            }
            else if (r.IsActive && v.Available > 0 && v.Available <= r.LowAt)
            {
                alerts.Add(Alert(StockAlertKind.LowStock, r, v.Available, r.LowAt, null, null, value,
                    $"Only {StockUnits.Format(v.Available, r.Unit)} left (low at {r.LowAt})."));
            }

            if (v.OnHand > 0)
            {
                var since = v.Sales?.LastSoldAtUtc ?? v.Received;
                if (since is { } from)
                {
                    var days = (int)Math.Floor((nowUtc - from).TotalDays);
                    var neverSold = v.Sales?.LastSoldAtUtc is null;
                    var text = neverSold ? $"Not sold in the {days} days since it arrived." : $"Not sold for {days} days.";
                    if (days >= settings.DeadStockDays)
                    {
                        alerts.Add(Alert(StockAlertKind.DeadStock, r, v.OnHand, settings.DeadStockDays, null, days, value, text));
                    }
                    else if (days >= settings.SlowMovingDays)
                    {
                        alerts.Add(Alert(StockAlertKind.SlowMoving, r, v.OnHand, settings.SlowMovingDays, null, days, value, text));
                    }
                }
            }

            if (r.MaximumStockLevel is { } max && v.OnHand > max)
            {
                alerts.Add(Alert(StockAlertKind.Overstock, r, v.OnHand, max, null, null, value,
                    $"{StockUnits.Format(v.OnHand, r.Unit)} in stock; the most to hold is {max}."));
            }

            if (r.IsActive && v.HasHistory && v.Available <= r.LowAt)
            {
                var sold = v.Sales?.SoldSince ?? 0;
                var suggested = Suggest(v.Available, v.InTransit, r.LowAt, r.MaximumStockLevel, sold);
                if (suggested > 0)
                {
                    alerts.Add(Alert(StockAlertKind.Reorder, r, v.Available, r.LowAt, suggested, null, null,
                        $"Order {StockUnits.Format(suggested, r.Unit)}" + (sold > 0 ? $" ({sold} sold in the last {settings.SalesWindowDays} days)." : ".")));
                }
            }
        }

        // Colours of an article that are in stock but have sizes missing (a broken size run).
        foreach (var colour in variants.Where(v => v.Row.IsActive).GroupBy(v => (v.Row.ProductId, v.Row.Colour, v.Row.Width)))
        {
            if (colour.Count() < 2 || colour.All(v => v.Available <= 0) || colour.All(v => v.Available > 0))
            {
                continue;
            }

            var r = colour.First().Row;
            var missing = colour.Where(v => v.Available <= 0).OrderBy(v => v.Row.SizeOrder).Select(v => v.Row.SizeText).ToList();
            var label = string.Join(" / ", new[] { r.Colour, r.Width }.Where(p => !string.IsNullOrEmpty(p))) is { Length: > 0 } t ? t : "Standard";
            alerts.Add(new StockAlert(StockAlertKind.MissingSizes, r.ProductId, null, r.ArticleNumber, r.ProductName, label, r.Unit, colour.Sum(v => Math.Max(0, v.Available)),
                missing.Count, null, null, null, $"Missing size{(missing.Count == 1 ? string.Empty : "s")} {string.Join(", ", missing)}."));
        }

        return alerts;
    }

    /// <summary>How many to order of a size that is low: up to its maximum level, or to twice its low level or what sold lately. Zero or less: none.</summary>
    internal static int Suggest(int available, int inTransit, int lowAt, int? maximum, int soldLately) =>
        (maximum ?? Math.Max(lowAt * 2, soldLately)) - Math.Max(0, available) - inTransit;

    private static StockAlert Alert(StockAlertKind kind, StockRow row, int quantity, int? limit, int? suggested, int? days, decimal? value, string message) =>
        new(kind, row.ProductId, row.VariantId, row.ArticleNumber, row.ProductName, row.Variant, row.Unit, quantity, limit, suggested, days, value, message);
}
