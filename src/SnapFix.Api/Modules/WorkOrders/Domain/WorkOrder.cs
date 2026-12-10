using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.WorkOrders.Domain;

public enum WorkOrderStatus
{
    Intake,
}

/// <summary>
/// The shop's work for one device, made when a customer checks in for a confirmed appointment (ADR 0024). It links what
/// staff reviewed and copies none of the customer's text: its intake is read as it counted at
/// <see cref="ReviewedThroughSequence"/>.
/// </summary>
public sealed class WorkOrder : ITenantOwned
{
    private WorkOrder()
    {
    }

    public WorkOrder(
        Guid id, Guid tenantId, Guid appointmentId, Guid conversationId, Guid customerId, long reviewedThroughSequence,
        Guid checkedInByUserId, DateTimeOffset checkedInAt)
    {
        if (checkedInByUserId == Guid.Empty)
        {
            throw new ArgumentException("Only a person can check in.", nameof(checkedInByUserId));
        }

        if (reviewedThroughSequence < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(reviewedThroughSequence), "A review is 0 or a revision.");
        }

        Id = id;
        TenantId = tenantId;
        AppointmentId = appointmentId;
        ConversationId = conversationId;
        CustomerId = customerId;
        ReviewedThroughSequence = reviewedThroughSequence;
        Status = WorkOrderStatus.Intake;
        CheckedInByUserId = checkedInByUserId;
        CheckedInAt = checkedInAt;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    /// <summary>Unique within the shop: one work order per appointment.</summary>
    public Guid AppointmentId { get; private set; }

    public Guid ConversationId { get; private set; }

    public Guid CustomerId { get; private set; }

    /// <summary>The highest intake revision staff reviewed; 0 if the intake was empty.</summary>
    public long ReviewedThroughSequence { get; private set; }

    public WorkOrderStatus Status { get; private set; }

    public Guid CheckedInByUserId { get; private set; }

    public DateTimeOffset CheckedInAt { get; private set; }
}

/// <summary>A photo linked to a work order, in the order it was sent. The file is never named here (ADR 0022).</summary>
public sealed class WorkOrderPhoto : ITenantOwned
{
    private WorkOrderPhoto()
    {
    }

    public WorkOrderPhoto(Guid tenantId, Guid workOrderId, Guid photoId, int position, int width, int height)
    {
        TenantId = tenantId;
        WorkOrderId = workOrderId;
        PhotoId = photoId;
        Position = position;
        Width = width;
        Height = height;
    }

    public Guid TenantId { get; private set; }

    public Guid WorkOrderId { get; private set; }

    public Guid PhotoId { get; private set; }

    /// <summary>From 0, in the order sent.</summary>
    public int Position { get; private set; }

    public int Width { get; private set; }

    public int Height { get; private set; }
}
