namespace Apex.SolePOS.Infrastructure.Environment;

/// <summary>
/// Locations of the application's data, always apart from the program files. By default everything lives under
/// <c>%ProgramData%\Apex\SolePOS</c> so that every Windows user of the shop computer shares one database. The
/// installer lets the local Users group change files in that folder, so the program never needs administrator rights.
/// </summary>
public sealed class AppPaths
{
    public const string DatabaseFileName = "apexsolepos.db";

    /// <summary>The default folder inside <c>%ProgramData%</c>.</summary>
    public static readonly string DefaultFolder = Path.Combine("Apex", "SolePOS");

    /// <summary>The default folder of copies made before the installer (Prompt 28); used as long as it holds the shop's data.</summary>
    public const string EarlierFolder = "ApexSolePOS";

    public AppPaths(string? dataRoot = null)
    {
        DataRoot = string.IsNullOrWhiteSpace(dataRoot)
            ? DefaultRoot(System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData))
            : Path.GetFullPath(System.Environment.ExpandEnvironmentVariables(dataRoot));
    }

    public string DataRoot { get; }
    public string DataDirectory => Path.Combine(DataRoot, "Data");
    public string LogsDirectory => Path.Combine(DataRoot, "Logs");
    public string BackupsDirectory => Path.Combine(DataRoot, "Backups");
    public string DatabaseFile => Path.Combine(DataDirectory, DatabaseFileName);

    /// <summary>
    /// The default data folder. Data in the earlier folder is never moved or copied by itself (two copies of a shop's
    /// books could drift apart): it is simply used where it is. The installer follows the same rule.
    /// </summary>
    public static string DefaultRoot(string commonApplicationData)
    {
        var current = Path.Combine(commonApplicationData, DefaultFolder);
        var earlier = Path.Combine(commonApplicationData, EarlierFolder);
        return !HoldsData(current) && HoldsData(earlier) ? earlier : current;
    }

    private static bool HoldsData(string root) =>
        File.Exists(Path.Combine(root, "Data", DatabaseFileName)) || File.Exists(Path.Combine(root, "network.json"));

    public void EnsureCreated()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(BackupsDirectory);
    }
}
