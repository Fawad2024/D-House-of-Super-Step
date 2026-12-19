using System.Security.Cryptography;
using System.Text;
using Apex.SolePOS.Application.Abstractions;

namespace Apex.SolePOS.Infrastructure.Security;

/// <summary>
/// Encrypts with the Windows data protection of this computer (DPAPI): a copy of the database or a backup opened on
/// another computer does not reveal the secret. It must then be typed again there.
/// </summary>
public sealed class WindowsSecretProtector : ISecretProtector
{
    private static readonly byte[] Purpose = "Apex.SolePOS.MailAccount"u8.ToArray();

    public string Protect(string secret)
    {
        ArgumentException.ThrowIfNullOrEmpty(secret);
        return OperatingSystem.IsWindows()
            ? Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), Purpose, DataProtectionScope.LocalMachine))
            : throw new PlatformNotSupportedException("The mail password can only be saved on Windows.");
    }

    public string? Unprotect(string protectedSecret)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedSecret), Purpose, DataProtectionScope.LocalMachine));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }
}
