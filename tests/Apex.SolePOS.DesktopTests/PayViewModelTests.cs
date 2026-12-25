using Apex.SolePOS.Application.Employees;
using Apex.SolePOS.Domain.Employees;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Salaries and commission.</summary>
public sealed class PayViewModelTests
{
    private static async Task Choose(PayViewModel page)
    {
        page.Selected = page.Rows.First(r => r.Row.FullName == "Sana Mock");
        await Ui.Settle();
    }

    [Fact]
    public Task A_salary_is_recorded_paid_and_taken_back() => Shop.Run(async shop =>
    {
        var page = await shop.OpenTabAsync<PayViewModel>();
        await Choose(page);
        page.AdditionsText = "some";
        await Refused(page, page.RecordSalaryCommand);
        (page.AdditionsText, page.DeductionsText) = ("1000", "500");
        page.Method = page.Methods.First(m => m.Value is null); // paid later
        await Press(page, page.RecordSalaryCommand);
        await Choose(page);
        var item = Assert.Single(page.Salary);
        await Refused(page, page.PayOutCommand, item);
        page.Method = page.Methods.First(m => m.Value is { RequiresReference: true });
        page.Reference = "MOCK-PAY-1";
        await Press(page, page.PayOutCommand, item);
        await Choose(page);
        item = page.Salary[0];
        await Press(page, page.AskTakeBackCommand, item);
        await Press(page, page.CancelTakeBackCommand);
        Assert.False(page.IsTakingBack);
        await Press(page, page.AskTakeBackCommand, item);
        await Refused(page, page.TakeBackCommand); // no reason
        page.TakeBackReason = "Wrong amount";
        await Press(page, page.TakeBackCommand);
        await Choose(page);
        Assert.True(page.CanRecordSalary);
    });

    [Fact]
    public Task Commission_is_corrected_and_approved() => Shop.Run(async shop =>
    {
        var rule = await shop.Get<IPayrollService>().SaveRuleAsync(new CommissionRuleInput(null, "Mock five percent", CommissionBasis.PercentOfSales, 5m, 0m, [], true));
        var employees = shop.Get<IEmployeeService>();
        var staff = await shop.OpenTabAsync<StaffViewModel>();
        staff.Selected = staff.Items[0];
        await Ui.Settle();
        await Press(staff, staff.EditCommand);
        staff.Rule = staff.Rules.First(r => r.Value is not null);
        await Press(staff, staff.SaveCommand);
        await shop.SellAsync("1002", salesperson: staff.Selected!.Item.Id);

        var page = await shop.OpenTabAsync<PayViewModel>();
        await Choose(page);
        Assert.Equal(250m, page.Selected!.Row.CommissionDue);
        await Refused(page, page.CorrectCommand);
        (page.CorrectionText, page.CorrectionReason) = ("50", "Helped at stock count");
        await Press(page, page.CorrectCommand);
        await Choose(page);
        Assert.Equal(300m, page.Selected!.Row.CommissionDue);
        page.Method = page.Methods.First(m => m.Value is null);
        await Press(page, page.ApproveCommand);
        await Choose(page);
        Assert.Equal(300m, Assert.Single(page.Commissions).Item.Amount);
        Assert.Equal(0m, page.Selected!.Row.CommissionDue);
    });
}
