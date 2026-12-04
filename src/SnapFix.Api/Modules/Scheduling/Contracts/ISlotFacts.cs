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
}
