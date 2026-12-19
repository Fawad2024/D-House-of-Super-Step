using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Infrastructure.Security;

namespace Apex.SolePOS.UnitTests.Infrastructure;

public sealed class Pbkdf2PasswordHasherTests
{
    private readonly Pbkdf2PasswordHasher _hasher = new(iterations: 10_000);

    [Fact]
    public void Hash_then_verify_with_the_same_password_succeeds()
    {
        var hash = _hasher.Hash("Secret123");
        Assert.Equal(PasswordVerificationResult.Success, _hasher.Verify(hash, "Secret123"));
    }

    [Fact]
    public void Verify_with_a_wrong_password_fails()
    {
        var hash = _hasher.Hash("Secret123");
        Assert.Equal(PasswordVerificationResult.Failed, _hasher.Verify(hash, "secret123"));
    }

    [Fact]
    public void Hashing_the_same_password_twice_uses_different_salts()
    {
        Assert.NotEqual(_hasher.Hash("Secret123"), _hasher.Hash("Secret123"));
    }

    [Fact]
    public void Hash_does_not_contain_the_password()
    {
        var hash = _hasher.Hash("Secret123");
        Assert.DoesNotContain("Secret123", hash, StringComparison.Ordinal);
        Assert.StartsWith("PBKDF2-SHA256$10000$", hash, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-hash")]
    [InlineData("PBKDF2-SHA256$abc$AAAA$AAAA")]
    [InlineData("PBKDF2-SHA256$10000$***$AAAA")]
    [InlineData("MD5$10000$AAAA$AAAA")]
    public void Malformed_hashes_fail_verification(string stored)
    {
        Assert.Equal(PasswordVerificationResult.Failed, _hasher.Verify(stored, "anything1"));
    }

    [Fact]
    public void Tampered_hash_fails_verification()
    {
        var parts = _hasher.Hash("Secret123").Split('$');
        var bytes = Convert.FromBase64String(parts[3]);
        bytes[0] ^= 0xFF;
        parts[3] = Convert.ToBase64String(bytes);
        Assert.Equal(PasswordVerificationResult.Failed, _hasher.Verify(string.Join('$', parts), "Secret123"));
    }

    [Fact]
    public void Hash_with_fewer_iterations_than_current_setting_requests_rehash()
    {
        var weak = new Pbkdf2PasswordHasher(iterations: 5_000).Hash("Secret123");
        Assert.Equal(PasswordVerificationResult.SuccessRehashNeeded, _hasher.Verify(weak, "Secret123"));
    }

    [Fact]
    public void Default_work_factor_follows_owasp_recommendation()
    {
        Assert.Equal(600_000, Pbkdf2PasswordHasher.DefaultIterations);
    }
}
