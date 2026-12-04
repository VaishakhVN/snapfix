using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Scheduling.Contracts;

/// <param name="OfferId">The offered time.</param>
/// <param name="ServiceId">What it was offered for.</param>
/// <param name="Time">As offered.</param>
/// <param name="Terms">As offered.</param>
public sealed record OfferFacts(Guid OfferId, Guid ServiceId, BookingInterval Time, ServiceTerms Terms);

/// <summary>Reads what the assistant may say about times. One conversation of the current tenant at a time.</summary>
public interface ISlotFacts
{
    /// <summary>
    /// Those of these offers that were made in this conversation and still hold: the same terms, and the same interval on
    /// the same clock still available.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, OfferFacts>> ReadCurrentOffersAsync(
        Guid conversationId, IReadOnlyCollection<Guid> offerIds, CancellationToken cancellationToken);

    /// <summary>What awaits staff in this conversation, as the customer asked for it, or null.</summary>
    Task<OfferFacts?> ReadPendingRequestAsync(Guid conversationId, CancellationToken cancellationToken);

    /// <summary>What became of a proposal: staff's decision and, once confirmed, the appointment as booked. Null if unknown.</summary>
    Task<ProposalOutcomeFacts?> ReadProposalOutcomeAsync(Guid proposalId, CancellationToken cancellationToken);
}

public enum ProposalState
{
    /// <summary>Staff have not decided.</summary>
    Pending,

    Confirmed,
    Rejected,

    /// <summary>Replaced by a later request in the same conversation.</summary>
    Superseded,
}

/// <param name="State">Staff's decision.</param>
/// <param name="ServiceId">What the customer asked for.</param>
/// <param name="Time">What the customer asked for.</param>
/// <param name="Terms">What the customer saw.</param>
/// <param name="Appointment">Once confirmed: what staff booked, which may differ from what was asked.</param>
public sealed record ProposalOutcomeFacts(
    ProposalState State, Guid ServiceId, BookingInterval Time, ServiceTerms Terms, AppointmentFacts? Appointment);

/// <param name="ServiceId">What was booked.</param>
/// <param name="Time">As booked.</param>
/// <param name="Terms">As staff accepted them.</param>
/// <param name="IsCancelled">Staff cancelled it since.</param>
public sealed record AppointmentFacts(Guid ServiceId, BookingInterval Time, ServiceTerms Terms, bool IsCancelled);
