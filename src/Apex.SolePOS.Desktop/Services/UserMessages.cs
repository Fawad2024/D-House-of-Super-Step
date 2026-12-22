using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Domain.Common;
using Microsoft.Data.Sqlite;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>
/// Turns exceptions into short, non-technical messages that say what to do next. Technical details only go to the
/// log file.
/// </summary>
public static class UserMessages
{
    public const string UnexpectedError =
        "Something went wrong and the action was not completed. Please try again. If it keeps happening, contact support " +
        "on WhatsApp " + ProductInfo.DeveloperWhatsApp + "; the details were saved in the log file.";

    public const string DiskFull =
        "There is not enough free space on the disk. Free up some space (for example empty the Recycle Bin or move old " +
        "files to a USB drive) and try again.";

    public const string AccessDenied =
        "Windows did not allow access to that folder or file. Choose another folder, or ask the person who manages " +
        "this computer for permission.";

    public const string PathNotFound =
        "The folder or drive could not be found. If it is a USB drive, check that it is plugged in, then try again.";

    public const string DatabaseBusy =
        "The data is busy with another task. Wait a few seconds and try again.";

    public const string DatabaseDamaged =
        "The data file could not be read. Do not delete anything. Contact support on WhatsApp " + ProductInfo.DeveloperWhatsApp +
        " so the data can be restored from a backup.";

    /// <summary>
    /// The message to show for <paramref name="exception"/>. Returns true when the failure is a known, explainable
    /// situation (business rule, permission, full disk …); false for unexpected errors, which must be logged as errors.
    /// </summary>
    public static bool TryGet(Exception exception, out string message)
    {
        ArgumentNullException.ThrowIfNull(exception);
        for (var current = exception; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case AppValidationException or DomainException or PermissionDeniedException or NotFoundException:
                    message = current.Message;
                    return true;
                case ServerUnavailableException or Application.Remote.RemoteServerException:
                    // Network mode: what happened and what to do (nothing was saved anywhere else).
                    message = current.Message;
                    return true;
                case IOException io when IsDiskFull(io.HResult):
                    message = DiskFull;
                    return true;
                case SqliteException { SqliteErrorCode: 13 }: // SQLITE_FULL
                    message = DiskFull;
                    return true;
                case SqliteException { SqliteErrorCode: 5 or 6 }: // SQLITE_BUSY, SQLITE_LOCKED
                    message = DatabaseBusy;
                    return true;
                case SqliteException { SqliteErrorCode: 11 or 26 }: // SQLITE_CORRUPT, SQLITE_NOTADB
                    message = DatabaseDamaged;
                    return false;
                case UnauthorizedAccessException:
                    message = AccessDenied;
                    return true;
                case DirectoryNotFoundException or DriveNotFoundException:
                    message = PathNotFound;
                    return true;
            }
        }

        message = UnexpectedError;
        return false;
    }

    /// <summary>Message for a failure while starting the application.</summary>
    public static string ForStartup(Exception exception)
    {
        var known = TryGet(exception, out var message);
        var detail = known || message == DatabaseDamaged
            ? message
            : "An unexpected problem occurred. The details were saved in the log file.";
        return "The application could not start.\n\n" + detail +
               $"\n\nIf this continues, contact support on WhatsApp {ProductInfo.DeveloperWhatsApp} ({ProductInfo.DeveloperWhatsAppInternational}).";
    }

    private static bool IsDiskFull(int hresult) =>
        hresult is unchecked((int)0x80070070) or unchecked((int)0x80070027); // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL
}
