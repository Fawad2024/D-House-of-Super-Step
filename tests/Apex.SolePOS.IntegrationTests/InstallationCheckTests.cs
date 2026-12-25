using Apex.SolePOS.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>The check the installer runs after copying the program files.</summary>
public sealed class InstallationCheckTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "apexsolepos-tests", "install-" + Guid.NewGuid().ToString("N"));

    private string DatabaseFile => Path.Combine(_folder, "apexsolepos.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_new_installation_is_ready_and_nothing_is_left_behind()
    {
        Assert.Equal(InstallationCheckResult.Ready, (await CheckAsync()).Result);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_folder));
    }

    [Fact]
    public async Task Data_of_an_earlier_version_is_ready_and_is_not_upgraded_by_the_check()
    {
        await using (var db = Open())
        {
            var first = db.Database.GetMigrations().First();
            await db.Database.MigrateAsync(first, TestContext.Current.CancellationToken);
        }

        var (result, detail) = await CheckAsync();

        Assert.Equal(InstallationCheckResult.Ready, result);
        Assert.Contains("to upgrade", detail, StringComparison.Ordinal);
        await using var after = Open();
        Assert.Single(await after.Database.GetAppliedMigrationsAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Data_of_a_newer_version_is_reported()
    {
        await using (var db = Open())
        {
            await db.Database.MigrateAsync(TestContext.Current.CancellationToken);
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion) VALUES ('29990101000000_FromTheFuture', '10.0.0')",
                TestContext.Current.CancellationToken);
        }

        Assert.Equal(InstallationCheckResult.DataIsNewer, (await CheckAsync()).Result);
    }

    [Fact]
    public async Task A_damaged_data_file_is_reported_and_left_alone()
    {
        Directory.CreateDirectory(_folder);
        var content = string.Concat(Enumerable.Repeat("this is not a database ", 500));
        await File.WriteAllTextAsync(DatabaseFile, content, TestContext.Current.CancellationToken);

        Assert.Equal(InstallationCheckResult.DataUnreadable, (await CheckAsync()).Result);
        Assert.Equal(content, await File.ReadAllTextAsync(DatabaseFile, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_data_folder_that_cannot_be_written_is_reported()
    {
        Directory.CreateDirectory(_folder);
        var blocked = Path.Combine(_folder, "blocked");
        await File.WriteAllTextAsync(blocked, "a file where the folder should be", TestContext.Current.CancellationToken);

        Assert.Equal(InstallationCheckResult.DataFolderNotWritable,
            (await InstallationCheck.RunAsync(blocked, Path.Combine(blocked, "apexsolepos.db"), TestContext.Current.CancellationToken)).Result);
    }

    private Task<(InstallationCheckResult Result, string Detail)> CheckAsync() =>
        InstallationCheck.RunAsync(_folder, DatabaseFile, TestContext.Current.CancellationToken);

    private AppDbContext Open()
    {
        Directory.CreateDirectory(_folder);
        return new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={DatabaseFile};Pooling=False").Options,
            TimeProvider.System, userContext: null);
    }
}
