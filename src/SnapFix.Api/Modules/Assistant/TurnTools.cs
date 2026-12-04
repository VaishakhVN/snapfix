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
/// The only things a model can do. The shop and the conversation are the turn's, never an argument. A call that is unknown or
/// wrong is answered with an error, and the round still counts.
/// </summary>
internal sealed class TurnTools(
    TenantUnitOfWork unitOfWork, IShopConfigurationReader shops, ISlotDrafts slots)
{
    public const int MaxSlots = 10;

    private const string Invalid = """{"error":"invalid call"}""";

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
                return Invalid;
        }
    }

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
