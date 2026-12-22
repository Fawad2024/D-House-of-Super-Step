using System.Collections.ObjectModel;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Windows.Data;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public sealed record UserRow(Guid Id, string Username, string DisplayName, string RolesText, string BranchText, bool IsActive, string StatusText,
    string LastLoginText, bool IsOwner);

public sealed record SignInRow(string When, string Method, string Outcome, bool Succeeded, string Computer);

public sealed record ActivityRow(string When, string What, string Details, string Computer);

public sealed record SessionRow(Guid Id, string Computer, string Started, string LastActive, string Expires, bool IsCurrent, bool CanEnd);

/// <summary>
/// Users and Permissions: the staff list, the selected person's account (details, roles, branch and counter,
/// employee record, sign-in history, activity and open sessions) and the form for a new account. The second tab is
/// the role and permission editor (<see cref="RolesViewModel"/>). Every action is checked again by the services.
/// </summary>
public sealed partial class UsersViewModel : PageViewModel
{
    private readonly IUserManagementService _userService;
    private readonly DisplayTimeZone _timeZone;
    private readonly DialogService _dialogs;
    private readonly TimeProvider _clock;

    public UsersViewModel(IUserManagementService userService, IRoleManagementService roleService, CurrentSession session,
        DisplayTimeZone timeZone, DialogService dialogs, TimeProvider clock)
    {
        _userService = userService;
        _clock = clock;
        _timeZone = timeZone;
        _dialogs = dialogs;
        CanManage = session.HasPermission(Permissions.UsersManage);
        CanViewActivity = session.HasPermission(Permissions.AuditLogView);
        CanSeeRoles = session.HasPermission(Permissions.UsersView);
        RolesEditor = new RolesViewModel(userService, roleService, session, dialogs);
        UsersView = CollectionViewSource.GetDefaultView(Users);
        UsersView.Filter = MatchesSearch;
    }

    public override string Title => "Users and Permissions";
    public override string Subtitle => "Staff accounts, their roles and what each role may do. Every person should have their own account.";

    public override bool HasUnsavedChanges =>
        !string.IsNullOrWhiteSpace(NewUsername) || !string.IsNullOrWhiteSpace(NewDisplayName) || RolesEditor.HasUnsavedChanges;

    public bool CanManage { get; }
    public bool CanViewActivity { get; }
    public bool CanSeeRoles { get; }
    public RolesViewModel RolesEditor { get; }
    public string PasswordRequirements => PasswordPolicy.Requirements;

    public ObservableCollection<UserRow> Users { get; } = [];
    public ICollectionView UsersView { get; }
    public ObservableCollection<RoleChoice> SelectedUserRoles { get; } = [];
    public ObservableCollection<BranchChoice> SelectedUserBranches { get; } = [];
    public ObservableCollection<SignInRow> SignIns { get; } = [];
    public ObservableCollection<ActivityRow> Activity { get; } = [];
    public ObservableCollection<SessionRow> Sessions { get; } = [];
    public ObservableCollection<EmployeeOption> LinkableEmployees { get; } = [];
    public ObservableCollection<RoleChoice> NewUserRoles { get; } = [];
    public ObservableCollection<BranchOption> Branches { get; } = [];

    [ObservableProperty] private string? _searchText;
    [ObservableProperty] private int _visibleCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(ToggleActiveText), nameof(ToggleActiveGlyph))]
    private UserRow? _selectedUser;

    // Details of the selected person.
    [ObservableProperty] private string _editUsername = string.Empty;
    [ObservableProperty] private string _editDisplayName = string.Empty;
    [ObservableProperty] private string? _editRestriction;
    [ObservableProperty] private bool _canEditSelected;
    [ObservableProperty] private string _accountFacts = string.Empty;
    [ObservableProperty] private bool _selectedIsLockedOut;
    [ObservableProperty] private bool _selectedHasPin;
    [ObservableProperty] private bool _selectedMustChangePassword;
    [ObservableProperty] private BranchChoice? _defaultBranch;
    [ObservableProperty] private string? _linkedEmployeeText;
    [ObservableProperty] private bool _hasLinkedEmployee;
    [ObservableProperty] private EmployeeOption? _employeeToLink;
    [ObservableProperty] private string _employeeCode = string.Empty;
    [ObservableProperty] private string _employeeDesignation = string.Empty;
    [ObservableProperty] private string _employeePhone = string.Empty;
    [ObservableProperty] private string _employeeJoinedOn = string.Empty;
    [ObservableProperty] private string _resetPassword = string.Empty;
    [ObservableProperty] private string _resetConfirmPassword = string.Empty;
    [ObservableProperty] private int _detailTab;

    // New account form.
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(FieldRules), nameof(FieldRules.Username))]
    private string _newUsername = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Required(ErrorMessage = "Enter the person's full name.")]
    [MaxLength(User.DisplayNameMaxLength, ErrorMessage = "Use at most 100 characters.")]
    private string _newDisplayName = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(UsersViewModel), nameof(ValidateNewPassword))]
    private string _newPassword = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(UsersViewModel), nameof(ValidateNewConfirmPassword))]
    private string _newConfirmPassword = string.Empty;

    [ObservableProperty] private BranchOption? _newBranch;
    [ObservableProperty] private CounterOption? _newCounter;
    [ObservableProperty] private EmployeeOption? _newEmployee;

    public bool HasSelection => SelectedUser is not null;
    public string ToggleActiveText => SelectedUser?.IsActive == true ? "Disable account" : "Enable account";
    public string ToggleActiveGlyph => SelectedUser?.IsActive == true ? Controls.Icons.Lock : Controls.Icons.CheckMark;
    public IReadOnlyList<CounterOption> NewCounters => NewBranch is null ? [] : [BranchChoice.AnyCounter, .. NewBranch.Counters];
    public bool HasSeveralBranches => Branches.Count > 1;

    public static ValidationResult? ValidateNewPassword(string? value, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var vm = (UsersViewModel)context.ObjectInstance;
        return PasswordPolicy.Check(value, vm.NewUsername) is { } error ? new ValidationResult(error) : ValidationResult.Success;
    }

    public static ValidationResult? ValidateNewConfirmPassword(string? value, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var vm = (UsersViewModel)context.ObjectInstance;
        return value == vm.NewPassword ? ValidationResult.Success : new ValidationResult("The two passwords are not the same.");
    }

    public override Task LoadAsync() => RunAsync(async () =>
    {
        await ReloadAsync();
        if (CanSeeRoles && !RolesEditor.HasPermissionChanges)
        {
            await RolesEditor.LoadAsync();
        }
    });

    public override void OnNavigatedFrom()
    {
        // Drafts (username, name, roles) are kept; passwords are not.
        NewPassword = string.Empty;
        NewConfirmPassword = string.Empty;
        ResetPassword = string.Empty;
        ResetConfirmPassword = string.Empty;
        ClearErrors(nameof(NewPassword));
        ClearErrors(nameof(NewConfirmPassword));
    }

    partial void OnSearchTextChanged(string? value)
    {
        UsersView.Refresh();
        VisibleCount = UsersView.Cast<object>().Count();
    }

    partial void OnNewPasswordChanged(string value)
    {
        if (!string.IsNullOrEmpty(NewConfirmPassword))
        {
            ValidateProperty(NewConfirmPassword, nameof(NewConfirmPassword));
        }
    }

    partial void OnNewBranchChanged(BranchOption? value)
    {
        OnPropertyChanged(nameof(NewCounters));
        NewCounter = BranchChoice.AnyCounter;
    }

    partial void OnSelectedUserChanged(UserRow? value)
    {
        ResetPassword = string.Empty;
        ResetConfirmPassword = string.Empty;
        if (value is not null)
        {
            _ = RunAsync(() => LoadDetailsAsync(value.Id));
        }
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = null;

    /// <summary>Shows the empty "Add a user" form (the details panel closes).</summary>
    [RelayCommand]
    private void StartNewUser() => SelectedUser = null;

    private bool MatchesSearch(object item)
    {
        if (string.IsNullOrWhiteSpace(SearchText) || item is not UserRow row)
        {
            return true;
        }

        var term = SearchText.Trim();
        return row.Username.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
               row.DisplayName.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
               row.RolesText.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
               row.BranchText.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
               row.StatusText.Contains(term, StringComparison.CurrentCultureIgnoreCase);
    }

    private async Task ReloadAsync()
    {
        var selectedId = SelectedUser?.Id;
        var roles = await _userService.GetRolesAsync();
        var users = await _userService.GetUsersAsync();
        var branches = await _userService.GetBranchesAsync();

        var checkedNew = NewUserRoles.Where(r => r.IsChecked).Select(r => r.Id).ToHashSet();
        NewUserRoles.Clear();
        foreach (var role in roles.Where(r => r.AssignRestriction is null))
        {
            NewUserRoles.Add(new RoleChoice(role)
            {
                IsChecked = checkedNew.Count == 0 ? role.Name == SystemRoles.Cashier : checkedNew.Contains(role.Id),
            });
        }

        var newBranchId = NewBranch?.Id;
        var newCounterId = NewCounter?.Id;
        Branches.Clear();
        foreach (var branch in branches)
        {
            Branches.Add(branch);
        }

        OnPropertyChanged(nameof(HasSeveralBranches));
        NewBranch = Branches.FirstOrDefault(b => b.Id == newBranchId) ?? Branches.FirstOrDefault(b => b.IsDefault) ?? Branches.FirstOrDefault();
        NewCounter = NewCounters.FirstOrDefault(c => c.Id == newCounterId) ?? BranchChoice.AnyCounter;

        if (CanManage)
        {
            var newEmployeeId = NewEmployee?.Id;
            LinkableEmployees.Clear();
            foreach (var employee in (await _userService.GetEmployeesAsync()).Where(e => e.UserId is null))
            {
                LinkableEmployees.Add(employee);
            }

            NewEmployee = LinkableEmployees.FirstOrDefault(e => e.Id == newEmployeeId);
        }

        Users.Clear();
        foreach (var u in users)
        {
            var status = !u.IsActive ? "Disabled" : u.IsLockedOut ? "Locked (too many wrong passwords)" : u.MustChangePassword ? "Must change password" : "Active";
            Users.Add(new UserRow(u.Id, u.Username, u.DisplayName, u.RoleName, u.BranchNames, u.IsActive, status,
                u.LastLoginUtc is { } last ? _timeZone.Format(last) : "Never", u.IsOwner));
        }

        VisibleCount = UsersView.Cast<object>().Count();
        var reselect = selectedId is null ? null : Users.FirstOrDefault(u => u.Id == selectedId);
        if (reselect is not null && reselect == SelectedUser)
        {
            await LoadDetailsAsync(reselect.Id);
        }
        else
        {
            SelectedUser = reselect;
        }
    }

    private async Task LoadDetailsAsync(Guid userId)
    {
        var details = await _userService.GetUserAsync(userId);
        var roles = await _userService.GetRolesAsync();
        var branches = Branches.Count > 0 ? Branches.ToList() : [.. await _userService.GetBranchesAsync()];
        if (SelectedUser?.Id != userId)
        {
            return; // the selection moved on while loading
        }

        EditUsername = details.Username;
        EditDisplayName = details.DisplayName;
        EditRestriction = details.IsCurrentUser
            ? "This is your own account. Change your password from the account menu; another administrator changes your roles or access."
            : details.EditRestriction;
        CanEditSelected = CanManage && EditRestriction is null;
        SelectedIsLockedOut = details.IsLockedOut;
        SelectedHasPin = details.HasPin;
        SelectedMustChangePassword = details.MustChangePassword;
        AccountFacts = string.Join("\n", new[]
        {
            $"Account created {_timeZone.Format(details.CreatedAtUtc)}",
            details.LastLoginUtc is { } last ? $"Last signed in {_timeZone.Format(last)}" : "Has never signed in",
            $"Password last changed {_timeZone.Format(details.PasswordChangedAtUtc)}",
            details.HasPin ? "Has a quick PIN for the counter" : "No quick PIN",
            details.IsLockedOut && details.LockoutEndUtc is { } until ? $"Locked until {_timeZone.Format(until)} after too many wrong passwords" : null,
        }.Where(l => l is not null));

        SelectedUserRoles.Clear();
        foreach (var role in roles)
        {
            SelectedUserRoles.Add(new RoleChoice(role) { IsChecked = details.RoleIds.Contains(role.Id) });
        }

        SelectedUserBranches.Clear();
        foreach (var branch in branches)
        {
            var choice = new BranchChoice(branch);
            if (details.Branches.FirstOrDefault(b => b.BranchId == branch.Id) is { } assigned)
            {
                choice.IsChecked = true;
                choice.SelectCounter(assigned.CounterId);
            }

            SelectedUserBranches.Add(choice);
        }

        var defaultId = details.Branches.FirstOrDefault(b => b.IsDefault)?.BranchId;
        DefaultBranch = SelectedUserBranches.FirstOrDefault(b => b.Id == defaultId) ?? SelectedUserBranches.FirstOrDefault(b => b.IsChecked);

        HasLinkedEmployee = details.Employee is not null;
        LinkedEmployeeText = details.Employee is { } employee
            ? $"{employee.FullName} · employee no. {employee.Code}{(employee.Designation is { Length: > 0 } d ? $" · {d}" : string.Empty)}"
            : null;
        EmployeeToLink = null;
        EmployeeCode = string.Empty;
        EmployeeDesignation = string.Empty;
        EmployeePhone = string.Empty;
        EmployeeJoinedOn = DateOnly.FromDateTime(_timeZone.ToLocal(_clock.GetUtcNow().UtcDateTime)).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

        SignIns.Clear();
        foreach (var row in await _userService.GetLoginHistoryAsync(userId))
        {
            SignIns.Add(new SignInRow(_timeZone.Format(row.OccurredAtUtc), DescribeMethod(row), DescribeOutcome(row), row.Succeeded, row.MachineName));
        }

        Activity.Clear();
        if (CanViewActivity)
        {
            foreach (var item in await _userService.GetActivityAsync(userId))
            {
                Activity.Add(new ActivityRow(_timeZone.Format(item.OccurredAtUtc), AuditActions.Describe(item.Action), item.Details ?? string.Empty, item.MachineName));
            }
        }

        await LoadSessionsAsync(userId);
    }

    private async Task LoadSessionsAsync(Guid userId)
    {
        Sessions.Clear();
        foreach (var s in await _userService.GetOpenSessionsAsync(userId))
        {
            Sessions.Add(new SessionRow(s.Id,
                s.Client == SessionClient.Api ? $"{s.MachineName} (network)" : s.MachineName,
                _timeZone.Format(s.StartedAtUtc),
                _timeZone.Format(s.LastActivityAtUtc),
                s.ExpiresAtUtc is { } expires ? _timeZone.Format(expires) : "—",
                s.IsCurrent,
                CanEditSelected && !s.IsCurrent));
        }
    }

    private static string DescribeMethod(LoginHistoryRow row) =>
        row.Result.StartsWith("Unlock:", StringComparison.Ordinal) ? "Unlock screen"
        : row.Result.StartsWith("Approval:", StringComparison.Ordinal) ? "Manager approval"
        : row.Method switch
        {
            SignInMethod.Pin => "PIN",
            SignInMethod.RecoveryKey => "Recovery key",
            _ => "Password",
        };

    private static string DescribeOutcome(LoginHistoryRow row)
    {
        var result = row.Result;
        var colon = result.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0)
        {
            result = result[(colon + 1)..];
        }

        return result switch
        {
            "Success" => "Signed in",
            "InvalidCredentials" => "Wrong password or PIN",
            "LockedOut" => "Account locked",
            "Inactive" => "Account disabled",
            "RateLimited" => "Paused: too many wrong attempts on this computer",
            "PinNotAvailable" => "PIN not available",
            "SelfApproval" => "Refused: own request",
            "NotPermitted" => "Refused: not allowed to approve",
            "UnknownUser" => "Unknown username",
            _ => result,
        };
    }

    private async Task AfterChangeAsync()
    {
        await ReloadAsync();
        if (CanSeeRoles && !RolesEditor.HasPermissionChanges)
        {
            await RolesEditor.LoadAsync();
        }
    }

    [RelayCommand]
    private async Task CreateUserAsync()
    {
        if (!ValidateFields(nameof(NewUsername), nameof(NewDisplayName), nameof(NewPassword), nameof(NewConfirmPassword)))
        {
            return;
        }

        var roleIds = NewUserRoles.Where(r => r.IsChecked).Select(r => r.Id).ToList();
        if (roleIds.Count == 0)
        {
            ErrorMessage = "Tick at least one role for the new user.";
            return;
        }

        var username = NewUsername.Trim();
        Guid newId = default;
        var ok = await RunAsync(async () =>
        {
            newId = await _userService.CreateUserAsync(new CreateUserRequest(NewUsername, NewDisplayName, roleIds[0], NewPassword, NewConfirmPassword)
            {
                RoleIds = roleIds,
                BranchId = NewBranch?.Id,
                CounterId = NewCounter is { } counter && counter.Id != Guid.Empty ? counter.Id : null,
                EmployeeId = NewEmployee?.Id,
            });
            await AfterChangeAsync();
        }, $"User '{username}' created. Give them the temporary password; they choose their own at first sign-in.");

        if (ok)
        {
            NewUsername = string.Empty;
            NewDisplayName = string.Empty;
            NewPassword = string.Empty;
            NewConfirmPassword = string.Empty;
            NewEmployee = null;
            ClearErrors();
            SelectedUser = Users.FirstOrDefault(u => u.Id == newId);
        }
    }

    [RelayCommand]
    private void ClearNewUserEmployee() => NewEmployee = null;

    [RelayCommand]
    private void ClearNewUser()
    {
        NewUsername = string.Empty;
        NewDisplayName = string.Empty;
        NewPassword = string.Empty;
        NewConfirmPassword = string.Empty;
        NewEmployee = null;
        ClearErrors();
    }

    [RelayCommand]
    private async Task SaveDetailsAsync()
    {
        if (SelectedUser is not { } user)
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _userService.UpdateUserAsync(user.Id, EditUsername, EditDisplayName);
            await AfterChangeAsync();
        }, "Name and username saved.");
    }

    [RelayCommand]
    private async Task SaveRolesAsync()
    {
        if (SelectedUser is not { } user)
        {
            return;
        }

        var roleIds = SelectedUserRoles.Where(r => r.IsChecked).Select(r => r.Id).ToList();
        if (roleIds.Count == 0)
        {
            ErrorMessage = "Tick at least one role. To stop someone signing in, disable the account instead.";
            return;
        }

        var names = string.Join(", ", SelectedUserRoles.Where(r => r.IsChecked).Select(r => r.Name));
        if (!_dialogs.Confirm("Change roles?",
                $"'{user.DisplayName}' will have these roles: {names}.\n\nIf they are signed in anywhere, they are signed out so the change applies at once.",
                confirmText: "Save roles"))
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _userService.SetRolesAsync(user.Id, roleIds);
            await AfterChangeAsync();
        }, $"Roles of '{user.Username}' saved.");
    }

    [RelayCommand]
    private async Task SaveBranchesAsync()
    {
        if (SelectedUser is not { } user)
        {
            return;
        }

        var chosen = SelectedUserBranches.Where(b => b.IsChecked).ToList();
        if (chosen.Count == 0)
        {
            ErrorMessage = "Tick at least one branch.";
            return;
        }

        var defaultBranch = DefaultBranch is { IsChecked: true } d ? d : chosen[0];
        await RunAsync(async () =>
        {
            await _userService.SetBranchesAsync(user.Id, chosen.Select(b => b.ToAssignment()).ToList(), defaultBranch.Id);
            await AfterChangeAsync();
        }, $"Branch and counter of '{user.Username}' saved.");
    }

    [RelayCommand]
    private async Task ToggleActiveAsync()
    {
        if (SelectedUser is not { } user)
        {
            return;
        }

        var activate = !user.IsActive;
        if (!activate && !_dialogs.Confirm(
                "Disable account?",
                $"'{user.DisplayName}' ({user.Username}) will no longer be able to sign in and is signed out everywhere. Their sales and other history stay in the records, and you can enable the account again later.",
                confirmText: "Disable", destructive: true))
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _userService.SetActiveAsync(user.Id, activate);
            await AfterChangeAsync();
        }, activate ? $"'{user.Username}' can sign in again." : $"'{user.Username}' has been disabled.");
    }

    [RelayCommand]
    private async Task ResetUserPasswordAsync()
    {
        if (SelectedUser is not { } user)
        {
            return;
        }

        if (PasswordPolicy.Check(ResetPassword, user.Username) is { } policyError)
        {
            ErrorMessage = policyError;
            return;
        }

        if (ResetPassword != ResetConfirmPassword)
        {
            ErrorMessage = "The two temporary passwords are not the same.";
            return;
        }

        if (!_dialogs.Confirm("Reset password?",
                $"Set a new temporary password for '{user.DisplayName}'? Their current password stops working, they are signed out, and they must choose a new password at their next sign-in.",
                confirmText: "Reset password"))
        {
            return;
        }

        var ok = await RunAsync(async () =>
        {
            await _userService.ResetPasswordAsync(user.Id, ResetPassword, ResetConfirmPassword);
            await AfterChangeAsync();
        }, $"Temporary password set for '{user.Username}'. They must change it at their next sign-in.");

        if (ok)
        {
            ResetPassword = string.Empty;
            ResetConfirmPassword = string.Empty;
        }
    }

    [RelayCommand]
    private async Task RequirePasswordChangeAsync()
    {
        if (SelectedUser is not { } user)
        {
            return;
        }

        if (!_dialogs.Confirm("Ask for a new password?",
                $"'{user.DisplayName}' is signed out and must choose a new password the next time they sign in (their current password works once more for that).",
                confirmText: "Ask for a new password"))
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _userService.RequirePasswordChangeAsync(user.Id);
            await AfterChangeAsync();
        }, $"'{user.Username}' must choose a new password at their next sign-in.");
    }

    [RelayCommand]
    private async Task RemovePinAsync()
    {
        if (SelectedUser is not { } user)
        {
            return;
        }

        if (!_dialogs.Confirm("Remove quick PIN?", $"'{user.DisplayName}' will sign in with their password until they set a new PIN.", confirmText: "Remove PIN"))
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _userService.RemovePinAsync(user.Id);
            await AfterChangeAsync();
        }, $"Quick PIN of '{user.Username}' removed.");
    }

    [RelayCommand]
    private async Task UnlockAsync()
    {
        if (SelectedUser is not { } user)
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _userService.UnlockAsync(user.Id);
            await AfterChangeAsync();
        }, $"'{user.Username}' can sign in again.");
    }

    [RelayCommand]
    private async Task LinkEmployeeAsync()
    {
        if (SelectedUser is not { } user || EmployeeToLink is not { } employee)
        {
            ErrorMessage = "Choose the employee record to link.";
            return;
        }

        await RunAsync(async () =>
        {
            await _userService.LinkEmployeeAsync(user.Id, employee.Id);
            await AfterChangeAsync();
        }, $"'{user.Username}' is linked to employee {employee.FullName}.");
    }

    [RelayCommand]
    private async Task UnlinkEmployeeAsync()
    {
        if (SelectedUser is not { } user)
        {
            return;
        }

        if (!_dialogs.Confirm("Unlink employee record?",
                $"The employee record stays; it is only no longer connected to the account '{user.Username}'.", confirmText: "Unlink"))
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _userService.LinkEmployeeAsync(user.Id, null);
            await AfterChangeAsync();
        }, "Employee record unlinked.");
    }

    [RelayCommand]
    private async Task CreateEmployeeAsync()
    {
        if (SelectedUser is not { } user)
        {
            return;
        }

        if (!DateOnly.TryParseExact(EmployeeJoinedOn.Trim(), ["dd/MM/yyyy", "d/M/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var joined))
        {
            ErrorMessage = "Enter the joining date as day/month/year, for example 01/12/2026.";
            return;
        }

        await RunAsync(async () =>
        {
            await _userService.CreateEmployeeForUserAsync(user.Id, new NewEmployeeRecord(EmployeeCode, EmployeeDesignation, EmployeePhone, joined));
            await AfterChangeAsync();
        }, $"Employee record created for '{user.DisplayName}'. Salary, commission and other details are added on the Employees page.");
    }

    [RelayCommand]
    private async Task EndSessionAsync(SessionRow? session)
    {
        if (SelectedUser is not { } user || session is null)
        {
            return;
        }

        if (!_dialogs.Confirm("End session?",
                $"Sign '{user.DisplayName}' out on {session.Computer}? Anything they have not saved there is lost.", confirmText: "End session", destructive: true))
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _userService.TerminateSessionAsync(session.Id);
            await LoadSessionsAsync(user.Id);
        }, $"'{user.Username}' has been signed out on {session.Computer}.");
    }

    [RelayCommand]
    private async Task EndAllSessionsAsync()
    {
        if (SelectedUser is not { } user || Sessions.Count == 0)
        {
            return;
        }

        if (!_dialogs.Confirm("Sign out everywhere?",
                $"Sign '{user.DisplayName}' out on every computer ({Sessions.Count})? Anything they have not saved is lost.", confirmText: "Sign out everywhere", destructive: true))
        {
            return;
        }

        var ended = 0;
        await RunAsync(async () =>
        {
            ended = await _userService.TerminateAllSessionsAsync(user.Id);
            await LoadSessionsAsync(user.Id);
        });

        if (ErrorMessage is null)
        {
            StatusMessage = ended == 1 ? $"'{user.Username}' has been signed out." : $"'{user.Username}' has been signed out on {ended} computers.";
        }
    }
}
