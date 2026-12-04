namespace SnapFix.Api.Modules.Scheduling.Contracts;

/// <summary>
/// Times that an assistant's turn considers. A draft is not stored, so nobody else can use it, until the turn's
/// transaction offers it. Only an offer can become a proposal.
/// </summary>
public interface ISlotDrafts
{
    /// <summary>Up to this many of the earliest times from this date on, within a week. Empty without such a service.</summary>
    Task<IReadOnlyList<OfferFacts>> FindAsync(
        Guid serviceId, DateOnly? from, int limit, CancellationToken cancellationToken);

    /// <summary>Those times offered in this conversation before that still hold and can still be chosen, earliest first.</summary>
    Task<IReadOnlyList<OfferFacts>> ReadOfferedAsync(Guid conversationId, CancellationToken cancellationToken);

    /// <summary>Stores the drafts that still hold as offers. The caller holds the conversation's lock.</summary>
    Task OfferAsync(Guid conversationId, IReadOnlyCollection<OfferFacts> drafts, CancellationToken cancellationToken);

    /// <summary>Proposes an offer to staff. False if it cannot; the caller must then undo what it wrote.</summary>
    Task<bool> TryRequestAsync(Guid conversationId, Guid serviceId, Guid offerId, CancellationToken cancellationToken);

    /// <summary>
    /// The same, saying what happened and which proposal awaits staff. Unless it is Proposed or Repeated, the caller must
    /// undo what it wrote.
    /// </summary>
    Task<ProposalRequest> RequestAsync(Guid conversationId, Guid serviceId, Guid offerId, CancellationToken cancellationToken);
}

public enum ProposalRequestOutcome
{
    Proposed,

    /// <summary>The same offer already awaits staff.</summary>
    Repeated,

    /// <summary>Not offered in this conversation for this service.</summary>
    UnknownOffer,

    /// <summary>The service or its terms changed, or the time is gone. The customer must choose again.</summary>
    StaleOffer,
}

/// <param name="Outcome">What happened.</param>
/// <param name="ProposalId">The proposal that awaits staff, if Proposed or Repeated.</param>
public sealed record ProposalRequest(ProposalRequestOutcome Outcome, Guid? ProposalId);
