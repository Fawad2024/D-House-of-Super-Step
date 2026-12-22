using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Settings;

namespace Apex.SolePOS.Application.Customers;

/// <summary>The shop's mail account for receipts. An empty server means that e-mail is not used.</summary>
/// <param name="HasPassword">A password is saved (it is never shown again).</param>
public sealed record EmailSettings(string? Server, int Port, string? User, string? From, bool HasPassword)
{
    public const int DefaultPort = 587;
    public static EmailSettings None { get; } = new(null, DefaultPort, null, null, false);

    public bool IsConfigured => Server is not null && From is not null;
}

/// <summary>The operations of <see cref="EmailSettingsService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IEmailSettingsService
{
    Task<EmailSettings> GetAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(EmailSettings settings, string? password, CancellationToken cancellationToken = default);
}

/// <summary>Reads and saves the mail account. The password is encrypted for this computer and never logged or shown.</summary>
public sealed class EmailSettingsService(IAppDbContextFactory dbFactory, TimeProvider timeProvider, IUserContext userContext, ISecretProtector protector) : IEmailSettingsService
{
    private static readonly string[] Keys =
        [AppSettingKeys.EmailServer, AppSettingKeys.EmailPort, AppSettingKeys.EmailUser, AppSettingKeys.EmailFrom, AppSettingKeys.EmailSecret];

    public async Task<EmailSettings> GetAsync(CancellationToken cancellationToken = default)
    {
        userContext.DemandAuthenticated();
        await using var db = dbFactory.CreateDbContext();
        return Read(await AppSettingsStore.ReadAsync(db, Keys, cancellationToken));
    }

    /// <param name="password">A new password; empty keeps the saved one.</param>
    public async Task SaveAsync(EmailSettings settings, string? password, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.SettingsManage, cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var server = CustomerEntry.Clean(settings.Server);
        if (server is null)
        {
            foreach (var key in Keys)
            {
                await AppSettingsStore.WriteAsync(db, key, null, now, cancellationToken);
            }

            AuditTrail.Record(db, now, actor.Session, AuditActions.SettingsChanged, details: "E-mail is not used.");
            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        if (Uri.CheckHostName(server) == UriHostNameType.Unknown)
        {
            throw new AppValidationException("Type the name of the mail server only (for example smtp.example.com).");
        }

        if (settings.Port is < 1 or > 65535)
        {
            throw new AppValidationException("Type the port of the mail server (usually 587).");
        }

        if (settings.Port == 465)
        {
            throw new AppValidationException("Port 465 is not supported. Use port 587 (STARTTLS); almost every mail provider offers it.");
        }

        var from = CustomerEntry.CheckEmail(settings.From) ?? throw new AppValidationException("Type the e-mail address the receipts come from.");
        var user = CustomerEntry.Clean(settings.User);
        var before = Read(await AppSettingsStore.ReadAsync(db, Keys, cancellationToken));
        var hasNew = !string.IsNullOrEmpty(password);

        // A saved password belongs to its server and user: it is never sent to another one.
        var sameAccount = string.Equals(before.Server, server, StringComparison.OrdinalIgnoreCase) && before.User == user;
        if (user is not null && !hasNew && !(sameAccount && before.HasPassword))
        {
            throw new AppValidationException("Type the password of the mail account.");
        }

        await AppSettingsStore.WriteAsync(db, AppSettingKeys.EmailServer, server, now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.EmailPort, settings.Port.ToString(CultureInfo.InvariantCulture), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.EmailUser, user, now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.EmailFrom, from, now, cancellationToken);
        if (user is null)
        {
            await AppSettingsStore.WriteAsync(db, AppSettingKeys.EmailSecret, null, now, cancellationToken);
        }
        else if (hasNew)
        {
            await AppSettingsStore.WriteAsync(db, AppSettingKeys.EmailSecret, protector.Protect(password!), now, cancellationToken);
        }

        AuditTrail.Record(db, now, actor.Session, AuditActions.SettingsChanged,
            details: $"E-mail: {from} through {server}, port {settings.Port}{(hasNew && user is not null ? ", password changed" : string.Empty)}.");
        await db.SaveChangesAsync(cancellationToken);
    }

    internal static async Task<EmailSettings> ReadAsync(IAppDbContext db, CancellationToken cancellationToken) =>
        Read(await AppSettingsStore.ReadAsync(db, Keys, cancellationToken));

    /// <summary>The account with its password, for sending one message.</summary>
    internal static async Task<EmailAccount> AccountAsync(IAppDbContext db, ISecretProtector protector, string shopName, CancellationToken cancellationToken)
    {
        var values = await AppSettingsStore.ReadAsync(db, Keys, cancellationToken);
        var settings = Read(values);
        if (!settings.IsConfigured)
        {
            throw new AppValidationException("No mail account is set up. Enter it in Settings first.");
        }

        string? password = null;
        if (settings.User is not null)
        {
            password = AppSettingsStore.ParseText(values, AppSettingKeys.EmailSecret) is { } secret ? protector.Unprotect(secret) : null;
            if (password is null)
            {
                throw new AppValidationException("The mail password cannot be read on this computer. Type it again in Settings.");
            }
        }

        return new EmailAccount(settings.Server!, settings.Port, settings.User, password, settings.From!, shopName);
    }

    private static EmailSettings Read(Dictionary<string, string> values) => new(
        AppSettingsStore.ParseText(values, AppSettingKeys.EmailServer),
        int.TryParse(AppSettingsStore.ParseText(values, AppSettingKeys.EmailPort), NumberStyles.None, CultureInfo.InvariantCulture, out var port) ? port : EmailSettings.DefaultPort,
        AppSettingsStore.ParseText(values, AppSettingKeys.EmailUser),
        AppSettingsStore.ParseText(values, AppSettingKeys.EmailFrom),
        AppSettingsStore.ParseText(values, AppSettingKeys.EmailSecret) is not null);
}
