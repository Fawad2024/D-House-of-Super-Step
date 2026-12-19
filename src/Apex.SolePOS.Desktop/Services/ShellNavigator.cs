namespace Apex.SolePOS.Desktop.Services;

/// <summary>
/// Lets a page ask the main window to open another module (for example the dashboard's "Back up now").
/// The main window still checks that the signed-in user may open it.
/// </summary>
public sealed class ShellNavigator
{
    public event EventHandler<string>? NavigationRequested;

    private (string Module, string Action)? _action;

    /// <param name="action">What the page should do once it is open (e.g. show an empty form); the page takes it once.</param>
    public void NavigateTo(string moduleKey, string? action = null)
    {
        _action = action is null ? null : (moduleKey, action);
        NavigationRequested?.Invoke(this, moduleKey);
    }

    /// <summary>The action asked for with the navigation to this module, or null. It is given only once.</summary>
    public string? TakeAction(string moduleKey)
    {
        var action = _action is { } asked && asked.Module == moduleKey ? asked.Action : null;
        _action = null;
        return action;
    }
}

/// <summary>Sent (via the MVVM Toolkit messenger) after a backup is created, so the status bar refreshes.</summary>
public sealed record BackupCreatedMessage(string Path);

/// <summary>Sent after the business details change, so the sidebar and status bar refresh.</summary>
public sealed record BusinessProfileChangedMessage;
