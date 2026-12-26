namespace Apex.SolePOS.Application.Backups;

/// <summary>One situation and the steps that bring the shop's data back.</summary>
public sealed record RecoveryScenario(string Title, IReadOnlyList<string> Steps);

/// <summary>
/// Plain steps for getting the shop running again, shown on the Backup and Restore page and written into every
/// backup's HOW-TO-RESTORE.txt (docs/RECOVERY.md has the same steps in more detail).
/// </summary>
public static class RecoveryGuide
{
    private const string Restore =
        "Open Backup and Restore, choose \"Choose a backup file\", pick the newest backup (ApexSolePOS-backup-….apexbak), check it, then restore it.";

    private const string Install =
        "Install the program from the setup file and complete the short first-time setup (the names you type there are replaced by the backup).";

    public static IReadOnlyList<RecoveryScenario> Scenarios { get; } =
    [
        new("Windows was reinstalled",
        [
            "Before reinstalling, make a backup on a USB drive (Back up now) and keep the backup password if you use one.",
            Install,
            Restore,
            "The program restarts. Sign in with your usual user name and password.",
            "Set up the automatic backups, extra copies and backup password again on this page.",
        ]),
        new("The hard drive failed",
        [
            "Replace the drive and install Windows, or use another computer.",
            Install,
            "Connect the USB drive, external SSD or network folder that holds the copies, or download the latest backup from the cloud folder.",
            Restore,
            "Check the latest sales: anything sold after that backup must be entered again.",
        ]),
        new("Moving to a new computer",
        [
            "On the old computer: close any open sale, then Back up now onto a USB drive.",
            "On the new computer: " + Install,
            Restore,
            "Set up printers, the scanner and the cash drawer again (they are part of the computer, not the data).",
            "Stop using the old computer for sales so that the two never differ.",
        ]),
        new("The data is damaged",
        [
            "If the program reports damaged data or will not start, do not delete anything.",
            "Copy the data folder (C:\\ProgramData\\Apex\\SolePOS, or the one shown in Settings) to a USB drive, so support can look at it.",
            Restore + " Older backups can be used if the newest one is also damaged.",
            "If the program cannot start at all, reinstall it into the same place: the data folder is kept, then restore.",
        ]),
        new("Something was deleted or changed by mistake",
        [
            "Posted sales, payments and stock movements are never deleted: a mistake is corrected with a return or a reversing entry instead.",
            "For anything else, restoring a backup returns ALL data to the time of that backup; work done after it is lost.",
            "A copy of the current data is saved automatically before every restore (in the \"Before restore\" folder), so a restore can be undone.",
            "When unsure, contact support before restoring.",
        ]),
    ];
}
