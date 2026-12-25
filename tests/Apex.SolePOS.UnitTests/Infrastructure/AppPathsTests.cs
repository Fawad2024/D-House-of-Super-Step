using Apex.SolePOS.Infrastructure.Environment;
using Apex.SolePOS.Infrastructure.Network;

namespace Apex.SolePOS.UnitTests.Infrastructure;

public sealed class AppPathsTests : IDisposable
{
    private readonly string _common = Path.Combine(Path.GetTempPath(), "apexsolepos-tests", "paths-" + Guid.NewGuid().ToString("N"));

    private string Current => Path.Combine(_common, "Apex", "SolePOS");
    private string Earlier => Path.Combine(_common, "ApexSolePOS");

    public void Dispose()
    {
        if (Directory.Exists(_common))
        {
            Directory.Delete(_common, recursive: true);
        }
    }

    [Fact]
    public void A_new_computer_keeps_its_data_in_the_Apex_SolePOS_folder() => Assert.Equal(Current, AppPaths.DefaultRoot(_common));

    [Theory]
    [InlineData(@"Data\apexsolepos.db")]
    [InlineData("network.json")]
    public void Data_of_an_earlier_copy_is_used_where_it_is(string file)
    {
        Write(Earlier, file);
        Directory.CreateDirectory(Path.Combine(Current, "Data")); // empty folders made by the installer do not count

        Assert.Equal(Earlier, AppPaths.DefaultRoot(_common));
    }

    [Fact]
    public void Data_in_the_new_folder_always_wins()
    {
        Write(Earlier, @"Data\apexsolepos.db");
        Write(Current, @"Data\apexsolepos.db");

        Assert.Equal(Current, AppPaths.DefaultRoot(_common));
    }

    [Theory]
    [InlineData("Client", true)]
    [InlineData("server", true)]
    [InlineData("Standalone", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_computers_installed_for_the_shop_server_start_with_the_connection_window(string? role, bool expected) =>
        Assert.Equal(expected, NetworkSettings.IsCounterRole(role));

    private static void Write(string root, string file)
    {
        var path = Path.Combine(root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
    }
}
