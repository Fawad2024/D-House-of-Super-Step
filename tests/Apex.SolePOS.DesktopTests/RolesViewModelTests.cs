using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Roles and permissions.</summary>
public sealed class RolesViewModelTests
{
    [Fact]
    public Task A_role_is_copied_changed_and_deleted() => Shop.Run(async shop =>
    {
        var page = shop.Get<UsersViewModel>().RolesEditor;
        await page.LoadAsync();
        await Press(page, page.StartNewRoleCommand);
        Assert.True(page.IsCreatingRole);
        await Press(page, page.CancelNewRoleCommand);
        Assert.False(page.IsCreatingRole);
        await Press(page, page.StartNewRoleCommand);
        await Refused(page, page.CreateRoleCommand);
        page.NewRoleName = "Mock Helper";
        page.NewRoleCopyFrom = page.CopySources[0];
        await Press(page, page.ClearNewRoleCopyCommand);
        Assert.Null(page.NewRoleCopyFrom);
        page.NewRoleCopyFrom = page.CopySources.First(r => r.Name == "Cashier");
        await Press(page, page.CreateRoleCommand);
        Assert.Equal("Mock Helper", page.SelectedRole!.Name);

        page.PermissionSearch = "expense";
        Assert.True(page.MatchCount > 0);
        await Press(page, page.ClearPermissionSearchCommand);
        var expense = page.Groups.SelectMany(g => g.Items).First(i => i.Code == Permissions.AccountsCreateExpense);
        expense.IsChecked = true;
        Assert.True(page.HasPermissionChanges);
        await Press(page, page.DiscardPermissionChangesCommand);
        Assert.False(page.HasPermissionChanges);
        page.Groups.SelectMany(g => g.Items).First(i => i.Code == Permissions.AccountsCreateExpense).IsChecked = true;
        await Press(page, page.SavePermissionsCommand);
        Assert.Contains(Permissions.AccountsCreateExpense, page.SelectedRole!.Role.Permissions);
        page.EditDescription = "Only for the test";
        await Press(page, page.SaveRoleDetailsCommand);
        await Press(page, page.DeleteRoleCommand);
        Assert.DoesNotContain(page.Roles, r => r.Name == "Mock Helper");

        page.SelectedRole = page.Roles.First(r => r.Name == "Cashier");
        Assert.False(page.CanDelete); // a ready-made role stays
    });
}
