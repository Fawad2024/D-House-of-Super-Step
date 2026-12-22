using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Media;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>One cell of the stock matrix: pairs of one colour in one size, or a box for opening stock.</summary>
public sealed partial class MatrixCell : ObservableObject
{
    public MatrixCell(StockCell cell, string label)
    {
        VariantId = cell.VariantId;
        Available = cell.Available;
        Level = cell.Level;
        Label = label;
        ToolTip = cell.Level switch
        {
            StockLevel.NotStocked => $"{label}: this size is not made in this colour",
            StockLevel.OutOfStock => $"{label}: out of stock",
            StockLevel.Low => $"{label}: {cell.Available} left (low; reorder at {cell.LowAt})",
            _ => $"{label}: {cell.Available} available",
        } + (cell.IsActive || cell.VariantId is null ? string.Empty : " · switched off");
    }

    public Guid? VariantId { get; }
    public int Available { get; }
    public StockLevel Level { get; }
    public string Label { get; }
    public string ToolTip { get; }
    public bool Exists => VariantId is not null;
    public string Text => VariantId is null ? "–" : Available.ToString(CultureInfo.InvariantCulture);

    [ObservableProperty] private string _quantity = string.Empty;

    /// <summary>True while opening stock is typed in: the cell shows a box instead of the count.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsEntry), nameof(ShowsCount))]
    private bool _isEntering;

    public bool ShowsEntry => IsEntering && Exists;
    public bool ShowsCount => !ShowsEntry;
}

public sealed record MatrixRow(string Colour, IReadOnlyList<MatrixCell> Cells, int Total);

public sealed record VariantRow(VariantDetails Variant, string Price, string Cost, string Barcodes, string Status);

public sealed record PhotoRow(Guid Id, ImageSource? Image, bool IsMain);

public sealed record PriceHistoryRow(string When, string Item, string What, string Old, string New, string By, string Reason);

public sealed record MovementRow(string When, string Movement, string Document, string Item, string Warehouse, string Change, int Balance, string Cost, string By);

/// <summary>
/// One article: its stock matrix (colours × sizes) with opening stock entry, its sizes and colours with prices and
/// barcodes, photos, price history and stock movements. Stock is never typed over: opening stock is posted as a
/// stock adjustment that adds to what is there.
/// </summary>
public sealed partial class ProductDetailsViewModel : ViewModelBase
{
    private readonly IProductService _products;
    private readonly IStockService _stock;
    private readonly DialogService _dialogs;
    private readonly DisplayTimeZone _timeZone;
    private bool _historyLoaded;
    private bool _movementsLoaded;

    private readonly ShellNavigator _navigator;

    public ProductDetailsViewModel(IProductService products, IStockService stock, CurrentSession session, DialogService dialogs, DisplayTimeZone timeZone,
        ShellNavigator navigator)
    {
        _navigator = navigator;
        CanPrintLabels = session.HasPermission(Permissions.InventoryPrintLabels);
        _products = products;
        _stock = stock;
        _dialogs = dialogs;
        _timeZone = timeZone;
        CanEdit = session.HasPermission(Permissions.InventoryEditProduct);
        CanAdd = session.HasPermission(Permissions.InventoryAddProduct);
        CanChangePrices = session.HasPermission(Permissions.InventoryChangePrices);
        CanSeeCost = session.HasPermission(Permissions.DashboardPurchaseCosts);
        CanAdjustStock = session.HasPermission(Permissions.InventoryAdjustStock);
        NeedsApproval = !session.HasPermission(Permissions.InventoryApproveAdjustment);
    }

    public event EventHandler? EditRequested;
    public event EventHandler<Guid>? Duplicated;
    public event EventHandler? Changed;

    public bool CanEdit { get; }
    public bool CanPrintLabels { get; }
    public bool CanAdd { get; }
    public bool CanChangePrices { get; }
    public bool CanSeeCost { get; }
    public bool CanAdjustStock { get; }
    public bool NeedsApproval { get; }
    public bool CanEditVariant => CanEdit || CanChangePrices;

    public ObservableCollection<string> Sizes { get; } = [];
    public ObservableCollection<MatrixRow> Matrix { get; } = [];
    public ObservableCollection<string> SizeTotals { get; } = [];
    public ObservableCollection<WarehouseOption> Warehouses { get; } = [];
    public ObservableCollection<VariantRow> Variants { get; } = [];
    public ObservableCollection<BarcodeItem> SelectedBarcodes { get; } = [];
    public ObservableCollection<PhotoRow> Photos { get; } = [];
    public ObservableCollection<PriceHistoryRow> PriceHistory { get; } = [];
    public ObservableCollection<MovementRow> Movements { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Facts), nameof(PriceText), nameof(CostText), nameof(ToggleActiveText), nameof(HasProduct))]
    private ProductDetails? _product;

    [ObservableProperty] private ImageSource? _mainImage;
    [ObservableProperty] private int _tab;
    [ObservableProperty] private int _matrixTotal;
    [ObservableProperty] private bool _hasMatrix;
    [ObservableProperty] private bool _hasSeveralWarehouses;

    [ObservableProperty] private WarehouseOption? _warehouse;

    // Opening stock.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsViewingStock))]
    private bool _isEnteringStock;

    [ObservableProperty] private string? _stockNotes;
    [ObservableProperty] private string _managerUsername = string.Empty;
    [ObservableProperty] private string _managerPassword = string.Empty;
    [ObservableProperty] private string? _approvalReason;
    [ObservableProperty] private string _entryTotalText = "0 pairs";

    // Selected size/colour.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVariant))]
    private VariantRow? _selectedVariant;

    [ObservableProperty] private string _variantPrice = string.Empty;
    [ObservableProperty] private string _variantCost = string.Empty;
    [ObservableProperty] private string _variantReorder = string.Empty;
    [ObservableProperty] private bool _variantActive;
    [ObservableProperty] private string _newBarcode = string.Empty;
    [ObservableProperty] private string? _barcodePreview;

    // Adding sizes or colours.
    [ObservableProperty] private string _addColours = string.Empty;
    [ObservableProperty] private string _addSizes = string.Empty;
    [ObservableProperty] private string _addWidths = string.Empty;
    [ObservableProperty] private bool _addHalfSizes;

    // Photos.
    [ObservableProperty] private PhotoRow? _selectedPhoto;
    [ObservableProperty] private ImageSource? _largePhoto;

    // Copy as a new article.
    [ObservableProperty] private bool _isDuplicating;
    [ObservableProperty] private string _duplicateArticle = string.Empty;
    [ObservableProperty] private string _duplicateName = string.Empty;

    public bool HasProduct => Product is not null;
    public bool HasVariant => SelectedVariant is not null;
    public bool IsViewingStock => !IsEnteringStock;
    public bool HasOpeningStockEntry => Matrix.SelectMany(r => r.Cells).Any(c => c.Exists);
    public string ToggleActiveText => Product?.IsActive == true ? "Deactivate" : "Activate";

    public string PriceText
    {
        get
        {
            if (Product is null)
            {
                return string.Empty;
            }

            var prices = Product.Variants.Select(v => v.RetailPrice).Distinct().Order().ToList();
            return prices.Count > 1 ? $"{Amounts.Format(prices[0])} – {Amounts.Format(prices[^1])}" : Amounts.Format(Product.RetailPrice);
        }
    }

    public string CostText => Product?.PurchaseCost is { } cost ? Amounts.Format(cost) : string.Empty;

    public string Facts
    {
        get
        {
            if (Product is not { } p)
            {
                return string.Empty;
            }

            var parts = new List<string> { p.Category };
            parts.AddRange(new[] { p.Brand, CatalogText.Gender(p.Gender), p.Material, p.Season, p.Collection }.Where(s => !string.IsNullOrWhiteSpace(s))!);
            var lines = new List<string> { string.Join(" · ", parts) };
            if (p.Supplier is not null)
            {
                lines.Add($"Supplier: {p.Supplier}{(p.SupplierArticleReference is null ? string.Empty : $" (their article {p.SupplierArticleReference})")}");
            }

            var prices = new List<string>();
            if (p.WholesalePrice is { } wholesale)
            {
                prices.Add($"Wholesale {Amounts.Format(wholesale)}");
            }

            if (p.MinimumSalePrice is { } minimum)
            {
                prices.Add($"Lowest selling price {Amounts.Format(minimum)}");
            }

            prices.Add($"Reorder at {p.ReorderLevel ?? 1} {(p.ReorderLevel == 1 || p.ReorderLevel is null ? "pair" : "pairs")}");
            lines.Add(string.Join(" · ", prices));
            lines.Add($"Sizes: {LabelOf(p.SizeSystem)} · Added {_timeZone.Format(p.CreatedAtUtc, "dd-MMM-yyyy")}");
            if (!string.IsNullOrWhiteSpace(p.Notes))
            {
                lines.Add(p.Notes);
            }

            return string.Join(Environment.NewLine, lines);
        }
    }

    private static string LabelOf(SizeSystem system) => system == SizeSystem.FreeSize ? "free size" : $"{SizeLabels.SystemName(system)} sizes";

    public async Task OpenAsync(Guid productId)
    {
        Tab = 0;
        IsEnteringStock = false;
        IsDuplicating = false;
        SelectedVariant = null;
        LargePhoto = null;
        await RunAsync(async () =>
        {
            if (Warehouses.Count == 0)
            {
                foreach (var warehouse in await _stock.GetWarehousesAsync())
                {
                    Warehouses.Add(warehouse);
                }

                HasSeveralWarehouses = Warehouses.Count > 1;
            }

            await LoadProductAsync(productId);
        });
    }

    private async Task LoadProductAsync(Guid productId)
    {
        var selected = SelectedVariant?.Variant.Id;
        Product = await _products.GetDetailsAsync(productId);
        _historyLoaded = _movementsLoaded = false;
        Variants.Clear();
        foreach (var v in Product.Variants)
        {
            Variants.Add(new VariantRow(v, Amounts.Format(v.RetailPrice), Amounts.Format(v.PurchaseCost),
                string.Join(", ", v.Barcodes.Select(b => b.Value)), v.IsActive ? "Active" : "Switched off"));
        }

        SelectedVariant = Variants.FirstOrDefault(v => v.Variant.Id == selected);
        Photos.Clear();
        foreach (var photo in Product.Photos)
        {
            Photos.Add(new PhotoRow(photo.Id, ProductPhotos.ToImage(photo.Thumbnail), Photos.Count == 0));
        }

        MainImage = Photos.Count > 0 ? Photos[0].Image : null;
        await LoadMatrixAsync();
        await LoadTabAsync();
    }

    private async Task LoadMatrixAsync()
    {
        if (Product is null)
        {
            return;
        }

        var matrix = await _stock.GetMatrixAsync(Product.Id, HasSeveralWarehouses ? Warehouse?.Id : null);
        Sizes.Clear();
        foreach (var size in matrix.Sizes)
        {
            Sizes.Add(size);
        }

        Matrix.Clear();
        foreach (var row in matrix.Rows)
        {
            var colour = row.Width is null ? row.Colour : $"{row.Colour} ({row.Width})";
            var cells = row.Cells.Select((c, i) => new MatrixCell(c, $"{colour} / {matrix.Sizes[i]}")).ToList();
            foreach (var cell in cells)
            {
                cell.IsEntering = IsEnteringStock;
                cell.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(MatrixCell.Quantity))
                    {
                        UpdateEntryTotal();
                    }
                };
            }

            Matrix.Add(new MatrixRow(colour, cells, row.Total));
        }

        SizeTotals.Clear();
        foreach (var total in matrix.SizeTotals)
        {
            SizeTotals.Add(total.ToString(CultureInfo.InvariantCulture));
        }

        MatrixTotal = matrix.Total;
        HasMatrix = matrix.Rows.Count > 0;
        OnPropertyChanged(nameof(HasOpeningStockEntry));
        UpdateEntryTotal();
    }

    partial void OnWarehouseChanged(WarehouseOption? value)
    {
        if (Product is not null && !IsEnteringStock)
        {
            _ = RunAsync(LoadMatrixAsync);
        }
    }

    partial void OnTabChanged(int value) => _ = RunAsync(LoadTabAsync);

    private async Task LoadTabAsync()
    {
        if (Product is null)
        {
            return;
        }

        if (Tab == 3 && !_historyLoaded)
        {
            PriceHistory.Clear();
            foreach (var h in await _products.GetPriceHistoryAsync(Product.Id))
            {
                PriceHistory.Add(new PriceHistoryRow(_timeZone.Format(h.ChangedAtUtc), h.Variant, h.PriceType == PriceType.CostPrice ? "Purchase cost" : "Retail price",
                    Amounts.Format(h.OldPrice), Amounts.Format(h.NewPrice), h.ChangedBy ?? string.Empty, h.Reason ?? string.Empty));
            }

            _historyLoaded = true;
        }
        else if (Tab == 4 && !_movementsLoaded)
        {
            Movements.Clear();
            foreach (var m in await _stock.GetMovementsAsync(Product.Id))
            {
                Movements.Add(new MovementRow(_timeZone.Format(m.OccurredAtUtc), m.Movement, m.DocumentNumber ?? string.Empty, m.Variant, m.Warehouse,
                    m.QuantityChange > 0 ? $"+{m.QuantityChange}" : m.QuantityChange.ToString(CultureInfo.InvariantCulture), m.BalanceAfter,
                    Amounts.Format(m.UnitCost), m.User ?? string.Empty));
            }

            _movementsLoaded = true;
        }
    }

    [RelayCommand]
    private void Edit() => EditRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private async Task ToggleActiveAsync()
    {
        if (Product is null)
        {
            return;
        }

        var activate = !Product.IsActive;
        if (!activate && !_dialogs.Confirm($"Deactivate article {Product.ArticleNumber}?",
                "It will no longer be offered for sale and is hidden from the normal product list. Its stock and history stay, and you can activate it again at any time.",
                "Deactivate"))
        {
            return;
        }

        var id = Product.Id;
        if (await RunAsync(async () =>
            {
                await _products.SetActiveAsync(id, activate);
                await LoadProductAsync(id);
            }, activate ? "The article is active again." : "The article is deactivated."))
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    // ---------------- Opening stock ----------------

    [RelayCommand]
    private void StartOpeningStock()
    {
        if (Warehouses.Count == 0)
        {
            ErrorMessage = NoWarehouseMessage;
            return;
        }

        foreach (var cell in Matrix.SelectMany(r => r.Cells))
        {
            cell.Quantity = string.Empty;
        }

        if (Warehouse is null && Warehouses.Count > 0)
        {
            Warehouse = Warehouses.FirstOrDefault(w => w.IsDefault) ?? Warehouses[0];
        }

        StockNotes = null;
        ApprovalReason = null;
        ManagerPassword = string.Empty;
        IsEnteringStock = true;
    }

    [RelayCommand]
    private void CancelOpeningStock()
    {
        IsEnteringStock = false;
        ManagerPassword = string.Empty;
    }

    partial void OnIsEnteringStockChanged(bool value)
    {
        foreach (var cell in Matrix.SelectMany(r => r.Cells))
        {
            cell.IsEntering = value;
        }
    }

    [RelayCommand]
    private void CloseVariant() => SelectedVariant = null;

    public bool HasStockEntry => IsEnteringStock && Matrix.SelectMany(r => r.Cells).Any(c => !string.IsNullOrWhiteSpace(c.Quantity));

    private void UpdateEntryTotal()
    {
        var total = 0;
        foreach (var cell in Matrix.SelectMany(r => r.Cells))
        {
            if (int.TryParse(cell.Quantity, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            {
                total += n;
            }
        }

        EntryTotalText = total == 1 ? "1 pair" : $"{total:N0} pairs";
    }

    private const string NoWarehouseMessage =
        "This branch has no stock location yet, so stock cannot be entered. Close and reopen the program; it creates \"Main Store\" automatically.";

    [RelayCommand]
    private async Task PostOpeningStockAsync()
    {
        if (Product is null)
        {
            return;
        }

        if (Warehouses.Count == 0)
        {
            ErrorMessage = NoWarehouseMessage;
            return;
        }

        var lines = new List<OpeningStockLine>();
        foreach (var cell in Matrix.SelectMany(r => r.Cells).Where(c => c.Exists && !string.IsNullOrWhiteSpace(c.Quantity)))
        {
            if (!int.TryParse(cell.Quantity.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var quantity) || quantity > 100_000)
            {
                ErrorMessage = $"Enter a whole number of pairs for {cell.Label}.";
                return;
            }

            if (quantity > 0)
            {
                lines.Add(new OpeningStockLine(cell.VariantId!.Value, quantity));
            }
        }

        if (lines.Count == 0)
        {
            ErrorMessage = "Type the number of pairs in at least one box.";
            return;
        }

        ManagerApprovalRequest? approval = null;
        if (NeedsApproval)
        {
            if (string.IsNullOrWhiteSpace(ManagerUsername) || string.IsNullOrEmpty(ManagerPassword))
            {
                ErrorMessage = "A manager must approve opening stock: enter the manager's username and password.";
                return;
            }

            approval = new ManagerApprovalRequest(Permissions.InventoryApproveAdjustment, "Opening stock", ManagerUsername.Trim(), ManagerPassword,
                string.IsNullOrWhiteSpace(ApprovalReason) ? null : ApprovalReason.Trim());
        }

        var warehouse = Warehouse ?? Warehouses[0];
        var pairs = lines.Sum(l => l.Quantity);
        if (!_dialogs.Confirm("Add this opening stock?",
                $"{pairs:N0} {(pairs == 1 ? "pair" : "pairs")} of article {Product.ArticleNumber} will be added to {warehouse.Name}. " +
                "This is recorded as a stock adjustment and cannot be edited afterwards; a mistake is corrected with another adjustment.",
                "Add stock"))
        {
            return;
        }

        OpeningStockResult? result = null;
        var id = Product.Id;
        var ok = await RunAsync(async () =>
        {
            result = await _stock.PostOpeningStockAsync(new OpeningStockRequest(id, warehouse.Id, lines, StockNotes), approval);
            IsEnteringStock = false;
            await LoadProductAsync(id);
        });
        ManagerPassword = string.Empty;
        if (ok && result is not null)
        {
            StatusMessage = $"Opening stock {result.DocumentNumber} added: {result.Pairs:N0} {(result.Pairs == 1 ? "pair" : "pairs")} in {result.Lines} {(result.Lines == 1 ? "size and colour" : "sizes and colours")}.";
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    // ---------------- Sizes and colours ----------------

    partial void OnSelectedVariantChanged(VariantRow? value)
    {
        SelectedBarcodes.Clear();
        NewBarcode = string.Empty;
        if (value is null)
        {
            BarcodePreview = null;
            return;
        }

        var v = value.Variant;
        VariantPrice = Amounts.Edit(v.RetailPrice);
        VariantCost = Amounts.Edit(v.PurchaseCost);
        VariantReorder = v.ReorderLevel?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        VariantActive = v.IsActive;
        foreach (var barcode in v.Barcodes)
        {
            SelectedBarcodes.Add(barcode);
        }

        BarcodePreview = v.Barcodes.FirstOrDefault(b => b.IsPrimary)?.Value ?? v.Sku;
    }

    [RelayCommand]
    private async Task SaveVariantAsync()
    {
        if (SelectedVariant is null || Product is null)
        {
            return;
        }

        if (!Amounts.TryParse(VariantPrice, out var price))
        {
            ErrorMessage = "Enter the retail price in rupees.";
            return;
        }

        decimal? cost = null;
        if (CanSeeCost && !string.IsNullOrWhiteSpace(VariantCost))
        {
            if (!Amounts.TryParse(VariantCost, out var parsed))
            {
                ErrorMessage = "Enter the purchase cost in rupees.";
                return;
            }

            cost = parsed;
        }

        int? reorder = null;
        if (!string.IsNullOrWhiteSpace(VariantReorder))
        {
            if (!int.TryParse(VariantReorder.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var level))
            {
                ErrorMessage = "Enter the reorder level as a whole number of pairs.";
                return;
            }

            reorder = level;
        }

        var variantId = SelectedVariant.Variant.Id;
        var productId = Product.Id;
        if (await RunAsync(async () =>
            {
                await _products.UpdateVariantAsync(variantId, new VariantUpdate(price, cost, reorder, VariantActive));
                await LoadProductAsync(productId);
            }, "The size and colour is saved."))
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    [RelayCommand]
    private async Task AddBarcodeAsync()
    {
        if (SelectedVariant is null || Product is null || string.IsNullOrWhiteSpace(NewBarcode))
        {
            ErrorMessage = "Scan or type the barcode printed on the box.";
            return;
        }

        var variantId = SelectedVariant.Variant.Id;
        var productId = Product.Id;
        var code = NewBarcode;
        await RunAsync(async () =>
        {
            await _products.AddBarcodeAsync(variantId, code);
            await LoadProductAsync(productId);
        }, "The barcode is added.");
    }

    [RelayCommand]
    private async Task RemoveBarcodeAsync(BarcodeItem? barcode)
    {
        if (barcode is null || Product is null ||
            !_dialogs.Confirm("Remove this barcode?", $"Scanning {barcode.Value} will no longer find this article.", "Remove", destructive: true))
        {
            return;
        }

        var productId = Product.Id;
        await RunAsync(async () =>
        {
            await _products.RemoveBarcodeAsync(barcode.Id);
            await LoadProductAsync(productId);
        }, "The barcode is removed.");
    }

    [RelayCommand]
    private async Task GenerateBarcodesAsync()
    {
        if (Product is null)
        {
            return;
        }

        var productId = Product.Id;
        var created = 0;
        if (await RunAsync(async () =>
            {
                created = await _products.GenerateBarcodesAsync(productId);
                await LoadProductAsync(productId);
            }))
        {
            StatusMessage = created == 0
                ? "Every size and colour already has a barcode."
                : $"{created} Code 128 {(created == 1 ? "barcode was" : "barcodes were")} created from the item codes (SKU).";
        }
    }

    [RelayCommand]
    private async Task AddVariantsAsync()
    {
        if (Product is null)
        {
            return;
        }

        VariantPlan plan;
        try
        {
            var sizes = Product.SizeSystem == SizeSystem.FreeSize ? [] : SizeLabels.ParseList(AddSizes, AddHalfSizes);
            var widths = ProductFormViewModel.SplitNames(AddWidths);
            plan = new VariantPlan(Product.SizeSystem, ProductFormViewModel.SplitNames(AddColours), sizes, widths.Count == 0 ? null : widths);
        }
        catch (Domain.Common.DomainException ex)
        {
            ErrorMessage = ex.Message;
            return;
        }

        if (plan.Colours.Count == 0 && plan.Sizes.Count == 0 && plan.Widths is null)
        {
            ErrorMessage = "Type the colours and/or sizes to add.";
            return;
        }

        var productId = Product.Id;
        VariantsAdded? added = null;
        if (await RunAsync(async () =>
            {
                added = await _products.AddVariantsAsync(productId, plan);
                await LoadProductAsync(productId);
            }))
        {
            AddColours = AddSizes = AddWidths = string.Empty;
            StatusMessage = added!.Created == 0
                ? "Those sizes and colours already exist."
                : $"{added.Created} {(added.Created == 1 ? "item" : "items")} added{(added.AlreadyExisted > 0 ? $"; {added.AlreadyExisted} already existed" : string.Empty)}.";
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    // ---------------- Photos ----------------

    partial void OnSelectedPhotoChanged(PhotoRow? value)
    {
        LargePhoto = null;
        if (value is not null)
        {
            _ = RunAsync(async () => LargePhoto = ProductPhotos.ToImage(await _products.GetPhotoAsync(value.Id), 900));
        }
    }

    [RelayCommand]
    private async Task AddPhotosAsync()
    {
        if (Product is null)
        {
            return;
        }

        var files = _dialogs.PickImageFiles("Choose photos of the article");
        if (files.Count == 0)
        {
            return;
        }

        var productId = Product.Id;
        if (await RunAsync(async () =>
            {
                foreach (var file in files)
                {
                    var photo = await Task.Run(() => ProductPhotos.Prepare(file));
                    await _products.AddPhotoAsync(productId, photo);
                }

                await LoadProductAsync(productId);
            }, files.Count == 1 ? "The photo is added." : $"{files.Count} photos are added."))
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    [RelayCommand]
    private async Task MakeMainPhotoAsync(PhotoRow? photo)
    {
        if (photo is null || Product is null)
        {
            return;
        }

        var productId = Product.Id;
        if (await RunAsync(async () =>
            {
                await _products.SetMainPhotoAsync(photo.Id);
                await LoadProductAsync(productId);
            }, "That photo now shows in the product list."))
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    [RelayCommand]
    private async Task RemovePhotoAsync(PhotoRow? photo)
    {
        if (photo is null || Product is null || !_dialogs.Confirm("Remove this photo?", "The photo is deleted from the article.", "Remove", destructive: true))
        {
            return;
        }

        var productId = Product.Id;
        if (await RunAsync(async () =>
            {
                await _products.RemovePhotoAsync(photo.Id);
                await LoadProductAsync(productId);
            }, "The photo is removed."))
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    // ---------------- Copy as a new article ----------------

    [RelayCommand]
    private void StartDuplicate()
    {
        DuplicateArticle = string.Empty;
        DuplicateName = Product?.Name ?? string.Empty;
        IsDuplicating = true;
    }

    [RelayCommand]
    private void CancelDuplicate() => IsDuplicating = false;

    [RelayCommand]
    private async Task DuplicateAsync()
    {
        if (Product is null)
        {
            return;
        }

        if (ArticleNumber.Check(DuplicateArticle) is { } error)
        {
            ErrorMessage = error;
            return;
        }

        var sourceId = Product.Id;
        Guid copy = default;
        if (await RunAsync(async () => copy = await _products.DuplicateAsync(sourceId, DuplicateArticle, DuplicateName)))
        {
            IsDuplicating = false;
            Duplicated?.Invoke(this, copy);
        }
    }

    public void ClearSecrets() => ManagerPassword = string.Empty;

    /// <summary>Opens Barcode and Labels with every size and colour of the article.</summary>
    [RelayCommand]
    private void PrintArticleLabels()
    {
        if (Product is { } product)
        {
            _navigator.NavigateTo(ModuleKeys.Barcodes, LabelsViewModel.ArticleAction + product.Id.ToString());
        }
    }

    /// <summary>Opens Barcode and Labels with the chosen size and colour.</summary>
    [RelayCommand]
    private void PrintVariantLabel()
    {
        if (SelectedVariant is { } row)
        {
            _navigator.NavigateTo(ModuleKeys.Barcodes, LabelsViewModel.VariantAction + row.Variant.Id.ToString());
        }
        else
        {
            ErrorMessage = "Choose a size and colour first.";
        }
    }
}
