using System.Globalization;
using System.Text.Json;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Domain.Settings;
using Apex.SolePOS.Domain.Tax;

namespace Apex.SolePOS.Application.Tax;

/// <summary>Whether documents are reported to FBR. Off is the default and the normal state for local billing.</summary>
public enum FbrMode
{
    Off = 0,
    Live = 1,
}

/// <summary>The last connection test with FBR, for the current connection details only.</summary>
public sealed record FbrTestResult(DateTime AtUtc, bool Passed, string Message);

/// <summary>
/// The optional FBR reporting setup. Every condition of <see cref="Checklist"/> must be met before it can go live;
/// changing the connection details clears the test result and turns reporting off.
/// </summary>
/// <param name="RequiredByLaw">The business is legally required to report each sale to FBR in real time (as confirmed by its accountant).</param>
/// <param name="RegistrationConfirmed">The business's tax registration for this has been confirmed (by its accountant or FBR).</param>
/// <param name="RequirementsVerified">The rules that apply to this business have been checked.</param>
/// <param name="ApiDocument">Which official FBR API documentation (title and version) the connection follows.</param>
/// <param name="HasSecret">A credential (token or key) is saved; it is never shown again.</param>
public sealed record FbrSettings(FbrMode Mode, bool RequiredByLaw, bool RegistrationConfirmed, bool RequirementsVerified, string? ApiDocument, string? PosId,
    string? Endpoint, bool HasSecret, FbrTestResult? LastTest)
{
    public const int TextMaxLength = 200;

    public static FbrSettings Default { get; } = new(FbrMode.Off, false, false, false, null, null, null, false, null);

    public bool IsLive => Mode == FbrMode.Live;

    /// <summary>The conditions for going live, in order, each with whether it is met.</summary>
    public IReadOnlyList<FbrCheck> Checklist(bool registeredForSalesTax, IFbrInvoiceClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        return
        [
            new("The business is registered for sales tax, and the registration is confirmed", registeredForSalesTax && RegistrationConfirmed,
                registeredForSalesTax ? "Tick the confirmation once the accountant or FBR has confirmed it." : "Set the tax registration to sales tax (with NTN and STRN) in Business details."),
            new("The FBR rules that apply to this business have been checked", RequirementsVerified, "Tick this once the accountant has checked them."),
            new("The official FBR API documentation is available and the program supports it", ApiDocument is not null && client.IsAvailable,
                client.IsAvailable ? "Write which official FBR document (title and version) the connection follows." : client.UnavailableReason),
            new("The FBR connection details are entered", PosId is not null && Endpoint is not null && HasSecret, "Enter the POS ID, the FBR address and the credential."),
            new("The connection test with FBR passed", LastTest?.Passed == true, LastTest is null ? "Run the connection test." : LastTest.Message),
        ];
    }

    internal static readonly string[] Keys =
    [
        AppSettingKeys.FbrMode, AppSettingKeys.FbrRequiredByLaw, AppSettingKeys.FbrRegistrationConfirmed, AppSettingKeys.FbrRequirementsVerified,
        AppSettingKeys.FbrApiDocument, AppSettingKeys.FbrPosId, AppSettingKeys.FbrEndpoint, AppSettingKeys.FbrSecret, AppSettingKeys.FbrLastTest,
    ];

    internal static FbrSettings Read(IReadOnlyDictionary<string, string> values) => new(
        AppSettingsStore.ParseEnum(values, AppSettingKeys.FbrMode, FbrMode.Off),
        AppSettingsStore.ParseBool(values, AppSettingKeys.FbrRequiredByLaw),
        AppSettingsStore.ParseBool(values, AppSettingKeys.FbrRegistrationConfirmed),
        AppSettingsStore.ParseBool(values, AppSettingKeys.FbrRequirementsVerified),
        AppSettingsStore.ParseText(values, AppSettingKeys.FbrApiDocument),
        AppSettingsStore.ParseText(values, AppSettingKeys.FbrPosId),
        AppSettingsStore.ParseText(values, AppSettingKeys.FbrEndpoint),
        AppSettingsStore.ParseText(values, AppSettingKeys.FbrSecret) is not null,
        ReadTest(AppSettingsStore.ParseText(values, AppSettingKeys.FbrLastTest)));

    internal static string WriteTest(FbrTestResult result) => JsonSerializer.Serialize(result);

    private static FbrTestResult? ReadTest(string? text)
    {
        if (text is null)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<FbrTestResult>(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>One condition for going live with FBR.</summary>
public sealed record FbrCheck(string Condition, bool Met, string Hint);

/// <summary>The FBR page: the setup, the checklist and the queue counts.</summary>
public sealed record FbrOverview(FbrSettings Settings, IReadOnlyList<FbrCheck> Checklist, bool ClientAvailable, int Waiting, int Rejected, int Accepted, bool CanManage)
{
    public bool CanGoLive => Checklist.All(c => c.Met);

    /// <summary>A warning when the business must report to FBR but reporting is not live: its receipts are not FBR invoices.</summary>
    public string? Warning => Settings.RequiredByLaw && !Settings.IsLive ? FbrNotice.NotReporting : null;
}

public static class FbrNotice
{
    public const string NotReporting =
        "FBR reporting is not live. Receipts printed now are ordinary shop receipts, not FBR invoices. Ask the accountant before relying on them for tax purposes.";
}

/// <summary>A document in the FBR queue.</summary>
public sealed record FbrQueueItem(Guid Id, FbrDocumentKind Kind, string DocumentNumber, DateTime QueuedAtUtc, decimal Amount, decimal Tax, FbrSubmissionStatus Status,
    int Attempts, DateTime? NextAttemptAtUtc, string? LastMessage, string? FbrInvoiceNumber)
{
    public string KindText => Kind == FbrDocumentKind.Sale ? "Sale" : "Return";

    public string StatusText => Status switch
    {
        FbrSubmissionStatus.Accepted => "Accepted by FBR",
        FbrSubmissionStatus.Rejected => "Refused by FBR",
        _ => Attempts == 0 ? "Waiting to be sent" : "Waiting to be tried again",
    };
}

/// <summary>One attempt in the error history.</summary>
public sealed record FbrAttemptItem(int Number, DateTime AttemptedAtUtc, FbrAttemptOutcome Outcome, string Message)
{
    public string OutcomeText => Outcome switch
    {
        FbrAttemptOutcome.Accepted => "Accepted",
        FbrAttemptOutcome.WillRetry => "Will try again",
        _ => "Refused",
    };
}

/// <summary>A sale or return of the period, side by side with its FBR reporting.</summary>
public sealed record FbrReconciliationRow(FbrDocumentKind Kind, string DocumentNumber, DateTime PostedAtUtc, decimal Amount, decimal Tax, FbrSubmissionStatus? Status,
    string? FbrInvoiceNumber, bool AmountsDiffer)
{
    public string StatusText => Status switch
    {
        null => "Not reported (FBR reporting was off)",
        FbrSubmissionStatus.Accepted => "Accepted by FBR",
        FbrSubmissionStatus.Rejected => "Refused by FBR",
        _ => "Waiting",
    };
}

/// <summary>The reconciliation of a period: every sale and return, and the totals by FBR status.</summary>
public sealed record FbrReconciliation(DateOnly From, DateOnly To, IReadOnlyList<FbrReconciliationRow> Rows)
{
    public int NotReported => Rows.Count(r => r.Status is null);
    public int Waiting => Rows.Count(r => r.Status == FbrSubmissionStatus.Waiting);
    public int Accepted => Rows.Count(r => r.Status == FbrSubmissionStatus.Accepted);
    public int Refused => Rows.Count(r => r.Status == FbrSubmissionStatus.Rejected);
    public int Differences => Rows.Count(r => r.AmountsDiffer);

    public string Summary => string.Create(CultureInfo.InvariantCulture,
        $"{Rows.Count} documents: {Accepted} accepted by FBR, {Waiting} waiting, {Refused} refused, {NotReported} not reported")
        + (Differences == 0 ? "." : string.Create(CultureInfo.InvariantCulture, $", {Differences} with different amounts."));
}

/// <summary>The connection details given to the FBR client; the credential is decrypted only for the call.</summary>
public sealed record FbrConnection(string Endpoint, string PosId, string Secret);

/// <summary>A document as reported to FBR.</summary>
public sealed record FbrInvoice(FbrDocumentKind Kind, string Number, DateTime PostedAtUtc, decimal Amount, decimal Tax, string? BuyerNtn, string SellerNtn, string? SellerStrn);

public enum FbrResultKind
{
    Accepted = 0,

    /// <summary>A failure that may pass (no connection, FBR busy).</summary>
    TryLater = 1,

    /// <summary>FBR refused the document; retrying will not help until the cause is fixed.</summary>
    Refused = 2,
}

/// <summary>FBR's answer. <see cref="FbrInvoiceNumber"/> (and the QR code text) come from FBR only.</summary>
public sealed record FbrClientResult(FbrResultKind Kind, string Message, string? FbrInvoiceNumber = null);

/// <summary>
/// The connection to FBR's POS / digital invoicing service. It is written only from FBR's official API documentation,
/// once that documentation and the credentials are available for the business. Until then the program ships
/// <see cref="UnavailableFbrClient"/>, so reporting cannot go live.
/// </summary>
public interface IFbrInvoiceClient
{
    bool IsAvailable { get; }

    string UnavailableReason { get; }

    Task<FbrClientResult> TestAsync(FbrConnection connection, CancellationToken cancellationToken);

    Task<FbrClientResult> SubmitAsync(FbrConnection connection, FbrInvoice invoice, CancellationToken cancellationToken);
}

/// <summary>No FBR connection is built into this version: nothing is sent, and no FBR number or QR code is ever made up.</summary>
public sealed class UnavailableFbrClient : IFbrInvoiceClient
{
    public bool IsAvailable => false;

    public string UnavailableReason =>
        "This version has no FBR connection yet. It will be added from FBR's official API documentation once the business needs it and the documentation and credentials are available.";

    public Task<FbrClientResult> TestAsync(FbrConnection connection, CancellationToken cancellationToken) =>
        Task.FromResult(new FbrClientResult(FbrResultKind.Refused, UnavailableReason));

    public Task<FbrClientResult> SubmitAsync(FbrConnection connection, FbrInvoice invoice, CancellationToken cancellationToken) =>
        Task.FromResult(new FbrClientResult(FbrResultKind.TryLater, UnavailableReason));
}
