using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Sales;

namespace Apex.SolePOS.Domain.Finance;

public enum AccountType
{
    Asset = 1,
    Liability = 2,
    Equity = 3,
    Income = 4,
    Expense = 5,
}

/// <summary>An account in the chart of accounts (Cash in hand, Sales, Rent…). Codes are unique within the organization.</summary>
public sealed class Account : SoftDeletableEntity
{
    public const int CodeMaxLength = 20;
    public const int NameMaxLength = 150;

    private Account()
    {
        Code = string.Empty;
        Name = string.Empty;
    }

    public Account(Guid organizationId, string code, string name, AccountType type, Guid? parentAccountId, bool isPostable)
        : this()
    {
        OrganizationId = Check.Id(organizationId, "organization");
        var trimmed = Check.Required(code, CodeMaxLength, "Account code");
        Code = trimmed.All(c => char.IsAsciiDigit(c) || c is '-' or '.') ? trimmed : throw new DomainException("An account code may contain only digits, '-' and '.'.");
        Rename(name);
        Type = Check.Defined(type, "account type");
        ParentAccountId = Check.OptionalId(parentAccountId);
        IsPostable = isPostable;
        IsActive = true;
    }

    public Guid OrganizationId { get; private set; }
    public string Code { get; private set; }
    public string Name { get; private set; }
    public AccountType Type { get; private set; }
    public Guid? ParentAccountId { get; private set; }

    /// <summary>False for heading accounts that only group others; journal lines can use postable accounts only.</summary>
    public bool IsPostable { get; private set; }

    /// <summary>Accounts the application needs (cash, sales, inventory…) cannot be deleted.</summary>
    public bool IsSystem { get; private set; }
    public bool IsActive { get; private set; }

    /// <summary>Assets and expenses increase with a debit; the others with a credit.</summary>
    public bool IsDebitNormal => Type is AccountType.Asset or AccountType.Expense;

    /// <summary>Its place in the statements, decided by the code.</summary>
    public AccountGroup Group => AccountGroups.Of(Code, Type);

    public void Rename(string name) => Name = Check.Required(name, NameMaxLength, "Account name");

    public void MarkSystem() => IsSystem = true;

    public void SetActive(bool active) => IsActive = active;
}

/// <summary>A financial year (1 July – 30 June in Pakistan). Closing it locks all its periods.</summary>
public sealed class FiscalYear : AuditableEntity
{
    public const int NameMaxLength = 20;

    private FiscalYear()
    {
        Name = string.Empty;
    }

    public FiscalYear(Guid organizationId, string name, DateOnly startDate, DateOnly endDate)
        : this()
    {
        OrganizationId = Check.Id(organizationId, "organization");
        Name = Check.Required(name, NameMaxLength, "Financial year name");
        if (endDate <= startDate || endDate > startDate.AddYears(1).AddDays(-1))
        {
            throw new DomainException("A financial year ends after it starts and lasts at most one year.");
        }

        StartDate = startDate;
        EndDate = endDate;
    }

    public Guid OrganizationId { get; private set; }

    /// <summary>For example "FY 2026-27".</summary>
    public string Name { get; private set; }
    public DateOnly StartDate { get; private set; }
    public DateOnly EndDate { get; private set; }
    public bool IsClosed { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }

    /// <summary>Builds the twelve monthly periods for the year (the last may be shorter).</summary>
    public IEnumerable<AccountingPeriod> CreateMonthlyPeriods()
    {
        var start = StartDate;
        for (var number = 1; start <= EndDate; number++)
        {
            var end = start.AddMonths(1).AddDays(-1);
            yield return new AccountingPeriod(Id, number, start, end > EndDate ? EndDate : end);
            start = end.AddDays(1);
        }
    }

    public void Close(DateTime nowUtc)
    {
        IsClosed = true;
        ClosedAtUtc ??= nowUtc;
    }
}

public enum PeriodStatus
{
    Open = 0,
    Closed = 1,
}

/// <summary>A month of a financial year. Postings are refused in a closed period.</summary>
public sealed class AccountingPeriod : AuditableEntity
{
    private AccountingPeriod()
    {
    }

    internal AccountingPeriod(Guid fiscalYearId, int periodNumber, DateOnly startDate, DateOnly endDate)
    {
        FiscalYearId = fiscalYearId;
        PeriodNumber = periodNumber is >= 1 and <= 13 ? periodNumber : throw new DomainException("A period number is 1 to 13.");
        StartDate = startDate;
        EndDate = Check.EndNotBeforeStart(startDate, endDate, "A period") ?? endDate;
        Status = PeriodStatus.Open;
    }

    public Guid FiscalYearId { get; private set; }
    public int PeriodNumber { get; private set; }
    public DateOnly StartDate { get; private set; }
    public DateOnly EndDate { get; private set; }
    public PeriodStatus Status { get; private set; }

    public bool Contains(DateOnly date) => date >= StartDate && date <= EndDate;

    public void Close() => Status = PeriodStatus.Closed;

    public void Reopen() => Status = PeriodStatus.Open;
}

/// <summary>
/// A double-entry posting. Its lines must balance (total debits = total credits); the database checks this again
/// when the entry is posted (trigger on exact integer amounts). A posted entry is corrected by a reversing entry
/// (<see cref="ReversesEntryId"/>), never edited.
/// </summary>
public sealed class JournalEntry : PostableDocument
{
    public const int DescriptionMaxLength = 300;
    private readonly List<JournalEntryLine> _lines = [];

    private JournalEntry()
    {
        Description = string.Empty;
    }

    public JournalEntry(Guid branchId, DateOnly entryDate, string description, DocumentType? sourceDocumentType = null, Guid? sourceDocumentId = null)
        : base(branchId)
    {
        EntryDate = entryDate;
        Description = Check.Required(description, DescriptionMaxLength, "Description");
        SourceDocumentType = sourceDocumentType;
        SourceDocumentId = Check.OptionalId(sourceDocumentId);
    }

    public DateOnly EntryDate { get; private set; }
    public Guid? AccountingPeriodId { get; private set; }
    public string Description { get; private set; }
    public DocumentType? SourceDocumentType { get; private set; }
    public Guid? SourceDocumentId { get; private set; }
    public Guid? ReversesEntryId { get; private set; }
    public decimal TotalDebit { get; private set; }
    public decimal TotalCredit { get; private set; }
    public IReadOnlyList<JournalEntryLine> Lines => _lines;

    /// <summary>Marks this draft as the correction of a posted entry (each entry is corrected at most once).</summary>
    public void SetReverses(Guid entryId)
    {
        EnsureDraft();
        ReversesEntryId = Check.Id(entryId, "entry");
    }

    public void SetPeriod(Guid accountingPeriodId)
    {
        EnsureDraft();
        AccountingPeriodId = Check.Id(accountingPeriodId, "accounting period");
    }

    public JournalEntryLine Debit(Guid accountId, decimal amount, string? memo = null) => AddLine(accountId, amount, 0, memo);

    public JournalEntryLine Credit(Guid accountId, decimal amount, string? memo = null) => AddLine(accountId, 0, amount, memo);

    /// <summary>A new draft that swaps the debits and credits of this posted entry.</summary>
    public JournalEntry CreateReversal(DateOnly entryDate, string description)
    {
        if (Status != DocumentStatus.Posted)
        {
            throw new DomainException("Only a posted entry can be reversed.");
        }

        var reversal = new JournalEntry(BranchId, entryDate, description, SourceDocumentType, SourceDocumentId) { ReversesEntryId = Id };
        foreach (var line in _lines)
        {
            reversal.AddLine(line.AccountId, line.Credit, line.Debit, line.Memo);
        }

        return reversal;
    }

    private JournalEntryLine AddLine(Guid accountId, decimal debit, decimal credit, string? memo)
    {
        EnsureDraft();
        var line = new JournalEntryLine(Id, _lines.Count + 1, accountId, debit, credit, memo);
        _lines.Add(line);
        TotalDebit = _lines.Sum(l => l.Debit);
        TotalCredit = _lines.Sum(l => l.Credit);
        return line;
    }

    protected override void ValidateForPosting()
    {
        if (_lines.Count < 2)
        {
            throw new DomainException("A journal entry needs at least two lines.");
        }

        if (TotalDebit != TotalCredit)
        {
            throw new DomainException("Debits and credits must be equal.");
        }
    }
}

public sealed class JournalEntryLine : DocumentLine
{
    public const int MemoMaxLength = 200;

    private JournalEntryLine()
    {
    }

    internal JournalEntryLine(Guid journalEntryId, int lineNumber, Guid accountId, decimal debit, decimal credit, string? memo)
    {
        JournalEntryId = journalEntryId;
        LineNumber = lineNumber;
        AccountId = Check.Id(accountId, "account");
        Debit = Check.Amount(debit, "Debit");
        Credit = Check.Amount(credit, "Credit");
        if ((Debit == 0) == (Credit == 0))
        {
            throw new DomainException("Each journal line has either a debit or a credit amount.");
        }

        Memo = Check.Optional(memo, MemoMaxLength, "Memo");
    }

    public Guid JournalEntryId { get; private set; }
    public Guid AccountId { get; private set; }
    public decimal Debit { get; private set; }
    public decimal Credit { get; private set; }
    public string? Memo { get; private set; }
}

/// <summary>Where a way of paying is offered.</summary>
[Flags]
public enum PaymentUse
{
    None = 0,

    /// <summary>At the till: customers pay with it.</summary>
    Sales = 1,

    /// <summary>On the supplier pages: the shop pays suppliers with it.</summary>
    Purchases = 2,

    Both = Sales | Purchases,
}

/// <summary>A way of paying or being paid (Cash, Card, JazzCash, Easypaisa, bank transfer), linked to its ledger account.</summary>
public sealed class PaymentMethod : NamedMasterEntity
{
    private PaymentMethod()
    {
    }

    public PaymentMethod(Guid organizationId, string name, PaymentKind kind, bool requiresReference)
        : base(organizationId, name)
    {
        Kind = Check.Defined(kind, "payment type");
        RequiresReference = requiresReference;
        UsedFor = PaymentUse.Both;
    }

    public PaymentKind Kind { get; private set; }

    /// <summary>True when the cashier must type a slip or transaction number.</summary>
    public bool RequiresReference { get; private set; }
    public Guid? AccountId { get; private set; }
    public Guid? BankAccountId { get; private set; }
    public int SortOrder { get; private set; }

    /// <summary>Whether it is offered at the till, for paying suppliers, or both.</summary>
    public PaymentUse UsedFor { get; private set; }

    /// <summary>Where it is offered. Only the exchange credit is offered nowhere: exchanges use it themselves.</summary>
    public void SetUse(PaymentUse use) =>
        UsedFor = use is > PaymentUse.None and <= PaymentUse.Both || (use == PaymentUse.None && Kind == Sales.PaymentKind.ExchangeCredit)
            ? use
            : throw new DomainException("Choose where the way of paying is used.");

    public void LinkAccounts(Guid? accountId, Guid? bankAccountId)
    {
        AccountId = Check.OptionalId(accountId);
        BankAccountId = Check.OptionalId(bankAccountId);
    }

    public void SetSortOrder(int sortOrder) => SortOrder = sortOrder;
}

/// <summary>A scanned bill or receipt attached to an expense (PNG, JPEG or PDF, at most 2 MB).</summary>
public sealed class ExpenseAttachment : AuditableEntity, IAppendOnly
{
    public const int MaxBytes = 2 * 1024 * 1024;
    public const int FileNameMaxLength = 150;

    private ExpenseAttachment()
    {
        FileName = string.Empty;
        ContentType = string.Empty;
        Data = [];
    }

    public ExpenseAttachment(Guid expenseId, string fileName, byte[] data)
        : this()
    {
        ArgumentNullException.ThrowIfNull(data);
        ExpenseId = Check.Id(expenseId, "expense");
        FileName = Check.Required(Path.GetFileName(fileName ?? string.Empty), FileNameMaxLength, "File name");
        ContentType = Settings.BusinessLogo.DetectContentType(data)
            ?? (data.AsSpan().StartsWith("%PDF"u8) ? "application/pdf" : throw new DomainException("Attach a PNG, JPEG or PDF file."));
        Data = data.Length is > 0 and <= MaxBytes ? data.ToArray() : throw new DomainException("An attachment must be at most 2 MB.");
    }

    public Guid ExpenseId { get; private set; }
    public string FileName { get; private set; }
    public string ContentType { get; private set; }
    public byte[] Data { get; private set; }
}

/// <summary>
/// Ledger accounts the application posts to by itself. They are reference data, created for every business at start
/// (never transactions) and marked as system accounts so they cannot be deleted. Codes never change once released.
/// </summary>
public static class SystemAccounts
{
    public const string CashInShop = "1000";
    public const string PettyCash = "1010";
    public const string Bank = "1100";
    public const string MobileWallets = "1120";
    public const string Customers = "1200";
    public const string Inventory = "1300";
    public const string GoodsInTransit = "1310";
    public const string SupplierAdvances = "1400";
    public const string RecoverableTax = "1450";
    public const string FixedAssets = "1600";
    public const string Suppliers = "2000";
    public const string ExpensesPayable = "2050";
    public const string GoodsReceivedNotBilled = "2150";
    public const string SalesTax = "2200";
    public const string IncomeTaxPayable = "2210";
    public const string GiftCards = "2300";
    public const string ExchangeCredit = "2310";
    public const string LoyaltyPoints = "2320";
    public const string CustomerAdvances = "2350";
    public const string OtherLiabilities = "2400";
    public const string OwnersCapital = "3000";
    public const string OwnersDrawings = "3100";
    public const string RetainedEarnings = "3200";
    public const string OpeningBalanceEquity = "3900";
    public const string Sales = "4000";
    public const string WholesaleSales = "4010";
    public const string SalesReturns = "4100";
    public const string OtherIncome = "4200";
    public const string CostOfGoodsSold = "5000";
    public const string AccessoriesCostOfSales = "5010";
    public const string PurchasePriceDifferences = "5100";
    public const string InventoryAdjustments = "5200";
    public const string CashExpenses = "5300";
    public const string CashShortages = "5400";

    // One account for each default expense category (6000-6190); categories the shop adds get their own from 6200.
    public const string ShopRent = "6000";
    public const string Electricity = "6010";
    public const string EmployeeSalaries = "6020";
    public const string EmployeeCommission = "6030";
    public const string Transportation = "6040";
    public const string Freight = "6050";
    public const string Marketing = "6060";
    public const string LoyaltyCost = "6065";
    public const string Internet = "6070";
    public const string Packaging = "6080";
    public const string ShoppingBags = "6090";
    public const string Cleaning = "6100";
    public const string Maintenance = "6110";
    public const string TeaAndRefreshments = "6120";
    public const string BankCharges = "6130";
    public const string BadDebts = "6140";
    public const string Miscellaneous = "6190";
    public const string OtherExpenses = "8000";
    public const string IncomeTaxExpense = "9000";

    /// <summary>The first code for the account of an expense category the shop adds itself.</summary>
    public const int FirstCustomExpenseCode = 6200;

    public sealed record Definition(string Code, string Name, AccountType Type);

    /// <summary>Default names of earlier versions, replaced at start when the shop did not rename the account itself.</summary>
    public static IReadOnlyDictionary<string, string> EarlierNames { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Sales] = "Sales",
        [CostOfGoodsSold] = "Cost of goods sold",
        [InventoryAdjustments] = "Stock adjustments (gains and losses)",
    };

    public static IReadOnlyList<Definition> All { get; } =
    [
        new(CashInShop, "Cash in shop", AccountType.Asset),
        new(PettyCash, "Petty cash", AccountType.Asset),
        new(Bank, "Bank accounts", AccountType.Asset),
        new(MobileWallets, "Mobile wallets (JazzCash, Easypaisa)", AccountType.Asset),
        new(Customers, "Customers (amounts owed on credit)", AccountType.Asset),
        new(Inventory, "Inventory (stock at cost)", AccountType.Asset),
        new(GoodsInTransit, "Goods in transit", AccountType.Asset),
        new(SupplierAdvances, "Supplier advances", AccountType.Asset),
        new(RecoverableTax, "Recoverable tax", AccountType.Asset),
        new(FixedAssets, "Fixed assets (furniture, computers, fittings)", AccountType.Asset),
        new(Suppliers, "Suppliers (accounts payable)", AccountType.Liability),
        new(ExpensesPayable, "Expenses payable (bills not paid yet)", AccountType.Liability),
        new(GoodsReceivedNotBilled, "Goods received, not yet billed", AccountType.Liability),
        new(SalesTax, "Sales tax payable", AccountType.Liability),
        new(IncomeTaxPayable, "Income tax payable", AccountType.Liability),
        new(GiftCards, "Gift cards (unused balances)", AccountType.Liability),
        new(ExchangeCredit, "Exchange credit (returned items paying for new ones)", AccountType.Liability),
        new(LoyaltyPoints, "Loyalty points (value customers can still use)", AccountType.Liability),
        new(CustomerAdvances, "Customer advances (credit in hand)", AccountType.Liability),
        new(OtherLiabilities, "Other liabilities (loans, deposits)", AccountType.Liability),
        new(OwnersCapital, "Owner's capital (cash put in)", AccountType.Equity),
        new(OwnersDrawings, "Owner's drawings (cash taken out)", AccountType.Equity),
        new(RetainedEarnings, "Retained earnings (profit of closed years)", AccountType.Equity),
        new(OpeningBalanceEquity, "Opening balance equity", AccountType.Equity),
        new(Sales, "Retail sales", AccountType.Income),
        new(WholesaleSales, "Wholesale sales", AccountType.Income),
        new(SalesReturns, "Sales returns", AccountType.Income),
        new(OtherIncome, "Other income", AccountType.Income),
        new(CostOfGoodsSold, "Footwear cost of sales", AccountType.Expense),
        new(AccessoriesCostOfSales, "Accessories cost of sales", AccountType.Expense),
        new(PurchasePriceDifferences, "Purchase price differences", AccountType.Expense),
        new(InventoryAdjustments, "Inventory losses (stock adjustments)", AccountType.Expense),
        new(CashExpenses, "Shop expenses paid from the till", AccountType.Expense),
        new(CashShortages, "Cash shortages and excesses", AccountType.Expense),
        new(ShopRent, "Shop rent", AccountType.Expense),
        new(Electricity, "Electricity", AccountType.Expense),
        new(EmployeeSalaries, "Employee salaries", AccountType.Expense),
        new(EmployeeCommission, "Employee commission", AccountType.Expense),
        new(Transportation, "Transportation", AccountType.Expense),
        new(Freight, "Freight (not for goods bought)", AccountType.Expense),
        new(Marketing, "Marketing", AccountType.Expense),
        new(LoyaltyCost, "Loyalty points given to customers", AccountType.Expense),
        new(Internet, "Internet", AccountType.Expense),
        new(Packaging, "Packaging", AccountType.Expense),
        new(ShoppingBags, "Shopping bags", AccountType.Expense),
        new(Cleaning, "Cleaning", AccountType.Expense),
        new(Maintenance, "Maintenance", AccountType.Expense),
        new(TeaAndRefreshments, "Tea and refreshments", AccountType.Expense),
        new(BankCharges, "Bank charges", AccountType.Expense),
        new(BadDebts, "Bad debts (customers who did not pay)", AccountType.Expense),
        new(Miscellaneous, "Miscellaneous expenses", AccountType.Expense),
        new(OtherExpenses, "Other expenses (not from running the shop)", AccountType.Expense),
        new(IncomeTaxExpense, "Income tax expense", AccountType.Expense),
    ];
}

/// <summary>
/// The ways of paying created for every business (reference data, like the system accounts), each linked to the
/// account the money goes into or leaves from. Digital payments are recorded by hand (the cashier types the slip or
/// transaction number): no payment provider is connected, and a card number is never asked for or stored.
/// </summary>
public static class SystemPaymentMethods
{
    public const string Cash = "Cash";
    public const string DebitCard = "Debit card";
    public const string CreditCard = "Credit card";
    public const string BankTransfer = "Bank transfer";
    public const string Cheque = "Cheque";
    public const string JazzCash = "JazzCash";
    public const string Easypaisa = "Easypaisa";
    public const string Raast = "Raast";
    public const string CustomerCredit = "Customer credit";
    public const string GiftCard = "Gift card";
    public const string ExchangeCredit = "Exchange credit";
    public const string LoyaltyPoints = "Loyalty points";

    public sealed record Definition(string Name, Sales.PaymentKind Kind, bool RequiresReference, string AccountCode, int SortOrder, PaymentUse Use);

    public static IReadOnlyList<Definition> All { get; } =
    [
        new(Cash, Sales.PaymentKind.Cash, false, SystemAccounts.CashInShop, 1, PaymentUse.Both),
        new(DebitCard, Sales.PaymentKind.Card, false, SystemAccounts.Bank, 2, PaymentUse.Sales),
        new(CreditCard, Sales.PaymentKind.Card, false, SystemAccounts.Bank, 3, PaymentUse.Sales),
        new(BankTransfer, Sales.PaymentKind.BankTransfer, true, SystemAccounts.Bank, 4, PaymentUse.Both),
        new(Easypaisa, Sales.PaymentKind.MobileWallet, true, SystemAccounts.MobileWallets, 5, PaymentUse.Both),
        new(JazzCash, Sales.PaymentKind.MobileWallet, true, SystemAccounts.MobileWallets, 6, PaymentUse.Both),
        new(Raast, Sales.PaymentKind.BankTransfer, true, SystemAccounts.Bank, 7, PaymentUse.Both),
        new(CustomerCredit, Sales.PaymentKind.CustomerAccount, false, SystemAccounts.Customers, 8, PaymentUse.Sales),
        new(GiftCard, Sales.PaymentKind.GiftCard, false, SystemAccounts.GiftCards, 9, PaymentUse.Sales),
        new(Cheque, Sales.PaymentKind.BankTransfer, true, SystemAccounts.Bank, 10, PaymentUse.Purchases),
        new(LoyaltyPoints, Sales.PaymentKind.LoyaltyPoints, false, SystemAccounts.LoyaltyPoints, 12, PaymentUse.Sales),

        // Used only by exchanges (the returned items pay for the new ones); never offered at the till.
        new(ExchangeCredit, Sales.PaymentKind.ExchangeCredit, false, SystemAccounts.ExchangeCredit, 11, PaymentUse.None),
    ];
}
