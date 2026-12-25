using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Threading;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public enum ProductsMode
{
    List,
    Form,
    Details,
    Import,
}

public enum BulkTarget
{
    RetailPrice,
    PurchaseCost,
}

/// <summary>A row of the product list; the check box selects it for bulk price changes.</summary>
public sealed partial class ProductRow(ProductListItem item, ImageSource? thumbnail) : ObservableObject
{
    public ProductListItem Item { get; } = item;
    public ImageSource? Thumbnail { get; } = thumbnail;
    public string Price => Item.HighestRetailPrice is { } highest ? $"{Amounts.Format(Item.RetailPrice)} – {Amounts.Format(highest)}" : Amounts.Format(Item.RetailPrice);
    public string Cost => Amounts.Format(Item.PurchaseCost);
    public string Status => Item.IsActive ? "Active" : "Inactive";

    [ObservableProperty] private bool _isChecked;
}

public sealed record ImportRow(int RowNumber, string Article, string Name, string Item, string Status, string Message, ImportRowStatus Kind);

/// <summary>
/// Products: the article list (searched by article number first), the Add/Change form, an article's page, bulk
/// price and cost changes, and Excel import (with a preview) and export. Every action is checked again by the
/// application services; the buttons shown only follow the person's permissions.
/// </summary>
public sealed partial class ProductsViewModel : PageViewModel
{
    private static readonly NamedOption AllCategories = new(Guid.Empty, "All categories");
    private readonly IProductService _products;
    private readonly ICatalogService _catalog;
    private readonly IProductImportService _import;
    private readonly DialogService _dialogs;
    private readonly DisplayTimeZone _timeZone;
    private readonly TimeProvider _timeProvider;
    private readonly DispatcherTimer _searchDelay;
    private IReadOnlyList<Application.Abstractions.ProductSheetRow> _importRows = [];
    private bool _loaded;
    private bool _suppressSearch;
    private readonly ShellNavigator _navigator;

    /// <summary>Opens the page with an empty article form.</summary>
    public const string AddAction = "add";

    public ProductsViewModel(ShellNavigator navigator, IProductService products, ICatalogService catalog, IStockService stock, IProductImportService import,
        CurrentSession session, DialogService dialogs, DisplayTimeZone timeZone, TimeProvider timeProvider)
    {
        _navigator = navigator;
        _timeZone = timeZone;
        _timeProvider = timeProvider;
        _products = products;
        _catalog = catalog;
        _import = import;
        _dialogs = dialogs;
        CanAdd = session.HasPermission(Permissions.InventoryAddProduct);
        CanChangePrices = session.HasPermission(Permissions.InventoryChangePrices);
        CanSeeCost = session.HasPermission(Permissions.DashboardPurchaseCosts);
        CanExport = session.HasPermission(Permissions.DataExport);
        Form = new ProductFormViewModel(products, dialogs, CanSeeCost);
        Details = new ProductDetailsViewModel(products, stock, session, dialogs, timeZone, navigator);
        BulkTargets = CanSeeCost
            ? [new(BulkTarget.RetailPrice, "Retail price"), new(BulkTarget.PurchaseCost, "Purchase cost")]
            : [new(BulkTarget.RetailPrice, "Retail price")];
        BulkTargetChoice = BulkTargets[0];
        BulkModeChoice = BulkModes[0];
        StatusChoice = Statuses[0];
        Categories.Add(AllCategories);
        CategoryChoice = AllCategories;

        _searchDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _searchDelay.Tick += async (_, _) =>
        {
            _searchDelay.Stop();
            await LoadPageAsync(1);
        };

        Form.Saved += async (_, id) => await OpenDetailsAsync(id, refreshList: true);
        Form.Cancelled += (_, _) => Mode = Form.IsNew || Details.Product is null ? ProductsMode.List : ProductsMode.Details;
        Details.EditRequested += (_, _) => StartEdit();
        Details.Duplicated += async (_, id) =>
        {
            await OpenDetailsAsync(id, refreshList: true);
            Details.StatusMessage = "The copy is created with the same sizes, colours, prices and photos, and no stock.";
        };
        Details.Changed += (_, _) => _listIsStale = true;
    }

    public override string Title => "Products";
    public override string Subtitle => "Articles with their sizes, colours, prices and stock. Search by article number, name or barcode.";

    public override bool HasUnsavedChanges =>
        (Mode == ProductsMode.Form && Form.IsDirty) || (Mode == ProductsMode.Details && Details.HasStockEntry) || (Mode == ProductsMode.Import && _importRows.Count > 0);

    public bool CanAdd { get; }
    public bool CanChangePrices { get; }
    public bool CanSeeCost { get; }
    public bool CanExport { get; }
    public ProductFormViewModel Form { get; }
    public ProductDetailsViewModel Details { get; }

    public ObservableCollection<ProductRow> Rows { get; } = [];
    public ObservableCollection<NamedOption> Categories { get; } = [];
    public ObservableCollection<ImportRow> ImportRows { get; } = [];

    public IReadOnlyList<Choice<ProductStatusFilter>> Statuses { get; } =
        [new(ProductStatusFilter.Active, "Active"), new(ProductStatusFilter.Inactive, "Inactive"), new(ProductStatusFilter.All, "Active and inactive")];

    public IReadOnlyList<Choice<BulkTarget>> BulkTargets { get; }

    public IReadOnlyList<Choice<PriceChangeMode>> BulkModes { get; } =
        [new(PriceChangeMode.SetTo, "Set to (Rs)"), new(PriceChangeMode.ChangeByAmount, "Increase / decrease by (Rs)"), new(PriceChangeMode.ChangeByPercent, "Increase / decrease by (%)")];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsList), nameof(IsForm), nameof(IsDetails), nameof(IsImport))]
    private ProductsMode _mode;

    [ObservableProperty] private string? _searchText;
    [ObservableProperty] private NamedOption _categoryChoice;
    [ObservableProperty] private Choice<ProductStatusFilter> _statusChoice;
    [ObservableProperty] private ProductRow? _selectedRow;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageText))]
    [NotifyCanExecuteChangedFor(nameof(PreviousPageCommand), nameof(NextPageCommand))]
    private int _page = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageText))]
    [NotifyCanExecuteChangedFor(nameof(NextPageCommand))]
    private int _pageCount = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageText))]
    private int _totalCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChecked), nameof(CheckedText))]
    private int _checkedCount;

    [ObservableProperty] private Choice<BulkTarget> _bulkTargetChoice;
    [ObservableProperty] private Choice<PriceChangeMode> _bulkModeChoice;
    [ObservableProperty] private string _bulkValue = string.Empty;
    [ObservableProperty] private string? _bulkReason;
    [ObservableProperty] private string _importSummary = string.Empty;
    [ObservableProperty] private string _importFileName = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ImportButtonText))]
    private int _importReady;

    public string ImportButtonText => ImportReady == 1 ? "Import 1 new article" : $"Import {ImportReady:N0} new articles";

    private bool _listIsStale;

    public bool IsList => Mode == ProductsMode.List;
    public bool IsForm => Mode == ProductsMode.Form;
    public bool IsDetails => Mode == ProductsMode.Details;
    public bool IsImport => Mode == ProductsMode.Import;
    public bool HasChecked => CheckedCount > 0;
    public bool HasSearch => !string.IsNullOrWhiteSpace(SearchText);
    /// <summary>True when the search or a filter narrows the list (an empty list then means "nothing matches", not "no articles yet").</summary>
    public bool IsFiltered => HasSearch || CategoryChoice.Id != Guid.Empty || StatusChoice.Value != ProductStatusFilter.Active;
    public string EmptyHeading => IsFiltered ? "No articles found" : "No articles yet";
    public string EmptyMessage => IsFiltered
        ? "No article matches. Check the article number, clear the search or change the filters, or add the article."
        : "Add the shop's first article, or import a list of articles from Excel.";
    public string CheckedText => CheckedCount == 1 ? "1 article selected" : $"{CheckedCount} articles selected";

    public string PageText => TotalCount == 0
        ? "No articles"
        : $"Page {Page} of {PageCount} · {TotalCount:N0} {(TotalCount == 1 ? "article" : "articles")}";

    public override async Task LoadAsync()
    {
        var add = _navigator.TakeAction(ModuleKeys.Products) == AddAction && CanAdd && !HasUnsavedChanges;
        await LoadModeAsync();
        if (add)
        {
            AddArticle();
        }
    }

    private async Task LoadModeAsync()
    {
        if (!_loaded)
        {
            _loaded = true;
            await RunAsync(LoadLookupsAsync);
            await LoadPageAsync(1);
            return;
        }

        switch (Mode)
        {
            case ProductsMode.List:
                await RunAsync(LoadLookupsAsync);
                await LoadPageAsync(Page);
                break;
            case ProductsMode.Details when Details.Product is not null && !Details.HasStockEntry:
                await Details.OpenAsync(Details.Product.Id);
                break;
        }
    }

    public override void OnNavigatedFrom()
    {
        Details.ClearSecrets();
        _searchDelay.Stop();
    }

    /// <summary>F3 from anywhere: back to the list with the search box ready.</summary>
    public void ShowSearch()
    {
        if (Mode != ProductsMode.Form && !(Mode == ProductsMode.Details && Details.HasStockEntry) && Mode != ProductsMode.Import)
        {
            Mode = ProductsMode.List;
        }
    }

    private async Task LoadLookupsAsync()
    {
        var lookups = await _catalog.GetLookupsAsync();
        Form.SetLookups(lookups);
        var selected = CategoryChoice.Id;
        _suppressSearch = true;
        Categories.Clear();
        Categories.Add(AllCategories);
        foreach (var category in lookups.Categories)
        {
            Categories.Add(category);
        }

        CategoryChoice = Categories.FirstOrDefault(c => c.Id == selected) ?? AllCategories;
        _suppressSearch = false;
    }

    private ProductQuery Query(int page) => new(SearchText, CategoryChoice.Id == Guid.Empty ? null : CategoryChoice.Id, StatusChoice.Value, page);

    private async Task LoadPageAsync(int page)
    {
        await RunAsync(async () =>
        {
            var result = await _products.SearchAsync(Query(page));
            foreach (var row in Rows)
            {
                row.PropertyChanged -= OnRowChanged;
            }

            Rows.Clear();
            foreach (var item in result.Items)
            {
                var row = new ProductRow(item, ProductPhotos.ToImage(item.Thumbnail, 96));
                row.PropertyChanged += OnRowChanged;
                Rows.Add(row);
            }

            Page = result.Page;
            PageCount = result.PageCount;
            TotalCount = result.TotalCount;
            OnPropertyChanged(nameof(EmptyHeading));
            OnPropertyChanged(nameof(EmptyMessage));
            CheckedCount = 0;
            _listIsStale = false;
        });
    }

    private void OnRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProductRow.IsChecked))
        {
            CheckedCount = Rows.Count(r => r.IsChecked);
        }
    }

    partial void OnSearchTextChanged(string? value)
    {
        OnPropertyChanged(nameof(HasSearch));
        RestartSearch();
    }

    partial void OnCategoryChoiceChanged(NamedOption value) => RestartSearch();

    partial void OnStatusChoiceChanged(Choice<ProductStatusFilter> value) => RestartSearch();

    private void RestartSearch()
    {
        if (_suppressSearch || !_loaded)
        {
            return;
        }

        _searchDelay.Stop();
        _searchDelay.Start();
    }

    /// <summary>Enter in the search box (or a barcode scanner): an exact article number, SKU or barcode opens the article.</summary>
    [RelayCommand]
    private async Task SearchNowAsync()
    {
        _searchDelay.Stop();
        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            Guid? exact = null;
            await RunAsync(async () => exact = await _products.FindExactAsync(SearchText));
            if (exact is { } id)
            {
                await OpenDetailsAsync(id, refreshList: false);
                await LoadPageAsync(1);
                return;
            }
        }

        await LoadPageAsync(1);
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = null;

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private Task PreviousPageAsync() => LoadPageAsync(Page - 1);

    private bool CanGoBack() => Page > 1;

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private Task NextPageAsync() => LoadPageAsync(Page + 1);

    private bool CanGoForward() => Page < PageCount;

    [RelayCommand]
    private Task OpenRowAsync(ProductRow? row) => row is null ? Task.CompletedTask : OpenDetailsAsync(row.Item.Id, refreshList: false);

    private async Task OpenDetailsAsync(Guid id, bool refreshList)
    {
        Mode = ProductsMode.Details;
        await Details.OpenAsync(id);
        if (refreshList)
        {
            _listIsStale = true;
            await RunAsync(LoadLookupsAsync);
        }
    }

    [RelayCommand]
    private async Task BackToListAsync()
    {
        if (Mode == ProductsMode.Details && Details.HasStockEntry &&
            !_dialogs.Confirm("Leave without adding the stock?", "The quantities you typed are not saved.", "Leave", "Stay"))
        {
            return;
        }

        Details.ClearSecrets();
        Mode = ProductsMode.List;
        if (_listIsStale)
        {
            await LoadPageAsync(Page);
        }
    }

    [RelayCommand]
    private void AddArticle()
    {
        // A searched article number that does not exist yet is offered as the new article's number.
        var suggested = !string.IsNullOrWhiteSpace(SearchText) && TotalCount == 0 && Domain.Catalog.ArticleNumber.Check(SearchText) is null ? SearchText : null;
        Form.StartNew(suggested);
        Mode = ProductsMode.Form;
    }

    private void StartEdit()
    {
        if (Details.Product is null)
        {
            return;
        }

        Form.StartEdit(Details.Product);
        Mode = ProductsMode.Form;
    }

    // ---------------- Bulk prices ----------------

    [RelayCommand]
    private void ClearChecks()
    {
        foreach (var row in Rows)
        {
            row.IsChecked = false;
        }
    }

    [RelayCommand]
    private void CheckAll()
    {
        foreach (var row in Rows)
        {
            row.IsChecked = true;
        }
    }

    [RelayCommand]
    private async Task ApplyBulkAsync()
    {
        var ids = Rows.Where(r => r.IsChecked).Select(r => r.Item.Id).ToList();
        if (ids.Count == 0)
        {
            return;
        }

        var mode = BulkModeChoice.Value;
        var text = (BulkValue ?? string.Empty).Replace("%", string.Empty, StringComparison.Ordinal);
        if (!Amounts.TryParse(text, out var value) || (mode == PriceChangeMode.SetTo && value < 0))
        {
            ErrorMessage = mode == PriceChangeMode.ChangeByPercent ? "Enter the percentage, e.g. 10 or -5." : "Enter the amount in rupees, e.g. 500 or -200.";
            return;
        }

        var target = BulkTargetChoice.Value;
        var what = target == BulkTarget.RetailPrice ? "retail prices" : "purchase costs";
        var how = mode switch
        {
            PriceChangeMode.SetTo => $"set to {Amounts.Format(value)}",
            PriceChangeMode.ChangeByAmount => value >= 0 ? $"increased by {Amounts.Format(value)}" : $"decreased by {Amounts.Format(-value)}",
            _ => value >= 0 ? $"increased by {value:0.##}%" : $"decreased by {-value:0.##}%",
        };
        if (!_dialogs.Confirm($"Change the {what}?",
                $"The {what} of every size and colour of {CheckedText.Replace(" selected", string.Empty, StringComparison.Ordinal)} will be {how}. " +
                "Each change is kept in the price history.", "Change"))
        {
            return;
        }

        var change = new PriceChange(mode, value);
        BulkPriceResult? result = null;
        if (await RunAsync(async () => result = target == BulkTarget.RetailPrice
                ? await _products.BulkChangeRetailPricesAsync(ids, change, BulkReason)
                : await _products.BulkChangeCostsAsync(ids, change, BulkReason)))
        {
            BulkValue = string.Empty;
            BulkReason = null;
            await LoadPageAsync(Page);
            StatusMessage = result!.VariantsChanged == 0
                ? "Nothing changed: the prices were already like that."
                : $"{what[..1].ToUpperInvariant()}{what[1..]} changed for {result.VariantsChanged} sizes and colours of {result.Products} {(result.Products == 1 ? "article" : "articles")}.";
        }
    }

    // ---------------- Excel ----------------

    [RelayCommand]
    private async Task DownloadTemplateAsync()
    {
        var path = _dialogs.PickSpreadsheetToSave("Save the product import template", "Product import template.xlsx");
        if (path is null)
        {
            return;
        }

        if (await RunAsync(async () =>
            {
                await using var file = File.Create(path);
                await _import.WriteTemplateAsync(file);
            }, $"The template is saved as {Path.GetFileName(path)}. Fill in one row per size and colour, then use Import from Excel."))
        {
            OfferToOpen(path);
        }
    }

    [RelayCommand]
    private async Task ExportAsync()
    {
        var path = _dialogs.PickSpreadsheetToSave("Export products to Excel", $"Products {_timeZone.ToLocal(_timeProvider.GetUtcNow().UtcDateTime):yyyy-MM-dd}.xlsx");
        if (path is null)
        {
            return;
        }

        var count = 0;
        var query = Query(1);
        if (await RunAsync(async () =>
            {
                await using var file = File.Create(path);
                count = await _import.ExportAsync(file, query);
            }))
        {
            StatusMessage = $"{count:N0} {(count == 1 ? "row" : "rows")} (one per size and colour) saved to {Path.GetFileName(path)}.";
            OfferToOpen(path);
        }
    }

    private void OfferToOpen(string path)
    {
        if (_dialogs.Confirm("Open the file now?", $"{Path.GetFileName(path)} is saved in {Path.GetDirectoryName(path)}.", "Open", "Not now"))
        {
            try
            {
                DialogService.OpenFile(path);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                ErrorMessage = "The file is saved, but no program to open Excel files was found on this computer.";
            }
        }
    }

    [RelayCommand]
    private async Task StartImportAsync()
    {
        var path = _dialogs.PickSpreadsheet("Choose the Excel file with products");
        if (path is null)
        {
            return;
        }

        ImportPreview? preview = null;
        IReadOnlyList<Application.Abstractions.ProductSheetRow> rows = [];
        if (!await RunAsync(async () =>
            {
                rows = await Task.Run(() =>
                {
                    try
                    {
                        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        return _import.ReadFile(file);
                    }
                    catch (IOException)
                    {
                        throw new AppValidationException("The file could not be read. If it is open in Excel, save it and try again.");
                    }
                });
                preview = await _import.PreviewAsync(rows);
            }))
        {
            return;
        }

        _importRows = rows;
        ImportFileName = Path.GetFileName(path);
        ImportRows.Clear();
        foreach (var row in preview!.Rows)
        {
            ImportRows.Add(new ImportRow(row.RowNumber, row.ArticleNumber, row.Name, row.Item, row.Status switch
            {
                ImportRowStatus.Ready => "Ready",
                ImportRowStatus.AlreadyExists => "Already exists",
                _ => "Needs fixing",
            }, row.Message, row.Status));
        }

        ImportReady = preview.ArticlesReady;
        ImportSummary = $"{preview.ArticlesReady} new {(preview.ArticlesReady == 1 ? "article" : "articles")} ({preview.ItemsReady} {(preview.ItemsReady == 1 ? "size and colour" : "sizes and colours")}) ready to import" +
                        (preview.ArticlesExisting > 0 ? $" · {preview.ArticlesExisting} already in the system (skipped)" : string.Empty) +
                        (preview.RowsWithErrors > 0 ? (preview.RowsWithErrors == 1 ? " · 1 row needs fixing (its article is skipped)" : $" · {preview.RowsWithErrors} rows need fixing (their articles are skipped)") : string.Empty);
        Mode = ProductsMode.Import;
    }

    [RelayCommand]
    private async Task ConfirmImportAsync()
    {
        if (_importRows.Count == 0 || ImportReady == 0)
        {
            return;
        }

        ImportResult? result = null;
        var rows = _importRows;
        if (await RunAsync(async () => result = await _import.ImportAsync(rows)))
        {
            _importRows = [];
            ImportRows.Clear();
            Mode = ProductsMode.List;

            // Show the whole list so the imported articles are visible (set quietly: no second, delayed search).
#pragma warning disable MVVMTK0034
            _searchText = null;
#pragma warning restore MVVMTK0034
            OnPropertyChanged(nameof(SearchText));
            OnPropertyChanged(nameof(HasSearch));
            await RunAsync(LoadLookupsAsync);
            await LoadPageAsync(1);
            StatusMessage = $"{result!.ArticlesCreated} {(result.ArticlesCreated == 1 ? "article" : "articles")} with {result.ItemsCreated} {(result.ItemsCreated == 1 ? "size and colour" : "sizes and colours")} imported." +
                            (result.ArticlesSkipped + result.RowsWithErrors > 0 ? " Rows that were skipped are unchanged in your file; fix them and import the file again." : string.Empty);
        }
    }

    [RelayCommand]
    private void CancelImport()
    {
        _importRows = [];
        ImportRows.Clear();
        Mode = ProductsMode.List;
    }
}
