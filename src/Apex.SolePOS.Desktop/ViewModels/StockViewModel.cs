using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Media;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>Which number the stock grid shows in each size and colour.</summary>
public enum MatrixMode
{
    Available = 0,
    Reserved = 1,
    Damaged = 2,
    Total = 3,
}

public sealed record StockRow(StockListItem Item, ImageSource? Thumbnail, string Value);

public sealed record StockGridCell(string Text, StockLevel Level, string ToolTip);

public sealed record StockGridRow(string Colour, IReadOnlyList<StockGridCell> Cells, int Total);

public sealed record WarehouseStockRow(WarehouseStock Stock, string Value);

public sealed record StockMovementRow(StockMovementItem Item, string When, string Change, string Cost, string Details);

public sealed record AlertRow(StockAlert Alert, string Value);

/// <summary>
/// The stock screen: every article with its stock, one article's size × colour grid (available, reserved, damaged,
/// total) per location with its price and (for people allowed to see costs) its value, the stock ledger of the
/// article, alerts, and the stock locations.
/// </summary>
public sealed partial class StockViewModel : PageViewModel
{
    private readonly IStockService _stock;
    private readonly IStockAlertService _alerts;
    private readonly IWarehouseService _locations;
    private readonly DialogService _dialogs;
    private readonly DisplayTimeZone _timeZone;
    private ArticleStock? _article;
    private bool _loaded;
    private readonly ShellNavigator _navigator;

    /// <summary>Opens the page ready to search an article.</summary>
    public const string SearchAction = "search";

    /// <summary>Opens the page on its alerts, followed by the kind of alert (a <see cref="StockAlertKind"/> name).</summary>
    public const string AlertsAction = "alerts:";

    /// <summary>Asks the page to put the cursor into the search box.</summary>
    public event EventHandler? SearchRequested;

    public StockViewModel(IStockService stock, IStockAlertService alerts, IWarehouseService locations, CurrentSession session, DialogService dialogs,
        DisplayTimeZone timeZone, ShellNavigator navigator)
    {
        _navigator = navigator;
        _stock = stock;
        _alerts = alerts;
        _locations = locations;
        _dialogs = dialogs;
        _timeZone = timeZone;
        CanSeeCost = session.HasPermission(Permissions.DashboardPurchaseCosts);
        CanManageLocations = session.HasPermission(Permissions.InventoryManageLocations);
        _filter = Filters[0];
        _mode = Modes[0];
        _alertKind = AlertKinds[0];
    }

    public override string Title => "Stock";
    public override string Subtitle => "Stock of every article by size, colour and location. Changes come only from posted documents.";

    public bool CanSeeCost { get; }
    public bool CanManageLocations { get; }

    public ObservableCollection<WarehouseOption> LocationFilters { get; } = [];
    public ObservableCollection<StockRow> Items { get; } = [];
    public ObservableCollection<string> Sizes { get; } = [];
    public ObservableCollection<StockGridRow> Grid { get; } = [];
    public ObservableCollection<int> SizeTotals { get; } = [];
    public ObservableCollection<WarehouseStockRow> ArticleLocations { get; } = [];
    public ObservableCollection<StockMovementRow> Movements { get; } = [];
    public ObservableCollection<AlertRow> Alerts { get; } = [];
    public ObservableCollection<WarehouseItem> Locations { get; } = [];

    public IReadOnlyList<Choice<StockFilter>> Filters { get; } =
    [
        new(StockFilter.All, "All articles"), new(StockFilter.InStock, "In stock"), new(StockFilter.Low, "Low on some sizes"),
        new(StockFilter.OutOfStock, "Out of stock in some sizes"), new(StockFilter.Damaged, "With damaged pieces"),
    ];

    public IReadOnlyList<Choice<MatrixMode>> Modes { get; } =
    [
        new(MatrixMode.Available, "Available"), new(MatrixMode.Reserved, "Reserved"), new(MatrixMode.Damaged, "Damaged"), new(MatrixMode.Total, "Total"),
    ];

    public IReadOnlyList<Choice<StockAlertKind?>> AlertKinds { get; } =
    [
        new(null, "All alerts"),
        .. Enum.GetValues<StockAlertKind>().Select(k => new Choice<StockAlertKind?>(k, StockAlertService.Describe(k))),
    ];

    [ObservableProperty] private int _selectedTab;

    // Stock list
    [ObservableProperty] private string? _search;
    [ObservableProperty] private WarehouseOption? _location;
    [ObservableProperty] private Choice<StockFilter> _filter;
    [ObservableProperty] private int _page = 1;
    [ObservableProperty] private string _pageText = string.Empty;
    [ObservableProperty] private bool _hasPrevious;
    [ObservableProperty] private bool _hasNext;
    [ObservableProperty] private string _totalsText = string.Empty;
    [ObservableProperty] private StockRow? _selected;

    // The selected article
    [ObservableProperty] private bool _hasArticle;
    [ObservableProperty] private ImageSource? _articlePhoto;
    [ObservableProperty] private string _articleHeading = string.Empty;
    [ObservableProperty] private string _articleInfo = string.Empty;
    [ObservableProperty] private string _articlePrice = string.Empty;
    [ObservableProperty] private string _articleCost = string.Empty;
    [ObservableProperty] private string _articleCounts = string.Empty;
    [ObservableProperty] private Choice<MatrixMode> _mode;
    [ObservableProperty] private int _gridTotal;
    [ObservableProperty] private bool _showMovements;

    // Alerts
    [ObservableProperty] private WarehouseOption? _alertLocation;
    [ObservableProperty] private Choice<StockAlertKind?> _alertKind;
    [ObservableProperty] private string _slowDays = StockAlertSettings.Default.SlowMovingDays.ToString(CultureInfo.InvariantCulture);
    [ObservableProperty] private string _deadDays = StockAlertSettings.Default.DeadStockDays.ToString(CultureInfo.InvariantCulture);
    [ObservableProperty] private string _alertSummary = string.Empty;
    private StockAlerts? _alertResult;

    // Locations
    [ObservableProperty] private WarehouseItem? _selectedLocation;
    [ObservableProperty] private string? _newLocationName;
    [ObservableProperty] private string? _renameTo;

    public override async Task LoadAsync()
    {
        var action = _navigator.TakeAction(ModuleKeys.Inventory);
        await LoadStockAsync();
        if (action == SearchAction)
        {
            SelectedTab = 0;
            SearchRequested?.Invoke(this, EventArgs.Empty);
        }
        else if (action?.StartsWith(AlertsAction, StringComparison.Ordinal) == true)
        {
            SelectedTab = 1;
            AlertKind = AlertKinds.FirstOrDefault(k => k.Value?.ToString() == action[AlertsAction.Length..]) ?? AlertKinds[0];
            await LoadAlertsAsync();
        }
    }

    private async Task LoadStockAsync()
    {
        await RunAsync(async () =>
        {
            await LoadLocationFiltersAsync();
            await RefreshLocationsAsync();
            await RefreshListAsync();
            if (_article is { } article)
            {
                await ShowArticleAsync(article.ProductId);
            }

            _loaded = true;
        });
    }

    private async Task LoadLocationFiltersAsync()
    {
        var current = Location?.Id;
        var currentAlert = AlertLocation?.Id;
        var all = new WarehouseOption(Guid.Empty, "All locations", false);
        var warehouses = await _stock.GetWarehousesAsync();
        _loaded = false;
        LocationFilters.Clear();
        LocationFilters.Add(all);
        foreach (var warehouse in warehouses)
        {
            LocationFilters.Add(warehouse);
        }

        Location = LocationFilters.FirstOrDefault(l => l.Id == current) ?? all;
        AlertLocation = LocationFilters.FirstOrDefault(l => l.Id == currentAlert) ?? all;
        _loaded = true;
    }

    partial void OnLocationChanged(WarehouseOption? value) => Reload(resetPage: true, reloadArticle: true);

    partial void OnFilterChanged(Choice<StockFilter> value) => Reload(resetPage: true);

    partial void OnModeChanged(Choice<MatrixMode> value) => BuildGrid();

    partial void OnSelectedChanged(StockRow? value)
    {
        if (value is not null)
        {
            _ = RunAsync(() => ShowArticleAsync(value.Item.ProductId));
        }
    }

    partial void OnAlertKindChanged(Choice<StockAlertKind?> value) => FillAlerts();

    private void Reload(bool resetPage, bool reloadArticle = false)
    {
        if (!_loaded)
        {
            return;
        }

        if (resetPage)
        {
            Page = 1;
        }

        _ = RunAsync(async () =>
        {
            await RefreshListAsync();
            if (reloadArticle && _article is { } article)
            {
                await ShowArticleAsync(article.ProductId);
            }
        });
    }

    private Guid? LocationId => Location is { } l && l.Id != Guid.Empty ? l.Id : null;

    [RelayCommand]
    private void Find() => Reload(resetPage: true);

    [RelayCommand]
    private void NextPage()
    {
        Page++;
        Reload(resetPage: false);
    }

    [RelayCommand]
    private void PreviousPage()
    {
        Page = Math.Max(1, Page - 1);
        Reload(resetPage: false);
    }

    private async Task RefreshListAsync()
    {
        var result = await _stock.SearchStockAsync(new StockQuery(Search?.Trim(), WarehouseId: LocationId, Filter: Filter.Value, Page: Page));
        Items.Clear();
        foreach (var item in result.Items)
        {
            Items.Add(new StockRow(item, ProductPhotos.ToImage(item.Thumbnail, 96), item.Value is { } v ? Amounts.Format(v) : string.Empty));
        }

        var pages = Math.Max(1, (int)Math.Ceiling(result.TotalCount / (double)result.PageSize));
        PageText = result.TotalCount == 0 ? string.Empty : $"Page {result.Page} of {pages} · {result.TotalCount:N0} article(s)";
        HasPrevious = result.Page > 1;
        HasNext = result.Page < pages;
        TotalsText = $"{result.TotalAvailable:N0} pieces available"
            + (result.TotalValue is { } value ? $" · stock value {Amounts.Format(value)}" : string.Empty);

        // An exact article number goes straight to the article.
        var exact = result.Items.Where(i => i.IsExactMatch).ToList();
        if (exact.Count == 1 && !string.IsNullOrWhiteSpace(Search))
        {
            Selected = Items.First(i => i.Item.ProductId == exact[0].ProductId);
        }
    }

    private async Task ShowArticleAsync(Guid productId)
    {
        var article = await _stock.GetArticleStockAsync(productId, LocationId);
        _article = article;
        ArticlePhoto = ProductPhotos.ToImage(article.Thumbnail, 240);
        ArticleHeading = $"{article.ArticleNumber} · {article.Name}";
        ArticleInfo = $"{article.Category}{(article.Brand is null ? string.Empty : " · " + article.Brand)} · counted in {StockUnits.Describe(article.Unit).ToLowerInvariant()}"
            + (article.IsActive ? string.Empty : " · inactive");
        ArticlePrice = article.RetailPriceTo is { } to && to != article.RetailPrice
            ? $"{Amounts.Format(article.RetailPrice)} – {Amounts.Format(to)}"
            : $"{Amounts.Format(article.RetailPrice)}";
        ArticleCost = article.AverageCost is { } cost
            ? $"Average cost {Amounts.Format(cost)} · stock value {Amounts.Format(article.StockValue ?? 0m)}"
            : string.Empty;
        ArticleCounts = $"Available {article.Available:N0} · reserved {article.Reserved:N0} · damaged {article.Damaged:N0} · total {article.Total:N0}"
            + (article.InTransit > 0 ? $" · on the way {article.InTransit:N0}" : string.Empty);
        ArticleLocations.Clear();
        foreach (var warehouse in article.Warehouses)
        {
            ArticleLocations.Add(new WarehouseStockRow(warehouse, warehouse.Value is { } v ? Amounts.Format(v) : string.Empty));
        }

        HasArticle = true;
        BuildGrid();
        if (ShowMovements)
        {
            await LoadMovementsAsync();
        }
        else
        {
            Movements.Clear();
        }
    }

    private void BuildGrid()
    {
        Sizes.Clear();
        Grid.Clear();
        SizeTotals.Clear();
        if (_article is not { } article)
        {
            return;
        }

        var matrix = article.Matrix;
        foreach (var size in matrix.Sizes)
        {
            Sizes.Add(size ?? "One size");
        }

        var totals = new int[matrix.Sizes.Count];
        foreach (var row in matrix.Rows)
        {
            var colour = row.Width is null ? row.Colour : $"{row.Colour} ({row.Width})";
            var cells = new List<StockGridCell>();
            var rowTotal = 0;
            for (var i = 0; i < row.Cells.Count; i++)
            {
                var cell = row.Cells[i];
                if (cell.VariantId is null)
                {
                    cells.Add(new StockGridCell("–", StockLevel.NotStocked, $"{colour} / {Sizes[i]}: not made"));
                    continue;
                }

                var value = Mode.Value switch
                {
                    MatrixMode.Reserved => cell.Reserved,
                    MatrixMode.Damaged => cell.Damaged,
                    MatrixMode.Total => cell.Total,
                    _ => cell.Available,
                };
                var level = Mode.Value == MatrixMode.Available ? cell.Level : value > 0 ? StockLevel.Available : StockLevel.NotStocked;
                var tip = $"{colour} / {Sizes[i]}: {cell.Available} available, {cell.Reserved} reserved, {cell.Damaged} damaged"
                    + (cell.InTransit > 0 ? $", {cell.InTransit} on the way" : string.Empty) + $"; low at {cell.LowAt}"
                    + (cell.IsActive ? string.Empty : " (inactive)");
                cells.Add(new StockGridCell(value.ToString(CultureInfo.InvariantCulture), level, tip));
                rowTotal += value;
                totals[i] += value;
            }

            Grid.Add(new StockGridRow(colour, cells, rowTotal));
        }

        foreach (var total in totals)
        {
            SizeTotals.Add(total);
        }

        GridTotal = totals.Sum();
    }

    [RelayCommand]
    private Task ToggleMovementsAsync()
    {
        ShowMovements = !ShowMovements;
        if (!ShowMovements)
        {
            Movements.Clear();
            return Task.CompletedTask;
        }

        return RunAsync(LoadMovementsAsync);
    }

    private async Task LoadMovementsAsync()
    {
        if (_article is not { } article)
        {
            return;
        }

        var items = await _stock.GetMovementsAsync(article.ProductId, 500);
        Movements.Clear();
        foreach (var item in items)
        {
            var details = $"{item.Warehouse} · {item.State} stock" + (item.User is null ? string.Empty : $" · by {item.User}")
                + (item.Value is { } v ? $" · value {Amounts.Format(v)}" : string.Empty);
            Movements.Add(new StockMovementRow(item, _timeZone.Format(item.OccurredAtUtc, "dd-MMM-yy hh:mm tt"),
                item.QuantityChange.ToString("+#;-#;0", CultureInfo.InvariantCulture), item.UnitCost is { } c ? Amounts.Format(c) : string.Empty, details));
        }
    }

    // ----- Alerts -----

    [RelayCommand]
    private Task LoadAlertsAsync() => RunAsync(async () =>
    {
        if (!int.TryParse(SlowDays, NumberStyles.None, CultureInfo.InvariantCulture, out var slow) ||
            !int.TryParse(DeadDays, NumberStyles.None, CultureInfo.InvariantCulture, out var dead))
        {
            throw new AppValidationException("Type the days as whole numbers.");
        }

        var location = AlertLocation is { } l && l.Id != Guid.Empty ? l.Id : (Guid?)null;
        _alertResult = await _alerts.GetAlertsAsync(location, new StockAlertSettings(slow, dead));
        var parts = Enum.GetValues<StockAlertKind>().Select(k => (Kind: k, Count: _alertResult.Count(k))).Where(p => p.Count > 0)
            .Select(p => $"{StockAlertService.Describe(p.Kind)} {p.Count:N0}");
        AlertSummary = _alertResult.Items.Count == 0 ? "No alerts: stock looks healthy." : string.Join(" · ", parts);
        FillAlerts();
    });

    private void FillAlerts()
    {
        Alerts.Clear();
        if (_alertResult is null)
        {
            return;
        }

        foreach (var alert in _alertResult.Items.Where(a => AlertKind.Value is null || a.Kind == AlertKind.Value))
        {
            Alerts.Add(new AlertRow(alert, alert.Value is { } v ? Amounts.Format(v) : string.Empty));
        }
    }

    // ----- Locations -----

    [RelayCommand]
    private Task LoadLocationsAsync() => RunAsync(RefreshLocationsAsync);

    private async Task RefreshLocationsAsync()
    {
        var id = SelectedLocation?.Id;
        Locations.Clear();
        foreach (var location in await _locations.GetAllAsync(includeInactive: true))
        {
            Locations.Add(location);
        }

        SelectedLocation = Locations.FirstOrDefault(l => l.Id == id);
    }

    partial void OnSelectedLocationChanged(WarehouseItem? value) => RenameTo = value?.Name;

    [RelayCommand]
    private async Task AddLocationAsync()
    {
        if (string.IsNullOrWhiteSpace(NewLocationName))
        {
            ErrorMessage = "Type the name of the new location, for example \"Store room\".";
            return;
        }

        WarehouseItem? created = null;
        if (await RunAsync(async () => created = await _locations.CreateAsync(NewLocationName)))
        {
            NewLocationName = null;
            await RunAsync(async () =>
            {
                await RefreshLocationsAsync();
                await LoadLocationFiltersAsync();
            }, $"Location \"{created!.Name}\" added.");
        }
    }

    [RelayCommand]
    private Task RenameLocationAsync() => LocationActionAsync(id => _locations.RenameAsync(id, RenameTo ?? string.Empty), "Location renamed.");

    [RelayCommand]
    private Task MakeDefaultAsync() => LocationActionAsync(id => _locations.SetDefaultAsync(id), "This is now the main location of the branch: sales take stock from here.");

    [RelayCommand]
    private Task ToggleActiveAsync()
    {
        if (SelectedLocation is not { } location)
        {
            return Task.CompletedTask;
        }

        if (location.IsActive && !_dialogs.Confirm("Switch this location off?", "It disappears from the lists. It must be empty and have no open documents.", "Switch off"))
        {
            return Task.CompletedTask;
        }

        return LocationActionAsync(id => _locations.SetActiveAsync(id, !location.IsActive), location.IsActive ? "Location switched off." : "Location switched on.");
    }

    private async Task LocationActionAsync(Func<Guid, Task> action, string message)
    {
        if (SelectedLocation is not { } location)
        {
            ErrorMessage = "Choose a location in the list first.";
            return;
        }

        if (await RunAsync(() => action(location.Id)))
        {
            await RunAsync(async () =>
            {
                await RefreshLocationsAsync();
                await LoadLocationFiltersAsync();
            }, message);
        }
    }
}
