using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public sealed record CountRow(CountListItem Item, string When);

/// <summary>A line of the count sheet: the expected stock and the box for what was counted.</summary>
public sealed partial class CountSheetLine(CountLineItem line, bool editable) : ObservableObject
{
    public CountLineItem Line { get; } = line;
    public Guid VariantId => Line.VariantId;
    public bool IsEditable { get; } = editable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DifferenceText), nameof(HasDifference), nameof(IsCounted), nameof(ValueText))]
    private string _counted = line.Counted?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    public int? CountedValue => int.TryParse(Counted.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
    public bool IsCounted => CountedValue is not null;
    public bool HasDifference => CountedValue is { } c && c != Line.Expected;
    public string DifferenceText => CountedValue is { } c ? (c - Line.Expected).ToString("+#;-#;0", CultureInfo.InvariantCulture) : string.Empty;
    public string ValueText => Line.ValueOf(CountedValue) is { } v && v != 0 ? Amounts.Format(v) : string.Empty;
}

/// <summary>
/// Physical stock counts: start a count sheet for a location (or a category, brand or article), type or scan what is
/// on the shelves, compare with the system and post the differences once a manager approves.
/// </summary>
public sealed partial class StockCountsViewModel : PageViewModel
{
    private readonly IStockCountService _counts;
    private readonly IStockService _stock;
    private readonly ICatalogService _catalog;
    private readonly IProductService _products;
    private readonly DialogService _dialogs;
    private readonly DisplayTimeZone _timeZone;
    private string _savedSnapshot = string.Empty;

    public StockCountsViewModel(IStockCountService counts, IStockService stock, ICatalogService catalog, IProductService products, CurrentSession session,
        DialogService dialogs, DisplayTimeZone timeZone)
    {
        _counts = counts;
        _stock = stock;
        _catalog = catalog;
        _products = products;
        _dialogs = dialogs;
        _timeZone = timeZone;
        CanCount = session.HasPermission(Permissions.InventoryAdjustStock);
        CanApprove = session.HasPermission(Permissions.InventoryApproveCount);
        CanSeeCost = session.HasPermission(Permissions.DashboardPurchaseCosts);
        _scope = Scopes[0];
        LinesView = CollectionViewSource.GetDefaultView(Lines);
        LinesView.Filter = o => o is CountSheetLine line && Matches(line);
    }

    public override string Title => "Stock Counts";
    public override string Subtitle => "Count the shelves, compare with the system and correct the differences.";
    public override bool HasUnsavedChanges => IsSheetOpen && Snapshot() != _savedSnapshot;

    public bool CanCount { get; }
    public bool CanApprove { get; }
    public bool CanSeeCost { get; }

    public ObservableCollection<WarehouseOption> Warehouses { get; } = [];
    public ObservableCollection<NamedOption> ScopeOptions { get; } = [];
    public ObservableCollection<CountRow> Counts { get; } = [];
    public ObservableCollection<CountSheetLine> Lines { get; } = [];
    public ICollectionView LinesView { get; }

    public IReadOnlyList<Choice<CountScopeKind>> Scopes { get; } =
    [
        new(CountScopeKind.All, "Everything in the location"), new(CountScopeKind.Category, "One category"),
        new(CountScopeKind.Brand, "One brand"), new(CountScopeKind.Article, "One article"),
    ];

    [ObservableProperty] private WarehouseOption? _warehouse;
    [ObservableProperty] private Choice<CountScopeKind> _scope;
    [ObservableProperty] private NamedOption? _scopeOption;
    [ObservableProperty] private string? _scopeArticle;
    [ObservableProperty] private bool _includeItemsWithoutStock;
    [ObservableProperty] private bool _needsScopeOption;
    [ObservableProperty] private bool _needsArticle;

    [ObservableProperty] private CountRow? _selected;
    [ObservableProperty] private bool _isSheetOpen;
    [ObservableProperty] private Guid? _sheetId;
    [ObservableProperty] private string _sheetHeading = string.Empty;
    [ObservableProperty] private string _sheetProgress = string.Empty;
    [ObservableProperty] private bool _sheetIsEditable;
    [ObservableProperty] private bool _sheetIsSubmitted;
    [ObservableProperty] private bool _sheetIsOpenDocument;
    [ObservableProperty] private string? _scanText;
    [ObservableProperty] private string? _sheetFilter;
    [ObservableProperty] private bool _onlyDifferences;
    [ObservableProperty] private CountSheetLine? _selectedLine;

    public bool CanApproveSheet => CanApprove && SheetIsOpenDocument;
    public bool CanReopenSheet => CanApprove && SheetIsSubmitted;

    public override async Task LoadAsync()
    {
        await RunAsync(async () =>
        {
            if (Warehouses.Count == 0)
            {
                foreach (var warehouse in await _stock.GetWarehousesAsync())
                {
                    Warehouses.Add(warehouse);
                }

                Warehouse ??= Warehouses.FirstOrDefault();
            }

            await RefreshListAsync();
            if (SheetId is { } id && !HasUnsavedChanges)
            {
                await OpenSheetAsync(id);
            }
        });
    }

    partial void OnScopeChanged(Choice<CountScopeKind> value)
    {
        NeedsScopeOption = value.Value is CountScopeKind.Category or CountScopeKind.Brand;
        NeedsArticle = value.Value == CountScopeKind.Article;
        ScopeOptions.Clear();
        ScopeOption = null;
        if (NeedsScopeOption)
        {
            _ = RunAsync(async () =>
            {
                var options = value.Value == CountScopeKind.Category
                    ? (await _catalog.GetCategoriesAsync()).Where(c => c.IsActive).Select(c => new NamedOption(c.Id, c.Name))
                    : (await _catalog.GetBrandsAsync()).Where(b => b.IsActive).Select(b => new NamedOption(b.Id, b.Name));
                foreach (var option in options)
                {
                    ScopeOptions.Add(option);
                }

                ScopeOption = ScopeOptions.FirstOrDefault();
            });
        }
    }

    partial void OnSheetFilterChanged(string? value) => LinesView.Refresh();

    partial void OnOnlyDifferencesChanged(bool value) => LinesView.Refresh();

    partial void OnSheetIsOpenDocumentChanged(bool value) => OnPropertyChanged(nameof(CanApproveSheet));

    partial void OnSheetIsSubmittedChanged(bool value) => OnPropertyChanged(nameof(CanReopenSheet));

    [RelayCommand]
    private async Task StartAsync()
    {
        if (Warehouse is null)
        {
            ErrorMessage = "Choose the stock location to count.";
            return;
        }

        Guid id = default;
        if (await RunAsync(async () =>
            {
                Guid? scopeId = Scope.Value switch
                {
                    CountScopeKind.Category or CountScopeKind.Brand => ScopeOption?.Id ?? throw new AppValidationException("Choose what to count."),
                    CountScopeKind.Article => await FindArticleAsync(),
                    _ => null,
                };
                id = await _counts.StartAsync(new CountRequest(Warehouse.Id, Scope.Value, scopeId, IncludeItemsWithoutStock));
            }))
        {
            ScopeArticle = null;
            await RunAsync(async () =>
            {
                await RefreshListAsync();
                await OpenSheetAsync(id);
            }, "Count sheet ready. Type or scan what is on the shelves; it is saved as you go with Save.");
        }
    }

    private async Task<Guid> FindArticleAsync()
    {
        var text = ScopeArticle?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            throw new AppValidationException("Type the article number to count.");
        }

        var page = await _products.SearchAsync(new ProductQuery(text, PageSize: 5));
        var match = page.Items.FirstOrDefault(i => i.IsExactArticleMatch) ?? (page.Items.Count == 1 ? page.Items[0] : null);
        return match?.Id ?? throw new AppValidationException($"No single article matches \"{text}\". Type the full article number.");
    }

    [RelayCommand]
    private Task OpenAsync(CountRow? row)
    {
        row ??= Selected;
        return row is null ? Task.CompletedTask : RunAsync(() => OpenSheetAsync(row.Item.Id));
    }

    [RelayCommand]
    private void CloseSheet()
    {
        if (HasUnsavedChanges && !_dialogs.Confirm("Leave the count sheet?", "Counts typed since the last save will be lost.", "Leave", "Stay"))
        {
            return;
        }

        IsSheetOpen = false;
        SheetId = null;
        Lines.Clear();
        _savedSnapshot = string.Empty;
    }

    [RelayCommand]
    private async Task ScanAsync()
    {
        var code = ScanText?.Trim();
        if (SheetId is not { } id || string.IsNullOrEmpty(code))
        {
            return;
        }

        // Unsaved counts are kept: the scanned item is added to the sheet if needed and one is added to its count.
        CountItemFound? found = null;
        if (await RunAsync(async () => found = await _counts.FindOrAddAsync(id, code)))
        {
            var line = Lines.FirstOrDefault(l => l.VariantId == found!.Line.VariantId);
            if (line is null)
            {
                line = AddLine(found!.Line, editable: true);
                _savedSnapshot = Snapshot(); // the new line is saved (not counted yet)
            }

            line.Counted = ((line.CountedValue ?? 0) + 1).ToString(CultureInfo.InvariantCulture);
            SelectedLine = line;
            ScanText = null;
            StatusMessage = $"{line.Line.ArticleNumber} {line.Line.Variant}: {line.Counted} counted" + (found!.Added ? " (added to the sheet)." : ".");
            UpdateProgress();
        }
    }

    [RelayCommand]
    private Task SaveAsync() => SaveCountsAsync("Counts saved.");

    [RelayCommand]
    private void MarkRestZero()
    {
        var rest = Lines.Where(l => !l.IsCounted).ToList();
        if (rest.Count == 0)
        {
            StatusMessage = "Every item already has a count.";
            return;
        }

        if (!_dialogs.Confirm("Count the rest as none?", $"{rest.Count} item(s) without a count will be set to 0: none found on the shelves.", "Set to 0", "Back"))
        {
            return;
        }

        foreach (var line in rest)
        {
            line.Counted = "0";
        }

        UpdateProgress();
    }

    [RelayCommand]
    private async Task SubmitAsync()
    {
        if (SheetId is not { } id || !TryEntries(out var entries))
        {
            return;
        }

        if (!_dialogs.Confirm("Send the count for approval?", "The sheet is locked until a manager approves it or sends it back for recounting.", "Send"))
        {
            return;
        }

        if (await RunAsync(() => _counts.SubmitAsync(id, entries)))
        {
            await RunAsync(async () =>
            {
                await RefreshListAsync();
                await OpenSheetAsync(id);
            }, "Count sent for approval.");
        }
    }

    [RelayCommand]
    private async Task ApproveAsync()
    {
        if (SheetId is not { } id || !TryEntries(out var entries))
        {
            return;
        }

        var differences = Lines.Count(l => l.HasDifference);
        if (!_dialogs.Confirm("Approve and post the count?",
                $"{differences} difference(s) will correct the stock and the accounts. Items not counted are left as they are. This cannot be undone.", "Approve and post"))
        {
            return;
        }

        string? number = null;
        if (await RunAsync(async () => number = await _counts.ApproveAsync(id, SheetIsSubmitted ? null : entries)))
        {
            await RunAsync(async () =>
            {
                await RefreshListAsync();
                await OpenSheetAsync(id);
            }, $"Count {number} posted: the stock now matches what was counted.");
        }
    }

    [RelayCommand]
    private async Task ReopenAsync()
    {
        if (SheetId is { } id && await RunAsync(() => _counts.ReopenAsync(id)))
        {
            await RunAsync(() => OpenSheetAsync(id), "The count is open again for recounting.");
        }
    }

    [RelayCommand]
    private async Task CancelCountAsync()
    {
        if (SheetId is not { } id
            || !_dialogs.Confirm("Cancel this count?", "The sheet is closed without changing any stock.", "Cancel count", "Back", destructive: true))
        {
            return;
        }

        if (await RunAsync(() => _counts.CancelAsync(id)))
        {
            _savedSnapshot = Snapshot();
            CloseSheet();
            await RunAsync(RefreshListAsync, "Count cancelled. The stock did not change.");
        }
    }

    private async Task SaveCountsAsync(string message)
    {
        if (SheetId is not { } id || !TryEntries(out var entries))
        {
            return;
        }

        if (await RunAsync(() => _counts.SaveCountsAsync(id, entries), message))
        {
            _savedSnapshot = Snapshot();
            await RefreshListAsync();
        }
    }

    private bool TryEntries(out List<CountEntry> entries)
    {
        entries = [];
        foreach (var line in Lines)
        {
            if (string.IsNullOrWhiteSpace(line.Counted))
            {
                entries.Add(new CountEntry(line.VariantId, null));
            }
            else if (line.CountedValue is { } counted)
            {
                entries.Add(new CountEntry(line.VariantId, counted));
            }
            else
            {
                SelectedLine = line;
                ErrorMessage = $"{line.Line.ArticleNumber} {line.Line.Variant}: type a whole number of pieces counted.";
                return false;
            }
        }

        return true;
    }

    private async Task RefreshListAsync()
    {
        var items = await _counts.GetListAsync();
        Counts.Clear();
        foreach (var item in items)
        {
            Counts.Add(new CountRow(item, _timeZone.Format(item.StartedAtUtc, "dd-MMM-yyyy hh:mm tt")));
        }
    }

    private async Task OpenSheetAsync(Guid id)
    {
        var sheet = await _counts.GetSheetAsync(id);
        var summary = sheet.Summary;
        SheetId = id;
        SheetIsOpenDocument = summary.IsOpen;
        SheetIsSubmitted = summary.IsSubmitted;
        SheetIsEditable = CanCount && summary.IsOpen && !summary.IsSubmitted;
        Lines.Clear();
        foreach (var line in sheet.Lines)
        {
            AddLine(line, SheetIsEditable);
        }

        SheetHeading = $"{summary.Number ?? "Count"} · {summary.Warehouse} · {summary.Scope} · {summary.Status}"
            + (sheet.ApprovedBy is null ? string.Empty : $" · approved by {sheet.ApprovedBy}")
            + (sheet.ValueChange is { } value ? $" · value change {Amounts.Format(value)}" : string.Empty)
            + (sheet.JournalNumber is null ? string.Empty : $" · accounts entry {sheet.JournalNumber}");
        SheetFilter = null;
        OnlyDifferences = false;
        IsSheetOpen = true;
        _savedSnapshot = Snapshot();
        UpdateProgress();
    }

    private void UpdateProgress()
    {
        var counted = Lines.Count(l => l.IsCounted);
        var differences = Lines.Count(l => l.HasDifference);
        SheetProgress = $"{counted:N0} of {Lines.Count:N0} items counted · {differences:N0} difference(s)";
    }

    private bool Matches(CountSheetLine line)
    {
        if (OnlyDifferences && !line.HasDifference)
        {
            return false;
        }

        var text = SheetFilter?.Trim();
        return string.IsNullOrEmpty(text)
            || line.Line.ArticleNumber.Contains(text, StringComparison.OrdinalIgnoreCase)
            || line.Line.Sku.Contains(text, StringComparison.OrdinalIgnoreCase)
            || line.Line.ProductName.Contains(text, StringComparison.OrdinalIgnoreCase)
            || line.Line.Variant.Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    private string Snapshot() => string.Join('|', Lines.Select(l => l.Counted));

    private CountSheetLine AddLine(CountLineItem item, bool editable)
    {
        var line = new CountSheetLine(item, editable);
        line.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CountSheetLine.Counted))
            {
                UpdateProgress();
            }
        };
        Lines.Add(line);
        return line;
    }
}
