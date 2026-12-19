using Apex.SolePOS.Infrastructure.Environment;
using Microsoft.Extensions.Logging.Abstractions;

namespace Apex.SolePOS.UnitTests.Infrastructure;

public sealed class LoginPreferencesStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "apexsolepos-tests", Guid.NewGuid().ToString("N"));

    private LoginPreferencesStore Store() => new(Path.Combine(_folder, "sign-in.json"), NullLogger<LoginPreferencesStore>.Instance);

    [Fact]
    public void Remembers_and_forgets_the_username()
    {
        var store = Store();
        Assert.Null(store.GetRememberedUsername());

        store.SetRememberedUsername(" cashier1 ");
        Assert.Equal("cashier1", Store().GetRememberedUsername());

        store.SetRememberedUsername(null);
        Assert.Null(Store().GetRememberedUsername());
        Assert.False(File.Exists(store.FilePath));
    }

    [Fact]
    public void Only_the_username_is_written_to_the_file()
    {
        var store = Store();
        store.SetRememberedUsername("owner");
        var json = File.ReadAllText(store.FilePath);
        Assert.Equal("{\"RememberedUsername\":\"owner\"}", json);
    }

    [Fact]
    public void A_damaged_file_is_ignored()
    {
        var store = Store();
        Directory.CreateDirectory(_folder);
        File.WriteAllText(store.FilePath, "{ not json");
        Assert.Null(store.GetRememberedUsername());
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }
}
