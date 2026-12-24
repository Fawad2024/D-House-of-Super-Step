using System.Security.Cryptography;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Sales;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Network;

public sealed record BranchOption(Guid Id, string Name);

public sealed record CounterItem(Guid Id, Guid BranchId, string Branch, string Code, string Name, bool IsActive, string? Computer);

public sealed record ComputerItem(Guid Id, string Name, Guid BranchId, string Branch, Guid? CounterId, string? Counter, DateTime? LastSeenAtUtc,
    bool IsActive, bool HasKey, bool IsThisComputer);

/// <param name="ThisComputer">The Windows name of the computer asking.</param>
/// <param name="ThisComputerCounter">Its counter when it is registered (and, in network mode, proved its key).</param>
/// <param name="NetworkMode">True when the request came through the network API.</param>
public sealed record CountersOverview(IReadOnlyList<BranchOption> Branches, IReadOnlyList<CounterItem> Counters, IReadOnlyList<ComputerItem> Computers,
    string ThisComputer, string? ThisComputerCounter, bool NetworkMode);

/// <param name="Key">The secret this computer proves itself with in network mode, given once; null on a standalone PC.</param>
public sealed record TerminalRegistration(Guid TerminalId, string Counter, string? Key);

/// <summary>The operations of <see cref="TerminalService"/>; in network mode the desktop reaches them through the API.</summary>
public interface ITerminalService
{
    Task<CountersOverview> GetOverviewAsync(CancellationToken cancellationToken = default);
    Task<Guid> AddCounterAsync(Guid branchId, string name, CancellationToken cancellationToken = default);
    Task RenameCounterAsync(Guid counterId, string name, CancellationToken cancellationToken = default);
    Task SetCounterActiveAsync(Guid counterId, bool active, CancellationToken cancellationToken = default);
    Task<TerminalRegistration> RegisterThisComputerAsync(Guid counterId, CancellationToken cancellationToken = default);
    Task AssignComputerAsync(Guid terminalId, Guid branchId, Guid? counterId, CancellationToken cancellationToken = default);
    Task SetComputerActiveAsync(Guid terminalId, bool active, CancellationToken cancellationToken = default);
}

/// <summary>
/// Billing counters and the computers that use them. Each counter is used by one computer at a time. In network mode a
/// computer is registered with a secret key (only its SHA-256 is stored); the API trusts a computer's name only with
/// that key, so one till cannot act as another counter. Registering again issues a new key and the old one stops
/// working.
/// </summary>
public sealed class TerminalService(IAppDbContextFactory dbFactory, TimeProvider timeProvider, IUserContext userContext, Licensing.LicenseGate licenseGate)
    : ITerminalService
{
    public const int KeyBytes = 32;

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    public async Task<CountersOverview> GetOverviewAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.SettingsView);
        await using var db = dbFactory.CreateDbContext();
        var branches = await db.Branches.AsNoTracking().Where(b => b.IsActive).OrderByDescending(b => b.IsDefault).ThenBy(b => b.Name)
            .Select(b => new BranchOption(b.Id, b.Name)).ToListAsync(cancellationToken);
        var names = await db.Branches.AsNoTracking().ToDictionaryAsync(b => b.Id, b => b.Name, cancellationToken);
        var counters = await db.Counters.AsNoTracking().OrderBy(c => c.Code).ToListAsync(cancellationToken);
        var terminals = await db.Terminals.AsNoTracking().OrderBy(t => t.Name).ToListAsync(cancellationToken);
        var match = Workstation.TerminalMatch;
        var self = terminals.FirstOrDefault(t => t.NormalizedMachineName == match && t.IsActive);
        return new CountersOverview(
            branches,
            [.. counters.Select(c => new CounterItem(c.Id, c.BranchId, names.GetValueOrDefault(c.BranchId, "?"), c.Code, c.Name, c.IsActive,
                terminals.FirstOrDefault(t => t.CounterId == c.Id && t.IsActive)?.Name))],
            [.. terminals.Select(t => new ComputerItem(t.Id, t.Name, t.BranchId, names.GetValueOrDefault(t.BranchId, "?"), t.CounterId,
                counters.FirstOrDefault(c => c.Id == t.CounterId)?.Name, t.LastSeenAtUtc, t.IsActive, t.KeyHash is not null, t == self))],
            Workstation.Name,
            self?.CounterId is { } counterId ? counters.FirstOrDefault(c => c.Id == counterId)?.Name : null,
            Workstation.IsRemote);
    }

    public async Task<Guid> AddCounterAsync(Guid branchId, string name, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.SettingsManage, cancellationToken);
        var branch = await db.Branches.SingleOrDefaultAsync(b => b.Id == branchId && b.IsActive, cancellationToken)
            ?? throw new AppValidationException("Choose a branch.");
        var existing = await db.Counters.Where(c => c.BranchId == branch.Id).Select(c => c.NormalizedCode).ToListAsync(cancellationToken);
        var number = 1;
        while (existing.Contains(Check.NormalizeKey($"C{number}")))
        {
            number++;
        }

        var warehouse = await db.Warehouses.AsNoTracking().Where(w => w.BranchId == branch.Id && w.IsActive).OrderByDescending(w => w.IsDefault)
            .Select(w => (Guid?)w.Id).FirstOrDefaultAsync(cancellationToken);
        var counter = Guard.Domain(() => new Counter(branch.Id, $"C{number}", string.IsNullOrWhiteSpace(name) ? $"Counter {number}" : name.Trim(), warehouse));
        db.Counters.Add(counter);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.CounterChanged, nameof(Counter), counter.Id.ToString(), $"Counter {counter.Name} added to {branch.Name}.")
            .With(newValues: AuditValues.Of(("Code", counter.Code), ("Name", counter.Name), ("Branch", branch.Name)));
        await db.SaveChangesAsync(cancellationToken);
        return counter.Id;
    }

    public async Task RenameCounterAsync(Guid counterId, string name, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.SettingsManage, cancellationToken);
        var counter = await db.Counters.SingleOrDefaultAsync(c => c.Id == counterId, cancellationToken) ?? throw new NotFoundException("The counter was not found.");
        var old = counter.Name;
        Guard.Domain(() => counter.Rename(name?.Trim() ?? string.Empty));
        if (old == counter.Name)
        {
            return;
        }

        AuditTrail.Record(db, Now, actor.Session, AuditActions.CounterChanged, nameof(Counter), counter.Id.ToString(), $"Counter {old} renamed to {counter.Name}.")
            .With(AuditValues.Of(("Name", old)), AuditValues.Of(("Name", counter.Name)));
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetCounterActiveAsync(Guid counterId, bool active, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.SettingsManage, cancellationToken);
        var counter = await db.Counters.SingleOrDefaultAsync(c => c.Id == counterId, cancellationToken) ?? throw new NotFoundException("The counter was not found.");
        if (counter.IsActive == active)
        {
            return;
        }

        if (!active)
        {
            if (await db.CashierShifts.AnyAsync(s => s.CounterId == counter.Id && s.Status == ShiftStatus.Open, cancellationToken))
            {
                throw new AppValidationException($"{counter.Name} has an open shift. Close the shift first.");
            }

            if (await db.Counters.CountAsync(c => c.BranchId == counter.BranchId && c.IsActive, cancellationToken) <= 1)
            {
                throw new AppValidationException("A branch needs at least one counter.");
            }
        }

        counter.SetActive(active);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.CounterChanged, nameof(Counter), counter.Id.ToString(),
                $"Counter {counter.Name} switched {(active ? "on" : "off")}.")
            .With(AuditValues.Of(("Active", !active)), AuditValues.Of(("Active", active)));
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<TerminalRegistration> RegisterThisComputerAsync(Guid counterId, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.SettingsManage, cancellationToken);
        var counter = await db.Counters.AsNoTracking().SingleOrDefaultAsync(c => c.Id == counterId && c.IsActive, cancellationToken)
            ?? throw new AppValidationException("Choose a counter that is switched on.");
        var name = Workstation.Name;
        var machine = Check.NormalizeKey(name);
        foreach (var other in await db.Terminals.Where(t => t.CounterId == counter.Id && t.NormalizedMachineName != machine).ToListAsync(cancellationToken))
        {
            other.AssignCounter(null);
        }

        var terminal = await db.Terminals.SingleOrDefaultAsync(t => t.NormalizedMachineName == machine, cancellationToken);
        if (terminal is not { IsActive: true })
        {
            await licenseGate.CheckComputerLimitAsync(db, terminal?.Id, cancellationToken);
        }

        var before = terminal is null ? null : AuditValues.Of(("Counter", terminal.CounterId?.ToString()), ("Active", terminal.IsActive));
        if (terminal is null)
        {
            terminal = Guard.Domain(() => new Terminal(counter.BranchId, name, name, counter.Id));
            db.Terminals.Add(terminal);
        }
        else
        {
            terminal.MoveTo(counter.BranchId, counter.Id);
            terminal.SetActive(true);
        }

        string? key = null;
        if (Workstation.IsRemote)
        {
            key = NewKey();
            terminal.SetKeyHash(HashKey(key));
        }

        terminal.Touch(Now);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.ComputerRegistered, nameof(Terminal), terminal.Id.ToString(),
                $"Computer {name} is now {counter.Name}" + (key is null ? "." : "; a new computer key was issued (an earlier key no longer works)."))
            .With(before, AuditValues.Of(("Counter", counter.Name), ("Active", true)));
        await db.SaveChangesAsync(cancellationToken);
        return new TerminalRegistration(terminal.Id, counter.Name, key);
    }

    public async Task AssignComputerAsync(Guid terminalId, Guid branchId, Guid? counterId, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.SettingsManage, cancellationToken);
        var terminal = await db.Terminals.SingleOrDefaultAsync(t => t.Id == terminalId, cancellationToken) ?? throw new NotFoundException("The computer was not found.");
        var branch = await db.Branches.AsNoTracking().SingleOrDefaultAsync(b => b.Id == branchId && b.IsActive, cancellationToken)
            ?? throw new AppValidationException("Choose a branch.");
        Counter? counter = null;
        if (counterId is { } id)
        {
            counter = await db.Counters.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id && c.IsActive, cancellationToken);
            if (counter is null || counter.BranchId != branch.Id)
            {
                throw new AppValidationException("Choose a counter of that branch.");
            }

            foreach (var other in await db.Terminals.Where(t => t.CounterId == id && t.Id != terminal.Id).ToListAsync(cancellationToken))
            {
                other.AssignCounter(null);
            }
        }

        var before = AuditValues.Of(("Branch", terminal.BranchId.ToString()), ("Counter", terminal.CounterId?.ToString()));
        terminal.MoveTo(branch.Id, counter?.Id);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.ComputerChanged, nameof(Terminal), terminal.Id.ToString(),
                $"Computer {terminal.Name}: {branch.Name}, {counter?.Name ?? "no counter"}.")
            .With(before, AuditValues.Of(("Branch", branch.Name), ("Counter", counter?.Name ?? "none")));
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetComputerActiveAsync(Guid terminalId, bool active, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.SettingsManage, cancellationToken);
        var terminal = await db.Terminals.SingleOrDefaultAsync(t => t.Id == terminalId, cancellationToken) ?? throw new NotFoundException("The computer was not found.");
        if (terminal.IsActive == active)
        {
            return;
        }

        if (active)
        {
            await licenseGate.CheckComputerLimitAsync(db, terminal.Id, cancellationToken);
        }

        terminal.SetActive(active);
        if (!active)
        {
            // Its key stops working and its sessions end, so a computer that was lost or taken away cannot keep
            // working; switched on again, it must be registered again from that computer.
            terminal.SetKeyHash(null);
            foreach (var session in await db.UserSessions.Where(s => s.TerminalId == terminal.Id && s.EndedAtUtc == null).ToListAsync(cancellationToken))
            {
                session.End(Now, SessionEndReason.AccessChanged);
            }
        }

        AuditTrail.Record(db, Now, actor.Session, AuditActions.ComputerChanged, nameof(Terminal), terminal.Id.ToString(),
                $"Computer {terminal.Name} switched {(active ? "on" : "off")}.")
            .With(AuditValues.Of(("Active", !active)), AuditValues.Of(("Active", active)));
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>A new random computer key (43 characters, URL-safe).</summary>
    internal static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(KeyBytes)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The stored form of a computer key.</summary>
    public static string HashKey(string key) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)));

    /// <summary>Compares a presented key with the stored hash in constant time.</summary>
    public static bool KeyMatches(string? key, string? keyHash) =>
        key is { Length: > 0 and <= 100 } && keyHash is { Length: Terminal.KeyHashLength }
        && CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(HashKey(key)), System.Text.Encoding.ASCII.GetBytes(keyHash));
}
