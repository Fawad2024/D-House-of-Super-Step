using System.Globalization;

namespace Apex.SolePOS.Application.Backups;

/// <summary>
/// The schtasks.exe command lines for the optional Windows task that makes backups while the program is closed: every
/// day at the backup time it starts the program with <see cref="Argument"/> (no window), which makes the backup only
/// when one is due and exits. The task runs as the Windows user who set it up, with normal rights.
/// </summary>
public static class ScheduledBackupTask
{
    public const string TaskName = @"Apex SolePOS\Backup while closed";
    public const string Argument = "--scheduled-backup";

    public static IReadOnlyList<string> CreateArguments(string programPath, TimeOnly time) =>
    [
        "/Create", "/F", "/TN", TaskName, "/SC", "DAILY", "/ST", time.ToString("HH:mm", CultureInfo.InvariantCulture),
        "/TR", $"\"{programPath}\" {Argument}", "/RL", "LIMITED",
    ];

    public static IReadOnlyList<string> DeleteArguments() => ["/Delete", "/F", "/TN", TaskName];

    public static IReadOnlyList<string> QueryArguments() => ["/Query", "/TN", TaskName];
}
