using System.Collections.ObjectModel;
using System.Globalization;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Purchasing;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>A size of the article being entered: what is there now and a box for the quantity.</summary>
public sealed partial class EntryCell : ObservableObject
{
    public EntryCell(StockCell cell, string label, bool showDamaged)
    {
        VariantId = cell.VariantId;
        Shown = showDamaged ? cell.Damaged : cell.Available;
        Level = showDamaged ? (cell.Damaged > 0 ? StockLevel.Available : StockLevel.OutOfStock) : cell.Level;
        Label = label;
        ToolTip = cell.VariantId is null
            ? $"{label}: not made"
            : showDamaged ? $"{label}: {cell.Damaged} damaged" : $"{label}: {cell.Available} available" + (cell.Damaged > 0 ? $", {cell.Damaged} damaged" : string.Empty);
    }

    public Guid? VariantId { get; }

    /// <summary>The pieces there now (available, or damaged when damaged stock is being changed).</summary>
    public int Shown { get; }
    public StockLevel Level { get; }
    public string Label { get; }
    public string ToolTip { get; }
    public bool Exists => VariantId is not null;
    public string ShownText => Exists ? Shown.ToString(CultureInfo.InvariantCulture) : "–";

    [ObservableProperty] private string _quantity = string.Empty;
}

public sealed record EntryRow(string Colour, IReadOnlyList<EntryCell> Cells);

/// <summary>A size and colour put on the list, with the pieces to change.</summary>
/// <param name="ShowSign">True when the pieces can go either way, so the sign is shown (+2 / -1).</param>
/// <param name="UnitCost">The supplier's price each (purchases and orders).</param>
/// <param name="RetailPrice">A new retail price typed with a purchase; null keeps the price.</param>
public sealed record EntryLine(Guid VariantId, string ArticleNumber, string ArticleName, string Item, int Quantity, int Shown, bool ShowSign,
    decimal? UnitCost = null, decimal? RetailPrice = null)
{
    public string QuantityText => Quantity.ToString(ShowSign ? "+#;-#;0" : "#,##0", CultureInfo.InvariantCulture);
    public decimal? LineTotal => UnitCost is { } cost ? Domain.Common.Money.Round(Quantity * cost) : null;
    public string CostText => UnitCost is { } cost ? cost.ToString("#,##0.##", CultureInfo.InvariantCulture) : string.Empty;
    public string LineTotalText => LineTotal is { } total ? total.ToString("#,##0.00", CultureInfo.InvariantCulture) : string.Empty;
    public string RetailText => RetailPrice is { } price ? price.ToString("#,##0.##", CultureInfo.InvariantCulture) : "unchanged";
}

/// <summary>
/// Picks articles and types quantities per size and colour, building a list of lines (used by adjustments and
/// transfers). The article is found by article number, item code (SKU), barcode or name; its colour × size grid shows
/// what is there now in the chosen location.
/// </summary>
public sealed partial class StockEntryViewModel(IProductService products, IStockService stock, Func<Func<Task>, Task<bool>> run) : ObservableObject
{
    private Guid? _productId;
    private string _articleNumber = string.Empty;
    private string _articleName = string.Empty;

    public ObservableCollection<ProductListItem> Matches { get; } = [];
    public ObservableCollection<string> Sizes { get; } = [];
    public ObservableCollection<EntryRow> Rows { get; } = [];
    public ObservableCollection<EntryLine> Lines { get; } = [];

    /// <summary>The location whose stock is shown (set by the page).</summary>
    public Guid? WarehouseId { get; set; }

    /// <summary>True when damaged pieces are being changed (written off or repaired): the grid shows damaged stock.</summary>
    public bool ShowDamaged { get; set; }

    /// <summary>True when + and − are both allowed (corrections); otherwise quantities are plain numbers.</summary>
    public bool AllowMinus { get; set; }

    /// <summary>Purchases and orders: the supplier's price each is typed for the article (and goes with its lines).</summary>
    public bool ShowPrices { get; set; }

    /// <summary>Purchases: a new retail price can be typed with the article.</summary>
    public bool ShowRetail { get; set; }

    /// <summary>Gives the current cost and retail price of the article's sizes (to fill in the price boxes).</summary>
    public Func<Guid, Task<IReadOnlyDictionary<Guid, VariantPrices>>>? PriceLookup { get; set; }

    private decimal? _defaultRetail;

    [ObservableProperty] private string _costText = string.Empty;
    [ObservableProperty] private string _retailText = string.Empty;

    [ObservableProperty] private string? _searchText;
    [ObservableProperty] private ProductListItem? _selectedMatch;
    [ObservableProperty] private string _articleHeading = string.Empty;
    [ObservableProperty] private bool _hasArticle;
    [ObservableProperty] private bool _hasMatches;
    [ObservableProperty] private string _totalText = "Nothing on the list yet.";
    [ObservableProperty] private string? _entryError;

    public bool HasLines => Lines.Count > 0;

    public int TotalPieces => Lines.Sum(l => Math.Abs(l.Quantity));

    /// <summary>Quantities × prices of the lines (purchases and orders).</summary>
    public decimal TotalValue => Lines.Sum(l => l.LineTotal ?? 0);

    partial void OnSelectedMatchChanged(ProductListItem? value)
    {
        if (value is not null)
        {
            _ = run(() => LoadAsync(value.Id));
        }
    }

    [RelayCommand]
    private Task FindAsync() => run(async () =>
    {
        EntryError = null;
        var text = SearchText?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            EntryError = "Type an article number, item code or barcode.";
            return;
        }

        var page = await products.SearchAsync(new ProductQuery(text, PageSize: 20));
        Matches.Clear();
        var exact = page.Items.Where(i => i.IsExactArticleMatch).ToList();
        if (page.Items.Count == 1 || exact.Count == 1)
        {
            HasMatches = false;
            await LoadAsync((exact.Count == 1 ? exact[0] : page.Items[0]).Id);
            return;
        }

        foreach (var item in page.Items)
        {
            Matches.Add(item);
        }

        HasMatches = Matches.Count > 0;
        if (Matches.Count == 0)
        {
            EntryError = $"No article matches \"{text}\".";
        }
    });

    /// <summary>Shows the article's grid again (after the location or the kind of stock changed).</summary>
    public async Task ReloadAsync()
    {
        if (_productId is { } id)
        {
            await LoadAsync(id);
        }
    }

    /// <summary>Shows an article's grid (after it was created on the spot).</summary>
    public Task ShowArticleAsync(Guid productId) => run(() => LoadAsync(productId));

    private async Task LoadAsync(Guid productId)
    {
        var matrix = await stock.GetMatrixAsync(productId, WarehouseId);
        var details = await products.GetDetailsAsync(productId);
        if (ShowPrices && PriceLookup is not null && _productId != productId)
        {
            var prices = (await PriceLookup(productId)).Values.ToList();
            var cost = prices.Where(p => p.CostPrice is not null).GroupBy(p => p.CostPrice).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
            _defaultRetail = prices.GroupBy(p => p.SalePrice).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
            CostText = cost is { } c && c > 0 ? c.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;
            RetailText = _defaultRetail?.ToString("0.##", CultureInfo.InvariantCulture) ?? string.Empty;
        }

        _productId = productId;
        _articleNumber = details.ArticleNumber;
        _articleName = details.Name;
        ArticleHeading = $"{details.ArticleNumber} · {details.Name}";
        Sizes.Clear();
        foreach (var size in matrix.Sizes)
        {
            Sizes.Add(size ?? "One size");
        }

        Rows.Clear();
        foreach (var row in matrix.Rows)
        {
            var colour = row.Width is null ? row.Colour : $"{row.Colour} ({row.Width})";
            Rows.Add(new EntryRow(colour, [.. row.Cells.Select((c, i) => new EntryCell(c, $"{colour} / {Sizes[i]}", ShowDamaged))]));
        }

        HasArticle = true;
        HasMatches = false;
        Matches.Clear();
        SearchText = null;
    }

    /// <summary>Puts the typed quantities on the list (a size already on the list gets the new quantity).</summary>
    [RelayCommand]
    private void AddToList()
    {
        EntryError = null;
        var typed = Rows.SelectMany(r => r.Cells).Where(c => c.Exists && !string.IsNullOrWhiteSpace(c.Quantity)).ToList();
        if (typed.Count == 0)
        {
            EntryError = "Type the number of pieces in at least one size.";
            return;
        }

        var parsed = new List<(EntryCell Cell, int Quantity)>();
        foreach (var cell in typed)
        {
            var style = AllowMinus ? NumberStyles.AllowLeadingSign : NumberStyles.None;
            var text = cell.Quantity.Trim().Replace("+", string.Empty, StringComparison.Ordinal);
            if (!int.TryParse(text, style, CultureInfo.InvariantCulture, out var quantity) || quantity == 0 || Math.Abs(quantity) > StockService.MaxPairsPerLine)
            {
                EntryError = AllowMinus
                    ? $"{cell.Label}: type a whole number, with a minus sign to take pieces out (e.g. 2 or -1)."
                    : $"{cell.Label}: type a whole number of pieces (e.g. 2).";
                return;
            }

            parsed.Add((cell, quantity));
        }

        decimal? unitCost = null;
        decimal? retail = null;
        if (ShowPrices)
        {
            if (!Amounts.TryParse(CostText, out var cost) || cost < 0 || cost > 999_999_999m)
            {
                EntryError = "Type the supplier's price for one piece (e.g. 2000).";
                return;
            }

            unitCost = Math.Round(cost, 4, MidpointRounding.AwayFromZero);
            if (ShowRetail && !string.IsNullOrWhiteSpace(RetailText))
            {
                if (!Amounts.TryParse(RetailText, out var price) || price <= 0 || price > 999_999_999m)
                {
                    EntryError = "Type the retail price for one piece, or leave it as it is.";
                    return;
                }

                retail = price == _defaultRetail ? null : Math.Round(price, 2, MidpointRounding.AwayFromZero);
            }
        }

        foreach (var (cell, quantity) in parsed)
        {
            var existing = Lines.FirstOrDefault(l => l.VariantId == cell.VariantId);
            var line = new EntryLine(cell.VariantId!.Value, _articleNumber, _articleName, cell.Label, quantity, cell.Shown, AllowMinus, unitCost, retail);
            if (existing is null)
            {
                Lines.Add(line);
            }
            else
            {
                Lines[Lines.IndexOf(existing)] = line;
            }

            cell.Quantity = string.Empty;
        }

        Changed();
    }

    [RelayCommand]
    private void RemoveLine(EntryLine? line)
    {
        if (line is not null && Lines.Remove(line))
        {
            Changed();
        }
    }

    /// <summary>Empties the list and the grid (after posting, or when the kind of entry changes).</summary>
    public void Clear()
    {
        Lines.Clear();
        Rows.Clear();
        Sizes.Clear();
        Matches.Clear();
        _productId = null;
        _defaultRetail = null;
        CostText = RetailText = string.Empty;
        HasArticle = HasMatches = false;
        ArticleHeading = string.Empty;
        SearchText = null;
        EntryError = null;
        Changed();
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(HasLines));
        OnPropertyChanged(nameof(TotalPieces));
        OnPropertyChanged(nameof(TotalValue));
        TotalText = Lines.Count == 0
            ? "Nothing on the list yet."
            : $"{Lines.Count} size{(Lines.Count == 1 ? string.Empty : "s")} on the list, {TotalPieces:N0} piece{(TotalPieces == 1 ? string.Empty : "s")} in all"
              + (ShowPrices ? $", worth {Amounts.Format(TotalValue)}." : ".");
        LinesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Raised whenever the list changes (the purchase screen recalculates its totals).</summary>
    public event EventHandler? LinesChanged;
}
