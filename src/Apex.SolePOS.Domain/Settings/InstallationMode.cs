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
}
