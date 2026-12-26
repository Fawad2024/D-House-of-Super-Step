using System.ComponentModel;
using System.Diagnostics;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Updates;

namespace Apex.SolePOS.Infrastructure.Updates;

/// <summary>
/// Starts a verified setup file after a person pressed "Update now": Windows asks for permission, a window shows the
/// progress without asking again, and the program opens again (/RELAUNCH, see SetupCode.pas). Problems are still shown; there
/// is no hidden installation. Called only by <see cref="UpdateManager.InstallAsync"/>.
/// </summary>
public sealed class SetupLauncher : IUpdateLauncher
{
    private const int CancelledByUser = 1223;

    public void Launch(string setupFile, string logFile)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(setupFile)
            {
                UseShellExecute = true, // needed for the Windows permission question
                Arguments = $"/SILENT /NORESTART /RELAUNCH=1 /LOG=\"{logFile}\"",
                WorkingDirectory = Path.GetDirectoryName(setupFile),
            });
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == CancelledByUser)
        {
            throw new AppValidationException("Windows was not given permission to install, so the update was not started. Nothing was changed.", ex);
        }
    }
}
