using System.Net;
using System.Text.RegularExpressions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Help;
using Apex.SolePOS.Application.Navigation;

namespace Apex.SolePOS.UnitTests.Application;

/// <summary>The built-in help: every promised topic, found by the words people use, naming only things that exist on screen.</summary>
public sealed partial class HelpTests
{
    [GeneratedRegex(@"\*\*(.+?)\*\*")]
    private static partial Regex Label();

    [Fact]
    public void Every_promised_topic_is_there_with_steps()
    {
        string[] promised =
        [
            "How to create a product", "How to enter an article number", "How to enter shoe sizes", "How to purchase stock", "How to make a sale",
            "How to process an exchange", "How to record expenses", "How to calculate profit", "How to view reports", "How to create users",
            "How to close the cashier shift", "How to back up", "How to restore", "Keyboard shortcuts",
        ];
        Assert.Equal(promised.Order(), HelpCatalog.All.Select(a => a.Title).Order());
        Assert.Equal(HelpCatalog.All.Count, HelpCatalog.All.Select(a => a.Key).Distinct().Count());
        Assert.All(HelpCatalog.All.Where(a => a.Key != HelpCatalog.ShortcutsKey), a =>
        {
            Assert.True(a.Steps.Count >= 4, a.Title);
            Assert.NotNull(NavigationCatalog.Find(a.ModuleKey!));
        });
    }

    [Theory]
    [InlineData("How do I make a sale?", "make-sale")]
    [InlineData("exchanges", "exchange")]
    [InlineData("wapsi", "exchange")]
    [InlineData("naya joota", "create-product")]
    [InlineData("munafa", "profit")]
    [InlineData("PROFIT", "profit")]
    [InlineData("half size", "shoe-sizes")]
    [InlineData("leading zero", "article-number")]
    [InlineData("usb", "back-up")]
    [InlineData("restore", "restore")]
    [InlineData("new cashier password", "create-users")]
    [InlineData("kharcha", "expenses")]
    [InlineData("supplier bill", "purchase-stock")]
    public void Search_finds_the_topic_first(string query, string key) =>
        Assert.Equal(key, HelpSearch.Find(HelpCatalog.All, query)[0].Key);

    [Fact]
    public void Search_edges()
    {
        Assert.Equal(HelpCatalog.All, HelpSearch.Find(HelpCatalog.All, "  "));
        Assert.Equal(HelpCatalog.All, HelpSearch.Find(HelpCatalog.All, "how do i"));
        Assert.Empty(HelpSearch.Find(HelpCatalog.All, "helicopter"));
        Assert.Contains(HelpSearch.Find(HelpCatalog.All, "theme", a => a.Key == HelpCatalog.ShortcutsKey ? "Switch the theme" : string.Empty),
            a => a.Key == HelpCatalog.ShortcutsKey);
    }

    [Fact]
    public void Every_button_the_help_names_exists_in_the_program()
    {
        var screens = string.Join('\n', Directory.EnumerateFiles(RepositoryFiles.Path("src", "Apex.SolePOS.Desktop"), "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".xaml", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal)) && !f.Contains(@"\obj\", StringComparison.Ordinal) && !f.Contains(@"\bin\", StringComparison.Ordinal))
            .Select(File.ReadAllText));
        screens = WebUtility.HtmlDecode(screens);
        var titles = NavigationCatalog.Simple.Concat(NavigationCatalog.Advanced).Select(e => e.Title).ToHashSet(StringComparer.Ordinal);
        var missing = HelpCatalog.All.SelectMany(a => a.Steps.Concat(a.Notes).SelectMany(t => Label().Matches(t)).Select(m => (a.Key, Name: m.Groups[1].Value)))
            .Where(x => !titles.Contains(x.Name) && !screens.Contains('"' + x.Name + '"', StringComparison.Ordinal) && !screens.Contains('>' + x.Name + '<', StringComparison.Ordinal))
            .Select(x => $"{x.Key}: {x.Name}").ToList();
        Assert.True(missing.Count == 0, "Named in the help but not on any screen: " + string.Join("; ", missing));
    }

    [Fact]
    public void The_support_link_is_the_official_one_and_the_message_names_only_the_program()
    {
        Assert.Equal("https://wa.me/923712218055", ProductInfo.SupportLink(null).AbsoluteUri);
        var message = ProductInfo.SupportMessage(BrandInfo.Current.ApplicationName);
        Assert.Equal("Hello Apex Support, I need assistance with D House of Super Steps POS.", message);
        Assert.Equal("https://wa.me/923712218055?text=Hello%20Apex%20Support%2C%20I%20need%20assistance%20with%20D%20House%20of%20Super%20Steps%20POS.",
            ProductInfo.SupportLink(message).AbsoluteUri);
    }
}
