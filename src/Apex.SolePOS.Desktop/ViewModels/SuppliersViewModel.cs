using System.Collections.ObjectModel;
using System.Globalization;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Purchasing;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>Dates typed into a box: "13 Dec 2026", "13-12-2026", "13/12/2026" or "2026-12-13".</summary>
public static class Dates
{
    private static readonly string[] Formats = ["d-MMM-yyyy", "d MMM yyyy", "d-M-yyyy", "d/M/yyyy", "yyyy-MM-dd", "d-MMM-yy", "d MMM yy", "d-M-yy", "d/M/yy"];

    public static string Edit(DateOnly date) => date.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture);

    public static string Show(DateOnly? date) => date?.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture) ?? string.Empty;

    public static bool TryParse(string? text, out DateOnly date) =>
        DateOnly.TryParseExact((text ?? string.Empty).Trim(), Formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out date);

    /// <summary>Plain-language balance: "Rs 4,500 owed", "Rs 1,000 advance" or "Nothing owed".</summary>
    public static string Balance(decimal? balance) => balance switch
    {
        null => string.Empty,
        > 0 => $"{Amounts.Format(balance.Value)} owed",
        < 0 => $"{Amounts.Format(-balance.Value)} advance",
        _ => "Nothing owed",
    };
}

public sealed record SupplierRow(SupplierListItem Item)
{
    public string BalanceText => Dates.Balance(Item.Balance);
    public string OverdueText => Item.Overdue is > 0 ? Amounts.Format(Item.Overdue) : string.Empty;
    public string StatusText => Item.IsActive ? (Item.IsOverLimit ? "Over credit limit" : string.Empty) : "Switched off";
}

public sealed record StatementRow(SupplierStatementLine Line)
{
    public string DateText => Line.Date.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture);
    public string DebitText => Line.Debit == 0 ? string.Empty : Line.Debit.ToString("#,##0.00", CultureInfo.InvariantCulture);
    public string CreditText => Line.Credit == 0 ? string.Empty : Line.Credit.ToString("#,##0.00", CultureInfo.InvariantCulture);
    public string BalanceText => Dates.Balance(Line.Balance);
    public string DueText => Dates.Show(Line.DueDate);
}

public sealed record OpenBillRow(OpenBill Bill)
{
    public string Text => $"{Bill.Number} · bill {Bill.SupplierInvoiceNumber} · {Amounts.Format(Bill.Open)} open";
    public string DueText => Dates.Show(Bill.DueDate) + (Bill.IsOverdue ? $" ({Bill.DaysOverdue} days late)" : string.Empty);
    public override string ToString() => Text;
}

/// <summary>What a payment is for: one open bill, or on account.</summary>
public sealed record PayTargetOption(Guid? BillId, string Text, decimal? Open)
{
    public override string ToString() => Text;
}

public sealed record PaymentRow(SupplierPaymentItem Item)
{
    public string DateText => Item.Date.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture);
    public string AmountText => Amounts.Format(Item.Amount);
    public string StateText => Item.IsTakenBack ? "Taken back" : string.Empty;
}

public sealed record AgeingLine(SupplierAgeingRow Row)
{
    private static string M(decimal value) => value == 0 ? string.Empty : value.ToString("#,##0", CultureInfo.InvariantCulture);
    public string NotDue => M(Row.NotDue);
    public string Days30 => M(Row.Days1To30);
    public string Days60 => M(Row.Days31To60);
    public string Days90 => M(Row.Days61To90);
    public string Over90 => M(Row.Over90);
    public string Advance => M(Row.Advance);
    public string Balance => Dates.Balance(Row.Balance);
}

/// <summary>
/// Suppliers: the list with balances, the profile form, the account (statement, open bills, totals), payments with
/// printed vouchers, the opening balance and the ageing of what is owed.
/// </summary>
public sealed partial class SuppliersViewModel : PageViewModel
{
    private static readonly PayTargetOption OnAccount = new(null, "On account (oldest bills first)", null);
    private readonly ISupplierService _suppliers;
    private readonly IBusinessProfileService _business;
    private readonly PurchaseDocuments _documents;
    private readonly ReceiptOutput _receipts;
    private readonly ISystemSettingsService _settings;
    private readonly DialogService _dialogs;
    private readonly DisplayTimeZone _timeZone;
    private readonly TimeProvider _time;
    private readonly bool _canCorrect;
    private Guid? _editingId;
    private Guid _paymentKey = Guid.CreateVersion7();
    private Guid _takeBackKey = Guid.CreateVersion7();

    public SuppliersViewModel(ISupplierService suppliers, IBusinessProfileService business, PurchaseDocuments documents, ReceiptOutput receipts,
        ISystemSettingsService settings, CurrentSession session, DialogService dialogs, DisplayTimeZone timeZone, TimeProvider time)
    {
        _suppliers = suppliers;
        _business = business;
        _documents = documents;
        _receipts = receipts;
        _settings = settings;
        _dialogs = dialogs;
        _timeZone = timeZone;
        _time = time;
        CanManage = session.HasPermission(Permissions.PurchasingManageSuppliers);
        CanSeeFigures = session.HasPermission(Permissions.PurchasingViewSupplierCost);
        CanPay = session.HasPermission(Permissions.PurchasingSupplierPayment);
        CanSeeAccount = CanSeeFigures || CanPay;
        _canCorrect = CanPay && session.HasPermission(Permissions.AccountsPostJournal);
    }

    public override string Title => "Suppliers";
    public override string Subtitle => "Supplier details, what is owed to each, payments and due dates.";
    public override bool HasUnsavedChanges => IsFormOpen;

    public bool CanManage { get; }
    public bool CanSeeFigures { get; }
    public bool CanPay { get; }
    public bool CanSeeAccount { get; }
    public bool CanSetOpening => CanManage && CanSeeFigures;

    public ObservableCollection<SupplierRow> Suppliers { get; } = [];
    public ObservableCollection<StatementRow> Statement { get; } = [];
    public ObservableCollection<OpenBillRow> OpenBills { get; } = [];
    public ObservableCollection<PaymentRow> Payments { get; } = [];
    public ObservableCollection<AgeingLine> Ageing { get; } = [];
    public ObservableCollection<PaymentMethodOption> Methods { get; } = [];
    public ObservableCollection<PayTargetOption> PayTargets { get; } = [];

    [ObservableProperty] private int _selectedTab;
    [ObservableProperty] private string? _search;
    [ObservableProperty] private SupplierRow? _selected;
    [ObservableProperty] private SupplierDetails? _details;
    [ObservableProperty] private string? _contactText;
    [ObservableProperty] private string? _termsText;
    [ObservableProperty] private string? _balanceText;
    [ObservableProperty] private string? _purchasesText;
    [ObservableProperty] private string? _paymentsText;
    [ObservableProperty] private string? _overdueText;
    [ObservableProperty] private string? _limitText;
    [ObservableProperty] private string? _ageingTotalText;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanTakeBack))]
    private PaymentRow? _selectedPayment;

    [ObservableProperty] private string _takeBackReason = string.Empty;

    /// <summary>A wrong payment is taken back by a new entry, by someone who may correct the accounts.</summary>
    public bool CanTakeBack => _canCorrect && SelectedPayment is { Item.IsTakenBack: false };


    // Which form is open on the right.
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsFormOpen))] private bool _isProfileOpen;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsFormOpen))] private bool _isPaymentOpen;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsFormOpen))] private bool _isOpeningOpen;

    public bool IsFormOpen => IsProfileOpen || IsPaymentOpen || IsOpeningOpen;
    public bool HasSelection => Details is not null;

    // Profile form.
    [ObservableProperty] private string _profileHeading = "New supplier";
    [ObservableProperty] private string _formName = string.Empty;
    [ObservableProperty] private string? _formCompany;
    [ObservableProperty] private string? _formContact;
    [ObservableProperty] private string? _formPhone;
    [ObservableProperty] private string? _formWhatsApp;
    [ObservableProperty] private string? _formEmail;
    [ObservableProperty] private string? _formAddress;
    [ObservableProperty] private string? _formNtn;
    [ObservableProperty] private string? _formStrn;
    [ObservableProperty] private string _formTerms = "0";
    [ObservableProperty] private string? _formCreditLimit;
    [ObservableProperty] private string? _formNotes;
    [ObservableProperty] private bool _formActive = true;

    // Payment form.
    [ObservableProperty] private string? _payAmount;
    [ObservableProperty] private string _payDate = string.Empty;
    [ObservableProperty] private PaymentMethodOption? _payMethod;
    [ObservableProperty] private string? _payReference;
    [ObservableProperty] private PayTargetOption? _payTarget;
    [ObservableProperty] private string? _payNotes;

    // Opening balance form.
    [ObservableProperty] private string? _openingAmount;
    [ObservableProperty] private bool _openingIsAdvance;
    [ObservableProperty] private string _openingDate = string.Empty;

    private DateOnly Today => DateOnly.FromDateTime(_timeZone.ToLocal(_time.GetUtcNow().UtcDateTime));

    public override async Task LoadAsync()
    {
        await RunAsync(async () =>
        {
            if (Methods.Count == 0)
            {
                foreach (var method in await _suppliers.GetPaymentMethodsAsync())
                {
                    Methods.Add(method);
                }
            }

            await RefreshListAsync();
            if (CanSeeAccount)
            {
                await RefreshPaymentsAsync();
            }

            if (CanSeeFigures)
            {
                await RefreshAgeingAsync();
            }
        });
    }

    partial void OnSelectedChanged(SupplierRow? value)
    {
        if (!IsFormOpen || IsPaymentOpen || IsOpeningOpen)
        {
            IsPaymentOpen = IsOpeningOpen = false;
            _ = RunAsync(ShowSelectedAsync);
        }
    }

    partial void OnDetailsChanged(SupplierDetails? value) => OnPropertyChanged(nameof(HasSelection));

    [RelayCommand]
    private Task FindAsync() => RunAsync(RefreshListAsync);

    // ------------------------------------------------------------------ profile

    [RelayCommand]
    private void NewSupplier()
    {
        _editingId = null;
        ProfileHeading = "New supplier";
        FormName = string.Empty;
        FormCompany = FormContact = FormPhone = FormWhatsApp = FormEmail = FormAddress = FormNtn = FormStrn = FormCreditLimit = FormNotes = null;
        FormTerms = "0";
        FormActive = true;
        IsPaymentOpen = IsOpeningOpen = false;
        IsProfileOpen = true;
    }

    [RelayCommand]
    private void EditSupplier()
    {
        if (Details is not { } d)
        {
            return;
        }

        _editingId = d.Id;
        ProfileHeading = $"Change {d.Code} {d.Name}";
        FormName = d.Name;
        (FormCompany, FormContact, FormPhone, FormWhatsApp, FormEmail, FormAddress) = (d.CompanyName, d.ContactPerson, d.Phone, d.WhatsApp, d.Email, d.Address);
        (FormNtn, FormStrn, FormNotes, FormActive) = (d.TaxNumber, d.SalesTaxNumber, d.Notes, d.IsActive);
        FormTerms = d.PaymentTermsDays.ToString(CultureInfo.InvariantCulture);
        FormCreditLimit = Amounts.Edit(d.CreditLimit);
        IsPaymentOpen = IsOpeningOpen = false;
        IsProfileOpen = true;
    }

    [RelayCommand]
    private async Task SaveSupplierAsync()
    {
        if (string.IsNullOrWhiteSpace(FormName))
        {
            ErrorMessage = "Type the supplier's name.";
            return;
        }

        if (!int.TryParse(FormTerms?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var terms) || terms > 365)
        {
            ErrorMessage = "Payment terms: type the days of credit, from 0 (pay on delivery) to 365.";
            return;
        }

        decimal? limit = null;
        if (!string.IsNullOrWhiteSpace(FormCreditLimit))
        {
            if (!Amounts.TryParse(FormCreditLimit, out var value) || value < 0)
            {
                ErrorMessage = "Credit limit: type an amount, or leave it empty for no limit.";
                return;
            }

            limit = value;
        }

        var input = new SupplierInput(FormName, FormCompany, FormContact, FormPhone, FormWhatsApp, FormEmail, FormAddress, FormNtn, FormStrn, terms,
            CanSeeFigures ? limit : Details?.CreditLimit, FormNotes, FormActive);
        if (_editingId is null && !CanSeeFigures)
        {
            input = input with { CreditLimit = null };
        }

        Guid id = _editingId ?? Guid.Empty;
        var editing = _editingId is not null;
        if (!await RunAsync(async () =>
            {
                if (editing)
                {
                    await _suppliers.UpdateAsync(id, input);
                }
                else
                {
                    id = await _suppliers.CreateAsync(input);
                }
            }))
        {
            return;
        }

        IsProfileOpen = false;
        await RunAsync(RefreshListAsync, editing ? $"{FormName} saved." : $"Supplier {FormName} added.");
        Selected = Suppliers.FirstOrDefault(s => s.Item.Id == id);
    }

    [RelayCommand]
    private async Task CloseFormAsync()
    {
        IsProfileOpen = IsPaymentOpen = IsOpeningOpen = false;
        await RunAsync(ShowSelectedAsync);
    }

    // ------------------------------------------------------------------ payments

    [RelayCommand]
    private void StartPayment()
    {
        if (Details is null)
        {
            return;
        }

        _paymentKey = Guid.CreateVersion7();
        PayAmount = PayReference = PayNotes = null;
        PayDate = Dates.Edit(Today);
        PayMethod = Methods.FirstOrDefault();
        PayTargets.Clear();
        PayTargets.Add(OnAccount);
        foreach (var bill in OpenBills)
        {
            PayTargets.Add(new PayTargetOption(bill.Bill.DocumentId, bill.Text, bill.Bill.Open));
        }

        PayTarget = PayTargets[0];
        IsProfileOpen = IsOpeningOpen = false;
        IsPaymentOpen = true;
    }

    partial void OnPayTargetChanged(PayTargetOption? value)
    {
        if (value?.Open is { } open && string.IsNullOrWhiteSpace(PayAmount))
        {
            PayAmount = Amounts.Edit(open);
        }
    }

    [RelayCommand]
    private async Task SavePaymentAsync()
    {
        if (Details is not { } supplier)
        {
            return;
        }

        if (!Amounts.TryParse(PayAmount, out var amount) || amount <= 0)
        {
            ErrorMessage = "Type the amount paid.";
            return;
        }

        if (!Dates.TryParse(PayDate, out var date))
        {
            ErrorMessage = "Type the payment date, e.g. 13 Dec 2026.";
            return;
        }

        if (PayMethod is null)
        {
            ErrorMessage = "Choose how the supplier was paid.";
            return;
        }

        var bill = PayTarget?.BillId is { } billId ? OpenBills.FirstOrDefault(b => b.Bill.DocumentId == billId) : null;
        var balance = supplier.Totals?.Balance ?? 0;
        var advance = amount > Math.Max(balance, 0);
        if (!_dialogs.Confirm("Record the payment?",
                $"{Amounts.Format(amount)} to {supplier.Name} by {PayMethod.Name}" + (bill is null ? string.Empty : $" for {bill.Bill.Number}") + "."
                + (advance ? $" This is more than is owed ({Amounts.Format(Math.Max(balance, 0))}); the rest is kept as an advance." : string.Empty)
                + " A recorded payment cannot be deleted.", "Record payment"))
        {
            return;
        }

        SupplierPaymentResult? result = null;
        var request = new SupplierPaymentRequest(supplier.Id, amount, date, PayMethod.Id, PayReference, _paymentKey, bill?.Bill.DocumentId, PayNotes);
        if (!await RunAsync(async () => result = await _suppliers.PayAsync(request)))
        {
            return;
        }

        IsPaymentOpen = false;
        _paymentKey = Guid.CreateVersion7();
        await RunAsync(async () =>
        {
            await ShowSelectedAsync();
            await RefreshListAsync();
            await RefreshPaymentsAsync();
            if (CanSeeFigures)
            {
                await RefreshAgeingAsync();
            }
        }, $"Payment {result!.Number} recorded: {Amounts.Format(result.Amount)}. {supplier.Name}: {Dates.Balance(result.BalanceAfter)}.");
        if (_dialogs.Confirm("Print the payment voucher?", $"Voucher {result.Number} for {Amounts.Format(result.Amount)}.", "Print", "Not now"))
        {
            await PrintVoucherForAsync(result.Id, isReprint: false);
        }
    }

    [RelayCommand]
    private Task PrintVoucherAsync() => SelectedPayment is { } row ? PrintVoucherForAsync(row.Item.Id, isReprint: true) : Task.CompletedTask;

    /// <summary>The voucher in the receipt preview: A4 or A5 by default, with the shop's details of the day of the payment.</summary>
    private async Task PrintVoucherForAsync(Guid paymentId, bool isReprint)
    {
        var shown = StatusMessage;
        PaymentVoucher? voucher = null;
        Application.Receipts.ReceiptSettings? settings = null;
        string? printer = null;
        if (!await RunAsync(async () =>
            {
                voucher = await _suppliers.GetVoucherAsync(paymentId);
                settings = await _settings.GetReceiptsAsync();
                printer = (await _settings.GetHardwareAsync()).ReceiptPrinter;
            }, shown))
        {
            return;
        }

        if (_dialogs.ShowReceiptPreview(_receipts.SupplierPayment(voucher!, isReprint), settings!, printer) is { } done)
        {
            StatusMessage = done;
        }
    }

    [RelayCommand]
    private async Task TakeBackPaymentAsync()
    {
        if (SelectedPayment is not { } row || !CanTakeBack)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(TakeBackReason))
        {
            ErrorMessage = "Type why the payment is wrong.";
            return;
        }

        if (!_dialogs.Confirm($"Take back payment {row.Item.Number}?",
                $"{row.AmountText} to {row.Item.Supplier} on {row.DateText}. The shop owes the supplier this amount again. Both entries stay in the books.", "Take it back", "Keep it",
                destructive: true))
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _suppliers.ReversePaymentAsync(row.Item.Id, TakeBackReason, _takeBackKey);
            _takeBackKey = Guid.CreateVersion7();
            TakeBackReason = string.Empty;
            await ShowSelectedAsync();
            await RefreshListAsync();
            await RefreshPaymentsAsync();
            if (CanSeeFigures)
            {
                await RefreshAgeingAsync();
            }
        }, $"Payment {row.Item.Number} was taken back.");
    }

    // ------------------------------------------------------------------ opening balance

    [RelayCommand]
    private void StartOpening()
    {
        OpeningAmount = null;
        OpeningIsAdvance = false;
        OpeningDate = Dates.Edit(Today);
        IsProfileOpen = IsPaymentOpen = false;
        IsOpeningOpen = true;
    }

    [RelayCommand]
    private async Task SaveOpeningAsync()
    {
        if (Details is not { } supplier)
        {
            return;
        }

        if (!Amounts.TryParse(OpeningAmount, out var amount) || amount <= 0)
        {
            ErrorMessage = "Type the amount owed to the supplier (or paid in advance).";
            return;
        }

        if (!Dates.TryParse(OpeningDate, out var date))
        {
            ErrorMessage = "Type the date of the balance, e.g. 30 Jun 2026.";
            return;
        }

        var text = OpeningIsAdvance ? $"an advance of {Amounts.Format(amount)} paid to {supplier.Name}" : $"{Amounts.Format(amount)} owed to {supplier.Name}";
        if (!_dialogs.Confirm("Enter the opening balance?", $"Opening balance on {Dates.Edit(date)}: {text}. It can be entered once only.", "Enter balance"))
        {
            return;
        }

        if (await RunAsync(() => _suppliers.SetOpeningBalanceAsync(supplier.Id, OpeningIsAdvance ? -amount : amount, date)))
        {
            IsOpeningOpen = false;
            await RunAsync(async () =>
            {
                await ShowSelectedAsync();
                await RefreshListAsync();
                await RefreshAgeingAsync();
            }, "Opening balance entered.");
        }
    }

    // ------------------------------------------------------------------ statement

    [RelayCommand]
    private async Task PrintStatementAsync()
    {
        if (Details is not { } supplier)
        {
            return;
        }

        SupplierStatement? statement = null;
        BusinessProfileDto? business = null;
        if (await RunAsync(async () =>
            {
                statement = await _suppliers.GetStatementAsync(supplier.Id);
                business = await _business.GetAsync();
            }, StatusMessage))
        {
            _dialogs.ShowPrintPreview(PrintPreview.Of($"Statement {supplier.Code}", () => _documents.Statement(statement!, business)));
        }
    }

    [RelayCommand]
    private Task ReloadAgeingAsync() => RunAsync(RefreshAgeingAsync);

    [RelayCommand]
    private Task ReloadPaymentsAsync() => RunAsync(RefreshPaymentsAsync);

    // ------------------------------------------------------------------ loading

    private async Task RefreshListAsync()
    {
        var selectedId = Selected?.Item.Id;
        var items = await _suppliers.GetListAsync(Search);
        Suppliers.Clear();
        foreach (var item in items)
        {
            Suppliers.Add(new SupplierRow(item));
        }

        var again = Suppliers.FirstOrDefault(s => s.Item.Id == selectedId);
        if (!ReferenceEquals(again, Selected))
        {
            Selected = again;
        }
    }

    private async Task RefreshPaymentsAsync()
    {
        Payments.Clear();
        foreach (var payment in await _suppliers.GetPaymentsAsync(take: 1000))
        {
            Payments.Add(new PaymentRow(payment));
        }
    }

    private async Task RefreshAgeingAsync()
    {
        var rows = await _suppliers.GetAgeingAsync();
        Ageing.Clear();
        foreach (var row in rows)
        {
            Ageing.Add(new AgeingLine(row));
        }

        AgeingTotalText = rows.Count == 0
            ? null
            : $"Owed {Amounts.Format(rows.Sum(r => r.Payable))}, of which overdue {Amounts.Format(rows.Sum(r => r.Overdue))}"
              + (rows.Sum(r => r.Advance) is > 0 and var advance ? $"; advances paid {Amounts.Format(advance)}." : ".");
    }

    private async Task ShowSelectedAsync()
    {
        Statement.Clear();
        OpenBills.Clear();
        if (Selected is not { } row)
        {
            Details = null;
            return;
        }

        var d = await _suppliers.GetAsync(row.Item.Id);
        Details = d;
        ContactText = string.Join("  ·  ", new[]
        {
            d.CompanyName, d.ContactPerson, d.Phone is null ? null : "Phone " + d.Phone, d.WhatsApp is null ? null : "WhatsApp " + d.WhatsApp, d.Email, d.Address,
            d.TaxNumber is null ? null : "NTN " + d.TaxNumber, d.SalesTaxNumber is null ? null : "STRN " + d.SalesTaxNumber,
        }.Where(t => !string.IsNullOrWhiteSpace(t)));
        TermsText = (d.PaymentTermsDays == 0 ? "Pays on delivery" : $"{d.PaymentTermsDays} days credit") + (d.IsActive ? string.Empty : " · switched off")
            + (string.IsNullOrWhiteSpace(d.Notes) ? string.Empty : " · " + d.Notes);
        if (d.Totals is { } t)
        {
            BalanceText = Dates.Balance(t.Balance);
            PurchasesText = Amounts.Format(t.Purchases + Math.Max(t.OpeningBalance, 0));
            PaymentsText = Amounts.Format(t.Payments + t.Returns);
            OverdueText = Amounts.Format(t.Overdue);
            LimitText = d.CreditLimit is { } limit ? Amounts.Format(limit) : "No limit";
        }

        if (CanSeeAccount)
        {
            var statement = await _suppliers.GetStatementAsync(d.Id);
            foreach (var line in statement.Lines.Reverse())
            {
                Statement.Add(new StatementRow(line));
            }

            foreach (var bill in await _suppliers.GetOpenBillsAsync(d.Id))
            {
                OpenBills.Add(new OpenBillRow(bill));
            }
        }
    }
}
