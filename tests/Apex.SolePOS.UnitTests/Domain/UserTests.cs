using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Identity;

namespace Apex.SolePOS.UnitTests.Domain;

public sealed class UserTests
{
    private static readonly DateTime Now = new(2026, 12, 13, 10, 0, 0, DateTimeKind.Utc);

    private static User NewUser() => new("cashier1", "Cashier One", "hash", Guid.CreateVersion7(), Now, mustChangePassword: false);

    [Theory]
    [InlineData("ab")]
    [InlineData("has space")]
    [InlineData("bad/char")]
    [InlineData("")]
    public void Invalid_usernames_are_rejected(string username)
    {
        Assert.Throws<DomainException>(() => new User(username, "Name", "hash", Guid.CreateVersion7(), Now, false));
    }

    [Fact]
    public void Username_is_normalized_for_case_insensitive_lookup()
    {
        var user = new User("  Ali.Khan ", "Ali Khan", "hash", Guid.CreateVersion7(), Now, false);
        Assert.Equal("Ali.Khan", user.Username);
        Assert.Equal("ALI.KHAN", user.NormalizedUsername);
    }

    [Fact]
    public void Account_locks_after_the_maximum_failed_attempts()
    {
        var user = NewUser();
        for (var i = 0; i < User.MaxFailedLoginAttempts - 1; i++)
        {
            user.RegisterFailedLogin(Now);
            Assert.False(user.IsLockedOut(Now));
        }

        user.RegisterFailedLogin(Now);
        Assert.True(user.IsLockedOut(Now));
        Assert.True(user.IsLockedOut(Now + User.LockoutDuration - TimeSpan.FromSeconds(1)));
        Assert.False(user.IsLockedOut(Now + User.LockoutDuration));
    }

    [Fact]
    public void Successful_login_clears_failures_and_lockout()
    {
        var user = NewUser();
        user.RegisterFailedLogin(Now);
        user.RegisterSuccessfulLogin(Now);
        Assert.Equal(0, user.FailedLoginCount);
        Assert.Equal(Now, user.LastLoginUtc);
    }

    [Fact]
    public void Setting_a_password_clears_lockout_and_records_must_change_flag()
    {
        var user = NewUser();
        for (var i = 0; i < User.MaxFailedLoginAttempts; i++)
        {
            user.RegisterFailedLogin(Now);
        }

        user.SetPassword("new-hash", Now, mustChangePassword: true);
        Assert.False(user.IsLockedOut(Now));
        Assert.True(user.MustChangePassword);
        Assert.Equal("new-hash", user.PasswordHash);
    }
}
