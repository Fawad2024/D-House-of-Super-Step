using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Domain.Identity;

namespace Apex.SolePOS.Application.Security;

/// <summary>Who is performing the current operation.</summary>
public interface IUserContext
{
    AuthenticatedUser? CurrentUser { get; }
}

public sealed record AuthenticatedUser(
    Guid UserId,
    string Username,
    string DisplayName,
    string RoleName,
    IReadOnlySet<string> Permissions,
    bool MustChangePassword)
{
    /// <summary>The <c>UserSessions</c> row of this sign-in (ended at sign-out).</summary>
    public Guid? SessionId { get; init; }

    /// <summary>When this user signed in before the current session (shown so staff can spot unexpected use of their account).</summary>
    public DateTime? PreviousLoginUtc { get; init; }

    /// <summary>Preferred colour theme.</summary>
    public UiTheme Theme { get; init; } = UiTheme.Light;

    /// <summary>The user's preferred menu as stored (see <see cref="EffectiveNavigationMode"/> for the one to show).</summary>
    public NavigationMode NavigationMode { get; init; } = NavigationMode.Simple;

    /// <summary>Whether the role allows the advanced menu.</summary>
    public bool CanUseAdvancedNavigation => HasPermission(Domain.Identity.Permissions.NavigationAdvanced);

    /// <summary>The menu to show: the advanced menu only when it is preferred and the role allows it.</summary>
    public NavigationMode EffectiveNavigationMode =>
        NavigationMode == NavigationMode.Advanced && CanUseAdvancedNavigation ? NavigationMode.Advanced : NavigationMode.Simple;

    public bool HasPermission(string permission) => Permissions.Contains(permission);

    /// <summary>Whether this user has a sign-in PIN.</summary>
    public bool HasPin { get; init; }

    /// <summary>Whether this administrator has an owner recovery key.</summary>
    public bool HasRecoveryKey { get; init; }

    /// <summary>Whether the user holds the Owner role (every permission, always).</summary>
    public bool IsOwner { get; init; }

    /// <summary>Whether the role may use a PIN at all (administrator-level roles may not).</summary>
    public bool CanUsePin => PinPolicy.IsAllowedFor(Permissions);
}

public static class UserContextExtensions
{
    public static bool IsAuthenticated(this IUserContext context) => context.CurrentUser is not null;

    public static bool HasPermission(this IUserContext context, string permission) =>
        context.CurrentUser?.HasPermission(permission) == true;

    /// <summary>
    /// Throws unless a user is signed in and holds <paramref name="permission"/>.
    /// Every application service calls this before doing protected work; the user interface hiding a
    /// button is a convenience only, never the protection.
    /// </summary>
    public static AuthenticatedUser Demand(this IUserContext context, string permission)
    {
        var user = context.CurrentUser ?? throw new PermissionDeniedException("You must sign in first.") { Permission = permission };
        if (user.MustChangePassword)
        {
            throw new PermissionDeniedException("You must change your password before continuing.") { Permission = permission };
        }

        return user.HasPermission(permission)
            ? user
            : throw new PermissionDeniedException(
                $"Your role does not allow this ({Domain.Identity.Permissions.All.GetValueOrDefault(permission, permission)}). Ask an administrator if you need it.")
            {
                Permission = permission,
            };
    }

    /// <summary>Throws unless a user is signed in (no specific permission required).</summary>
    public static AuthenticatedUser DemandAuthenticated(this IUserContext context) =>
        context.CurrentUser ?? throw new PermissionDeniedException("You must sign in first.");
}
