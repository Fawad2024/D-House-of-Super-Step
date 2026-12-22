using System.Collections.ObjectModel;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Employees;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Employees;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public sealed record StaffRow(EmployeeItem Item)
{
    public string Detail => string.Join("  ·  ", new[] { Item.Code, Item.Designation, Item.Phone }.Where(t => !string.IsNullOrEmpty(t)));
    public string StateText => Item.IsActive ? EmployeeText.Of(Item.Status) : "Has left";
    public string TargetText => Item.MonthlyTarget > 0 ? Amounts.Format(Item.MonthlyTarget) : string.Empty;
}

public sealed record DetailLine(string Name, string Value);

/// <summary>The Employees tab: the list of staff, one person's details, and the form to register or change them.</summary>
public sealed partial class StaffViewModel(IEmployeeService employees, DialogService dialogs, DisplayTimeZone timeZone, TimeProvider timeProvider) : AccountsTabViewModel(timeZone, timeProvider)
{
    private static readonly Option<Guid?> NoRule = new(null, "No commission");
    private static readonly Option<Guid?> NoUser = new(null, "Does not sign in");
    private bool _loading;
    private bool _isNew;
    private string _original = string.Empty;

    public ObservableCollection<StaffRow> Items { get; } = [];
    public ObservableCollection<DetailLine> Details { get; } = [];
    public ObservableCollection<NamedOption> Branches { get; } = [];
    public ObservableCollection<Option<Guid?>> Rules { get; } = [];
    public ObservableCollection<Option<Guid?>> Users { get; } = [];
    public IReadOnlyList<Option<EmploymentStatus>> Statuses { get; } = [.. Enum.GetValues<EmploymentStatus>().Select(s => new Option<EmploymentStatus>(s, EmployeeText.Of(s)))];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanManage), nameof(SeesPay))]
    private EmployeeDesk? _desk;

    public bool CanManage => Desk?.CanManage == true;
    public bool SeesPay => Desk?.SeesPay == true;

    [ObservableProperty] private string _search = string.Empty;
    [ObservableProperty] private bool _showsLeft;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsViewing), nameof(IsChoosing), nameof(Heading), nameof(IsWorking), nameof(HasLeftNow))]
    private StaffRow? _selected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsViewing), nameof(IsChoosing), nameof(IsListEnabled))]
    private bool _isEditing;

    [ObservableProperty] private bool _isLeaving;
    [ObservableProperty] private DateTime? _lastDay;

    public bool IsListEnabled => !IsEditing;
    public bool IsViewing => !IsEditing && Selected is not null;
    public bool IsChoosing => !IsEditing && Selected is null;
    public bool IsWorking => Selected is { Item.IsActive: true };
    public bool HasLeftNow => Selected is { Item.IsActive: false };
    public string Heading => Selected?.Item.FullName ?? string.Empty;

    // ------------------------------------------------------------------ form

    [ObservableProperty] private string _formTitle = string.Empty;
    [ObservableProperty] private bool _canChangeCode;
    [ObservableProperty] private string _code = string.Empty;
    [ObservableProperty] private string _fullName = string.Empty;
    [ObservableProperty] private string _phone = string.Empty;
    [ObservableProperty] private string _designation = string.Empty;
    [ObservableProperty] private DateTime? _joinedOn;
    [ObservableProperty] private NamedOption? _branch;
    [ObservableProperty] private Option<EmploymentStatus>? _status;
    [ObservableProperty] private string _salaryText = string.Empty;
    [ObservableProperty] private Option<Guid?>? _rule;
    [ObservableProperty] private string _targetText = string.Empty;
    [ObservableProperty] private Option<Guid?>? _user;

    private string FormState => string.Join('|', Code, FullName, Phone, Designation, JoinedOn, Branch?.Id, Status?.Value, SalaryText, Rule?.Value, TargetText, User?.Value);

    public override bool HasUnsavedChanges => IsEditing && FormState != _original;

    // ------------------------------------------------------------------ list

    protected override Task ReadAsync() => ReadAsync(Selected?.Item.Id);

    private async Task ReadAsync(Guid? select)
    {
        Desk = await employees.GetDeskAsync();
        if (IsEditing)
        {
            return; // keep what is being typed
        }

        var rows = await employees.GetListAsync(Search, ShowsLeft);
        _loading = true;
        EmployeeForm.Fill(Items, rows.Select(r => new StaffRow(r)));
        Selected = Items.FirstOrDefault(i => i.Item.Id == select);
        _loading = false;
        ShowDetails();
    }

    partial void OnSearchChanged(string value) => _ = RunAsync(ReadAsync);

    partial void OnShowsLeftChanged(bool value) => _ = RunAsync(ReadAsync);

    partial void OnSelectedChanged(StaffRow? value)
    {
        if (!_loading)
        {
            ShowDetails();
        }
    }

    private void ShowDetails()
    {
        IsLeaving = false;
        if (Selected?.Item is not { } e)
        {
            Details.Clear();
            return;
        }

        List<DetailLine> lines =
        [
            new("Employee ID", e.Code), new("Designation", e.Designation ?? "Not entered"), new("Phone", e.Phone ?? "Not entered"), new("Branch", e.Branch),
            new("Joined", EmployeeForm.Day(e.JoinedOn)), new("Employment", EmployeeText.Of(e.Status)),
            new("Monthly sales target", e.MonthlyTarget > 0 ? Amounts.Format(e.MonthlyTarget) : "None"), new("User account", e.Username ?? "Does not sign in"),
        ];
        if (e.LeftOn is { } left)
        {
            lines.Insert(5, new DetailLine("Last day", EmployeeForm.Day(left)));
        }

        if (e.MonthlySalary is { } salary)
        {
            lines.Add(new DetailLine("Monthly salary", salary > 0 ? Amounts.Format(salary) : "Not entered"));
            lines.Add(new DetailLine("Commission", e.CommissionRule ?? "None"));
        }

        EmployeeForm.Fill(Details, lines);
    }

    // ------------------------------------------------------------------ registering and changing

    [RelayCommand]
    private Task NewAsync() => RunAsync(async () =>
    {
        await OptionsAsync(null);
        (_isNew, CanChangeCode, FormTitle) = (true, true, "New employee");
        Code = await employees.SuggestCodeAsync();
        FullName = Phone = Designation = SalaryText = TargetText = string.Empty;
        JoinedOn = Today;
        Branch = Branches.FirstOrDefault(b => b.Id == Desk!.BranchId) ?? Branches.FirstOrDefault();
        (Status, Rule, User) = (Statuses[0], Rules[0], Users[0]);
        _original = FormState;
        IsEditing = true;
    });

    [RelayCommand]
    private Task EditAsync() => Selected?.Item is not { } e ? Task.CompletedTask : RunAsync(async () =>
    {
        await OptionsAsync(e);
        (_isNew, CanChangeCode, FormTitle) = (false, false, $"Change {e.FullName}");
        (Code, FullName, Phone, Designation) = (e.Code, e.FullName, e.Phone ?? string.Empty, e.Designation ?? string.Empty);
        JoinedOn = e.JoinedOn.ToDateTime(TimeOnly.MinValue);
        Branch = Branches.FirstOrDefault(b => b.Id == e.BranchId);
        Status = Statuses.First(s => s.Value == e.Status);
        SalaryText = e.MonthlySalary > 0 ? Amounts.Edit(e.MonthlySalary) : string.Empty;
        TargetText = e.MonthlyTarget > 0 ? Amounts.Edit(e.MonthlyTarget) : string.Empty;
        Rule = Rules.First(r => r.Value == e.CommissionRuleId);
        User = Users.FirstOrDefault(u => u.Value == e.UserId) ?? Users[0];
        _original = FormState;
        IsEditing = true;
    });

    private async Task OptionsAsync(EmployeeItem? e)
    {
        Desk = await employees.GetDeskAsync();
        EmployeeForm.Fill(Branches, Desk.Branches);
        List<Option<Guid?>> rules = [NoRule, .. Desk.Rules.Select(r => new Option<Guid?>(r.Id, r.Name))];
        if (e?.CommissionRuleId is { } own && rules.TrueForAll(r => r.Value != own))
        {
            rules.Add(new Option<Guid?>(own, e.CommissionRule ?? "Switched off"));
        }

        EmployeeForm.Fill(Rules, rules);
        List<Option<Guid?>> users = [NoUser, .. (await employees.GetUserOptionsAsync(e?.Id)).Select(u => new Option<Guid?>(u.Id, u.Name))];
        if (e?.UserId is { } linked && users.TrueForAll(u => u.Value != linked))
        {
            users.Add(new Option<Guid?>(linked, e.Username ?? "Account switched off"));
        }

        EmployeeForm.Fill(Users, users);
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var name = FullName.Trim();
        var wasNew = _isNew;
        if (await RunAsync(async () =>
            {
                var id = await employees.SaveAsync(new EmployeeInput(_isNew ? null : Selected!.Item.Id, Code, FullName, Phone, Designation,
                    JoinedOn is { } joined ? DateOnly.FromDateTime(joined) : throw new AppValidationException("Choose the joining date."),
                    Branch?.Id ?? throw new AppValidationException("Choose the branch."), Status?.Value ?? EmploymentStatus.Permanent, EmployeeForm.Amount(TargetText, "Monthly sales target"),
                    User?.Value)
                {
                    MonthlySalary = SeesPay ? EmployeeForm.Amount(SalaryText, "Monthly salary") : null,
                    SetsCommission = SeesPay,
                    CommissionRuleId = SeesPay ? Rule?.Value : null,
                });
                IsEditing = false;
                await ReadAsync(id);
            }))
        {
            StatusMessage = wasNew ? $"{name} is registered." : $"{name} was saved.";
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        if (!HasUnsavedChanges || dialogs.Confirm("Throw away what you typed?", "The changes were not saved.", "Throw away", destructive: true))
        {
            IsEditing = false;
            ErrorMessage = null;
        }
    }

    // ------------------------------------------------------------------ leaving and coming back

    [RelayCommand]
    private void AskLeave() => (IsLeaving, LastDay) = (true, Today);

    [RelayCommand]
    private void CancelLeave() => IsLeaving = false;

    [RelayCommand]
    private Task LeaveAsync() => Selected?.Item is not { } e ? Task.CompletedTask : RunAsync(async () =>
    {
        await employees.DeactivateAsync(e.Id, DayOf(LastDay));
        ShowsLeft = true;
        await ReadAsync(e.Id);
    }, $"{e.FullName} no longer works here. All records stay." + (e.Username is null ? string.Empty : $" Their account '{e.Username}' still works: switch it off on the Users page."));

    [RelayCommand]
    private Task ReturnAsync() => Selected?.Item is not { } e ? Task.CompletedTask : RunAsync(async () =>
    {
        await employees.ActivateAsync(e.Id);
        await ReadAsync(e.Id);
    }, $"{e.FullName} works here again. Change the joining date if it is a new start.");
}
