using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Employees;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Employees;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;
using Microsoft.EntityFrameworkCore;
using static Apex.SolePOS.IntegrationTests.SalesTests;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// Staff end to end: registering, attendance and leave, the salesperson on a bill, commission earned and taken back,
/// targets, salaries and commission in the accounts exactly once, the reports, and who may see what.
/// </summary>
public sealed class EmployeeTests
{
    private static readonly DateOnly Today = new(2026, 12, 13); // TestHost clock, Pakistan time
    private static readonly DateOnly December = new(2026, 12, 1);
    private const string Cash = SystemPaymentMethods.Cash;

    private static EmployeeService Staff(TestHost host) => host.Get<EmployeeService>();

    private static PayrollService Payroll(TestHost host) => host.Get<PayrollService>();

    private static async Task<EmployeeInput> PersonAsync(TestHost host, string code, string name, decimal salary = 31_000m, Guid? rule = null, decimal target = 0)
    {
        var desk = await Staff(host).GetDeskAsync();
        return new EmployeeInput(null, code, name, "0300-1234567", "Salesman", December, desk.BranchId, EmploymentStatus.Permanent, target, null)
        {
            MonthlySalary = salary, SetsCommission = true, CommissionRuleId = rule,
        };
    }

    private static async Task<Guid> HireAsync(TestHost host, string code, string name, decimal salary = 31_000m, Guid? rule = null, decimal target = 0) =>
        await Staff(host).SaveAsync(await PersonAsync(host, code, name, salary, rule, target));

    private static Task<Guid> RuleAsync(TestHost host, string name, CommissionBasis basis, decimal rate, decimal bonus = 0, params (Guid, CommissionBasis, decimal)[] categories) =>
        Payroll(host).SaveRuleAsync(new CommissionRuleInput(null, name, basis, rate, bonus, categories));

    private static Task<SaleResult> SellAsync(Till till, Guid? salesperson, int quantity, decimal discount = 0, string sku = "1056-BLK-36") =>
        till.Sales.CompleteAsync(Bill(Line(till, sku, quantity)) with
        {
            BillDiscount = discount, SalespersonId = salesperson, Payments = [Pay(till, Cash, (quantity * Retail) - discount)],
        });

    private static async Task<ReturnResult> ReturnAsync(Till till, Guid saleId, int quantity)
    {
        var returns = till.Host.Get<ReturnService>();
        var line = (await returns.GetSaleAsync(saleId)).Lines[0].SaleLineId;
        return await returns.ReturnAsync(new ReturnRequest(Guid.CreateVersion7(), saleId, [new ReturnLineInput(line, quantity, ReturnCondition.Resellable, "Too small")],
            till.Method(Cash), null, null, null));
    }

    private static async Task<PayRow> RowAsync(TestHost host, Guid employee, DateOnly? month = null) =>
        (await Payroll(host).GetMonthAsync(month ?? December)).Rows.Single(r => r.EmployeeId == employee);

    private static async Task<PayMoney> MoneyAsync(TestHost host, string name)
    {
        var option = (await Payroll(host).GetMonthAsync(December)).PaymentOptions.Single(o => o.Name == name);
        return new PayMoney(option.MethodId, option.CashSource, option.RequiresReference ? "TT-1" : null);
    }

    private static async Task<string> ApproveAsync(TestHost host, Guid employee, DateOnly? month = null, PayMoney? money = null) =>
        await Payroll(host).ApproveCommissionAsync(new CommissionApprovalRequest(employee, month ?? December, (await RowAsync(host, employee, month)).CommissionDue, null, Guid.CreateVersion7(), money));

    private static async Task SignInAsAsync(TestHost host, string role, string username)
    {
        Guid roleId;
        await using (var db = host.CreateDbContext())
        {
            roleId = (await db.Roles.SingleAsync(r => r.Name == role)).Id;
        }

        await host.CreateAndSignInAsync(username, roleId);
    }

    private static async Task BooksAgreeAsync(TestHost host)
    {
        var checks = await host.Get<PeriodService>().CheckAsync();
        Assert.True(checks.All(c => c.IsOk), string.Join("; ", checks.Where(c => !c.IsOk).Select(c => $"{c.Name}: {c.Detail}")));
        await AssertStockAgreesAsync(host);
    }

    private static object? Cell(ReportTable table, string employee, string column) =>
        table.Rows.Single(r => r.Contains(employee))[table.Columns.Select(c => c.Name).ToList().IndexOf(column)];

    // ------------------------------------------------------------------ staff

    [Fact]
    public async Task An_employee_is_registered_linked_to_an_account_changed_leaves_and_comes_back()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var staff = Staff(host);
        Assert.Equal("E-001", await staff.SuggestCodeAsync());
        var rule = await RuleAsync(host, "Sales 2%", CommissionBasis.PercentOfSales, 2);
        var user = (await staff.GetUserOptionsAsync(null))[0];

        var id = await staff.SaveAsync(await PersonAsync(host, "E-001", "Bilal Ahmed", rule: rule, target: 200_000m) with { UserId = user.Id });

        var saved = Assert.Single(await staff.GetListAsync("bilal"));
        Assert.Equal(("E-001", "Bilal Ahmed", "Salesman", December, EmploymentStatus.Permanent, true), (saved.Code, saved.FullName, saved.Designation, saved.JoinedOn, saved.Status, saved.IsActive));
        Assert.Equal((31_000m, rule, "Sales 2%", 200_000m, user.Id), (saved.MonthlySalary, saved.CommissionRuleId, saved.CommissionRule, saved.MonthlyTarget, saved.UserId));
        Assert.Equal("E-002", await staff.SuggestCodeAsync());
        Assert.DoesNotContain(await staff.GetUserOptionsAsync(null), u => u.Id == user.Id); // one account, one employee

        var twice = await Assert.ThrowsAsync<AppValidationException>(async () => await staff.SaveAsync(await PersonAsync(host, "e-001", "Somebody Else")));
        Assert.Contains("already used", twice.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<AppValidationException>(async () => await staff.SaveAsync(await PersonAsync(host, "E-002", "Somebody Else") with { UserId = user.Id }));

        await Assert.ThrowsAsync<AppValidationException>(() => staff.DeactivateAsync(id, Today.AddDays(1)));
        await staff.DeactivateAsync(id, Today);
        Assert.Empty(await staff.GetListAsync());
        Assert.Equal(Today, Assert.Single(await staff.GetListAsync(includeLeft: true)).LeftOn);
        await staff.ActivateAsync(id);
        Assert.True(Assert.Single(await staff.GetListAsync()).IsActive);

        await using var db = host.CreateDbContext();
        var log = await db.AuditLogs.Where(a => a.EntityId == id.ToString()).ToListAsync();
        string[] expected = [AuditActions.EmployeeCreated, AuditActions.EmployeeLeft, AuditActions.EmployeeReturned, AuditActions.EmployeeSalaryChanged];
        Assert.Equal(expected.Order(StringComparer.Ordinal), log.Select(a => a.Action).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(log, a => a.Details!.Contains("31", StringComparison.Ordinal)); // no salary figures in the log
    }

    [Fact]
    public async Task Each_role_sees_and_does_only_its_part_and_salaries_stay_hidden()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var id = await HireAsync(host, "E-001", "Bilal Ahmed");
        var person = await PersonAsync(host, "E-002", "Sana Khan");

        // The manager runs the staff, but never sees a salary.
        await SignInAsAsync(host, SystemRoles.Manager, "manager");
        var seen = Assert.Single(await Staff(host).GetListAsync());
        Assert.Equal((null, null), (seen.MonthlySalary, seen.CommissionRule));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Staff(host).SaveAsync(person));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Staff(host).SaveAsync(person with { MonthlySalary = null }));
        await Staff(host).SaveAsync(person with { MonthlySalary = null, SetsCommission = false, CommissionRuleId = null });
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Payroll(host).GetMonthAsync(December));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Payroll(host).GetRulesAsync());
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Payroll(host).GetCommissionAsync(id, December, Today));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => RuleAsync(host, "Mine", CommissionBasis.PercentOfSales, 50));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Payroll(host).RecordSalaryAsync(new SalaryRequest(id, December, 0, 0, null, Guid.CreateVersion7())));
        foreach (var report in EmployeeReportService.Catalog.Where(r => r.NeedsSalaries))
        {
            await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<EmployeeReportService>().RunAsync(report.Kind, December, Today));
        }

        var performance = await host.Get<EmployeeReportService>().RunAsync(EmployeeReportKind.Performance, December, Today);
        Assert.DoesNotContain(performance.Columns, c => c.Name == "Commission");

        // The accountant pays, but does not change the staff.
        await SignInAsOwnerAsync(host);
        await SignInAsAsync(host, SystemRoles.Accountant, "accountant");
        Assert.Equal(31_000m, (await RowAsync(host, id)).BasicSalary);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Staff(host).SaveAsync(person with { Code = "E-003" }));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Staff(host).SetTargetAsync(id, December, 1_000m));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Staff(host).DeactivateAsync(id, Today));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Staff(host).AddLeaveAsync(id, Today, Today, LeaveKind.Sick, null));

        // The auditor looks; the cashier sees nothing of it.
        await SignInAsOwnerAsync(host);
        await SignInAsAsync(host, SystemRoles.Auditor, "auditor");
        Assert.Equal(2, (await Staff(host).GetListAsync()).Count);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Payroll(host).CorrectCommissionAsync(id, 100, "Test"));
        await SignInAsOwnerAsync(host);
        await SignInAsCashierAsync(host);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Staff(host).GetListAsync());
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Staff(host).GetTargetsAsync(December));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<EmployeeReportService>().RunAsync(EmployeeReportKind.Sales, December, Today));
    }

    // ------------------------------------------------------------------ attendance

    [Fact]
    public async Task Attendance_and_leave_are_kept_and_suggest_the_salary()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var staff = Staff(host);
        var id = await HireAsync(host, "E-001", "Bilal Ahmed"); // 31,000 in a month of 31 days: 1,000 a day
        var branch = (await staff.GetDeskAsync()).BranchId;

        Assert.Equal(1, await staff.SaveSheetAsync(branch, December, [new AttendanceInput(id, AttendanceStatus.Present, new TimeOnly(10, 0), new TimeOnly(21, 30), null)]));
        Assert.Equal(0, await staff.SaveSheetAsync(branch, December, [new AttendanceInput(id, AttendanceStatus.Present, new TimeOnly(10, 0), new TimeOnly(21, 30), null)]));
        await staff.SaveSheetAsync(branch, December.AddDays(1), [new AttendanceInput(id, AttendanceStatus.Absent, null, null, "No call")]);
        await staff.SaveSheetAsync(branch, December.AddDays(2), [new AttendanceInput(id, AttendanceStatus.HalfDay, null, null, null)]);
        await staff.AddLeaveAsync(id, December.AddDays(3), December.AddDays(4), LeaveKind.Sick, "Fever");
        await staff.AddLeaveAsync(id, December.AddDays(5), December.AddDays(6), LeaveKind.Unpaid, null);
        await Assert.ThrowsAsync<AppValidationException>(() => staff.AddLeaveAsync(id, December.AddDays(6), December.AddDays(8), LeaveKind.Casual, null)); // overlaps
        await Assert.ThrowsAsync<AppValidationException>(() => staff.SaveSheetAsync(branch, Today.AddDays(1), [new AttendanceInput(id, AttendanceStatus.Present, null, null, null)]));
        await Assert.ThrowsAsync<AppValidationException>(() =>
            staff.SaveSheetAsync(branch, Today, [new AttendanceInput(id, AttendanceStatus.Present, new TimeOnly(21, 0), new TimeOnly(9, 0), null)]));

        var first = Assert.Single((await staff.GetSheetAsync(branch, December)).Rows);
        Assert.Equal((AttendanceStatus.Present, new TimeOnly(10, 0), new TimeOnly(21, 30)), (first.Status, first.CheckIn, first.CheckOut));
        Assert.Equal("Sick leave", Assert.Single((await staff.GetSheetAsync(branch, December.AddDays(3))).Rows).Leave);

        // Absent 1 + half 0.5 + unpaid leave 2 = 3.5 days.
        var row = await RowAsync(host, id);
        Assert.Equal((3.5m, 3_500m, 27_500m), (row.DaysOff, row.SuggestedDeduction, row.SuggestedSalary));
        var report = await host.Get<EmployeeReportService>().RunAsync(EmployeeReportKind.Attendance, December, Today);
        Assert.Equal((1, 1, 1, 2, 2, "30%"), (Cell(report, "Bilal Ahmed", "Present"), Cell(report, "Bilal Ahmed", "Half days"), Cell(report, "Bilal Ahmed", "Absent"),
            Cell(report, "Bilal Ahmed", "Paid leave"), Cell(report, "Bilal Ahmed", "Unpaid leave"), Cell(report, "Bilal Ahmed", "Attendance")));

        await staff.CancelLeaveAsync((await staff.GetLeavesAsync(branch, December)).Single(l => l.Kind == LeaveKind.Unpaid).Id);
        Assert.Equal(1.5m, (await RowAsync(host, id)).DaysOff);

        // A mark can be taken off again.
        await staff.SaveSheetAsync(branch, December.AddDays(1), [new AttendanceInput(id, null, null, null, null)]);
        Assert.Equal(0.5m, (await RowAsync(host, id)).DaysOff);
    }

    // ------------------------------------------------------------------ commission

    [Fact]
    public async Task A_sale_earns_commission_for_the_chosen_salesperson_and_a_return_takes_it_back()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var bilal = await HireAsync(host, "E-001", "Bilal Ahmed", rule: await RuleAsync(host, "Sales 2%", CommissionBasis.PercentOfSales, 2));
        var sana = await HireAsync(host, "E-002", "Sana Khan", rule: await RuleAsync(host, "Rs 50 a pair", CommissionBasis.FixedPerPiece, 50));
        Assert.Equal(["Bilal Ahmed (E-001)", "Sana Khan (E-002)"], (await till.Sales.GetTillAsync()).Salespeople.Select(p => p.Name));

        var sale = await SellAsync(till, bilal, 3, discount: 1_000m); // 12,500 after the discount
        await SellAsync(till, sana, 2, discount: 900m);
        await SellAsync(till, null, 1);

        Assert.Equal((250m, 100m), ((await RowAsync(host, bilal)).CommissionDue, (await RowAsync(host, sana)).CommissionDue));
        Assert.Equal("Bilal Ahmed", (await till.Sales.GetSaleAsync(sale.SaleId)).Salesperson);

        // A changed rule counts for later sales only, and a return takes back what was earned, to the paisa.
        await ChangeRateAsync(host, "Sales 2%", 10);
        await ReturnAsync(till, sale.SaleId, 1);
        Assert.Equal(166.67m, (await RowAsync(host, bilal)).CommissionDue);
        await ReturnAsync(till, sale.SaleId, 2);
        Assert.Equal(0m, (await RowAsync(host, bilal)).CommissionDue);

        var report = await host.Get<EmployeeReportService>().RunAsync(EmployeeReportKind.Sales, December, Today);
        Assert.Equal((1, 3, 12_500m, 3, 12_500m, 0m), (Cell(report, "Bilal Ahmed", "Bills"), Cell(report, "Bilal Ahmed", "Pieces"), Cell(report, "Bilal Ahmed", "Sold"),
            Cell(report, "Bilal Ahmed", "Pieces back"), Cell(report, "Bilal Ahmed", "Returned"), Cell(report, "Bilal Ahmed", "Sales kept")));
        Assert.Equal((8_100m, 4_500m), (Cell(report, "Sana Khan", "Sales kept"), Cell(report, "No salesperson chosen", "Sales kept")));
        Assert.Equal(12_600m, report.Totals![7]);
        await BooksAgreeAsync(host);
    }

    private static async Task ChangeRateAsync(TestHost host, string name, decimal rate)
    {
        var rule = (await Payroll(host).GetRulesAsync()).Single(r => r.Name == name);
        await Payroll(host).SaveRuleAsync(new CommissionRuleInput(rule.Id, rule.Name, rule.Basis, rate, rule.TargetBonus, [.. rule.Categories.Select(c => (c.CategoryId, c.Basis, c.Rate))]));
    }

    [Fact]
    public async Task A_category_can_have_its_own_rate()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var products = host.Get<ProductService>();
        var heels = (await products.GetDetailsAsync(till.Shop.Heel)).CategoryId;
        var other = (await Payroll(host).GetCategoriesAsync()).First(c => c.Id != heels);
        var bag = await products.CreateAsync(new ProductInput("2001", "Other Article", other.Id, 1_000m, 3_000m), new VariantPlan(SizeSystem.EU, ["Red"], ["37"]));
        var variant = Assert.Single((await products.GetDetailsAsync(bag)).Variants).Id;
        await host.Get<StockService>().PostOpeningStockAsync(new OpeningStockRequest(bag, till.Shop.Warehouse, [new OpeningStockLine(variant, 5)]));
        var rule = await RuleAsync(host, "Mixed", CommissionBasis.PercentOfSales, 1, 0, (heels, CommissionBasis.FixedPerPiece, 75m));
        var bilal = await HireAsync(host, "E-001", "Bilal Ahmed", rule: rule);

        await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 2), new SaleLineInput(variant, 1, 3_000m, 0)) with { SalespersonId = bilal, Payments = [Pay(till, Cash, 12_000m)] });

        Assert.Equal(180m, (await RowAsync(host, bilal)).CommissionDue); // 2 x 75 + 1% of 3,000
        var line = Assert.Single(await Payroll(host).GetCommissionAsync(bilal, December, Today));
        Assert.Equal((3, 12_000m, 180m), (line.Pieces, line.Sales, line.Commission));
        await Assert.ThrowsAsync<AppValidationException>(() => Payroll(host).SaveRuleAsync(
            new CommissionRuleInput(rule, "Mixed", CommissionBasis.PercentOfSales, 1, 0, [], IsActive: false))); // still used
        await Assert.ThrowsAsync<AppValidationException>(() => RuleAsync(host, "mixed", CommissionBasis.PercentOfSales, 1)); // same name
        await Assert.ThrowsAsync<AppValidationException>(() => RuleAsync(host, "Too much", CommissionBasis.PercentOfSales, 101));
    }

    [Fact]
    public async Task Only_staff_of_the_shop_can_be_salesperson_and_held_and_exchanged_bills_keep_theirs()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var rule = await RuleAsync(host, "Sales 2%", CommissionBasis.PercentOfSales, 2);
        var bilal = await HireAsync(host, "E-001", "Bilal Ahmed", rule: rule);
        var gone = await HireAsync(host, "E-002", "Gone Person");
        await Staff(host).DeactivateAsync(gone, Today);
        await Assert.ThrowsAsync<AppValidationException>(() => SellAsync(till, gone, 1));
        await Assert.ThrowsAsync<AppValidationException>(() => SellAsync(till, Guid.CreateVersion7(), 1));

        await till.Sales.HoldAsync(new HoldRequest([new HeldLine(till.Variant("1056-BLK-36"), 1, Retail, 0)], 0, null, SalePriceLevel.Retail, "Wait") { SalespersonId = bilal });
        var held = Assert.Single(await till.Sales.GetHeldAsync());
        Assert.Equal(bilal, (await till.Sales.ResumeAsync(held.Id)).SalespersonId);

        // An exchange takes the commission of the old pair back and earns it again for the new one.
        var sale = await SellAsync(till, bilal, 1);
        var returns = host.Get<ReturnService>();
        var line = (await returns.GetSaleAsync(sale.SaleId)).Lines[0].SaleLineId;
        await returns.ExchangeAsync(new ExchangeRequest(Guid.CreateVersion7(), sale.SaleId, [new ReturnLineInput(line, 1, ReturnCondition.Resellable, "Too small")],
            Bill(Line(till, "1056-BLK-37", 1)), null, null, null));
        await using var db = host.CreateDbContext();
        Assert.Equal([-90m, 90m, 90m], (await db.CommissionTransactions.ToListAsync()).Select(c => c.CommissionAmount).Order());
        Assert.Equal((3, 90m), (await db.CommissionTransactions.CountAsync(), (await RowAsync(host, bilal)).CommissionDue));
        Assert.True(await db.Sales.AllAsync(s => s.SalespersonEmployeeId == bilal));
    }

    // ------------------------------------------------------------------ targets

    [Fact]
    public async Task A_reached_target_gives_its_bonus_once_the_month_is_over()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var rule = await RuleAsync(host, "Bonus only", CommissionBasis.PercentOfSales, 0, bonus: 1_500m);
        var bilal = await HireAsync(host, "E-001", "Bilal Ahmed", rule: rule, target: 9_000m);
        var sana = await HireAsync(host, "E-002", "Sana Khan", rule: rule, target: 9_000m);
        await SellAsync(till, bilal, 2);
        await SellAsync(till, sana, 1);

        var targets = await Staff(host).GetTargetsAsync(December);
        Assert.Equal((100m, true), (targets.Single(t => t.EmployeeId == bilal).Percent, targets.Single(t => t.EmployeeId == bilal).IsReached));
        Assert.Equal((50m, false), (targets.Single(t => t.EmployeeId == sana).Percent, targets.Single(t => t.EmployeeId == sana).IsReached));
        Assert.Equal(0m, (await RowAsync(host, bilal)).CommissionDue); // the month still runs

        host.Clock.Advance(TimeSpan.FromDays(20)); // 2 January 2027
        Assert.Equal((1_500m, 1_500m), ((await RowAsync(host, bilal)).CommissionDue, (await RowAsync(host, bilal)).BonusDue));
        Assert.Equal(0m, (await RowAsync(host, sana)).CommissionDue);
        await Assert.ThrowsAsync<AppValidationException>(() => Staff(host).SetTargetAsync(sana, December, 1_000m)); // finished
        await Staff(host).SetTargetAsync(sana, new DateOnly(2027, 2, 1), 20_000m);
        Assert.Equal((9_000m, 20_000m), ((await Staff(host).GetTargetsAsync(new DateOnly(2027, 1, 1))).Single(t => t.EmployeeId == sana).Target,
            (await Staff(host).GetTargetsAsync(new DateOnly(2027, 3, 1))).Single(t => t.EmployeeId == sana).Target));

        await ApproveAsync(host, bilal);
        Assert.Equal(0m, (await RowAsync(host, bilal)).CommissionDue);
        Assert.Equal(0m, (await RowAsync(host, bilal, new DateOnly(2027, 1, 1))).CommissionDue); // not given twice
        Assert.Equal(1_500m, await AccountAsync(host, SystemAccounts.EmployeeCommission));
        await using (var db = host.CreateDbContext())
        {
            // It counts in December, the month it was earned in.
            Assert.Equal(new DateOnly(2026, 12, 31), (await db.Expenses.SingleAsync()).ExpenseDate);
        }

        // Taking the approval back makes the bonus payable again.
        await Payroll(host).TakeBackAsync(new TakeBackRequest(Assert.Single((await RowAsync(host, bilal)).Commissions).Id, "Wrong month", Guid.CreateVersion7()));
        Assert.Equal(1_500m, (await RowAsync(host, bilal)).CommissionDue);
        Assert.Equal(0m, await AccountAsync(host, SystemAccounts.EmployeeCommission));
        await BooksAgreeAsync(host);
    }

    // ------------------------------------------------------------------ money

    [Fact]
    public async Task Commission_is_approved_and_paid_once_and_later_returns_lower_the_next_approval()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var bilal = await HireAsync(host, "E-001", "Bilal Ahmed", rule: await RuleAsync(host, "Sales 2%", CommissionBasis.PercentOfSales, 2));
        var sale = await SellAsync(till, bilal, 2); // earns 180
        var request = new CommissionApprovalRequest(bilal, December, 180m, null, Guid.CreateVersion7());

        await Assert.ThrowsAsync<AppValidationException>(() => Payroll(host).ApproveCommissionAsync(request with { ExpectedAmount = 200m }));
        var done = await Payroll(host).ApproveCommissionAsync(request);
        Assert.Equal(done, await Payroll(host).ApproveCommissionAsync(request)); // a double click
        await Assert.ThrowsAsync<AppValidationException>(() => Payroll(host).ApproveCommissionAsync(request with { IdempotencyKey = Guid.CreateVersion7() }));
        Assert.Equal((180m, -180m), (await AccountAsync(host, SystemAccounts.EmployeeCommission), await AccountAsync(host, SystemAccounts.ExpensesPayable)));

        var approved = Assert.Single((await RowAsync(host, bilal)).Commissions);
        Assert.Equal((PayState.Unpaid, 180m), (approved.State, approved.Amount));
        var pay = new PayOutRequest(approved.Id, Today, await MoneyAsync(host, SystemPaymentMethods.BankTransfer), Guid.CreateVersion7());
        await Payroll(host).PayAsync(pay);
        await Payroll(host).PayAsync(pay);
        await Assert.ThrowsAsync<AppValidationException>(() => Payroll(host).PayAsync(pay with { IdempotencyKey = Guid.CreateVersion7() }));
        Assert.Equal((180m, 0m), (await AccountAsync(host, SystemAccounts.EmployeeCommission), await AccountAsync(host, SystemAccounts.ExpensesPayable)));
        Assert.Equal(PayState.Paid, Assert.Single((await RowAsync(host, bilal)).Commissions).State);

        // Paid already, then one pair comes back: it is taken off the next commission.
        await ReturnAsync(till, sale.SaleId, 1);
        Assert.Equal(-90m, (await RowAsync(host, bilal)).CommissionDue);
        await Assert.ThrowsAsync<AppValidationException>(() => ApproveAsync(host, bilal));
        await SellAsync(till, bilal, 3);
        await ApproveAsync(host, bilal); // 270 - 90
        Assert.Equal(360m, await AccountAsync(host, SystemAccounts.EmployeeCommission));

        var reports = host.Get<EmployeeReportService>();
        var payable = await reports.RunAsync(EmployeeReportKind.CommissionPayable, December, Today);
        Assert.Equal((360m, 360m, 0m, 180m, 180m), (Cell(payable, "Bilal Ahmed", "Earned"), Cell(payable, "Bilal Ahmed", "Approved"), Cell(payable, "Bilal Ahmed", "To approve"),
            Cell(payable, "Bilal Ahmed", "Approved, not paid"), Cell(payable, "Bilal Ahmed", "Still to pay")));
        Assert.Equal(180m, (await reports.RunAsync(EmployeeReportKind.CommissionPaid, December, Today)).Totals![7]);
        await BooksAgreeAsync(host);
    }

    [Fact]
    public async Task A_salary_is_recorded_once_for_a_month_and_can_be_taken_back_and_done_again()
    {
        await using var host = await TestHost.CreateAsync();
        await TillAsync(host);
        var bilal = await HireAsync(host, "E-001", "Bilal Ahmed");
        var unpaid = await HireAsync(host, "E-002", "No Salary", salary: 0);
        var request = new SalaryRequest(bilal, Today, 2_000m, 1_000m, "Overtime", Guid.CreateVersion7(), await MoneyAsync(host, SystemPaymentMethods.BankTransfer));

        await Assert.ThrowsAsync<AppValidationException>(() => Payroll(host).RecordSalaryAsync(request with { EmployeeId = unpaid }));
        await Assert.ThrowsAsync<AppValidationException>(() => Payroll(host).RecordSalaryAsync(request with { Deductions = 40_000m }));
        await Assert.ThrowsAsync<AppValidationException>(() => Payroll(host).RecordSalaryAsync(request with { Month = new DateOnly(2027, 1, 1) }));
        var done = await Payroll(host).RecordSalaryAsync(request);
        Assert.Equal(done, await Payroll(host).RecordSalaryAsync(request));
        await Assert.ThrowsAsync<AppValidationException>(() => Payroll(host).RecordSalaryAsync(request with { IdempotencyKey = Guid.CreateVersion7() }));
        Assert.Equal(32_000m, await AccountAsync(host, SystemAccounts.EmployeeSalaries));

        var paid = (await RowAsync(host, bilal)).Salary!;
        await Assert.ThrowsAsync<AppValidationException>(() => Payroll(host).TakeBackAsync(new TakeBackRequest(paid.Id, " ", Guid.CreateVersion7())));
        await Payroll(host).TakeBackAsync(new TakeBackRequest(paid.Id, "Wrong amount", Guid.CreateVersion7()));
        Assert.Null((await RowAsync(host, bilal)).Salary);
        Assert.Equal(0m, await AccountAsync(host, SystemAccounts.EmployeeSalaries));
        await Assert.ThrowsAsync<AppValidationException>(() => Payroll(host).TakeBackAsync(new TakeBackRequest(paid.Id, "Again", Guid.CreateVersion7())));

        await Payroll(host).RecordSalaryAsync(request with { IdempotencyKey = Guid.CreateVersion7(), Money = null });
        var report = await host.Get<EmployeeReportService>().RunAsync(EmployeeReportKind.Salaries, December, Today);
        Assert.Equal(3, report.Rows.Count); // the first, its reversal, and the right one
        Assert.Equal(await AccountAsync(host, SystemAccounts.EmployeeSalaries), report.Totals![7]);
        await BooksAgreeAsync(host);
    }

    [Fact]
    public async Task A_salary_reversed_on_the_expenses_page_is_open_again_on_the_employees_page()
    {
        await using var host = await TestHost.CreateAsync();
        await TillAsync(host);
        var bilal = await HireAsync(host, "E-001", "Bilal Ahmed");
        await Payroll(host).RecordSalaryAsync(new SalaryRequest(bilal, December, 0, 0, null, Guid.CreateVersion7()));
        Guid expense;
        await using (var db = host.CreateDbContext())
        {
            expense = (await db.Expenses.SingleAsync()).Id;
        }

        await host.Get<ExpenseService>().ReverseAsync(new ReverseExpenseRequest(expense, "Wrong person", Guid.CreateVersion7()));

        Assert.Null((await RowAsync(host, bilal)).Salary);
        Assert.Equal(0m, await AccountAsync(host, SystemAccounts.EmployeeSalaries));
        await Payroll(host).RecordSalaryAsync(new SalaryRequest(bilal, December, 0, 0, null, Guid.CreateVersion7()));
        Assert.Equal(31_000m, await AccountAsync(host, SystemAccounts.EmployeeSalaries));
        await BooksAgreeAsync(host);
    }

    [Fact]
    public async Task Two_approvals_at_the_same_moment_pay_the_commission_once()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var bilal = await HireAsync(host, "E-001", "Bilal Ahmed", rule: await RuleAsync(host, "Sales 2%", CommissionBasis.PercentOfSales, 2));
        await SellAsync(till, bilal, 2);

        async Task<bool> TryAsync()
        {
            try
            {
                await Payroll(host).ApproveCommissionAsync(new CommissionApprovalRequest(bilal, December, 180m, null, Guid.CreateVersion7()));
                return true;
            }
            catch (AppValidationException)
            {
                return false;
            }
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(TryAsync)));

        Assert.Single(results, r => r);
        Assert.Equal(180m, await AccountAsync(host, SystemAccounts.EmployeeCommission));
        Assert.Equal(0m, (await RowAsync(host, bilal)).CommissionDue);
    }

    [Fact]
    public async Task A_correction_needs_a_reason_and_is_part_of_the_next_approval()
    {
        await using var host = await TestHost.CreateAsync();
        await TillAsync(host);
        var bilal = await HireAsync(host, "E-001", "Bilal Ahmed");
        await Assert.ThrowsAsync<AppValidationException>(() => Payroll(host).CorrectCommissionAsync(bilal, 500m, " "));
        await Assert.ThrowsAsync<AppValidationException>(() => Payroll(host).CorrectCommissionAsync(bilal, 0m, "Nothing"));
        await Payroll(host).CorrectCommissionAsync(bilal, 500m, "Sale under the wrong name");
        await Assert.ThrowsAsync<AppValidationException>(() => Payroll(host).CorrectCommissionAsync(bilal, 500m, "Sale under the wrong name"));
        await Payroll(host).CorrectCommissionAsync(bilal, -100m, "Too much");
        Assert.Equal(400m, (await RowAsync(host, bilal)).CommissionDue);
        await ApproveAsync(host, bilal);
        Assert.Equal(400m, await AccountAsync(host, SystemAccounts.EmployeeCommission));
    }

    [Fact]
    public async Task Commission_and_pay_records_can_never_be_changed_or_deleted()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var bilal = await HireAsync(host, "E-001", "Bilal Ahmed", rule: await RuleAsync(host, "Sales 2%", CommissionBasis.PercentOfSales, 2));
        await SellAsync(till, bilal, 2);
        await ApproveAsync(host, bilal);
        await using var db = host.CreateDbContext();
        foreach (var sql in new[]
                 {
                     "UPDATE CommissionTransactions SET CommissionAmount = 1", "DELETE FROM CommissionTransactions", "UPDATE EmployeePays SET Amount = 1", "DELETE FROM EmployeePays",
                 })
        {
            await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync(sql));
        }
    }

    [Fact]
    public async Task Every_report_runs_for_everybody_and_for_one_person_and_exports()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var bilal = await HireAsync(host, "E-001", "Bilal Ahmed", rule: await RuleAsync(host, "Sales 2%", CommissionBasis.PercentOfSales, 2), target: 18_000m);
        await HireAsync(host, "E-002", "Sana Khan");
        await SellAsync(till, bilal, 2);
        await ApproveAsync(host, bilal, money: await MoneyAsync(host, SystemPaymentMethods.BankTransfer));
        await Payroll(host).RecordSalaryAsync(new SalaryRequest(bilal, December, 0, 0, null, Guid.CreateVersion7()));

        var reports = host.Get<EmployeeReportService>();
        foreach (var info in EmployeeReportService.Catalog)
        {
            var all = await reports.RunAsync(info.Kind, December, new DateOnly(2026, 12, 31));
            var one = await reports.RunAsync(info.Kind, December, new DateOnly(2026, 12, 31), bilal);
            Assert.NotEmpty(all.Rows);
            Assert.Single(one.Rows);
            Assert.All(all.Rows, r => Assert.Equal(all.Columns.Count, r.Length));
            Assert.True(all.Totals is null || all.Totals.Length == all.Columns.Count);
            using var buffer = new MemoryStream();
            await reports.ExportAsync(info.Kind, December, Today, null, buffer);
            Assert.True(buffer.Length > 0);
        }

        var performance = await reports.RunAsync(EmployeeReportKind.Performance, December, new DateOnly(2026, 12, 31));
        Assert.Equal((1, 9_000m, 18_000m, "50%", 180m), (Cell(performance, "Bilal Ahmed", "Place"), Cell(performance, "Bilal Ahmed", "Sales kept"), Cell(performance, "Bilal Ahmed", "Target"),
            Cell(performance, "Bilal Ahmed", "Reached"), Cell(performance, "Bilal Ahmed", "Commission")));
        var targets = await reports.RunAsync(EmployeeReportKind.Targets, December, Today, bilal);
        Assert.Equal((9_000m, "Month still runs"), (Cell(targets, "Bilal Ahmed", "Still to sell"), Cell(targets, "Bilal Ahmed", "Result")));
    }
}
