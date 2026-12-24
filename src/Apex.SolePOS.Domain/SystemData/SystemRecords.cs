using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.SystemData;

public enum BackupKind
{
    Manual = 0,
    Automatic = 1,
    BeforeRestore = 2,
    BeforeUpgrade = 3,

    /// <summary>Made when the application was closed.</summary>
    OnClose = 4,

    /// <summary>Made by the Windows scheduled task while the application was closed.</summary>
    ScheduledTask = 5,
}

/// <summary>A backup made (or attempted). Append-only: the history of backups cannot be altered.</summary>
public sealed class BackupHistory : Entity, IAppendOnly
{
    public const int PathMaxLength = 400;
    public const int ErrorMaxLength = 500;
    public const int DestinationMaxLength = 120;

    private BackupHistory()
    {
        FilePath = string.Empty;
    }

    public BackupHistory(BackupKind kind, DateTime startedAtUtc, DateTime completedAtUtc, bool succeeded, string filePath, long sizeBytes,
        string? sha256, Guid? userId, string? errorMessage, string? destination = null, bool encrypted = false)
        : this()
    {
        Kind = Check.Defined(kind, "backup kind");
        StartedAtUtc = startedAtUtc;
        CompletedAtUtc = completedAtUtc < startedAtUtc ? startedAtUtc : completedAtUtc;
        Succeeded = succeeded;
        FilePath = Truncate(filePath ?? string.Empty, PathMaxLength);
        SizeBytes = sizeBytes < 0 ? 0 : sizeBytes;
        Sha256 = sha256 is { Length: 64 } ? sha256.ToLowerInvariant() : null;
        UserId = userId;
        ErrorMessage = errorMessage is null ? null : Truncate(errorMessage, ErrorMaxLength);
        Destination = string.IsNullOrWhiteSpace(destination) ? null : Truncate(destination.Trim(), DestinationMaxLength);
        Encrypted = encrypted;
    }

    public BackupKind Kind { get; private set; }
    public DateTime StartedAtUtc { get; private set; }
    public DateTime CompletedAtUtc { get; private set; }
    public bool Succeeded { get; private set; }
    public string FilePath { get; private set; }
    public long SizeBytes { get; private set; }

    /// <summary>SHA-256 of the backup file, to detect a damaged copy before restoring.</summary>
    public string? Sha256 { get; private set; }
    public Guid? UserId { get; private set; }
    public string? ErrorMessage { get; private set; }

    /// <summary>Where this copy went in words ("Backup folder", "USB drive E:"…); null for older rows.</summary>
    public string? Destination { get; private set; }

    /// <summary>True when the file is protected with the backup password.</summary>
    public bool Encrypted { get; private set; }

    private static string Truncate(string value, int max) => value.Length > max ? value[..max] : value;
}

/// <summary>How long a licence runs.</summary>
public enum LicenseType
{
    /// <summary>A time-limited evaluation (at most 90 days).</summary>
    Trial = 0,

    /// <summary>Runs for a year (or the period on the licence) and is renewed with a new licence file.</summary>
    Annual = 1,

    /// <summary>Never expires.</summary>
    Perpetual = 2,
}

/// <summary>Where a licence may be used.</summary>
public enum LicenseScope
{
    /// <summary>One computer, standalone.</summary>
    SinglePc = 0,

    /// <summary>Several billing counters of one shop on a shop server.</summary>
    MultipleTerminals = 1,

    /// <summary>Several branches (prepared for later; branches are not added yet).</summary>
    MultiBranch = 2,
}

/// <summary>
/// A licence installed on this installation (history: the newest active one applies). <see cref="Document"/> is the
/// signed licence file exactly as issued by Apex Integrated Services; it is verified with the public key every time
/// it is read, so the other columns are a readable copy only and changing them in the database achieves nothing.
/// </summary>
public sealed class License : AuditableEntity
{
    public const int KeyMaxLength = 200;
    public const int LicenseeMaxLength = 150;
    public const int DocumentMaxLength = 16_000;

    private License()
    {
        LicenseKey = string.Empty;
        LicensedTo = string.Empty;
        Document = string.Empty;
    }

    public License(Guid organizationId, string licenseKey, string licensedTo, LicenseType type, LicenseScope scope, int maxBranches, int maxTerminals,
        DateOnly issuedOn, DateOnly? expiresOn, int graceDays, string document)
        : this()
    {
        OrganizationId = Check.Id(organizationId, "organization");
        LicenseKey = Check.Required(licenseKey, KeyMaxLength, "Licence ID");
        LicensedTo = Check.Required(licensedTo, LicenseeMaxLength, "Licensed to");
        Type = Check.Defined(type, "licence type");
        Scope = Check.Defined(scope, "licence scope");
        MaxBranches = maxBranches >= 1 ? maxBranches : throw new DomainException("A licence allows at least one branch.");
        MaxTerminals = maxTerminals >= 1 ? maxTerminals : throw new DomainException("A licence allows at least one computer.");
        IssuedOn = issuedOn;
        ExpiresOn = Check.EndNotBeforeStart(issuedOn, expiresOn, "A licence");
        GraceDays = graceDays is >= 0 and <= 90 ? graceDays : throw new DomainException("The grace period is 0 to 90 days.");
        Document = Check.Required(document, DocumentMaxLength, "Licence file");
    }

    public Guid OrganizationId { get; private set; }

    /// <summary>The licence ID printed on the licence (e.g. APX-2026-0001).</summary>
    public string LicenseKey { get; private set; }

    /// <summary>The registered customer.</summary>
    public string LicensedTo { get; private set; }

    public LicenseType Type { get; private set; }
    public LicenseScope Scope { get; private set; }
    public int MaxBranches { get; private set; }
    public int MaxTerminals { get; private set; }
    public DateOnly IssuedOn { get; private set; }
    public DateOnly? ExpiresOn { get; private set; }
    public int GraceDays { get; private set; }

    /// <summary>The signed licence file as issued.</summary>
    public string Document { get; private set; }

    public DateTime? LastVerifiedAtUtc { get; private set; }
    public bool IsActive { get; private set; } = true;

    public void MarkVerified(DateTime nowUtc) => LastVerifiedAtUtc = nowUtc;

    /// <summary>Replaced by a newer licence (renewal or replacement); kept as history.</summary>
    public void Deactivate() => IsActive = false;
}

public enum NotificationSeverity
{
    Info = 0,
    Warning = 1,
    Critical = 2,
}

/// <summary>A message for a user or for everyone with a permission (low stock, backup failed, shift not closed).</summary>
public sealed class Notification : Entity
{
    public const int TitleMaxLength = 150;
    public const int MessageMaxLength = 1000;
    public const int TypeMaxLength = 50;

    private Notification()
    {
        Type = string.Empty;
        Title = string.Empty;
        Message = string.Empty;
    }

    public Notification(string type, NotificationSeverity severity, string title, string message, DateTime createdAtUtc, Guid? userId, string? permission, Guid? branchId)
        : this()
    {
        Type = Check.Required(type, TypeMaxLength, "Type");
        Severity = Check.Defined(severity, "severity");
        Title = Check.Required(title, TitleMaxLength, "Title");
        Message = Check.Required(message, MessageMaxLength, "Message");
        CreatedAtUtc = createdAtUtc;
        UserId = Check.OptionalId(userId);
        Permission = permission;
        BranchId = Check.OptionalId(branchId);
    }

    public string Type { get; private set; }
    public NotificationSeverity Severity { get; private set; }
    public string Title { get; private set; }
    public string Message { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>The user it is for; null with <see cref="Permission"/> set means everyone with that permission.</summary>
    public Guid? UserId { get; private set; }
    public string? Permission { get; private set; }
    public Guid? BranchId { get; private set; }
    public DateTime? ReadAtUtc { get; private set; }

    public void MarkRead(DateTime nowUtc) => ReadAtUtc ??= nowUtc;
}

public enum PrintTemplateType
{
    Receipt = 0,
    ProductLabel = 1,
    ShelfLabel = 2,
    Invoice = 3,
    Report = 4,
}

/// <summary>A printable layout (receipt, barcode label). The default template for each type is built into the application.</summary>
public sealed class PrintTemplate : SoftDeletableEntity
{
    public const int NameMaxLength = 100;
    public const int MaxContentLength = 200_000;

    private PrintTemplate()
    {
        Name = string.Empty;
        Content = string.Empty;
    }

    public PrintTemplate(Guid organizationId, PrintTemplateType type, string name, string content, int paperWidthMm)
        : this()
    {
        OrganizationId = Check.Id(organizationId, "organization");
        Type = Check.Defined(type, "template type");
        Name = Check.Required(name, NameMaxLength, "Template name");
        SetContent(content, paperWidthMm);
    }

    public Guid OrganizationId { get; private set; }
    public Guid? BranchId { get; private set; }
    public PrintTemplateType Type { get; private set; }
    public string Name { get; private set; }

    /// <summary>Layout definition (XAML flow document or label description).</summary>
    public string Content { get; private set; }
    public int PaperWidthMm { get; private set; }
    public bool IsDefault { get; private set; }

    public void SetContent(string content, int paperWidthMm)
    {
        ArgumentNullException.ThrowIfNull(content);
        Content = content.Length is > 0 and <= MaxContentLength ? content : throw new DomainException("The template is empty or too large.");
        PaperWidthMm = paperWidthMm is >= 20 and <= 300 ? paperWidthMm : throw new DomainException("Paper width must be 20 to 300 mm.");
    }

    public void SetDefault(bool isDefault) => IsDefault = isDefault;
}

/// <summary>A document printed or reprinted (append-only): reprints of receipts are visible to the owner.</summary>
public sealed class PrintHistory : Entity, IAppendOnly
{
    public const int PrinterMaxLength = 150;
    public const int PrinterNameMaxLength = PrinterMaxLength;

    private PrintHistory()
    {
        PrinterName = string.Empty;
    }

    public PrintHistory(PrintTemplateType type, DocumentType? documentType, Guid? documentId, string? documentNumber, int copies, bool isReprint,
        string printerName, DateTime printedAtUtc, Guid? userId, Guid? printTemplateId)
        : this()
    {
        Type = Check.Defined(type, "print type");
        DocumentType = documentType;
        DocumentId = Check.OptionalId(documentId);
        DocumentNumber = Check.Optional(documentNumber, PostableDocument.NumberMaxLength, "Document number");
        Copies = Check.PositiveQuantity(copies, "Copies");
        IsReprint = isReprint;
        PrinterName = printerName?.Length > PrinterMaxLength ? printerName[..PrinterMaxLength] : printerName ?? string.Empty;
        PrintedAtUtc = printedAtUtc;
        UserId = userId;
        PrintTemplateId = Check.OptionalId(printTemplateId);
    }

    public PrintTemplateType Type { get; private set; }
    public DocumentType? DocumentType { get; private set; }
    public Guid? DocumentId { get; private set; }
    public string? DocumentNumber { get; private set; }
    public Guid? PrintTemplateId { get; private set; }
    public int Copies { get; private set; }
    public bool IsReprint { get; private set; }
    public string PrinterName { get; private set; }
    public DateTime PrintedAtUtc { get; private set; }
    public Guid? UserId { get; private set; }
}

public enum IntegrationStatus
{
    Pending = 0,
    Processing = 1,
    Succeeded = 2,
    Failed = 3,
    Abandoned = 4,
}

/// <summary>
/// An outgoing message for another system (FBR invoice reporting, SMS, head-office sync), kept until delivered.
/// <see cref="DeduplicationKey"/> is unique so the same event is never queued twice.
/// </summary>
public sealed class IntegrationQueueItem : Entity
{
    public const int TargetMaxLength = 50;
    public const int MessageTypeMaxLength = 100;
    public const int KeyMaxLength = 150;
    public const int MaxPayloadLength = 256 * 1024;
    public const int ErrorMaxLength = 1000;

    private IntegrationQueueItem()
    {
        Target = string.Empty;
        MessageType = string.Empty;
        DeduplicationKey = string.Empty;
        Payload = string.Empty;
    }

    public IntegrationQueueItem(string target, string messageType, string deduplicationKey, string payload, DateTime createdAtUtc)
        : this()
    {
        Target = Check.Required(target, TargetMaxLength, "Target");
        MessageType = Check.Required(messageType, MessageTypeMaxLength, "Message type");
        DeduplicationKey = Check.Required(deduplicationKey, KeyMaxLength, "Key");
        ArgumentNullException.ThrowIfNull(payload);
        Payload = payload.Length <= MaxPayloadLength ? payload : throw new DomainException("The message is too large.");
        CreatedAtUtc = createdAtUtc;
        NextAttemptAtUtc = createdAtUtc;
        Status = IntegrationStatus.Pending;
    }

    public string Target { get; private set; }
    public string MessageType { get; private set; }
    public string DeduplicationKey { get; private set; }
    public string Payload { get; private set; }
    public IntegrationStatus Status { get; private set; }
    public int Attempts { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime NextAttemptAtUtc { get; private set; }
    public DateTime? ProcessedAtUtc { get; private set; }
    public string? LastError { get; private set; }
    public long Version { get; private set; }

    public void Succeeded(DateTime nowUtc)
    {
        Status = IntegrationStatus.Succeeded;
        ProcessedAtUtc = nowUtc;
        LastError = null;
    }

    /// <summary>Records a failed attempt; retries back off (1, 2, 4… minutes, at most a day) and stop after 10 attempts.</summary>
    public void Failed(DateTime nowUtc, string error)
    {
        Attempts++;
        LastError = error?.Length > ErrorMaxLength ? error[..ErrorMaxLength] : error;
        Status = Attempts >= 10 ? IntegrationStatus.Abandoned : IntegrationStatus.Failed;
        NextAttemptAtUtc = nowUtc.AddMinutes(Math.Min(Math.Pow(2, Attempts - 1), 1440));
    }
}
