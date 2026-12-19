using System.Runtime.CompilerServices;

namespace Apex.SolePOS.UnitTests;

/// <summary>Locates files of the repository (the tests read source assets such as the logo and the theme files).</summary>
internal static class RepositoryFiles
{
    public static string Path(params string[] parts) => System.IO.Path.Combine([Root(), .. parts]);

    private static string Root([CallerFilePath] string thisFile = "") =>
        System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(thisFile)!, "..", ".."));
}
