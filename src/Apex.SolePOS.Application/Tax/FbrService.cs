using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Settings;
using Apex.SolePOS.Domain.Tax;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Tax;

/// <summary>Puts posted documents in the FBR queue, inside the posting's own transaction, only while reporting is live.</summary>
internal static class FbrQueue
{
    public static async Task<bool> IsLiveAsync(IAppDbContext db, CancellationToken cancellationToken) =>
        AppSettingsStore.ParseEnum(await AppSettingsStore.ReadAsync(db, [AppSettingKeys.FbrMode], cancellationToken), AppSettingKeys.FbrMode, FbrMode.Off) == FbrMode.Live;

    public static async Task AddAsync(IAppDbContext db, Guid branchId, FbrDocumentKind kind, Guid documentId, string number, decimal amount, decimal tax, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        if (await IsLiveAsync(db, cancellationToken))
        {
            db.FbrSubmissions.Add(new FbrSubmission(branchId, kind, documentId, number, amount, tax, nowUtc));
        }
    }
}

/// <summary>The operations of <see cref="FbrService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IFbrService
{
    Task<FbrOverview> GetOverviewAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(FbrSettings settings, string? secret, CancellationToken cancellationToken = default);
    Task<FbrTestResult> TestConnectionAsync(CancellationToken cancellationToken = default);
    Task<int> SendDueAsync(CancellationToken cancellationToken = default);
    Task SendAgainAsync(Guid submissionId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<FbrQueueItem>> GetQueueAsync(FbrSubmissionStatus? status, int take = 200, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<FbrAttemptItem>> GetAttemptsAsync(Guid submissionId, CancellationToken cancellationToken = default);
    Task<FbrReconciliation> ReconcileAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
}

/// <summary>
/// The optional FBR reporting module: setup with a checklist that must be complete before going live, the encrypted
/// credential, the submission queue with retries, the error history and the reconciliation report. Local billing never
/// depends on it: a sale is complete whether or not FBR has been reached. FBR invoice numbers come only from FBR.
/// </summary>
public sealed class FbrService(IAppDbContextFactory dbFactory, TimeProvider timeProvider, IUserContext userContext, ISecretProtector protector,
    IFbrInvoiceClient client, ILogger<FbrService> logger) : IFbrService
{
    /// <summary>How many documents one run of the queue sends.</summary>
    public const int BatchSize = 20;

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    public async Task<FbrOverview> GetOverviewAsync(CancellationToken cancellationToken = default)
    {
        var session = userContext.Demand(Permissions.TaxView);
        await using var db = dbFactory.CreateDbContext();
        var settings = FbrSettings.Read(await AppSettingsStore.ReadAsync(db, FbrSettings.Keys, cancellationToken));
        var counts = await db.FbrSubmissions.AsNoTracking().GroupBy(s => s.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(cancellationToken);
        int Count(FbrSubmissionStatus status) => counts.FirstOrDefault(c => c.Key == status)?.Count ?? 0;
        return new FbrOverview(settings, settings.Checklist(await RegisteredAsync(db, cancellationToken), client), client.IsAvailable,
            Count(FbrSubmissionStatus.Waiting), Count(FbrSubmissionStatus.Rejected), Count(FbrSubmissionStatus.Accepted), session.HasPermission(Permissions.TaxManage));
    }

    /// <summary>The warning shown at the till when the business must report to FBR but reporting is not live (null otherwise).</summary>
    internal static async Task<string?> NoticeAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        var settings = FbrSettings.Read(await AppSettingsStore.ReadAsync(db, FbrSettings.Keys, cancellationToken));
        return settings.RequiredByLaw && !settings.IsLive ? FbrNotice.NotReporting : null;
    }

    /// <summary>
    /// Saves the setup. <paramref name="secret"/> replaces the saved credential (empty keeps it). Changing the connection
    /// clears the test result and turns reporting off; going live needs every condition of the checklist.
    /// </summary>
    public async Task SaveAsync(FbrSettings settings, string? secret, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var actor = userContext.Demand(Permissions.TaxManage);
        if (!Enum.IsDefined(settings.Mode))
        {
            throw new AppValidationException("Choose whether FBR reporting is on or off.");
        }

        var document = Text(settings.ApiDocument, "The FBR document");
        var posId = Text(settings.PosId, "The POS ID");
        var endpoint = Text(settings.Endpoint, "The FBR address");
        if (endpoint is not null && (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new AppValidationException("The FBR address must be a full secure address starting with https://.");
        }

        var newSecret = string.IsNullOrWhiteSpace(secret) ? null : secret.Trim();
        var now = Now;
        await using var db = dbFactory.CreateDbContext();
        var values = await AppSettingsStore.ReadAsync(db, FbrSettings.Keys, cancellationToken);
        var before = FbrSettings.Read(values);
        var connectionChanged = newSecret is not null || posId != before.PosId || endpoint != before.Endpoint || document != before.ApiDocument;
        var saved = settings with
        {
            ApiDocument = document,
            PosId = posId,
            Endpoint = endpoint,
            HasSecret = newSecret is not null || before.HasSecret,
            LastTest = connectionChanged ? null : before.LastTest,
        };
        if (saved.IsLive)
        {
            if (connectionChanged && before.IsLive)
            {
                throw new AppValidationException("The connection details changed. Save them with FBR reporting off, run the connection test, then turn it on.");
            }

            if (saved.Checklist(await RegisteredAsync(db, cancellationToken), client).FirstOrDefault(c => !c.Met) is { } missing)
            {
                throw new AppValidationException($"FBR reporting cannot be turned on yet: {missing.Condition.ToLowerInvariant()} — {missing.Hint}");
            }
        }

        async Task Write(string key, string? value) => await AppSettingsStore.WriteAsync(db, key, value, now, cancellationToken);
        await Write(AppSettingKeys.FbrMode, saved.Mode.ToString());
        await Write(AppSettingKeys.FbrRequiredByLaw, AppSettingsStore.Format(saved.RequiredByLaw));
        await Write(AppSettingKeys.FbrRegistrationConfirmed, AppSettingsStore.Format(saved.RegistrationConfirmed));
        await Write(AppSettingKeys.FbrRequirementsVerified, AppSettingsStore.Format(saved.RequirementsVerified));
        await Write(AppSettingKeys.FbrApiDocument, document);
        await Write(AppSettingKeys.FbrPosId, posId);
        await Write(AppSettingKeys.FbrEndpoint, endpoint);
        if (newSecret is not null)
        {
            await Write(AppSettingKeys.FbrSecret, protector.Protect(newSecret));
        }

        await Write(AppSettingKeys.FbrLastTest, saved.LastTest is null ? null : FbrSettings.WriteTest(saved.LastTest));
        AuditTrail.Record(db, now, actor, AuditActions.FbrSettingsChanged, details:
            $"FBR reporting {(saved.IsLive ? "live" : "off")}; required by law: {(saved.RequiredByLaw ? "yes" : "no")}; registration confirmed: {(saved.RegistrationConfirmed ? "yes" : "no")}; "
            + $"rules checked: {(saved.RequirementsVerified ? "yes" : "no")}" + (newSecret is null ? "." : "; new credential saved."));
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Tests the saved connection with FBR and keeps the result. Never sends a document.</summary>
    public async Task<FbrTestResult> TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        var actor = userContext.Demand(Permissions.TaxManage);
        await using var db = dbFactory.CreateDbContext();
        var values = await AppSettingsStore.ReadAsync(db, FbrSettings.Keys, cancellationToken);
        var now = Now;
        FbrTestResult result;
        if (!client.IsAvailable)
        {
            result = new FbrTestResult(now, false, client.UnavailableReason);
        }
        else if (Connection(values) is not { } connection)
        {
            result = new FbrTestResult(now, false, "Enter the POS ID, the FBR address and the credential first (the credential is saved for this computer only).");
        }
        else
        {
            try
            {
                var answer = await client.TestAsync(connection, cancellationToken);
                result = new FbrTestResult(now, answer.Kind == FbrResultKind.Accepted, FbrSubmission.Truncate(answer.Message));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                logger.LogWarning(ex, "FBR connection test failed");
                result = new FbrTestResult(now, false, "FBR could not be reached. Check the internet connection and the address.");
            }
        }

        await AppSettingsStore.WriteAsync(db, AppSettingKeys.FbrLastTest, FbrSettings.WriteTest(result), now, cancellationToken);
        AuditTrail.Record(db, now, actor, AuditActions.FbrSettingsChanged, details: $"FBR connection test {(result.Passed ? "passed" : "failed")}: {result.Message}");
        await db.SaveChangesAsync(cancellationToken);
        return result;
    }

    /// <summary>
    /// Sends the documents that are due (live reporting only). A document FBR accepts gets FBR's number; one that fails
    /// for a passing reason is tried again later (1, 2, 4 … up to 60 minutes); one FBR refuses waits for someone to look at it.
    /// Returns how many documents were tried.
    /// </summary>
    public async Task<int> SendDueAsync(CancellationToken cancellationToken = default)
    {
        userContext.DemandAuthenticated();
        await using var db = dbFactory.CreateDbContext();
        var values = await AppSettingsStore.ReadAsync(db, FbrSettings.Keys, cancellationToken);
        if (FbrSettings.Read(values) is not { IsLive: true } || !client.IsAvailable || Connection(values) is not { } connection)
        {
            return 0;
        }

        var now = Now;
        var due = await db.FbrSubmissions.Where(s => s.Status == FbrSubmissionStatus.Waiting && s.NextAttemptAtUtc <= now)
            .OrderBy(s => s.QueuedAtUtc).Take(BatchSize).ToListAsync(cancellationToken);
        if (due.Count == 0)
        {
            return 0;
        }

        var organization = await db.Organizations.AsNoTracking().Select(o => new { o.TaxNumber, o.SalesTaxNumber }).FirstAsync(cancellationToken);
        foreach (var submission in due)
        {
            var posted = await PostedAtAsync(db, submission, cancellationToken);
            var invoice = new FbrInvoice(submission.Kind, submission.DocumentNumber, posted ?? submission.QueuedAtUtc, submission.Amount, submission.Tax, null,
                organization.TaxNumber ?? string.Empty, organization.SalesTaxNumber);
            FbrClientResult answer;
            try
            {
                answer = await client.SubmitAsync(connection, invoice, cancellationToken);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                logger.LogWarning(ex, "FBR submission of {Number} failed", submission.DocumentNumber);
                answer = new FbrClientResult(FbrResultKind.TryLater, "FBR could not be reached.");
            }

            var attemptAt = Now;
            db.FbrSubmissionAttempts.Add(Record(submission, answer, attemptAt));
        }

        await db.SaveChangesAsync(cancellationToken);
        return due.Count;
    }

    /// <summary>What an answer does to a queued document; an "accepted" answer without FBR's number is not taken as accepted.</summary>
    internal static FbrSubmissionAttempt Record(FbrSubmission submission, FbrClientResult answer, DateTime nowUtc)
    {
        if (answer.Kind == FbrResultKind.Accepted && !string.IsNullOrWhiteSpace(answer.FbrInvoiceNumber))
        {
            return submission.Accept(answer.FbrInvoiceNumber.Trim(), nowUtc);
        }

        if (answer.Kind == FbrResultKind.Refused)
        {
            return submission.Reject(answer.Message, nowUtc);
        }

        var message = answer.Kind == FbrResultKind.Accepted ? "FBR's answer had no invoice number; it will be sent again." : answer.Message;
        return submission.Retry(message, nowUtc, nowUtc + RetryDelay(submission.Attempts + 1));
    }

    /// <summary>The wait before attempt <paramref name="attempt"/>+1: 1, 2, 4, 8 … minutes, at most an hour.</summary>
    public static TimeSpan RetryDelay(int attempt) => TimeSpan.FromMinutes(Math.Min(60, Math.Pow(2, Math.Clamp(attempt - 1, 0, 6))));

    /// <summary>Puts a refused document back in the queue, after the cause was fixed.</summary>
    public async Task SendAgainAsync(Guid submissionId, CancellationToken cancellationToken = default)
    {
        var actor = userContext.Demand(Permissions.TaxManage);
        await using var db = dbFactory.CreateDbContext();
        var submission = await db.FbrSubmissions.SingleOrDefaultAsync(s => s.Id == submissionId, cancellationToken)
                         ?? throw new NotFoundException("The document is no longer in the FBR queue.");
        var now = Now;
        Guard.Domain(() => submission.SendAgain(now));
        AuditTrail.Record(db, now, actor, AuditActions.FbrDocumentSentAgain, nameof(FbrSubmission), submission.Id.ToString(),
            $"{submission.DocumentNumber} put back in the FBR queue.");
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<FbrQueueItem>> GetQueueAsync(FbrSubmissionStatus? status, int take = 200, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.TaxView);
        await using var db = dbFactory.CreateDbContext();
        var query = db.FbrSubmissions.AsNoTracking();
        if (status is { } wanted)
        {
            query = query.Where(s => s.Status == wanted);
        }

        return await query.OrderByDescending(s => s.QueuedAtUtc).Take(Math.Clamp(take, 1, 1000))
            .Select(s => new FbrQueueItem(s.Id, s.Kind, s.DocumentNumber, s.QueuedAtUtc, s.Amount, s.Tax, s.Status, s.Attempts, s.NextAttemptAtUtc, s.LastMessage,
                s.FbrInvoiceNumber))
            .ToListAsync(cancellationToken);
    }

    /// <summary>The error history of one document.</summary>
    public async Task<IReadOnlyList<FbrAttemptItem>> GetAttemptsAsync(Guid submissionId, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.TaxView);
        await using var db = dbFactory.CreateDbContext();
        return await db.FbrSubmissionAttempts.AsNoTracking().Where(a => a.FbrSubmissionId == submissionId).OrderBy(a => a.Number)
            .Select(a => new FbrAttemptItem(a.Number, a.AttemptedAtUtc, a.Outcome, a.Message)).ToListAsync(cancellationToken);
    }

    /// <summary>Every posted sale and return of the period with its FBR reporting, and amounts that differ from what was queued.</summary>
    public async Task<FbrReconciliation> ReconcileAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.TaxView);
        if (to < from)
        {
            throw new AppValidationException("The end date is before the start date.");
        }

        if (to.DayNumber - from.DayNumber > 366)
        {
            throw new AppValidationException("Choose a period of at most a year.");
        }

        await using var db = dbFactory.CreateDbContext();
        var sales = await db.Sales.AsNoTracking().Where(s => s.Status == DocumentStatus.Posted && s.BusinessDate >= from && s.BusinessDate <= to)
            .Select(s => new { s.Id, s.Number, s.PostedAtUtc, Amount = s.GrandTotal, Tax = s.TaxTotal }).ToListAsync(cancellationToken);
        var returns = await db.SaleReturns.AsNoTracking().Where(r => r.Status == DocumentStatus.Posted && r.BusinessDate >= from && r.BusinessDate <= to)
            .Select(r => new { r.Id, r.Number, r.PostedAtUtc, Amount = r.RefundTotal, Tax = r.TaxTotal }).ToListAsync(cancellationToken);
        var ids = sales.Select(s => s.Id).Concat(returns.Select(r => r.Id)).ToList();
        var submissions = (await db.FbrSubmissions.AsNoTracking().Where(s => ids.Contains(s.DocumentId)).ToListAsync(cancellationToken))
            .ToDictionary(s => (s.Kind, s.DocumentId));
        FbrReconciliationRow Row(FbrDocumentKind kind, Guid id, string? number, DateTime? posted, decimal amount, decimal tax)
        {
            var submission = submissions.GetValueOrDefault((kind, id));
            return new FbrReconciliationRow(kind, number ?? string.Empty, posted ?? DateTime.MinValue, amount, tax, submission?.Status, submission?.FbrInvoiceNumber,
                submission is not null && (submission.Amount != amount || submission.Tax != tax));
        }

        return new FbrReconciliation(from, to,
        [
            .. sales.Select(s => Row(FbrDocumentKind.Sale, s.Id, s.Number, s.PostedAtUtc, s.Amount, s.Tax))
                .Concat(returns.Select(r => Row(FbrDocumentKind.Return, r.Id, r.Number, r.PostedAtUtc, r.Amount, r.Tax)))
                .OrderBy(r => r.PostedAtUtc),
        ]);
    }

    private FbrConnection? Connection(IReadOnlyDictionary<string, string> values)
    {
        var endpoint = AppSettingsStore.ParseText(values, AppSettingKeys.FbrEndpoint);
        var posId = AppSettingsStore.ParseText(values, AppSettingKeys.FbrPosId);
        var secret = AppSettingsStore.ParseText(values, AppSettingKeys.FbrSecret) is { } saved ? protector.Unprotect(saved) : null;
        return endpoint is null || posId is null || secret is null ? null : new FbrConnection(endpoint, posId, secret);
    }

    private static async Task<bool> RegisteredAsync(IAppDbContext db, CancellationToken cancellationToken) =>
        await db.Organizations.AsNoTracking().AnyAsync(o => o.TaxStatus == TaxRegistrationStatus.SalesTax && o.SalesTaxNumber != null, cancellationToken);

    private static async Task<DateTime?> PostedAtAsync(IAppDbContext db, FbrSubmission submission, CancellationToken cancellationToken) =>
        submission.Kind == FbrDocumentKind.Sale
            ? await db.Sales.AsNoTracking().Where(s => s.Id == submission.DocumentId).Select(s => s.PostedAtUtc).FirstOrDefaultAsync(cancellationToken)
            : await db.SaleReturns.AsNoTracking().Where(r => r.Id == submission.DocumentId).Select(r => r.PostedAtUtc).FirstOrDefaultAsync(cancellationToken);

    private static string? Text(string? value, string label)
    {
        var text = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (text is { Length: > FbrSettings.TextMaxLength })
        {
            throw new AppValidationException($"{label} can be at most {FbrSettings.TextMaxLength} characters.");
        }

        return text;
    }
}
