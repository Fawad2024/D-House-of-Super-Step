namespace Apex.SolePOS.Application.Abstractions;

public interface IPasswordHasher
{
    string Hash(string password);

    PasswordVerificationResult Verify(string hashedPassword, string providedPassword);
}

public enum PasswordVerificationResult
{
    Failed,
    Success,
    /// <summary>The password is correct but the hash uses outdated parameters and should be replaced.</summary>
    SuccessRehashNeeded,
}
