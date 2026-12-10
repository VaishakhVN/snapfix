using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Shops.Domain;

/// <summary>What happened to a closure (ADR 0006, decision 10).</summary>
public enum ClosureChangeAction
{
    Created,
    Updated,
    Deleted,
}

/// <summary>The values of a closure at one moment. The reason is the shop's own note, never customer data.</summary>
public sealed record ClosureValues(DateOnly FirstDate, DateOnly LastDate, int? StartMinute, int? EndMinute, string? Reason)
{
    public static ClosureValues Of(ShopClosure closure) =>
        new(closure.FirstDate, closure.LastDate, closure.StartMinute, closure.EndMinute, closure.Reason);
}

/// <summary>
/// One change to a closure, written in the same transaction as the change. Append-only: a database
/// trigger refuses UPDATE, DELETE and TRUNCATE.
/// </summary>
public sealed class ClosureChange : ITenantOwned
{
    private ClosureChange()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid ClosureId { get; private set; }

    public ClosureChangeAction Action { get; private set; }

    public Guid ActorUserId { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public DateOnly? BeforeFirstDate { get; private set; }

    public DateOnly? BeforeLastDate { get; private set; }

    public int? BeforeStartMinute { get; private set; }

    public int? BeforeEndMinute { get; private set; }

    public string? BeforeReason { get; private set; }

    public DateOnly? AfterFirstDate { get; private set; }

    public DateOnly? AfterLastDate { get; private set; }

    public int? AfterStartMinute { get; private set; }

    public int? AfterEndMinute { get; private set; }

    public string? AfterReason { get; private set; }

    public static ClosureChange Record(
        Guid tenantId, Guid closureId, ClosureChangeAction action, Guid actorUserId, DateTimeOffset occurredAt,
        ClosureValues? before, ClosureValues? after)
    {
        if (tenantId == Guid.Empty || closureId == Guid.Empty || actorUserId == Guid.Empty)
        {
            throw new ArgumentException("Tenant, closure and actor are required.");
        }

        if ((before is null) != (action == ClosureChangeAction.Created)
            || (after is null) != (action == ClosureChangeAction.Deleted))
        {
            throw new ArgumentException("Before and after values must match the action.", nameof(action));
        }

        return new ClosureChange
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ClosureId = closureId,
            Action = action,
            ActorUserId = actorUserId,
            OccurredAt = occurredAt,
            BeforeFirstDate = before?.FirstDate,
            BeforeLastDate = before?.LastDate,
            BeforeStartMinute = before?.StartMinute,
            BeforeEndMinute = before?.EndMinute,
            BeforeReason = before?.Reason,
            AfterFirstDate = after?.FirstDate,
            AfterLastDate = after?.LastDate,
            AfterStartMinute = after?.StartMinute,
            AfterEndMinute = after?.EndMinute,
            AfterReason = after?.Reason,
        };
    }
}
