using Apex.SolePOS.Application.Labels;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Barcode and price labels.</summary>
public sealed class LabelsViewModelTests
{
    [Fact]
    public Task Labels_are_listed_printed_and_printed_again() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<LabelsViewModel>();
        await Refused(page, page.FindCommand);
        Assert.Contains("Add the items", await Refused(page, page.PrintCommand));
        page.FindText = "1001";
        await Press(page, page.FindCommand);
        Assert.Equal(6, page.Results.Count);
        await Press(page, page.AddResultCommand, page.Results[0]);
        Assert.Single(page.Rows);
        await Press(page, page.RemoveCommand, page.Rows[0]);
        await Press(page, page.AddAllResultsCommand);
        Assert.Equal(6, page.Rows.Count);
        await Press(page, page.PerPairInStockCommand);
        Assert.Equal(57, page.Rows.Sum(r => r.Copies));
        await Press(page, page.OneEachCommand);
        Assert.Equal(6, page.Rows.Sum(r => r.Copies));
        page.Rows[0].CopiesText = "none";
        await Refused(page, page.PrintCommand);
        await Press(page, page.OneEachCommand);

        await Press(page, page.PrintCommand); // the preview is closed without printing
        Assert.Single(Outside.Windows);
        Assert.Empty(page.History);
        Outside.InWindow = window => Outside.Click(window, "Print labels");
        await Press(page, page.PrintCommand);
        Assert.StartsWith("6 labels", page.StatusMessage);
        Assert.Equal(6, Assert.Single(Outside.Printed).Pages);
        await Press(page, page.ClearCommand);
        Assert.Empty(page.Rows);
        Assert.False(page.PrintAgainCommand.CanExecute(null));
        page.SelectedJob = page.History[0];
        await Press(page, page.PrintAgainCommand);
        Assert.Equal(6, page.Rows.Count);
    });

    [Fact]
    public Task Labels_of_goods_received_and_the_label_setup() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<LabelsViewModel>();
        await Refused(page, page.AddReceiptCommand);
        await shop.BuyAsync("1003", 4);
        page = await shop.OpenAsync<LabelsViewModel>();
        page.SelectedReceipt = page.Receipts[0];
        await Press(page, page.AddReceiptCommand);
        Assert.Equal(4, page.Rows.Sum(r => r.Copies));
        page.FindText = "1002";
        await Press(page, page.FindCommand);
        await Press(page, page.CloseResultsCommand);
        Assert.False(page.HasResults);

        page.Stock = page.Stocks.First(s => s.Value != page.Stock.Value);
        Assert.True(page.HasUnsavedSetup);
        await Press(page, page.ResetSetupCommand);
        Assert.False(page.HasUnsavedSetup);
        page.Code = page.Codes.First(c => c.Value != page.Code.Value && c.Value != LabelCode.None);
        await Press(page, page.SaveSetupCommand);
        Assert.Equal(page.Code.Value, (await shop.Get<ILabelService>().GetSetupAsync()).Settings.Code);
    });
}
