using System.Collections.ObjectModel;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>A role shown as a check box (a person can hold several roles).</summary>
public sealed partial class RoleChoice(RoleSummary role) : ObservableObject
{
    public Guid Id { get; } = role.Id;
    public string Name { get; } = role.Name;
    public string Description { get; } = role.Description;

    /// <summary>Why the signed-in user cannot give this role, or null when they can.</summary>
    public string? Restriction { get; } = role.AssignRestriction;

    public bool CanChange => Restriction is null;
    public string ToolTipText => Restriction is null ? Description : $"{Description}\n\n{Restriction}";

    [ObservableProperty] private bool _isChecked;
}

/// <summary>A branch the person may work in, with an optional fixed counter.</summary>
public sealed partial class BranchChoice : ObservableObject
{
    /// <summary>Shown first in the counter list: the person may use any counter of the branch.</summary>
    public static readonly CounterOption AnyCounter = new(Guid.Empty, string.Empty, "Any counter");

    public BranchChoice(BranchOption branch)
    {
        ArgumentNullException.ThrowIfNull(branch);
        Id = branch.Id;
        Name = branch.Name;
        Counters = [AnyCounter, .. branch.Counters];
        _selectedCounter = AnyCounter;
    }

    public Guid Id { get; }
    public string Name { get; }
    public IReadOnlyList<CounterOption> Counters { get; }

    [ObservableProperty] private bool _isChecked;
    [ObservableProperty] private CounterOption _selectedCounter;

    public Guid? CounterId => SelectedCounter.Id == Guid.Empty ? null : SelectedCounter.Id;

    public void SelectCounter(Guid? counterId) =>
        SelectedCounter = Counters.FirstOrDefault(c => counterId is not null && c.Id == counterId) ?? AnyCounter;

    public BranchAssignment ToAssignment() => new(Id, CounterId);
}

/// <summary>One permission in the editor: ticked when the role has it.</summary>
public sealed partial class PermissionItem(PermissionDefinition definition, bool canGive) : ObservableObject
{
    public string Code { get; } = definition.Code;
    public string Name { get; } = definition.Name;
    public string Description { get; } = definition.Description;
    public string Category { get; } = definition.Category;

    /// <summary>False when the signed-in user does not hold this permission (nobody can give what they lack).</summary>
    public bool CanGive { get; } = canGive;

    [ObservableProperty] private bool _isChecked;
    [ObservableProperty] private bool _isEditable;
    [ObservableProperty] private bool _isVisible = true;

    public string ToolTipText => CanGive ? Description : $"{Description}\n\nYou do not have this permission yourself, so you cannot give it.";

    public bool Matches(string term) =>
        Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
        Description.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
        Category.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
        Code.Contains(term, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// A category of permissions (Dashboard, Sales, …) with a header check box that is ticked when all are, empty when
/// none are, and shows a dash when some are. Ticking the header ticks every permission the user may change.
/// </summary>
public sealed partial class PermissionGroup : ObservableObject
{
    private bool _updating;

    public PermissionGroup(string category, IEnumerable<PermissionItem> items)
    {
        Category = category;
        Items = [.. items];
        foreach (var item in Items)
        {
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(PermissionItem.IsChecked) or nameof(PermissionItem.IsVisible) or nameof(PermissionItem.IsEditable))
                {
                    Refresh();
                }
            };
        }

        Refresh();
    }

    public string Category { get; }
    public ObservableCollection<PermissionItem> Items { get; }

    [ObservableProperty] private bool? _allChecked;
    [ObservableProperty] private string _countText = string.Empty;
    [ObservableProperty] private bool _isVisible = true;
    [ObservableProperty] private bool _canChangeAll;

    partial void OnAllCheckedChanged(bool? value)
    {
        if (_updating)
        {
            return;
        }

        // A click on an empty header ticks the group; on a full or partly ticked header it clears the group.
        var check = value == true;
        foreach (var item in Items.Where(i => i.IsEditable && i.IsVisible))
        {
            item.IsChecked = check;
        }

        Refresh();
    }

    private void Refresh()
    {
        _updating = true;
        try
        {
            var granted = Items.Count(i => i.IsChecked);
            AllChecked = granted == 0 ? false : granted == Items.Count ? true : null;
            CountText = $"{granted} of {Items.Count}";
            IsVisible = Items.Any(i => i.IsVisible);
            CanChangeAll = Items.Any(i => i.IsEditable && i.IsVisible);
        }
        finally
        {
            _updating = false;
        }
    }
}
