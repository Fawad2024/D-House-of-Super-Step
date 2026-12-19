namespace Apex.SolePOS.Application.Security;

/// <summary>
/// The signed-in user of a desktop application instance. Registered as a singleton in the desktop app.
/// (The network API will provide a per-request implementation of <see cref="IUserContext"/>.)
/// </summary>
public sealed class CurrentSession : IUserContext
{
    private readonly Lock _gate = new();
    private AuthenticatedUser? _currentUser;

    public AuthenticatedUser? CurrentUser
    {
        get
        {
            lock (_gate)
            {
                return _currentUser;
            }
        }
    }

    public event EventHandler? Changed;

    public void SignIn(AuthenticatedUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        lock (_gate)
        {
            _currentUser = user;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void SignOut()
    {
        lock (_gate)
        {
            _currentUser = null;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
