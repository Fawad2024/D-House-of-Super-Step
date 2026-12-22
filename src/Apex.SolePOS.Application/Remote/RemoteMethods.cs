using System.Reflection;

namespace Apex.SolePOS.Application.Remote;

/// <summary>How a contract method is named on the wire, and which methods need no signed-in user.</summary>
public static class RemoteMethods
{
    /// <summary>
    /// Called before anyone signs in (first-run setup, the sign-in screen). Everything else needs a valid session token;
    /// the services still check each permission.
    /// </summary>
    private static readonly HashSet<string> Anonymous = new(StringComparer.Ordinal)
    {
        "ISetupService.IsSetupRequiredAsync",
        "ISetupService.CompleteSetupAsync",
        "IBusinessProfileService.GetPublicAsync",
        "IBusinessProfileService.GetLogoAsync",
        "IAuthenticationService.LoginAsync",
        "IAuthenticationService.LoginWithPinAsync",
        "IAuthenticationService.IsPinSignInEnabledAsync",
        "IAuthenticationService.RecoverAccountAsync",
        "IAuthenticationService.UnlockAccountWithApprovalAsync",
    };

    /// <summary>Never callable from a desktop: only the API itself uses these.</summary>
    private static readonly HashSet<string> ServerOnly = new(StringComparer.Ordinal)
    {
        "IAuthenticationService.LoginForApiAsync",
        "IAuthenticationService.ResolveApiSessionAsync",
        "IRestoreService.InspectAsync",
        "IRestoreService.RestoreAsync",
        "IRestoreService.ReviewInterruptedRestoreAsync",
        "IBackupService.RunScheduledBackupIfDueAsync",
        "IBackupService.RunClosingBackupAsync",
        "ISystemSettingsService.SetBackupWindowsTaskAsync",
    };

    /// <summary>The method's wire name: its name and its number of parameters ("SearchAsync.2").</summary>
    public static string WireName(MethodInfo method)
    {
        ArgumentNullException.ThrowIfNull(method);
        return $"{method.Name}.{method.GetParameters().Length}";
    }

    public static MethodInfo? Find(Type contract, string wireName)
    {
        ArgumentNullException.ThrowIfNull(contract);
        return contract.GetMethods().FirstOrDefault(m => WireName(m) == wireName);
    }

    public static bool AllowsAnonymous(MethodInfo method) => Anonymous.Contains(Qualified(method));

    public static bool IsServerOnly(MethodInfo method) => ServerOnly.Contains(Qualified(method));

    /// <summary>A stream parameter of a method named Read… carries a file to the server; in all others the server writes the file.</summary>
    public static bool IsInputStream(MethodInfo method) => method.Name.StartsWith("Read", StringComparison.Ordinal);

    /// <summary>The value type of the result (null for none).</summary>
    public static Type? ResultType(MethodInfo method)
    {
        ArgumentNullException.ThrowIfNull(method);
        var type = method.ReturnType;
        if (type == typeof(void) || type == typeof(Task))
        {
            return null;
        }

        return type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>) ? type.GetGenericArguments()[0] : type;
    }

    private static string Qualified(MethodInfo method) => $"{method.DeclaringType!.Name}.{method.Name}";
}
