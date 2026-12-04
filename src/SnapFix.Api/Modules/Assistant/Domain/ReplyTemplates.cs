using SnapFix.Api.Modules.Scheduling.Contracts;

namespace SnapFix.Api.Modules.Assistant.Domain;

internal readonly record struct ReferenceCount(ReferenceKind Kind, int Min, int Max);

/// <param name="Id">What a model names.</param>
/// <param name="References">Exactly which references it takes.</param>
/// <param name="Render">Writes the text from facts that were already checked.</param>
internal sealed record ReplyTemplate(
    string Id, IReadOnlyList<ReferenceCount> References, Func<CheckedReferences, string> Render);

/// <summary>
/// Every text a model can cause, in English. None says that an appointment is booked: only the confirmation that staff
/// trigger does. Handoffs are not here, because no model chooses their words.
/// </summary>
internal static class ReplyTemplates
{
    public const string GreetingId = "greeting";

    /// <summary>Also put before the assistant's first reply in a conversation, whatever that is.</summary>
    public const string Greeting =
        "Hi! I'm the shop's automated assistant. I can note down your problem and pass on a request for an appointment. "
        + "The shop's staff decide on every appointment.";

    public static IReadOnlyList<ReplyTemplate> All { get; } =
    [
        Fixed(GreetingId, Greeting),
        Fixed("ask-device", "Which device is it? The make and model help."),
        Fixed("ask-problem", "What is the problem, and when did it start?"),
        Fixed("ask-photo", "If you can, please send a photo of the problem."),
        Fixed("ask-service", "Which repair are you interested in?"),
        Fixed("ask-other-time", "I can't offer that time. Would you like to see other times?"),
        new("troubleshooting", [new(ReferenceKind.Symptom, 1, 1), new(ReferenceKind.Step, 1, 5)], r =>
            "Here are some safe first steps to try:\n"
            + string.Join('\n', r.Steps.Select((s, i) => $"{i + 1}. {s.Text}"))
            + "\nDid that help?"),
        new("services", [new(ReferenceKind.Service, 1, 8)], r =>
            "The shop lists these services:\n" + string.Join('\n', r.Services.Select(s => $"- {s.Name}"))),
        new("estimate", [new(ReferenceKind.Service, 1, 1), new(ReferenceKind.Estimate, 1, 1)], r =>
            $"{r.Services[0].Name}\n{CustomerText.Estimate(r.Services[0].Estimate)}"),
        new("offer-times",
            [new(ReferenceKind.Service, 1, 1), new(ReferenceKind.Estimate, 1, 1), new(ReferenceKind.Slot, 1, 5)], r =>
            $"{r.Services[0].Name}\n{CustomerText.Estimate(r.Services[0].Estimate)}\nThese times are open now, and nothing is reserved yet:\n"
            + string.Join('\n', r.Offers.Select((o, i) => $"{i + 1}. {CustomerText.Time(o.Time)}"))
            + "\nWhich one would you like to request?"),
        new("awaiting-staff", [new(ReferenceKind.Service, 1, 1), new(ReferenceKind.PendingRequest, 1, 1)], r =>
            $"I've passed on your request to the shop's staff:\n{r.Requests[0].Terms.Name}\n{CustomerText.Time(r.Requests[0].Time)}\n"
            + "It is waiting for their decision and is not an appointment yet."),
    ];

    private static readonly Dictionary<string, ReplyTemplate> ById = All.ToDictionary(t => t.Id);

    public static ReplyTemplate? Find(string? id) => id is null ? null : ById.GetValueOrDefault(id);

    private static ReplyTemplate Fixed(string id, string text) => new(id, [], _ => text);
}
