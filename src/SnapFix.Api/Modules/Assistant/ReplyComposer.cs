using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.Scheduling.Contracts;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Assistant;

/// <param name="Text">What to send.</param>
/// <param name="Handoff">Set if the reply was refused. Then the turn's other effects must be dropped.</param>
/// <param name="Violation">Why.</param>
internal sealed record ComposedReply(string Text, Handoff? Handoff = null, PolicyViolation? Violation = null);

/// <summary>
/// Turns a model's reply into text. Facts are read once, in the current tenant and the given conversation, then checked and
/// rendered from that one copy. Call it in the transaction that saves the reply, after the effects it refers to.
/// </summary>
internal sealed class ReplyComposer(IShopConfigurationReader shops, ISlotFacts slots)
{
    public async Task<ComposedReply> ComposeAsync(
        Guid conversationId, AssistantReply reply, CancellationToken cancellationToken)
    {
        var (text, violation) = ReplyPolicy.Check(reply, await ResolveAsync(conversationId, reply, cancellationToken));
        if (text is not null)
        {
            return new ComposedReply(text);
        }

        var handoff = Handoffs.General(HandoffReason.Policy);
        return new ComposedReply(handoff.Text, handoff, violation);
    }

    private async Task<ResolvedFacts> ResolveAsync(
        Guid conversationId, AssistantReply reply, CancellationToken cancellationToken)
    {
        var offers = await slots.ReadCurrentOffersAsync(conversationId, Ids(reply, ReferenceKind.Slot), cancellationToken);
        var pending = Ids(reply, ReferenceKind.PendingRequest) is { Count: > 0 } requests
            ? await slots.ReadPendingRequestAsync(conversationId, cancellationToken) is { } request && requests.Contains(request.OfferId)
                ? new Dictionary<Guid, OfferFacts> { [request.OfferId] = request }
                : []
            : new Dictionary<Guid, OfferFacts>();
        var services = await shops.ReadServicesAsync(
            [.. Ids(reply, ReferenceKind.Service).Union(Ids(reply, ReferenceKind.Estimate))], cancellationToken);
        return new ResolvedFacts(services, offers, pending);
    }

    private static List<Guid> Ids(AssistantReply reply, ReferenceKind kind) =>
        [.. reply.References.Where(r => r.Kind == kind).Select(r => Guid.TryParse(r.Id, out var id) ? id : (Guid?)null).OfType<Guid>().Distinct()];
}
