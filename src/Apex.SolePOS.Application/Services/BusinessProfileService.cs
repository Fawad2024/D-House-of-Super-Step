using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Settings;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Services;

public sealed record BusinessProfileDto(BusinessDetails Details, string CurrencyCode, bool HasCustomLogo)
{
    public string BusinessName => Details.BusinessName;
    public string BranchName => Details.BranchName;
    public string Address => Details.Address;
    public string? Phone => Details.Phone;
    public string? TaxNumber => Details.TaxNumber;
    public string? ReceiptFooter => Details.ReceiptFooter;
}

/// <summary>The operations of <see cref="BusinessProfileService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IBusinessProfileService
{
    Task<BusinessProfileDto?> GetAsync(CancellationToken cancellationToken = default);
    Task<BusinessProfileDto?> GetPublicAsync(CancellationToken cancellationToken = default);
    Task UpdateAsync(BusinessDetails details, CancellationToken cancellationToken = default);
    Task<byte[]?> GetLogoAsync(CancellationToken cancellationToken = default);
    Task SetLogoAsync(byte[]? imageData, CancellationToken cancellationToken = default);
}

public sealed class BusinessProfileService(IAppDbContextFactory dbFactory, TimeProvider timeProvider, IUserContext userContext) : IBusinessProfileService
{
    /// <summary>Returns the business profile, or null before first-run setup. Available to every signed-in user.</summary>
    public async Task<BusinessProfileDto?> GetAsync(CancellationToken cancellationToken = default)
    {
        userContext.DemandAuthenticated();
        return await GetUnauthenticatedAsync(cancellationToken);
    }

    /// <summary>
    /// The shop's name, address and contact details appear on the sign-in screen and on every receipt, so they are
    /// readable without a session. Nothing secret is stored in the profile.
    /// </summary>
    public Task<BusinessProfileDto?> GetPublicAsync(CancellationToken cancellationToken = default) => GetUnauthenticatedAsync(cancellationToken);

    public async Task UpdateAsync(BusinessDetails details, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(details);
        var actor = userContext.Demand(Permissions.SettingsManage);
        var now = timeProvider.GetUtcNow().UtcDateTime;

        await using var db = dbFactory.CreateDbContext();
        var (organization, branch) = await BranchContext.GetAsync(db, tracking: true, cancellationToken);
        Guard.Domain(() => organization.Update(details));
        Guard.Domain(() => branch.Update(details));
        if (await db.Branches.AnyAsync(b => b.OrganizationId == organization.Id && b.Id != branch.Id && b.InvoicePrefix == branch.InvoicePrefix, cancellationToken))
        {
            throw new AppValidationException($"Another branch already uses the invoice prefix '{branch.InvoicePrefix}'. Choose a different prefix.");
        }

        // New invoices use the new prefix; the numbering continues.
        var salesSequence = await db.DocumentSequences.SingleOrDefaultAsync(
            s => s.BranchId == branch.Id && s.DocumentType == DocumentType.Sale && s.Period == 0, cancellationToken);
        salesSequence?.SetPrefix(branch.InvoicePrefix);

        AuditTrail.Record(db, now, actor, AuditActions.BusinessProfileUpdated, nameof(Organization), organization.Id.ToString(),
            $"Name: {organization.Name}; Branch: {branch.Name}; Address: {branch.Address}; Phone: {branch.Phone}; " +
            $"WhatsApp: {branch.WhatsApp}; Email: {branch.Email}; Tax status: {organization.TaxStatus}; NTN: {organization.TaxNumber}; " +
            $"STRN: {organization.SalesTaxNumber}; Financial year starts in month {organization.FinancialYearStartMonth}; Invoice prefix: {branch.InvoicePrefix}");
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The owner's own logo (PNG or JPEG bytes), or null when the built-in logo is used. Shown on the sign-in screen.</summary>
    public async Task<byte[]?> GetLogoAsync(CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var context = await BranchContext.FindAsync(db, tracking: false, cancellationToken);
        return context is null
            ? null
            : await db.BusinessLogos.AsNoTracking().Where(l => l.Id == context.Organization.Id).Select(l => l.Data).SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>Replaces the logo, or returns to the built-in logo when <paramref name="imageData"/> is null.</summary>
    public async Task SetLogoAsync(byte[]? imageData, CancellationToken cancellationToken = default)
    {
        var actor = userContext.Demand(Permissions.SettingsManage);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var organization = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization;
        var logo = await db.BusinessLogos.SingleOrDefaultAsync(l => l.Id == organization.Id, cancellationToken);
        if (imageData is null)
        {
            if (logo is not null)
            {
                db.BusinessLogos.Remove(logo);
            }
        }
        else if (logo is null)
        {
            db.BusinessLogos.Add(Guard.Domain(() => new BusinessLogo(organization.Id, imageData)));
        }
        else
        {
            Guard.Domain(() => logo.Replace(imageData));
        }

        AuditTrail.Record(db, now, actor, AuditActions.BusinessLogoChanged,
            details: imageData is null ? "Returned to the built-in logo." : $"New logo image ({imageData.Length / 1024} KB).");
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<BusinessProfileDto?> GetUnauthenticatedAsync(CancellationToken cancellationToken)
    {
        await using var db = dbFactory.CreateDbContext();
        var context = await BranchContext.FindAsync(db, tracking: false, cancellationToken);
        if (context is null)
        {
            return null;
        }

        var (organization, branch) = context;
        var hasLogo = await db.BusinessLogos.AnyAsync(l => l.Id == organization.Id, cancellationToken);
        return new BusinessProfileDto(Branch.ToDetails(organization, branch), organization.CurrencyCode, hasLogo);
    }
}
