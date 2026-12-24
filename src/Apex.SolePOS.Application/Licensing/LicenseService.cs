using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Settings;
using Apex.SolePOS.Domain.SystemData;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Licensing;

/// <summary>Whether this build checks licences (from the brand pack; an authorised perpetual deployment does not).</summary>
public sealed record LicensingPolicy(bool Required, string Reason)
{
    public static LicensingPolicy FromBrand(BrandInfo brand)
    {
        ArgumentNullException.ThrowIfNull(brand);
        return new LicensingPolicy(brand.Licensing.Required, brand.Licensing.Reason ?? string.Empty);
    }
}

/// <summary>A licence installed earlier or now (history).</summary>
public sealed record LicenseHistoryItem(string LicenseId, string Customer, LicenseType Type, LicenseScope Scope, DateOnly IssuedOn, DateOnly? ExpiresOn,
    DateTime InstalledAtUtc, bool IsActive);

/// <param name="ActivationCode">The request to send to Apex Integrated Services for a licence (see <see cref="Request"/> for what it holds).</param>
/// <param name="ComputersInUse">Computers switched on as counters.</param>
public sealed record LicenseDetails(LicenseStatus Status, bool LicensingRequired, string ActivationCode, ActivationRequest Request,
    IReadOnlyList<LicenseHistoryItem> History, int ComputersInUse);

/// <summary>The operations of <see cref="LicenseService"/>; in network mode the desktop reaches them through the API.</summary>
public interface ILicenseService
{
    Task<LicenseStatus> GetStatusAsync(CancellationToken cancellationToken = default);
    Task<LicenseDetails> GetDetailsAsync(CancellationToken cancellationToken = default);
    Task<LicenseStatus> InstallAsync(string licenseFile, CancellationToken cancellationToken = default);
}

/// <summary>
/// Reads the licence state from the database, keeps the read-only rule (<see cref="LicenseRestriction"/>) up to date
/// and applies the licence's limits. Everything is offline: nothing is sent anywhere.
/// </summary>
public sealed class LicenseGate(LicensingPolicy policy, LicenseVerifier verifier, DisplayTimeZone displayTimeZone, TimeProvider timeProvider,
    LicenseRestriction restriction)
{
    public const string ReadOnlyMessage = "The licence has ended, so nothing new can be saved. " + LicenseEvaluator.ReadOnlyHint;

    public LicensingPolicy Policy => policy;

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(Now));

    public async Task<LicenseStatus> ReadAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (!policy.Required)
        {
            return LicenseStatus.NotRequired(policy.Reason);
        }

        var installation = await InstallationIdAsync(db, create: false, cancellationToken) ?? Guid.Empty;
        var setUpAt = await db.Organizations.AsNoTracking().OrderBy(o => o.CreatedAtUtc).Select(o => (DateTime?)o.CreatedAtUtc).FirstOrDefaultAsync(cancellationToken);
        var setUpOn = setUpAt is { } at ? DateOnly.FromDateTime(displayTimeZone.ToLocal(at)) : Today;
        var installed = await db.Licenses.AsNoTracking().Where(l => l.IsActive).OrderByDescending(l => l.CreatedAtUtc).FirstOrDefaultAsync(cancellationToken);
        if (installed is null)
        {
            return LicenseEvaluator.Evaluate(null, null, installation, Today, setUpOn);
        }

        var verification = verifier.Verify(installed.Document);
        return LicenseEvaluator.Evaluate(verification.Document, verification.Problem, installation, Today, setUpOn);
    }

    /// <summary>Reads the state and updates the read-only rule. Called at start-up, when the status is asked for and after an install.</summary>
    public async Task<LicenseStatus> RefreshAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        var status = await ReadAsync(db, cancellationToken);
        restriction.Set(LicenseEvaluator.LastWritableDay(status) switch
        {
            null => null,
            { } day when day == DateOnly.MinValue => DateTime.MinValue,
            { } day => displayTimeZone.LocalDayToUtcRange(day.AddDays(1)).StartUtc,
        }, ReadOnlyMessage);
        return status;
    }

    /// <summary>
    /// Refuses one more active computer beyond the licence's maximum, and counters of a shop server under a
    /// single-PC licence. Nothing is checked without licensing or during the evaluation.
    /// </summary>
    public async Task CheckComputerLimitAsync(IAppDbContext db, Guid? existingTerminalId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var status = await RefreshAsync(db, cancellationToken);
        if (status.IsReadOnly)
        {
            throw new AppValidationException(ReadOnlyMessage);
        }

        if (status.License is not { } license)
        {
            return;
        }

        if (Workstation.IsRemote && license.Scope == LicenseScope.SinglePc && !license.HasFeature(LicenseFeatures.Network))
        {
            throw new AppValidationException("The licence is for a single PC. Counters of a shop server need a licence for multiple counters from Apex Integrated Services.");
        }

        var others = await db.Terminals.CountAsync(t => t.IsActive && t.Id != existingTerminalId, cancellationToken);
        if (others + 1 > license.MaxTerminals)
        {
            throw new AppValidationException($"The licence allows {license.MaxTerminals} {(license.MaxTerminals == 1 ? "computer" : "computers")}. Switch one off on the Counters and Computers page first, or ask Apex Integrated Services for a licence with more counters.");
        }
    }

    /// <summary>The random ID of this installation (made once, kept in the database, so a restored backup keeps it).</summary>
    public async Task<Guid?> InstallationIdAsync(IAppDbContext db, bool create, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var setting = await db.AppSettings.SingleOrDefaultAsync(s => s.Key == AppSettingKeys.InstallationId, cancellationToken);
        if (setting is not null && Guid.TryParse(setting.Value, out var id))
        {
            return id;
        }

        if (!create)
        {
            return null;
        }

        id = Guid.CreateVersion7();
        if (setting is null)
        {
            db.AppSettings.Add(new AppSetting(AppSettingKeys.InstallationId, id.ToString(), Now));
        }
        else
        {
            setting.SetValue(id.ToString(), Now);
        }

        await db.SaveChangesAsync(cancellationToken);
        return id;
    }
}

/// <summary>
/// The licence screen: status for everyone signed in; the activation request and installing a licence file for
/// those with "Manage the licence". A refused file is recorded in the audit log with the reason.
/// </summary>
public sealed class LicenseService(IAppDbContextFactory dbFactory, TimeProvider timeProvider, IUserContext userContext, LicenseGate gate,
    LicenseVerifier verifier, DisplayTimeZone displayTimeZone) : ILicenseService
{
    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    public async Task<LicenseStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        userContext.DemandAuthenticated();
        await using var db = dbFactory.CreateDbContext();
        return await gate.RefreshAsync(db, cancellationToken);
    }

    public async Task<LicenseDetails> GetDetailsAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.LicenseManage);
        await using var db = dbFactory.CreateDbContext();
        var status = await gate.RefreshAsync(db, cancellationToken);
        var installation = await gate.InstallationIdAsync(db, create: true, cancellationToken) ?? Guid.Empty;
        var shop = await db.Organizations.AsNoTracking().Select(o => o.Name).FirstOrDefaultAsync(cancellationToken) ?? BrandInfo.Current.BusinessName;
        var request = ActivationRequest.For(installation, shop, Workstation.Name, DateOnly.FromDateTime(displayTimeZone.ToLocal(Now)));
        var history = await db.Licenses.AsNoTracking().OrderByDescending(l => l.CreatedAtUtc)
            .Select(l => new LicenseHistoryItem(l.LicenseKey, l.LicensedTo, l.Type, l.Scope, l.IssuedOn, l.ExpiresOn, l.CreatedAtUtc, l.IsActive))
            .ToListAsync(cancellationToken);
        var computers = await db.Terminals.CountAsync(t => t.IsActive, cancellationToken);
        return new LicenseDetails(status, gate.Policy.Required, request.ToCode(), request, history, computers);
    }

    public async Task<LicenseStatus> InstallAsync(string licenseFile, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.LicenseManage, cancellationToken);
        if (!gate.Policy.Required)
        {
            throw new AppValidationException("This installation does not use licences: " + gate.Policy.Reason);
        }

        var verification = verifier.Verify(licenseFile ?? string.Empty);
        if (verification.Document is not { } license)
        {
            await RefuseAsync(db, actor, verification.Problem!, null, cancellationToken);
            throw new AppValidationException(verification.Problem!);
        }

        var installation = await gate.InstallationIdAsync(db, create: true, cancellationToken);
        if (license.InstallationId != installation)
        {
            const string other = "This licence is for another installation of the program. Send this computer's activation request to Apex Integrated Services and install the licence they send back.";
            await RefuseAsync(db, actor, other, license.LicenseId, cancellationToken);
            throw new AppValidationException(other);
        }

        var today = DateOnly.FromDateTime(displayTimeZone.ToLocal(Now));
        if (license.ActivatesOn > today)
        {
            throw new AppValidationException($"This licence starts on {license.ActivatesOn:dd-MMM-yyyy}. Install it on or after that day.");
        }

        if (license.ExpiresOn is { } expires && expires.AddDays(license.GraceDays) < today)
        {
            const string ended = "This licence has already ended. Ask Apex Integrated Services for a renewal.";
            await RefuseAsync(db, actor, ended, license.LicenseId, cancellationToken);
            throw new AppValidationException(ended);
        }

        var current = await db.Licenses.Where(l => l.IsActive).ToListAsync(cancellationToken);
        if (current.Any(l => l.LicenseKey == license.LicenseId))
        {
            throw new AppValidationException("This licence is already installed.");
        }

        if (await db.Licenses.AnyAsync(l => l.LicenseKey == license.LicenseId, cancellationToken))
        {
            throw new AppValidationException("This licence was installed before and has been replaced. Install the newest licence file.");
        }

        foreach (var old in current)
        {
            old.Deactivate();
        }

        var organization = await db.Organizations.Select(o => o.Id).FirstAsync(cancellationToken);
        var row = Guard.Domain(() => new License(organization, license.LicenseId, license.Customer, license.Type, license.Scope, license.MaxBranches,
            license.MaxTerminals, license.IssuedOn, license.ExpiresOn, license.GraceDays, licenseFile!.Trim()));
        row.MarkVerified(Now);
        db.Licenses.Add(row);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.LicenseActivated, nameof(License), license.LicenseId,
                $"{LicenseEvaluator.Describe(license)} {license.LicenseId} installed for {license.Customer}" +
                (license.ExpiresOn is { } end ? $", valid until {end:dd-MMM-yyyy} (grace {license.GraceDays} days)." : ", no expiry.") +
                (current.Count > 0 ? $" Replaces {string.Join(", ", current.Select(l => l.LicenseKey))}." : string.Empty))
            .With(current.Count == 0 ? null : AuditValues.Of(("Licence", current[0].LicenseKey), ("Expires", current[0].ExpiresOn?.ToString("dd-MMM-yyyy") ?? "never")),
                AuditValues.Of(("Licence", license.LicenseId), ("Type", license.Type.ToString()), ("Scope", license.Scope.ToString()),
                    ("Computers", license.MaxTerminals), ("Expires", license.ExpiresOn?.ToString("dd-MMM-yyyy") ?? "never")));
        await db.SaveChangesAsync(cancellationToken);
        return await gate.RefreshAsync(db, cancellationToken);
    }

    private async Task RefuseAsync(IAppDbContext db, Actor actor, string reason, string? licenseId, CancellationToken cancellationToken)
    {
        AuditTrail.Record(db, Now, actor.Session, AuditActions.LicenseRejected, nameof(License), licenseId, reason);
        await db.SaveChangesAsync(cancellationToken);
    }
}
