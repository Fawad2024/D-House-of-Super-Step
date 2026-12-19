using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Identity;

namespace Apex.SolePOS.UnitTests.Application;

public sealed class AuthorizationTests
{
    private static AuthenticatedUser User(bool mustChange = false, params string[] permissions) =>
        new(Guid.CreateVersion7(), "user1", "User One", "Test", permissions.ToHashSet(), mustChange);

    [Fact]
    public void Demand_without_a_signed_in_user_is_denied()
    {
        var session = new CurrentSession();
        Assert.Throws<PermissionDeniedException>(() => session.Demand(Permissions.UsersView));
    }

    [Fact]
    public void Demand_without_the_permission_is_denied()
    {
        var session = new CurrentSession();
        session.SignIn(User(false, Permissions.DashboardView));
        var ex = Assert.Throws<PermissionDeniedException>(() => session.Demand(Permissions.UsersManage));
        Assert.Equal(Permissions.UsersManage, ex.Permission);
    }

    [Fact]
    public void Demand_with_the_permission_returns_the_user()
    {
        var session = new CurrentSession();
        var user = User(false, Permissions.UsersManage);
        session.SignIn(user);
        Assert.Same(user, session.Demand(Permissions.UsersManage));
    }

    [Fact]
    public void A_user_who_must_change_password_is_denied_until_changed()
    {
        var session = new CurrentSession();
        session.SignIn(User(true, Permissions.UsersManage));
        Assert.Throws<PermissionDeniedException>(() => session.Demand(Permissions.UsersManage));
    }

    [Fact]
    public void Sign_out_removes_access()
    {
        var session = new CurrentSession();
        session.SignIn(User(false, Permissions.UsersManage));
        session.SignOut();
        Assert.False(session.IsAuthenticated());
        Assert.Throws<PermissionDeniedException>(() => session.Demand(Permissions.UsersManage));
    }

    [Theory]
    [InlineData("short1", false)]
    [InlineData("onlyletters", false)]
    [InlineData("12345678", false)]
    [InlineData("admin123", true)]
    [InlineData("Quetta2026", true)]
    public void Password_policy(string password, bool acceptable)
    {
        Assert.Equal(acceptable, PasswordPolicy.Check(password, "someone") is null);
    }

    [Fact]
    public void Password_equal_to_username_is_rejected()
    {
        Assert.NotNull(PasswordPolicy.Check("cashier01", "Cashier01"));
    }
}
