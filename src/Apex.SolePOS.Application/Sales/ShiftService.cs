using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Sales;

/// <summary>The shift closed by a hand-over and the shift it opened for the incoming cashier.</summary>
public sealed record HandOverResult(ShiftReport Closed, ShiftSummary Opened);

/// <summary>The operations of <see cref="ShiftService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IShiftService
{
    Task<CashDesk> GetDeskAsync(CancellationToken cancellationToken = default);
    Task<string> UseThisComputerAsCounterAsync(CancellationToken cancellationToken = default);
    Task<ShiftReport> GetShiftReportAsync(Guid shiftId, CancellationToken cancellationToken = default);
    Task RecordReportPrintedAsync(Guid shiftId, CancellationToken cancellationToken = default);
    Task<ShiftSummary> OpenShiftAsync(OpenShiftRequest request, CancellationToken cancellationToken = default);
    Task<CashMovementItem> RecordMovementAsync(CashMovementRequest request, CancellationToken cancellationToken = default);
    Task<CashMovementItem> ReverseMovementAsync(ReverseCashMovementRequest request, CancellationToken cancellationToken = default);
    Task<ShiftReport> CloseShiftAsync(CloseShiftRequest request, CancellationToken cancellationToken = default);
    Task<HandOverResult> HandOverAsync(HandOverShiftRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// Cashier shifts and the cash in the drawer, counted by hand (no cash drawer hardware is needed). A shift opens with
/// the cash counted in the drawer; sales and refunds of the counter are linked to it; cash put in or taken out
/// (deposits, withdrawals, other receipts, expenses, petty cash, bank deposits) is recorded with a reason and posts its
/// own journal entry; at closing the cash is counted again and compared with the expected cash. A difference is
/// posted to "Cash shortages and excesses" so the "Cash in shop" ledger always matches the counted cash. Sales and
/// refunds are taken from their own documents and never typed again as cash movements, so no cash is counted twice.
/// </summary>
public sealed class ShiftService(
    IAppDbContextFactory dbFactory,
    IPasswordHasher passwordHasher,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    ILogger<ShiftService> logger,
    Licensing.LicenseGate licenseGate) : IShiftService
{
    /// <summary>An amount above this is taken for a typing mistake.</summary>
    public const decimal MaxAmount = SaleService.MaxAmount;

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(Now));

    // ------------------------------------------------------------------ desk

    /// <summary>The counter of this computer, its open shift (the current shift report) and what the signed-in person may do.</summary>
    public async Task<CashDesk> GetDeskAsync(CancellationToken cancellationToken = default)
    {
        var session = DemandDesk();
        await using var db = dbFactory.CreateDbContext();
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var (counter, _) = await SaleService.TillAsync(db, context.Branch, cancellationToken);
        var policy = await SystemSettingsService.ReadCashPolicyAsync(db, cancellationToken);
        ShiftReport? report = null;
        CashierShift? last = null;
        if (counter is not null)
        {
            var open = await OpenOnAsync(db, counter.Id, tracking: false, cancellationToken);
            report = open is null ? null : await ReportAsync(db, open, cancellationToken);
            last = await LastClosedAsync(db, counter.Id, cancellationToken);
        }

        var canApprove = session.HasPermission(Permissions.SalesApproveCash);
        var toUse = counter is null && session.HasPermission(Permissions.SettingsManage) ? await FirstCounterAsync(db, context.Branch.Id, cancellationToken) : null;
        var hardware = SystemSettingsService.ReadHardware(await AppSettingsStore.ReadAsync(db,
            SystemSettingsService.HardwareKeys, cancellationToken));
        return new CashDesk(counter?.Name, policy, report, last?.CountedCash, last?.Number, last?.Id)
        {
            ReceiptPrinter = hardware.ReceiptPrinter,
            CashDrawer = hardware.CashDrawer,
            DrawerCommand = hardware.DrawerCommand,
            CanOpenShift = counter is not null && session.HasPermission(Permissions.SalesShift),
            CounterToUse = toUse?.Name,
            CanApprove = canApprove,
            CanSeeReports = session.HasPermission(Permissions.SalesCashReports),
            CanCloseShift = report is not null && session.HasPermission(Permissions.SalesShift)
                && (report.Shift.CashierUserId == session.UserId || canApprove),
        };
    }

    /// <summary>
    /// Makes this computer the branch's counter, so shifts are opened here: after an upgrade, a new computer or a renamed
    /// one. Another computer linked to the counter is unlinked; a shift still open on the counter continues here.
    /// </summary>
    public async Task<string> UseThisComputerAsCounterAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.SettingsManage);
        if (Workstation.IsRemote)
        {
            // A network counter must be registered with its key (Counters and Computers), or the server cannot trust it.
            throw new AppValidationException("Register this computer on the Counters and Computers page.");
        }

        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.SettingsManage, cancellationToken);
        var branch = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Branch;
        var counter = await FirstCounterAsync(db, branch.Id, cancellationToken)
            ?? throw new AppValidationException("This branch has no counter.");
        var machine = Check.NormalizeKey(BranchContext.MachineName);
        foreach (var other in await db.Terminals.Where(t => t.CounterId == counter.Id && t.NormalizedMachineName != machine).ToListAsync(cancellationToken))
        {
            other.AssignCounter(null);
        }

        var terminal = await db.Terminals.SingleOrDefaultAsync(t => t.NormalizedMachineName == machine, cancellationToken);
        if (terminal is not { IsActive: true })
        {
            await licenseGate.CheckComputerLimitAsync(db, terminal?.Id, cancellationToken);
        }

        if (terminal is null)
        {
            terminal = new Terminal(branch.Id, BranchContext.MachineName, BranchContext.MachineName, counter.Id);
            db.Terminals.Add(terminal);
        }
        else
        {
            terminal.AssignCounter(counter.Id);
            terminal.SetActive(true);
        }

        AuditTrail.Record(db, Now, actor.Session, AuditActions.SettingsChanged, nameof(Terminal), terminal.Id.ToString(),
            $"Computer {BranchContext.MachineName} is now {counter.Name}.");
        await db.SaveChangesAsync(cancellationToken);
        return counter.Name;
    }

    private static Task<Counter?> FirstCounterAsync(IAppDbContext db, Guid branchId, CancellationToken cancellationToken) =>
        db.Counters.AsNoTracking().Where(c => c.BranchId == branchId && c.IsActive).OrderBy(c => c.Code).FirstOrDefaultAsync(cancellationToken);

    /// <summary>A shift's report: the current shift report while it is open, the final closing report once closed.</summary>
    public async Task<ShiftReport> GetShiftReportAsync(Guid shiftId, CancellationToken cancellationToken = default)
    {
        var session = DemandDesk();
        await using var db = dbFactory.CreateDbContext();
        var shift = await db.CashierShifts.AsNoTracking().SingleOrDefaultAsync(s => s.Id == shiftId, cancellationToken)
            ?? throw new AppValidationException("This shift no longer exists.");
        if (shift.CashierUserId != session.UserId && !session.HasPermission(Permissions.SalesCashReports) && !session.HasPermission(Permissions.SalesApproveCash))
        {
            throw new PermissionDeniedException("You can see the report of your own shifts only.") { Permission = Permissions.SalesCashReports };
        }

        return await ReportAsync(db, shift, cancellationToken);
    }

    /// <summary>Records in the audit log that a shift report was printed.</summary>
    public async Task RecordReportPrintedAsync(Guid shiftId, CancellationToken cancellationToken = default)
    {
        var session = DemandDesk();
        await using var db = dbFactory.CreateDbContext();
        var number = await db.CashierShifts.AsNoTracking().Where(s => s.Id == shiftId).Select(s => s.Number).FirstOrDefaultAsync(cancellationToken)
            ?? throw new AppValidationException("This shift no longer exists.");
        AuditTrail.Record(db, Now, session, AuditActions.ShiftReportPrinted, nameof(CashierShift), shiftId.ToString(), $"Report of shift {number} printed.");
        await db.SaveChangesAsync(cancellationToken);
    }

    // ------------------------------------------------------------------ opening

    /// <summary>
    /// Opens a shift on this computer's counter with the cash counted in the drawer. Opening again while the same
    /// person's shift is open returns that shift (a double click opens one shift).
    /// </summary>
    public async Task<ShiftSummary> OpenShiftAsync(OpenShiftRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.SalesShift, cancellationToken);
        var count = CheckCount(request.Count);
        var notes = Notes(request.Notes);
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var counter = await CounterAsync(db, context, cancellationToken);
        if (await OpenOnAsync(db, counter.Id, tracking: false, cancellationToken) is { } existing)
        {
            return existing.CashierUserId == actor.User.Id
                ? await SummaryAsync(db, existing, cancellationToken)
                : throw new AppValidationException(
                    $"Shift {existing.Number} of {await NameAsync(db, existing.CashierUserId, cancellationToken)} is still open on {counter.Name}. "
                    + "It must be closed or handed over first.");
        }

        var last = await LastClosedAsync(db, counter.Id, cancellationToken);
        if (last?.CountedCash is { } previous && previous != count.Sum && notes is null)
        {
            throw new AppValidationException(
                $"The last shift ({last.Number}) closed with {Rs(previous)} in the drawer, but you counted {Rs(count.Sum)}. Count again, or write a note saying why.");
        }

        CashierShift shift;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            try
            {
                shift = await StartAsync(db, actor, context, counter.Id, actor.User.Id, count, previousShiftId: null, last?.CountedCash, notes, cancellationToken);
            }
            catch (DbUpdateException ex)
            {
                if (!await OpenOnAsync(dbFactory, counter.Id, cancellationToken))
                {
                    throw;
                }

                logger.LogInformation(ex, "A shift was opened on counter {Counter} at the same moment", counter.Name);
                throw new AppValidationException($"A shift was opened on {counter.Name} on another computer just now. Refresh the page.");
            }

            await transaction.CommitAsync(cancellationToken);
        }

        logger.LogInformation("{User} opened shift {Number} on {Counter} with {Cash}", actor.Session.Username, shift.Number, counter.Name, shift.OpeningFloat);
        return await SummaryAsync(db, shift, cancellationToken);
    }

    // ------------------------------------------------------------------ cash in and out

    /// <summary>
    /// Records cash put into or taken out of the drawer of this counter's open shift, with its journal entry. The same
    /// key returns the first entry (a double click records it once).
    /// </summary>
    public async Task<CashMovementItem> RecordMovementAsync(CashMovementRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        CheckKey(request.IdempotencyKey);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.SalesShift, cancellationToken);
        if (await MovementByKeyAsync(db, request.IdempotencyKey, cancellationToken) is { } done)
        {
            return done;
        }

        if (!Enum.IsDefined(request.Type) || CashMovement.PostedElsewhere(request.Type))
        {
            throw new AppValidationException("Choose what the cash is for.");
        }

        var amount = Amount(request.Amount, "The amount");
        if (amount == 0)
        {
            throw new AppValidationException("Type the amount of cash.");
        }

        var reason = Text(request.Reason, CashMovement.ReasonMaxLength) ?? CashText.DefaultReason(request.Type)
            ?? throw new AppValidationException(request.Type == CashMovementType.Expense ? "Say what the expense was for." : "Say what the cash was received for.");
        var reference = Text(request.Reference, CashMovement.ReferenceMaxLength);
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var counter = await CounterAsync(db, context, cancellationToken);
        var shift = await OpenOnAsync(db, counter.Id, tracking: false, cancellationToken)
            ?? throw new AppValidationException($"No shift is open on {counter.Name}. Open a shift first.");
        var policy = await SystemSettingsService.ReadCashPolicyAsync(db, cancellationToken);
        var approval = await ApproveAsync(db, actor, policy.NeedsApproval(request.Type, amount), ApprovalReason(request.Type, amount, policy),
            CashText.Of(request.Type), shift, request.Approval, cancellationToken);

        CashMovement movement;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            await EnsureCashAsync(db, shift, CashMovement.BringsCashIn(request.Type) ? 0m : amount, cancellationToken);
            movement = Guard.Domain(() => new CashMovement(shift.Id, request.Type, amount, reason, reference, Now, actor.User.Id, request.IdempotencyKey, approval?.Id));
            db.CashMovements.Add(movement);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex)
            {
                // The same entry was saved at the same moment by a second click (its key is unique): that entry stands.
                var first = await MovementByKeyAsync(dbFactory, request.IdempotencyKey, cancellationToken);
                if (first is null)
                {
                    throw;
                }

                logger.LogInformation(ex, "Cash movement {Key} was already recorded", request.IdempotencyKey);
                return first;
            }

            await PostMovementAsync(db, context, shift, movement, actor, cancellationToken);
            AuditTrail.Record(db, Now, actor.Session, AuditActions.CashMovementRecorded, nameof(CashMovement), movement.Id.ToString(),
                $"{CashText.Of(movement.Type)} {Rs(amount)} on shift {shift.Number}: {reason}" + (reference is null ? string.Empty : $" ({reference})")
                + Approved(approval) + ".");
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        logger.LogInformation("{User} recorded {Type} of {Amount} on shift {Shift}", actor.Session.Username, movement.Type, amount, shift.Number);
        return (await MovementByKeyAsync(db, request.IdempotencyKey, cancellationToken))!;
    }

    /// <summary>
    /// Corrects a cash entry typed by mistake with a reversing entry (the first entry stays). Only while its shift is
    /// open, and always with "Approve cash" (the person themselves or a manager).
    /// </summary>
    public async Task<CashMovementItem> ReverseMovementAsync(ReverseCashMovementRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        CheckKey(request.IdempotencyKey);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.SalesShift, cancellationToken);
        if (await MovementByKeyAsync(db, request.IdempotencyKey, cancellationToken) is { } done)
        {
            return done;
        }

        var reason = Text(request.Reason, CashMovement.ReasonMaxLength) ?? throw new AppValidationException("Say why the entry is corrected.");
        var original = await db.CashMovements.AsNoTracking().SingleOrDefaultAsync(m => m.Id == request.MovementId, cancellationToken)
            ?? throw new AppValidationException("This cash entry no longer exists.");
        var shift = await db.CashierShifts.AsNoTracking().SingleAsync(s => s.Id == original.CashierShiftId, cancellationToken);
        if (!shift.IsOpen)
        {
            throw new AppValidationException($"Shift {shift.Number} is closed, so its entries can no longer be corrected. Record a new entry on the current shift.");
        }

        if (original.IsReversal)
        {
            throw new AppValidationException("A correction cannot itself be corrected. Record the cash entry again instead.");
        }

        if (CashMovement.PostedElsewhere(original.Type))
        {
            throw new AppValidationException("This cash belongs to an entry of the Accounts page (a payment, a gift card or a voucher). Take it back there instead.");
        }

        if (await db.ExpensePayments.AnyAsync(p => p.CashMovementId == original.Id, cancellationToken))
        {
            // The expense and its drawer entry are corrected together, so the accounts and the drawer keep agreeing.
            throw new AppValidationException("This cash belongs to an expense. Reverse the expense on the Expenses page instead.");
        }

        if (await db.CashMovements.AnyAsync(m => m.ReversesMovementId == original.Id, cancellationToken))
        {
            throw new AppValidationException("This cash entry was already corrected.");
        }

        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var approval = await ApproveAsync(db, actor, needed: true, $"Correcting a cash entry of {Rs(original.Amount)} must be approved by a manager.",
            "Correct cash entry", shift, request.Approval, cancellationToken);

        CashMovement reversal;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            await EnsureCashAsync(db, shift, CashMovement.BringsCashIn(original.Type) ? original.Amount : 0m, cancellationToken);
            reversal = Guard.Domain(() => CashMovement.Reversal(original, reason, Now, actor.User.Id, request.IdempotencyKey, approval?.Id));
            db.CashMovements.Add(reversal);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex)
            {
                // A second click (same key) or another computer correcting the same entry at the same moment.
                var first = await MovementByKeyAsync(dbFactory, request.IdempotencyKey, cancellationToken);
                if (first is not null)
                {
                    logger.LogInformation(ex, "Correction {Key} was already recorded", request.IdempotencyKey);
                    return first;
                }

                throw new AppValidationException("This cash entry was already corrected.");
            }

            await PostMovementAsync(db, context, shift, reversal, actor, cancellationToken);
            AuditTrail.Record(db, Now, actor.Session, AuditActions.CashMovementReversed, nameof(CashMovement), reversal.Id.ToString(),
                $"Corrected {CashText.Of(original.Type).ToLowerInvariant()} of {Rs(original.Amount)} on shift {shift.Number}: {reason}{Approved(approval)}.");
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return (await MovementByKeyAsync(db, request.IdempotencyKey, cancellationToken))!;
    }

    // ------------------------------------------------------------------ closing and hand-over

    /// <summary>
    /// Closes a shift with the cash counted by hand: the difference from the expected cash is recorded and posted, and
    /// needs a manager above the shop's limit. Closing a shift that is already closed returns its closing report.
    /// </summary>
    public async Task<ShiftReport> CloseShiftAsync(CloseShiftRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.SalesShift, cancellationToken);
        var shift = await ShiftToCloseAsync(db, actor, request.ShiftId, cancellationToken);
        if (!shift.IsOpen)
        {
            return await ReportAsync(db, shift, cancellationToken);
        }

        var count = CheckCount(request.Count);
        var notes = Notes(request.Notes);
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var expected = (await TotalsAsync(db, shift, cancellationToken)).Expected;
        var approval = await DifferenceApprovalAsync(db, actor, shift, expected, count.Sum, notes, "Close shift", request.Approval, cancellationToken);
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            await CloseAsync(db, actor, context, shift, count, expected, notes, approval, cancellationToken);
            AuditTrail.Record(db, Now, actor.Session, AuditActions.ShiftClosed, nameof(CashierShift), shift.Id.ToString(),
                $"Shift {shift.Number} closed: expected {Rs(expected)}, counted {Rs(count.Sum)}" + DifferenceText(count.Sum - expected) + Approved(approval) + ".");
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        logger.LogInformation("{User} closed shift {Number}: expected {Expected}, counted {Counted}", actor.Session.Username, shift.Number, expected, count.Sum);
        return await ReportAsync(db, shift, cancellationToken);
    }

    /// <summary>
    /// Hands the drawer to another cashier: the cash is counted once, the shift closes with that count, and a new shift
    /// opens for the incoming cashier with the same cash. The incoming cashier confirms with their own password.
    /// </summary>
    public async Task<HandOverResult> HandOverAsync(HandOverShiftRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.SalesShift, cancellationToken);
        var shift = await ShiftToCloseAsync(db, actor, request.ShiftId, cancellationToken);
        if (!shift.IsOpen)
        {
            throw new AppValidationException($"Shift {shift.Number} is already closed.");
        }

        var count = CheckCount(request.Count);
        var notes = Notes(request.Notes);
        if (string.IsNullOrWhiteSpace(request.IncomingUsername) || string.IsNullOrEmpty(request.IncomingPassword))
        {
            throw new AppValidationException("The person taking over types their own username and password.");
        }

        if (User.NormalizeUsername(request.IncomingUsername) == User.NormalizeUsername(actor.User.Username))
        {
            throw new AppValidationException("Hand the drawer to another person: the person taking over types their own username and password.");
        }

        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var confirmation = await ManagerApprovals.VerifyAsync(db, passwordHasher, Now,
            new ManagerApprovalRequest(Permissions.SalesShift, "Take over the cash drawer", request.IncomingUsername, request.IncomingPassword, $"Shift {shift.Number}")
            {
                EntityType = nameof(CashierShift),
                EntityId = shift.Id.ToString(),
            },
            actor.User.Id, $"{actor.User.DisplayName} ({actor.User.Username})", cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (confirmation.Approval is not { } incoming)
        {
            throw new AppValidationException(confirmation.Error == ManagerApprovals.RefusedMessage || confirmation.Error is null
                ? "The username or password of the person taking over is incorrect, or they may not open shifts."
                : confirmation.Error.Replace("manager", "person taking over", StringComparison.Ordinal));
        }

        var expected = (await TotalsAsync(db, shift, cancellationToken)).Expected;
        var approval = await DifferenceApprovalAsync(db, actor, shift, expected, count.Sum, notes, "Hand over shift", request.Approval, cancellationToken);
        CashierShift next;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            await CloseAsync(db, actor, context, shift, count, expected, notes, approval, cancellationToken);
            next = await StartAsync(db, actor, context, shift.CounterId, incoming.ApprovedByUserId, count, shift.Id, count.Sum,
                $"Taken over from shift {shift.Number}", cancellationToken);
            AuditTrail.Record(db, Now, actor.Session, AuditActions.ShiftHandedOver, nameof(CashierShift), shift.Id.ToString(),
                $"Shift {shift.Number} handed over to {incoming.ApprovedByName} (shift {next.Number}): expected {Rs(expected)}, counted {Rs(count.Sum)}"
                + DifferenceText(count.Sum - expected) + Approved(approval) + ".");
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        logger.LogInformation("{User} handed shift {Number} over to {Incoming} ({Next})", actor.Session.Username, shift.Number, incoming.ApprovedByName, next.Number);
        return new HandOverResult(await ReportAsync(db, shift, cancellationToken), await SummaryAsync(db, next, cancellationToken));
    }

    // ------------------------------------------------------------------ for the till

    /// <summary>
    /// The open shift a sale or refund on this counter belongs to. When the shop requires shifts and none is open the
    /// sale is refused; a computer that is not set up as a counter sells without a shift (the till says so).
    /// </summary>
    internal static async Task<Guid?> ShiftForTillAsync(IAppDbContext db, Counter? counter, CancellationToken cancellationToken)
    {
        if (counter is null)
        {
            return null;
        }

        var open = await db.CashierShifts.AsNoTracking().Where(s => s.CounterId == counter.Id && s.Status == ShiftStatus.Open)
            .Select(s => (Guid?)s.Id).FirstOrDefaultAsync(cancellationToken);
        if (open is not null || !(await SystemSettingsService.ReadCashPolicyAsync(db, cancellationToken)).ShiftRequired)
        {
            return open;
        }

        throw new AppValidationException($"No shift is open on {counter.Name}. Open a shift first: count the cash in the drawer on the Cash and Shifts page.");
    }

    /// <summary>The open shift of a counter, for the till's status line.</summary>
    internal static async Task<(string Number, string Cashier)?> TillShiftAsync(IAppDbContext db, Counter? counter, CancellationToken cancellationToken)
    {
        if (counter is null)
        {
            return null;
        }

        var shift = await db.CashierShifts.AsNoTracking().Where(s => s.CounterId == counter.Id && s.Status == ShiftStatus.Open)
            .Select(s => new { s.Number, s.CashierUserId }).FirstOrDefaultAsync(cancellationToken);
        return shift is null ? null : (shift.Number, await NameAsync(db, shift.CashierUserId, cancellationToken));
    }

    // ------------------------------------------------------------------ posting

    private async Task<CashierShift> StartAsync(IAppDbContext db, Actor actor, BranchContext context, Guid counterId, Guid cashierUserId, CashCountInput count,
        Guid? previousShiftId, decimal? previousCash, string? notes, CancellationToken cancellationToken)
    {
        var number = await DocumentNumbers.NextAsync(db, context.Branch, DocumentType.CashierShift, cancellationToken);
        var shift = Guard.Domain(() =>
        {
            var created = new CashierShift(context.Branch.Id, counterId, cashierUserId, number, count.Sum, Now, Today);
            created.SetOpening(previousShiftId, previousCash, notes);
            return created;
        });
        db.CashierShifts.Add(shift);
        var opening = Guard.Domain(() => new CashCount(shift.Id, CashCountPurpose.Opening, count.Notes.Select(n => (n.Denomination, n.Quantity)), count.OtherAmount,
            Now, actor.User.Id));
        db.CashCounts.Add(opening);
        await db.SaveChangesAsync(cancellationToken);
        if (shift.OpeningDifference is { } difference && difference != 0)
        {
            // The cash changed while no shift was open: the ledger follows the cash actually in the drawer.
            await InventoryJournal.PostAsync(db, context.Branch.Id, shift.BusinessDate,
                $"{number}: opening cash differs from the last closing count by {Rs(difference)}", DocumentType.CashierShift, opening.Id,
                [new InventoryJournalLine(SystemAccounts.CashInShop, SystemAccounts.CashShortages, difference)], Now, actor.User.Id, cancellationToken);
        }

        if (previousShiftId is null)
        {
            AuditTrail.Record(db, Now, actor.Session, AuditActions.ShiftOpened, nameof(CashierShift), shift.Id.ToString(),
                $"Shift {number} opened with {Rs(shift.OpeningFloat)}" + (shift.OpeningDifference is { } d && d != 0 ? $" ({Rs(d)} against the last closing)" : string.Empty)
                + (notes is null ? "." : $": {notes}"));
        }

        await db.SaveChangesAsync(cancellationToken);
        return shift;
    }

    private async Task CloseAsync(IAppDbContext db, Actor actor, BranchContext context, CashierShift shift, CashCountInput count, decimal expected, string? notes,
        ManagerApproval? approval, CancellationToken cancellationToken)
    {
        // Inside the transaction (SQLite serialises writers): a sale or cash entry recorded while the cash was being
        // counted changes what is expected, so the count must be checked again.
        var now = (await TotalsAsync(db, shift, cancellationToken)).Expected;
        if (now != expected)
        {
            throw new AppValidationException($"A sale or a cash entry was recorded on shift {shift.Number} while the cash was counted. Check the expected cash and count again.");
        }

        var closing = Guard.Domain(() => new CashCount(shift.Id, CashCountPurpose.Closing, count.Notes.Select(n => (n.Denomination, n.Quantity)), count.OtherAmount,
            Now, actor.User.Id));
        db.CashCounts.Add(closing);
        Guard.Domain(() => shift.Close(expected, count.Sum, Now, actor.User.Id, notes, approval?.Id));
        await db.SaveChangesAsync(cancellationToken);
        var difference = count.Sum - expected;
        if (difference != 0)
        {
            await InventoryJournal.PostAsync(db, context.Branch.Id, Today,
                $"{shift.Number}: cash {(difference < 0 ? "short" : "over")} by {Rs(Math.Abs(difference))} at closing", DocumentType.CashierShift, closing.Id,
                [new InventoryJournalLine(SystemAccounts.CashInShop, SystemAccounts.CashShortages, difference)], Now, actor.User.Id, cancellationToken);
        }
    }

    private async Task PostMovementAsync(IAppDbContext db, BranchContext context, CashierShift shift, CashMovement movement, Actor actor,
        CancellationToken cancellationToken)
    {
        var (debit, credit) = movement.Type switch
        {
            CashMovementType.Deposit => (SystemAccounts.CashInShop, SystemAccounts.OwnersCapital),
            CashMovementType.Withdrawal => (SystemAccounts.OwnersDrawings, SystemAccounts.CashInShop),
            CashMovementType.Receipt => (SystemAccounts.CashInShop, SystemAccounts.OtherIncome),
            CashMovementType.Expense => (SystemAccounts.CashExpenses, SystemAccounts.CashInShop),
            CashMovementType.PettyCash => (SystemAccounts.PettyCash, SystemAccounts.CashInShop),
            CashMovementType.BankDeposit => (SystemAccounts.Bank, SystemAccounts.CashInShop),
            _ => throw new InvalidOperationException($"Unknown cash movement {movement.Type}."),
        };
        var description = $"{shift.Number}: {CashText.Of(movement.Type).ToLowerInvariant()}{(movement.IsReversal ? " corrected" : string.Empty)} - {movement.Reason}";
        await InventoryJournal.PostAsync(db, context.Branch.Id, Today, description, DocumentType.CashierShift, movement.Id,
            [movement.IsReversal ? new InventoryJournalLine(credit, debit, movement.Amount) : new InventoryJournalLine(debit, credit, movement.Amount)],
            Now, actor.User.Id, cancellationToken);
    }

    // ------------------------------------------------------------------ approvals

    /// <summary>Null when nothing needs approving or the person holds "Approve cash"; otherwise checks the manager's credentials.</summary>
    private async Task<ManagerApproval?> ApproveAsync(IAppDbContext db, Actor actor, bool needed, string reason, string action, CashierShift shift,
        ManagerApprovalRequest? approval, CancellationToken cancellationToken)
    {
        if (!needed || actor.Permissions.Contains(Permissions.SalesApproveCash))
        {
            return null;
        }

        if (approval is null)
        {
            throw new ManagerApprovalRequiredException(reason + " Ask a manager to approve.", Permissions.SalesApproveCash);
        }

        var outcome = await ManagerApprovals.VerifyAsync(db, passwordHasher, Now,
            approval with
            {
                Permission = Permissions.SalesApproveCash,
                Action = action,
                EntityType = nameof(CashierShift),
                EntityId = shift.Id.ToString(),
            },
            actor.User.Id, $"{actor.User.DisplayName} ({actor.User.Username})", cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return outcome.Approval ?? throw new AppValidationException(outcome.Error!);
    }

    private async Task<ManagerApproval?> DifferenceApprovalAsync(IAppDbContext db, Actor actor, CashierShift shift, decimal expected, decimal counted,
        string? notes, string action, ManagerApprovalRequest? approval, CancellationToken cancellationToken)
    {
        var difference = counted - expected;
        if (difference != 0 && notes is null)
        {
            throw new AppValidationException(
                $"{DifferenceSentence(difference)} Count again, or write a note saying why.");
        }

        var policy = await SystemSettingsService.ReadCashPolicyAsync(db, cancellationToken);
        return await ApproveAsync(db, actor, policy.DifferenceNeedsApproval(difference),
            DifferenceSentence(difference) + (policy.DifferenceLimit == 0
                ? " Any difference must be approved."
                : $" Differences above {Rs(policy.DifferenceLimit)} must be approved."),
            action, shift, approval, cancellationToken);
    }

    private static string ApprovalReason(CashMovementType type, decimal amount, CashPolicy policy) => type switch
    {
        CashMovementType.Deposit => $"Putting cash into the drawer ({Rs(amount)}) must be approved.",
        CashMovementType.Withdrawal => $"Taking cash out of the drawer ({Rs(amount)}) must be approved.",
        CashMovementType.PettyCash => $"Moving cash to petty cash ({Rs(amount)}) must be approved.",
        CashMovementType.BankDeposit => $"Taking cash to the bank ({Rs(amount)}) must be approved.",
        _ => policy.ExpenseApprovalLimit == 0
            ? $"Every expense paid from the drawer must be approved ({Rs(amount)})."
            : $"Expenses above {Rs(policy.ExpenseApprovalLimit)} must be approved ({Rs(amount)}).",
    };

    // ------------------------------------------------------------------ reading

    private static async Task<ShiftSummary> SummaryAsync(IAppDbContext db, CashierShift shift, CancellationToken cancellationToken) =>
        Summary(shift, await TotalsAsync(db, shift, cancellationToken), await NamesAsync(db, shift, cancellationToken));

    private static ShiftSummary Summary(CashierShift shift, DrawerTotals totals, ShiftNames names) =>
        new(shift.Id, shift.Number, names.Counter, shift.CashierUserId, names.Cashier, shift.Status, shift.BusinessDate, shift.OpenedAtUtc, shift.ClosedAtUtc,
            totals, shift.CountedCash, shift.CashDifference, shift.OpeningDifference, names.ClosedBy, names.ApprovedBy,
            string.Join(" ", new[] { shift.OpeningNotes, shift.Notes }.Where(n => !string.IsNullOrWhiteSpace(n))) is { Length: > 0 } text ? text : null,
            names.Previous, names.Next);

    private sealed record ShiftNames(string Counter, string Cashier, string? ClosedBy, string? ApprovedBy, string? Previous, string? Next);

    private static async Task<ShiftNames> NamesAsync(IAppDbContext db, CashierShift shift, CancellationToken cancellationToken)
    {
        var counter = await db.Counters.AsNoTracking().IgnoreQueryFilters().Where(c => c.Id == shift.CounterId).Select(c => c.Name).FirstOrDefaultAsync(cancellationToken)
            ?? "Counter";
        var approvedBy = shift.ApprovalId is { } approvalId
            ? await db.ManagerApprovals.AsNoTracking().Where(a => a.Id == approvalId).Select(a => a.ApprovedByName).FirstOrDefaultAsync(cancellationToken)
            : null;
        var previous = shift.PreviousShiftId is { } previousId
            ? await db.CashierShifts.AsNoTracking().Where(s => s.Id == previousId).Select(s => s.Number).FirstOrDefaultAsync(cancellationToken)
            : null;
        var next = await db.CashierShifts.AsNoTracking().Where(s => s.PreviousShiftId == shift.Id).Select(s => s.Number).FirstOrDefaultAsync(cancellationToken);
        return new ShiftNames(counter, await NameAsync(db, shift.CashierUserId, cancellationToken),
            shift.ClosedByUserId is { } closedBy ? await NameAsync(db, closedBy, cancellationToken) : null, approvedBy, previous, next);
    }

    internal static async Task<string> NameAsync(IAppDbContext db, Guid userId, CancellationToken cancellationToken) =>
        await db.Users.AsNoTracking().IgnoreQueryFilters().Where(u => u.Id == userId).Select(u => u.DisplayName).FirstOrDefaultAsync(cancellationToken) ?? "Unknown";

    private static async Task<ShiftReport> ReportAsync(IAppDbContext db, CashierShift shift, CancellationToken cancellationToken)
    {
        var summary = await SummaryAsync(db, shift, cancellationToken);
        var shiftIds = new[] { shift.Id };
        var takings = await CashFigures.TakingsAsync(db, shiftIds, cancellationToken);
        var payments = await CashFigures.PaymentMethodsAsync(db, takings, cancellationToken);
        var movements = await MovementsAsync(db, db.CashMovements.Where(m => m.CashierShiftId == shift.Id), cancellationToken);
        var counts = await db.CashCounts.AsNoTracking().Include(c => c.Lines).Where(c => c.CashierShiftId == shift.Id).ToListAsync(cancellationToken);
        var counters = new Dictionary<Guid, string>();
        foreach (var userId in counts.Select(c => c.UserId).Distinct())
        {
            counters[userId] = await NameAsync(db, userId, cancellationToken);
        }

        CashCountView? View(CashCountPurpose purpose) => counts.FirstOrDefault(c => c.Purpose == purpose) is { } count
            ? new CashCountView(purpose, count.CountedAtUtc, counters[count.UserId],
                [.. count.Lines.OrderByDescending(l => l.Denomination).Select(l => new CashNoteCount(l.Denomination, l.Quantity))], count.OtherAmount, count.Total)
            : null;
        return new ShiftReport(summary, payments, takings.Sales.Count, takings.Sales.Sum(s => s.Pieces), takings.Sales.Sum(s => s.GrandTotal), takings.Returns.Count,
            takings.Returns.Sum(r => r.RefundTotal), movements, View(CashCountPurpose.Opening), View(CashCountPurpose.Closing));
    }

    private static async Task<List<CashMovementItem>> MovementsAsync(IAppDbContext db, IQueryable<CashMovement> query, CancellationToken cancellationToken)
    {
        var rows = await query.AsNoTracking().OrderBy(m => m.OccurredAtUtc).ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return [];
        }

        var ids = rows.Select(m => m.Id).ToList();
        var reversed = (await db.CashMovements.AsNoTracking().Where(m => m.ReversesMovementId != null && ids.Contains(m.ReversesMovementId.Value))
            .Select(m => m.ReversesMovementId!.Value).ToListAsync(cancellationToken)).ToHashSet();
        var approvalIds = rows.Where(m => m.ApprovalId != null).Select(m => m.ApprovalId!.Value).ToList();
        var approvals = await db.ManagerApprovals.AsNoTracking().Where(a => approvalIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.ApprovedByName, cancellationToken);
        var names = new Dictionary<Guid, string>();
        foreach (var userId in rows.Select(m => m.UserId).Distinct())
        {
            names[userId] = await NameAsync(db, userId, cancellationToken);
        }

        return [.. rows.Select(m => new CashMovementItem(m.Id, m.OccurredAtUtc, m.Type, m.Amount, m.DrawerEffect, m.Reason, m.Reference, names[m.UserId],
            m.ApprovalId is { } a ? approvals.GetValueOrDefault(a) : null, m.IsReversal, reversed.Contains(m.Id)))];
    }

    private static async Task<CashMovementItem?> MovementByKeyAsync(IAppDbContext db, Guid key, CancellationToken cancellationToken) =>
        (await MovementsAsync(db, db.CashMovements.Where(m => m.IdempotencyKey == key), cancellationToken)).FirstOrDefault();

    private static async Task<CashMovementItem?> MovementByKeyAsync(IAppDbContextFactory factory, Guid key, CancellationToken cancellationToken)
    {
        await using var db = factory.CreateDbContext();
        return await MovementByKeyAsync(db, key, cancellationToken);
    }

    internal static async Task<DrawerTotals> TotalsAsync(IAppDbContext db, CashierShift shift, CancellationToken cancellationToken) =>
        (await CashFigures.DrawerTotalsAsync(db, [shift], cancellationToken))[shift.Id];

    /// <summary>The open shift whose drawer is on this computer, with its counter; null when there is none.</summary>
    internal static async Task<(CashierShift Shift, Counter Counter)?> OpenHereAsync(IAppDbContext db, Branch branch, CancellationToken cancellationToken) =>
        (await SaleService.TillAsync(db, branch, cancellationToken)).Counter is { } counter
        && await OpenOnAsync(db, counter.Id, tracking: false, cancellationToken) is { } shift
            ? (shift, counter)
            : null;

    private static async Task<CashierShift?> OpenOnAsync(IAppDbContext db, Guid counterId, bool tracking, CancellationToken cancellationToken)
    {
        var query = db.CashierShifts.Where(s => s.CounterId == counterId && s.Status == ShiftStatus.Open);
        return await (tracking ? query : query.AsNoTracking()).FirstOrDefaultAsync(cancellationToken);
    }

    private static async Task<bool> OpenOnAsync(IAppDbContextFactory factory, Guid counterId, CancellationToken cancellationToken)
    {
        await using var db = factory.CreateDbContext();
        return await OpenOnAsync(db, counterId, tracking: false, cancellationToken) is not null;
    }

    private static Task<CashierShift?> LastClosedAsync(IAppDbContext db, Guid counterId, CancellationToken cancellationToken) =>
        db.CashierShifts.AsNoTracking().Where(s => s.CounterId == counterId && s.Status == ShiftStatus.Closed)
            .OrderByDescending(s => s.ClosedAtUtc).ThenByDescending(s => s.Number).FirstOrDefaultAsync(cancellationToken);

    private static async Task<Counter> CounterAsync(IAppDbContext db, BranchContext context, CancellationToken cancellationToken) =>
        (await SaleService.TillAsync(db, context.Branch, cancellationToken)).Counter
        ?? throw new AppValidationException("This computer is not set up as a counter, so no shift can be opened here.");

    /// <summary>The shift (tracked), refusing a person who is neither its cashier nor allowed to approve cash.</summary>
    private static async Task<CashierShift> ShiftToCloseAsync(IAppDbContext db, Actor actor, Guid shiftId, CancellationToken cancellationToken)
    {
        var shift = await db.CashierShifts.SingleOrDefaultAsync(s => s.Id == shiftId, cancellationToken)
            ?? throw new AppValidationException("This shift no longer exists.");
        if (shift.IsOpen && shift.CashierUserId != actor.User.Id && !actor.Permissions.Contains(Permissions.SalesApproveCash))
        {
            throw new PermissionDeniedException(
                $"Shift {shift.Number} belongs to {await NameAsync(db, shift.CashierUserId, cancellationToken)}. Only they or a manager with \"Approve cash\" can close it.")
            {
                Permission = Permissions.SalesApproveCash,
            };
        }

        return shift;
    }

    /// <summary>Refuses paying out more cash than should be in the drawer of <paramref name="shiftId"/> (a cash refund).</summary>
    internal static async Task EnsureDrawerCashAsync(IAppDbContext db, Guid shiftId, decimal takingOut, CancellationToken cancellationToken) =>
        await EnsureCashAsync(db, await db.CashierShifts.AsNoTracking().SingleAsync(s => s.Id == shiftId, cancellationToken), takingOut, cancellationToken);

    /// <summary>Refuses taking out more cash than should be in the drawer.</summary>
    private static async Task EnsureCashAsync(IAppDbContext db, CashierShift shift, decimal takingOut, CancellationToken cancellationToken)
    {
        if (takingOut == 0)
        {
            return;
        }

        var expected = (await TotalsAsync(db, shift, cancellationToken)).Expected;
        if (takingOut > expected)
        {
            throw new AppValidationException($"Only {Rs(Math.Max(expected, 0))} should be in the drawer, so {Rs(takingOut)} cannot be paid out of it.");
        }
    }

    // ------------------------------------------------------------------ checks

    private AuthenticatedUser DemandDesk()
    {
        var session = userContext.DemandAuthenticated();
        return session.HasPermission(Permissions.SalesShift) || session.HasPermission(Permissions.SalesCashReports) || session.HasPermission(Permissions.SalesApproveCash)
            ? session
            : userContext.Demand(Permissions.SalesShift);
    }

    internal static CashCountInput CheckCount(CashCountInput? count)
    {
        if (count is null)
        {
            throw new AppValidationException("Count the cash in the drawer.");
        }

        var notes = count.Notes ?? [];
        foreach (var note in notes)
        {
            if (!CashDenominations.IsValid(note.Denomination))
            {
                throw new AppValidationException("A note or coin value must be a positive amount in rupees.");
            }

            if (note.Quantity is < 0 or > CashCount.MaxPieces)
            {
                throw new AppValidationException($"Type how many Rs {note.Denomination.ToString("#,##0.##", CultureInfo.InvariantCulture)} notes there are.");
            }
        }

        if (notes.GroupBy(n => n.Denomination).Any(g => g.Count() > 1))
        {
            throw new AppValidationException("Each note value can be counted once.");
        }

        Amount(count.OtherAmount, "Coins and other notes");
        var checkedCount = new CashCountInput([.. notes.Where(n => n.Quantity > 0)], count.OtherAmount);
        return checkedCount.Sum > MaxAmount ? throw new AppValidationException("The cash counted is too large. Check the numbers.") : checkedCount;
    }

    private static decimal Amount(decimal amount, string what) =>
        amount < 0 || amount > MaxAmount || decimal.Round(amount, 2) != amount
            ? throw new AppValidationException($"{what} must be an amount in rupees (up to 2 decimals).")
            : amount;

    private static void CheckKey(Guid key)
    {
        if (key == Guid.Empty)
        {
            throw new ArgumentException("The cash entry needs its key.", nameof(key));
        }
    }

    private static string? Notes(string? notes) => Text(notes, CashierShift.NotesMaxLength);

    private static string? Text(string? text, int maxLength) =>
        string.IsNullOrWhiteSpace(text) ? null : PurchaseText.Truncate(text.Trim(), maxLength);

    internal static string Rs(decimal amount) => TillMath.Rs(amount);

    private static string DifferenceSentence(decimal difference) =>
        difference < 0 ? $"The cash is {Rs(-difference)} short." : $"There is {Rs(difference)} more cash than expected.";

    private static string DifferenceText(decimal difference) =>
        difference == 0 ? string.Empty : difference < 0 ? $" ({Rs(-difference)} short)" : $" ({Rs(difference)} over)";

    private static string Approved(ManagerApproval? approval) => approval is null ? string.Empty : $", approved by {approval.ApprovedByName}";
}
