using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Identity.Contracts;
using SnapFix.Api.Modules.WorkOrders.Contracts;
using SnapFix.Api.Modules.WorkOrders.Domain;

namespace SnapFix.Api.Modules.WorkOrders;

/// <summary>How a change to a work order ended (ADR 0025).</summary>
internal enum ChangeOutcome
{
    Changed,

    /// <summary>Assigning the technician who already holds the work order. Nothing was written.</summary>
    Unchanged,
    NotFound,

    /// <summary>A technician-only action by someone who is neither the assignee nor an owner.</summary>
    NotTheTechnician,

    /// <summary>A staff account tried to assign, reassign or unassign a technician, itself included. Nothing was written.</summary>
    AssignmentRequiresOwner,

    /// <summary>The caller's version is not the current one. Nothing was written.</summary>
    Stale,

    /// <summary>The status has no such transition, so it is refused whatever the caller.</summary>
    TransitionNotAllowed,

    /// <summary>The device has been collected, so the work order takes no more assignments.</summary>
    Finished,

    /// <summary>The work order is closed.</summary>
    Closed,

    /// <summary>The kind of note does not belong to the status.</summary>
    NoteNotAllowed,

    /// <summary>A note of the kind this phase requires, or an assignee, is missing.</summary>
    PrerequisiteMissing,

    /// <summary>The account may not be given work.</summary>
    TechnicianNotAssignable,

    /// <summary>
    /// The work order has an open draft or confirmed estimate. Ready for collection waits until staff discard or withdraw it
    /// (ADR 0026, section 12).
    /// </summary>
    EstimateOpen,

    /// <summary>
    /// A repair cannot start, and a repaired return cannot be made, without the customer's approved estimate (ADR 0026, section 12).
    /// </summary>
    EstimateApprovalRequired,

    /// <summary>
    /// The approved estimate lists parts that are not all reserved, used or waived, so the repair waits (ADR 0027, decision 12).
    /// </summary>
    PartsNotReserved,

    /// <summary>The outcome or the collector's name does not fit this transition.</summary>
    InvalidInput,
}

/// <param name="Outcome">How the change ended.</param>
/// <param name="WorkOrder">The work order as it stands after the change, or as it was when it was refused.</param>
/// <param name="Note">The note that was added, if one was.</param>
/// <param name="Detail">For a refusal: the current status, or the missing prerequisite.</param>
/// <param name="Errors">For an invalid input: the field errors.</param>
internal sealed record ChangeResult(
    ChangeOutcome Outcome,
    WorkOrder? WorkOrder = null,
    WorkOrderNote? Note = null,
    string? Detail = null,
    IReadOnlyDictionary<string, string[]>? Errors = null);

/// <summary>
/// The staff changes to a work order (ADR 0025). Each runs in its request's transaction: the tenant filter commits on
/// success and rolls back on any refusal. The work order's row is locked before anything is checked, and the version the
/// caller saw is compared under that lock. Lock order: the work order, then the assignee's account (shared).
/// </summary>
internal sealed class WorkOrderCommands(
    AppDbContext db, ITenantContext tenant, IStaffDirectory staff, IRepairAuthority estimates, TimeProvider time)
{
    public async Task<ChangeResult> AssignAsync(
        Guid id, long expectedVersion, Guid? technicianUserId, Guid actorUserId, bool actorIsOwner, CancellationToken cancellationToken)
    {
        var work = await LockAsync(id, cancellationToken);
        if (work is null)
        {
            return new ChangeResult(ChangeOutcome.NotFound);
        }

        // Assignment is owner-only (ADR 0025, decision 5). It is checked after the lock, as the technician's checks are, and
        // before the version, so a staff account is refused whatever version it sends. Nothing is written.
        if (!actorIsOwner)
        {
            return new ChangeResult(ChangeOutcome.AssignmentRequiresOwner, work);
        }

        if (work.Version != expectedVersion)
        {
            return Stale(work);
        }

        if (!WorkOrderRules.AcceptsAssignment(work.Status))
        {
            return new ChangeResult(ChangeOutcome.Finished, work, Detail: work.Status.ToString());
        }

        if (technicianUserId == work.TechnicianUserId)
        {
            return new ChangeResult(ChangeOutcome.Unchanged, work);
        }

        if (technicianUserId is { } technician && !await staff.TryLockAssignableAsync(technician, cancellationToken))
        {
            return new ChangeResult(ChangeOutcome.TechnicianNotAssignable, work);
        }

        var change = work.Assign(technicianUserId, actorUserId, time.GetUtcNow());
        db.Add(change.Event);
        await db.SaveChangesAsync(cancellationToken);
        return new ChangeResult(ChangeOutcome.Changed, work);
    }

    public async Task<ChangeResult> AddNoteAsync(
        Guid id, long expectedVersion, NoteKind kind, string body, Guid actorUserId, bool actorIsOwner, CancellationToken cancellationToken)
    {
        var work = await LockAsync(id, cancellationToken);
        if (work is null)
        {
            return new ChangeResult(ChangeOutcome.NotFound);
        }

        if (WorkOrderRules.ActorForNote(kind) == TransitionActor.Technician && !MayActAsTechnician(work, actorUserId, actorIsOwner))
        {
            return new ChangeResult(ChangeOutcome.NotTheTechnician, work);
        }

        if (work.Version != expectedVersion)
        {
            return Stale(work);
        }

        if (work.Status == WorkOrderStatus.Closed)
        {
            return new ChangeResult(ChangeOutcome.Closed, work);
        }

        if (!WorkOrderRules.AcceptsNote(work.Status, kind))
        {
            return new ChangeResult(ChangeOutcome.NoteNotAllowed, work, Detail: work.Status.ToString());
        }

        var change = work.AddNote(kind, body, actorUserId, time.GetUtcNow());
        db.Add(change.Event);
        db.Add(change.Note!);
        await db.SaveChangesAsync(cancellationToken);
        return new ChangeResult(ChangeOutcome.Changed, work, change.Note);
    }

    public async Task<ChangeResult> TransitionAsync(
        Guid id,
        long expectedVersion,
        WorkOrderStatus to,
        RepairOutcome? outcome,
        string? collectorName,
        Guid actorUserId,
        bool actorIsOwner,
        CancellationToken cancellationToken)
    {
        var work = await LockAsync(id, cancellationToken);
        if (work is null)
        {
            return new ChangeResult(ChangeOutcome.NotFound);
        }

        var rule = WorkOrderRules.Find(work.Status, to);
        if (rule is null)
        {
            return new ChangeResult(ChangeOutcome.TransitionNotAllowed, work, Detail: work.Status.ToString());
        }

        if (rule.Actor == TransitionActor.Technician && !MayActAsTechnician(work, actorUserId, actorIsOwner))
        {
            return new ChangeResult(ChangeOutcome.NotTheTechnician, work);
        }

        if (work.Version != expectedVersion)
        {
            return Stale(work);
        }

        if (InputErrors(rule, outcome, collectorName) is { } errors)
        {
            return new ChangeResult(ChangeOutcome.InvalidInput, work, Errors: errors);
        }

        // Entering ready for collection, with either outcome, is refused while a draft or a confirmed estimate is open (ADR 0026,
        // section 12). Staff discard or withdraw it first. The read runs under the work order's lock, which every estimate write takes
        // first, so the estimate state it sees is stable.
        if (to == WorkOrderStatus.ReadyForCollection && await estimates.HasOpenEstimateAsync(id, cancellationToken))
        {
            return new ChangeResult(ChangeOutcome.EstimateOpen, work);
        }

        if (rule.NeedsAssignee && work.TechnicianUserId is null)
        {
            return new ChangeResult(ChangeOutcome.PrerequisiteMissing, work, Detail: "assignee");
        }

        if (rule.NeedsNote is { } needed && !await HasNoteInPhaseAsync(work, needed, cancellationToken))
        {
            return new ChangeResult(ChangeOutcome.PrerequisiteMissing, work, Detail: NoteDetail(needed));
        }

        // Repair starts, and a repaired return, need the customer's approved estimate (ADR 0026, section 12). The authority is read
        // under the work order's lock, as the open-estimate check above is.
        var needsAuthority = to == WorkOrderStatus.InRepair
            || (to == WorkOrderStatus.ReadyForCollection && outcome == RepairOutcome.Repaired);
        if (needsAuthority && !await estimates.HasAuthorityAsync(id, cancellationToken))
        {
            return new ChangeResult(ChangeOutcome.EstimateApprovalRequired, work);
        }

        // The repair waits for its parts: every approved quantity must be reserved, used or waived before it starts, or starts again
        // (ADR 0027, decision 12). A repaired return from a status other than InRepair would pass this by, so it is held to the same
        // rule. Work already in repair may finish: what it did not use goes back when it closes.
        if (needsAuthority && work.Status != WorkOrderStatus.InRepair && await estimates.HasShortfallAsync(id, cancellationToken))
        {
            return new ChangeResult(ChangeOutcome.PartsNotReserved, work);
        }

        // An unrepaired return withdraws the approved estimate, and closing completes it, in this same change. The event names it.
        EndedEstimate? ended = null;
        if (to == WorkOrderStatus.ReadyForCollection && outcome == RepairOutcome.NotRepaired)
        {
            ended = await estimates.EndAuthorityAsync(id, AuthorityEnd.ReturnedUnrepaired, actorUserId, cancellationToken);
        }
        else if (to == WorkOrderStatus.Closed)
        {
            ended = await estimates.EndAuthorityAsync(id, AuthorityEnd.Completed, actorUserId, cancellationToken);
        }

        var change = work.MoveTo(to, outcome, collectorName, actorUserId, time.GetUtcNow(), ended);
        db.Add(change.Event);
        await db.SaveChangesAsync(cancellationToken);
        return new ChangeResult(ChangeOutcome.Changed, work);
    }

    /// <summary>Whether this caller may act as the technician: the assignee, or an owner.</summary>
    internal static bool MayActAsTechnician(WorkOrder work, Guid actorUserId, bool actorIsOwner) =>
        actorIsOwner || work.TechnicianUserId == actorUserId;

    /// <summary>Whether this phase (the time since its status was entered) has a note of the kind.</summary>
    internal static bool HasNoteInPhase(IEnumerable<WorkOrderNote> notes, WorkOrder work, NoteKind kind) =>
        notes.Any(note => note.Kind == kind && note.Version > work.StatusVersion);

    private async Task<bool> HasNoteInPhaseAsync(WorkOrder work, NoteKind kind, CancellationToken cancellationToken) =>
        await db.Set<WorkOrderNote>().AsNoTracking()
            .AnyAsync(note => note.WorkOrderId == work.Id && note.Kind == kind && note.Version > work.StatusVersion, cancellationToken);

    /// <summary>Takes the work order's row lock, then reads it as it is once the lock is held.</summary>
    private async Task<WorkOrder?> LockAsync(Guid id, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM work_orders WHERE tenant_id = {tenantId} AND id = {id} FOR UPDATE", cancellationToken);
        return await db.Set<WorkOrder>().SingleOrDefaultAsync(w => w.TenantId == tenantId && w.Id == id, cancellationToken);
    }

    private static ChangeResult Stale(WorkOrder work) => new(ChangeOutcome.Stale, work);

    private static Dictionary<string, string[]>? InputErrors(TransitionRule rule, RepairOutcome? outcome, string? collectorName)
    {
        Dictionary<string, string[]> errors = [];
        if (rule.NeedsOutcome)
        {
            if (outcome is null)
            {
                errors["outcome"] = ["Say whether the device was repaired or not."];
            }
            else if (rule.Outcomes is { } allowed && !allowed.Contains(outcome.Value))
            {
                errors["outcome"] = ["Work that has not been diagnosed can only be returned not repaired."];
            }
        }
        else if (outcome is not null)
        {
            errors["outcome"] = ["An outcome is recorded only when the work is ready for collection."];
        }

        if (rule.NeedsCollectorName)
        {
            var name = collectorName?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > WorkOrder.MaxCollectorNameLength)
            {
                errors["collectorName"] = [$"Enter the collector's name, up to {WorkOrder.MaxCollectorNameLength} characters."];
            }
        }
        else if (collectorName is not null)
        {
            errors["collectorName"] = ["A collector's name is recorded only at collection."];
        }

        return errors.Count == 0 ? null : errors;
    }

    internal static string NoteDetail(NoteKind kind) => kind switch
    {
        NoteKind.Diagnosis => "diagnosis-note",
        NoteKind.Repair => "repair-note",
        _ => "general-note",
    };
}
