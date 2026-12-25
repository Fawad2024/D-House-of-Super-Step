using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Support: the state of the program and the support package.</summary>
public sealed class SupportViewModelTests
{
    [Fact]
    public Task Support_is_contacted_and_a_package_is_saved() => Shop.Run(async shop =>
    {
        var page = shop.Get<SupportViewModel>();
        await page.LoadAsync();
        await Press(page, page.RefreshCommand);
        Assert.NotEmpty(page.States);
        await Press(page, page.ContactSupportCommand);
        page.UsePreparedMessage = true;
        await Press(page, page.ContactSupportCommand);
        Assert.All(Outside.Started, s => Assert.StartsWith("https://wa.me/", s.FileName));
        Assert.Contains("text=", Outside.Started[1].FileName);
        Assert.DoesNotContain("Ayesha", Outside.Started[1].FileName);

        await Press(page, page.SavePackageCommand); // cancelled
        Outside.File = Path.Combine(shop.Folder, "support.zip");
        await Press(page, page.SavePackageCommand);
        using (var zip = System.IO.Compression.ZipFile.OpenRead(Outside.File))
        {
            Assert.NotEmpty(zip.Entries);
            foreach (var entry in zip.Entries)
            {
                using var reader = new StreamReader(entry.Open());
                var text = reader.ReadToEnd();
                Assert.DoesNotContain("Ayesha Mock", text);
                Assert.DoesNotContain(Shop.Password, text);
            }
        }

        Outside.Started.Clear();
        await Press(page, page.OpenLogsFolderCommand);
        await Press(page, page.OpenDataFolderCommand);
        Assert.Equal(2, Outside.Started.Count);
    });
}
