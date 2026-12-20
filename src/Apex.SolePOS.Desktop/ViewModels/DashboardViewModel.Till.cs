using System.Collections.ObjectModel;
using System.Globalization;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Dashboard;
using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public sealed record LookupRow(StockListItem Item)
{
    public string Price => TillMath.Rs(Item.RetailPrice);
    public string Detail => Item.Brand is null ? Item.Category : $"{Item.Category} · {Item.Brand}";
    public string AvailableText => Item.Available <= 0 ? "None in stock" : $"{Item.Available:N0} available";
}

/// <summary>One size of the article looked up, e.g. "38" with 4 available.</summary>
public sealed record LookupSize(string Size, int Available)
{
    public bool IsFinished => Available <= 0;
}

public sealed record LookupColour(string Colour, IReadOnlyList<LookupSize> Sizes);

/// <summary>The cashier's page: new sale, shift, held bills, today's own sales and the stock. Never cost or profit.</summary>
public sealed partial class DashboardViewModel
{
    private const int ListSize = 8;

    public ObservableCollection<HeldBillRow> HeldBills { get; } = [];
    public ObservableCollection<FigureCard> TillFigures { get; } = [];
    public ObservableCollection<LookupRow> Found { get; } = [];
    public ObservableCollection<LookupColour> FoundSizes { get; } = [];
    public bool CanUseShift => session.HasPermission(Permissions.SalesShift);
    public bool CanLookUp => session.HasPermission(Permissions.InventoryViewStock);

    [ObservableProperty] private string _shiftTitle = string.Empty;
    [ObservableProperty] private string _shiftDetail = string.Empty;
    [ObservableProperty] private string _shiftButton = "Open Cash and Shifts";
    [ObservableProperty] private bool _isShiftOpen;
    [ObservableProperty] private string _heldText = string.Empty;
    [ObservableProperty] private bool _hasHeld;
    [ObservableProperty] private string _tillFiguresNote = string.Empty;
    [ObservableProperty] private string _lookupText = string.Empty;
    [ObservableProperty] private string _lookupMessage = string.Empty;
    [ObservableProperty] private LookupRow? _lookedUp;

    private async Task LoadTillAsync() => await RunAsync(async () =>
    {
        if (CanUseShift)
        {
            ShowShift(await shifts.GetDeskAsync());
        }

        var held = await sales.GetHeldAsync();
        HeldBills.Clear();
        foreach (var bill in held.Take(ListSize))
        {
            HeldBills.Add(new HeldBillRow(bill, timeZone.Format(bill.HeldAtUtc, "hh:mm tt")));
        }

        HasHeld = held.Count > 0;
        HeldText = held.Count switch
        {
            0 => "No bill is on hold.",
            1 => "1 bill is waiting.",
            > ListSize => $"{held.Count} bills are waiting; the first {ListSize} are shown.",
            _ => $"{held.Count} bills are waiting.",
        };
        ShowTillFigures(await dashboard.GetCashierFiguresAsync());
    });

    private void ShowShift(CashDesk desk)
    {
        IsShiftOpen = desk.Shift is not null;
        (ShiftTitle, ShiftDetail, ShiftButton) = desk switch
        {
            { CounterName: null } => ("This computer is not a counter", "Shifts are opened on the counter computer.", "Open Cash and Shifts"),
            { Shift.Shift: { } shift } => ("Shift open", $"{shift.Number} on {desk.CounterName}, since {timeZone.Format(shift.OpenedAtUtc, "dd MMM hh:mm tt")} ({shift.Cashier})", "Go to the shift"),
            _ => ("No shift open", desk.CanOpenShift ? $"Count the cash in the drawer and open a shift on {desk.CounterName} before the first sale." : "A shift must be opened before selling.", "Open a shift"),
        };
    }

    private void ShowTillFigures(CashierFigures f)
    {
        TillFigures.Clear();
        TillFigures.Add(new FigureCard("Sales", TillMath.Rs(f.Sales), false, "Total of the bills, with sales tax if there is any."));
        TillFigures.Add(new FigureCard("Bills", Number(f.Bills), false, "Completed bills."));
        TillFigures.Add(new FigureCard("Pieces sold", Number(f.Pieces), false, "Pieces on these bills."));
        TillFigures.Add(new FigureCard("Given back", f.Returns == 0 ? "None" : TillMath.Rs(f.Returned), false, "What customers got back for returned goods."));
        TillFiguresNote = f.WholeShop ? "All bills of the shop today." : "The bills you made today.";

        static string Number(int value) => value.ToString("N0", CultureInfo.InvariantCulture);
    }

    [RelayCommand]
    private void NewSale() => navigator.NavigateTo(ModuleKeys.PointOfSale);

    [RelayCommand]
    private void OpenHeld() => navigator.NavigateTo(ModuleKeys.PointOfSale, PointOfSaleViewModel.HeldAction);

    /// <summary>Finds articles by number, name or barcode. One match is opened with its sizes.</summary>
    [RelayCommand]
    private Task LookUpAsync() => RunAsync(async () =>
    {
        Found.Clear();
        FoundSizes.Clear();
        LookedUp = null;
        LookupMessage = string.Empty;
        if (string.IsNullOrWhiteSpace(LookupText))
        {
            return;
        }

        var page = await stock.SearchStockAsync(new StockQuery(LookupText.Trim(), PageSize: ListSize));
        foreach (var item in page.Items)
        {
            Found.Add(new LookupRow(item));
        }

        LookupMessage = page.TotalCount == 0 ? $"No article found for \"{LookupText.Trim()}\"."
            : page.TotalCount > Found.Count ? $"The first {Found.Count} of {page.TotalCount:N0} articles. Type more to find the right one."
            : string.Empty;
        LookedUp = Found.FirstOrDefault(f => f.Item.IsExactMatch) ?? (Found.Count == 1 ? Found[0] : null);
    });

    async partial void OnLookedUpChanged(LookupRow? value)
    {
        FoundSizes.Clear();
        if (value is null)
        {
            return;
        }

        StockMatrix? matrix = null;
        if (await RunAsync(async () => matrix = await stock.GetMatrixAsync(value.Item.ProductId)) && value == LookedUp)
        {
            foreach (var row in matrix!.Rows)
            {
                FoundSizes.Add(new LookupColour(row.Width is null ? row.Colour : $"{row.Colour} ({row.Width})",
                    [.. matrix.Sizes.Select((size, i) => (size, cell: row.Cells[i])).Where(c => c.cell.VariantId is not null).Select(c => new LookupSize(c.size, c.cell.Available))]));
            }
        }
    }
}
