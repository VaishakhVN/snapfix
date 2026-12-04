using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Scheduling.Domain;

public enum ProposalStatus
{
    PendingStaffReview,
    Confirmed,
    Rejected,

    /// <summary>The customer asked for another time before staff decided.</summary>
    Superseded,
}

/// <summary>
/// What a customer asked for, with the terms they saw, which never change. It holds no bench and is not an appointment.
/// </summary>
public sealed class AppointmentProposal : ITenantOwned
{
    private AppointmentProposal()
    {
    }

    public AppointmentProposal(Guid id, OfferedSlot offer, DateTimeOffset createdAt)
    {
        Id = id;
        TenantId = offer.TenantId;
        ConversationId = offer.ConversationId;
        OfferedSlotId = offer.Id;
        ServiceId = offer.ServiceId;
        Time = offer.Time;
        Terms = offer.Terms;
        CreatedAt = createdAt;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid ConversationId { get; private set; }

    public Guid OfferedSlotId { get; private set; }

    public Guid ServiceId { get; private set; }

    public BookingTime Time { get; private set; } = null!;

    public ServiceTerms Terms { get; private set; } = null!;

    public ProposalStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Staff who confirmed or rejected it.</summary>
    public Guid? DecidedByUserId { get; private set; }

    /// <summary>When staff decided, or it was superseded.</summary>
    public DateTimeOffset? DecidedAt { get; private set; }

    public void Confirm(Guid userId, DateTimeOffset at) => Decide(ProposalStatus.Confirmed, userId, at);

    public void Reject(Guid userId, DateTimeOffset at) => Decide(ProposalStatus.Rejected, userId, at);

    public void Supersede(DateTimeOffset at) => Decide(ProposalStatus.Superseded, null, at);

    private void Decide(ProposalStatus status, Guid? userId, DateTimeOffset at)
    {
        if (Status != ProposalStatus.PendingStaffReview)
        {
            throw new InvalidOperationException("The proposal was already decided.");
        }

        if (userId == Guid.Empty)
        {
            throw new ArgumentException("Only a person can decide a proposal.", nameof(userId));
        }

        Status = status;
        DecidedByUserId = userId;
        DecidedAt = at;
    }
}
