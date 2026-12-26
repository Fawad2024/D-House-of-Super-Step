using System.Collections.ObjectModel;
using System.Globalization;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Application.Purchasing;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public sealed record PurchaseRow(PurchaseListItem Item)
{
    public string DateText => Dates.Show(Item.Date);
    public string DueText => Item.Outstanding is > 0 ? Dates.Show(Item.DueDate) : string.Empty;
    public string TotalText => Amounts.Format(Item.Total);
    public string OutstandingText => Item.Outstanding is { } open ? (open == 0 ? "Paid" : Amounts.Format(open)) : string.Empty;
}

public sealed record PurchaseLineRow(PurchaseLineItem Line)
{
    public string CostText => Line.UnitCost?.ToString("#,##0.##", CultureInfo.InvariantCulture) ?? string.Empty;
    public string TotalText => Line.LineTotal?.ToString("#,##0.00", CultureInfo.InvariantCulture) ?? string.Empty;
    public string LandedText => Line.LandedUnitCost?.ToString("#,##0.00", CultureInfo.InvariantCulture) ?? string.Empty;
}

public sealed record OrderRow(PurchaseOrderListItem Item)
{
    public string DateText => Dates.Show(Item.OrderDate);
    public string ExpectedText => Dates.Show(Item.ExpectedDate);
    public string TotalText => Amounts.Format(Item.Total);
}

/// <summary>A line of the selected order; while goods arrive, the pieces that came are typed in.</summary>
public sealed partial class OrderLineRow(OrderLineItem line) : ObservableObject
{
    public OrderLineItem Line { get; } = line;
    public string CostText => Line.UnitCost?.ToString("#,##0.##", CultureInfo.InvariantCulture) ?? string.Empty;

    [ObservableProperty] private string _arrived = line.Remaining == 0 ? string.Empty : line.Remaining.ToString(CultureInfo.InvariantCulture);
}

/// <summary>A goods receipt that can be ticked for the supplier's bill.</summary>
public sealed partial class ReceiptRow(ReceiptItem item) : ObservableObject
{
    public ReceiptItem Item { get; } = item;
    public string DateText => Dates.Show(Item.Date);
    public string ValueText => Amounts.Format(Item.Value);

    /// <summary>One line for the bill screen, e.g. "GRN-000002 · 15 Dec 2026 · 4 pieces into Main Store · delivery note DN-7".</summary>
    public string Text => $"{Item.Number} · {DateText} · {Item.Pieces:N0} pieces into {Item.Warehouse}"
                          + (string.IsNullOrWhiteSpace(Item.DeliveryNote) ? string.Empty : $" · delivery note {Item.DeliveryNote}");

    [ObservableProperty] private bool _isSelected;
}

public sealed record ReturnRow(PurchaseReturnItem Item)
{
    public string DateText => Dates.Show(Item.Date);
    public string CreditText => Amounts.Format(Item.Credit);
}

/// <summary>
/// Purchases: the direct purchase (goods and bill together, the default), the purchase list with printable invoices,
/// purchase orders with partial receiving, supplier bills for received orders, and returns to suppliers.
/// </summary>
public sealed partial class PurchasesViewModel : PageViewModel
{
    public const int NewPurchaseTab = 0;
    public const int PurchasesTab = 1;
    public const int OrdersTab = 2;
    public const int BillsTab = 3;
    public const int ReturnsTab = 4;

    private static readonly PayTargetOption NoBill = new(null, "Not for one bill", null);
    private readonly IPurchaseService _purchases;
    private readonly ISupplierService _suppliers;
    private readonly IStockService _stock;
    private readonly ICatalogService _catalog;
    private readonly IBusinessProfileService _business;
    private readonly PurchaseDocuments _documents;
    private readonly DialogService _dialogs;
    private readonly DisplayTimeZone _timeZone;
    private readonly TimeProvider _time;
    private Guid _purchaseKey = Guid.CreateVersion7();
    private Guid _billKey = Guid.CreateVersion7();
    private readonly ShellNavigator _navigator;

    /// <summary>Opens the page on the form for a new purchase.</summary>
    public const string AddAction = "add";

    public PurchasesViewModel(IPurchaseService purchases, ISupplierService suppliers, IStockService stock, IProductService products, ICatalogService catalog,
        IBusinessProfileService business, PurchaseDocuments documents, CurrentSession session, DialogService dialogs, DisplayTimeZone timeZone, TimeProvider time,
        ShellNavigator navigator)
    {
        _navigator = navigator;
        _purchases = purchases;
        _suppliers = suppliers;
        _stock = stock;
        _catalog = catalog;
        _business = business;
        _documents = documents;
        _dialogs = dialogs;
        _timeZone = timeZone;
        _time = time;
        CanCreate = session.HasPermission(Permissions.PurchasingCreate);
        CanPrintLabels = session.HasPermission(Permissions.InventoryPrintLabels);
        CanApprove = session.HasPermission(Permissions.PurchasingApprove);
        CanReceive = session.HasPermission(Permissions.PurchasingReceiveGoods);
        CanReturn = session.HasPermission(Permissions.PurchasingSupplierReturn);
        CanPay = session.HasPermission(Permissions.PurchasingSupplierPayment);
        CanSeeCost = session.HasPermission(Permissions.PurchasingViewSupplierCost);
        CanAddArticle = session.HasPermission(Permissions.InventoryAddProduct);
        Entry = new StockEntryViewModel(products, stock, op => RunAsync(op)) { ShowPrices = true, ShowRetail = true, PriceLookup = id => _purchases.GetPricesAsync(id) };
        OrderEntry = new StockEntryViewModel(products, stock, op => RunAsync(op)) { ShowPrices = true, PriceLookup = id => _purchases.GetPricesAsync(id) };
        ReturnEntry = new StockEntryViewModel(products, stock, op => RunAsync(op));
        Entry.LinesChanged += (_, _) => Recalculate();
        ArticleForm = new ProductFormViewModel(products, dialogs, session.HasPermission(Permissions.DashboardPurchaseCosts) || CanSeeCost);
        ArticleForm.Saved += async (_, id) =>
        {
            IsArticleFormOpen = false;
            await Entry.ShowArticleAsync(id);
        };
        ArticleForm.Cancelled += (_, _) => IsArticleFormOpen = false;
        _listFilter = ListFilters[0];
        SelectedTab = CanCreate ? NewPurchaseTab : PurchasesTab;
        ResetPurchase();
    }

    public override string Title => "Purchases";
    public override string Subtitle => "Stock bought from suppliers: enter a purchase with its bill, or order first and receive the goods as they arrive.";
    public override bool HasUnsavedChanges => Entry.HasLines || OrderEntry.HasLines || ReturnEntry.HasLines || IsArticleFormOpen;

    public bool CanPrintLabels { get; }

    public bool CanCreate { get; }
    public bool CanApprove { get; }
    public bool CanReceive { get; }
    public bool CanReturn { get; }
    public bool CanPay { get; }
    public bool CanSeeCost { get; }
    public bool CanAddArticle { get; }

    public StockEntryViewModel Entry { get; }
    public StockEntryViewModel OrderEntry { get; }
    public StockEntryViewModel ReturnEntry { get; }
    public ProductFormViewModel ArticleForm { get; }

    public ObservableCollection<SupplierListItem> SupplierOptions { get; } = [];
    public ObservableCollection<WarehouseOption> Locations { get; } = [];
    public ObservableCollection<PaymentMethodOption> Methods { get; } = [];

    public IReadOnlyList<Choice<PurchaseListFilter>> ListFilters { get; } =
        [new(PurchaseListFilter.All, "All purchases"), new(PurchaseListFilter.Unpaid, "Not fully paid"), new(PurchaseListFilter.Overdue, "Overdue")];

    private DateOnly Today => DateOnly.FromDateTime(_timeZone.ToLocal(_time.GetUtcNow().UtcDateTime));

    [ObservableProperty] private int _selectedTab;
    [ObservableProperty] private bool _isArticleFormOpen;

    public override async Task LoadAsync()
    {
        if (_navigator.TakeAction(ModuleKeys.Purchases) == AddAction && CanCreate)
        {
            SelectedTab = NewPurchaseTab;
        }

        await RunAsync(async () =>
        {
            await LoadOptionsAsync();
            await RefreshPurchasesAsync();
            await RefreshOrdersAsync();
            await RefreshReturnsAsync();
        });
    }

    private async Task LoadOptionsAsync()
    {
        Replace(SupplierOptions, await _suppliers.GetListAsync(includeInactive: false));
        Replace(Locations, await _stock.GetWarehousesAsync());
        if (Methods.Count == 0)
        {
            Replace(Methods, await _suppliers.GetPaymentMethodsAsync());
        }

        PLocation ??= Locations.FirstOrDefault();
        RLocation ??= Locations.FirstOrDefault();
        ReceiveLocation ??= Locations.FirstOrDefault();
        PMethod ??= Methods.FirstOrDefault();
        BMethod ??= Methods.FirstOrDefault();
        Entry.WarehouseId = PLocation?.Id;
        ReturnEntry.WarehouseId = RLocation?.Id;
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }

    private static bool TryAmount(string? text, out decimal amount)
    {
        amount = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        return Amounts.TryParse(text, out amount) && amount >= 0;
    }

    /// <summary>Prints the purchase invoice; the message already shown (e.g. "Purchase entered") stays on screen.</summary>
    private async Task PrintPurchaseAsync(Guid invoiceId)
    {
        PurchaseDetails? details = null;
        BusinessProfileDto? business = null;
        if (await RunAsync(async () =>
            {
                details = await _purchases.GetPurchaseAsync(invoiceId);
                business = await _business.GetAsync();
            }, StatusMessage))
        {
            _dialogs.ShowPrintPreview(PrintPreview.Of($"Purchase {details!.Summary.Number}", () => _documents.PurchaseInvoice(details, business)));
        }
    }

    // =================================================================== new purchase

    [ObservableProperty] private SupplierListItem? _pSupplier;
    [ObservableProperty] private WarehouseOption? _pLocation;
    [ObservableProperty] private string _pDate = string.Empty;
    [ObservableProperty] private string? _pInvoiceNumber;
    [ObservableProperty] private string? _pDueDate;
    [ObservableProperty] private string? _pDiscount;
    [ObservableProperty] private string? _pFreight;
    [ObservableProperty] private string? _pTax;
    [ObservableProperty] private string? _pPaid;
    [ObservableProperty] private PaymentMethodOption? _pMethod;
    [ObservableProperty] private string? _pReference;
    [ObservableProperty] private string? _pNotes;
    [ObservableProperty] private string _pSubtotalText = "Rs 0";
    [ObservableProperty] private string _pTotalText = "Rs 0";
    [ObservableProperty] private string _pOutstandingText = "Rs 0";
    [ObservableProperty] private string? _pSupplierText;

    partial void OnPLocationChanged(WarehouseOption? value)
    {
        Entry.WarehouseId = value?.Id;
        _ = RunAsync(Entry.ReloadAsync);
    }

    partial void OnPSupplierChanged(SupplierListItem? value)
    {
        PSupplierText = value is null ? null
            : (value.PaymentTermsDays == 0 ? "Pays on delivery" : $"{value.PaymentTermsDays} days credit")
              + (value.Balance is { } balance ? $" · {Dates.Balance(balance)}" : string.Empty)
              + (value.CreditLimit is { } limit ? $" · credit limit {Amounts.Format(limit)}" : string.Empty);
    }

    partial void OnPDiscountChanged(string? value) => Recalculate();
    partial void OnPFreightChanged(string? value) => Recalculate();
    partial void OnPTaxChanged(string? value) => Recalculate();
    partial void OnPPaidChanged(string? value) => Recalculate();

    private void Recalculate()
    {
        TryAmount(PDiscount, out var discount);
        TryAmount(PFreight, out var freight);
        TryAmount(PTax, out var tax);
        TryAmount(PPaid, out var paid);
        var subtotal = Entry.TotalValue;
        var total = subtotal - discount + freight + tax;
        PSubtotalText = Amounts.Format(subtotal);
        PTotalText = Amounts.Format(total);
        POutstandingText = Amounts.Format(total - paid);
        OnPropertyChanged(nameof(HasUnsavedChanges));
    }

    private void ResetPurchase()
    {
        Entry.Clear();
        PDate = Dates.Edit(Today);
        PInvoiceNumber = PDueDate = PDiscount = PFreight = PTax = PPaid = PReference = PNotes = null;
        _purchaseKey = Guid.CreateVersion7();
        Recalculate();
    }

    [RelayCommand]
    private void NewArticle()
    {
        ArticleForm.StartNew(Entry.SearchText);
        ArticleForm.Supplier = PSupplier?.Name;
        IsArticleFormOpen = true;
        _ = RunAsync(async () => ArticleForm.SetLookups(await _catalog.GetLookupsAsync()));
    }

    [RelayCommand]
    private void ClearPurchase()
    {
        if (Entry.HasLines && !_dialogs.Confirm("Empty the purchase?", "The sizes on the list and the amounts typed will be removed. Nothing has been saved.",
                "Empty", "Keep"))
        {
            return;
        }

        ResetPurchase();
    }

    [RelayCommand]
    private async Task PostPurchaseAsync()
    {
        if (PSupplier is null || PLocation is null)
        {
            ErrorMessage = "Choose the supplier and the location the goods go into.";
            return;
        }

        if (!Entry.HasLines)
        {
            ErrorMessage = "Find an article, type the pieces per size and the price, and put them on the list.";
            return;
        }

        if (!Dates.TryParse(PDate, out var date))
        {
            ErrorMessage = "Type the purchase date, e.g. 13 Dec 2026.";
            return;
        }

        DateOnly? due = null;
        if (!string.IsNullOrWhiteSpace(PDueDate))
        {
            if (!Dates.TryParse(PDueDate, out var dueDate))
            {
                ErrorMessage = "Type the due date, e.g. 12 Jan 2027, or leave it empty to use the supplier's terms.";
                return;
            }

            due = dueDate;
        }

        if (!TryAmount(PDiscount, out var discount) || !TryAmount(PFreight, out var freight) || !TryAmount(PTax, out var tax) || !TryAmount(PPaid, out var paid))
        {
            ErrorMessage = "Discount, freight, tax and amount paid must be amounts (or empty).";
            return;
        }

        var total = Entry.TotalValue - discount + freight + tax;
        var pieces = Entry.TotalPieces;
        if (!_dialogs.Confirm("Enter the purchase?",
                $"{pieces:N0} pieces from {PSupplier.Name} into {PLocation.Name}, total {Amounts.Format(total)}"
                + (paid > 0 ? $", paid {Amounts.Format(paid)} by {PMethod?.Name}" : ", nothing paid now") + $". Outstanding {Amounts.Format(total - paid)}."
                + " The stock is added at once; a posted purchase cannot be changed (send goods back with a return).", "Enter purchase"))
        {
            return;
        }

        var request = new DirectPurchaseRequest(PSupplier.Id, PLocation.Id, date, PInvoiceNumber,
            [.. Entry.Lines.Select(l => new PurchaseLineInput(l.VariantId, l.Quantity, l.UnitCost ?? 0, l.RetailPrice))], discount, freight, tax, paid,
            paid > 0 ? PMethod?.Id : null, PReference, _purchaseKey, due, PNotes);
        PurchaseResult? result = null;
        if (!await RunAsync(async () => result = await _purchases.PostDirectPurchaseAsync(request)))
        {
            return;
        }

        ResetPurchase();
        var message = $"Purchase {result!.InvoiceNumber} entered: {result.Pieces:N0} pieces in stock ({result.ReceiptNumber}), total {Amounts.Format(result.Total)}, "
            + $"outstanding {Amounts.Format(result.Outstanding)}." + (result.Warning is null ? string.Empty : " " + result.Warning);
        await RunAsync(async () =>
        {
            await LoadOptionsAsync();
            await RefreshPurchasesAsync();
        }, message);
        if (_dialogs.Confirm("Print the purchase invoice?", $"Purchase {result.InvoiceNumber}, total {Amounts.Format(result.Total)}.", "Print", "Not now"))
        {
            await PrintPurchaseAsync(result.InvoiceId);
        }
    }

    // =================================================================== purchases list

    public ObservableCollection<PurchaseRow> Purchases { get; } = [];
    public ObservableCollection<PurchaseLineRow> SelectedPurchaseLines { get; } = [];

    [ObservableProperty] private Choice<PurchaseListFilter> _listFilter;
    [ObservableProperty] private string? _listSearch;
    [ObservableProperty] private PurchaseRow? _selectedPurchase;
    [ObservableProperty] private string? _selectedPurchaseText;
    [ObservableProperty] private string? _selectedPurchaseMoney;

    partial void OnListFilterChanged(Choice<PurchaseListFilter> value) => _ = RunAsync(RefreshPurchasesAsync);

    public bool HasSelectedPurchase => SelectedPurchase is not null;

    partial void OnSelectedPurchaseChanged(PurchaseRow? value)
    {
        OnPropertyChanged(nameof(HasSelectedPurchase));
        _ = RunAsync(ShowPurchaseAsync);
    }

    [RelayCommand]
    private Task FindPurchasesAsync() => RunAsync(RefreshPurchasesAsync);

    [RelayCommand]
    private Task PrintSelectedPurchaseAsync() => SelectedPurchase is { } row ? PrintPurchaseAsync(row.Item.Id) : Task.CompletedTask;

    [RelayCommand]
    private async Task ReturnFromSelectedAsync()
    {
        if (SelectedPurchase is not { } row)
        {
            return;
        }

        RSupplier = SupplierOptions.FirstOrDefault(s => s.Id == row.Item.SupplierId);
        await RunAsync(LoadReturnBillsAsync);
        RBill = RBills.FirstOrDefault(b => b.BillId == row.Item.Id) ?? RBill;
        SelectedTab = ReturnsTab;
    }

    private async Task RefreshPurchasesAsync()
    {
        var selected = SelectedPurchase?.Item.Id;
        Replace(Purchases, (await _purchases.GetPurchasesAsync(ListFilter.Value, search: ListSearch)).Select(p => new PurchaseRow(p)));
        SelectedPurchase = Purchases.FirstOrDefault(p => p.Item.Id == selected);
    }

    private async Task ShowPurchaseAsync()
    {
        SelectedPurchaseLines.Clear();
        if (SelectedPurchase is not { } row)
        {
            SelectedPurchaseText = SelectedPurchaseMoney = null;
            return;
        }

        var d = await _purchases.GetPurchaseAsync(row.Item.Id);
        foreach (var line in d.Lines)
        {
            SelectedPurchaseLines.Add(new PurchaseLineRow(line));
        }

        var p = d.Summary;
        SelectedPurchaseText = $"{p.Number} · {p.Supplier} · bill {p.SupplierInvoiceNumber} · {Dates.Show(p.Date)} · {p.Pieces:N0} pieces into {d.Warehouse} ({p.Receipts})"
            + (d.EnteredBy is null ? string.Empty : $" · entered by {d.EnteredBy}") + (string.IsNullOrWhiteSpace(d.Notes) ? string.Empty : $" · {d.Notes}");
        SelectedPurchaseMoney = CanSeeCost
            ? $"Goods {Amounts.Format(d.Subtotal)} − discount {Amounts.Format(d.Discount)} + freight {Amounts.Format(d.Freight)} + tax {Amounts.Format(d.Tax)} = "
              + $"{Amounts.Format(p.Total)}. Paid and credited {Amounts.Format(p.Paid)}, outstanding {Amounts.Format(p.Outstanding)}"
              + (p.Outstanding > 0 && p.DueDate is { } due ? $", due {Dates.Show(due)}." : ".")
              + (d.Payments.Count == 0 ? string.Empty : " Payments: " + string.Join(", ", d.Payments.Select(x => $"{x.Number} {Amounts.Format(x.Amount)} ({x.Method})")) + ".")
            : null;
    }

    // =================================================================== orders

    public ObservableCollection<OrderRow> Orders { get; } = [];
    public ObservableCollection<OrderLineRow> SelectedOrderLines { get; } = [];
    public ObservableCollection<ReceiptItem> SelectedOrderReceipts { get; } = [];

    [ObservableProperty] private bool _showOpenOrdersOnly = true;
    [ObservableProperty] private OrderRow? _selectedOrder;
    [ObservableProperty] private string? _selectedOrderText;
    [ObservableProperty] private bool _canApproveSelected;
    [ObservableProperty] private bool _canCancelSelected;
    [ObservableProperty] private bool _canCloseSelected;
    [ObservableProperty] private bool _canReceiveSelected;
    [ObservableProperty] private string? _closeReason;
    [ObservableProperty] private WarehouseOption? _receiveLocation;
    [ObservableProperty] private string _receiveDate = string.Empty;
    [ObservableProperty] private string? _receiveNote;
    [ObservableProperty] private string? _receiveDiscount;
    [ObservableProperty] private string? _receiveFreight;
    [ObservableProperty] private string? _receiveTax;

    // New order form.
    [ObservableProperty] private bool _isOrderFormOpen;
    [ObservableProperty] private SupplierListItem? _oSupplier;
    [ObservableProperty] private string _oDate = string.Empty;
    [ObservableProperty] private string? _oExpected;
    [ObservableProperty] private string? _oNotes;

    partial void OnShowOpenOrdersOnlyChanged(bool value) => _ = RunAsync(RefreshOrdersAsync);

    public bool HasSelectedOrder => SelectedOrder is not null;
    public bool HasOrderReceipts => SelectedOrderReceipts.Count > 0;

    partial void OnSelectedOrderChanged(OrderRow? value)
    {
        OnPropertyChanged(nameof(HasSelectedOrder));
        _ = RunAsync(ShowOrderAsync);
    }

    [RelayCommand]
    private void NewOrder()
    {
        OrderEntry.Clear();
        OSupplier = null;
        ODate = Dates.Edit(Today);
        OExpected = ONotes = null;
        IsOrderFormOpen = true;
    }

    [RelayCommand]
    private void CloseOrderForm()
    {
        if (OrderEntry.HasLines && !_dialogs.Confirm("Leave the new order?", "The sizes on the list will be removed. Nothing has been saved.", "Leave", "Keep"))
        {
            return;
        }

        OrderEntry.Clear();
        IsOrderFormOpen = false;
    }

    [RelayCommand]
    private Task SaveOrderAsync() => SaveOrderCoreAsync(approve: false);

    [RelayCommand]
    private Task SaveAndApproveOrderAsync() => SaveOrderCoreAsync(approve: true);

    private async Task SaveOrderCoreAsync(bool approve)
    {
        if (OSupplier is null)
        {
            ErrorMessage = "Choose the supplier.";
            return;
        }

        if (!OrderEntry.HasLines)
        {
            ErrorMessage = "Find an article, type the pieces per size and the price, and put them on the list.";
            return;
        }

        if (!Dates.TryParse(ODate, out var date))
        {
            ErrorMessage = "Type the order date, e.g. 13 Dec 2026.";
            return;
        }

        DateOnly? expected = null;
        if (!string.IsNullOrWhiteSpace(OExpected))
        {
            if (!Dates.TryParse(OExpected, out var value))
            {
                ErrorMessage = "Type the expected delivery date, or leave it empty.";
                return;
            }

            expected = value;
        }

        var request = new PurchaseOrderRequest(OSupplier.Id, date, expected,
            [.. OrderEntry.Lines.Select(l => new OrderLineInput(l.VariantId, l.Quantity, l.UnitCost ?? 0))], ONotes);
        (Guid Id, string? Number) result = default;
        if (!await RunAsync(async () => result = await _purchases.CreateOrderAsync(request, approve)))
        {
            return;
        }

        OrderEntry.Clear();
        IsOrderFormOpen = false;
        ShowOpenOrdersOnly = true;
        await RunAsync(RefreshOrdersAsync, result.Number is null ? "Order saved as a draft. It is approved before goods are received." : $"Order {result.Number} approved.");
        SelectedOrder = Orders.FirstOrDefault(o => o.Item.Id == result.Id);
    }

    [RelayCommand]
    private Task ApproveOrderAsync() => OrderActionAsync("Approve the order?", "It gets its number and goods can be received against it.", "Approve",
        async id => $"Order {await _purchases.ApproveOrderAsync(id)} approved.");

    [RelayCommand]
    private Task CancelOrderAsync() => OrderActionAsync("Cancel the order?", "The draft order is cancelled. This cannot be undone.", "Cancel order",
        async id =>
        {
            await _purchases.CancelOrderAsync(id);
            return "Order cancelled.";
        }, destructive: true);

    [RelayCommand]
    private Task CloseOrderAsync() => OrderActionAsync("Close the order?",
        $"{SelectedOrder?.Item.Outstanding:N0} pieces not received are no longer expected. Goods already received stay in stock.", "Close order",
        async id =>
        {
            await _purchases.CloseOrderAsync(id, CloseReason);
            CloseReason = null;
            return "Order closed.";
        });

    private async Task OrderActionAsync(string heading, string message, string confirm, Func<Guid, Task<string>> action, bool destructive = false)
    {
        if (SelectedOrder is not { } row || !_dialogs.Confirm(heading, message, confirm, "Back", destructive))
        {
            return;
        }

        string? result = null;
        if (await RunAsync(async () => result = await action(row.Item.Id)))
        {
            await RunAsync(RefreshOrdersAsync, result);
        }
    }

    [RelayCommand]
    private async Task ReceiveOrderAsync()
    {
        if (SelectedOrder is not { } row || ReceiveLocation is null)
        {
            ErrorMessage = "Choose the location the goods go into.";
            return;
        }

        if (!Dates.TryParse(ReceiveDate, out var date))
        {
            ErrorMessage = "Type the date the goods arrived, e.g. 13 Dec 2026.";
            return;
        }

        if (!TryAmount(ReceiveDiscount, out var discount) || !TryAmount(ReceiveFreight, out var freight) || !TryAmount(ReceiveTax, out var tax))
        {
            ErrorMessage = "Discount, freight and tax must be amounts (or empty).";
            return;
        }

        var lines = new List<ReceiveLineInput>();
        foreach (var line in SelectedOrderLines.Where(l => !string.IsNullOrWhiteSpace(l.Arrived)))
        {
            if (!int.TryParse(line.Arrived.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var arrived) || arrived > line.Line.Remaining)
            {
                ErrorMessage = $"{line.Line.ArticleNumber} {line.Line.Item}: type from 0 to {line.Line.Remaining} pieces.";
                return;
            }

            if (arrived > 0)
            {
                lines.Add(new ReceiveLineInput(line.Line.LineId, arrived));
            }
        }

        if (lines.Count == 0)
        {
            ErrorMessage = "Type how many pieces arrived for at least one line.";
            return;
        }

        var pieces = lines.Sum(l => l.Quantity);
        if (!_dialogs.Confirm("Receive the goods?", $"{pieces:N0} pieces of order {row.Item.Number} go into stock at {ReceiveLocation.Name}.", "Receive"))
        {
            return;
        }

        GoodsReceiptResult? result = null;
        var request = new GoodsReceiptRequest(row.Item.Id, ReceiveLocation.Id, date, lines, discount, freight, tax, ReceiveNote);
        if (await RunAsync(async () => result = await _purchases.ReceiveAsync(request)))
        {
            ReceiveNote = ReceiveDiscount = ReceiveFreight = ReceiveTax = null;
            await RunAsync(RefreshOrdersAsync, $"{result!.Number}: {result.Pieces:N0} pieces received" + (result.OrderComplete ? "; the order is complete." : "; more is still expected.")
                + (CanCreate ? " Enter the supplier's bill on the Supplier bills tab when it comes." : string.Empty));

            // Labels for the boxes that just arrived, if the shop uses them (never needed: Not now leaves everything as it is).
            if (CanPrintLabels && _dialogs.Confirm("Print shoe box labels?", $"Print one label for each of the {result.Pieces:N0} pieces of {result.Number}?",
                    "Print labels", "Not now"))
            {
                _navigator.NavigateTo(ModuleKeys.Barcodes, LabelsViewModel.ReceiptAction + result.Id.ToString());
            }
        }
    }

    private async Task RefreshOrdersAsync()
    {
        var selected = SelectedOrder?.Item.Id;
        Replace(Orders, (await _purchases.GetOrdersAsync(ShowOpenOrdersOnly)).Select(o => new OrderRow(o)));
        SelectedOrder = Orders.FirstOrDefault(o => o.Item.Id == selected);
        if (SelectedOrder is null)
        {
            await ShowOrderAsync();
        }
    }

    private async Task ShowOrderAsync()
    {
        SelectedOrderLines.Clear();
        SelectedOrderReceipts.Clear();
        CanApproveSelected = CanCancelSelected = CanCloseSelected = CanReceiveSelected = false;
        if (SelectedOrder is not { } row)
        {
            SelectedOrderText = null;
            return;
        }

        var d = await _purchases.GetOrderAsync(row.Item.Id);
        foreach (var line in d.Lines)
        {
            SelectedOrderLines.Add(new OrderLineRow(line));
        }

        foreach (var receipt in d.Receipts)
        {
            SelectedOrderReceipts.Add(receipt);
        }

        OnPropertyChanged(nameof(HasOrderReceipts));

        var o = d.Summary;
        SelectedOrderText = $"{o.Number ?? "Draft"} · {o.Supplier} · ordered {Dates.Show(o.OrderDate)}"
            + (o.ExpectedDate is { } expected ? $", expected {Dates.Show(expected)}" : string.Empty) + $" · {o.StageText} · {o.Received:N0} of {o.Ordered:N0} pieces received"
            + (o.Total is { } total ? $" · {Amounts.Format(total)}" : string.Empty) + (string.IsNullOrWhiteSpace(o.Notes) ? string.Empty : $" · {o.Notes}")
            + (d.ClosedReason is { } reason ? $" · closed: {reason}" : string.Empty);
        CanApproveSelected = CanApprove && o.Stage == OrderStage.Draft;
        CanCancelSelected = CanCreate && o.Stage == OrderStage.Draft;
        CanCloseSelected = CanApprove && o.CanReceive;
        CanReceiveSelected = CanReceive && o.CanReceive;
        ReceiveDate = Dates.Edit(Today);
    }

    // =================================================================== supplier bills

    public ObservableCollection<ReceiptRow> Receipts { get; } = [];

    [ObservableProperty] private SupplierListItem? _bSupplier;
    [ObservableProperty] private string? _bNumber;
    [ObservableProperty] private string _bDate = string.Empty;
    [ObservableProperty] private string? _bDueDate;
    [ObservableProperty] private string? _bDiscount;
    [ObservableProperty] private string? _bFreight;
    [ObservableProperty] private string? _bTax;
    [ObservableProperty] private string? _bPaid;
    [ObservableProperty] private PaymentMethodOption? _bMethod;
    [ObservableProperty] private string? _bReference;
    [ObservableProperty] private string? _bTotalText;

    public bool HasReceiptsToBill => Receipts.Count > 0;
    public bool NoReceiptsToBill => BSupplier is not null && Receipts.Count == 0;

    partial void OnBSupplierChanged(SupplierListItem? value) => _ = RunAsync(LoadReceiptsAsync);
    partial void OnBDiscountChanged(string? value) => RecalculateBill();
    partial void OnBFreightChanged(string? value) => RecalculateBill();
    partial void OnBTaxChanged(string? value) => RecalculateBill();

    private async Task LoadReceiptsAsync()
    {
        foreach (var old in Receipts)
        {
            old.PropertyChanged -= ReceiptTicked;
        }

        Receipts.Clear();
        BDate = Dates.Edit(Today);
        if (BSupplier is null)
        {
            BTotalText = null;
            OnPropertyChanged(nameof(HasReceiptsToBill));
            OnPropertyChanged(nameof(NoReceiptsToBill));
            return;
        }

        foreach (var receipt in await _purchases.GetUnbilledReceiptsAsync(BSupplier.Id))
        {
            var row = new ReceiptRow(receipt) { IsSelected = true };
            row.PropertyChanged += ReceiptTicked;
            Receipts.Add(row);
        }

        FillBillCharges();
        OnPropertyChanged(nameof(HasReceiptsToBill));
        OnPropertyChanged(nameof(NoReceiptsToBill));
    }

    private void ReceiptTicked(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReceiptRow.IsSelected))
        {
            FillBillCharges();
        }
    }

    /// <summary>The bill's discount, freight and tax start as those entered when the goods arrived.</summary>
    private void FillBillCharges()
    {
        var ticked = Receipts.Where(r => r.IsSelected).Select(r => r.Item).ToList();
        BDiscount = Amounts.Edit(ticked.Sum(r => r.Discount ?? 0));
        BFreight = Amounts.Edit(ticked.Sum(r => r.Freight ?? 0));
        BTax = Amounts.Edit(ticked.Sum(r => r.Tax ?? 0));
        RecalculateBill();
    }

    private void RecalculateBill()
    {
        var ticked = Receipts.Where(r => r.IsSelected).Select(r => r.Item).ToList();
        if (ticked.Count == 0 || !CanSeeCost)
        {
            BTotalText = ticked.Count == 0 ? null : $"{ticked.Sum(r => r.Pieces):N0} pieces in {ticked.Count} receipt(s).";
            return;
        }

        TryAmount(BDiscount, out var discount);
        TryAmount(BFreight, out var freight);
        TryAmount(BTax, out var tax);
        var goods = ticked.Sum(r => (r.Value ?? 0) + (r.Discount ?? 0) - (r.Freight ?? 0) - (r.Tax ?? 0));
        BTotalText = $"{ticked.Sum(r => r.Pieces):N0} pieces in {ticked.Count} receipt(s): goods {Amounts.Format(goods)}, bill total {Amounts.Format(goods - discount + freight + tax)}.";
    }

    [RelayCommand]
    private async Task PostBillAsync()
    {
        if (BSupplier is null)
        {
            ErrorMessage = "Choose the supplier.";
            return;
        }

        var ticked = Receipts.Where(r => r.IsSelected).ToList();
        if (ticked.Count == 0)
        {
            ErrorMessage = "Tick the goods receipts the bill is for.";
            return;
        }

        if (string.IsNullOrWhiteSpace(BNumber))
        {
            ErrorMessage = "Type the supplier's bill number.";
            return;
        }

        if (!Dates.TryParse(BDate, out var date))
        {
            ErrorMessage = "Type the bill date, e.g. 13 Dec 2026.";
            return;
        }

        DateOnly? due = null;
        if (!string.IsNullOrWhiteSpace(BDueDate))
        {
            if (!Dates.TryParse(BDueDate, out var value))
            {
                ErrorMessage = "Type the due date, or leave it empty to use the supplier's terms.";
                return;
            }

            due = value;
        }

        if (!TryAmount(BDiscount, out var discount) || !TryAmount(BFreight, out var freight) || !TryAmount(BTax, out var tax) || !TryAmount(BPaid, out var paid))
        {
            ErrorMessage = "Discount, freight, tax and amount paid must be amounts (or empty).";
            return;
        }

        if (!_dialogs.Confirm("Enter the bill?", $"Bill {BNumber} of {BSupplier.Name} for {string.Join(", ", ticked.Select(r => r.Item.Number))}. "
                + "It adds to what is owed; the stock is already in.", "Enter bill"))
        {
            return;
        }

        var request = new SupplierBillRequest(BSupplier.Id, BNumber, date, due, [.. ticked.Select(r => r.Item.Id)], discount, freight, tax, paid,
            paid > 0 ? BMethod?.Id : null, BReference, _billKey);
        PurchaseResult? result = null;
        if (!await RunAsync(async () => result = await _purchases.EnterBillAsync(request)))
        {
            return;
        }

        _billKey = Guid.CreateVersion7();
        BNumber = BDueDate = BPaid = BReference = null;
        await RunAsync(async () =>
        {
            await LoadReceiptsAsync();
            await RefreshPurchasesAsync();
            await RefreshOrdersAsync();
        }, $"Bill {result!.InvoiceNumber} entered: {Amounts.Format(result.Total)}, outstanding {Amounts.Format(result.Outstanding)}."
           + (result.Warning is null ? string.Empty : " " + result.Warning));
    }

    // =================================================================== returns

    public ObservableCollection<ReturnRow> Returns { get; } = [];
    public ObservableCollection<PayTargetOption> RBills { get; } = [];

    [ObservableProperty] private SupplierListItem? _rSupplier;
    [ObservableProperty] private WarehouseOption? _rLocation;
    [ObservableProperty] private PayTargetOption? _rBill;
    [ObservableProperty] private string? _rReason;
    [ObservableProperty] private string _rDate = string.Empty;

    partial void OnRSupplierChanged(SupplierListItem? value) => _ = RunAsync(LoadReturnBillsAsync);

    partial void OnRLocationChanged(WarehouseOption? value)
    {
        ReturnEntry.WarehouseId = value?.Id;
        _ = RunAsync(ReturnEntry.ReloadAsync);
    }

    private async Task LoadReturnBillsAsync()
    {
        RBills.Clear();
        RBills.Add(NoBill);
        if (RSupplier is { } supplier)
        {
            foreach (var bill in (await _purchases.GetPurchasesAsync(supplierId: supplier.Id, take: 100)))
            {
                RBills.Add(new PayTargetOption(bill.Id, $"{bill.Number} · bill {bill.SupplierInvoiceNumber} · {Dates.Show(bill.Date)}", null));
            }
        }

        RBill = RBills[0];
        if (string.IsNullOrEmpty(RDate))
        {
            RDate = Dates.Edit(Today);
        }
    }

    [RelayCommand]
    private async Task PostReturnAsync()
    {
        if (RSupplier is null || RLocation is null)
        {
            ErrorMessage = "Choose the supplier and the location the goods leave from.";
            return;
        }

        if (!ReturnEntry.HasLines)
        {
            ErrorMessage = "Find the article and put the sizes going back on the list.";
            return;
        }

        if (string.IsNullOrWhiteSpace(RReason))
        {
            ErrorMessage = "Type why the goods go back (for example: damaged, wrong size).";
            return;
        }

        if (!Dates.TryParse(RDate, out var date))
        {
            ErrorMessage = "Type the return date, e.g. 13 Dec 2026.";
            return;
        }

        var pieces = ReturnEntry.TotalPieces;
        if (!_dialogs.Confirm("Return the goods?", $"{pieces:N0} pieces leave {RLocation.Name} and go back to {RSupplier.Name}. "
                + "The supplier credits the price last paid to them, which reduces what is owed.", "Return goods"))
        {
            return;
        }

        var request = new PurchaseReturnRequest(RSupplier.Id, RLocation.Id, date, [.. ReturnEntry.Lines.Select(l => new ReturnLineInput(l.VariantId, l.Quantity))], RReason,
            RBill?.BillId);
        PurchaseReturnResult? result = null;
        if (await RunAsync(async () => result = await _purchases.ReturnAsync(request)))
        {
            ReturnEntry.Clear();
            RReason = null;
            await RunAsync(async () =>
            {
                await RefreshReturnsAsync();
                await RefreshPurchasesAsync();
            }, $"Return {result!.Number}: {result.Pieces:N0} pieces sent back"
               + (CanSeeCost ? $", credit {Amounts.Format(result.Credit)}; {Dates.Balance(result.SupplierBalance)}." : "."));
        }
    }

    private async Task RefreshReturnsAsync() => Replace(Returns, (await _purchases.GetReturnsAsync()).Select(r => new ReturnRow(r)));
}
