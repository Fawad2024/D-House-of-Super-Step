using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Settings;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Labels;

/// <summary>The operations of <see cref="LabelService"/>; in network mode the desktop reaches them through the API.</summary>
public interface ILabelService
{
    Task<LabelSearch> FindAsync(string? text, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LabelItem>> ForArticleAsync(Guid productId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LabelItem>> ForVariantsAsync(IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken = default);
    Task<LabelReceiptItems> ForGoodsReceiptAsync(Guid receiptId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LabelReceiptChoice>> GetRecentReceiptsAsync(int take = 50, CancellationToken cancellationToken = default);
    Task<LabelJobItem> RecordAsync(LabelPrintRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LabelJobItem>> GetHistoryAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LabelJobLine>> GetJobLinesAsync(Guid jobId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LabelItem>> ForReprintAsync(Guid jobId, CancellationToken cancellationToken = default);
    Task<LabelSetup> GetSetupAsync(CancellationToken cancellationToken = default);
    Task SaveSettingsAsync(LabelSettings settings, CancellationToken cancellationToken = default);
}

/// <summary>
/// Shoe box labels: finding the items to label (by barcode, SKU, article number or goods receipt), the label setup and the
/// print history. Labels are optional: nothing else in the program needs a barcode, a scanner or a label printer.
/// </summary>
public sealed class LabelService(IAppDbContextFactory dbFactory, TimeProvider timeProvider, IUserContext userContext) : ILabelService
{
    public const int MaxItems = 500;
    public const int MaxLabelsPerJob = 5000;

    private static readonly string[] SettingKeys =
    [
        AppSettingKeys.LabelWidth, AppSettingKeys.LabelHeight, AppSettingKeys.LabelStock, AppSettingKeys.LabelMargin, AppSettingKeys.LabelGap,
        AppSettingKeys.LabelSheetMargin, AppSettingKeys.LabelDpi, AppSettingKeys.LabelCode, AppSettingKeys.LabelSkuAsBarcode, AppSettingKeys.LabelShowLogo,
        AppSettingKeys.LabelShowName, AppSettingKeys.LabelSheetPrinter, AppSettingKeys.LabelPrinter,
    ];

    /// <summary>
    /// Items for a typed or scanned text. A barcode or SKU gives its one item (barcode lookup); otherwise every active size
    /// and colour of the matching articles.
    /// </summary>
    public async Task<LabelSearch> FindAsync(string? text, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryPrintLabels);
        var code = (text ?? string.Empty).Trim();
        if (code.Length == 0)
        {
            return new LabelSearch([], false);
        }

        await using var db = dbFactory.CreateDbContext();
        var upper = code.ToUpperInvariant();
        var exact = await db.ProductBarcodes.AsNoTracking().Where(b => b.Value == code).Select(b => (Guid?)b.ProductVariantId).FirstOrDefaultAsync(cancellationToken)
            ?? await db.ProductVariants.AsNoTracking().Where(v => v.Sku == upper).Select(v => (Guid?)v.Id).FirstOrDefaultAsync(cancellationToken);
        if (exact is { } variantId)
        {
            return new LabelSearch(await ItemsAsync(db, [variantId], activeOnly: false, cancellationToken), true);
        }

        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var productIds = await ProductService.Matching(db, db.Products.AsNoTracking().Where(p => p.OrganizationId == organizationId && p.IsActive), code)
            .Select(p => p.Id).Take(20).ToListAsync(cancellationToken);
        var variantIds = await db.ProductVariants.AsNoTracking().Where(v => productIds.Contains(v.ProductId) && v.IsActive).Select(v => v.Id)
            .Take(MaxItems).ToListAsync(cancellationToken);
        return new LabelSearch(await ItemsAsync(db, variantIds, activeOnly: true, cancellationToken), false);
    }

    /// <summary>Every active size and colour of an article.</summary>
    public async Task<IReadOnlyList<LabelItem>> ForArticleAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryPrintLabels);
        await using var db = dbFactory.CreateDbContext();
        var variantIds = await db.ProductVariants.AsNoTracking().Where(v => v.ProductId == productId && v.IsActive).Select(v => v.Id).ToListAsync(cancellationToken);
        return await ItemsAsync(db, variantIds, activeOnly: true, cancellationToken);
    }

    /// <summary>The given sizes and colours (also switched-off ones: a box in the store room still needs its label).</summary>
    public async Task<IReadOnlyList<LabelItem>> ForVariantsAsync(IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(variantIds);
        userContext.Demand(Permissions.InventoryPrintLabels);
        await using var db = dbFactory.CreateDbContext();
        return await ItemsAsync(db, [.. variantIds.Distinct().Take(MaxItems)], activeOnly: false, cancellationToken);
    }

    /// <summary>The pieces of a posted goods receipt: one label per piece received.</summary>
    public async Task<LabelReceiptItems> ForGoodsReceiptAsync(Guid receiptId, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryPrintLabels);
        await using var db = dbFactory.CreateDbContext();
        var receipt = await db.GoodsReceipts.AsNoTracking().Where(r => r.Id == receiptId && r.Status == DocumentStatus.Posted)
            .Select(r => new { r.Id, r.Number }).SingleOrDefaultAsync(cancellationToken) ?? throw new NotFoundException("The goods receipt was not found.");
        var received = (await db.GoodsReceiptLines.AsNoTracking().Where(l => l.GoodsReceiptId == receiptId)
                .Select(l => new { l.ProductVariantId, l.QuantityReceived, l.LineNumber }).ToListAsync(cancellationToken))
            .GroupBy(l => l.ProductVariantId).Select(g => new { VariantId = g.Key, Pieces = g.Sum(l => l.QuantityReceived), First = g.Min(l => l.LineNumber) })
            .OrderBy(g => g.First).ToList();
        var items = (await ItemsAsync(db, [.. received.Select(r => r.VariantId)], activeOnly: false, cancellationToken)).ToDictionary(i => i.VariantId);
        return new LabelReceiptItems(receipt.Id, receipt.Number ?? string.Empty,
            [.. received.Where(r => items.ContainsKey(r.VariantId)).Select(r => items[r.VariantId] with { Copies = Math.Min(r.Pieces, LabelPrintLine.MaxCopies) })]);
    }

    /// <summary>The latest posted goods receipts, newest first.</summary>
    public async Task<IReadOnlyList<LabelReceiptChoice>> GetRecentReceiptsAsync(int take = 50, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryPrintLabels);
        await using var db = dbFactory.CreateDbContext();
        var rows = await db.GoodsReceipts.AsNoTracking().Where(r => r.Status == DocumentStatus.Posted)
            .OrderByDescending(r => r.PostedAtUtc).Take(Math.Clamp(take, 1, 200))
            .Select(r => new
            {
                r.Id, r.Number, r.ReceivedDate,
                Supplier = db.Suppliers.IgnoreQueryFilters().Where(s => s.Id == r.SupplierId).Select(s => s.Name).FirstOrDefault(),
                Pieces = db.GoodsReceiptLines.Where(l => l.GoodsReceiptId == r.Id).Sum(l => l.QuantityReceived),
            })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => new LabelReceiptChoice(r.Id, r.Number ?? string.Empty, r.ReceivedDate, r.Supplier ?? string.Empty, r.Pieces))];
    }

    /// <summary>
    /// Keeps what was printed in the print history: the items as they are in the catalogue now (article, size, colour,
    /// price) and the code printed. A code must be the item's own barcode or SKU, so the history never shows a code
    /// that the till would not find.
    /// </summary>
    public async Task<LabelJobItem> RecordAsync(LabelPrintRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryPrintLabels, cancellationToken);
        if (request.Items is not { Count: > 0 })
        {
            throw new AppValidationException("Choose at least one item to print labels for.");
        }

        if (request.Items.Count > MaxItems)
        {
            throw new AppValidationException($"Print at most {MaxItems} items at a time.");
        }

        if (request.Items.Any(i => i.Copies is < 1 or > LabelPrintLine.MaxCopies))
        {
            throw new AppValidationException($"Print from 1 to {LabelPrintLine.MaxCopies} labels of an item.");
        }

        if (request.Items.Sum(i => i.Copies) > MaxLabelsPerJob)
        {
            throw new AppValidationException($"Print at most {MaxLabelsPerJob:N0} labels at a time.");
        }

        var branch = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Branch;
        var items = (await ItemsAsync(db, [.. request.Items.Select(i => i.VariantId).Distinct()], activeOnly: false, cancellationToken)).ToDictionary(i => i.VariantId);
        var job = Guard.Domain(() => new LabelPrintJob(branch.Id, actor.Session.UserId, actor.Session.DisplayName, now, request.Source, request.Reference?.Trim(),
            request.Layout, string.IsNullOrWhiteSpace(request.Printer) ? null : request.Printer.Trim()));
        foreach (var printed in request.Items)
        {
            var item = items.GetValueOrDefault(printed.VariantId) ?? throw new NotFoundException("An item on the labels was removed. Find it again.");
            var code = string.IsNullOrWhiteSpace(printed.Code) ? null : printed.Code.Trim();
            if (code is not null && code != item.Barcode && !string.Equals(code, item.Sku, StringComparison.Ordinal))
            {
                throw new AppValidationException($"The code {code} is not the barcode or SKU of {item.ArticleNumber}.");
            }

            Guard.Domain(() => job.AddLine(item.VariantId, item.ArticleNumber, item.ProductName, item.Size, item.Colour, item.Price, code, printed.Copies));
        }

        db.LabelPrintJobs.Add(job);
        AuditTrail.Record(db, now, actor.Session, AuditActions.LabelsPrinted, nameof(LabelPrintJob), job.Id.ToString(),
            $"{job.Labels:N0} {(job.Labels == 1 ? "label" : "labels")} of {job.Lines.Count:N0} {(job.Lines.Count == 1 ? "item" : "items")}"
            + (job.Reference is null ? string.Empty : $" ({job.Reference})") + $": {job.Layout}, printer {job.Printer ?? "chosen when printing"}.");
        await db.SaveChangesAsync(cancellationToken);
        return new LabelJobItem(job.Id, job.PrintedAtUtc, job.UserName, job.Source, job.Reference, job.Layout, job.Printer, job.Labels, job.Lines.Count);
    }

    /// <summary>Print jobs of the period (Pakistan days), newest first, at most 500.</summary>
    public async Task<IReadOnlyList<LabelJobItem>> GetHistoryAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryPrintLabels);
        await using var db = dbFactory.CreateDbContext();
        return await db.LabelPrintJobs.AsNoTracking().Where(j => j.PrintedAtUtc >= fromUtc && j.PrintedAtUtc < toUtc)
            .OrderByDescending(j => j.PrintedAtUtc).Take(500)
            .Select(j => new LabelJobItem(j.Id, j.PrintedAtUtc, j.UserName, j.Source, j.Reference, j.Layout, j.Printer, j.Labels,
                db.LabelPrintLines.Count(l => l.LabelPrintJobId == j.Id)))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<LabelJobLine>> GetJobLinesAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryPrintLabels);
        await using var db = dbFactory.CreateDbContext();
        return await db.LabelPrintLines.AsNoTracking().Where(l => l.LabelPrintJobId == jobId).OrderBy(l => l.LineNumber)
            .Select(l => new LabelJobLine(l.LineNumber, l.ProductVariantId, l.ArticleNumber, l.ProductName, l.Size, l.Colour, l.Price, l.Barcode, l.Copies))
            .ToListAsync(cancellationToken);
    }

    /// <summary>The items of an earlier job with the same numbers of labels, as they are now: a price changed since is printed new.</summary>
    public async Task<IReadOnlyList<LabelItem>> ForReprintAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        var lines = await GetJobLinesAsync(jobId, cancellationToken);
        await using var db = dbFactory.CreateDbContext();
        var items = (await ItemsAsync(db, [.. lines.Select(l => l.VariantId).Distinct()], activeOnly: false, cancellationToken)).ToDictionary(i => i.VariantId);
        return [.. lines.Where(l => items.ContainsKey(l.VariantId)).Select(l => items[l.VariantId] with { Copies = l.Copies })];
    }

    public async Task<LabelSetup> GetSetupAsync(CancellationToken cancellationToken = default)
    {
        var session = userContext.Demand(Permissions.InventoryPrintLabels);
        await using var db = dbFactory.CreateDbContext();
        var values = await AppSettingsStore.ReadAsync(db, SettingKeys, cancellationToken);
        var organization = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization;
        return new LabelSetup(Read(values), AppSettingsStore.ParseText(values, AppSettingKeys.LabelPrinter), organization.Name,
            session.HasPermission(Permissions.SettingsManage));
    }

    /// <summary>Saves the label setup for every computer (the label printer itself is chosen per computer in Settings › Devices).</summary>
    public async Task SaveSettingsAsync(LabelSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var actor = userContext.Demand(Permissions.SettingsManage);
        if (settings.Check() is { } error)
        {
            throw new AppValidationException(error);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        async Task Write(string key, string? value) => await AppSettingsStore.WriteAsync(db, key, value, now, cancellationToken);
        await Write(AppSettingKeys.LabelWidth, Number(settings.WidthMm));
        await Write(AppSettingKeys.LabelHeight, Number(settings.HeightMm));
        await Write(AppSettingKeys.LabelStock, settings.Stock.ToString());
        await Write(AppSettingKeys.LabelMargin, Number(settings.MarginMm));
        await Write(AppSettingKeys.LabelGap, Number(settings.GapMm));
        await Write(AppSettingKeys.LabelSheetMargin, Number(settings.SheetMarginMm));
        await Write(AppSettingKeys.LabelDpi, settings.Dpi.ToString(CultureInfo.InvariantCulture));
        await Write(AppSettingKeys.LabelCode, settings.Code.ToString());
        await Write(AppSettingKeys.LabelSkuAsBarcode, AppSettingsStore.Format(settings.SkuAsBarcode));
        await Write(AppSettingKeys.LabelShowLogo, AppSettingsStore.Format(settings.ShowLogo));
        await Write(AppSettingKeys.LabelShowName, AppSettingsStore.Format(settings.ShowName));
        await Write(AppSettingKeys.LabelSheetPrinter, string.IsNullOrWhiteSpace(settings.SheetPrinter) ? null : settings.SheetPrinter.Trim());
        AuditTrail.Record(db, now, actor, AuditActions.LabelSettingsChanged,
            details: $"Labels: {settings.Describe()}, {settings.Dpi} dpi, margin {LabelSettings.Mm(settings.MarginMm)} mm, code {settings.Code}"
                     + (settings.SkuAsBarcode ? ", SKU when there is no barcode" : string.Empty) + ".");
        await db.SaveChangesAsync(cancellationToken);
    }

    internal static LabelSettings Read(IReadOnlyDictionary<string, string> values)
    {
        var fallback = LabelSettings.Default;
        decimal Decimal(string key, decimal value) =>
            decimal.TryParse(AppSettingsStore.ParseText(values, key), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) ? parsed : value;
        bool Flag(string key, bool value) => values.ContainsKey(key) ? AppSettingsStore.ParseBool(values, key) : value;
        var dpi = int.TryParse(AppSettingsStore.ParseText(values, AppSettingKeys.LabelDpi), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedDpi)
            ? parsedDpi
            : fallback.Dpi;
        var read = new LabelSettings(Decimal(AppSettingKeys.LabelWidth, fallback.WidthMm), Decimal(AppSettingKeys.LabelHeight, fallback.HeightMm),
            AppSettingsStore.ParseEnum(values, AppSettingKeys.LabelStock, fallback.Stock), Decimal(AppSettingKeys.LabelMargin, fallback.MarginMm),
            Decimal(AppSettingKeys.LabelGap, fallback.GapMm), Decimal(AppSettingKeys.LabelSheetMargin, fallback.SheetMarginMm), dpi,
            AppSettingsStore.ParseEnum(values, AppSettingKeys.LabelCode, fallback.Code), Flag(AppSettingKeys.LabelSkuAsBarcode, fallback.SkuAsBarcode),
            Flag(AppSettingKeys.LabelShowLogo, fallback.ShowLogo), Flag(AppSettingKeys.LabelShowName, fallback.ShowName),
            AppSettingsStore.ParseText(values, AppSettingKeys.LabelSheetPrinter));

        // A value edited outside the program never stops label printing: the default is used instead.
        return read.Check() is null ? read : fallback;
    }

    private static string Number(decimal value) => value.ToString("0.#", CultureInfo.InvariantCulture);

    private static async Task<List<LabelItem>> ItemsAsync(IAppDbContext db, IReadOnlyCollection<Guid> variantIds, bool activeOnly, CancellationToken cancellationToken)
    {
        if (variantIds.Count == 0)
        {
            return [];
        }

        var variants = await db.ProductVariants.AsNoTracking().Where(v => variantIds.Contains(v.Id) && (!activeOnly || v.IsActive))
            .Select(v => new
            {
                v.Id, v.ProductId, v.Sku, v.SalePrice, v.Width,
                Colour = db.Colours.Where(c => c.Id == v.ColourId).Select(c => c.Name).FirstOrDefault(),
                Size = db.Sizes.Where(s => s.Id == v.SizeId).Select(s => s.Label).FirstOrDefault(),
                SizeOrder = db.Sizes.Where(s => s.Id == v.SizeId).Select(s => s.SortOrder).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);
        var productIds = variants.Select(v => v.ProductId).Distinct().ToList();
        var products = await db.Products.AsNoTracking().IgnoreQueryFilters().Where(p => productIds.Contains(p.Id))
            .Select(p => new { p.Id, p.ArticleNumber, p.NormalizedArticleNumber, p.Name }).ToDictionaryAsync(p => p.Id, cancellationToken);
        var ids = variants.Select(v => v.Id).ToList();
        var barcodes = (await db.ProductBarcodes.AsNoTracking().Where(b => ids.Contains(b.ProductVariantId))
                .Select(b => new { b.ProductVariantId, b.Value, b.Kind, b.IsPrimary, b.CreatedAtUtc }).ToListAsync(cancellationToken))
            .GroupBy(b => b.ProductVariantId).ToDictionary(g => g.Key, g => g.OrderByDescending(b => b.IsPrimary).ThenBy(b => b.CreatedAtUtc).First());
        var available = await ProductService.AvailableAsync(db, ids, cancellationToken);

        // Article, colour and size order (a goods receipt keeps its own order, see ForGoodsReceiptAsync).
        return [.. variants.Where(v => products.ContainsKey(v.ProductId))
            .OrderBy(v => products[v.ProductId].NormalizedArticleNumber).ThenBy(v => v.Colour).ThenBy(v => v.SizeOrder).ThenBy(v => v.Width)
            .Select(v =>
            {
                var product = products[v.ProductId];
                var code = barcodes.GetValueOrDefault(v.Id);
                var size = string.Join(' ', new[] { v.Size, v.Width }.Where(p => !string.IsNullOrWhiteSpace(p)));
                return new LabelItem(v.Id, v.ProductId, product.ArticleNumber, product.Name, size.Length == 0 ? null : size, v.Colour, v.SalePrice, v.Sku, code?.Value,
                    code?.Kind, Math.Max(0, available.GetValueOrDefault(v.Id)));
            })];
    }
}
