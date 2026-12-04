using SnapFix.Api.Modules.Scheduling.Contracts;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Assistant.Domain;

public enum PolicyViolation
{
    UnknownTemplate,

    /// <summary>Too few or too many of a kind, a kind the template does not take, or the same one twice.</summary>
    WrongReferences,

    /// <summary>It does not exist, not any more, or not in this shop or conversation.</summary>
    UnknownReference,

    /// <summary>Each exists, but they do not belong together.</summary>
    MismatchedReferences,

    TooLong,
}

/// <summary>The facts of a reply that passed, in the order to show them.</summary>
internal sealed record CheckedReferences(
    IReadOnlyList<ServiceTerms> Services,
    IReadOnlyList<OfferFacts> Offers,
    IReadOnlyList<OfferFacts> Requests,
    IReadOnlyList<TroubleshootingStep> Steps);

/// <param name="Text">What to send. Null if refused.</param>
/// <param name="Violation">Why it is refused.</param>
public sealed record PolicyResult(string? Text, PolicyViolation? Violation);

/// <summary>
/// Decides what a model's reply becomes: text rendered from facts, or nothing. Pure, so the same reply and facts always give
/// the same answer. A refused reply is replaced by a handoff, and everything else its turn would have done is dropped.
/// </summary>
public static class ReplyPolicy
{
    public const int TextMaxLength = 2000;

    public static PolicyResult Check(AssistantReply reply, ResolvedFacts facts)
    {
        if (ReplyTemplates.Find(reply.Template) is not { } template)
        {
            return Refuse(PolicyViolation.UnknownTemplate);
        }

        var references = reply.References;
        if (references.Distinct().Count() != references.Count
            || references.Any(r => template.References.All(t => t.Kind != r.Kind))
            || template.References.Any(t => references.Count(r => r.Kind == t.Kind) is var count && (count < t.Min || count > t.Max)))
        {
            return Refuse(PolicyViolation.WrongReferences);
        }

        var services = Find(references, ReferenceKind.Service, facts.Services);
        var estimates = Find(references, ReferenceKind.Estimate, facts.Services);
        var offers = Find(references, ReferenceKind.Slot, facts.Offers);
        var requests = Find(references, ReferenceKind.PendingRequest, facts.PendingRequests);
        var symptoms = references.Where(r => r.Kind == ReferenceKind.Symptom)
            .Select(r => TroubleshootingLibrary.Find(r.Id)).ToList();
        var stepIds = references.Where(r => r.Kind == ReferenceKind.Step).Select(r => r.Id).ToList();
        var isStepUnknown = stepIds.Any(id => TroubleshootingLibrary.Symptoms.All(s => s.Steps.All(step => step.Id != id)));
        if (services is null || estimates is null || offers is null || requests is null || symptoms.Contains(null) || isStepUnknown)
        {
            return Refuse(PolicyViolation.UnknownReference);
        }

        // Everything in a reply is about the same service, at the same terms, and about the same symptom.
        var isMismatched =
            estimates.Any(e => services.All(s => s.Id != e.Id))
            || offers.Any(o => o.Fact.ServiceId != services[0].Id || o.Fact.Terms != services[0].Fact)
            || requests.Any(r => r.Fact.ServiceId != services[0].Id)
            || stepIds.Any(id => symptoms.All(s => s!.Steps.All(step => step.Id != id)));
        if (isMismatched)
        {
            return Refuse(PolicyViolation.MismatchedReferences);
        }

        // Steps in the library's order, times in theirs.
        var text = template.Render(new CheckedReferences(
            [.. services.Select(s => s.Fact)],
            [.. offers.Select(o => o.Fact).OrderBy(o => o.Time.StartsAt)],
            [.. requests.Select(r => r.Fact)],
            [.. symptoms.SelectMany(s => s!.Steps).Where(s => stepIds.Contains(s.Id))]));
        return text.Length <= TextMaxLength ? new PolicyResult(text, null) : Refuse(PolicyViolation.TooLong);
    }

    /// <summary>Null if one is not among the facts.</summary>
    private static List<(Guid Id, T Fact)>? Find<T>(
        IEnumerable<AssistantReference> references, ReferenceKind kind, IReadOnlyDictionary<Guid, T> facts)
    {
        var found = new List<(Guid, T)>();
        foreach (var reference in references.Where(r => r.Kind == kind))
        {
            if (!Guid.TryParse(reference.Id, out var id) || !facts.TryGetValue(id, out var fact))
            {
                return null;
            }

            found.Add((id, fact));
        }

        // Two spellings of one ID are still the same reference.
        return found.DistinctBy(f => f.Item1).Count() == found.Count ? found : null;
    }

    private static PolicyResult Refuse(PolicyViolation violation) => new(null, violation);
}
