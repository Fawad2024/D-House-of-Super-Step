namespace Apex.SolePOS.Domain.Settings;

/// <summary>How this computer takes part in the system.</summary>
public enum InstallationMode
{
    /// <summary>One PC with its own database (the only mode available in this version).</summary>
    Standalone = 0,

    /// <summary>Uses the database of a network server (planned).</summary>
    NetworkClient = 1,

    /// <summary>Holds the database for network clients (planned).</summary>
    NetworkServer = 2,
}

/// <summary>When automatic backups run.</summary>
public enum BackupSchedule
{
    Off = 0,

    /// <summary>Once a day at a set time (a missed backup runs at the next start).</summary>
    Daily = 1,

    /// <summary>Once a week, on a set day and time.</summary>
    Weekly = 2,

    /// <summary>Once a month, on a set day (1–28) and time.</summary>
    Monthly = 3,
}

/// <summary>Where an extra copy of each backup goes. Only the label differs: every destination is a folder.</summary>
public enum BackupTargetKind
{
    /// <summary>A USB flash drive (taken home every evening).</summary>
    UsbDrive = 0,

    /// <summary>An external SSD or hard disk.</summary>
    ExternalDisk = 1,

    /// <summary>A shared folder on another computer of the shop (\\computer\share or a mapped drive).</summary>
    NetworkFolder = 2,

    /// <summary>A folder that a cloud program (OneDrive, Google Drive, Dropbox) keeps in step with the internet.</summary>
    CloudFolder = 3,

    /// <summary>Another folder or disk of this computer.</summary>
    LocalFolder = 4,
}
