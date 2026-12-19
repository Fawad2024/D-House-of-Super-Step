using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Finance;

/// <summary>A bank account of the business (for card and bank-transfer payments and deposits).</summary>
public sealed class BankAccount : SoftDeletableEntity
{
    public const int BankNameMaxLength = 100;
    public const int AccountTitleMaxLength = 150;
    public const int AccountNumberMaxLength = 34; // an IBAN has at most 34 characters

    private BankAccount()
    {
        BankName = string.Empty;
        AccountTitle = string.Empty;
        AccountNumber = string.Empty;
    }

    public BankAccount(Guid organizationId, string bankName, string accountTitle, string accountNumber)
    {
        OrganizationId = Check.Id(organizationId, "organization");
        BankName = Required(bankName, BankNameMaxLength, "Bank name");
        AccountTitle = Required(accountTitle, AccountTitleMaxLength, "Account title");
        var number = (accountNumber ?? string.Empty).Replace(" ", string.Empty, StringComparison.Ordinal).Trim().ToUpperInvariant();
        number = Required(number, AccountNumberMaxLength, "Account number or IBAN");
        if (!number.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
        {
            throw new DomainException("The account number or IBAN may contain only letters, digits and '-'.");
        }

        AccountNumber = number;
        IsActive = true;
    }

    public Guid OrganizationId { get; private set; }

    /// <summary>The ledger account that mirrors this bank account in the books.</summary>
    public Guid? LedgerAccountId { get; private set; }
    public string BankName { get; private set; }
    public string AccountTitle { get; private set; }

    /// <summary>Account number or IBAN, without spaces, upper case (unique).</summary>
    public string AccountNumber { get; private set; }
    public bool IsActive { get; private set; }

    public void LinkLedgerAccount(Guid? accountId) => LedgerAccountId = Check.OptionalId(accountId);

    public void SetActive(bool active) => IsActive = active;

    /// <summary>The account number with all but the last four characters hidden, for display.</summary>
    public string MaskedNumber => AccountNumber.Length <= 4 ? AccountNumber : new string('•', 4) + AccountNumber[^4..];

    private static string Required(string? value, int maxLength, string field)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        return trimmed.Length == 0 || trimmed.Length > maxLength
            ? throw new DomainException($"{field} is required and must be at most {maxLength} characters.")
            : trimmed;
    }
}
