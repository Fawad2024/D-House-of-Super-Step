using System.Collections.ObjectModel;
using System.Globalization;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Finance;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>The right-hand side of the first tab: the expense form, the chosen voucher and the manager approval.</summary>
public sealed partial class ExpensesViewModel
{
    private Guid _entryKey = Guid.CreateVersion7();
    private Guid _actionKey = Guid.CreateVersion7();
    private (Guid Id, DateOnly DueDate)? _fromRegular;
    private ExpenseReceiptFile? _receipt;
    private Func<ManagerApprovalRequest?, bool, Task<bool>>? _pending;
    private ManagerApprovalRequiredException? _approvalNeeded;
    private string? _duplicateMessage;

    [ObservableProperty] private ExpenseDesk? _desk;

    // ------------------------------------------------------------------ what the panel shows

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsForm), nameof(ShowsDetails), nameof(ShowsNothing))]
    private bool _isApprovalOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsForm), nameof(ShowsDetails), nameof(ShowsNothing), nameof(DetailsTitle), nameof(CanPrint), nameof(CanPay), nameof(CanReverse),
        nameof(CanDecide), nameof(CanRefuse), nameof(CanCopy), nameof(CashLeftClosedShift), nameof(HasReceipts))]
    private ExpenseDetails? _details;

    public bool ShowsForm => !IsApprovalOpen && Details is null && CanCreate;
    public bool ShowsDetails => !IsApprovalOpen && Details is not null;
    public bool ShowsNothing => !IsApprovalOpen && Details is null && !CanCreate;

    // ------------------------------------------------------------------ the form

    [ObservableProperty] private string _amountText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CategoryHint))]
    private ExpenseCategoryOption? _selectedCategory;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPaidLater), nameof(SaveText))]
    private bool _isPaid = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PaymentHint), nameof(ReferenceLabel))]
    private ExpensePaymentOption? _selectedPayment;

    [ObservableProperty] private DateTime? _expenseDate;
    [ObservableProperty] private DateTime? _dueDate;
    [ObservableProperty] private string _payee = string.Empty;
    [ObservableProperty] private string _description = string.Empty;
    [ObservableProperty] private string _reference = string.Empty;
    [ObservableProperty] private string _notes = string.Empty;
    [ObservableProperty] private ExpenseBranchOption? _selectedBranch;
    [ObservableProperty] private string? _receiptName;
    [ObservableProperty] private string? _regularText;

    public ObservableCollection<ExpenseCategoryOption> Categories { get; } = [];
    public ObservableCollection<ExpensePaymentOption> PaymentOptions { get; } = [];
    public ObservableCollection<ExpenseBranchOption> Branches { get; } = [];

    public bool IsPaidLater
    {
        get => !IsPaid;
        set => IsPaid = !value;
    }

    public string? CategoryHint => SelectedCategory?.Hint;
    public string? PaymentHint => SelectedPayment?.Hint;
    public string ReferenceLabel => SelectedPayment?.RequiresReference == true ? "Reference number (needed)" : "Reference or bill number (optional)";
    public string SaveText => IsPaid ? "Save expense" : "Save bill to pay later";

    public string ApprovalText => Desk is not { } desk ? string.Empty
        : CanApproveExpenses ? string.Empty
        : desk.ApprovalLimit > 0 ? $"Above {TillMath.Rs(desk.ApprovalLimit)} an expense must be approved." : "Every expense must be approved.";

    private void ApplyDeskToForm(ExpenseDesk desk)
    {
        var (category, payment, branch) = (SelectedCategory?.Id, (SelectedPayment?.MethodId, SelectedPayment?.CashSource), SelectedBranch?.Id);
        Fill(Categories, desk.Categories);
        Fill(PaymentOptions, desk.PaymentOptions);
        Fill(Branches, desk.Branches);
        SelectedCategory = Categories.FirstOrDefault(c => c.Id == category);
        SelectedPayment = PaymentOptions.FirstOrDefault(p => (p.MethodId, p.CashSource) == payment) ?? PaymentOptions.FirstOrDefault();
        SelectedBranch = Branches.FirstOrDefault(b => b.Id == (branch ?? desk.BranchId)) ?? Branches.FirstOrDefault();
        PayOption ??= PaymentOptions.FirstOrDefault();
        OnPropertyChanged(nameof(ApprovalText));

        static void Fill<T>(ObservableCollection<T> list, IReadOnlyList<T> items)
        {
            list.Clear();
            foreach (var item in items)
            {
                list.Add(item);
            }
        }
    }

    /// <summary>Opens an empty form.</summary>
    [RelayCommand]
    private void AddExpense()
    {
        ShowForm();
        StatusMessage = null;
    }

    private void ShowForm()
    {
        CancelApproval();
        Details = null;
        SelectedItem = null;
    }

    [RelayCommand]
    private void ClearForm()
    {
        _entryKey = Guid.CreateVersion7();
        _fromRegular = null;
        _receipt = null;
        (ReceiptName, RegularText) = (null, null);
        (AmountText, Payee, Description, Reference, Notes) = (string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);
        SelectedCategory = null;
        IsPaid = true;
        SelectedPayment = PaymentOptions.FirstOrDefault();
        SelectedBranch = Branches.FirstOrDefault(b => b.Id == Desk?.BranchId) ?? Branches.FirstOrDefault();
        ExpenseDate = Today;
        DueDate = null;
    }

    /// <summary>Fills the form from a regular expense that is due; nothing is recorded until Save.</summary>
    [RelayCommand]
    private void EnterDue(DueExpenseRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        ShowForm();
        ClearForm();
        var item = row.Item;
        _fromRegular = (item.Id, item.NextDueDate);
        RegularText = $"Regular expense: {item.Description}, due {item.NextDueDate.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture)}. Check the amount, then save.";
        AmountText = item.Amount.ToString("0.##", CultureInfo.InvariantCulture);
        SelectedCategory = Categories.FirstOrDefault(c => c.Id == item.CategoryId);
        SelectedBranch = Branches.FirstOrDefault(b => b.Id == item.BranchId) ?? SelectedBranch;
        Description = item.Description;
        Payee = item.Payee ?? string.Empty;
    }

    [RelayCommand]
    private async Task SkipDueAsync(DueExpenseRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!_dialogs.Confirm("Skip this expense?", $"{row.Text}\n{row.WhenText}\n\nNothing is recorded for this date. You are reminded again next time it is due.", "Skip it", "Keep it"))
        {
            return;
        }

        if (await RunAsync(() => _setup.SkipAsync(row.Item.Id, row.Item.NextDueDate)))
        {
            await LoadExpensesAsync($"{row.Item.Description} was skipped this time.");
        }
    }

    [RelayCommand]
    private async Task AttachReceiptAsync()
    {
        if (await PickReceiptAsync() is { } file)
        {
            _receipt = file;
            ReceiptName = file.FileName;
        }
    }

    [RelayCommand]
    private void RemoveReceipt() => (_receipt, ReceiptName) = (null, null);

    private async Task<ExpenseReceiptFile?> PickReceiptAsync()
    {
        if (_dialogs.PickReceiptFile("Choose a photo or PDF of the bill") is not { } path)
        {
            return null;
        }

        ExpenseReceiptFile? file = null;
        await RunAsync(async () => file = await ReceiptFiles.ReadAsync(path), StatusMessage);
        return file;
    }

    [RelayCommand]
    private async Task SaveExpenseAsync()
    {
        if (TillMath.Amount(AmountText) is not { } amount || amount <= 0)
        {
            ErrorMessage = "Type the amount in rupees, for example 2500.";
            return;
        }

        if (SelectedCategory is null)
        {
            ErrorMessage = "Choose what the expense is for.";
            return;
        }

        if (ExpenseDate is not { } date)
        {
            ErrorMessage = "Choose the date of the expense.";
            return;
        }

        var request = new NewExpense(SelectedBranch?.Id ?? Desk?.BranchId ?? Guid.Empty, DateOnly.FromDateTime(date), SelectedCategory.Id, Optional(Description), amount, _entryKey)
        {
            IsPaid = IsPaid,
            PaymentMethodId = IsPaid ? SelectedPayment?.MethodId : null,
            CashSource = IsPaid ? SelectedPayment?.CashSource : null,
            DueDate = !IsPaid && DueDate is { } due ? DateOnly.FromDateTime(due) : null,
            Payee = Optional(Payee),
            Reference = Optional(Reference),
            Notes = Optional(Notes),
            Receipt = _receipt,
            RecurringExpenseId = _fromRegular?.Id,
            RecurringDueDate = _fromRegular?.DueDate,
        };
        CanSendForApproval = !(IsPaid && SelectedPayment?.CashSource == CashSource.Drawer);
        await SubmitAsync((approval, send) => SaveAsync(request with { Approval = approval, SendForApproval = send }));
    }

    private async Task<bool> SaveAsync(NewExpense request)
    {
        ExpenseResult? result = null;
        if (!await TryAsync(async () => result = await _expenses.SaveAsync(request)))
        {
            if (_duplicateMessage is not { } message
                || !_dialogs.Confirm("Is this a second expense?", message, "Yes, save this one too", "No, do not save"))
            {
                return false;
            }

            ErrorMessage = null;
            _pending = (approval, send) => SaveAsync(request with { AllowDuplicate = true, Approval = approval, SendForApproval = send });
            return await SaveAsync(request with { AllowDuplicate = true });
        }

        ClearForm();
        await ShowResultAsync(result!);
        return true;
    }

    /// <summary>Refreshes the page and opens the voucher just recorded.</summary>
    private async Task ShowResultAsync(ExpenseResult result)
    {
        _actionKey = Guid.CreateVersion7();
        await RunAsync(async () => Details = await _expenses.GetDetailsAsync(result.Id));
        await LoadExpensesAsync(result.Message);
    }

    // ------------------------------------------------------------------ the chosen voucher

    public string DetailsTitle => Details is { } d ? d.Item.Number is { } number ? $"Expense {number}" : "Expense without a number yet" : string.Empty;
    public ObservableCollection<ExpenseFact> Facts { get; } = [];
    public ObservableCollection<ExpenseHistoryRow> History { get; } = [];
    public ObservableCollection<ExpenseReceiptInfo> Receipts { get; } = [];
    public bool HasReceipts => Details is { Receipts.Count: > 0 };
    public bool CashLeftClosedShift => Details is { CashLeftClosedShift: true };
    public bool CanPrint => Details?.Item.Number is not null;
    public bool CanPay => CanCreate && Details?.Item.State == ExpenseState.Unpaid;
    public bool CanReverse => CanCreate && Details?.Item.State is ExpenseState.Paid or ExpenseState.Unpaid;
    public bool CanDecide => CanApproveExpenses && Details?.Item.State == ExpenseState.Waiting;
    public bool CanRefuse => CanCreate && Details?.Item.State == ExpenseState.Waiting;
    public bool CanCopy => CanCreate && Details is not null && Details.Item.State != ExpenseState.Reversal;

    [ObservableProperty] private ExpensePaymentOption? _payOption;
    [ObservableProperty] private DateTime? _payDate;
    [ObservableProperty] private string _payReference = string.Empty;
    [ObservableProperty] private string _actionReason = string.Empty;
    [ObservableProperty] private bool _cashBackInDrawer;

    private Task<bool> OpenDetailsAsync(Guid id) => RunAsync(async () =>
    {
        CancelApproval();
        Details = await _expenses.GetDetailsAsync(id);
    });

    partial void OnDetailsChanged(ExpenseDetails? value)
    {
        Facts.Clear();
        History.Clear();
        Receipts.Clear();
        (ActionReason, PayReference, CashBackInDrawer) = (string.Empty, string.Empty, false);
        _actionKey = Guid.CreateVersion7();
        if (value is null)
        {
            return;
        }

        PayOption = PaymentOptions.FirstOrDefault();
        PayDate = Today;
        var item = value.Item;
        Fact("Amount", TillMath.Rs(item.Amount));
        Fact("Category", item.Category);
        Fact("What for", item.Description);
        Fact("Date", Day(item.Date));
        Fact("Paid to", item.Payee);
        Fact("State", ExpenseText.Of(item.State) + (value.ReversedByNumber is { } by ? $" by {by}" : value.ReversesNumber is { } of ? $" of {of}" : string.Empty));
        Fact("Paid by", item.State == ExpenseState.Unpaid ? null : item.PaidBy + (value.PaidOn is { } paid && paid != item.Date ? $" on {Day(paid)}" : string.Empty));
        Fact("Pay by", item.State == ExpenseState.Unpaid && item.DueDate is { } due ? Day(due) : null);
        Fact("Reference", value.Reference);
        Fact("Payment reference", value.PaymentReference == value.Reference ? null : value.PaymentReference);
        Fact("Branch", item.Branch);
        Fact("Entered by", value.Item.EnteredBy);
        Fact("Approved by", value.ApprovedBy);
        Fact("Notes", value.Notes);
        foreach (var line in value.History)
        {
            History.Add(new ExpenseHistoryRow(_timeZone.Format(line.WhenUtc, "dd-MMM-yyyy hh:mm tt"), line.Text, line.By));
        }

        foreach (var receipt in value.Receipts)
        {
            Receipts.Add(receipt);
        }

        void Fact(string label, string? text)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                Facts.Add(new ExpenseFact(label, text));
            }
        }

        static string Day(DateOnly date) => date.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture);
    }

    [RelayCommand]
    private Task PayExpenseAsync()
    {
        if (Details is not { } details || PayOption is null || PayDate is not { } date)
        {
            ErrorMessage = "Choose how and when it was paid.";
            return Task.CompletedTask;
        }

        var request = new PayExpenseRequest(details.Item.Id, DateOnly.FromDateTime(date), PayOption.MethodId, PayOption.CashSource, Optional(PayReference), _actionKey);
        CanSendForApproval = false;
        return SubmitAsync((approval, _) => ActAsync(() => _expenses.PayAsync(request with { Approval = approval })));
    }

    [RelayCommand]
    private async Task ReverseExpenseAsync()
    {
        if (Details is not { } details)
        {
            return;
        }

        if (Optional(ActionReason) is not { } reason)
        {
            ErrorMessage = "Type why the expense is reversed.";
            return;
        }

        if (!_dialogs.Confirm($"Reverse {details.Item.Number}?",
                $"{details.Item.Description} · {TillMath.Rs(details.Item.Amount)}\n\nA new entry takes it out of the accounts. Both stay in the history. This cannot be undone.",
                "Reverse it", "Keep it", destructive: true))
        {
            return;
        }

        var request = new ReverseExpenseRequest(details.Item.Id, reason, _actionKey, CashBackInDrawer);
        CanSendForApproval = false;
        await SubmitAsync((approval, _) => ActAsync(() => _expenses.ReverseAsync(request with { Approval = approval })));
    }

    [RelayCommand]
    private async Task ApproveExpenseAsync()
    {
        if (Details is { } details)
        {
            await ActAsync(() => _expenses.ApproveAsync(details.Item.Id));
        }
    }

    [RelayCommand]
    private async Task RejectExpenseAsync()
    {
        if (Details is not { } details)
        {
            return;
        }

        if (Optional(ActionReason) is not { } reason)
        {
            ErrorMessage = "Type why the expense is not approved.";
            return;
        }

        await ActAsync(async () =>
        {
            await _expenses.RejectAsync(details.Item.Id, reason);
            return new ExpenseResult(details.Item.Id, null, false, "The expense was not approved. It is not in the accounts.");
        });
    }

    private async Task<bool> ActAsync(Func<Task<ExpenseResult>> action)
    {
        ExpenseResult? result = null;
        if (!await TryAsync(async () => result = await action()))
        {
            return false;
        }

        await ShowResultAsync(result!);
        return true;
    }

    /// <summary>Fills the form like the voucher on screen, for the next expense of the same kind.</summary>
    [RelayCommand]
    private void CopyExpense()
    {
        if (Details is not { } details)
        {
            return;
        }

        var item = details.Item;
        ShowForm();
        ClearForm();
        AmountText = item.Amount.ToString("0.##", CultureInfo.InvariantCulture);
        SelectedCategory = Categories.FirstOrDefault(c => c.Id == item.CategoryId);
        Description = item.Description;
        Payee = item.Payee ?? string.Empty;
        StatusMessage = "Copied. Check the amount and date, then save.";
    }

    [RelayCommand]
    private async Task AddReceiptAsync()
    {
        if (Details is not { } details || await PickReceiptAsync() is not { } file)
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _expenses.AddReceiptAsync(details.Item.Id, file);
            Details = await _expenses.GetDetailsAsync(details.Item.Id);
        }, $"{file.FileName} was attached.");
    }

    [RelayCommand]
    private Task OpenReceiptAsync(ExpenseReceiptInfo receipt) => RunAsync(async () => ReceiptFiles.Open(await _expenses.GetReceiptAsync(receipt.Id)), StatusMessage);

    [RelayCommand]
    private async Task PrintVoucherAsync()
    {
        BusinessProfileDto? business = null;
        if (Details is { } details && await RunAsync(async () => business = await _business.GetAsync(), StatusMessage))
        {
            _dialogs.ShowPrintPreview(PrintPreview.Of($"Expense {details.Item.Number}", () => _documents.ExpenseVoucher(details, business)));
        }
    }

    // ------------------------------------------------------------------ manager approval

    [ObservableProperty] private string _approvalMessage = string.Empty;
    [ObservableProperty] private string _managerUsername = string.Empty;
    [ObservableProperty] private string _managerPassword = string.Empty;
    [ObservableProperty] private string _approvalReason = string.Empty;
    [ObservableProperty] private bool _canSendForApproval;

    /// <summary>Runs an action; when it needs approval, opens the approval panel and runs it again once approved.</summary>
    private Task SubmitAsync(Func<ManagerApprovalRequest?, bool, Task<bool>> action)
    {
        _pending = action;
        return action(null, false);
    }

    /// <summary>Like RunAsync, but a request for approval opens the panel and a possible duplicate is asked about.</summary>
    private async Task<bool> TryAsync(Func<Task> operation)
    {
        (_approvalNeeded, _duplicateMessage) = (null, null);
        var done = await RunAsync(async () =>
        {
            try
            {
                await operation();
            }
            catch (ManagerApprovalRequiredException ex)
            {
                _approvalNeeded = ex;
            }
            catch (PossibleDuplicateExpenseException ex)
            {
                _duplicateMessage = ex.Message;
            }
        });

        if (_approvalNeeded is { } needed)
        {
            ApprovalMessage = needed.Message;
            IsApprovalOpen = true;
            return false;
        }

        if (!done || _duplicateMessage is not null)
        {
            return false;
        }

        IsApprovalOpen = false;
        _pending = null;
        return true;
    }

    [RelayCommand]
    private async Task ApproveAsync()
    {
        if (string.IsNullOrWhiteSpace(ManagerUsername) || string.IsNullOrEmpty(ManagerPassword))
        {
            ErrorMessage = "Type the username and password of someone who may approve expenses.";
            return;
        }

        if (_pending is not { } pending)
        {
            CancelApproval();
            return;
        }

        var approval = new ManagerApprovalRequest(string.Empty, string.Empty, ManagerUsername.Trim(), ManagerPassword, Optional(ApprovalReason));
        ManagerPassword = string.Empty;
        if (await pending(approval, false))
        {
            (ManagerUsername, ApprovalReason) = (string.Empty, string.Empty);
        }
    }

    /// <summary>No manager is here: the expense waits on the list until someone approves it.</summary>
    [RelayCommand]
    private async Task SendForApprovalAsync()
    {
        if (_pending is { } pending)
        {
            await pending(null, true);
        }
    }

    [RelayCommand]
    private void CancelApproval()
    {
        IsApprovalOpen = false;
        ManagerPassword = string.Empty;
        _pending = null;
    }
}
