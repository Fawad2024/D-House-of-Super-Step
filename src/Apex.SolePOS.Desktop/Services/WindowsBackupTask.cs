using System.Diagnostics;
using Apex.SolePOS.Application.Backups;
using Apex.SolePOS.Application.Common;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>
/// The optional Windows scheduled task that makes the automatic backup while the program is closed. It starts the
/// program without a window (<see cref="Argument"/>) every day at the backup time; the program then makes the backup
/// only when the daily, weekly or monthly schedule says one is due, and closes again. It runs for the Windows user who
/// set it up, while that user is signed in to Windows and the computer is on; it cannot run while the computer is off
/// or asleep (a missed backup is made at the next start of the program).
/// </summary>
public sealed class WindowsBackupTask
{
    public const string Argument = ScheduledBackupTask.Argument;

    /// <summary>Creates or updates the task to run at <paramref name="time"/> every day.</summary>
    public async Task SetUpAsync(TimeOnly time)
    {
        var program = Environment.ProcessPath ?? throw new AppValidationException("The program's location is not known.");
        var (code, output) = await RunAsync(ScheduledBackupTask.CreateArguments(program, time));
        if (code != 0)
        {
            throw new AppValidationException($"Windows did not create the backup task: {output}");
        }
    }

    public async Task RemoveAsync()
    {
        var (code, output) = await RunAsync(ScheduledBackupTask.DeleteArguments());
        if (code != 0 && await ExistsAsync())
        {
            throw new AppValidationException($"Windows did not remove the backup task: {output}");
        }
    }

    public async Task<bool> ExistsAsync() => (await RunAsync(ScheduledBackupTask.QueryArguments())).Code == 0;

    private static async Task<(int Code, string Output)> RunAsync(IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            using var process = WindowsShell.StartProcess(start) ?? throw new AppValidationException("Windows Task Scheduler could not be started.");
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return (process.ExitCode, ((await error).Trim() + " " + (await output).Trim()).Trim());
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new AppValidationException($"Windows Task Scheduler could not be used: {ex.Message}");
        }
    }
}
