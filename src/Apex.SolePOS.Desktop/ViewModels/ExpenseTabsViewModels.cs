using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>A category's share of the spending, drawn as a bar (0 to 100) next to its amount.</summary>
public sealed record CategoryBar(string Category, string AmountText, double Percent, string PercentText);

/// <summary>The Reports tab: choose a report and a period, see it and save it to Excel.</summary>
public sealed partial class ExpenseReportsViewModel : ViewModelBase
{
    private readonly IExpenseReportService _reports;
    private readonly DialogService _dialogs;

    public ExpenseReportsViewModel(IExpenseReportService reports, CurrentSession session, DialogService dialogs, TimeProvider timeProvider, DisplayTimeZone timeZone)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(timeZone);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _reports = reports;
        _dialogs = dialogs;
        CanExport = session.HasPermission(Permissions.DataExport);
        var today = timeZone.ToLocal(timeProvider.GetUtcNow().UtcDateTime).Date;
        _from = new DateTime(today.Year, today.Month, 1);
        _to = today;
        _report = Reports[0];
        Months = [.. Enumerable.Range(0, 36).Select(i => new DateOnly(today.Year, today.Month, 1).AddMonths(-i))
            .Select(m => new Choice<DateOnly>(m, m.ToString("MMMM yyyy", CultureInfo.InvariantCulture)))];
        Years = [.. Enumerable.Range(0, 6).Select(i => new Choice<DateOnly>(new DateOnly(today.Year - i, 1, 1), (today.Year - i).ToString(CultureInfo.InvariantCulture)))];
        (_month, _year) = (Months[0], Years[0]);
    }

    public IReadOnlyList<ExpenseReportInfo> Reports { get; } = ExpenseReportService.Catalog;
    public IReadOnlyList<Choice<DateOnly>> Months { get; }
    public IReadOnlyList<Choice<DateOnly>> Years { get; }
    public bool CanExport { get; }
    public ObservableCollection<CategoryBar> Bars { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsRange), nameof(NeedsMonth), nameof(NeedsYear))]
    private ExpenseReportInfo _report;

    [ObservableProperty] private DateTime? _from;
    [ObservableProperty] private DateTime? _to;
    [ObservableProperty] private Choice<DateOnly> _month;
    [ObservableProperty] private Choice<DateOnly> _year;
    [ObservableProperty] private bool _showBars;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTable), nameof(Heading), nameof(Note))]
    private ReportTable? _table;

    public bool HasTable => Table is not null;
    public string Heading => Table is { } t ? $"{t.Title} · {t.Subtitle}" : string.Empty;
    public string? Note => Table?.Note ?? (Table is { Rows.Count: 0 } ? "There are no expenses in this period." : null);
    public bool NeedsRange => Report.Period == ExpenseReportPeriod.Range;
    public bool NeedsMonth => Report.Period == ExpenseReportPeriod.Month;
    public bool NeedsYear => Report.Period == ExpenseReportPeriod.Year;

    partial void OnReportChanged(ExpenseReportInfo value) => _ = ShowAsync();

    partial void OnMonthChanged(Choice<DateOnly> value) => _ = ShowAsync();

    partial void OnYearChanged(Choice<DateOnly> value) => _ = ShowAsync();

    public Task LoadAsync() => ShowAsync();

    private (DateOnly From, DateOnly To) Period() => Report.Period switch
    {
        ExpenseReportPeriod.Month => (Month.Value, Month.Value),
        ExpenseReportPeriod.Year => (Year.Value, Year.Value),
        _ when From is { } from && To is { } to => (DateOnly.FromDateTime(from), DateOnly.FromDateTime(to)),
        _ => throw new AppValidationException("Choose both dates."),
    };

    [RelayCommand]
    private Task ShowAsync() => RunAsync(async () =>
    {
        var kind = Report.Kind;
        var (from, to) = Period();
        var table = await _reports.RunAsync(kind, from, to);
        if (Report.Kind != kind)
        {
            return; // another report was chosen meanwhile
        }

        Bars.Clear();
        if (kind == ExpenseReportKind.Categories)
        {
            var lines = table.Rows.Select(r => (Name: (string)r[0]!, Amount: (decimal)r[2]!, Share: r[3] as decimal?)).Where(l => l.Amount > 0).ToList();
            var largest = lines.Count == 0 ? 0m : lines.Max(l => l.Amount);
            foreach (var line in lines)
            {
                Bars.Add(new CategoryBar(line.Name, TillMath.Rs(line.Amount), (double)(line.Amount / largest * 100m),
                    line.Share is { } share ? share.ToString("0.#", CultureInfo.InvariantCulture) + "%" : string.Empty));
            }
        }

        ShowBars = Bars.Count > 0;
        Table = table;
    }, StatusMessage);

    [RelayCommand]
    private async Task ExportAsync()
    {
        var (from, to) = (default(DateOnly), default(DateOnly));
        if (!await RunAsync(() =>
            {
                (from, to) = Period();
                return Task.CompletedTask;
            }))
        {
            return;
        }

        if (_dialogs.PickSpreadsheetToSave("Save the report", $"{Report.Name} {from:yyyy-MM-dd}.xlsx") is not { } path)
        {
            return;
        }

        if (await RunAsync(async () =>
            {
                using var buffer = new MemoryStream();
                await _reports.ExportAsync(Report.Kind, from, to, buffer);
                await File.WriteAllBytesAsync(path, buffer.ToArray());
            }, $"Saved to {path}") && _dialogs.Confirm("Report saved", $"The report was saved to\n{path}", "Open it", "Close"))
        {
            await RunAsync(() =>
            {
                DialogService.OpenFile(path);
                return Task.CompletedTask;
            }, $"Saved to {path}");
        }
    }
}

/// <summary>One category of the monthly budget.</summary>
public sealed partial class BudgetRow(BudgetLine line) : ObservableObject
{
    private readonly string _saved = line.Budget == 0 ? string.Empty : line.Budget.ToString("0.##", CultureInfo.InvariantCulture);

    public Guid CategoryId { get; } = line.CategoryId;
    public string Category { get; } = line.Category;
    public string SpentText { get; } = TillMath.Rs(line.Spent);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChanged), nameof(LeftText), nameof(Percent), nameof(IsOver), nameof(HasBudget))]
    private string _budgetText = line.Budget == 0 ? string.Empty : line.Budget.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>Null when the text is not an amount.</summary>
    public decimal? Budget => string.IsNullOrWhiteSpace(BudgetText) ? 0m : TillMath.Amount(BudgetText);
    public bool IsChanged => BudgetText.Trim() != _saved;
    public bool HasBudget => Budget is > 0;
    public bool IsOver => HasBudget && line.Spent > Budget;
    public double Percent => HasBudget ? (double)Math.Clamp(line.Spent / Budget!.Value * 100m, 0m, 100m) : 0;

    public string LeftText => !HasBudget ? "No budget" : IsOver ? $"{TillMath.Rs(line.Spent - Budget!.Value)} over budget" : $"{TillMath.Rs(Budget!.Value - line.Spent)} left";
}

/// <summary>The Budget tab: what each category may cost this month, and what it has cost so far.</summary>
public sealed partial class ExpenseBudgetViewModel : ViewModelBase
{
    private readonly IExpenseSetupService _setup;
    private bool _changingMonth;

    public ExpenseBudgetViewModel(IExpenseSetupService setup, CurrentSession session, TimeProvider timeProvider, DisplayTimeZone timeZone)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(timeZone);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _setup = setup;
        CanEdit = session.HasPermission(Permissions.AccountsManageExpenses);
        var today = timeZone.ToLocal(timeProvider.GetUtcNow().UtcDateTime).Date;
        Months = [.. Enumerable.Range(-3, 24).Select(i => new DateOnly(today.Year, today.Month, 1).AddMonths(-i))
            .Select(m => new Choice<DateOnly>(m, m.ToString("MMMM yyyy", CultureInfo.InvariantCulture)))];
        _month = Months[3];
    }

    public bool CanEdit { get; }
    public IReadOnlyList<Choice<DateOnly>> Months { get; }
    public ObservableCollection<BudgetRow> Rows { get; } = [];

    [ObservableProperty] private Choice<DateOnly> _month;
    [ObservableProperty] private string _summary = string.Empty;

    public bool HasUnsavedChanges => CanEdit && Rows.Any(r => r.IsChanged);

    partial void OnMonthChanged(Choice<DateOnly>? oldValue, Choice<DateOnly> newValue)
    {
        if (_changingMonth)
        {
            return;
        }

        if (HasUnsavedChanges && oldValue is not null)
        {
            _changingMonth = true;
            Month = oldValue;
            _changingMonth = false;
            ErrorMessage = "Save the budget (or press Undo) before opening another month.";
            return;
        }

        _ = LoadAsync();
    }

    public Task LoadAsync() => HasUnsavedChanges ? Task.CompletedTask : RunAsync(ReadAsync, StatusMessage);

    private async Task ReadAsync()
    {
        var lines = await _setup.GetBudgetAsync(Month.Value);
        Show(lines.Select(l => new BudgetRow(l)));
    }

    private void Show(IEnumerable<BudgetRow> rows)
    {
        foreach (var row in Rows)
        {
            row.PropertyChanged -= OnRowChanged;
        }

        Rows.Clear();
        foreach (var row in rows)
        {
            row.PropertyChanged += OnRowChanged;
            Rows.Add(row);
        }

        UpdateSummary();
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e) => UpdateSummary();

    private void UpdateSummary()
    {
        Summary = $"Budget of the month: {TillMath.Rs(Rows.Sum(r => r.Budget ?? 0m))}" + (Rows.Count(r => r.IsOver) is var over and > 0
            ? $" · {over} {(over == 1 ? "category is" : "categories are")} over budget"
            : string.Empty);
        OnPropertyChanged(nameof(HasUnsavedChanges));
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (Rows.FirstOrDefault(r => r.Budget is null) is { } wrong)
        {
            ErrorMessage = $"Type the budget of {wrong.Category} in rupees, for example 25000 (or leave it empty).";
            return;
        }

        await RunAsync(async () =>
        {
            await _setup.SaveBudgetAsync(Month.Value, Rows.Where(r => r.IsChanged).ToDictionary(r => r.CategoryId, r => r.Budget!.Value));
            await ReadAsync();
        }, $"Budget of {Month.Text} saved.");
    }

    [RelayCommand]
    private Task UndoAsync() => RunAsync(ReadAsync);

    /// <summary>Types last month's budget into the empty boxes; nothing is saved until Save.</summary>
    [RelayCommand]
    private Task CopyLastMonthAsync() => RunAsync(async () =>
    {
        var last = (await _setup.GetBudgetAsync(Month.Value.AddMonths(-1))).Where(l => l.Budget > 0).ToDictionary(l => l.CategoryId, l => l.Budget);
        if (last.Count == 0)
        {
            throw new AppValidationException("The month before has no budget to copy.");
        }

        foreach (var row in Rows.Where(r => string.IsNullOrWhiteSpace(r.BudgetText) && last.ContainsKey(r.CategoryId)))
        {
            row.BudgetText = last[row.CategoryId].ToString("0.##", CultureInfo.InvariantCulture);
        }
    }, "Last month's budget was copied into the empty boxes. Check it, then save.");
}

public sealed record OwnerMoneyRow(OwnerMoneyItem Item)
{
    public string DateText => Item.Date.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture);
    public string KindText => ExpenseText.Of(Item.Kind) + (Item.IsReversal ? " (reversal)" : string.Empty);
    public string AmountText => (Item.Amount < 0 ? "− " : string.Empty) + TillMath.Rs(Math.Abs(Item.Amount));
    public string StateText => Item.IsReversed ? "Reversed" : string.Empty;
    public bool CanReverse => Item is { Id: not null, IsReversal: false, IsReversed: false };
}

/// <summary>The Owner's money tab: money the owner puts into the shop or takes out. It is never income or an expense.</summary>
public sealed partial class OwnerMoneyViewModel : ViewModelBase
{
    private readonly IOwnerMoneyService _ownerMoney;
    private readonly DialogService _dialogs;
    private Guid _key = Guid.CreateVersion7();

    public OwnerMoneyViewModel(IOwnerMoneyService ownerMoney, DialogService dialogs, TimeProvider timeProvider, DisplayTimeZone timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _ownerMoney = ownerMoney;
        _dialogs = dialogs;
        var today = timeZone.ToLocal(timeProvider.GetUtcNow().UtcDateTime).Date;
        (_date, _to, _from) = (today, today, today.AddDays(-89));
    }

    public ObservableCollection<OwnerMoneyRow> Items { get; } = [];
    public ObservableCollection<ExpensePaymentOption> Options { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPutIn))]
    private bool _isTakenOut = true;

    public bool IsPutIn
    {
        get => !IsTakenOut;
        set => IsTakenOut = !value;
    }

    [ObservableProperty] private string _amountText = string.Empty;
    [ObservableProperty] private DateTime? _date;
    [ObservableProperty] private ExpensePaymentOption? _option;
    [ObservableProperty] private string _description = string.Empty;
    [ObservableProperty] private string _reference = string.Empty;
    [ObservableProperty] private DateTime? _from;
    [ObservableProperty] private DateTime? _to;
    [ObservableProperty] private string _summary = string.Empty;
    [ObservableProperty] private string _reverseReason = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReverseSelected))]
    private OwnerMoneyRow? _selectedItem;

    public bool CanReverseSelected => SelectedItem?.CanReverse == true;
    public bool HasUnsavedChanges => AmountText.Length > 0;

    public Task LoadAsync() => RunAsync(ReadAsync, StatusMessage);

    [RelayCommand]
    private Task ShowAsync() => RunAsync(ReadAsync);

    private async Task ReadAsync()
    {
        if (Options.Count == 0)
        {
            foreach (var option in await _ownerMoney.GetOptionsAsync())
            {
                Options.Add(option);
            }

            Option = Options.FirstOrDefault();
        }

        if (From is not { } from || To is not { } to)
        {
            throw new AppValidationException("Choose both dates.");
        }

        var items = await _ownerMoney.GetListAsync(DateOnly.FromDateTime(from), DateOnly.FromDateTime(to));
        Items.Clear();
        foreach (var item in items)
        {
            Items.Add(new OwnerMoneyRow(item));
        }

        var taken = items.Where(i => i.Kind == OwnerMoneyKind.Drawing).Sum(i => i.Amount);
        var put = items.Where(i => i.Kind == OwnerMoneyKind.Contribution).Sum(i => i.Amount);
        Summary = $"Taken out {TillMath.Rs(taken)} · put in {TillMath.Rs(put)}";
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (TillMath.Amount(AmountText) is not { } amount || amount <= 0)
        {
            ErrorMessage = "Type the amount in rupees, for example 50000.";
            return;
        }

        if (Date is not { } date || Option is null)
        {
            ErrorMessage = "Choose the date and where the money was.";
            return;
        }

        var kind = IsTakenOut ? OwnerMoneyKind.Drawing : OwnerMoneyKind.Contribution;
        var request = new OwnerMoneyRequest(kind, DateOnly.FromDateTime(date), amount, Option.MethodId, Option.CashSource, Description, Reference, _key);
        await RunAsync(async () =>
        {
            await _ownerMoney.SaveAsync(request);
            _key = Guid.CreateVersion7();
            (AmountText, Description, Reference) = (string.Empty, string.Empty, string.Empty);
            await ReadAsync();
        }, $"Recorded: {ExpenseText.Of(kind).ToLowerInvariant()}, {TillMath.Rs(amount)}.");
    }

    [RelayCommand]
    private async Task ReverseAsync()
    {
        if (SelectedItem is not { Item.Id: { } id, CanReverse: true } row)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(ReverseReason))
        {
            ErrorMessage = "Type why the entry is wrong.";
            return;
        }

        if (!_dialogs.Confirm("Reverse this entry?", $"{row.KindText} · {row.AmountText} · {row.DateText}\n\nA new entry takes it back. Both stay in the history.", "Reverse it", "Keep it",
                destructive: true))
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _ownerMoney.ReverseAsync(id, ReverseReason, Guid.CreateVersion7());
            ReverseReason = string.Empty;
            await ReadAsync();
        }, "The entry was reversed.");
    }
}

public sealed record ExpenseCategoryRow(ExpenseCategoryItem Item)
{
    public string PrivacyText => ExpenseText.Of(Item.Privacy);
    public string StateText => Item.IsActive ? "In use" : "Switched off";
}

public sealed record RegularExpenseRow(RecurringExpenseItem Item)
{
    public string AmountText => TillMath.Rs(Item.Amount);
    public string FrequencyText => ExpenseText.Of(Item.Frequency);

    public string NextText => Item.IsFinished ? "Finished" : !Item.IsActive ? "Switched off" : Item.NextDueDate.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture)
        + (Item.IsDue ? " (due)" : string.Empty);
}

/// <summary>The Set-up tab: the expense categories and the regular expenses the page reminds about.</summary>
public sealed partial class ExpenseSetupViewModel : ViewModelBase
{
    private readonly IExpenseSetupService _setup;
    private readonly IExpenseService _expenses;
    private readonly DateTime _today;
    private Guid? _categoryId;
    private Guid? _regularId;

    public ExpenseSetupViewModel(IExpenseSetupService setup, IExpenseService expenses, TimeProvider timeProvider, DisplayTimeZone timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _setup = setup;
        _expenses = expenses;
        _today = timeZone.ToLocal(timeProvider.GetUtcNow().UtcDateTime).Date;
        _privacy = PrivacyChoices[0];
        _frequency = Frequencies[1];
        _firstDueDate = _today;
    }

    public ObservableCollection<ExpenseCategoryRow> Categories { get; } = [];
    public ObservableCollection<RegularExpenseRow> Regular { get; } = [];
    public ObservableCollection<ExpenseCategoryOption> CategoryOptions { get; } = [];
    public ObservableCollection<ExpenseBranchOption> Branches { get; } = [];

    public IReadOnlyList<Choice<ExpensePrivacy>> PrivacyChoices { get; } =
        [.. new[] { ExpensePrivacy.Normal, ExpensePrivacy.Salary, ExpensePrivacy.Confidential }.Select(p => new Choice<ExpensePrivacy>(p, ExpenseText.Of(p)))];

    public IReadOnlyList<Choice<RecurringFrequency>> Frequencies { get; } =
        [.. Enum.GetValues<RecurringFrequency>().Select(f => new Choice<RecurringFrequency>(f, ExpenseText.Of(f)))];

    public bool HasUnsavedChanges => (_categoryId is null && CategoryName.Length > 0) || (_regularId is null && RegularAmountText.Length > 0);

    // ------------------------------------------------------------------ categories

    [ObservableProperty] private ExpenseCategoryRow? _selectedCategory;
    [ObservableProperty] private string _categoryName = string.Empty;
    [ObservableProperty] private Choice<ExpensePrivacy> _privacy;
    [ObservableProperty] private bool _categoryIsActive = true;
    [ObservableProperty] private string _categoryFormTitle = "New category";

    partial void OnSelectedCategoryChanged(ExpenseCategoryRow? value)
    {
        _categoryId = value?.Item.Id;
        CategoryName = value?.Item.Name ?? string.Empty;
        Privacy = PrivacyChoices.First(p => p.Value == (value?.Item.Privacy ?? ExpensePrivacy.Normal));
        CategoryIsActive = value?.Item.IsActive ?? true;
        CategoryFormTitle = value is null ? "New category" : $"Change {value.Item.Name}";
    }

    [RelayCommand]
    private void NewCategory()
    {
        SelectedCategory = null;
        OnSelectedCategoryChanged(null);
    }

    [RelayCommand]
    private async Task SaveCategoryAsync()
    {
        var name = CategoryName.Trim();
        if (await RunAsync(() => _setup.SaveCategoryAsync(_categoryId, name, Privacy.Value, CategoryIsActive)))
        {
            NewCategory();
            await RunAsync(ReadAsync, $"{name} saved.");
        }
    }

    // ------------------------------------------------------------------ regular expenses

    [ObservableProperty] private RegularExpenseRow? _selectedRegular;
    [ObservableProperty] private string _regularFormTitle = "New regular expense";
    [ObservableProperty] private ExpenseCategoryOption? _regularCategory;
    [ObservableProperty] private ExpenseBranchOption? _regularBranch;
    [ObservableProperty] private string _regularDescription = string.Empty;
    [ObservableProperty] private string _regularAmountText = string.Empty;
    [ObservableProperty] private string _regularPayee = string.Empty;
    [ObservableProperty] private Choice<RecurringFrequency> _frequency;
    [ObservableProperty] private DateTime? _firstDueDate;
    [ObservableProperty] private DateTime? _endDate;
    [ObservableProperty] private bool _regularIsActive = true;

    partial void OnSelectedRegularChanged(RegularExpenseRow? value)
    {
        var item = value?.Item;
        _regularId = item?.Id;
        RegularFormTitle = item is null ? "New regular expense" : $"Change {item.Description}";
        RegularCategory = CategoryOptions.FirstOrDefault(c => c.Id == item?.CategoryId);
        RegularBranch = Branches.FirstOrDefault(b => b.Id == item?.BranchId) ?? Branches.FirstOrDefault();
        RegularDescription = item?.Description ?? string.Empty;
        RegularAmountText = item?.Amount.ToString("0.##", CultureInfo.InvariantCulture) ?? string.Empty;
        RegularPayee = item?.Payee ?? string.Empty;
        Frequency = Frequencies.First(f => f.Value == (item?.Frequency ?? RecurringFrequency.Monthly));
        FirstDueDate = item?.FirstDueDate.ToDateTime(TimeOnly.MinValue) ?? _today;
        EndDate = item?.EndDate?.ToDateTime(TimeOnly.MinValue);
        RegularIsActive = item?.IsActive ?? true;
    }

    [RelayCommand]
    private void NewRegular()
    {
        SelectedRegular = null;
        OnSelectedRegularChanged(null);
    }

    [RelayCommand]
    private async Task SaveRegularAsync()
    {
        if (TillMath.Amount(RegularAmountText) is not { } amount || amount <= 0)
        {
            ErrorMessage = "Type the usual amount in rupees, for example 60000.";
            return;
        }

        if (RegularCategory is null || RegularBranch is null || FirstDueDate is not { } first)
        {
            ErrorMessage = "Choose the category and the first date it is due.";
            return;
        }

        var input = new RecurringExpenseInput(_regularId, RegularBranch.Id, RegularCategory.Id, RegularDescription, amount, RegularPayee, Frequency.Value,
            DateOnly.FromDateTime(first), EndDate is { } end ? DateOnly.FromDateTime(end) : null, RegularIsActive);
        if (await RunAsync(() => _setup.SaveRecurringAsync(input)))
        {
            NewRegular();
            await RunAsync(ReadAsync, "Regular expense saved. You will be reminded when it is due; nothing is recorded by itself.");
        }
    }

    // ------------------------------------------------------------------ loading

    public Task LoadAsync() => HasUnsavedChanges ? Task.CompletedTask : RunAsync(async () =>
    {
        await ReadAsync();
        NewCategory();
        NewRegular();
    }, StatusMessage);

    private async Task ReadAsync()
    {
        var desk = await _expenses.GetDeskAsync();
        CategoryOptions.Clear();
        foreach (var category in desk.Categories)
        {
            CategoryOptions.Add(category);
        }

        Branches.Clear();
        foreach (var branch in desk.Branches)
        {
            Branches.Add(branch);
        }

        RegularBranch ??= Branches.FirstOrDefault(b => b.Id == desk.BranchId) ?? Branches.FirstOrDefault();
        var categories = await _setup.GetCategoriesAsync();
        Categories.Clear();
        foreach (var category in categories)
        {
            Categories.Add(new ExpenseCategoryRow(category));
        }

        var regular = await _setup.GetRecurringAsync();
        Regular.Clear();
        foreach (var item in regular)
        {
            Regular.Add(new RegularExpenseRow(item));
        }
    }
}
