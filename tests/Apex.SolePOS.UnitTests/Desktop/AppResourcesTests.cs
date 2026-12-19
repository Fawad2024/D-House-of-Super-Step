using System.Xml.Linq;

namespace Apex.SolePOS.UnitTests.Desktop;

/// <summary>
/// Checks App.xaml without loading WPF. Some resource mistakes compile but stop the application at start-up, so they
/// are caught here instead.
/// </summary>
public sealed class AppResourcesTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void App_resources_contain_no_StaticResource_aliases()
    {
        // A <StaticResource x:Key="..." ResourceKey="..."/> element in App.xaml makes WPF fail to find resources at
        // run time ("Cannot find resource named ...") and the application does not start. Set aliases in code instead
        // (see LogoResources.Apply).
        var app = XDocument.Load(RepositoryFiles.Path("src", "Apex.SolePOS.Desktop", "App.xaml"));
        Assert.DoesNotContain(app.Descendants(), e => e.Name.LocalName is "StaticResource" or "DynamicResource");
    }

    [Fact]
    public void The_official_logo_resource_is_defined_in_App_xaml()
    {
        var app = XDocument.Load(RepositoryFiles.Path("src", "Apex.SolePOS.Desktop", "App.xaml"));
        var logo = Assert.Single(app.Descendants(), e => (string?)e.Attribute(X + "Key") == "LogoImage");
        Assert.Equal("BitmapImage", logo.Name.LocalName);
        Assert.EndsWith("d-house-of-super-steps-logo.jpg", (string)logo.Attribute("UriSource")!, StringComparison.Ordinal);
    }
}
