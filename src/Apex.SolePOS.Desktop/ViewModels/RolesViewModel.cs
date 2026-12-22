using System.Collections.ObjectModel;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>A role in the list on the left of the editor.</summary>
public sealed record RoleRow(RoleSummary Role)
{
    public Guid Id => Role.Id;
    public string Name => Role.Name;
    public string KindText => Role.IsOwner ? "Built-in · full access" : Role.IsSystem ? "Built-in" : "Custom";
    public string MembersText => Role.MemberCount == 1 ? "1 person" : $"{Role.MemberCount} people";
    public string PermissionsText => $"{Role.Permissions.Count} of {Permissions.All.Count} permissions";
}

/// <summary>
/// The "Roles and permissions" tab: the roles, a permission editor with grouped check boxes and a search box, and
/// creating, renaming and deleting custom roles. The editor only offers what the application services allow:
/// permissions the signed-in user lacks cannot be ticked, and roles they may not edit are shown read-only with the
/// reason. The services check everything again.
/// </summary>
public sealed partial class RolesViewModel : ViewModelBase
{
    private readonly IUserManagementService _users;
    private readonly IRoleManagementService _roles;
    private readonly DialogService _dialogs;
    private readonly IReadOnlySet<string> _myPermissions;
    private HashSet<string> _savedPermissions = new(StringComparer.Ordinal);

    public RolesViewModel(IUserManagementService users, IRoleManagementService roles, CurrentSession session, DialogService dialogs)
    {
        _users = users;
        _roles = roles;
        _dialogs = dialogs;
        var me = session.CurrentUser;
        _myPermissions = me?.Permissions ?? new HashSet<string>();
        CanManageRoles = me?.HasPermission(Permissions.RolesManage) == true;
        CanEditPermissions = me?.HasPermission(Permissions.PermissionsManage) == true;

        foreach (var category in PermissionCategories.All)
        {
            var items = Permissions.Definitions.Where(d => d.Category == category)
                .Select(d => new PermissionItem(d, _myPermissions.Contains(d.Code)));
            var group = new PermissionGroup(category, items);
            foreach (var item in group.Items)
            {
                item.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(PermissionItem.IsChecked))
                    {
                        UpdateDirtyState();
                    }
                };
            }

            Groups.Add(group);
        }
    }

    public bool CanManageRoles { get; }
    public bool CanEditPermissions { get; }
    public ObservableCollection<RoleRow> Roles { get; } = [];
    public ObservableCollection<PermissionGroup> Groups { get; } = [];
    public ObservableCollection<RoleRow> CopySources { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(CanRename), nameof(CanEditDetails), nameof(CanDelete), nameof(ReadOnlyReason))]
    private RoleRow? _selectedRole;

    [ObservableProperty] private string _editName = string.Empty;
    [ObservableProperty] private string _editDescription = string.Empty;
    [ObservableProperty] private string? _permissionSearch;
    [ObservableProperty] private bool _showGrantedOnly;
    [ObservableProperty] private int _matchCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChangesText))]
    private int _addedCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChangesText))]
    private int _removedCount;

    [ObservableProperty] private bool _isEditable;
    [ObservableProperty] private string _newRoleName = string.Empty;
    [ObservableProperty] private string _newRoleDescription = string.Empty;
    [ObservableProperty] private RoleRow? _newRoleCopyFrom;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNewRoleButton))]
    private bool _isCreatingRole;

    public bool ShowNewRoleButton => CanManageRoles && !IsCreatingRole;

    public bool HasSelection => SelectedRole is not null;
    public bool HasPermissionChanges => AddedCount + RemovedCount > 0;
    public bool HasUnsavedChanges => HasPermissionChanges || !string.IsNullOrWhiteSpace(NewRoleName) || DetailsChanged;

    public string ChangesText => HasPermissionChanges
        ? $"Not saved: {Plural(AddedCount, "permission")} added, {RemovedCount} removed."
        : string.Empty;

    public bool CanRename => CanManageRoles && SelectedRole is { Role.IsSystem: false, Role.EditRestriction: null };
    public bool CanEditDetails => CanManageRoles && SelectedRole is { Role.IsOwner: false, Role.EditRestriction: null };
    public bool CanDelete => CanManageRoles && SelectedRole is { Role.IsSystem: false, Role.EditRestriction: null };

    /// <summary>Why the selected role's permissions cannot be changed here, or null when they can.</summary>
    public string? ReadOnlyReason => SelectedRole is not { } row ? null
        : row.Role.EditRestriction is { } restriction ? restriction
        : !CanEditPermissions ? "Your role does not include \"Manage permissions\", so you can look at roles but not change them."
        : null;

    private bool DetailsChanged => SelectedRole is { } row && CanEditDetails &&
        (!string.Equals(EditName.Trim(), row.Name, StringComparison.Ordinal) || !string.Equals(EditDescription.Trim(), row.Role.Description, StringComparison.Ordinal));

    public async Task LoadAsync(Guid? selectId = null)
    {
        selectId ??= SelectedRole?.Id;
        var roles = await _users.GetRolesAsync();
        Roles.Clear();
        CopySources.Clear();
        foreach (var role in roles)
        {
            var row = new RoleRow(role);
            Roles.Add(row);
            if (role.Permissions.All(_myPermissions.Contains))
            {
                CopySources.Add(row);
            }
        }

        SelectedRole = Roles.FirstOrDefault(r => r.Id == selectId) ?? Roles.FirstOrDefault();
    }

    partial void OnSelectedRoleChanged(RoleRow? value)
    {
        EditName = value?.Name ?? string.Empty;
        EditDescription = value?.Role.Description ?? string.Empty;
        _savedPermissions = value is null ? new(StringComparer.Ordinal) : value.Role.Permissions.ToHashSet(StringComparer.Ordinal);
        IsEditable = value is not null && ReadOnlyReason is null;
        foreach (var item in Groups.SelectMany(g => g.Items))
        {
            item.IsChecked = _savedPermissions.Contains(item.Code);
            item.IsEditable = IsEditable && item.CanGive;
        }

        ApplyFilter();
        UpdateDirtyState();
    }

    partial void OnPermissionSearchChanged(string? value) => ApplyFilter();

    partial void OnShowGrantedOnlyChanged(bool value) => ApplyFilter();

    [RelayCommand]
    private void ClearPermissionSearch() => PermissionSearch = null;

    private void ApplyFilter()
    {
        var term = PermissionSearch?.Trim();
        var count = 0;
        foreach (var item in Groups.SelectMany(g => g.Items))
        {
            item.IsVisible = (string.IsNullOrEmpty(term) || item.Matches(term)) && (!ShowGrantedOnly || item.IsChecked);
            count += item.IsVisible ? 1 : 0;
        }

        MatchCount = count;
    }

    private void UpdateDirtyState()
    {
        var current = CurrentPermissions();
        AddedCount = current.Count(c => !_savedPermissions.Contains(c));
        RemovedCount = _savedPermissions.Count(c => !current.Contains(c));
        OnPropertyChanged(nameof(HasPermissionChanges));
    }

    private HashSet<string> CurrentPermissions() =>
        Groups.SelectMany(g => g.Items).Where(i => i.IsChecked).Select(i => i.Code).ToHashSet(StringComparer.Ordinal);

    /// <summary>Asks before leaving a role whose permission changes are not saved.</summary>
    public bool ConfirmLeaveRole() =>
        !HasPermissionChanges || _dialogs.Confirm("Discard permission changes?",
            $"The changes to '{SelectedRole?.Name}' have not been saved. Discard them?",
            confirmText: "Discard changes", cancelText: "Keep editing", destructive: true);

    [RelayCommand]
    private void DiscardPermissionChanges() => OnSelectedRoleChanged(SelectedRole);

    [RelayCommand]
    private async Task SavePermissionsAsync()
    {
        if (SelectedRole is not { } row || !HasPermissionChanges)
        {
            return;
        }

        var current = CurrentPermissions();
        var added = Permissions.Definitions.Where(d => current.Contains(d.Code) && !_savedPermissions.Contains(d.Code)).Select(d => d.Name).ToList();
        var removed = Permissions.Definitions.Where(d => !current.Contains(d.Code) && _savedPermissions.Contains(d.Code)).Select(d => d.Name).ToList();
        var summary = string.Join("\n", new[]
        {
            added.Count > 0 ? $"Allow: {string.Join(", ", added)}" : null,
            removed.Count > 0 ? $"No longer allow: {string.Join(", ", removed)}" : null,
        }.Where(l => l is not null));
        var members = row.Role.MemberCount == 0
            ? "Nobody has this role yet."
            : $"{row.MembersText} with this role will be signed out and must sign in again for the change to apply.";
        if (!_dialogs.Confirm("Save permission changes?", $"Change what '{row.Name}' may do?\n\n{summary}\n\n{members}", confirmText: "Save changes"))
        {
            return;
        }

        RolePermissionsChange? change = null;
        await RunAsync(async () =>
        {
            change = await _roles.SetPermissionsAsync(row.Id, current);
            await LoadAsync(row.Id);
        });

        if (change is { } c)
        {
            StatusMessage = c.SessionsEnded > 0
                ? $"Permissions of '{row.Name}' saved. {Plural(c.SessionsEnded, "open session")} ended so the change applies at once."
                : $"Permissions of '{row.Name}' saved.";
        }
    }

    [RelayCommand]
    private async Task SaveRoleDetailsAsync()
    {
        if (SelectedRole is not { } row || !DetailsChanged)
        {
            return;
        }

        var name = CanRename ? EditName : row.Name;
        await RunAsync(async () =>
        {
            await _roles.UpdateRoleAsync(row.Id, name, EditDescription);
            await LoadAsync(row.Id);
        }, $"Role '{name.Trim()}' saved.");
    }

    [RelayCommand]
    private async Task CreateRoleAsync()
    {
        if (string.IsNullOrWhiteSpace(NewRoleName))
        {
            ErrorMessage = "Enter a name for the new role.";
            return;
        }

        var name = NewRoleName.Trim();
        Guid id = default;
        var ok = await RunAsync(async () =>
        {
            id = await _roles.CreateRoleAsync(name, NewRoleDescription, NewRoleCopyFrom?.Id);
            await LoadAsync(id);
        }, NewRoleCopyFrom is { } source
            ? $"Role '{name}' created with the permissions of '{source.Name}'. Adjust them below and save."
            : $"Role '{name}' created. Tick what it may do below and save.");

        if (ok)
        {
            CancelNewRole();
        }
    }

    [RelayCommand]
    private void ClearNewRoleCopy() => NewRoleCopyFrom = null;

    [RelayCommand]
    private void StartNewRole() => IsCreatingRole = CanManageRoles;

    [RelayCommand]
    private void CancelNewRole()
    {
        NewRoleName = string.Empty;
        NewRoleDescription = string.Empty;
        NewRoleCopyFrom = null;
        IsCreatingRole = false;
    }

    [RelayCommand]
    private async Task DeleteRoleAsync()
    {
        if (SelectedRole is not { } row || !CanDelete)
        {
            return;
        }

        if (row.Role.MemberCount > 0)
        {
            ErrorMessage = $"'{row.Name}' is still given to {row.MembersText}. Give them another role first, then delete it.";
            return;
        }

        if (!_dialogs.Confirm("Delete role?", $"Delete the custom role '{row.Name}'? The audit log keeps a record of it.",
                confirmText: "Delete role", destructive: true))
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _roles.DeleteRoleAsync(row.Id);
            SelectedRole = null;
            await LoadAsync();
        }, $"Role '{row.Name}' deleted.");
    }

    private static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";
}
