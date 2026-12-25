using Apex.SolePOS.Domain.Employees;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Attendance and leave.</summary>
public sealed class AttendanceViewModelTests
{
    [Fact]
    public Task Attendance_is_marked_and_leave_recorded() => Shop.Run(async shop =>
    {
        var page = await shop.OpenTabAsync<AttendanceViewModel>();
        await Press(page, page.AllPresentCommand);
        await Press(page, page.SaveCommand);
        Assert.Contains("is saved", page.StatusMessage);
        page.Rows[0].CheckIn = "early";
        await Refused(page, page.SaveCommand);
        page.Rows[0].CheckIn = "10:00";
        await Press(page, page.SaveCommand);

        await Refused(page, page.AddLeaveCommand);
        page.LeavePerson = page.People[0];
        (page.LeaveFrom, page.LeaveTo, page.LeaveReason) = (shop.Today.AddDays(2), shop.Today.AddDays(3), "Family");
        await Press(page, page.AddLeaveCommand);
        await Press(page, page.CancelLeaveCommand, Assert.Single(page.Leaves));
        Assert.DoesNotContain(page.Leaves, l => l.CanCancel);
    });
}
