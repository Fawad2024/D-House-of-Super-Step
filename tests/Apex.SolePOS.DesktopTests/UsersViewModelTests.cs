using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Users and their access.</summary>
public sealed class UsersViewModelTests
{
    private static async Task Select(UsersViewModel page, string username)
    {
        page.SelectedUser = page.Users.First(u => u.Username == username);
        await Ui.Settle();
    }

    [Fact]
    public Task A_user_is_added_changed_and_disabled() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<UsersViewModel>();
        await Press(page, page.StartNewUserCommand);
        page.NewUsername = "mock.new";
        await Press(page, page.ClearNewUserCommand);
        Assert.Empty(page.NewUsername);
        (page.NewUsername, page.NewDisplayName, page.NewPassword, page.NewConfirmPassword) = ("mock.new", "Mock New", Shop.Password, Shop.Password);
        foreach (var role in page.NewUserRoles)
        {
            role.IsChecked = false;
        }

        Assert.Contains("at least one role", await Refused(page, page.CreateUserCommand));
        page.NewUserRoles.First(r => r.Name == "Cashier").IsChecked = true;
        page.NewEmployee = page.LinkableEmployees.FirstOrDefault();
        await Press(page, page.ClearNewUserEmployeeCommand);
        Assert.Null(page.NewEmployee);
        await Press(page, page.CreateUserCommand);
        Assert.Equal("mock.new", page.SelectedUser!.Username);

        page.EditDisplayName = "Mock Newer";
        await Press(page, page.SaveDetailsCommand);
        await Select(page, "mock.new");
        Assert.Equal("Mock Newer", page.SelectedUser!.DisplayName);
        foreach (var role in page.SelectedUserRoles)
        {
            role.IsChecked = false;
        }

        await Refused(page, page.SaveRolesCommand);
        page.SelectedUserRoles.First(r => r.Name == "Manager").IsChecked = true;
        await Press(page, page.SaveRolesCommand);
        await Select(page, "mock.new");
        Assert.Contains("Manager", page.SelectedUser!.RolesText);
        page.SelectedUserBranches[0].IsChecked = false;
        await Refused(page, page.SaveBranchesCommand);
        page.SelectedUserBranches[0].IsChecked = true;
        await Press(page, page.SaveBranchesCommand);

        await Press(page, page.ToggleActiveCommand);
        await Select(page, "mock.new");
        Assert.False(page.SelectedUser!.IsActive);
        await Press(page, page.ToggleActiveCommand);
        page.SearchText = "cashier1";
        Assert.Equal(1, page.VisibleCount);
        await Press(page, page.ClearSearchCommand);
        Assert.True(page.VisibleCount > 3);
    });

    [Fact]
    public Task Passwords_pins_and_locks_are_managed() => Shop.Run(async shop =>
    {
        await shop.Get<ISystemSettingsService>().SetPinSignInEnabledAsync(true);
        await shop.SignInAsync(Cashier);
        await shop.Get<IAuthenticationService>().SetPinAsync(Shop.Password, "482615", "482615");
        for (var i = 0; i < 5; i++)
        {
            await shop.Get<IAuthenticationService>().LoginAsync(Manager, "wrong password");
        }

        await shop.SignInAsync(Owner);
        var page = await shop.OpenAsync<UsersViewModel>();
        await Select(page, Cashier);
        Assert.True(page.SelectedHasPin);
        await Press(page, page.RemovePinCommand);
        await Select(page, Cashier);
        Assert.False(page.SelectedHasPin);
        await Refused(page, page.ResetUserPasswordCommand);
        (page.ResetPassword, page.ResetConfirmPassword) = ("Another-Mock-1", "Another-Mock-2");
        Assert.Contains("not the same", await Refused(page, page.ResetUserPasswordCommand));
        page.ResetConfirmPassword = "Another-Mock-1";
        await Press(page, page.ResetUserPasswordCommand);
        Assert.False((await shop.Get<IAuthenticationService>().LoginAsync(Cashier, Shop.Password)).Succeeded);

        await Select(page, Manager);
        Assert.True(page.SelectedIsLockedOut);
        await Press(page, page.UnlockCommand);
        await Select(page, Manager);
        Assert.False(page.SelectedIsLockedOut);
        await Press(page, page.RequirePasswordChangeCommand);
        await Select(page, Manager);
        Assert.True(page.SelectedMustChangePassword);
    });

    [Fact]
    public Task An_employee_is_linked_and_sessions_are_ended() => Shop.Run(async shop =>
    {
        await shop.Get<IAuthenticationService>().LoginAsync(Cashier, Shop.Password);
        await shop.Get<IAuthenticationService>().LoginAsync(Manager, Shop.Password);
        var page = await shop.OpenAsync<UsersViewModel>();
        await Select(page, Cashier);
        await Refused(page, page.LinkEmployeeCommand);
        page.EmployeeToLink = page.LinkableEmployees[0];
        await Press(page, page.LinkEmployeeCommand);
        await Select(page, Cashier);
        Assert.True(page.HasLinkedEmployee);
        await Press(page, page.UnlinkEmployeeCommand);
        await Select(page, Cashier);
        Assert.False(page.HasLinkedEmployee);
        page.EmployeeJoinedOn = "soon";
        Assert.Contains("joining date", await Refused(page, page.CreateEmployeeCommand));
        (page.EmployeeCode, page.EmployeeDesignation, page.EmployeeJoinedOn) = ("E-02", "Cashier", "01/12/2026");
        await Press(page, page.CreateEmployeeCommand);
        await Select(page, Cashier);
        Assert.True(page.HasLinkedEmployee);
        await Press(page, page.EndSessionCommand, page.Sessions[0]);
        await Select(page, Manager);
        Assert.NotEmpty(page.Sessions);
        await Press(page, page.EndAllSessionsCommand);
        Assert.Empty(page.Sessions);
    });
}
