using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Services;

/// <summary>The operations of <see cref="UserPreferencesService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IUserPreferencesService
{
    Task<AuthenticatedUser> SaveAsync(UiTheme theme, NavigationMode navigationMode, CancellationToken cancellationToken = default);
}

/// <summary>Personal display preferences of the signed-in user (colour theme and menu mode).</summary>
public sealed class UserPreferencesService(IAppDbContextFactory dbFactory, IUserContext userContext) : IUserPreferencesService
{
    /// <summary>
    /// Saves the current user's preferences and returns the refreshed session identity. The advanced menu can only
    /// be chosen when the user's role allows it.
    /// </summary>
    public async Task<AuthenticatedUser> SaveAsync(UiTheme theme, NavigationMode navigationMode, CancellationToken cancellationToken = default)
    {
        var current = userContext.DemandAuthenticated();
        if (navigationMode == NavigationMode.Advanced && !current.CanUseAdvancedNavigation)
        {
            throw new PermissionDeniedException("Your role uses the simple menu. Ask an administrator if you need the advanced menu.")
            {
                Permission = Permissions.NavigationAdvanced,
            };
        }

        await using var db = dbFactory.CreateDbContext();
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == current.UserId, cancellationToken)
            ?? throw new NotFoundException("Your user account no longer exists.");
        Guard.Domain(() => user.SetPreferences(theme, navigationMode));
        await db.SaveChangesAsync(cancellationToken);
        return current with { Theme = theme, NavigationMode = navigationMode };
    }
}
