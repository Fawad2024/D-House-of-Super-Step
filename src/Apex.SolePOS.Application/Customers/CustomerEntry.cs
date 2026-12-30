using System.Globalization;
using System.Net.Mail;
using System.Security.Cryptography;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Customers;
using Apex.SolePOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Customers;

/// <summary>The checks for customer details, the same on the Customers page and at the till.</summary>
internal static class CustomerEntry
{
    public const string Busy = "Someone else saved at the same moment. Nothing was recorded; please try again.";

    public static string? Clean(string? text) => ExpenseService.Text(text);

    public static string CheckName(string? name) => Clean(name) ?? throw new AppValidationException("Type the customer's name.");

    public static void DemandCreditLimit(Actor actor)
    {
        if (!actor.Permissions.Contains(Permissions.SalesCreditLimit))
        {
            throw new PermissionDeniedException($"Setting a credit limit needs the \"{Permissions.All[Permissions.SalesCreditLimit]}\" permission. Ask a manager.")
            {
                Permission = Permissions.SalesCreditLimit,
            };
        }
    }

    /// <summary>Customers whose name, phone, customer ID or membership number matches what was typed (all when nothing was).</summary>
    public static IQueryable<Customer> Matching(IQueryable<Customer> customers, string? search)
    {
        var text = Clean(search);
        if (text is null)
        {
            return customers;
        }

        var upper = text.ToUpperInvariant();
        var digits = PhoneNumbers.Digits(text).Length >= 4 ? PhoneNumbers.Core(text) : string.Empty;
#pragma warning disable CA1862 // EF Core translates ToUpper() to SQL; a comparison type cannot be translated
        return customers.Where(c => c.Name.ToUpper().Contains(upper) || c.NormalizedCode == upper || c.MembershipNumber == upper
            || (digits.Length >= 3 && c.NormalizedPhone != null && c.NormalizedPhone.Contains(digits)));
#pragma warning restore CA1862
    }

    /// <summary>Checks the details and puts them on the customer (not saved).</summary>
    public static async Task ApplyAsync(IAppDbContext db, Customer customer, SaveCustomerRequest request, DateOnly today, DateTime now, CancellationToken cancellationToken)
    {
        var name = CheckName(request.Name);
        var phone = Clean(request.Phone);
        if (phone is not null && PhoneNumbers.Digits(phone).Length < 7)
        {
            throw new AppValidationException("The phone number is too short.");
        }

        var whatsApp = Clean(request.WhatsAppNumber);
        if (whatsApp is not null && PhoneNumbers.ForWhatsApp(whatsApp) is null)
        {
            throw new AppValidationException("Type the WhatsApp number with all its digits (for example 0300 1234567).");
        }

        var email = CheckEmail(request.Email);
        if (phone is not null)
        {
            var same = PhoneNumbers.SameAs(phone);
            if (await db.Customers.AsNoTracking().Where(c => c.OrganizationId == customer.OrganizationId && c.Id != customer.Id && c.NormalizedPhone != null
                    && same.Contains(c.NormalizedPhone)).Select(c => c.Name).FirstOrDefaultAsync(cancellationToken) is { } other)
            {
                throw new AppValidationException($"A customer with the phone number {phone} is already registered: {other}. Search for them instead.");
            }
        }

        var number = request.IsMember ? Clean(request.MembershipNumber)?.ToUpperInvariant() ?? await NextMembershipNumberAsync(db, customer, cancellationToken) : null;
        if (number is not null && await db.Customers.IgnoreQueryFilters().AsNoTracking()
                .Where(c => c.OrganizationId == customer.OrganizationId && c.Id != customer.Id && c.MembershipNumber == number).Select(c => c.Name)
                .FirstOrDefaultAsync(cancellationToken) is { } holder)
        {
            throw new AppValidationException($"The membership number {number} already belongs to {holder}.");
        }

        Guard.Domain(() =>
        {
            customer.SetPhone(phone);
            customer.SetDetails(name, email, Clean(request.Address), customer.BirthDate);
            customer.SetProfile(whatsApp, Clean(request.PreferredSize), request.Category, Clean(request.Notes));
            customer.SetMembership(number, today);
            customer.SetCredit(request.CreditLimit, customer.ReceivableAccountId);
            customer.AllowMessages(request.AllowsMessages, now);
        });
    }

    public static string? CheckEmail(string? email)
    {
        var text = Clean(email);
        return text is null || (MailAddress.TryCreate(text, out var parsed) && parsed.Address == text && parsed.Host.Contains('.', StringComparison.Ordinal))
            ? text
            : throw new AppValidationException("The e-mail address does not look right (for example name@example.com).");
    }

    public static string Describe(Customer customer) =>
        $"{customer.Code} {customer.Name}"
        + (customer.Phone is null ? string.Empty : $", {customer.Phone}")
        + (customer.MembershipNumber is null ? string.Empty : $", member {customer.MembershipNumber}")
        + (customer.Category == CustomerCategory.Regular ? string.Empty : $", {CategoryName(customer.Category)}")
        + (customer.CreditLimit > 0 ? $", credit limit {Ledger.Rs(customer.CreditLimit)}" : string.Empty)
        + (customer.AllowsMessages ? ", agreed to messages." : ".");

    public static string CategoryName(CustomerCategory category) => category == CustomerCategory.Vip ? "VIP" : category.ToString();

    public static async Task<string> NextCodeAsync(IAppDbContext db, Guid organizationId, CancellationToken cancellationToken)
    {
        // Like, not StartsWith('C'): PostgreSQL cannot run StartsWith with a single character.
        var codes = await db.Customers.IgnoreQueryFilters().Where(c => c.OrganizationId == organizationId && EF.Functions.Like(c.Code, "C%"))
            .Select(c => c.Code).ToListAsync(cancellationToken);
        var next = codes.Select(c => int.TryParse(c[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0).DefaultIfEmpty(0).Max() + 1;
        return "C" + next.ToString("0000", CultureInfo.InvariantCulture);
    }

    /// <summary>The number already on the customer, or a new one ("M0012" for customer C0012, with extra digits when that one is taken).</summary>
    private static async Task<string> NextMembershipNumberAsync(IAppDbContext db, Customer customer, CancellationToken cancellationToken)
    {
        if (customer.MembershipNumber is { } own)
        {
            return own;
        }

        var start = "M" + customer.Code.TrimStart('C');
        var number = start;
        while (await db.Customers.IgnoreQueryFilters().AnyAsync(c => c.OrganizationId == customer.OrganizationId && c.MembershipNumber == number, cancellationToken))
        {
            number = start + RandomNumberGenerator.GetInt32(1000, 10000).ToString(CultureInfo.InvariantCulture);
        }

        return number;
    }

    public static async Task SaveAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            throw new AppValidationException(Busy, ex);
        }
    }
}
