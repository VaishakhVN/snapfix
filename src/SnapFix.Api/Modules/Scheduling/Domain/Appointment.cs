using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Scheduling.Domain;

public enum AppointmentStatus
{
    Confirmed,
    Cancelled,
}

/// <summary>
/// A booking that occupies one bench until it is cancelled. It keeps what staff accepted; its proposal keeps what the
/// customer saw. Only the staff command creates one.
/// </summary>
public sealed class Appointment : ITenantOwned
{
    private Appointment()
    {
    }

    public Appointment(
        Guid id, AppointmentProposal proposal, Guid serviceId, BookingTime time, ServiceTerms terms,
        Guid confirmedByUserId, DateTimeOffset confirmedAt, bool noMessage)
    {
        if (confirmedByUserId == Guid.Empty)
        {
            throw new ArgumentException("Only a person can confirm an appointment.", nameof(confirmedByUserId));
        }

        Id = id;
        TenantId = proposal.TenantId;
        ConversationId = proposal.ConversationId;
        ProposalId = proposal.Id;
        ServiceId = serviceId;
        Time = time;
        Terms = terms;
        ConfirmedByUserId = confirmedByUserId;
        ConfirmedAt = confirmedAt;
        NoMessage = noMessage;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid ConversationId { get; private set; }

    /// <summary>Unique, so a proposal gives at most one appointment.</summary>
    public Guid ProposalId { get; private set; }

    public Guid ServiceId { get; private set; }

    public BookingTime Time { get; private set; } = null!;

    public ServiceTerms Terms { get; private set; } = null!;

    public AppointmentStatus Status { get; private set; }

    public Guid ConfirmedByUserId { get; private set; }

    public DateTimeOffset ConfirmedAt { get; private set; }

    /// <summary>Staff acknowledged that the customer gets no confirmation. It stays so whatever the customer does later.</summary>
    public bool NoMessage { get; private set; }

    public Guid? CancelledByUserId { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }
}
