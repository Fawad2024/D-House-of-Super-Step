using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Cash and shifts.</summary>
public sealed class CashViewModelTests
{
    private static async Task Close(CashViewModel page, decimal counted)
    {
        await Press(page, page.StartClosingCommand);
        page.OtherAmountText = counted.ToString();
        await Press(page, page.CloseShiftCommand);
    }

    [Fact]
    public Task Cash_in_and_out_is_recorded_and_corrected() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<CashViewModel>();
        var expected = page.Shift!.Shift.Expected;
        Assert.Contains("Type the amount", await Refused(page, page.RecordCashCommand));
        page.SelectedCashType = page.CashTypes.First(t => t.Type == Domain.Sales.CashMovementType.Expense);
        page.CashAmountText = "500";
        page.CashReason = "Tea for staff";
        await Press(page, page.RecordCashCommand);
        Assert.Equal(expected - 500, page.Shift!.Shift.Expected);
        page.SelectedMovement = page.Movements.First(m => m.CanCorrect && m.Item.Amount == 500);
        Assert.Contains("Say why", await Refused(page, page.CorrectCommand));
        page.CorrectionReason = "Typed twice";
        await Press(page, page.CorrectCommand);
        Assert.Equal(expected, page.Shift!.Shift.Expected);
    });

    [Fact]
    public Task The_shift_is_closed_printed_and_a_new_one_opened() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<CashViewModel>();
        var expected = page.Shift!.Shift.Expected;
        Assert.Equal(18_500m, expected); // 10,000 to start and two cash sales
        await Press(page, page.StartClosingCommand);
        await Press(page, page.CancelClosingCommand);
        Assert.False(page.IsClosing);
        await Close(page, expected);
        Assert.NotNull(page.ClosedReport);
        Outside.InWindow = window => Outside.Click(window, "Print");
        await Press(page, page.PrintReportCommand);
        Assert.Single(Outside.Printed);
        await Press(page, page.DoneWithClosedCommand);
        Assert.Null(page.ClosedReport);

        page.OtherAmountText = "";
        Outside.Answer = false;
        await Press(page, page.OpenShiftCommand); // "open with an empty drawer?" - no
        Assert.Null(page.Shift);
        Outside.Answer = true;
        await Press(page, page.UseSuggestedCommand);
        await Press(page, page.OpenShiftCommand);
        Assert.NotNull(page.Shift);

        await Press(page, page.ShowReportsCommand);
        Assert.Contains("2 shifts", page.ReportSummary);
        page.SelectedShift = page.ReportShifts[0];
        await Press(page, page.PrintSelectedShiftCommand);
        Assert.Equal(2, Outside.Printed.Count);
        page.ReportFrom = null;
        Assert.Contains("first and last day", await Refused(page, page.ShowReportsCommand));
    });

    [Fact]
    public Task The_drawer_is_handed_over_to_the_next_cashier() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<CashViewModel>();
        await Press(page, page.StartClosingCommand);
        page.OtherAmountText = "18500";
        Assert.Contains("next cashier", await Refused(page, page.HandOverCommand));
        (page.IncomingUsername, page.IncomingPassword) = (Cashier, Shop.Password);
        await Press(page, page.HandOverCommand);
        Assert.Equal("Mock Cashier", page.Shift!.Shift.Cashier);
    });

    [Fact]
    public Task A_cashiers_missing_cash_needs_the_manager() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<CashViewModel>();
        await Close(page, 18_500);
        await shop.SignInAsync(Cashier);
        page = await shop.OpenAsync<CashViewModel>();
        page.OtherAmountText = "20000";
        await Refused(page, page.OpenShiftCommand); // not what the last shift left
        page.CountNotes = "Owner added change";
        await Press(page, page.OpenShiftCommand);
        await Press(page, page.StartClosingCommand);
        page.OtherAmountText = "10000";
        Assert.Contains("10,000 short", await Refused(page, page.CloseShiftCommand));
        page.CountNotes = "Cannot explain";
        await Press(page, page.CloseShiftCommand);
        Assert.True(page.IsApprovalOpen);
        await Press(page, page.CancelApprovalCommand);
        Assert.False(page.IsApprovalOpen);
        await Press(page, page.CloseShiftCommand);
        Assert.Contains("username and password", await Refused(page, page.ApproveCommand));
        (page.ManagerUsername, page.ManagerPassword, page.ApprovalReason) = (Manager, Shop.Password, "Counted together");
        await Press(page, page.ApproveCommand);
        Assert.Equal(-10_000m, page.ClosedReport!.Shift.Difference);
    });

    [Fact]
    public Task A_computer_becomes_the_counter() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<CashViewModel>();
        await Press(page, page.BecomeCounterCommand);
        Assert.Contains("This computer is now", page.StatusMessage);
    });
}
