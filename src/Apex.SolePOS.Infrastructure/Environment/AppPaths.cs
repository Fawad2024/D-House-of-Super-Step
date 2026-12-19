namespace Apex.SolePOS.Infrastructure.Environment;

/// <summary>
/// Locations of the application's data. By default everything lives under
/// <c>%ProgramData%\ApexSolePOS</c> so that every Windows user of the shop computer shares one database.
/// The installer grants the local Users group modify rights on that folder.
/// </summary>
public sealed class AppPaths
{
    public const string DefaultFolderName = "ApexSolePOS";
    public const string DatabaseFileName = "apexsolepos.db";

    public AppPaths(string? dataRoot = null)
    {
        DataRoot = string.IsNullOrWhiteSpace(dataRoot)
            ? Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData), DefaultFolderName)
            : Path.GetFullPath(System.Environment.ExpandEnvironmentVariables(dataRoot));
    }

    public string DataRoot { get; }
    public string DataDirectory => Path.Combine(DataRoot, "Data");
    public string LogsDirectory => Path.Combine(DataRoot, "Logs");
    public string BackupsDirectory => Path.Combine(DataRoot, "Backups");
    public string DatabaseFile => Path.Combine(DataDirectory, DatabaseFileName);

    public void EnsureCreated()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(BackupsDirectory);
    }
}
