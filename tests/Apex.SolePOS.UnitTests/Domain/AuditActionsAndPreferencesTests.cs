using System.Reflection;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Identity;

namespace Apex.SolePOS.UnitTests.Domain;

public sealed class AuditActionsAndPreferencesTests
{
    [Fact]
    public void Every_audit_action_has_a_plain_language_name()
    {
        var codes = typeof(AuditActions).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

        Assert.NotEmpty(codes);
        Assert.All(codes, code => Assert.True(AuditActions.Descriptions.ContainsKey(code), code));
        Assert.Equal("Signed in", AuditActions.Describe(AuditActions.LoginSucceeded));
        Assert.Equal("something.unknown", AuditActions.Describe("something.unknown"));
    }

    [Fact]
    public void New_users_start_with_the_light_theme_and_simple_menu()
    {
        var user = new User("ali", "Ali Khan", "hash", Guid.CreateVersion7(), DateTime.UtcNow, mustChangePassword: true);
        Assert.Equal(UiTheme.Light, user.Theme);
        Assert.Equal(NavigationMode.Simple, user.NavigationMode);

        user.SetPreferences(UiTheme.Dark, NavigationMode.Advanced);
        Assert.Equal(UiTheme.Dark, user.Theme);
        Assert.Equal(NavigationMode.Advanced, user.NavigationMode);
    }

    [Fact]
    public void Unknown_preference_values_are_rejected()
    {
        var user = new User("ali", "Ali Khan", "hash", Guid.CreateVersion7(), DateTime.UtcNow, mustChangePassword: true);
        Assert.Throws<DomainException>(() => user.SetPreferences((UiTheme)7, NavigationMode.Simple));
        Assert.Throws<DomainException>(() => user.SetPreferences(UiTheme.Light, (NavigationMode)7));
    }
}
