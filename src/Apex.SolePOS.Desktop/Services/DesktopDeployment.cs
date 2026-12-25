using System.Text.Json;
using Apex.SolePOS.Application.Remote;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Infrastructure.Environment;
using Apex.SolePOS.Infrastructure.Network;
using Serilog;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>
/// How this computer runs: on its own (standalone, its own SQLite database) or as a counter of the shop's server
/// (network mode: every service goes through the server's API, nothing is stored in a local database).
/// </summary>
public sealed class DesktopDeployment(NetworkSettingsStore store, NetworkSettings settings, ApiConnection? connection, bool installedAsCounter = false)
{
    public NetworkSettingsStore Store { get; } = store;
    public NetworkSettings Settings { get; } = settings;

    /// <summary>The connection to the server; null on a standalone PC.</summary>
    public ApiConnection? Connection { get; } = connection;

    public bool IsNetwork => Connection is not null;

    /// <summary>
    /// The installer was told that this computer works with the shop server, and it is not connected yet: the first
    /// start then opens the server connection window instead of setting up a shop on this computer.
    /// </summary>
    public bool NeedsServerConnection => installedAsCounter && !IsNetwork;

    /// <summary>Where the data is, for the status bar and the help page.</summary>
    public string DataLocationText => Connection is { } c ? $"Shop server {c.Server.Authority}" : "This computer";
}

/// <param name="BillKey">The bill's posting key: sending it again can never post the sale twice.</param>
public sealed record TillDraft(Guid BillKey, ResumedBill Bill, int Pieces, decimal Total, DateTime SavedAtUtc, string SavedBy);

/// <summary>
/// Network mode: a bill that could not be saved because the server did not answer is kept in a file on this computer,
/// so it is not lost if the program is closed. It is only ever offered back to the till: it is never posted anywhere
/// else, and posting it again uses the same key, so a sale the server did receive is not recorded twice.
/// </summary>
public sealed class TillDraftStore(AppPaths paths)
{
    private string FilePath => Path.Combine(paths.DataRoot, "Drafts", "till-draft.json");

    public void Save(TillDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temporary = FilePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(draft, RemoteJson.Options));
            File.Move(temporary, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The bill stays on the screen; only the copy for a restart could not be written.
            Log.Warning(ex, "The unsaved bill could not be kept on this computer");
        }
    }

    public TillDraft? Load()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<TillDraft>(File.ReadAllText(FilePath), RemoteJson.Options) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            Log.Warning(ex, "The kept bill could not be read");
            return null;
        }
    }

    public void Clear()
    {
        try
        {
            File.Delete(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "The kept bill could not be removed");
        }
    }
}
