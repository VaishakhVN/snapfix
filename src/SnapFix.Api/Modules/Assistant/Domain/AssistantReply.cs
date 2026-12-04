using SnapFix.Api.Modules.Scheduling.Contracts;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Assistant.Domain;

public enum ReferenceKind
{
    /// <summary>A service of this shop: its ID.</summary>
    Service,

    /// <summary>The listed estimate of a service: the service's ID.</summary>
    Estimate,

    /// <summary>A time offered in this conversation: the offer's ID.</summary>
    Slot,

    /// <summary>The request for an offered time that awaits staff: the offer's ID.</summary>
    PendingRequest,

    /// <summary>A library symptom's ID.</summary>
    Symptom,

    /// <summary>A library step's ID.</summary>
    Step,
}

public sealed record AssistantReference(ReferenceKind Kind, string Id);

/// <summary>What a model may say: an approved template, and what to fill it with. It never supplies a fact or words.</summary>
public sealed record AssistantReply(string Template, IReadOnlyList<AssistantReference> References);

/// <summary>
/// What the references of one reply mean now, in this shop and conversation. Immutable: a reply is checked against it and
/// rendered from it, so no price or time can change in between. Whatever is missing here does not exist for the reply.
/// </summary>
public sealed record ResolvedFacts(
    IReadOnlyDictionary<Guid, ServiceTerms> Services,
    IReadOnlyDictionary<Guid, OfferFacts> Offers,
    IReadOnlyDictionary<Guid, OfferFacts> PendingRequests)
{
    public static ResolvedFacts None { get; } = new(
        new Dictionary<Guid, ServiceTerms>(), new Dictionary<Guid, OfferFacts>(), new Dictionary<Guid, OfferFacts>());
}
