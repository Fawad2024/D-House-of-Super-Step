using System.Collections.ObjectModel;
using System.Globalization;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Employees;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Employees;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public sealed record TargetLine(TargetRow Row)
{
    public string TargetText => Row.Target > 0 ? Amounts.Format(Row.Target) : "No target";
    public string SalesText => Amounts.Format(Row.Sales);
    public string ReachedText => Row.Percent is { } percent ? $"{percent:0.#}%" : string.Empty;
    public double Bar => (double)Math.Clamp(Row.Percent ?? 0, 0, 100);
    public bool HasTarget => Row.Target > 0;
    public string LeftText => Row.Target == 0 ? string.Empty : Row.IsReached ? "Target reached" : $"{Amounts.Format(Row.Target - Row.Sales)} to go";
}

/// <summary>The Sales targets tab: each person's sales of a month against the target.</summary>
public sealed partial class SalesTargetsViewModel : AccountsTabViewModel
{
    private readonly IEmployeeService _employees;

    public SalesTargetsViewModel(IEmployeeService employees, CurrentSession session, DisplayTimeZone timeZone, TimeProvider timeProvider)
        : base(timeZone, timeProvider)
    {
        ArgumentNullException.ThrowIfNull(session);
        _employees = employees;
        MayManage = session.HasPermission(Permissions.EmployeesManage);
        Months = EmployeeForm.MonthOptions(Today, ahead: 1, back: 24);
        _month = Months[1];
    }

    private bool MayManage { get; }
    public IReadOnlyList<Option<DateOnly>> Months { get; }
    public ObservableCollection<TargetLine> Rows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSet))]
    private Option<DateOnly> _month;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSet), nameof(SetHeading))]
    private TargetLine? _selected;

    [ObservableProperty] private string _amountText = string.Empty;

    public bool CanSet => MayManage && Selected is not null && Month.Value >= new DateOnly(Today.Year, Today.Month, 1);
    public string SetHeading => Selected is { } row ? $"Monthly target of {row.Row.FullName}" : string.Empty;

    partial void OnMonthChanged(Option<DateOnly> value) => _ = RunAsync(ReadAsync);

    partial void OnSelectedChanged(TargetLine? value) => AmountText = value is { Row.Target: > 0 } ? Amounts.Edit(value.Row.Target) : string.Empty;

    protected override async Task ReadAsync()
    {
        var month = Month;
        var chosen = Selected?.Row.EmployeeId;
        var rows = await _employees.GetTargetsAsync(month.Value);
        if (month == Month)
        {
            EmployeeForm.Fill(Rows, rows.Select(r => new TargetLine(r)));
            Selected = Rows.FirstOrDefault(r => r.Row.EmployeeId == chosen);
        }
    }

    [RelayCommand]
    private Task SetAsync() => Selected is not { } row ? Task.CompletedTask : RunAsync(async () =>
    {
        await _employees.SetTargetAsync(row.Row.EmployeeId, Month.Value, EmployeeForm.Amount(AmountText, "Target"));
        await ReadAsync();
    }, $"The target of {row.Row.FullName} counts from {Month.Name}, until you set another one.");
}

public sealed record RuleRow(CommissionRuleItem Item)
{
    public string RateText => Item.Rate > 0 ? EmployeeText.Rate(Item.Basis, Item.Rate) : "No usual rate";
    public string MoreText => string.Join("  ·  ", Item.Categories.Select(c => c.Rate > 0 ? $"{c.Category}: {EmployeeText.Rate(c.Basis, c.Rate)}" : $"{c.Category}: none")
        .Concat(Item.TargetBonus > 0 ? [$"Target bonus {Amounts.Format(Item.TargetBonus)}"] : []));
    public string UsedText => !Item.IsActive ? "Switched off" : Item.Employees switch { 0 => "Nobody yet", 1 => "1 employee", var n => $"{n} employees" };
}

/// <summary>A category with its own rate on the form.</summary>
public sealed partial class CategoryRateRow(Guid categoryId, string category, Option<CommissionBasis> basis, string rateText) : ObservableObject
{
    public Guid CategoryId { get; } = categoryId;
    public string Category { get; } = category;
    [ObservableProperty] private Option<CommissionBasis> _basis = basis;
    [ObservableProperty] private string _rateText = rateText;
}

/// <summary>The Commission rules tab: percent of sales or rupees per pair, other rates for some categories, and a bonus for reaching the target.</summary>
public sealed partial class CommissionRulesViewModel : AccountsTabViewModel
{
    private readonly IPayrollService _payroll;
    private readonly DialogService _dialogs;
    private string _original = string.Empty;
    private Guid? _editing;

    public CommissionRulesViewModel(IPayrollService payroll, DialogService dialogs, CurrentSession session, DisplayTimeZone timeZone, TimeProvider timeProvider)
        : base(timeZone, timeProvider)
    {
        ArgumentNullException.ThrowIfNull(session);
        (_payroll, _dialogs) = (payroll, dialogs);
        CanManage = session.HasPermission(Permissions.EmployeesManage) && session.HasPermission(Permissions.AccountsViewSalaries);
        _basis = Bases[0];
    }

    public bool CanManage { get; }
    public ObservableCollection<RuleRow> Items { get; } = [];
    public IReadOnlyList<Option<CommissionBasis>> Bases { get; } = [new(CommissionBasis.PercentOfSales, "Percent of sales"), new(CommissionBasis.FixedPerPiece, "Rupees for each pair")];
    public ObservableCollection<CategoryRateRow> Rates { get; } = [];
    public ObservableCollection<NamedOption> Categories { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChoosing))]
    private bool _isEditing;

    [ObservableProperty] private string _formTitle = string.Empty;
    [ObservableProperty] private string _name = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RateLabel), nameof(Example))]
    private Option<CommissionBasis> _basis;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Example))]
    private string _rateText = string.Empty;

    [ObservableProperty] private string _bonusText = string.Empty;
    [ObservableProperty] private bool _isActive = true;
    [ObservableProperty] private NamedOption? _category;

    public bool IsChoosing => !IsEditing;
    public string RateLabel => Basis.Value == CommissionBasis.PercentOfSales ? "Percent" : "Rupees a pair";

    public string? Example => !Amounts.TryParse(RateText, out var rate) || rate <= 0 ? null
        : Basis.Value == CommissionBasis.PercentOfSales ? $"A pair sold for Rs 5,000 after discounts earns {Amounts.Format(Domain.Common.Money.Round(rate * 50m))}."
        : $"Two pairs earn {Amounts.Format(2 * rate)}, whatever they cost.";

    private string FormState => string.Join('|', Name, Basis.Value, RateText, BonusText, IsActive, string.Join(',', Rates.Select(r => $"{r.CategoryId}:{r.Basis.Value}:{r.RateText}")));
    public override bool HasUnsavedChanges => IsEditing && FormState != _original;

    protected override async Task ReadAsync() => EmployeeForm.Fill(Items, (await _payroll.GetRulesAsync()).Select(r => new RuleRow(r)));

    [RelayCommand]
    private Task NewAsync() => OpenAsync(null);

    [RelayCommand]
    private Task EditAsync(RuleRow? row) => row is null ? Task.CompletedTask : OpenAsync(row.Item);

    private Task OpenAsync(CommissionRuleItem? rule) => RunAsync(async () =>
    {
        if (HasUnsavedChanges && !_dialogs.Confirm("Throw away what you typed?", "The rule on the form is not saved yet.", "Throw away", destructive: true))
        {
            return;
        }

        EmployeeForm.Fill(Categories, await _payroll.GetCategoriesAsync());
        (_editing, FormTitle) = (rule?.Id, rule is null ? "New commission rule" : $"Change \"{rule.Name}\"");
        Name = rule?.Name ?? string.Empty;
        Basis = Bases.First(b => b.Value == (rule?.Basis ?? CommissionBasis.PercentOfSales));
        RateText = Number(rule?.Rate);
        BonusText = Number(rule?.TargetBonus);
        IsActive = rule?.IsActive ?? true;
        EmployeeForm.Fill(Rates, (rule?.Categories ?? []).Select(c => new CategoryRateRow(c.CategoryId, c.Category, Bases.First(b => b.Value == c.Basis), c.Rate.ToString("0.####", CultureInfo.InvariantCulture))));
        _original = FormState;
        IsEditing = true;
    });

    private static string Number(decimal? value) => value is > 0 ? value.Value.ToString("0.####", CultureInfo.InvariantCulture) : string.Empty;

    [RelayCommand]
    private void AddCategory()
    {
        if (Category is not { } category)
        {
            ErrorMessage = "Choose the category first.";
        }
        else if (Rates.All(r => r.CategoryId != category.Id))
        {
            Rates.Add(new CategoryRateRow(category.Id, category.Name, Basis, string.Empty));
            Category = null;
        }
    }

    [RelayCommand]
    private void RemoveCategory(CategoryRateRow? row)
    {
        if (row is not null)
        {
            Rates.Remove(row);
        }
    }

    [RelayCommand]
    private Task SaveAsync()
    {
        var name = Name.Trim();
        return RunAsync(async () =>
        {
            await _payroll.SaveRuleAsync(new CommissionRuleInput(_editing, Name, Basis.Value, EmployeeForm.Amount(RateText, RateLabel), EmployeeForm.Amount(BonusText, "Target bonus"),
                [.. Rates.Select(r => (r.CategoryId, r.Basis.Value, EmployeeForm.Amount(r.RateText, r.Category)))], IsActive));
            IsEditing = false;
            await ReadAsync();
        }, $"\"{name}\" is saved. It counts for sales from now on; earlier sales keep their commission.");
    }

    [RelayCommand]
    private void Cancel()
    {
        if (!HasUnsavedChanges || _dialogs.Confirm("Throw away what you typed?", "The changes were not saved.", "Throw away", destructive: true))
        {
            IsEditing = false;
            ErrorMessage = null;
        }
    }
}
