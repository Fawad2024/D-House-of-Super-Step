namespace Apex.SolePOS.Application.Backups;

/// <summary>
/// The temporary folder of one backup or restore. It holds a complete, unprotected copy of the shop's data, so the caller
/// deletes it at the end. When the computer was switched off before that, the next backup or restore deletes it.
/// </summary>
internal static class BackupWorkFolder
{
    /// <summary>No backup or restore takes this long, so an older folder belongs to one that was cut off.</summary>
    private static readonly TimeSpan CutOff = TimeSpan.FromDays(1);

    public static string Root => Path.Combine(Path.GetTempPath(), "ApexSolePOS");

    /// <summary>A new folder name for a <paramref name="purpose"/> ("backup" or "restore"); the folder is not made yet.</summary>
    public static string New(string purpose)
    {
        DeleteAbandoned();
        return Path.Combine(Root, $"{purpose}-{Guid.NewGuid():N}");
    }

    private static void DeleteAbandoned()
    {
        if (!Directory.Exists(Root))
        {
            return;
        }

        var limit = TimeProvider.System.GetUtcNow().UtcDateTime - CutOff; // compared with the times Windows gives the files
        foreach (var folder in Directory.GetDirectories(Root).Where(IsOurs))
        {
            try
            {
                if (Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories).Append(folder).All(e => File.GetLastWriteTimeUtc(e) < limit))
                {
                    Directory.Delete(folder, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Of another Windows user, or still open: it is tried again the next time.
            }
        }
    }

    private static bool IsOurs(string folder) =>
        Path.GetFileName(folder).Split('-') is ["backup" or "restore", var id] && Guid.TryParseExact(id, "N", out _);
}
