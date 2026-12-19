using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Finance;

/// <summary>Where an account appears in the profit and loss statement or the balance sheet.</summary>
public enum AccountGroup
{
    CashAndBank = 1,
    Receivables = 2,
    Stock = 3,
    OtherCurrentAssets = 4,
    FixedAssets = 5,
    Payables = 6,
    TaxPayable = 7,
    OtherLiabilities = 8,
    Equity = 9,
    Sales = 10,
    OtherIncome = 11,
    CostOfSales = 12,
    OperatingExpenses = 13,
    OtherExpenses = 14,
    IncomeTax = 15,
}

/// <summary>
/// A range of account codes: the first digits of a code decide the group, so every account (also one the shop adds)
/// lands in the right place of the statements. <see cref="FirstCustomCode"/> is where codes of added accounts start;
/// null when the application alone decides the accounts of the group.
/// </summary>
public sealed record AccountGroupInfo(AccountGroup Group, string Name, AccountType Type, int From, int To, int? FirstCustomCode);

public static class AccountGroups
{
    public static IReadOnlyList<AccountGroupInfo> All { get; } =
    [
        new(AccountGroup.CashAndBank, "Cash and bank", AccountType.Asset, 1000, 1199, 1130),
        new(AccountGroup.Receivables, "Amounts owed to the shop", AccountType.Asset, 1200, 1299, 1210),
        new(AccountGroup.Stock, "Stock", AccountType.Asset, 1300, 1399, null),
        new(AccountGroup.OtherCurrentAssets, "Advances, deposits and recoverable tax", AccountType.Asset, 1400, 1599, 1500),
        new(AccountGroup.FixedAssets, "Fixed assets", AccountType.Asset, 1600, 1999, 1610),
        new(AccountGroup.Payables, "Amounts the shop owes", AccountType.Liability, 2000, 2199, 2160),
        new(AccountGroup.TaxPayable, "Tax payable", AccountType.Liability, 2200, 2299, 2220),
        new(AccountGroup.OtherLiabilities, "Other liabilities", AccountType.Liability, 2300, 2999, 2410),
        new(AccountGroup.Equity, "Owner's equity", AccountType.Equity, 3000, 3999, 3300),
        new(AccountGroup.Sales, "Sales", AccountType.Income, 4000, 4199, null),
        new(AccountGroup.OtherIncome, "Other income", AccountType.Income, 4200, 4999, 4210),
        new(AccountGroup.CostOfSales, "Cost of goods sold", AccountType.Expense, 5000, 5199, null),
        new(AccountGroup.OperatingExpenses, "Operating expenses", AccountType.Expense, 5200, 7999, SystemAccounts.FirstCustomExpenseCode),
        new(AccountGroup.OtherExpenses, "Other expenses", AccountType.Expense, 8000, 8999, 8010),
        new(AccountGroup.IncomeTax, "Income tax", AccountType.Expense, 9000, 9999, null),
    ];

    public static AccountGroupInfo Info(AccountGroup group) => All.First(g => g.Group == group);

    /// <summary>The group of an account. A code outside the known ranges falls back to the plainest group of its type.</summary>
    public static AccountGroup Of(string code, AccountType type)
    {
        ArgumentNullException.ThrowIfNull(code);
        var digits = new string([.. code.TakeWhile(char.IsAsciiDigit)]);
        if (digits.Length == 4 && int.TryParse(digits, System.Globalization.CultureInfo.InvariantCulture, out var number)
            && All.FirstOrDefault(g => number >= g.From && number <= g.To) is { } match && match.Type == type)
        {
            return match.Group;
        }

        return type switch
        {
            AccountType.Asset => AccountGroup.OtherCurrentAssets,
            AccountType.Liability => AccountGroup.OtherLiabilities,
            AccountType.Equity => AccountGroup.Equity,
            AccountType.Income => AccountGroup.OtherIncome,
            _ => AccountGroup.OperatingExpenses,
        };
    }
}

/// <summary>
/// Accounts whose balance must always equal a list kept elsewhere (stock, customers, suppliers…). Only the pages that
/// keep those lists post to them; a voucher may not, or the two would stop agreeing.
/// </summary>
public static class ControlAccounts
{
    private static readonly Dictionary<string, string> Reasons = new(StringComparer.Ordinal)
    {
        [SystemAccounts.Customers] = "Customer balances change through sales, returns and the Customers tab.",
        [SystemAccounts.Inventory] = "The value of stock changes through purchases, sales and stock adjustments.",
        [SystemAccounts.GoodsInTransit] = "Goods on the way change through stock transfers.",
        [SystemAccounts.SupplierAdvances] = "Advances to suppliers are shown here by themselves from the supplier accounts.",
        [SystemAccounts.Suppliers] = "Supplier balances change through purchases and the Suppliers page.",
        [SystemAccounts.ExpensesPayable] = "Unpaid bills are entered and paid on the Expenses page.",
        [SystemAccounts.GoodsReceivedNotBilled] = "This account is settled when the supplier's bill is entered.",
        [SystemAccounts.GiftCards] = "Gift card balances change when a card is sold, used or ends.",
        [SystemAccounts.LoyaltyPoints] = "The value of loyalty points changes when points are earned, used or expire.",
        [SystemAccounts.ExchangeCredit] = "This account is used only inside an exchange.",
        [SystemAccounts.CustomerAdvances] = "Customers' credit in hand is shown here by itself from the customer accounts.",
    };

    /// <summary>Why a voucher may not use the account, or null when it may.</summary>
    public static string? WhyBlocked(string code) => Reasons.GetValueOrDefault(code);
}
