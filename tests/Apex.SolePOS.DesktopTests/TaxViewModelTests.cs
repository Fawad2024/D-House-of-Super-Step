using Apex.SolePOS.Application.Tax;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Domain.Tax;
using Apex.SolePOS.Domain.Settings;
using Microsoft.Extensions.DependencyInjection;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Sales tax groups and the FBR queue (with a mock FBR; nothing is sent anywhere).</summary>
public sealed class TaxViewModelTests
{
    private sealed class MockFbr : IFbrInvoiceClient
    {
        public Queue<FbrClientResult> Answers { get; } = new();
        public bool IsAvailable => true;
        public string UnavailableReason => string.Empty;

        public Task<FbrClientResult> TestAsync(FbrConnection connection, CancellationToken cancellationToken) =>
            Task.FromResult(new FbrClientResult(connection.Secret == "mock-token" ? FbrResultKind.Accepted : FbrResultKind.Refused, "Mock answer"));

        public Task<FbrClientResult> SubmitAsync(FbrConnection connection, FbrInvoice invoice, CancellationToken cancellationToken) => Task.FromResult(Answers.Dequeue());
    }

    private static async Task RegisterAsync(Shop shop)
    {
        var profile = shop.Get<IBusinessProfileService>();
        var details = (await profile.GetAsync())!.Details;
        await profile.UpdateAsync(details with { TaxStatus = TaxRegistrationStatus.SalesTax, TaxNumber = "1234567-8", SalesTaxNumber = "17-00-1234-567-89" });
    }

    [Fact]
    public Task Tax_groups_rates_and_rules_are_kept() => Shop.Run(async shop =>
    {
        await RegisterAsync(shop);
        var page = await shop.OpenAsync<TaxViewModel>();
        Assert.True(page.ChargesTax);
        await Press(page, page.NewGroupCommand);
        page.GroupName = "Mock Shoes";
        page.GroupRate = "high";
        Assert.Contains("tax rate as a number", await Refused(page, page.SaveGroupCommand));
        page.GroupRate = "18";
        await Press(page, page.SaveGroupCommand);
        Assert.StartsWith("Tax group \"Mock Shoes\" added", page.StatusMessage);
        page.SelectedGroup = page.Groups.First(g => g.Item.Name == "Mock Shoes");
        await Ui.Settle();
        page.NewRate = "19";
        page.RateFrom = null;
        await Refused(page, page.AddRateCommand);
        page.RateFrom = shop.Today.AddDays(10);
        await Press(page, page.AddRateCommand);
        Assert.Equal("New rate saved.", page.StatusMessage);
        Assert.Contains("19", page.Groups.First(g => g.Item.Name == "Mock Shoes").Next);

        page.AssignCategory = null;
        await Refused(page, page.AssignCommand);
        page.AssignCategory = page.Categories.First();
        page.AssignGroup = page.GroupChoices.First(g => g.Name.StartsWith("Mock Shoes", StringComparison.Ordinal));
        await Press(page, page.AssignCommand);
        Assert.StartsWith("3 articles", page.StatusMessage);
        page.Rounding = page.RoundingChoices.First(r => r.Value != page.Rounding.Value);
        await Press(page, page.SaveRulesCommand);
        Assert.False(page.HasUnsavedRules);
        await shop.SellAsync("1002");
    });

    [Fact]
    public async Task Fbr_reporting_is_tested_turned_on_retried_and_compared()
    {
        var fbr = new MockFbr();
        await Shop.Run(async shop =>
        {
            await RegisterAsync(shop);
            var page = await shop.OpenAsync<TaxViewModel>();
            await Refused(page, page.GoLiveCommand);
            (page.RequiredByLaw, page.RegistrationConfirmed, page.RequirementsVerified) = (true, true, true);
            (page.ApiDocument, page.PosId, page.Endpoint, page.Secret) = ("Mock document", "123456", "https://fbr.example.com/api", "wrong-token");
            Assert.Contains("Save the FBR setup first", await Refused(page, page.TestConnectionCommand));
            await Press(page, page.SaveFbrCommand);
            Assert.Contains("did not pass", await Refused(page, page.TestConnectionCommand));
            page.Secret = "mock-token";
            await Press(page, page.SaveFbrCommand);
            await Press(page, page.TestConnectionCommand);
            Assert.True(page.CanGoLive);
            await Press(page, page.GoLiveCommand);
            Assert.True(page.IsLive);

            await shop.SellAsync("1002");
            fbr.Answers.Enqueue(new FbrClientResult(FbrResultKind.Refused, "Mock refusal"));
            await shop.Get<IFbrService>().SendDueAsync();
            page.QueueFilter = page.QueueFilters.First(f => f.Value == FbrSubmissionStatus.Rejected);
            await Ui.Settle();
            page.SelectedSubmission = Assert.Single(page.Queue);
            await Ui.Settle();
            Assert.Single(page.Attempts);
            await Press(page, page.SendAgainCommand);
            fbr.Answers.Enqueue(new FbrClientResult(FbrResultKind.Accepted, "Accepted", "MOCK-FBR-1"));
            Assert.Equal(1, await shop.Get<IFbrService>().SendDueAsync());
            page.ReportFrom = null;
            await Refused(page, page.ReconcileCommand);
            (page.ReportFrom, page.ReportTo) = (shop.Today, shop.Today);
            await Press(page, page.ReconcileCommand);
            Assert.NotNull(page.ReconciliationSummary);
            await Press(page, page.TurnOffCommand);
            Assert.False(page.IsLive);
        }, configure: services => services.AddSingleton<IFbrInvoiceClient>(fbr));
    }
}
