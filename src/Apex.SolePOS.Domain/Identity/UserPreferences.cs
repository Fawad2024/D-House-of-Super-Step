namespace Apex.SolePOS.Domain.Identity;

/// <summary>Colour theme of the desktop application. Stored by name, so values must never be renamed.</summary>
public enum UiTheme
{
    Light = 0,
    Dark = 1,
}

/// <summary>
/// Which main menu a user sees. <see cref="Simple"/> lists the daily shop tasks only; <see cref="Advanced"/> lists
/// every module. Stored by name, so values must never be renamed.
/// </summary>
public enum NavigationMode
{
    Simple = 0,
    Advanced = 1,
}
