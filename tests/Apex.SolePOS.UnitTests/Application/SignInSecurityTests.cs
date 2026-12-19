using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Identity;

namespace Apex.SolePOS.UnitTests.Application;

public sealed class SignInSecurityTests
{
    [Theory]
    [InlineData("482915")]
    [InlineData("102938")]
    [InlineData("000123")]
    public void Six_digit_pins_that_are_not_trivial_are_accepted(string pin) => Assert.Null(PinPolicy.Check(pin));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("12a456")]
    [InlineData("12 456")]
    [InlineData("１２３４５６")] // full-width digits are not ASCII digits
    public void Pins_must_be_exactly_six_ascii_digits(string? pin) => Assert.NotNull(PinPolicy.Check(pin));

    [Theory]
    [InlineData("111111")]
    [InlineData("000000")]
    [InlineData("123456")]
    [InlineData("456789")]
    [InlineData("987654")]
    public void Easy_pins_are_refused(string pin) => Assert.Contains("easy", PinPolicy.Check(pin)!, StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void Pins_are_never_allowed_for_roles_that_manage_users_or_settings()
    {
        Assert.False(PinPolicy.IsAllowedFor(SystemRoles.DefaultPermissions[SystemRoles.Administrator].ToHashSet()));
        Assert.False(PinPolicy.IsAllowedFor(new HashSet<string> { Permissions.SettingsManage }));
        Assert.False(PinPolicy.IsAllowedFor(new HashSet<string> { Permissions.UsersManage }));
        Assert.False(PinPolicy.IsAllowedFor(new HashSet<string> { Permissions.RolesManage }));
        Assert.False(PinPolicy.IsAllowedFor(new HashSet<string> { Permissions.PermissionsManage }));
        Assert.False(PinPolicy.IsAllowedFor(new HashSet<string> { Permissions.BackupRestore }));
        Assert.True(PinPolicy.IsAllowedFor(SystemRoles.DefaultPermissions[SystemRoles.Cashier].ToHashSet()));
        Assert.True(PinPolicy.IsAllowedFor(SystemRoles.DefaultPermissions[SystemRoles.Manager].ToHashSet()));
    }

    [Fact]
    public void Recovery_keys_are_25_unambiguous_characters_in_groups_of_five()
    {
        var key = RecoveryKey.Generate();
        Assert.Matches("^[0-9A-HJKMNP-TV-Z]{5}(-[0-9A-HJKMNP-TV-Z]{5}){4}$", key);
        Assert.Equal(key.Replace("-", string.Empty, StringComparison.Ordinal), RecoveryKey.Normalize(key));
    }

    [Fact]
    public void Recovery_keys_are_random()
    {
        var keys = Enumerable.Range(0, 200).Select(_ => RecoveryKey.Generate()).ToHashSet();
        Assert.Equal(200, keys.Count);
    }

    [Fact]
    public void Recovery_key_input_is_forgiving_about_case_spaces_dashes_and_lookalike_letters()
    {
        const string key = "ABCDE-12345-FGHJK-67890-MNPQR";
        const string normalized = "ABCDE12345FGHJK67890MNPQR";
        Assert.Equal(normalized, RecoveryKey.Normalize("abcde 12345 fghjk 67890 mnpqr"));
        Assert.Equal(normalized, RecoveryKey.Normalize(" " + key + " "));
        Assert.Equal("0000011111FGHJK67890MNPQR", RecoveryKey.Normalize("OOOOO-IIIII-FGHJK-67890-MNPQR"));
        Assert.Equal("1111100000FGHJK67890MNPQR", RecoveryKey.Normalize("lllll-ooooo-fghjk-67890-mnpqr"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ABCDE-12345")]
    [InlineData("ABCDE-12345-FGHJK-67890-MNPQRS")]
    [InlineData("ABCDE-12345-FGHJK-67890-MNPQU")] // U is not in the alphabet
    [InlineData("ABCDE-12345-FGHJK-67890-MNPQ!")]
    public void Invalid_recovery_key_input_normalizes_to_null(string? input) => Assert.Null(RecoveryKey.Normalize(input));
}
