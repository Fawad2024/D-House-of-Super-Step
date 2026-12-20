using System.Collections.ObjectModel;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;

namespace Apex.SolePOS.Desktop.ViewModels;

public sealed record SaleRow(SaleListItem Item, string When)
{
    public string TotalText => TillMath.Rs(Item.Total);
    public string DiscountText => Item.Discount > 0 ? TillMath.Rs(Item.Discount) : string.Empty;
    public string ProfitText => Item.Profit is { } profit ? TillMath.Rs(profit) : string.Empty;
    public string CreditText => Item.OnCredit > 0 ? TillMath.Rs(Item.OnCredit) : string.Empty;
}

public sealed record ReceiptLineRow(ReceiptLine Line)
{
    public string Text => $"{Line.ArticleNumber} {Line.Name}";
    public string Detail => $"{Line.Item} · {Line.Quantity} × {TillMath.Rs(Line.UnitPrice)}" + (Line.Discount > 0 ? $" · discount {TillMath.Rs(Line.Discount)}" : string.Empty);
    public string TotalText => TillMath.Rs(Line.Total);
}

/// <summary>
/// Completed sales with their receipts. A cashier sees their own sales of today; "View all sales" shows every sale of
/// the branch. Cost and profit appear only for people who may see profit. Receipts can be printed again (recorded in
/// the audit log).
/// </summary>
public sealed partial class SalesHistoryViewModel : PageViewModel
{
    private readonly SaleService _sales;
    private readonly BusinessProfileService _business;
    private readonly SystemSettingsService _settings;
    private readonly SaleReceipts _receipts;
    private readonly DisplayTimeZone _timeZone;

    public SalesHistoryViewModel(SaleService sales, BusinessProfileService business, SystemSettingsService settings, SaleReceipts receipts,
        ShareReceiptViewModel share, DisplayTimeZone timeZone, TimeProvider timeProvider, CurrentSession session)
    {
        Share = share;
        _sales = sales;
        _business = business;
        _settings = settings;
        _receipts = receipts;
        _timeZone = timeZone;
        CanViewAll = session.HasPermission(Permissions.SalesViewAll);
        var today = timeZone.ToLocal(timeProvider.GetUtcNow().UtcDateTime).Date;
        _from = today;
        _to = today;
    }

    public override string Title => "Sales History";
    public override string Subtitle => CanViewAll ? "Completed sales and their receipts." : "Your sales of today and their receipts.";

    public bool CanViewAll { get; }
    public ShareReceiptViewModel Share { get; }

    [ObservableProperty] private DateTime? _from;
    [ObservableProperty] private DateTime? _to;
    [ObservableProperty] private string _search = string.Empty;
    [ObservableProperty] private bool _showsProfit;
    [ObservableProperty] private string _summary = string.Empty;

    public ObservableCollection<SaleRow> Sales { get; } = [];
    public ObservableCollection<ReceiptLineRow> Lines { get; } = [];
    public ObservableCollection<string> PaymentsText { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private SaleRow? _selected;

    [ObservableProperty] private SaleDetails? _details;
    [ObservableProperty] private string _detailHeading = string.Empty;
    [ObservableProperty] private string _detailInfo = string.Empty;
    [ObservableProperty] private string _detailTotals = string.Empty;
    [ObservableProperty] private string _detailProfit = string.Empty;

    public bool HasSelection => Selected is not null;

    public override Task LoadAsync() => ReloadAsync();

    [RelayCommand]
    private async Task ReloadAsync()
    {
        SaleHistory? history = null;
        var query = new SaleQuery(From is { } from ? DateOnly.FromDateTime(from) : null, To is { } to ? DateOnly.FromDateTime(to) : null, Search);
        if (!await RunAsync(async () => history = await _sales.GetSalesAsync(query), StatusMessage))
        {
            return;
        }

        var selected = Selected?.Item.Id;
        Sales.Clear();
        foreach (var sale in history!.Sales)
        {
            Sales.Add(new SaleRow(sale, _timeZone.Format(sale.PostedAtUtc, "dd MMM hh:mm tt")));
        }

        ShowsProfit = history.ShowsProfit;
        var count = history.Sales.Count;
        Summary = $"{count} {(count == 1 ? "sale" : "sales")} · {TillMath.Rs(history.Total)}"
            + (history.ShowsProfit ? $" · profit {TillMath.Rs(history.Sales.Sum(s => s.Profit ?? 0))}" : string.Empty)
            + (history.OnlyOwnToday ? " · your sales of today" : string.Empty);
        Selected = Sales.FirstOrDefault(s => s.Item.Id == selected) ?? Sales.FirstOrDefault();
    }

    async partial void OnSelectedChanged(SaleRow? value)
    {
        Lines.Clear();
        PaymentsText.Clear();
        Details = null;
        DetailHeading = DetailInfo = DetailTotals = DetailProfit = string.Empty;
        if (value is null)
        {
            return;
        }

        SaleDetails? details = null;
        if (!await RunAsync(async () => details = await _sales.GetSaleAsync(value.Item.Id), StatusMessage) || Selected != value)
        {
            return;
        }

        Details = details;
        var receipt = details!.Receipt;
        DetailHeading = $"Invoice {receipt.Number}";
        DetailInfo = $"{_timeZone.Format(receipt.PostedAtUtc, "dd MMM yyyy hh:mm tt")} · {receipt.Cashier}" + (receipt.Counter is { } counter ? $" · {counter}" : string.Empty)
            + $"\n{receipt.Customer ?? "Walk-in customer"}" + (receipt.PriceLevel == Domain.Sales.SalePriceLevel.Wholesale ? " · wholesale prices" : string.Empty)
            + (details.Salesperson is { } salesperson ? $"\nSold by {salesperson}" : string.Empty)
            + (details.DiscountApprovedBy is { } approver ? $"\nDiscount approved by {approver}" : string.Empty);
        foreach (var line in receipt.Lines)
        {
            Lines.Add(new ReceiptLineRow(line));
        }

        foreach (var payment in receipt.Payments)
        {
            PaymentsText.Add($"{payment.Method}: {TillMath.Rs(payment.Amount)}" + (string.IsNullOrWhiteSpace(payment.Reference) ? string.Empty : $" ({payment.Reference})"));
        }

        DetailTotals = $"Subtotal {TillMath.Rs(receipt.Subtotal)}"
            + (receipt.ItemDiscounts + receipt.BillDiscount > 0 ? $" · discount {TillMath.Rs(receipt.ItemDiscounts + receipt.BillDiscount)}" : string.Empty)
            + (receipt.Tax > 0 ? $" · tax included {TillMath.Rs(receipt.Tax)}" : string.Empty)
            + $"\nTotal {TillMath.Rs(receipt.Total)} · paid {TillMath.Rs(receipt.Paid)}"
            + (receipt.Change > 0 ? $" · change {TillMath.Rs(receipt.Change)}" : string.Empty)
            + (receipt.OnCredit > 0 ? $" · on account {TillMath.Rs(receipt.OnCredit)}" : string.Empty)
            + string.Concat(receipt.Offers.Select(o => $"\nOffer {o.Name}: -{TillMath.Rs(o.Amount)}"))
            + (receipt.MembershipDiscount > 0 ? $"\nMember discount {TillMath.Rs(receipt.MembershipDiscount)} ({receipt.MembershipName})" : string.Empty)
            + (receipt.PointsUsed + receipt.PointsEarned > 0 ? $"\nPoints: {receipt.PointsUsed} used, {receipt.PointsEarned} earned" : string.Empty);
        DetailProfit = details.Cost is { } cost ? $"Cost {TillMath.Rs(cost)} · profit {TillMath.Rs(details.Profit ?? 0)}" : string.Empty;
    }

    /// <summary>PDF, WhatsApp or e-mail.</summary>
    [RelayCommand]
    private Task ShareAsync() => Selected is { } row ? Share.OpenAsync(row.Item.Id) : Task.CompletedTask;

    /// <summary>Prints the selected sale's receipt again (marked "REPRINT").</summary>
    [RelayCommand]
    private async Task ReprintAsync()
    {
        if (Selected is not { } row)
        {
            return;
        }

        ReceiptData? receipt = null;
        BusinessProfileDto? business = null;
        string? printer = null;
        if (!await RunAsync(async () =>
            {
                receipt = await _sales.GetReceiptAsync(row.Item.Id, again: true);
                business = await _business.GetAsync();
                printer = (await _settings.GetHardwareAsync()).ReceiptPrinter;
            }))
        {
            return;
        }

        try
        {
            if (SaleReceipts.Print(_receipts.Receipt(receipt!, business), printer, $"Receipt {receipt!.Number}"))
            {
                StatusMessage = $"Receipt {receipt.Number} printed again.";
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Printing.PrintSystemException or System.ComponentModel.Win32Exception)
        {
            Log.Warning(ex, "Receipt {Number} did not print", receipt!.Number);
            ErrorMessage = $"The receipt did not print: {ex.Message} Check the printer and try again.";
        }
    }
}
