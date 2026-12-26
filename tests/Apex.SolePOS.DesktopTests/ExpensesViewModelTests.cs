using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Desktop.ViewModels;
using Apex.SolePOS.Domain.Identity;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Expenses: entering, paying, approving and correcting.</summary>
public sealed class ExpensesViewModelTests
{
    private static async Task Fill(ExpensesViewModel page, string amount, string text)
    {
        await Press(page, page.AddExpenseCommand);
        await Press(page, page.ClearFormCommand);
        page.AmountText = amount;
        page.SelectedCategory = page.Categories.First(c => c.Name.Contains("Electric", StringComparison.OrdinalIgnoreCase));
        page.Description = text;
    }

    private static async Task Select(ExpensesViewModel page, string text)
    {
        page.SearchText = text;
        await Press(page, page.SearchCommand);
        page.SelectedItem = page.Items.First(i => i.Item.Description == text);
        await Ui.Settle();
        Assert.Equal(text, page.Details!.Item.Description);
    }

    [Fact]
    public Task An_expense_is_entered_printed_copied_and_reversed() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<ExpensesViewModel>();
        await Press(page, page.AddExpenseCommand);
        Assert.Contains("amount in rupees", await Refused(page, page.SaveExpenseCommand));
        await Fill(page, "2500", "Mock electricity bill");
        Outside.File = shop.Picture("bill.png");
        await Press(page, page.AttachReceiptCommand);
        Assert.Equal("bill.jpg", page.ReceiptName); // photos are made smaller
        await Press(page, page.RemoveReceiptCommand);
        Assert.Null(page.ReceiptName);
        page.SelectedPayment = page.PaymentOptions.First(o => o.CashSource is null);
        page.Reference = "MOCK-1";
        await Press(page, page.SaveExpenseCommand);

        await Select(page, "Mock electricity bill");
        await Press(page, page.AddReceiptCommand);
        await Press(page, page.OpenReceiptCommand, Assert.Single(page.Receipts));
        Assert.Single(Outside.Started);
        Outside.InWindow = window => Outside.Click(window, "Print");
        await Press(page, page.PrintVoucherCommand);
        Assert.Single(Outside.Printed);
        await Press(page, page.CopyExpenseCommand);
        Assert.Equal("2500", page.AmountText);
        await Select(page, "Mock electricity bill");
        Assert.Contains("why", await Refused(page, page.ReverseExpenseCommand));
        page.ActionReason = "Entered twice";
        await Press(page, page.ReverseExpenseCommand);
        Assert.False(page.CanReverse);
    });

    [Fact]
    public Task A_bill_is_paid_later() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<ExpensesViewModel>();
        await Fill(page, "4000", "Mock gas bill");
        page.IsPaid = false;
        await Press(page, page.SaveExpenseCommand);
        await Press(page, page.ShowFilterCommand, nameof(ExpenseFilter.Unpaid));
        await Select(page, "Mock gas bill");
        Assert.True(page.CanPay);
        page.PayOption = page.PaymentOptions.First(o => o.CashSource is null);
        page.PayReference = "MOCK-2";
        await Press(page, page.PayExpenseCommand);
        Assert.False(page.CanPay);
    });

    [Fact]
    public Task A_cashiers_expense_waits_for_the_manager() => Shop.Run(async shop =>
    {
        await shop.LetCashierAsync(Permissions.AccountsCreateExpense);
        await shop.SignInAsync(Cashier);
        var page = await shop.OpenAsync<ExpensesViewModel>();
        await Fill(page, "9000", "Approved at once");
        page.SelectedPayment = page.PaymentOptions.First(o => o.CashSource is null);
        page.Reference = "MOCK-5";
        await Press(page, page.SaveExpenseCommand);
        Assert.True(page.IsApprovalOpen);
        await Press(page, page.CancelApprovalCommand);
        await Press(page, page.SaveExpenseCommand);
        Assert.Contains("username and password", await Refused(page, page.ApproveCommand));
        (page.ManagerUsername, page.ManagerPassword) = (Owner, Shop.Password);
        await Press(page, page.ApproveCommand);
        Assert.False(page.IsApprovalOpen);
        foreach (var text in new[] { "First waiting", "Second waiting" })
        {
            await Fill(page, "9000", text);
            page.SelectedPayment = page.PaymentOptions.First(o => o.CashSource is null);
            page.Reference = "MOCK-" + text;
            await Press(page, page.SaveExpenseCommand);
            await Press(page, page.SendForApprovalCommand);
        }

        await shop.SignInAsync(Owner);
        page = await shop.OpenAsync<ExpensesViewModel>();
        await Select(page, "First waiting");
        await Press(page, page.ApproveExpenseCommand);
        await Select(page, "Second waiting");
        await Refused(page, page.RejectExpenseCommand);
        page.ActionReason = "Not needed";
        await Press(page, page.RejectExpenseCommand);
    });

    [Fact]
    public Task Regular_expenses_are_entered_or_skipped_when_due() => Shop.Run(async shop =>
    {
        var setup = shop.Get<ExpenseSetupViewModel>();
        await setup.LoadAsync();
        foreach (var text in new[] { "Mock shop rent", "Mock internet" })
        {
            await Press(setup, setup.NewRegularCommand);
            Assert.Contains("usual amount", await Refused(setup, setup.SaveRegularCommand));
            setup.RegularAmountText = "60000";
            setup.RegularCategory = setup.CategoryOptions[0];
            setup.RegularBranch = setup.Branches[0];
            setup.RegularDescription = text;
            setup.FirstDueDate = shop.Today;
            await Press(setup, setup.SaveRegularCommand);
        }

        var page = await shop.OpenAsync<ExpensesViewModel>();
        Assert.Equal(2, page.DueExpenses.Count);
        await Press(page, page.SkipDueCommand, page.DueExpenses.First(d => d.Item.Description == "Mock internet"));
        await Press(page, page.EnterDueCommand, Assert.Single(page.DueExpenses));
        Assert.Equal("60000", page.AmountText);
        page.SelectedPayment = page.PaymentOptions.First(o => o.CashSource is null);
        page.Reference = "MOCK-3";
        await Press(page, page.SaveExpenseCommand);
        Assert.Empty(page.DueExpenses);

        List<string> opened = [];
        shop.Get<ShellNavigator>().NavigationRequested += (_, key) => opened.Add(key);
        await Press(page, page.OpenModuleCommand, ModuleKeys.Purchases);
        Assert.Equal([ModuleKeys.Purchases], opened);
        await Press(page, page.OpenOwnerMoneyCommand);
        Assert.Equal(3, page.SelectedTab);
    });
}
