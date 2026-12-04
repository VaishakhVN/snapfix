using System.Globalization;
using System.Text.Json;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.Assistant.Model;
using SnapFix.Api.Modules.Scheduling.Contracts;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Assistant;

/// <summary>What a turn's tools gathered. Nothing is stored before the turn's final transaction.</summary>
internal sealed class TurnDraft
{
    /// <summary>The times this turn was shown, by ID. No other turn can use them.</summary>
    public Dictionary<Guid, OfferFacts> Slots { get; } = [];

    /// <summary>The last value of each field.</summary>
    public Dictionary<IntakeField, string> Intake { get; } = [];

    /// <summary>The last request.</summary>
    public (Guid ServiceId, Guid OfferId)? Request { get; set; }
}

/// <summary>
/// The only things a model can do. The shop and the conversation are the turn's, never an argument. A round is checked whole
/// with <see cref="IsValid(ToolCall, bool)"/> before any call runs: an unknown tool or malformed arguments end the turn (ADR 0008). A
/// well-formed call about something that does not exist, or is another shop's, finds nothing.
/// </summary>
internal sealed class TurnTools(
    TenantUnitOfWork unitOfWork, IShopConfigurationReader shops, ISlotDrafts slots)
{
    public const int MaxSlots = 10;

    private const int MaxCategoryLength = 64;

    /// <summary>
    /// Whether the call names a tool and has exactly its arguments, each well-formed. Runs nothing. A photo observation is
    /// allowed only if the model received the turn's images (<paramref name="hasImages"/>, ADR 0010).
    /// </summary>
    public static bool IsValid(ToolCall call, bool hasImages)
    {
        var arguments = call.Arguments;
        return call.Name switch
        {
            "list_services" or "offered_times" => arguments.Count == 0,
            "find_times" => Only(arguments, "serviceId", "from") && Id(call, "serviceId") is not null && TryDate(call, out _),
            "troubleshooting" => Only(arguments, "category")
                && arguments.TryGetValue("category", out var category)
                && !string.IsNullOrWhiteSpace(category) && category.Length <= MaxCategoryLength,
            "record_intake" => Only(arguments, "field", "value")
                && arguments.TryGetValue("field", out var field) && Enum.GetNames<IntakeField>().Contains(field)
                && (hasImages || field != nameof(IntakeField.PhotoObservation))
                && arguments.TryGetValue("value", out var value) && IntakeRevision.IsValid(value),
            "request_time" => Only(arguments, "serviceId", "offerId")
                && Id(call, "serviceId") is not null && Id(call, "offerId") is not null,
            _ => false,
        };
    }

    /// <summary>Runs a call that <see cref="IsValid(ToolCall, bool)"/> accepted.</summary>
    public async Task<string> CallAsync(Guid conversationId, TurnDraft draft, ToolCall call, CancellationToken cancellationToken)
    {
        switch (call.Name)
        {
            case "list_services":
                await using (await unitOfWork.BeginReadOnlyAsync(cancellationToken))
                {
                    var services = await shops.ListServicesAsync(cancellationToken);
                    return Json(services.Select(s => new
                    {
                        id = s.Key,
                        name = s.Value.Name,
                        minutes = s.Value.DurationMinutes,
                        estimate = CustomerText.Estimate(s.Value.Estimate),
                    }));
                }

            case "find_times" when Id(call, "serviceId") is { } serviceId && TryDate(call, out var from):
                await using (await unitOfWork.BeginReadOnlyAsync(cancellationToken))
                {
                    var found = await slots.FindAsync(serviceId, from, MaxSlots, cancellationToken);
                    foreach (var slot in found)
                    {
                        draft.Slots.Add(slot.OfferId, slot);
                    }

                    return Json(found.Select(Times));
                }

            case "offered_times":
                await using (await unitOfWork.BeginReadOnlyAsync(cancellationToken))
                {
                    return Json((await slots.ReadOfferedAsync(conversationId, cancellationToken)).Select(Times));
                }

            case "troubleshooting" when call.Arguments.TryGetValue("category", out var category):
                return Json(TroubleshootingLibrary.In(category));

            case "record_intake" when call.Arguments.TryGetValue("field", out var name)
                && Enum.GetNames<IntakeField>().Contains(name)
                && call.Arguments.TryGetValue("value", out var value) && IntakeRevision.IsValid(value):
                draft.Intake[Enum.Parse<IntakeField>(name)] = value;
                return """{"noted":true}""";

            // Judged in the final transaction, where an offer that does not exist or no longer holds ends in a handoff.
            case "request_time" when Id(call, "serviceId") is { } serviceId && Id(call, "offerId") is { } offerId:
                draft.Request = (serviceId, offerId);
                return """{"noted":true}""";

            default:
                throw new InvalidOperationException("Only a valid call may run.");
        }
    }

    private static bool Only(IReadOnlyDictionary<string, string> arguments, params string[] allowed) =>
        arguments.Keys.All(allowed.Contains);

    private static object Times(OfferFacts offer) =>
        new { offerId = offer.OfferId, serviceId = offer.ServiceId, time = CustomerText.Time(offer.Time) };

    private static Guid? Id(ToolCall call, string name) =>
        call.Arguments.TryGetValue(name, out var value) && Guid.TryParse(value, out var id) ? id : null;

    private static bool TryDate(ToolCall call, out DateOnly? date)
    {
        date = null;
        if (!call.Arguments.TryGetValue("from", out var value))
        {
            return true;
        }

        var isDate = DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed);
        date = parsed;
        return isDate;
    }

    private static string Json<T>(T value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);
}
