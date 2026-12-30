using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Application.Common;

/// <summary>
/// The computer an operation is done for. On a standalone PC it is this Windows computer. In network mode the API
/// runs each request as the desktop computer that sent it, so the till, counter, branch, audit and sign-in rules apply
/// to that computer and not to the server. A remote computer is <see cref="Trusted"/> only when it proved its terminal
/// key; an untrusted one is treated as an unregistered computer (the default branch, no counter).
/// </summary>
public static class Workstation
{
    public const int MaxNameLength = 64;

    /// <summary>
    /// Never a stored machine key (those are trimmed upper-case names), so an untrusted computer matches no terminal.
    /// Plain characters only: PostgreSQL refuses text with a zero character.
    /// </summary>
    private const string NoTerminal = " (untrusted)";

    private static readonly AsyncLocal<Remote?> Current = new();

    /// <summary>The computer name used for terminals, sessions, approvals and audit entries.</summary>
    public static string Name => Current.Value?.Name ?? Environment.MachineName;

    /// <summary>True while the API runs a request for a desktop computer in network mode.</summary>
    public static bool IsRemote => Current.Value is not null;

    /// <summary>This computer, or a remote computer whose terminal key was verified.</summary>
    public static bool Trusted => Current.Value?.Trusted ?? true;

    /// <summary>The key terminals are matched with: the normalized name, or a value no terminal has when the computer is not trusted.</summary>
    public static string TerminalMatch => Trusted ? Check.NormalizeKey(Name) : NoTerminal;

    /// <summary>Runs the rest of the current request as the remote computer <paramref name="name"/> (the API sets this per request).</summary>
    public static IDisposable Use(string name, bool trusted)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var previous = Current.Value;
        var clean = name.Trim();
        Current.Value = new Remote(clean.Length > MaxNameLength ? clean[..MaxNameLength] : clean, trusted);
        return new Restore(previous);
    }

    private sealed record Remote(string Name, bool Trusted);

    private sealed class Restore(Remote? previous) : IDisposable
    {
        public void Dispose() => Current.Value = previous;
    }
}
